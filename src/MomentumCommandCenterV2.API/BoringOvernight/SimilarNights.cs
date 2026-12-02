using System.Globalization;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: SimilarNightObservation
/// PURPOSE: One historical night with the features known at the buy close (trailing 20-night statistics and the previous
/// overnight move) and the next night's close-to-open return. Built only from consecutive sessions.
/// WHEN CALLED: Built by <see cref="SimilarNightsAnalyzer.BuildObservations"/>.
/// </summary>
public sealed record SimilarNightObservation(string Symbol, string BuyDate, double WinRate20Pct, double Average20, double Average5,
    double? PreviousPct, double NextPct);

/// <summary>
/// TYPE: SimilarNightsGroup
/// PURPOSE: Summary of a set of nights: count, win rate, mean, median and an approximate 95% range of the mean
/// (mean +/- 1.96 standard errors). Null statistics mean fewer than two nights; nothing is estimated.
/// WHEN CALLED: Part of <see cref="SimilarNightsResult"/>.
/// </summary>
public sealed record SimilarNightsGroup(int Nights, double? WinPct, double? MeanPct, double? MedianPct, double? MeanLowPct, double? MeanHighPct);

/// <summary>
/// TYPE: SimilarNightsResult
/// PURPOSE: What happened on past nights that looked like this one, against all nights, with the pattern spelled out and a
/// small-sample warning. Research only: it is history, never a forecast, never READY, never a trade instruction.
/// WHEN CALLED: Returned by GET /api/research/similar-nights.
/// </summary>
public sealed record SimilarNightsResult(string Pattern, SimilarNightsGroup Similar, SimilarNightsGroup All,
    int SymbolCount, string? FirstBuyDate, string? LastBuyDate, string SourceFile, string? Warning, string Disclaimer);

/// <summary>
/// TYPE: SimilarNightsAnalyzer
/// PURPOSE: Pure functions behind the "similar past nights" line (operator "Yes" 2026-12-02). A night is "similar" when it
/// has the same previous-overnight-move band (under 1%, 1% to under 3%, 3% or more, by absolute value) and the same READY
/// history-gate state (win rate at least 60%, 20-night average at least 0.10%, 5-night average above the 20-night average).
/// WHEN CALLED: By <see cref="SimilarNightsService"/> and unit tests.
/// </summary>
public static class SimilarNightsAnalyzer
{
    public const string Disclaimer = "History of similar past nights, not a forecast. Research only: not READY, not a quote, not a trade instruction.";

    /// <summary>PURPOSE: Previous-move band label, or null when the previous move is unknown. WHEN CALLED: When matching nights.</summary>
    public static string? PrevBand(double? previousPct) => previousPct switch
    {
        null => null,
        var v when double.IsNaN(v.Value) || double.IsInfinity(v.Value) => null,
        var v when Math.Abs(v.Value) < 1.0 => "under 1%",
        var v when Math.Abs(v.Value) < 3.0 => "1% to under 3%",
        _ => "3% or more"
    };

    /// <summary>PURPOSE: True when the three READY history gates would pass. WHEN CALLED: When matching nights.</summary>
    public static bool HistoryGatesPass(double winPct, double avg20, double avg5) => winPct >= 60 && avg20 >= 0.10 && avg5 > avg20;

    /// <summary>
    /// PURPOSE: Parses an export pairs.csv (Symbol, BuySessionDate, NextSessionDate, ..., ReturnPct) into rows, skipping
    /// malformed lines. WHEN CALLED: By the service and tests.
    /// </summary>
    public static IReadOnlyList<(string Symbol, string BuyDate, string NextDate, double ReturnPct)> ParsePairsCsv(IEnumerable<string> lines)
    {
        var rows = new List<(string, string, string, double)>();
        var header = true;
        foreach (var raw in lines)
        {
            var line = raw.TrimStart('﻿');
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (header) { header = false; continue; }
            var parts = line.Split(',').Select(p => p.Trim().Trim('"')).ToArray();
            if (parts.Length < 8) continue;
            if (!double.TryParse(parts[7], NumberStyles.Float, CultureInfo.InvariantCulture, out var ret) || !double.IsFinite(ret)) continue;
            rows.Add((parts[0].ToUpperInvariant(), parts[1], parts[2], ret));
        }
        return rows;
    }

    /// <summary>
    /// PURPOSE: Builds observations: for each symbol, every night with 20 consecutive trailing nights (each pair's next
    /// session is the following pair's buy session) and a consecutive next night. Pairs across gaps are never joined.
    /// WHEN CALLED: Once per loaded pairs file.
    /// </summary>
    public static IReadOnlyList<SimilarNightObservation> BuildObservations(IEnumerable<(string Symbol, string BuyDate, string NextDate, double ReturnPct)> pairs)
    {
        var result = new List<SimilarNightObservation>();
        foreach (var group in pairs.GroupBy(p => p.Symbol))
        {
            var list = group.OrderBy(p => p.BuyDate, StringComparer.Ordinal).ToArray();
            for (var i = 19; i < list.Length - 1; i++)
            {
                if (list[i].NextDate != list[i + 1].BuyDate) continue;
                var consecutive = true;
                for (var k = i - 19; k < i; k++) if (list[k].NextDate != list[k + 1].BuyDate) { consecutive = false; break; }
                if (!consecutive) continue;
                var window = list.Skip(i - 19).Take(20).Select(p => p.ReturnPct).ToArray();
                var win = window.Count(v => v > 0) / 20.0 * 100.0;
                var avg5 = window.Skip(15).Average();
                // Features come from the 20 nights ending with pair i (the overnight move completed this morning); the predicted
                // night is pair i + 1, whose buy session is recorded as the observation's date.
                result.Add(new SimilarNightObservation(group.Key, list[i + 1].BuyDate, win, window.Average(), avg5, list[i].ReturnPct, list[i + 1].ReturnPct));
            }
        }
        return result;
    }

