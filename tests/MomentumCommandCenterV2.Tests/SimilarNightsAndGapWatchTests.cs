using MomentumCommandCenterV2.API.BoringOvernight;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: SimilarNightsAndGapWatchTests
/// PURPOSE: Verifies the pure rules of the "similar past nights" research line and the pre-market gap watch.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class SimilarNightsAndGapWatchTests
{
    private static string Date(int index) => new DateTime(2026, 1, 1).AddDays(index).ToString("yyyy-MM-dd");

    /// <summary>Builds n consecutive synthetic pairs for one symbol with the given returns (cycled).</summary>
    private static List<(string Symbol, string BuyDate, string NextDate, double ReturnPct)> Pairs(string symbol, int n, params double[] returns) =>
        Enumerable.Range(0, n).Select(i => (symbol, Date(i), Date(i + 1), returns[i % returns.Length])).ToList();

    /// <summary>Observations need 20 trailing consecutive pairs and a next night; a missing session breaks the chain.</summary>
    [Fact]
    public void BuildObservations_NeedsConsecutiveTwentyNightsAndANextNight()
    {
        var straight = Pairs("AAA", 25, 0.5, -0.2);
        Assert.Equal(25 - 20, SimilarNightsAnalyzer.BuildObservations(straight).Count);

        var gapped = Pairs("AAA", 25, 0.5, -0.2);
        gapped[10] = ("AAA", Date(10), Date(12), 0.5); // next session skips a day: the chain breaks at 10
        gapped[11] = ("AAA", Date(13), Date(14), -0.2);
        Assert.True(SimilarNightsAnalyzer.BuildObservations(gapped).Count < 5);
    }

    /// <summary>The previous-move band uses the absolute value; unknown or non-finite moves have no band.</summary>
    [Theory]
    [InlineData(0.4, "under 1%")]
    [InlineData(-0.99, "under 1%")]
    [InlineData(1.0, "1% to under 3%")]
    [InlineData(-2.99, "1% to under 3%")]
    [InlineData(3.0, "3% or more")]
    [InlineData(-7.5, "3% or more")]
    public void PrevBand_UsesAbsoluteValue(double previous, string expected) => Assert.Equal(expected, SimilarNightsAnalyzer.PrevBand(previous));

    /// <summary>Missing or non-finite previous move gives no band.</summary>
    [Fact]
    public void PrevBand_UnknownHasNoBand()
    {
        Assert.Null(SimilarNightsAnalyzer.PrevBand(null));
        Assert.Null(SimilarNightsAnalyzer.PrevBand(double.NaN));
    }

    /// <summary>Summary statistics: count, win rate, mean, median and a range that brackets the mean; a single night has no range.</summary>
    [Fact]
    public void Summarize_ComputesStatsAndNoRangeForOneNight()
    {
        var g = SimilarNightsAnalyzer.Summarize(new[] { 1.0, -1.0, 2.0, 0.0 });
        Assert.Equal(4, g.Nights);
        Assert.Equal(50.0, g.WinPct);
        Assert.Equal(0.5, g.MeanPct);
        Assert.Equal(0.5, g.MedianPct);
        Assert.True(g.MeanLowPct < g.MeanPct && g.MeanPct < g.MeanHighPct);

        var one = SimilarNightsAnalyzer.Summarize(new[] { 0.7 });
        Assert.Equal(1, one.Nights);
        Assert.Null(one.MeanLowPct);
        Assert.Equal(0, SimilarNightsAnalyzer.Summarize(Array.Empty<double>()).Nights);
    }

    /// <summary>A query matches on band and gate state, warns about small samples, and fails closed on missing inputs.</summary>
    [Fact]
    public void Query_MatchesBandAndGates_WarnsOnSmallSample_FailsClosed()
    {
        var obs = SimilarNightsAnalyzer.BuildObservations(Pairs("AAA", 40, 0.5, -0.2, 0.3));
        var result = SimilarNightsAnalyzer.Query(obs, 70, 0.6, 1.0, 0.4, "test/pairs.csv");
        Assert.NotNull(result);
        Assert.Contains("under 1%", result!.Pattern);
        Assert.Equal(obs.Count, result.All.Nights);
        Assert.NotNull(result.Disclaimer);
        Assert.Contains("not a forecast", result.Disclaimer, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Only ", result.Warning);

        Assert.Null(SimilarNightsAnalyzer.Query(obs, 70, 0.6, 1.0, null, "x"));
        Assert.Null(SimilarNightsAnalyzer.Query(obs, double.NaN, 0.6, 1.0, 0.4, "x"));
        Assert.Null(SimilarNightsAnalyzer.Query(Array.Empty<SimilarNightObservation>(), 70, 0.6, 1.0, 0.4, "x"));
    }

    /// <summary>The CSV parser reads the export layout (BOM, quotes), skips malformed lines.</summary>
    [Fact]
    public void ParsePairsCsv_ReadsExportLayoutAndSkipsBadLines()
    {
        var rows = SimilarNightsAnalyzer.ParsePairsCsv(new[]
        {
            "﻿\"Symbol\",\"BuySessionDate\",\"NextSessionDate\",\"BuyWeekday\",\"CalendarGapDays\",\"BuyClose\",\"NextOpen\",\"ReturnPct\",\"Feed\"",
            "\"IQV\",\"2024-12-03\",\"2024-12-04\",\"Tuesday\",\"1\",\"200.58\",\"201.4\",\"0.408814\",\"sip\"",
            "\"BAD\",\"2024-12-03\",\"2024-12-04\",\"Tuesday\",\"1\",\"1\",\"1\",\"not-a-number\",\"sip\"",
            "short,line"
        });
        Assert.Single(rows);
        Assert.Equal(("IQV", "2024-12-03", "2024-12-04", 0.408814), rows[0]);
    }

    /// <summary>Session labels follow the Eastern clock (winter: UTC-5).</summary>
    [Theory]
    [InlineData("2026-12-02T09:00:00Z", "PRE_MARKET")]  // 04:00 ET is 09:00 UTC in winter: pre-market starts
    [InlineData("2026-12-02T08:59:00Z", "CLOSED")]
    [InlineData("2026-12-02T12:00:00Z", "PRE_MARKET")]  // 07:00 ET
    [InlineData("2026-12-02T14:30:00Z", "REGULAR")]     // 09:30 ET
    [InlineData("2026-12-02T21:30:00Z", "AFTER_HOURS")] // 16:30 ET
    [InlineData("2026-12-03T01:30:00Z", "CLOSED")]      // 20:30 ET
    public void SessionLabel_FollowsEasternClock(string utc, string expected)
    {
        Assert.Equal(expected, PremarketGapRules.SessionLabel(DateTimeOffset.Parse(utc)));
    }

    /// <summary>The automatic worker runs weekdays only, 04:00-09:30 ET.</summary>
    [Theory]
    [InlineData("2026-12-02T09:00:00Z", true)]   // Wednesday 04:00 ET
    [InlineData("2026-12-02T14:29:00Z", true)]   // 09:29 ET
    [InlineData("2026-12-02T14:30:00Z", false)]  // 09:30 ET: regular session
    [InlineData("2026-12-02T08:59:00Z", false)]  // 03:59 ET
    [InlineData("2026-12-05T12:00:00Z", false)]  // Saturday
    [InlineData("2026-12-06T12:00:00Z", false)]  // Sunday
    public void Worker_InWindow_WeekdaysPreMarketOnly(string utc, bool expected) =>
        Assert.Equal(expected, PremarketGapWorker.InWindow(DateTimeOffset.Parse(utc)));

    /// <summary>The store logs each symbol once per Eastern date, keeps the latest result, and ignores damaged lines.</summary>
    [Fact]
    public void Store_LogsFirstSightingOncePerDate()
    {
        var path = Path.Combine(Path.GetTempPath(), "mcc-gap-test-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var store = new PremarketGapStore(path);
            var t1 = DateTimeOffset.Parse("2026-12-02T12:00:00Z");
            PremarketGapResult Result(DateTimeOffset at, params string[] symbols) => new(at, "PRE_MARKET", 20m, 10,
                symbols.Select(s => new PremarketGapRow(s, 25m, 12.5m, at, 10m, "sip_delayed_daily", "Headline " + s, at, null, "note")).ToList(),
                new List<AutoScanSourceStatus>(), new List<string>());
            Assert.Equal(2, store.Record(Result(t1, "AAA", "BBB")).Count);
            Assert.Single(store.Record(Result(t1.AddMinutes(5), "AAA", "CCC")));
            File.AppendAllText(path, "not json" + Environment.NewLine);
            Assert.Empty(store.Record(Result(t1.AddMinutes(10), "AAA")));
            Assert.Equal(3, store.GetLatest(t1.AddMinutes(11)).TodayFirstSightings.Count);
            Assert.Single(store.Record(Result(t1.AddDays(1), "AAA")));      // next date logs AAA again
            Assert.Equal(4, store.GetLog(null).Count);
            Assert.Equal(3, store.GetLog("2026-12-02").Count);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The gap needs a trade from today at or after 04:00 ET, positive prices, and a move at or above the threshold.</summary>
    [Fact]
    public void GapPct_RequiresTodayTradeAndThreshold()
    {
        var now = DateTimeOffset.Parse("2026-12-02T12:30:00Z"); // 07:30 ET
        Assert.Equal(25.0m, PremarketGapRules.GapPct(12.5m, DateTimeOffset.Parse("2026-12-02T12:25:00Z"), 10m, now, 20m));
        Assert.Equal(-30.0m, PremarketGapRules.GapPct(7m, DateTimeOffset.Parse("2026-12-02T12:25:00Z"), 10m, now, 20m));
        Assert.Null(PremarketGapRules.GapPct(11.9m, DateTimeOffset.Parse("2026-12-02T12:25:00Z"), 10m, now, 20m)); // 19%: below threshold
        Assert.Null(PremarketGapRules.GapPct(12.5m, DateTimeOffset.Parse("2026-12-01T20:55:00Z"), 10m, now, 20m)); // yesterday's trade
        Assert.Null(PremarketGapRules.GapPct(12.5m, DateTimeOffset.Parse("2026-12-02T08:00:00Z"), 10m, now, 20m)); // before 04:00 ET
        Assert.Null(PremarketGapRules.GapPct(null, DateTimeOffset.Parse("2026-12-02T12:25:00Z"), 10m, now, 20m));
        Assert.Null(PremarketGapRules.GapPct(12.5m, DateTimeOffset.Parse("2026-12-02T12:25:00Z"), null, now, 20m));
        Assert.Null(PremarketGapRules.GapPct(12.5m, null, 10m, now, 20m));
        Assert.Null(PremarketGapRules.GapPct(12.5m, DateTimeOffset.Parse("2026-12-02T12:25:00Z"), 0m, now, 20m));
    }
}
