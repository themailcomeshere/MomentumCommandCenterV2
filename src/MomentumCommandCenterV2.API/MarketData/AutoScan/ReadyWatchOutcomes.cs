using System.Text.Json;
using MomentumCommandCenterV2.API.BoringOvernight;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: AlertHorizon
/// PURPOSE: The price a fixed time after one watcher alert. Close and ChangePct stay null when the exact 1m bar does not
/// exist, with the reason in Missing; no neighbouring bar is used.
/// WHEN CALLED: Part of <see cref="AlertOutcome"/>.
/// </summary>
public sealed record AlertHorizon(string Label, double? Close, double? ChangePct, string? Missing);

/// <summary>
/// TYPE: AlertOutcome
/// PURPOSE: What the price did after one READY watcher alert. ReferenceClose is the alert's last completed 1m close: a
/// reference, never a fill. HighPct and LowPct cover only the bars that exist (BarsPresent of BarsPossible).
/// WHEN CALLED: Built by <see cref="ReadyOutcomeRules.Measure"/>; saved by <see cref="ReadyOutcomeStore"/>.
/// </summary>
public sealed record AlertOutcome(string SessionDate, DateTimeOffset AlertedAtUtc, string Symbol, double? ReferenceClose,
    DateTimeOffset MeasuredFromUtc, IReadOnlyList<AlertHorizon> Horizons, double? HighPct, double? LowPct,
    int BarsPresent, int BarsPossible, string? Feed, string? Kind = null);

/// <summary>
/// TYPE: AlertHorizonSummary
/// PURPOSE: One horizon across several alerts. Count is the number of alerts that have a value.
/// WHEN CALLED: Part of <see cref="ReadyOutcomeReport"/>.
/// </summary>
public sealed record AlertHorizonSummary(string Label, int Count, double? MedianPct, int Above);

/// <summary>
/// TYPE: ReadyOutcomeReport
/// PURPOSE: The after-alert price report for the intraday observe-only review (operator "Yes, build it", 2026-12-04).
/// History only: not a trade result, no costs or fills, and never a trade instruction.
/// WHEN CALLED: Returned by GET /api/market-data/ready-watch/outcomes.
/// </summary>
public sealed record ReadyOutcomeReport(string ObserveOnlyStart, string SummaryScope, int SummaryAlerts,
    IReadOnlyList<AlertHorizonSummary> Summary, IReadOnlyList<AlertOutcome> Outcomes, IReadOnlyList<string> Pending,
    IReadOnlyList<string> Errors, string LogPath, int HotExtendedAlerts = 0,
    IReadOnlyList<AlertHorizonSummary>? HotExtendedSummary = null, int ExtensionWithheldEvents = 0,
    IReadOnlyList<AlertHorizonSummary>? ExtensionWithheldSummary = null);

/// <summary>
/// TYPE: ReadyOutcomeRules
/// PURPOSE: Pure measurement rules. Measurement starts at the first whole minute at or after the alert, so no price from
/// before the operator could have heard it is counted.
/// WHEN CALLED: By <see cref="ReadyOutcomeService"/> and unit tests.
/// </summary>
public static class ReadyOutcomeRules
{
    /// <summary>First session of the approved intraday observe-only period.</summary>
    public const string ObserveOnlyStart = "2026-12-07";

    /// <summary>Label of the horizon measured at the last regular-session 1m bar.</summary>
    public const string CloseLabel = "To close";

    /// <summary>Wait after the session close before a session is measured, so late bar updates are in.</summary>
    public static readonly TimeSpan AfterClose = TimeSpan.FromMinutes(15);

