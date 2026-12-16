using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: IntradayPlanShadowTests
/// PURPOSE: Proves the intraday Stage 0 plan (operator "Yes, build it" 2026-12-15): exits, conservative ordering, gaps are
/// never imputed, SPY adjustment, the scorecard marks, and one first alert per symbol and session.
/// WHEN CALLED: By xUnit.
/// </summary>
public sealed class IntradayPlanShadowTests
{
    private static readonly DateTimeOffset Close = DateTimeOffset.Parse("2026-12-07T21:00:00Z");

    private static ReadyWatchAlert Alert(string symbol = "AAA", string at = "2026-12-07T15:00:04Z") =>
        new("2026-12-07", DateTimeOffset.Parse(at), symbol, 100, null, null, null, null, []);

    private static MarketBar Bar(string symbol, string minute, double o, double h, double l, double c, string date = "2026-12-07") =>
        new(symbol, DateTimeOffset.Parse($"{date}T{minute}:00Z"), o, h, l, c, 1000, "Alpaca", "iex", "1m");

    /// <summary>Flat bars at 100 for each minute from 15:01 for the given count, so tests change one bar at a time.</summary>
    private static List<MarketBar> Flat(int count, string symbol = "AAA")
    {
        var start = DateTimeOffset.Parse("2026-12-07T15:01:00Z");
        return Enumerable.Range(0, count).Select(i => new MarketBar(symbol, start.AddMinutes(i), 100, 100.2, 99.8, 100, 1000, "Alpaca", "iex", "1m")).ToList();
    }

    private static List<MarketBar> Spy(int count) => Flat(count, "SPY");

    /// <summary>PURPOSE: A bar that reaches the target exits at the target with cost taken off. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void TargetTouchExitsAtTargetAndSubtractsCost()
    {
        var bars = Flat(60);
        bars[5] = Bar("AAA", "15:06", 100, 101.2, 99.9, 101);

        var trade = IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close);

