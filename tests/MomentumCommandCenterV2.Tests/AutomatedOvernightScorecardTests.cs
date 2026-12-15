using MomentumCommandCenterV2.API.BoringOvernight;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: AutomatedOvernightScorecardTests
/// PURPOSE: Verifies the proposed Stage 0 scorecard: market adjustment against SPY, each criterion's pass and fail, trades
/// without a SPY pair left out, the control comparison needing enough trades, the not-approved status, and a deterministic
/// day-resampled bound. All rows are synthetic test data.
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class AutomatedOvernightScorecardTests
{
    private static readonly DateOnly Start = new(2026, 12, 1);

    /// <summary>Strong adjusted edge on 25 sessions x 3 trades passes every measured row, but the status stays not approved.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void StrongEdgePassesButIsNotApproved()
    {
        var rows = Many(25, 3, ret: 0.80m, spy: 0.10m, ready: true).Concat(Many(25, 2, ret: 0.10m, spy: 0.10m, ready: false)).ToArray();
        var report = AutomatedOvernightScorecard.Build(rows);
        Assert.Equal("PROPOSED_NOT_APPROVED", report.Status);
        Assert.Equal(25, report.BuySessions);
        Assert.Equal(75, report.ResolvedTrades);
        Assert.All(report.Criteria, c => Assert.True(c.Met == true, $"{c.Number} {c.Name}: {c.Current}"));
        Assert.True(report.AllMet);
    }

    /// <summary>A raw gain that only matches SPY fails the market-adjusted rows. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void GainEqualToMarketFails()
    {
        var report = AutomatedOvernightScorecard.Build(Many(25, 3, ret: 0.30m, spy: 0.30m, ready: true).ToArray());
        Assert.False(report.Criteria.Single(c => c.Number == 2).Met);
        Assert.False(report.Criteria.Single(c => c.Number == 3).Met);
        Assert.False(report.AllMet);
    }

    /// <summary>Too little history is unmet, and the control comparison stays unmeasured below its trade minimum.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void SmallSampleAndSmallControlAreNotPassed()
    {
        var rows = Many(3, 2, 0.80m, 0.10m, true).Concat(Many(3, 2, 0.10m, 0.10m, false)).ToArray();
        var report = AutomatedOvernightScorecard.Build(rows);
        Assert.False(report.Criteria.Single(c => c.Number == 1).Met);
        Assert.Null(report.Criteria.Single(c => c.Number == 5).Met);
        Assert.NotEqual(true, report.AllMet);
    }

    /// <summary>A trade with no SPY pair is left out of the adjusted figures. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void TradesWithoutSpyAreLeftOut()
    {
        var rows = Many(2, 2, 0.50m, 0.10m, true).Concat(Many(2, 5, 9.00m, null, true, startOffset: 10)).ToArray();
        var report = AutomatedOvernightScorecard.Build(rows);
        Assert.Equal(4, report.ResolvedTrades);
        Assert.Contains("+0.400", report.Criteria.Single(c => c.Number == 2).Current);
    }

    /// <summary>A trade losing more than 10 percent fails the no-disaster row, even when the mean is high.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void BigSingleLossFails()
    {
        var rows = Many(25, 3, 0.80m, 0.10m, true).Append(Row(Start.AddDays(40), "BIG", -12m, 0.10m, true)).ToArray();
        Assert.False(AutomatedOvernightScorecard.Build(rows).Criteria.Single(c => c.Number == 7).Met);
    }

    /// <summary>Same input gives the same bound (fixed seed). WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void BoundIsDeterministic()
    {
        var rows = Many(25, 3, 0.80m, 0.10m, true).ToArray();
        Assert.Equal(AutomatedOvernightScorecard.Build(rows).Criteria[2].Current, AutomatedOvernightScorecard.Build(rows).Criteria[2].Current);
    }

    // ---------- helpers (synthetic test data) ----------

    private static IEnumerable<ReadyShadowRow> Many(int sessions, int perSession, decimal ret, decimal? spy, bool ready, int startOffset = 0)
    {
        for (var s = 0; s < sessions; s++)
            for (var k = 0; k < perSession; k++)
                yield return Row(Start.AddDays(startOffset + s), $"T{k}{(ready ? "R" : "C")}{s}", ret, spy, ready);
    }

    private static ReadyShadowRow Row(DateOnly buy, string symbol, decimal ret, decimal? spy, bool ready)
    {
        var plan = new AutomatedOvernightShadowPlan("PLANNED", "T", 50m, 0.5m, 0.1m, 50.05m, null, "");
        var exit = new AutomatedOvernightExitResult("SELL_AT_OPEN", "SOLD_AT_OPEN", 50m, null, null, ret, null, false, "");
        var result = new AutomatedOvernightShadowResult(plan, "RESOLVED", 50m, 50.25m, null, null, "") { ExitSellAtOpen = exit, SpyOvernightPct = spy };
        var row = new ReadyShadowRow(symbol, buy, buy.AddDays(1), 2, ready, null, null, null, null, ready ? "READY" : "BLOCKED", "NOT_TOUCHED", null, null);
        return ready ? row with { Automation = result } : row with { Control = result };
    }
}
