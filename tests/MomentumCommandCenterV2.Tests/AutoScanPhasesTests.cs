using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: AutoScanPhasesTests
/// PURPOSE: Verifies the intraday phase clock (standard and daylight time), the Morning leaders book (rebuild from the
/// scan log, peak tracking, top-20 selection) and the leader distance from VWAP, including parity with the live
/// assessment's 1M extension. All bars and symbols are synthetic test data.
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class AutoScanPhasesTests
{
    // 2026-12-01 (Tuesday), Eastern standard time: 09:30 ET = 14:30 UTC.
    private static readonly DateTimeOffset Open = new(2026, 12, 1, 14, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Session = new(2026, 12, 1);

    /// <summary>PURPOSE: Each phase starts and ends at its ET breakpoint; weekends are CLOSED. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData(-1, AutoScanPhases.Closed)]
    [InlineData(0, AutoScanPhases.OpeningDrive)]
    [InlineData(59, AutoScanPhases.OpeningDrive)]
    [InlineData(60, AutoScanPhases.MiddayPullback)]
    [InlineData(179, AutoScanPhases.MiddayPullback)]
    [InlineData(180, AutoScanPhases.ThinAfternoon)]
    [InlineData(329, AutoScanPhases.ThinAfternoon)]
    [InlineData(330, AutoScanPhases.OvernightWindow)]
    [InlineData(390, AutoScanPhases.Closed)]
    [InlineData(4 * 24 * 60 + 60, AutoScanPhases.Closed)]   // Saturday 10:30 ET
    public void Phase_FollowsEasternBreakpoints(int minutesAfterOpen, string expected)
    {
        Assert.Equal(expected, AutoScanPhases.For(Open.AddMinutes(minutesAfterOpen)).Code);
    }

    /// <summary>
    /// PURPOSE: An exchange holiday is CLOSED all day; on an early close (2026-12-24, 13:00 ET) the Overnight window is the
    /// final regular hour 12:00–13:00 ET, Midday pullback is clipped to 12:00 and there is no Thin afternoon.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Theory]
    [InlineData(2026, 11, 26, 15, 0, AutoScanPhases.Closed)]           // Thanksgiving 10:00 ET
    [InlineData(2026, 12, 25, 16, 0, AutoScanPhases.Closed)]           // Christmas 11:00 ET
    [InlineData(2026, 12, 24, 15, 0, AutoScanPhases.OpeningDrive)]     // 10:00 ET
    [InlineData(2026, 12, 24, 16, 59, AutoScanPhases.MiddayPullback)]  // 11:59 ET
    [InlineData(2026, 12, 24, 17, 0, AutoScanPhases.OvernightWindow)]  // 12:00 ET
    [InlineData(2026, 12, 24, 17, 59, AutoScanPhases.OvernightWindow)] // 12:59 ET
    [InlineData(2026, 12, 24, 18, 0, AutoScanPhases.Closed)]           // 13:00 ET close
    [InlineData(2026, 11, 27, 17, 30, AutoScanPhases.OvernightWindow)] // day after Thanksgiving, 12:30 ET
    public void Phase_HonoursHolidaysAndEarlyCloses(int year, int month, int day, int hourUtc, int minute, string expected)
    {
        Assert.Equal(expected, AutoScanPhases.For(new DateTimeOffset(year, month, day, hourUtc, minute, 0, TimeSpan.Zero)).Code);
    }

    /// <summary>PURPOSE: The window is in UTC for the day's ET offset (daylight time: 09:30 ET = 13:30 UTC). WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void Phase_WindowFollowsDaylightTime()
    {
        var summer = AutoScanPhases.For(new DateTimeOffset(2026, 7, 1, 13, 45, 0, TimeSpan.Zero));
        Assert.Equal(AutoScanPhases.OpeningDrive, summer.Code);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.Zero), summer.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 14, 30, 0, TimeSpan.Zero), summer.EndUtc);
        var winter = AutoScanPhases.For(Open.AddMinutes(100));
        Assert.Equal(Open.AddMinutes(60), winter.StartUtc);
    }

    /// <summary>
    /// PURPOSE: The book is rebuilt from today's opening-drive log lines only (a phase-less line is placed by its time),
    /// the peak % from open only rises, and unknown values never lower it.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void FromLog_KeepsOpeningDriveFlagsAndPeak()
    {
        static AutoScanHotLog Hot(decimal? fromOpen) => new("HOT-0.1", 50, 10m, 2m, fromOpen, 5m, 1_000_000);
        AutoScanLogEntry Line(DateTimeOffset at, DateOnly session, string? phase, params (string S, decimal? F)[] flagged) =>
            new(at, session, true, "COMPLETED", flagged.Select(f => f.S).ToList(), flagged.Select(f => f.S).ToList(),
                new Dictionary<string, string>(), flagged.ToDictionary(f => f.S, f => Hot(f.F)), phase);
        var lines = new[]
        {
            Line(Open.AddMinutes(10), Session, null, ("AAA", 4m), ("BBB", 2m)),
            Line(Open.AddMinutes(40), Session, AutoScanPhases.OpeningDrive, ("AAA", 9m), ("BBB", null)),
            Line(Open.AddMinutes(50), Session, AutoScanPhases.OpeningDrive, ("AAA", 6m)),
            Line(Open.AddMinutes(70), Session, AutoScanPhases.OpeningDrive, ("EEE", 15m)),            // stale label, midday by time: not a leader
            Line(Open.AddMinutes(100), Session, null, ("CCC", 20m)),                                  // midday by time: not a leader
            Line(Open.AddMinutes(-1440 + 10), Session.AddDays(-1), AutoScanPhases.OpeningDrive, ("DDD", 30m)), // yesterday
        };

        var book = AutoScanPhases.FromLog(lines, Session);

        Assert.Equal(new[] { "AAA", "BBB" }, book.Keys.OrderBy(k => k));
        Assert.Equal(9m, book["AAA"].PeakFromOpen);
        Assert.Equal(Open.AddMinutes(10), book["AAA"].FirstFlaggedUtc);
        Assert.Equal(2m, book["BBB"].PeakFromOpen);
    }

    /// <summary>PURPOSE: Top keeps known, positive peaks, highest first, capped. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void Top_RanksByPeakAndCaps()
    {
        var book = new Dictionary<string, AutoScanLeaderSeed>
        {
            ["LOW"] = new("LOW", Open, 1m),
            ["HIGH"] = new("HIGH", Open.AddMinutes(5), 12m),
            ["NEG"] = new("NEG", Open, -3m),
            ["UNK"] = new("UNK", Open, null),
            ["MID"] = new("MID", Open, 5m),
        };
        Assert.Equal(new[] { "HIGH", "MID", "LOW" }, AutoScanPhases.Top(book).Select(s => s.Symbol));
        Assert.Equal(new[] { "HIGH", "MID" }, AutoScanPhases.Top(book, 2).Select(s => s.Symbol));
    }

    /// <summary>PURPOSE: 29 flat 1m bars at $10 (range $0.10), then one last bar. WHEN CALLED: By the Measure tests.</summary>
    private static List<AutoScanBar> Flat(decimal lastClose, decimal lastHigh, decimal lastLow, int count = 30)
    {
        var bars = Enumerable.Range(0, count - 1)
            .Select(i => new AutoScanBar(Open.AddMinutes(90 + i), 10m, 10.05m, 9.95m, 10m, 1000, null)).ToList();
        bars.Add(new AutoScanBar(Open.AddMinutes(90 + count - 1), lastClose, lastHigh, lastLow, lastClose, 1000, null));
        return bars;
    }

    /// <summary>
    /// PURPOSE: Hand-computed statuses. Last bar 10.15 (H 10.20, L 10.10): ATR = (13 × 0.10 + 0.20) / 14, VWAP 10.005,
    /// distance 1.35 → BACK IN RANGE. Last bar 10.50 (H 10.55, L 10.45): 3.66 → EXTENDED. Last bar 9.90 → BELOW VWAP.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Theory]
    [InlineData(10.15, 10.20, 10.10, "BACK IN RANGE", 1.35)]
    [InlineData(10.50, 10.55, 10.45, "EXTENDED", 3.66)]
    [InlineData(9.90, 9.95, 9.85, "BELOW VWAP", null)]
    public void Measure_StatusFromOneMinuteDistance(double close, double high, double low, string status, double? ext)
    {
        var bars = Flat((decimal)close, (decimal)high, (decimal)low);
        var now = bars[^1].Timestamp.AddMinutes(1).AddSeconds(20);

        var leader = AutoScanPhases.Measure(new AutoScanLeaderSeed("TSTA", Open, 8m), bars, now);

        Assert.Equal(status, leader.Status);
        if (ext is not null) Assert.Equal((decimal)ext.Value, leader.ExtensionAtr);
        else Assert.True(leader.ExtensionAtr < 0m);
        Assert.Equal(30, leader.OneMinuteBars);
    }

    /// <summary>PURPOSE: Too few bars or an old latest bar give DATA?, never a distance. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void Measure_DataWhenFewOrStaleBars()
    {
        var few = Flat(10.15m, 10.2m, 10.1m, count: 10);
        var fewLeader = AutoScanPhases.Measure(new AutoScanLeaderSeed("TSTA", Open, 8m), few, few[^1].Timestamp.AddMinutes(2));
        Assert.Equal("DATA?", fewLeader.Status);
        Assert.Null(fewLeader.ExtensionAtr);

        var bars = Flat(10.15m, 10.2m, 10.1m);
        var stale = AutoScanPhases.Measure(new AutoScanLeaderSeed("TSTA", Open, 8m), bars, bars[^1].Timestamp.AddMinutes(12));
        Assert.Equal("DATA?", stale.Status);
        Assert.Null(stale.ExtensionAtr);
    }

    /// <summary>
    /// PURPOSE: Parity: on 60 varied regular-session 1m bars the leader distance equals the live assessment's 1M
    /// extension (the value the READY 2.00 ATR block reads), to two decimals.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void Measure_MatchesLiveAssessmentExtension()
    {
        var scan = new List<AutoScanBar>();
        var live = new List<MarketBar>();
        for (var i = 0; i < 60; i++)
        {
            var close = 20m + 0.03m * i + (i % 7 == 0 ? 0.11m : 0m) - (i % 5 == 0 ? 0.07m : 0m);
            var high = close + 0.04m + (i % 3) * 0.01m;
            var low = close - 0.05m;
            long volume = 1_000 + 137 * (i % 11);
            var ts = Open.AddMinutes(i);
            scan.Add(new AutoScanBar(ts, close - 0.01m, high, low, close, volume, null));
            live.Add(new MarketBar("TSTA", ts, (double)(close - 0.01m), (double)high, (double)low, (double)close, volume, "Alpaca", "iex", "1m"));
        }

        var leader = AutoScanPhases.Measure(new AutoScanLeaderSeed("TSTA", Open, 8m), scan, Open.AddMinutes(60).AddSeconds(30));
        var snapshot = LiveSymbolTechnicalCalculator.Calculate(live, 59, TimeSpan.FromMinutes(1), 0m);

        Assert.NotNull(leader.ExtensionAtr);
        Assert.Equal(Math.Round(snapshot.AtrExtension, 2), Math.Abs(leader.ExtensionAtr!.Value));
    }

    /// <summary>PURPOSE: 15 synthetic Daily bars dated before 2026-12-01 (range $2 around $100) plus one dated today. WHEN CALLED: By the Daily ATR tests.</summary>
    private static List<AutoScanBar> DailyBars(int count)
    {
        var bars = Enumerable.Range(0, count)
            .Select(i => new AutoScanBar(new DateTimeOffset(2026, 11, 10, 5, 0, 0, TimeSpan.Zero).AddDays(i), 100m, 101m, 99m, 100m, 1_000_000, null)).ToList();
        bars.Add(new AutoScanBar(new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero), 100m, 150m, 50m, 100m, 1_000_000, null)); // today: excluded
        return bars;
    }

    /// <summary>PURPOSE: Daily ATR is the mean true range of the 14 sessions before today; fewer than 15 sessions give null. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void DailyAtr14_MeanTrueRangeOfPriorSessions()
    {
        Assert.Equal(2m, AutoScanPhases.DailyAtr14(DailyBars(15), Session));
        Assert.Null(AutoScanPhases.DailyAtr14(DailyBars(14), Session));
    }

    /// <summary>PURPOSE: The leader carries the distance in Daily ATR: (10.15 − 10.005) ÷ 2 = 0.07; null without a Daily ATR. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void Measure_AddsDailyAtrDistance()
    {
        var bars = Flat(10.15m, 10.20m, 10.10m);
        var now = bars[^1].Timestamp.AddMinutes(1).AddSeconds(20);
        var seed = new AutoScanLeaderSeed("TSTA", Open, 8m);

        var with = AutoScanPhases.Measure(seed, bars, now, 2m);
        var without = AutoScanPhases.Measure(seed, bars, now);

        Assert.Equal(2m, with.AtrDaily);
        Assert.Equal(0.07m, with.ExtensionDaily);
        Assert.Equal("BACK IN RANGE", with.Status);   // the 1m status is unchanged by the Daily value
        Assert.Null(without.AtrDaily);
        Assert.Null(without.ExtensionDaily);
    }

    /// <summary>PURPOSE: Only measured leaders are logged; FORMING lists log nothing. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void LeaderLog_OnlyMeasured()
    {
        var seed = new AutoScanLeaderSeed("TSTA", Open, 8m);
        Assert.Null(AutoMomentumScanService.LeaderLog(new[] { AutoScanPhases.Unmeasured(seed, AutoScanPhases.OpeningDrive) }));
        var bars = Flat(10.15m, 10.2m, 10.1m);
        var measured = AutoScanPhases.Measure(seed, bars, bars[^1].Timestamp.AddMinutes(1));
        var logged = AutoMomentumScanService.LeaderLog(new[] { measured });
        Assert.Equal(1.35m, logged!["TSTA"]);
    }

    /// <summary>PURPOSE: A leader in the universe gets the LEADER tag. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void LeaderSource_TagsRow()
    {
        var universe = new Dictionary<string, (long? Volume, IReadOnlyList<string> Sources)>(StringComparer.OrdinalIgnoreCase)
        {
            ["TSTA"] = (600_000, new[] { "TOP_GAINERS" }),
        };
        var merged = AutoMomentumScanService.AddOperatorSymbols(universe, new[] { "TSTA", "TSTB" }, AutoMomentumScanService.MorningLeaderSource);
        Assert.Contains(AutoMomentumScanService.MorningLeaderSource, merged["TSTA"].Sources);
        Assert.Null(merged["TSTB"].Volume);
        var row = new AutoScanUniverseRow("TSTB", 12m, "iex_latest_trade", null, 11m, "sip_delayed_daily", 9m, merged["TSTB"].Sources);
        var candidate = AutoMomentumScanService.Evaluate(row, Array.Empty<AutoScanBar>(), false, Open.AddMinutes(100));
        Assert.Contains("LEADER", candidate.Tags);
    }
}
