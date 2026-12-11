using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: GainerSighting
/// PURPOSE: One symbol on Alpaca's top-gainers list (movers screener, consolidated SIP-based percent change) at one
/// snapshot, as saved in the scanner discovery log.
/// WHEN CALLED: Read by <see cref="DayWinnersReader"/>; consumed by <see cref="DayWinnersRules"/>.
/// </summary>
public sealed record GainerSighting(string Symbol, DateTimeOffset At, double PercentChange, double Price);

/// <summary>
/// TYPE: DayWinnerRow
/// PURPOSE: One of the day's winners and what MCC did with it. Verdict is the furthest MCC got: READY alert, Hot-extended
/// alert (HOT · EXTENDED, not READY), Extended (READY withheld), Assessed (never READY), Flagged (not assessed), Scanned
/// (not flagged), or Not scanned.
/// SkipReason says why a Scanned-not-flagged or Not-scanned winner was skipped (null for other verdicts).
/// ReadyToPeakPct compares an IEX READY price with a consolidated peak price, so it is approximate.
/// WHEN CALLED: Part of <see cref="DayWinnersReport"/>.
/// </summary>
public sealed record DayWinnerRow(string Symbol, double PeakPct, DateTimeOffset PeakAtUtc, double PeakPrice,
    double LastSeenPct, DateTimeOffset LastSeenAtUtc, DateTimeOffset FirstListedUtc, DateTimeOffset? ScannedAtUtc,
    DateTimeOffset? FlaggedAtUtc, string? FlaggedTags, int? HotPeak, IReadOnlyList<string> StatesSeen,
    DateTimeOffset? ReadyAtUtc, double? ReadyPrice, double? ReadyToPeakPct, DateTimeOffset? ExtendedAtUtc,
    double? ExtendedPeakAtr, string Verdict, DateTimeOffset? HotExtendedAtUtc = null, string? SkipReason = null);

/// <summary>
/// TYPE: DayWinnersReport
/// PURPOSE: The End of Day check that MCC caught the Day's Winners (operator request 2026-12-07). History only: not a
/// signal, a quote, or a trade instruction.
/// WHEN CALLED: Returned by GET /api/market-data/day-winners.
/// </summary>
public sealed record DayWinnersReport(string Date, bool Provisional, int Snapshots, DateTimeOffset? FirstSnapshotUtc,
    DateTimeOffset? LastSnapshotUtc, int DistinctListed, IReadOnlyList<string> NotRanked,
    IReadOnlyList<DayWinnerRow> Winners, IReadOnlyList<KeyValuePair<string, int>> VerdictCounts, string Source);

/// <summary>
/// TYPE: DayWinnersRules
/// PURPOSE: Pure rules: rank the day's gainers by their peak percent change, set aside warrants, rights and units
/// (never silently dropped), and join each winner to MCC's own logs.
/// WHEN CALLED: By <see cref="DayWinnersService"/> and unit tests.
/// </summary>
public static partial class DayWinnersRules
{
    /// <summary>Verdicts from best to worst; the order is also the order of the summary.</summary>
    public static readonly IReadOnlyList<string> Verdicts =
    [
        "READY alert", "Hot-extended alert", "Extended, READY withheld", "Assessed, never READY", "Flagged, not assessed", "Scanned, not flagged", "Not scanned"
    ];

    [GeneratedRegex(@"^[A-Z]{4,}[WRU]$|\.(WS|WT|W|U|R|RT)$")]
    private static partial Regex NonCommonPattern();

    [GeneratedRegex(@"1M is ([\d.]+) ATR from VWAP")]
    private static partial Regex ExtensionPattern();

    /// <summary>
    /// METHOD: IsNonCommon
    /// PURPOSE: True for a warrant, right, or unit by symbol pattern (five or more letters ending in W, R, or U, or a
    /// .WS/.U/.R style suffix). A pattern only: the symbol is listed under "not ranked", never hidden.
    /// WHEN CALLED: Per symbol.
    /// </summary>
    public static bool IsNonCommon(string symbol) => NonCommonPattern().IsMatch(symbol.ToUpperInvariant());

    /// <summary>The widest last-price range of any scan study; 5m bars are fetched only inside it.</summary>
    private const double ScanFloorPrice = 3.0, ScanCapPrice = 501.0;

    /// <summary>
    /// METHOD: SkipReason
    /// PURPOSE: Why a winner was never flagged, using only what is recorded: the day's lowest and highest sighted price
    /// against the scan price range. The scan log does not store failed study conditions, so nothing else is guessed.
    /// WHEN CALLED: For rows with verdict Scanned-not-flagged or Not-scanned.
    /// </summary>
    public static string SkipReason(double lowPrice, double highPrice, bool wasScanned)
    {
        var inv = CultureInfo.InvariantCulture;
        if (highPrice < ScanFloorPrice) return string.Format(inv, "Under $3 all day (highest seen ${0:0.00##}): no study evaluates it", highPrice);
        if (lowPrice > ScanCapPrice) return string.Format(inv, "Over $501 all day (lowest seen ${0:0.00}): no study evaluates it", lowPrice);
        if (!wasScanned) return "In no scan run that day; why is not recorded";
        if (lowPrice < ScanFloorPrice) return "Below $3 for part of the day; otherwise the failed condition is not recorded";
        return "In the price range; the failed study condition is not recorded";
    }

