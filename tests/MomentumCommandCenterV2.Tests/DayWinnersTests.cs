using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: DayWinnersTests
/// PURPOSE: Verifies the End of Day Day's Winners report: ranking, warrants set aside, MCC verdict tiers, and reading
/// the discovery log.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class DayWinnersTests
{
    private static readonly DateOnly Day = new(2026, 12, 4);

    private static DateTimeOffset At(string time) => DateTimeOffset.Parse("2026-12-04T" + time + "Z");

    private static GainerSighting Seen(string symbol, string time, double pct, double price = 10) => new(symbol, At(time), pct, price);

    private static AutoScanLogEntry Scan(string time, string[] universe, string[] flagged, int? hot = null) =>
        new(At(time), Day, true, "COMPLETED", universe, flagged, flagged.ToDictionary(s => s, _ => "2A"),
            hot is null ? null : flagged.ToDictionary(s => s, _ => new AutoScanHotLog("HOT-0.1", hot, 10, 2, 1, 5, 1000)));

    private static LiveSignalLogEntry Signal(string symbol, string time, string state, string reason = "", decimal close = 10) =>
        new(At(time), "CHANGED", null, new LiveSignalObservation(symbol, At(time), "EVALUATED", state, state == "EXECUTION READY", null, 6, true,
            close, 15, 15, At(time), At(time), "iex", reason));

    /// <summary>PURPOSE: Warrants, rights and units are named, not ranked. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData("PARAW", true)]
    [InlineData("SCQCR", true)]
    [InlineData("ABCDU", true)]
    [InlineData("MTAL.WS", true)]
    [InlineData("BRK.B", false)]
    [InlineData("SXTC", false)]
    [InlineData("TTD", false)]
    public void WarrantsRightsAndUnitsAreRecognisedByPattern(string symbol, bool expected) =>
        Assert.Equal(expected, DayWinnersRules.IsNonCommon(symbol));

    /// <summary>PURPOSE: Peak ranking, last seen, and the set-aside list. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void WinnersAreRankedByPeakAndWarrantsAreListedSeparately()
    {
        var sightings = new[]
        {
            Seen("AAA", "15:00:00", 50), Seen("AAA", "16:00:00", 120, 22), Seen("AAA", "18:00:00", 80),
            Seen("BBB", "15:00:00", 90), Seen("CCCCW", "15:00:00", 400)
        };

        var report = DayWinnersRules.Build(Day, sightings, [], [], [], 25, false);

        Assert.Equal(["AAA", "BBB"], report.Winners.Select(w => w.Symbol));
        Assert.Equal(120, report.Winners[0].PeakPct);
        Assert.Equal(22, report.Winners[0].PeakPrice);
        Assert.Equal(80, report.Winners[0].LastSeenPct);
        Assert.Equal(["CCCCW"], report.NotRanked);
        Assert.Equal(3, report.DistinctListed);
        Assert.Equal(2, report.Winners.Count(w => w.Verdict == "Not scanned"));
    }

    /// <summary>PURPOSE: Each verdict tier from the logs. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void VerdictIsTheFurthestMccGot()
    {
        var sightings = new[]
        {
            Seen("RDY", "15:00:00", 100), Seen("EXT", "15:00:00", 90), Seen("ASS", "15:00:00", 80),
            Seen("FLG", "15:00:00", 70), Seen("SCN", "15:00:00", 60), Seen("NON", "15:00:00", 50)
        };
        var scans = new[] { Scan("15:05:00", ["RDY", "EXT", "ASS", "FLG", "SCN"], ["RDY", "EXT", "ASS", "FLG"], 88) };
        var signals = new[]
        {
            Signal("RDY", "15:10:00", "EXECUTION READY", "", 11),
            Signal("EXT", "15:10:00", "PREPARE TO BUY", "Entry conditions met, but 1M is 5.20 ATR from VWAP (entry block 2.00); EXECUTION READY withheld."),
            Signal("EXT", "15:12:00", "PREPARE TO BUY", "Entry conditions met, but 1M is 9.75 ATR from VWAP (entry block 2.00); EXECUTION READY withheld."),
            Signal("ASS", "15:10:00", "WAIT")
        };

        var report = DayWinnersRules.Build(Day, sightings, scans, signals, [], 25, false);
        var verdicts = report.Winners.ToDictionary(w => w.Symbol, w => w.Verdict);

        Assert.Equal("READY alert", verdicts["RDY"]);
        Assert.Equal("Extended, READY withheld", verdicts["EXT"]);
        Assert.Equal("Assessed, never READY", verdicts["ASS"]);
        Assert.Equal("Flagged, not assessed", verdicts["FLG"]);
        Assert.Equal("Scanned, not flagged", verdicts["SCN"]);
        Assert.Equal("Not scanned", verdicts["NON"]);
        Assert.Equal(9.75, report.Winners.Single(w => w.Symbol == "EXT").ExtendedPeakAtr);
        Assert.Equal(88, report.Winners.Single(w => w.Symbol == "RDY").HotPeak);
        Assert.Equal(6, report.VerdictCounts.Sum(c => c.Value));
        Assert.Equal(7, report.VerdictCounts.Count);
    }

    /// <summary>PURPOSE: A HOT · EXTENDED alert is its own tier, below READY. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void HotExtendedAlertIsItsOwnTierBelowReady()
    {
        var hot = new HotExtendedAlert("2026-12-04", At("15:20:00"), "AAA", 10.0, At("15:19:00"), 6.5, 82, null);
        var ready = new ReadyWatchAlert("2026-12-04", At("15:30:00"), "BBB", 10.0, null, null, null, null, []);
        var sightings = new[] { Seen("AAA", "16:00:00", 100), Seen("BBB", "16:00:00", 90), Seen("CCC", "16:00:00", 80) };

        var report = DayWinnersRules.Build(Day, sightings, [], [], [ready], 25, false, [hot, hot with { Symbol = "BBB" }]);
        var verdicts = report.Winners.ToDictionary(w => w.Symbol, w => w.Verdict);

        Assert.Equal("Hot-extended alert", verdicts["AAA"]);
        Assert.Equal("READY alert", verdicts["BBB"]);
        Assert.Equal("Not scanned", verdicts["CCC"]);
        Assert.Equal(At("15:20:00"), report.Winners.Single(w => w.Symbol == "AAA").HotExtendedAtUtc);
    }

    /// <summary>PURPOSE: A watcher alert counts as READY and the earliest one wins. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void WatcherAlertCountsAsReadyAndShowsHowMuchWasLeft()
    {
        var alert = new ReadyWatchAlert("2026-12-04", At("15:20:00"), "AAA", 10.0, At("15:19:00"), 0.3, null, null, []);
        var sightings = new[] { Seen("AAA", "16:00:00", 100, 12.5) };

        var row = DayWinnersRules.Build(Day, sightings, [], [], [alert], 25, false).Winners.Single();

        Assert.Equal("READY alert", row.Verdict);
        Assert.Equal(25.0, row.ReadyToPeakPct!.Value, 6);
    }

    /// <summary>PURPOSE: Only regular-session gainer lines for the date are read; bad lines are skipped. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ReaderKeepsRegularSessionGainersOfTheDateOnly()
    {
        string Line(string group, string observed, string symbol, string pct) =>
            $"{{\"discovery\":{{\"symbol\":\"{symbol}\",\"scannerGroup\":\"{group}\",\"observedAt\":\"{observed}\",\"rawFields\":{{\"change\":\"1\",\"percent_change\":\"{pct}\",\"price\":\"4.5\"}}}}}}";
        var path = Path.Combine(Path.GetTempPath(), "mcc-gainers-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            File.WriteAllLines(path,
            [
                Line("ALPACA_TOP_GAINERS", "2026-12-04T14:31:06+00:00", "KEEP", "12.5"),
                Line("ALPACA_TOP_GAINERS", "2026-12-04T21:00:00+00:00", "KEEP2", "13.5"),
                Line("ALPACA_TOP_GAINERS", "2026-12-04T14:00:00+00:00", "PRE", "20"),
                Line("ALPACA_TOP_GAINERS", "2026-12-04T21:05:00+00:00", "POST", "20"),
                Line("ALPACA_TOP_LOSERS", "2026-12-04T15:00:00+00:00", "LOSE", "-20"),
                Line("ALPACA_TOP_GAINERS", "2026-12-03T15:00:00+00:00", "OLD", "20"),
                "not json 2026-12-04 ALPACA_TOP_GAINERS"
            ]);

            var read = DayWinnersReader.ReadGainers(path, Day);

            Assert.Equal(["KEEP", "KEEP2"], read.Select(x => x.Symbol));
            Assert.Equal(12.5, read[0].PercentChange);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The skip reason names the price range only when every sighted price is outside it, and otherwise says the failed condition is not recorded.</summary>
    [Fact]
    public void SkipReason_UsesOnlyRecordedPrices()
    {
        Assert.StartsWith("Under $3 all day (highest seen $2.39)", DayWinnersRules.SkipReason(0.9, 2.39, true));
        Assert.StartsWith("Over $501 all day", DayWinnersRules.SkipReason(600, 700, true));
        Assert.StartsWith("In no scan run", DayWinnersRules.SkipReason(5, 6, false));
        Assert.StartsWith("Below $3 for part", DayWinnersRules.SkipReason(2, 4, true));
        Assert.EndsWith("not recorded", DayWinnersRules.SkipReason(20, 25, true));
    }
}
