using MomentumCommandCenterV2.API.BoringOvernight;
using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: AutomatedOvernightShadowTests
/// PURPOSE: Verifies the Stage 0 Automated Overnight shadow simulation: Limit-on-Close buy plan, no-order cases, buy
/// fill against the closing-price proxy, one-tick trade-through sell, both fallback exits, missing fallback bars and the
/// summary. The sell target is the 20-night median overnight return (not the READY target), a limit fills at the open
/// when Day 2 opens above it, and the sell-at-open benchmark has no limit. All prices and bars are synthetic test data.
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class AutomatedOvernightShadowTests
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly DateOnly BuyDay = new(2026, 11, 16);   // Monday, standard time
    private static readonly DateOnly SellDay = new(2026, 11, 17);
    private static readonly AutomatedOvernightShadowParameters P = AutomatedOvernightShadowParameters.Default;

    /// <summary>Allowance = 0.25 x target, capped at 0.15%, at least one tick; the limit rounds down to the tick.
    /// WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData(0.50, 0.125, 50.06)]   // 50 x 1.00125 = 50.0625 -> 50.06
    [InlineData(1.00, 0.15, 50.07)]    // 0.25% capped at 0.15%: 50.075 -> 50.07
    [InlineData(0.01, 0.02, 50.01)]    // 0.0025% below one tick (0.02% of 50): 50.01
    public void PlanBuyLimit(double targetPct, double allowancePct, double buyLimit)
    {
        var plan = AutomatedOvernightShadow.Plan(Row(target: (decimal)targetPct), P);
        Assert.Equal("PLANNED", plan.Status);
        Assert.Equal((decimal)allowancePct, plan.BuyAllowancePct);
        Assert.Equal((decimal)buyLimit, plan.BuyLimit);
        Assert.Equal(Et(BuyDay, 15, 50), plan.AuctionCutoffUtc);
    }

    /// <summary>No order for no READY, an observe-only LATE READY, a READY at or after the 15:50 ET auction cutoff, or a
    /// READY without a price. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void NoOrderCases()
    {
        Assert.Equal("NO_SIGNAL", AutomatedOvernightShadow.Plan(Row() with { Signalled = false, FirstReadyAtUtc = null }, P).Status);
        Assert.Equal("NO_ORDER_LATE_WINDOW", AutomatedOvernightShadow.Plan(Row() with { WindowAtFirstReady = "LATE" }, P).Status);
        Assert.Equal("NO_ORDER_AFTER_AUCTION_CUTOFF", AutomatedOvernightShadow.Plan(Row(readyAt: Et(BuyDay, 15, 50)), P).Status);
        Assert.Equal("PLANNED", AutomatedOvernightShadow.Plan(Row(readyAt: Et(BuyDay, 15, 49)), P).Status);
        Assert.Equal("NO_ORDER_DATA", AutomatedOvernightShadow.Plan(Row() with { ReferencePriceAtFirstReady = null }, P).Status);
        Assert.Equal("NO_ORDER_NO_MEDIAN_TARGET", AutomatedOvernightShadow.Plan(Row() with { MedianOvernightPct20 = null }, P).Status);
        Assert.Equal("NO_ORDER_NO_MEDIAN_TARGET", AutomatedOvernightShadow.Plan(Row() with { MedianOvernightPct20 = 0m }, P).Status);
        Assert.Equal("NO_ORDER_NO_MEDIAN_TARGET", AutomatedOvernightShadow.Plan(Row() with { MedianOvernightPct20 = -0.1m }, P).Status);

        var result = AutomatedOvernightShadow.Resolve(Row() with { WindowAtFirstReady = "LATE" }, Window(50.00m), Day2Bars(), P);
        Assert.Equal("NO_ORDER", result.Status);
        Assert.Null(result.ExitAtOpen);
    }

    /// <summary>The plan's target is the median overnight return, never the READY target logged with the signal.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void TargetIsTheMedianNotTheReadyTarget()
    {
        var row = Row(target: 0.40m);   // READY target in the helper is 3.00%
        var plan = AutomatedOvernightShadow.Plan(row, P);
        Assert.Equal(0.40m, plan.TargetReturnPct);
        Assert.Equal("LOGGED_AT_READY", plan.TargetSource);
        var result = AutomatedOvernightShadow.Resolve(row, Window(50.00m), Day2Bars(), P);
        Assert.Equal(50.20m, result.SellLimit);   // fill 50.00 x (1 + 0.40%) = 50.20, already on a tick
    }

    /// <summary>Early close (2026-11-27, 13:00 ET): the auction cutoff is 12:50 ET. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void EarlyCloseCutoff()
    {
        var day = new DateOnly(2026, 11, 27);
        var plan = AutomatedOvernightShadow.Plan(Row(readyAt: Et(day, 12, 30)) with { BuySessionDate = day }, P);
        Assert.Equal(Et(day, 12, 50), plan.AuctionCutoffUtc);
        Assert.Equal("NO_ORDER_AFTER_AUCTION_CUTOFF",
            AutomatedOvernightShadow.Plan(Row(readyAt: Et(day, 12, 55)) with { BuySessionDate = day }, P).Status);
    }

    /// <summary>A closing-price proxy above the Limit-on-Close limit is BUY_NOT_FILLED (zero position).
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void BuyNotFilledAboveLimit()
    {
        var result = AutomatedOvernightShadow.Resolve(Row(), Window(50.07m), Day2Bars(), P);   // limit 50.06
        Assert.Equal("BUY_NOT_FILLED", result.Status);
        Assert.Null(result.SimulatedFill);
    }

    /// <summary>
    /// Fill 50.00, target 0.5% -> sell limit 50.25. A premarket touch at 50.25 is not a fill; the OPEN variant exits at
    /// the 09:30 open 50.10; the CLOSE variant fills at 09:31 when the high 50.30 trades through. Worst price 49.90.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void ResolvesBothFallbackVariants()
    {
        var result = AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), Day2Bars(), P);
        Assert.Equal("RESOLVED", result.Status);
        Assert.Equal(50.00m, result.SimulatedFill);
        Assert.Equal(50.25m, result.SellLimit);

        var open = result.ExitAtOpen!;
        Assert.Equal("FALLBACK", open.Status);
        Assert.Equal(50.10m, open.ExitPrice);
        Assert.Equal(0.2m, open.ReturnPct);
        Assert.Equal(-0.2m, open.WorstPricePct);
        Assert.True(open.TouchedWithoutTradeThrough);

        var close = result.ExitAtClose!;
        Assert.Equal("LIMIT_FILLED", close.Status);
        Assert.Equal(50.25m, close.ExitPrice);
        Assert.Equal(Et(SellDay, 9, 31), close.ExitAtUtc);
        Assert.Equal(0.5m, close.ReturnPct);
        Assert.Equal(-0.2m, close.WorstPricePct);
    }

    /// <summary>Without a trade-through the CLOSE variant exits at the 15:59 bar close, and the final bar's low counts
    /// toward the worst price. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void CloseFallbackUsesFinalBar()
    {
        var bars = new[]
        {
            Bar(Et(SellDay, 7, 0), 50.00, 50.10, 49.95, 50.05),
            Bar(Et(SellDay, 9, 30), 50.05, 50.20, 50.00, 50.10),
            Bar(Et(SellDay, 15, 52), 49.90, 50.24, 49.85, 49.90),   // after the 15:50 cutoff: high ignored, low counts
            Bar(Et(SellDay, 15, 59), 49.90, 49.95, 49.70, 49.80),
        };
        var close = AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), bars, P).ExitAtClose!;
        Assert.Equal("FALLBACK", close.Status);
        Assert.Equal("FALLBACK_CLOSE", close.ExitReason);
        Assert.Equal(-0.4m, close.ReturnPct);
        Assert.Equal(-0.6m, close.WorstPricePct);
    }

    /// <summary>A missing 09:30 bar makes the OPEN variant DATA? (no nearest-bar substitution) while CLOSE still
    /// resolves. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void MissingOpenBarIsData()
    {
        var bars = Day2Bars().Where(b => b.Timestamp != Et(SellDay, 9, 30)).ToArray();
        var result = AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), bars, P);
        Assert.Equal("DATA?", result.ExitAtOpen!.Status);
        Assert.Null(result.ExitAtOpen.ReturnPct);
        Assert.Equal("LIMIT_FILLED", result.ExitAtClose!.Status);
    }

    /// <summary>The sell-at-open benchmark sells at the 09:30 bar open with no limit; worst price is the lowest low held
    /// before the open; a missing 09:30 bar is DATA?. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void SellAtOpenBenchmark()
    {
        var result = AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), Day2Bars(), P);
        var bench = result.ExitSellAtOpen!;
        Assert.Equal("SOLD_AT_OPEN", bench.Status);
        Assert.Equal(50.10m, bench.ExitPrice);
        Assert.Equal(0.2m, bench.ReturnPct);
        Assert.Equal(-0.2m, bench.WorstPricePct);
        Assert.Equal(Et(SellDay, 9, 30), bench.ExitAtUtc);

        var missing = Day2Bars().Where(b => b.Timestamp != Et(SellDay, 9, 30)).ToArray();
        var data = AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), missing, P).ExitSellAtOpen!;
        Assert.Equal("DATA?", data.Status);
        Assert.Null(data.ReturnPct);
    }

    /// <summary>When Day 2 opens at or above the sell limit, a resting limit sell fills at the open price, not at the
    /// limit; the OPEN variant's limit stops at 09:29, so it exits at the same open as a fallback. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void GapUpAboveLimitFillsAtTheOpen()
    {
        var bars = new[]
        {
            Bar(Et(SellDay, 7, 0), 50.00, 50.20, 49.90, 50.10),
            Bar(Et(SellDay, 9, 30), 50.40, 50.50, 50.35, 50.45),
            Bar(Et(SellDay, 15, 59), 50.40, 50.45, 50.35, 50.40),
        };
        var result = AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), bars, P);
        Assert.Equal(50.25m, result.SellLimit);
        var close = result.ExitAtClose!;
        Assert.Equal("LIMIT_FILLED", close.Status);
        Assert.Equal("TRADE_THROUGH_AT_OPEN", close.ExitReason);
        Assert.Equal(50.40m, close.ExitPrice);
        Assert.Equal(0.8m, close.ReturnPct);
        Assert.Equal("FALLBACK", result.ExitAtOpen!.Status);
        Assert.Equal(0.8m, result.ExitAtOpen.ReturnPct);
        Assert.Equal(0.8m, result.ExitSellAtOpen!.ReturnPct);
    }

    /// <summary>PENDING and INCOMPLETE shadow outcomes stay unresolved; a window for other dates is INCOMPLETE.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void UnresolvedWindows()
    {
        Assert.Equal("PENDING", AutomatedOvernightShadow.Resolve(Row() with { Outcome = "PENDING" }, null, null, P).Status);
        Assert.Equal("INCOMPLETE", AutomatedOvernightShadow.Resolve(Row() with { Outcome = "INCOMPLETE" }, Window(50m), null, P).Status);
        var wrong = Window(50m) with { PreviousSessionDate = BuyDay.AddDays(-1) };
        Assert.Equal("INCOMPLETE", AutomatedOvernightShadow.Resolve(Row(), wrong, Day2Bars(), P).Status);
        Assert.Equal("INCOMPLETE", AutomatedOvernightShadow.Resolve(Row(), Window(50m) with { ReferenceClose = null }, Day2Bars(), P).Status);
    }

    /// <summary>The summary counts plans and outcomes and aggregates each variant over resolved rows.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void SummaryAggregates()
    {
        var results = new[]
        {
            AutomatedOvernightShadow.Resolve(Row(), Window(50.00m), Day2Bars(), P),
            AutomatedOvernightShadow.Resolve(Row(), Window(50.07m), Day2Bars(), P),
            AutomatedOvernightShadow.Resolve(Row() with { WindowAtFirstReady = "LATE" }, Window(50m), Day2Bars(), P),
            AutomatedOvernightShadow.Resolve(Row() with { Outcome = "PENDING" }, null, null, P),
            AutomatedOvernightShadow.Resolve(Row() with { Signalled = false, FirstReadyAtUtc = null }, null, null, P),
        };
        var summary = AutomatedOvernightShadow.Summarize(results, P);
        Assert.Equal(4, summary.Signalled);
        Assert.Equal(3, summary.Planned);
        Assert.Equal(1, summary.NoOrder);
        Assert.Equal(1, summary.BuyNotFilled);
        Assert.Equal(1, summary.Resolved);
        Assert.Equal(1, summary.PendingOrIncomplete);
        Assert.Equal(1, summary.ExitAtOpen.Resolved);
        Assert.Equal(0.2m, summary.ExitAtOpen.MeanReturnPct);
        Assert.Equal(1, summary.ExitAtClose.LimitExits);
        Assert.Equal(1, summary.ExitAtClose.Wins);
        Assert.Equal(-0.2m, summary.ExitAtClose.WorstPricePct);
        Assert.Equal(1, summary.SellAtOpen!.Resolved);
        Assert.Equal(0.2m, summary.SellAtOpen.MeanReturnPct);
        Assert.Equal(0, summary.SellAtOpen.LimitExits);
        Assert.Equal("AUTO-OVERNIGHT-SHADOW-2", summary.Version);
    }

    // ---------- helpers (synthetic test data) ----------

    private static ReadyShadowRow Row(decimal target = 0.5m, DateTimeOffset? readyAt = null) =>
        new("TEST", BuyDay, SellDay, 3, true, readyAt ?? Et(BuyDay, 15, 30), 50.25m, 50.00m, 3.00m, "READY", "TOUCHED", 50.30m, "FINAL_HOUR")
        {
            MedianOvernightPct20 = target,
            MedianOvernightSource = "LOGGED_AT_READY"
        };

    private static BoringOvernightSellWindowAudit Window(decimal referenceClose) =>
        new(BuyDay, SellDay, Et(BuyDay, 15, 59), referenceClose, Et(SellDay, 7, 0), Et(SellDay, 20, 0), 780, 400,
            0, Array.Empty<DateTimeOffset>(), null, null, 50.30m, true);

    private static MarketBar[] Day2Bars() => new[]
    {
        Bar(Et(SellDay, 7, 0), 50.00, 50.20, 49.90, 50.10),
        Bar(Et(SellDay, 8, 0), 50.10, 50.25, 50.00, 50.20),    // touch at the limit, no trade-through
        Bar(Et(SellDay, 9, 30), 50.10, 50.20, 50.05, 50.15),
        Bar(Et(SellDay, 9, 31), 50.15, 50.30, 50.10, 50.28),   // trade-through
        Bar(Et(SellDay, 15, 59), 50.40, 50.45, 50.35, 50.40),
    };

    private static MarketBar Bar(DateTimeOffset at, double open, double high, double low, double close) =>
        new("TEST", at, open, high, low, close, 1000, "Alpaca", "sip", "1m");

    private static DateTimeOffset Et(DateOnly date, int hour, int minute)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }
}