    /// <summary>
    /// METHOD: Build
    /// PURPOSE: The top <paramref name="top"/> common-stock winners by peak percent change, each joined to the scan log
    /// (scanned, flagged, Hot peak), the signal log (states, READY, extension withheld) and the watcher alerts.
    /// WHEN CALLED: Once per report.
    /// </summary>
    public static DayWinnersReport Build(DateOnly date, IReadOnlyList<GainerSighting> sightings,
        IReadOnlyList<AutoScanLogEntry> scans, IReadOnlyList<LiveSignalLogEntry> signals,
        IReadOnlyList<ReadyWatchAlert> alerts, int top, bool provisional, IReadOnlyList<HotExtendedAlert>? hotExtended = null)
    {
        var bySymbol = sightings.GroupBy(s => s.Symbol, StringComparer.OrdinalIgnoreCase).ToList();
        var notRanked = bySymbol.Where(g => IsNonCommon(g.Key)).Select(g => g.Key.ToUpperInvariant()).OrderBy(s => s, StringComparer.Ordinal).ToList();
        var ranked = bySymbol.Where(g => !IsNonCommon(g.Key))
            .Select(g => (Symbol: g.Key.ToUpperInvariant(), Peak: g.MaxBy(s => s.PercentChange)!, Last: g.MaxBy(s => s.At)!, First: g.Min(s => s.At),
                Low: g.Min(s => s.Price), High: g.Max(s => s.Price)))
            .OrderByDescending(x => x.Peak.PercentChange).ThenBy(x => x.Symbol, StringComparer.Ordinal).Take(Math.Clamp(top, 1, 100)).ToList();

        var day = scans.Where(s => s.SessionDate == date).OrderBy(s => s.CompletedAtUtc).ToList();
        var scanned = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        var flagged = new Dictionary<string, (DateTimeOffset At, string? Tags)>(StringComparer.OrdinalIgnoreCase);
        var hot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in day)
        {
            foreach (var symbol in run.Universe) scanned.TryAdd(symbol, run.CompletedAtUtc);
            foreach (var symbol in run.Flagged) flagged.TryAdd(symbol, (run.CompletedAtUtc, run.FlaggedTags.GetValueOrDefault(symbol)));
            if (run.FlaggedHot is null) continue;
            foreach (var (symbol, log) in run.FlaggedHot)
                if (log.Score is { } score) hot[symbol] = Math.Max(hot.GetValueOrDefault(symbol), score);
        }

        var signalsBySymbol = signals.GroupBy(s => s.Observation.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Observation.EvaluatedAtUtc).ToList(), StringComparer.OrdinalIgnoreCase);
        var alertsBySymbol = alerts.GroupBy(a => a.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => a.AlertedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

        var hotBySymbol = (hotExtended ?? []).GroupBy(a => a.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Min(a => a.AlertedAtUtc), StringComparer.OrdinalIgnoreCase);

        var rows = new List<DayWinnerRow>();
        foreach (var (symbol, peak, last, first, low, high) in ranked)
        {
            signalsBySymbol.TryGetValue(symbol, out var entries);
            entries ??= [];
            var states = entries.Select(e => e.Observation.State ?? e.Observation.EvaluationStatus).Distinct().ToList();

            DateTimeOffset? readyAt = null; double? readyPrice = null;
            var readyEntry = entries.FirstOrDefault(e => e.Observation.State == "EXECUTION READY");
            if (readyEntry is not null) { readyAt = readyEntry.Observation.EvaluatedAtUtc; readyPrice = (double?)readyEntry.Observation.LastClose; }
            if (alertsBySymbol.TryGetValue(symbol, out var alert) && (readyAt is null || alert.AlertedAtUtc < readyAt))
            { readyAt = alert.AlertedAtUtc; readyPrice = alert.LastClose; }

            DateTimeOffset? extendedAt = null; double? extendedPeak = null;
            foreach (var e in entries.Where(e => e.Observation.State == "PREPARE TO BUY"))
            {
                var match = ExtensionPattern().Match(e.Observation.Reason ?? "");
                if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var atr)) continue;
                extendedAt ??= e.Observation.EvaluatedAtUtc;
                extendedPeak = Math.Max(extendedPeak ?? 0, atr);
            }

            DateTimeOffset? hotExtendedAt = hotBySymbol.TryGetValue(symbol, out var hx) ? hx : null;
            var verdict = readyAt is not null ? Verdicts[0] : hotExtendedAt is not null ? Verdicts[1] : extendedAt is not null ? Verdicts[2]
                : entries.Count > 0 ? Verdicts[3] : flagged.ContainsKey(symbol) ? Verdicts[4] : scanned.ContainsKey(symbol) ? Verdicts[5] : Verdicts[6];
            rows.Add(new DayWinnerRow(symbol, peak.PercentChange, peak.At, peak.Price, last.PercentChange, last.At, first,
                scanned.TryGetValue(symbol, out var s1) ? s1 : null,
                flagged.TryGetValue(symbol, out var f) ? f.At : null, flagged.TryGetValue(symbol, out var f2) ? f2.Tags : null,
                hot.TryGetValue(symbol, out var h) ? h : null, states, readyAt, readyPrice,
                readyPrice is > 0 ? (peak.Price - readyPrice.Value) / readyPrice.Value * 100.0 : null, extendedAt, extendedPeak, verdict, hotExtendedAt,
                verdict == Verdicts[5] || verdict == Verdicts[6] ? SkipReason(low, high, scanned.ContainsKey(symbol)) : null));
        }

        var counts = Verdicts.Select(v => new KeyValuePair<string, int>(v, rows.Count(r => r.Verdict == v))).ToList();
        var times = sightings.Select(s => s.At).ToList();
        return new DayWinnersReport(date.ToString("yyyy-MM-dd"), provisional, times.Select(t => t.UtcTicks).Distinct().Count(),
            times.Count == 0 ? null : times.Min(), times.Count == 0 ? null : times.Max(), bySymbol.Count, notRanked, rows, counts,
            "Alpaca movers top-50 gainers saved every 30 s (consolidated percent change), regular session only");
    }
}