    /// <summary>PURPOSE: Count, win rate, mean, median and approximate 95% range of next-night returns. WHEN CALLED: For the similar set and for all nights.</summary>
    public static SimilarNightsGroup Summarize(IReadOnlyList<double> returns)
    {
        if (returns.Count == 0) return new SimilarNightsGroup(0, null, null, null, null, null);
        var mean = returns.Average();
        var sorted = returns.OrderBy(v => v).ToArray();
        var median = sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0;
        var win = returns.Count(v => v > 0) * 100.0 / returns.Count;
        if (returns.Count < 2) return new SimilarNightsGroup(returns.Count, win, mean, median, null, null);
        var sd = Math.Sqrt(returns.Sum(v => (v - mean) * (v - mean)) / (returns.Count - 1));
        var se = sd / Math.Sqrt(returns.Count);
        return new SimilarNightsGroup(returns.Count, win, mean, median, mean - 1.96 * se, mean + 1.96 * se);
    }

    /// <summary>
    /// PURPOSE: Finds the nights that match the query's previous-move band and history-gate state and summarizes them.
    /// Returns null when the previous move or any history number is missing or not finite (no estimate).
    /// WHEN CALLED: By the service.
    /// </summary>
    public static SimilarNightsResult? Query(IReadOnlyList<SimilarNightObservation> observations, double winRatePct, double average20,
        double average5, double? previousPct, string sourceFile)
    {
        var band = PrevBand(previousPct);
        if (band is null || !double.IsFinite(winRatePct) || !double.IsFinite(average20) || !double.IsFinite(average5) || observations.Count == 0)
            return null;
        var gates = HistoryGatesPass(winRatePct, average20, average5);
        var similar = observations.Where(o => PrevBand(o.PreviousPct) == band && HistoryGatesPass(o.WinRate20Pct, o.Average20, o.Average5) == gates)
            .Select(o => o.NextPct).ToArray();
        var group = Summarize(similar);
        var all = Summarize(observations.Select(o => o.NextPct).ToArray());
        var pattern = $"previous overnight move {band}; READY history gates (win rate 60%+, 20-night average 0.10%+, 5-night above 20-night) " +
                      (gates ? "pass" : "do not all pass");
        var warning = group.Nights < 30
            ? $"Only {group.Nights} similar nights: too few to read anything into."
            : group.MeanLowPct is <= 0 && group.MeanHighPct is >= 0 ? "The 95% range of the mean includes zero: no clear difference from a flat night." : null;
        return new SimilarNightsResult(pattern, group, all, observations.Select(o => o.Symbol).Distinct().Count(),
            observations.Min(o => o.BuyDate), observations.Max(o => o.BuyDate), sourceFile, warning, Disclaimer);
    }
}

/// <summary>
/// TYPE: SimilarNightsService
/// PURPOSE: Loads the newest overnight-history export's pairs.csv (the file the History export button writes, under
/// &lt;DataRoot&gt;\overnight-history\&lt;UTC stamp&gt;), caches the observations until the file changes, and answers similar-night queries.
/// WHEN CALLED: By GET /api/research/similar-nights.
/// </summary>
public sealed class SimilarNightsService(string dataRoot)
{
    private readonly object _lock = new();
    private string? _loadedPath; private DateTime _loadedWrite; private IReadOnlyList<SimilarNightObservation> _observations = Array.Empty<SimilarNightObservation>();

    /// <summary>
    /// METHOD: QueryAsync
    /// PURPOSE: Answers one query; returns null when no export exists or an input is missing.
    /// WHEN CALLED: By the API route.
    /// </summary>
    public SimilarNightsResult? Query(double winRatePct, double average20, double average5, double? previousPct)
    {
        var folder = Path.Combine(dataRoot, "overnight-history");
        if (!Directory.Exists(folder)) return null;
        var newest = Directory.EnumerateDirectories(folder).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .Select(d => Path.Combine(d, "pairs.csv")).FirstOrDefault(File.Exists);
        if (newest is null) return null;
        var write = File.GetLastWriteTimeUtc(newest);
        lock (_lock)
        {
            if (_loadedPath != newest || _loadedWrite != write)
            {
                _observations = SimilarNightsAnalyzer.BuildObservations(SimilarNightsAnalyzer.ParsePairsCsv(File.ReadLines(newest)));
                _loadedPath = newest; _loadedWrite = write;
            }
            return SimilarNightsAnalyzer.Query(_observations, winRatePct, average20, average5, previousPct,
                Path.GetFileName(Path.GetDirectoryName(newest)!) + "/pairs.csv");
        }
    }
}
