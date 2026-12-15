using MomentumCommandCenterV2.API.BoringOvernight;
using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ControlGroupShadowTests
/// PURPOSE: Verifies the Stage 0 control group: the fixed decision time (15:30 ET, 12:30 ET on an early close), that a
/// row that never signalled READY still gets a plan from the decision-time bar and the median overnight return, that the
/// row's own READY timing, price and target are ignored, no-order cases (missing bar, missing or non-positive median),
/// pending/incomplete windows, group labels and the per-group summary. All prices and bars are synthetic test data.
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class ControlGroupShadowTests
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly DateOnly BuyDay = new(2026, 11, 16);   // Monday, standard time
    private static readonly DateOnly SellDay = new(2026, 11, 17);
    private static readonly AutomatedOvernightShadowParameters P = AutomatedOvernightShadowParameters.Default;

    /// <summary>The decision time is the regular close minus 30 minutes. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void DecisionTimeIsThirtyMinutesBeforeTheClose()
    {
        Assert.Equal(Et(BuyDay, 15, 30), ControlGroupShadow.DecisionUtc(BuyDay));
        Assert.Equal(Et(new DateOnly(2026, 11, 27), 12, 30), ControlGroupShadow.DecisionUtc(new DateOnly(2026, 11, 27)));
    }

    /// <summary>A BLOCKED row that never signalled still gets a plan and a simulated outcome at the decision time.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void NonSignalledRowIsSimulated()
    {
        var result = ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), 0.5m, "SNAPSHOT_AT_DECISION_TIME", Window(), Day2Bars(), After(), P);
        Assert.Equal("PLANNED", result.Plan.Status);
        Assert.Equal(50.06m, result.Plan.BuyLimit);
        Assert.Equal(Et(BuyDay, 15, 50), result.Plan.AuctionCutoffUtc);
        Assert.Equal("RESOLVED", result.Status);
        Assert.Equal(50.00m, result.SimulatedFill);
        Assert.Equal(50.25m, result.SellLimit);
        Assert.Equal(0.2m, result.ExitSellAtOpen!.ReturnPct);
        Assert.Equal("SNAPSHOT_AT_DECISION_TIME", result.Plan.TargetSource);
    }

    /// <summary>The row's own READY timing, price, target and late-window flag do not change the control plan.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ReadyTimedFieldsAreIgnored()
    {
        var odd = BlockedRow() with
        {
            Signalled = true, FirstReadyAtUtc = Et(BuyDay, 15, 59), WindowAtFirstReady = "LATE",
            ReferencePriceAtFirstReady = 99.99m, TargetReturnPct = 9m, MedianOvernightPct20 = 7m, Outcome = "TOUCHED"
        };
        var result = ControlGroupShadow.Resolve(odd, RefBar(50.00), 0.5m, "X", Window(), Day2Bars(), After(), P);
        Assert.Equal("PLANNED", result.Plan.Status);
        Assert.Equal(50.00m, result.Plan.ReferencePrice);
        Assert.Equal(0.5m, result.Plan.TargetReturnPct);
        Assert.Equal(50.25m, result.SellLimit);
    }

    /// <summary>No decision-time bar (never a nearby bar), no median, or a median at or below zero: no order.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void NoOrderWithoutBarOrPositiveMedian()
    {
        Assert.Equal("NO_ORDER_DATA", ControlGroupShadow.Resolve(BlockedRow(), null, 0.5m, "X", Window(), Day2Bars(), After(), P).Plan.Status);
        Assert.Equal("NO_ORDER_NO_MEDIAN_TARGET", ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), null, null, Window(), Day2Bars(), After(), P).Plan.Status);
        Assert.Equal("NO_ORDER_NO_MEDIAN_TARGET", ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), 0m, "X", Window(), Day2Bars(), After(), P).Plan.Status);
        Assert.Equal("NO_ORDER_NO_MEDIAN_TARGET", ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), -0.2m, "X", Window(), Day2Bars(), After(), P).Plan.Status);
    }

    /// <summary>A window not in the store or not yet ended is PENDING; a captured but incomplete window is INCOMPLETE.
    /// WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void WindowStates()
    {
        Assert.Equal("PENDING", ControlGroupShadow.WindowState(null, SellDay, After()));
        Assert.Equal("PENDING", ControlGroupShadow.WindowState(Window(), SellDay, Et(SellDay, 20, 10)));   // inside the 16-minute delay
        Assert.Equal("RESOLVED", ControlGroupShadow.WindowState(Window(), SellDay, Et(SellDay, 20, 17)));
        Assert.Equal("INCOMPLETE", ControlGroupShadow.WindowState(Window() with { CoverageComplete = false }, SellDay, After()));
        Assert.Equal("PENDING", ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), 0.5m, "X", null, null, After(), P).Status);
    }

    /// <summary>Group labels and the per-group summary. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void GroupsAndSummary()
    {
        Assert.Equal("READY", ControlGroupShadow.GroupOf(BlockedRow() with { Signalled = true, WindowAtFirstReady = "FINAL_HOUR" }));
        Assert.Equal("LATE_READY", ControlGroupShadow.GroupOf(BlockedRow() with { Signalled = true, WindowAtFirstReady = "LATE" }));
        Assert.Equal("BLOCKED", ControlGroupShadow.GroupOf(BlockedRow()));
        Assert.Equal("DATA?", ControlGroupShadow.GroupOf(BlockedRow() with { LastStatus = "DATA?" }));
        Assert.Equal("NOT_READY", ControlGroupShadow.GroupOf(BlockedRow() with { LastStatus = "NOT_READY" }));
        Assert.Equal("OTHER", ControlGroupShadow.GroupOf(BlockedRow() with { LastStatus = "OUTSIDE_BUY_WINDOW" }));

        var resolved = ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), 0.5m, "X", Window(), Day2Bars(), After(), P);
        var noMedian = ControlGroupShadow.Resolve(BlockedRow(), RefBar(50.00), null, null, Window(), Day2Bars(), After(), P);
        var rows = new[]
        {
            BlockedRow() with { Control = resolved },
            BlockedRow() with { Control = noMedian },
            BlockedRow() with { Signalled = true, WindowAtFirstReady = "FINAL_HOUR", Control = resolved },
            BlockedRow() with { Control = null },   // not simulated: excluded
        };
        var groups = ControlGroupShadow.Summarize(rows, P);
        Assert.Equal(new[] { "READY", "BLOCKED" }, groups.Select(g => g.Group).ToArray());
        var blocked = groups.Single(g => g.Group == "BLOCKED");
        Assert.Equal(2, blocked.Sessions);
        Assert.Equal(1, blocked.Summary.NoOrder);
        Assert.Equal(1, blocked.Summary.Resolved);
        Assert.Equal(0.2m, blocked.Summary.SellAtOpen!.MeanReturnPct);
    }

    // ---------- helpers (synthetic test data) ----------

    private static ReadyShadowRow BlockedRow() =>
        new("TEST", BuyDay, SellDay, 2, false, null, null, null, null, "BLOCKED", "NOT_SIGNALLED", null, null);

    private static DateTimeOffset After() => Et(SellDay, 21, 0);

    private static MarketBar RefBar(double close) =>
        new("TEST", Et(BuyDay, 15, 30), close, close + 0.1, close - 0.1, close, 1000, "Alpaca", "sip", "1m");

    private static BoringOvernightSellWindowAudit Window() =>
        new(BuyDay, SellDay, Et(BuyDay, 15, 59), 50.00m, Et(SellDay, 7, 0), Et(SellDay, 20, 0), 780, 400,
            0, Array.Empty<DateTimeOffset>(), null, null, 50.30m, true);

    private static MarketBar[] Day2Bars() => new[]
    {
        Bar(Et(SellDay, 7, 0), 50.00, 50.20, 49.90, 50.10),
        Bar(Et(SellDay, 8, 0), 50.10, 50.25, 50.00, 50.20),
        Bar(Et(SellDay, 9, 30), 50.10, 50.20, 50.05, 50.15),
        Bar(Et(SellDay, 9, 31), 50.15, 50.30, 50.10, 50.28),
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