/// <summary>
/// TYPE: DayWinnersReader
/// PURPOSE: Reads the day's gainer sightings from the scanner discovery log without locking it, skipping damaged lines.
/// WHEN CALLED: By <see cref="DayWinnersService"/>.
/// </summary>
public static class DayWinnersReader
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>
    /// METHOD: ReadGainers
    /// PURPOSE: Every top-gainers sighting inside the regular session (09:30 to 16:00 ET, inclusive) of an Eastern date.
    /// WHEN CALLED: Per report.
    /// </summary>
    public static List<GainerSighting> ReadGainers(string path, DateOnly date)
    {
        var result = new List<GainerSighting>();
        if (!File.Exists(path)) return result;
        var text = date.ToString("yyyy-MM-dd");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (!line.Contains("ALPACA_TOP_GAINERS", StringComparison.Ordinal) || !line.Contains(text, StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var discovery = doc.RootElement.GetProperty("discovery");
                if (discovery.GetProperty("scannerGroup").GetString() != "ALPACA_TOP_GAINERS") continue;
                var at = discovery.GetProperty("observedAt").GetDateTimeOffset();
                var local = TimeZoneInfo.ConvertTime(at, Eastern);
                if (DateOnly.FromDateTime(local.DateTime) != date || local.TimeOfDay < new TimeSpan(9, 30, 0) || local.TimeOfDay > new TimeSpan(16, 0, 0)) continue;
                var fields = discovery.GetProperty("rawFields");
                if (!double.TryParse(fields.GetProperty("percent_change").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) ||
                    !double.TryParse(fields.GetProperty("price").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var price)) continue;
                result.Add(new GainerSighting(discovery.GetProperty("symbol").GetString()!.ToUpperInvariant(), at, pct, price));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { /* skipped, never repaired */ }
        }
        return result;
    }
}

/// <summary>
/// TYPE: DayWinnersService
/// PURPOSE: Builds the report from MCC's own logs (no provider request). A finished session is kept for the life of
/// the process; today's report is rebuilt after 60 seconds and marked provisional until the session has closed.
/// WHEN CALLED: By GET /api/market-data/day-winners.
/// </summary>
public sealed class DayWinnersService(string discoveryPath, Func<CancellationToken, Task<IReadOnlyList<AutoScanLogEntry>>> readScans,
    LiveSignalLogStore signals, ReadyWatchStore watcher)
{
    private readonly Dictionary<(DateOnly Date, int Top), (DateTimeOffset At, DayWinnersReport Report)> _cache = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>PURPOSE: The report for one Eastern date. WHEN CALLED: Per request; calls do not overlap.</summary>
    public async Task<DayWinnersReport> GetAsync(DateOnly date, int top, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var close = ReadyOutcomeRules.SessionCloseUtc(date.ToString("yyyy-MM-dd"));
            var provisional = close is null || nowUtc < close.Value + TimeSpan.FromMinutes(1);
            if (_cache.TryGetValue((date, top), out var cached) && (!cached.Report.Provisional || nowUtc - cached.At < TimeSpan.FromSeconds(60)))
                return cached.Report;
            var sightings = await Task.Run(() => DayWinnersReader.ReadGainers(discoveryPath, date), ct);
            var report = DayWinnersRules.Build(date, sightings, await readScans(ct), await signals.ReadAsync(date, null, ct),
                watcher.ReadAll().Where(a => a.SessionDate == date.ToString("yyyy-MM-dd")).ToList(), top, provisional,
                watcher.ReadAllHotExtended().Where(a => a.SessionDate == date.ToString("yyyy-MM-dd")).ToList());
            _cache[(date, top)] = (nowUtc, report);
            return report;
        }
        finally { _gate.Release(); }
    }
}
