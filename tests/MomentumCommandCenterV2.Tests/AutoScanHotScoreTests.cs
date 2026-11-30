using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: AutoScanHotScoreTests
/// PURPOSE: Verifies the provisional Hot score (HOT-0.1, operator decision 2026-11-30: show the score, do not reorder):
/// each input scales 0→25 points between its floor and cap, unknown inputs are left out instead of counting as zero,
/// fewer than two known inputs is DATA?, bands at 70 and 40, and the scan-log record carries the inputs and the price.
/// All values are synthetic test data.
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class AutoScanHotScoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    /// <summary>PURPOSE: Scores at the caps, a partial row, a cold row and a too-thin row. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void HotScore_ScalesKnownInputs_LeavesUnknownOut()
    {
        // Every input at its cap: RVOL 3x, +10% from open (cap 8), +15%, 10M shares.
        var maxed = AutoMomentumScanRules.HotScore(Row(15m, 10_000_000), Bars(3000, 1000m, 10m));
        Assert.Equal(100, maxed.Score);
        Assert.Equal("HOT", maxed.Band);

        // RVOL 2x = 12.5, from open +4.76% (11/10.5) = 14.9, +7.5% = 12.5, day volume DATA? (left out) → 39.9/75 = 53.
        var partial = AutoMomentumScanRules.HotScore(Row(7.5m, null), Bars(2000, 1000m, 10.5m));
        Assert.Equal(3, partial.InputsUsed);
        Assert.Equal(53, partial.Score);
        Assert.Equal("WARM", partial.Band);
        Assert.Equal(0m, partial.Components.Single(c => c.Key == "dayVolume").Points);

        // Below every floor: RVOL 0.5x, below the open, negative % change, 100K shares → 0, COOL.
        var cold = AutoMomentumScanRules.HotScore(Row(-2m, 100_000), Bars(500, 1000m, 12m));
        Assert.Equal(0, cold.Score);
        Assert.Equal("COOL", cold.Band);

        // Only one known input (% change) → DATA?.
        var thin = AutoMomentumScanRules.HotScore(new AutoScanUniverseRow("ABC", null, null, null, null, null, 5m, new[] { "X" }),
            new AutoScanIndicators(0, null, null, null, null, null, null, null, null, null, null, null, null, null, 0));
        Assert.Null(thin.Score);
        Assert.Equal("DATA?", thin.Band);
    }

    /// <summary>PURPOSE: The scan-log record keeps the score, price and raw inputs. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void HotLog_CarriesScorePriceAndInputs()
    {
        var candidate = AutoMomentumScanService.Evaluate(Row(7.5m, null), Array.Empty<AutoScanBar>(), false, Now);
        var log = AutoMomentumScanService.HotLog(candidate with { Hot = AutoMomentumScanRules.HotScore(Row(7.5m, null), Bars(2000, 1000m, 10.5m)) });
        Assert.Equal(AutoMomentumScanRules.HotVersion, log.Version);
        Assert.Equal(53, log.Score);
        Assert.Equal(11m, log.Price);
        Assert.Equal(2m, log.Rvol);
        Assert.Equal(7.5m, log.PercentChange);
        Assert.Null(log.DayVolume);
    }

    /// <summary>PURPOSE: Indicators with the given last-bar volume, 20-bar average and session open. WHEN CALLED: By tests.</summary>
    private static AutoScanIndicators Bars(long volume, decimal average, decimal open) =>
        new(30, Now, 11m, 10.9m, 10.5m, 10.4m, null, null, null, null, volume, 1000, average, null, 0, SessionOpen: open, SessionHigh: 11.2m);

    /// <summary>PURPOSE: A universe row priced $11 with the given % change and day volume. WHEN CALLED: By tests.</summary>
    private static AutoScanUniverseRow Row(decimal? pct, long? dayVolume) =>
        new("ABC", 11m, "iex_latest_trade", dayVolume, 10m, "sip_delayed_daily", pct, new[] { "TOP_GAINERS" });
}
