using System.Text.Json;
using MomentumCommandCenterV2.API.BoringOvernight;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: ObserveOnlyReview
/// PURPOSE: What the operator's review records by hand: the sessions that counted and the Thinkorswim comparisons.
/// WHEN CALLED: Read from App_Data/observe-only-review.json on each scorecard request.
/// </summary>
public sealed record ObserveOnlyReview(IReadOnlyList<string>? CountedSessions, int TosCompared, int TosMatched);

/// <summary>
/// TYPE: ScorecardCriterion
/// PURPOSE: One approved pass criterion. Met is null when it cannot be measured yet.
/// WHEN CALLED: Part of <see cref="ScorecardReport"/>.
/// </summary>
public sealed record ScorecardCriterion(int Number, string Name, string PassMark, string Current, bool? Met);

/// <summary>
/// TYPE: ScorecardDay
/// PURPOSE: One counted session's scored alerts. MedianMinusSpyPct uses only alerts with an exact SPY pair.
/// WHEN CALLED: Part of <see cref="ScorecardReport"/>.
/// </summary>
public sealed record ScorecardDay(string SessionDate, int Alerts, double MedianPct, double MeanPct, int SpyMatched, double? MedianMinusSpyPct);

/// <summary>
/// TYPE: ScorecardReport
/// PURPOSE: The intraday observe-only scorecard. History only: passing it lets the operator decide to end the period;
/// it ends nothing and is never a trade instruction.
/// WHEN CALLED: Returned by GET /api/market-data/ready-watch/scorecard.
/// </summary>
public sealed record ScorecardReport(int CountedSessions, int ScoredAlerts, bool AllMet,
    IReadOnlyList<ScorecardCriterion> Criteria, IReadOnlyList<ScorecardDay> Days, IReadOnlyList<string> Notes);

/// <summary>
/// TYPE: ObserveOnlyScorecard
/// PURPOSE: Scores the pass criteria approved by the operator 2026-12-14
/// (docs/Engineering/Observe-Only-Pass-Criteria-20261214.md). Changes no signal rule.
/// WHEN CALLED: By the scorecard endpoint and unit tests.
/// </summary>
public static class ObserveOnlyScorecard
{
    /// <summary>Criterion 1: counted sessions needed.</summary>
    public const int MinSessions = 20;
    /// <summary>Criterion 1: scored alerts needed.</summary>
    public const int MinAlerts = 150;
    /// <summary>Criterion 2: median of daily medians, percent.</summary>
    public const double MinTypicalPct = 0.20;
    /// <summary>Criterion 3: share of sessions with a positive median.</summary>
    public const double MinPositiveDayShare = 0.60;
    /// <summary>Criterion 6: Thinkorswim comparisons needed.</summary>
    public const int MinTosCompared = 20;
    /// <summary>Criterion 6: share that must match.</summary>
    public const double MinTosMatchShare = 0.90;
    /// <summary>The one horizon scored.</summary>
    public const string HorizonLabel = "60 min";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>PURPOSE: Reads the hand-kept review file; a missing file counts nothing. WHEN CALLED: Per request.</summary>
    public static ObserveOnlyReview ReadReview(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<ObserveOnlyReview>(File.ReadAllText(path), JsonOptions) ?? new([], 0, 0)
            : new([], 0, 0);

    /// <summary>PURPOSE: Middle value. WHEN CALLED: Per day and across days.</summary>
    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0;
    }

    /// <summary>
    /// METHOD: SpyChange
    /// PURPOSE: SPY's percent change over the alert's own minutes: the alert's 1m bar close to the close of the 60th
    /// measured minute. Null when either exact bar is missing.
    /// WHEN CALLED: Per scored alert.
    /// </summary>
    private static double? SpyChange(IReadOnlyDictionary<DateTimeOffset, MarketBar> spy, DateTimeOffset? barUtc, DateTimeOffset measuredFromUtc)
    {
        if (barUtc is null || !spy.TryGetValue(barUtc.Value.ToUniversalTime(), out var from) || from.Close <= 0 ||
            !spy.TryGetValue(measuredFromUtc.ToUniversalTime().AddMinutes(59), out var to))
            return null;
        return (to.Close - from.Close) / from.Close * 100.0;
    }