    /// <summary>Minutes after the alert that are measured.</summary>
    public static readonly IReadOnlyList<int> HorizonMinutes = [5, 15, 30, 60];

    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>
    /// METHOD: SessionCloseUtc
    /// PURPOSE: The regular-session close of an Eastern date (early closes included); null when it is not a session.
    /// WHEN CALLED: Per session date.
    /// </summary>
    public static DateTimeOffset? SessionCloseUtc(string sessionDate)
    {
        if (!DateOnly.TryParseExact(sessionDate, "yyyy-MM-dd", out var date) || !UsEquitiesSessionCalendar.IsTradingSession(date))
            return null;
        var local = date.ToDateTime(UsEquitiesSessionCalendar.GetRegularClose(date), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>
    /// METHOD: MeasureFrom
    /// PURPOSE: The first whole minute at or after the alert.
    /// WHEN CALLED: Per alert.
    /// </summary>
    public static DateTimeOffset MeasureFrom(DateTimeOffset alertedAtUtc)
    {
        var ticks = alertedAtUtc.UtcTicks;
        var floor = ticks - ticks % OneMinute.Ticks;
        return new DateTimeOffset(floor == ticks ? floor : floor + OneMinute.Ticks, TimeSpan.Zero);
    }

    /// <summary>
    /// METHOD: Measure
    /// PURPOSE: Measures one alert from 1m bars. A horizon of N minutes is the close of the bar starting N-1 minutes
    /// after MeasureFrom. High and low cover the first 60 minutes, cut at the session close.
    /// WHEN CALLED: Once per alert after its session ended.
    /// </summary>
    public static AlertOutcome Measure(ReadyWatchAlert alert, IReadOnlyList<MarketBar> bars, DateTimeOffset sessionCloseUtc, string? kind = null)
    {
        var from = MeasureFrom(alert.AlertedAtUtc);
        var reference = alert.LastClose is > 0 ? alert.LastClose : null;
        var byStart = bars.GroupBy(b => b.Timestamp.ToUniversalTime()).ToDictionary(g => g.Key, g => g.First());

        double? Change(double price) => reference is null ? null : (price - reference.Value) / reference.Value * 100.0;

        AlertHorizon At(string label, DateTimeOffset start)
        {
            if (start < from || start >= sessionCloseUtc) return new AlertHorizon(label, null, null, "after the close");
            return byStart.TryGetValue(start, out var bar)
                ? new AlertHorizon(label, bar.Close, Change(bar.Close), null)
                : new AlertHorizon(label, null, null, "no bar that minute");
        }

        var horizons = HorizonMinutes.Select(m => At($"{m} min", from.AddMinutes(m - 1))).ToList();
        horizons.Add(At(CloseLabel, sessionCloseUtc - OneMinute));

        var end = from.AddMinutes(60) < sessionCloseUtc ? from.AddMinutes(60) : sessionCloseUtc;
        var window = byStart.Where(x => x.Key >= from && x.Key < end).Select(x => x.Value).ToList();
        return new AlertOutcome(alert.SessionDate, alert.AlertedAtUtc, alert.Symbol, reference, from, horizons,
            window.Count == 0 ? null : Change(window.Max(b => b.High)),
            window.Count == 0 ? null : Change(window.Min(b => b.Low)),
            window.Count, Math.Max(0, (int)(end - from).TotalMinutes), bars.Count > 0 ? bars[0].Feed : null, kind);
    }

    /// <summary>
    /// METHOD: Summarize
    /// PURPOSE: Median change and the number above zero per horizon, over the alerts that have that value.
    /// WHEN CALLED: Once per report.
    /// </summary>
    public static IReadOnlyList<AlertHorizonSummary> Summarize(IReadOnlyList<AlertOutcome> outcomes) =>
        HorizonMinutes.Select(m => $"{m} min").Append(CloseLabel).Select(label =>
        {
            var values = outcomes.SelectMany(o => o.Horizons).Where(h => h.Label == label && h.ChangePct is not null)
                .Select(h => h.ChangePct!.Value).OrderBy(v => v).ToArray();
            double? median = values.Length == 0 ? null
                : values.Length % 2 == 1 ? values[values.Length / 2]
                : (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2.0;
            return new AlertHorizonSummary(label, values.Length, median, values.Count(v => v > 0));
        }).ToList();
}

/// <summary>
/// TYPE: ReadyOutcomeStore
/// PURPOSE: Append-only JSONL of measured alerts (default %LOCALAPPDATA%\MomentumCommandCenterV2\ready-watch-outcomes.jsonl,
/// override MCC_READY_OUTCOME_LOG_PATH), so each alert is requested from the provider only once.
/// WHEN CALLED: By <see cref="ReadyOutcomeService"/>.
/// </summary>
public sealed class ReadyOutcomeStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The file in use.</summary>
    public string FilePath { get; } = path
        ?? Environment.GetEnvironmentVariable("MCC_READY_OUTCOME_LOG_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "ready-watch-outcomes.jsonl");

    /// <summary>PURPOSE: All saved outcomes; a damaged line is skipped. WHEN CALLED: Per report.</summary>
    public IReadOnlyList<AlertOutcome> ReadAll()
    {
        var result = new List<AlertOutcome>();
        if (!File.Exists(FilePath)) return result;
        foreach (var line in File.ReadLines(FilePath))
        {
            try { var item = JsonSerializer.Deserialize<AlertOutcome>(line, JsonOptions); if (item is not null) result.Add(item); }
            catch (JsonException) { /* skipped, never repaired */ }
        }
        return result;
    }

    /// <summary>PURPOSE: Appends one outcome. WHEN CALLED: After an alert is measured.</summary>
    public void Append(AlertOutcome outcome)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        File.AppendAllText(FilePath, JsonSerializer.Serialize(outcome, JsonOptions) + Environment.NewLine);
    }
}

/// <summary>
/// TYPE: ReadyOutcomeService
/// PURPOSE: Measures every logged watcher alert whose session has ended and is not yet saved, one provider request per
/// symbol and day, then builds the report. A failed or empty request saves nothing and is retried next time.
/// WHEN CALLED: By GET /api/market-data/ready-watch/outcomes.
/// </summary>
public sealed class ReadyOutcomeService(ReadyWatchStore alerts, ReadyOutcomeStore store,
    Func<string, DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<MarketBar>>> fetchOneMinute)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Kind of an alert that is not READY (operator request 2026-12-07).</summary>
    public const string HotExtendedKind = "HOT_EXTENDED";

    /// <summary>Kind of a silent research event: READY withheld only by the 2.00 ATR extension block (operator "Yes, add it" 2026-12-15).</summary>
    public const string ExtensionWithheldKind = "EXTENSION_WITHHELD";

    private static (ReadyWatchAlert Alert, string? Kind) Withheld(ExtensionWithheldEvent a) =>
        (new ReadyWatchAlert(a.SessionDate, a.AlertedAtUtc, a.Symbol, a.LastClose, a.BarUtc, a.ExtensionAtr, "ExtensionWithheld", a.Reason, []), ExtensionWithheldKind);

    private static string Key(string? kind, string symbol, DateTimeOffset alertedAtUtc) => (kind ?? "READY") + "|" + symbol + "|" + alertedAtUtc.UtcTicks;

    private static (ReadyWatchAlert Alert, string? Kind) Hot(HotExtendedAlert a) =>
        (new ReadyWatchAlert(a.SessionDate, a.AlertedAtUtc, a.Symbol, a.LastClose, a.BarUtc, a.ExtensionAtr, "HotExtended", a.Reason, []), HotExtendedKind);

    /// <summary>PURPOSE: Captures what is due and returns the report. WHEN CALLED: Per request; calls do not overlap.</summary>
    public async Task<ReadyOutcomeReport> GetReportAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = alerts.ReadAll().Select(a => (Alert: a, Kind: (string?)null)).Concat(alerts.ReadAllHotExtended().Select(Hot)).Concat(alerts.ReadAllExtensionWithheld().Select(Withheld)).ToList();
            var saved = store.ReadAll().GroupBy(o => Key(o.Kind, o.Symbol, o.AlertedAtUtc)).ToDictionary(g => g.Key, g => g.First());
            var pending = new List<string>();
            var errors = new List<string>();

            foreach (var day in all.Where(a => !saved.ContainsKey(Key(a.Kind, a.Alert.Symbol, a.Alert.AlertedAtUtc)))
                         .GroupBy(a => a.Alert.SessionDate).OrderBy(g => g.Key))
            {
                var close = ReadyOutcomeRules.SessionCloseUtc(day.Key);
                if (close is null) { errors.Add($"{day.Key}: not a trading session; {day.Count()} alert(s) not measured."); continue; }
                if (nowUtc < close.Value + ReadyOutcomeRules.AfterClose)
                {
                    pending.Add($"{day.Key}: {day.Count()} alert(s), measured after " +
                        TimeZoneInfo.ConvertTime(close.Value + ReadyOutcomeRules.AfterClose,
                            TimeZoneInfo.FindSystemTimeZoneById("America/Phoenix")).ToString("HH:mm") + " AZ.");
                    continue;
                }
                foreach (var group in day.GroupBy(a => a.Alert.Symbol))
                {
                    try
                    {
                        // The request starts before the first alert, so an empty answer means the request failed.
                        var start = group.Min(a => a.Alert.AlertedAtUtc).AddMinutes(-30);
                        var bars = (await fetchOneMinute(group.Key, start, close.Value, ct))
                            .Where(b => b.Timestamp < close.Value).OrderBy(b => b.Timestamp).ToList();
                        if (bars.Count == 0) { errors.Add($"{day.Key} {group.Key}: no bars returned; will retry."); continue; }
                        foreach (var (alert, kind) in group)
                        {
                            var outcome = ReadyOutcomeRules.Measure(alert, bars, close.Value, kind);
                            store.Append(outcome);
                            saved[Key(kind, outcome.Symbol, outcome.AlertedAtUtc)] = outcome;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException && !ct.IsCancellationRequested)
                    {
                        errors.Add($"{day.Key} {group.Key}: {ex.Message}");
                    }
                }
            }

            var outcomes = saved.Values.OrderByDescending(o => o.AlertedAtUtc).ToList();
            var hotAll = outcomes.Where(o => o.Kind == HotExtendedKind).ToList();
            var hotObserved = hotAll.Where(o => string.CompareOrdinal(o.SessionDate, ReadyOutcomeRules.ObserveOnlyStart) >= 0).ToList();
            var withheldAll = outcomes.Where(o => o.Kind == ExtensionWithheldKind).ToList();
            var withheldObserved = withheldAll.Where(o => string.CompareOrdinal(o.SessionDate, ReadyOutcomeRules.ObserveOnlyStart) >= 0).ToList();
            var readyOnly = outcomes.Where(o => o.Kind != HotExtendedKind && o.Kind != ExtensionWithheldKind).ToList();
            var observed = readyOnly.Where(o => string.CompareOrdinal(o.SessionDate, ReadyOutcomeRules.ObserveOnlyStart) >= 0).ToList();
            var scope = observed.Count > 0
                ? $"Observe-only period (from {ReadyOutcomeRules.ObserveOnlyStart})"
                : $"Before the observe-only period (does not count; it starts {ReadyOutcomeRules.ObserveOnlyStart})";
            var summarized = observed.Count > 0 ? observed : readyOnly;
            var hotSummarized = hotObserved.Count > 0 ? hotObserved : hotAll;
            return new ReadyOutcomeReport(ReadyOutcomeRules.ObserveOnlyStart, scope, summarized.Count,
                ReadyOutcomeRules.Summarize(summarized), outcomes, pending, errors, store.FilePath,
                hotSummarized.Count, ReadyOutcomeRules.Summarize(hotSummarized),
                (withheldObserved.Count > 0 ? withheldObserved : withheldAll).Count,
                ReadyOutcomeRules.Summarize(withheldObserved.Count > 0 ? withheldObserved : withheldAll));
        }
        finally { _gate.Release(); }
    }
}