        Assert.Equal("RESOLVED", trade.Status);
        Assert.Equal("TARGET", trade.ExitReason);
        Assert.Equal(101.0, trade.ExitPrice!.Value, 6);
        Assert.Equal(1.0, trade.GrossPct!.Value, 6);
        Assert.Equal(1.0 - IntradayPlanRules.RoundTripCostPct, trade.NetPct!.Value, 6);
    }

    /// <summary>PURPOSE: A bar that touches both the stop and the target counts as the stop. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void BarTouchingBothCountsTheStop()
    {
        var bars = Flat(60);
        bars[3] = Bar("AAA", "15:04", 100, 101.5, 98.5, 100);

        var trade = IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close);

        Assert.Equal("STOP", trade.ExitReason);
        Assert.Equal(99.0, trade.ExitPrice!.Value, 6);
        Assert.Equal(-1.0, trade.GrossPct!.Value, 6);
    }

    /// <summary>PURPOSE: A bar that opens below the stop fills at its open, the worse price. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void GapThroughTheStopFillsAtTheOpen()
    {
        var bars = Flat(60);
        bars[4] = Bar("AAA", "15:05", 97.5, 98, 97, 97.8);

        var trade = IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close);

        Assert.Equal("STOP_GAP", trade.ExitReason);
        Assert.Equal(97.5, trade.ExitPrice!.Value, 6);
    }

    /// <summary>PURPOSE: With no touch the plan exits at the close of the 60th bar. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void NoTouchExitsAtTheCloseOfTheSixtiethBar()
    {
        var bars = Flat(60);
        bars[59] = Bar("AAA", "16:00", 100, 100.4, 99.9, 100.3);

        var trade = IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close);

        Assert.Equal("TIME", trade.ExitReason);
        Assert.Equal(100.3, trade.ExitPrice!.Value, 6);
        Assert.Equal(DateTimeOffset.Parse("2026-12-07T16:00:00Z"), trade.ExitUtc);
    }

    /// <summary>PURPOSE: A session that closes before 60 bars exits on the last bar before the close. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void SessionCloseCutsTheHold()
    {
        var alert = Alert("AAA", "2026-12-07T20:30:04Z");
        var start = DateTimeOffset.Parse("2026-12-07T20:31:00Z");
        var bars = Enumerable.Range(0, 29).Select(i => new MarketBar("AAA", start.AddMinutes(i), 100, 100.2, 99.8, 100.1, 1000, "Alpaca", "iex", "1m")).ToList();

        var trade = IntradayPlanRules.Simulate(alert, bars, [], Close);

        Assert.Equal("CLOSE", trade.ExitReason);
        Assert.Equal(DateTimeOffset.Parse("2026-12-07T20:59:00Z"), trade.ExitUtc);
        Assert.Null(trade.SpyPct);
        Assert.Null(trade.AdjustedPct);
    }

    /// <summary>PURPOSE: A missing minute before any exit is a path gap, never filled from a neighbour. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void MissingMinuteBeforeAnExitIsAPathGap()
    {
        var bars = Flat(60);
        bars.RemoveAt(10);

        var trade = IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close);

        Assert.Equal("PATH_GAP", trade.Status);
        Assert.Null(trade.NetPct);
    }

    /// <summary>PURPOSE: A missing minute after the exit does not matter, and a missing entry bar is NO_ENTRY. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void GapAfterTheExitIsHarmlessAndMissingEntryIsNoEntry()
    {
        var bars = Flat(60);
        bars[2] = Bar("AAA", "15:03", 100, 101.3, 99.9, 101);
        bars.RemoveAt(10);
        Assert.Equal("RESOLVED", IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close).Status);

        var noEntry = Flat(60); noEntry.RemoveAt(0);
        Assert.Equal("NO_ENTRY", IntradayPlanRules.Simulate(Alert(), noEntry, Spy(60), Close).Status);
    }

    /// <summary>PURPOSE: SPY's move over the same minutes is subtracted from the net return. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void AdjustedReturnSubtractsSpyOverTheSameMinutes()
    {
        var bars = Flat(60);
        bars[2] = Bar("AAA", "15:03", 100, 101.3, 99.9, 101);
        var spy = Spy(60);
        spy[2] = Bar("SPY", "15:03", 500, 501, 499.5, 501);
        spy[0] = Bar("SPY", "15:01", 500, 500.5, 499.5, 500);

        var trade = IntradayPlanRules.Simulate(Alert(), bars, spy, Close);

        Assert.Equal(0.2, trade.SpyPct!.Value, 6);
        Assert.Equal(1.0 - IntradayPlanRules.RoundTripCostPct - 0.2, trade.AdjustedPct!.Value, 6);
    }

    /// <summary>PURPOSE: With too few sessions the scorecard reports not measurable, never pass. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ScorecardDoesNotPassOnASmallSample()
    {
        var bars = Flat(60);
        bars[2] = Bar("AAA", "15:03", 100, 101.3, 99.9, 101);
        var trade = IntradayPlanRules.Simulate(Alert(), bars, Spy(60), Close);

        var (summary, criteria, allMet) = IntradayPlanScorecard.Build([trade]);

        Assert.False(allMet);
        Assert.Equal(1, summary.Resolved);
        Assert.False(criteria[0].Met);
        Assert.Null(criteria[1].Met);
        Assert.Equal(6, criteria.Count);
        Assert.False(IntradayPlanScorecard.CriteriaApproved);
    }

    /// <summary>PURPOSE: A long run of good sessions passes all six, and a bad worst trade fails criterion 6. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ScorecardPassesWhenEverythingIsMet()
    {
        var trades = new List<IntradayPlanTrade>();
        for (var d = 0; d < 20; d++)
            for (var s = 0; s < 3; s++)
                trades.Add(new IntradayPlanTrade($"2026-12-{d + 1:00}", "S" + s, DateTimeOffset.UnixEpoch, "RESOLVED", null, 100, null, 101, "TARGET", 1.0, 0.63, 0.1, 0.53, null));

        var (_, criteria, allMet) = IntradayPlanScorecard.Build(trades);
        Assert.True(allMet);

        trades.Add(new IntradayPlanTrade("2026-12-01", "BAD", DateTimeOffset.UnixEpoch, "RESOLVED", null, 100, null, 90, "STOP_GAP", -10.0, -10.37, 0.0, -10.37, null));
        var (_, worse, worseMet) = IntradayPlanScorecard.Build(trades);
        Assert.False(worseMet);
        Assert.False(worse[5].Met);
    }

    /// <summary>PURPOSE: One first alert per symbol and session is simulated, saved once and not requested again. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task ServiceUsesFirstAlertPerSymbolAndSessionAndSavesOnce()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-plan-").FullName;
        try
        {
            var log = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            log.Append(Alert("AAA", "2026-12-07T15:00:04Z"));
            log.Append(Alert("AAA", "2026-12-07T15:20:04Z"));
            log.Append(Alert("BBB", "2026-12-07T15:10:04Z"));
            var calls = new List<string>();
            var service = new IntradayPlanService(log, new IntradayPlanStore(Path.Combine(folder, "plan.jsonl")), (symbol, from, _, _) =>
            {
                calls.Add(symbol);
                IReadOnlyList<MarketBar> bars = symbol == "BBB"
                    ? Flat(60, "BBB").Select(b => b with { Timestamp = b.Timestamp.AddMinutes(10) }).ToList()
                    : Flat(60, symbol);
                return Task.FromResult(bars);
            });
            var now = DateTimeOffset.Parse("2026-12-07T21:30:00Z");

            var report = await service.GetReportAsync(now, default);
            var again = await service.GetReportAsync(now, default);

            Assert.Equal(2, report.Trades.Count);
            Assert.Equal(2, report.Summary.FirstAlerts);
            Assert.Equal(new[] { "SPY", "AAA", "BBB" }, calls);
            Assert.Equal(2, again.Trades.Count);
            Assert.Equal(3, calls.Count);
            Assert.Empty(report.Errors);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: An open session is pending and a failed SPY request saves nothing. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task ServiceWaitsForTheCloseAndRetriesAfterAnEmptyAnswer()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-plan2-").FullName;
        try
        {
            var log = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            log.Append(Alert("AAA", "2026-12-07T15:00:04Z"));
            var service = new IntradayPlanService(log, new IntradayPlanStore(Path.Combine(folder, "plan.jsonl")),
                (_, _, _, _) => Task.FromResult<IReadOnlyList<MarketBar>>([]));

            var during = await service.GetReportAsync(DateTimeOffset.Parse("2026-12-07T20:00:00Z"), default);
            var after = await service.GetReportAsync(DateTimeOffset.Parse("2026-12-07T21:30:00Z"), default);

            Assert.Single(during.Pending);
            Assert.Empty(during.Trades);
            Assert.Empty(after.Trades);
            Assert.Contains(after.Errors, e => e.Contains("SPY"));
            Assert.False(File.Exists(Path.Combine(folder, "plan.jsonl")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