    /// <summary>
    /// METHOD: Score
    /// PURPOSE: First EXECUTION READY alert per symbol per counted session, 60 minutes later; a first alert without that
    /// exact bar is left out, never replaced by a later one.
    /// WHEN CALLED: Per request.
    /// </summary>
    public static ScorecardReport Score(ObserveOnlyReview review, IReadOnlyList<AlertOutcome> outcomes,
        IReadOnlyList<ReadyWatchAlert> alerts, IReadOnlyDictionary<string, IReadOnlyList<MarketBar>> spyByDate)
    {
        var counted = (review.CountedSessions ?? []).Distinct().ToHashSet(StringComparer.Ordinal);
        var barUtc = alerts.GroupBy(a => (a.Symbol, a.AlertedAtUtc)).ToDictionary(g => g.Key, g => g.First().BarUtc);
        var scored = outcomes.Where(o => o.Kind != ReadyOutcomeService.HotExtendedKind && o.Kind != ReadyOutcomeService.ExtensionWithheldKind && counted.Contains(o.SessionDate))
            .GroupBy(o => (o.SessionDate, o.Symbol)).Select(g => g.OrderBy(o => o.AlertedAtUtc).First())
            .Select(o => (Outcome: o, Change: o.Horizons.FirstOrDefault(h => h.Label == HorizonLabel)?.ChangePct))
            .Where(x => x.Change is not null).ToList();

        var days = scored.GroupBy(x => x.Outcome.SessionDate).OrderBy(g => g.Key).Select(g =>
        {
            var spy = (spyByDate.TryGetValue(g.Key, out var bars) ? bars : [])
                .GroupBy(b => b.Timestamp.ToUniversalTime()).ToDictionary(x => x.Key, x => x.First());
            var relative = new List<double>();
            foreach (var x in g)
            {
                var market = SpyChange(spy, barUtc.GetValueOrDefault((x.Outcome.Symbol, x.Outcome.AlertedAtUtc)), x.Outcome.MeasuredFromUtc);
                if (market is not null) relative.Add(x.Change!.Value - market.Value);
            }
            return new ScorecardDay(g.Key, g.Count(), Median(g.Select(x => x.Change!.Value)), g.Average(x => x.Change!.Value),
                relative.Count, relative.Count == 0 ? null : Median(relative));
        }).ToList();

        double? typical = days.Count == 0 ? null : Median(days.Select(d => d.MedianPct));
        double? positive = days.Count == 0 ? null : days.Count(d => d.MedianPct > 0) / (double)days.Count;
        double? average = days.Count == 0 ? null : days.Average(d => d.MeanPct);
        var relativeDays = days.Where(d => d.MedianMinusSpyPct is not null).Select(d => d.MedianMinusSpyPct!.Value).ToList();
        double? vsSpy = relativeDays.Count == 0 || relativeDays.Count < days.Count ? null : Median(relativeDays);

        static string Pct(double? v) => v is null ? "Data not found in sources" : (v > 0 ? "+" : "") + v.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "%";

        var criteria = new List<ScorecardCriterion>
        {
            new(1, "Sample size", $"{MinSessions} counted sessions and {MinAlerts} scored alerts",
                $"{counted.Count} sessions, {scored.Count} alerts", counted.Count >= MinSessions && scored.Count >= MinAlerts),
            new(2, "Typical result (median of daily medians)", "+0.20% or better", Pct(typical), typical is null ? null : typical >= MinTypicalPct),
            new(3, "Sessions with a positive median", "60% or more",
                days.Count == 0 ? "Data not found in sources" : $"{days.Count(d => d.MedianPct > 0)} of {days.Count}",
                positive is null ? null : positive >= MinPositiveDayShare),
            new(4, "Average including losses (mean of daily means)", "above zero", Pct(average), average is null ? null : average > 0),
            new(5, "Better than SPY over the same minutes", "above zero", Pct(vsSpy), vsSpy is null ? null : vsSpy > 0),
            new(6, "Matches the Thinkorswim 1-minute chart", $"{MinTosCompared} compared, 90% matching",
                $"{review.TosMatched} of {review.TosCompared} matched",
                review.TosCompared == 0 ? null : review.TosCompared >= MinTosCompared && review.TosMatched >= MinTosMatchShare * review.TosCompared)
        };
        var notes = new List<string>
        {
            "First EXECUTION READY alert per symbol per counted session, 60 minutes later, exact IEX bars. Alerts in the last hour have no 60-minute price and are not scored. No fills, spread, or fees.",
            "Passing lets you decide to end observe-only; it ends nothing by itself. History, not a trade instruction."
        };
        var missing = counted.Where(d => days.All(x => x.SessionDate != d)).OrderBy(d => d).ToList();
        if (missing.Count > 0) notes.Add("Counted sessions with no scored alert yet: " + string.Join(", ", missing) + ".");
        return new ScorecardReport(counted.Count, scored.Count, criteria.All(c => c.Met == true), criteria, days, notes);
    }
}

/// <summary>
/// TYPE: ObserveOnlyScorecardService
/// PURPOSE: Gathers the measured outcomes, the alerts, the review file and SPY 1m bars (kept in memory once a session
/// returns them) for the scorecard.
/// WHEN CALLED: By GET /api/market-data/ready-watch/scorecard.
/// </summary>
public sealed class ObserveOnlyScorecardService(ReadyOutcomeService outcomes, ReadyWatchStore alerts, string reviewPath,
    Func<string, DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<MarketBar>>> fetchOneMinute)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<MarketBar>> _spy = new();

    /// <summary>PURPOSE: Builds the report. A failed SPY request leaves criterion 5 unmeasured. WHEN CALLED: Per request.</summary>
    public async Task<ScorecardReport> GetAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        var measured = (await outcomes.GetReportAsync(nowUtc, ct)).Outcomes;
        var review = ObserveOnlyScorecard.ReadReview(reviewPath);
        var errors = new List<string>();
        foreach (var date in (review.CountedSessions ?? []).Distinct().Where(d => !_spy.ContainsKey(d)))
        {
            var close = ReadyOutcomeRules.SessionCloseUtc(date);
            if (close is null || nowUtc < close.Value + ReadyOutcomeRules.AfterClose) continue;
            try
            {
                var bars = await fetchOneMinute("SPY", close.Value.AddHours(-6.5), close.Value, ct);
                if (bars.Count > 0) _spy[date] = bars; else errors.Add($"SPY {date}: no bars returned; will retry.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException && !ct.IsCancellationRequested)
            {
                errors.Add($"SPY {date}: {ex.Message}");
            }
        }
        var report = ObserveOnlyScorecard.Score(review, measured, alerts.ReadAll(), _spy);
        return report with { Notes = [.. report.Notes, .. errors] };
    }
}
