using MomentumCommandCenterV2.API.MarketData;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: ControlGroupSummary
/// PURPOSE: Stage 0 aggregate for one control-group label (READY, LATE_READY, BLOCKED, DATA?, NOT_READY, OTHER): the same
/// plan counts and exit aggregates as the READY-timed Stage 0 summary, but every row uses the same fixed 15:30 ET rule.
/// WHEN CALLED: Returned on ReadyShadowReport.ControlGroups.
/// </summary>
public sealed record ControlGroupSummary(string Group, int Sessions, AutomatedOvernightShadowSummary Summary);

/// <summary>
/// TYPE: ControlGroupShadow
/// PURPOSE: Control group for the Automated Overnight Stage 0 shadow log (operator "Yes, build it", 2026-12-15). Applies
/// the same simulated plan and exits to EVERY symbol MCC evaluated in a buy window, READY or not, at one fixed decision
/// time (15:30 ET, or 30 minutes before an early close) using only data known then: the buy-day 15:30 ET SIP 1m close
/// as the reference price and the 20-night median overnight return from the latest candidate snapshot at or before that
/// time. This answers "do READY sessions do better than the rest of what MCC looked at?" with no hindsight about which
/// symbols to include, and keeps the READY-timed Stage 0 numbers untouched. Research only; no order is placed.
/// WHEN CALLED: By BoringOvernightReadyService.GetShadowSummaryAsync for each shadow-log row, and by unit tests.
/// </summary>
public static class ControlGroupShadow
{
    /// <summary>Minutes before the regular close at which the control decision is taken (15:30 ET on a normal day).</summary>
    public const int DecisionMinutesBeforeClose = 30;

    /// <summary>Version stamp of the control-group rules.</summary>
    public const string Version = "CONTROL-GROUP-1";

    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>
    /// METHOD: DecisionUtc
    /// PURPOSE: The fixed decision time for a buy session: regular close minus 30 minutes, as a UTC instant.
    /// WHEN CALLED: By Resolve and by the service when it looks up the reference bar and the snapshot.
    /// </summary>
    public static DateTimeOffset DecisionUtc(DateOnly buyDate)
    {
        var local = buyDate.ToDateTime(UsEquitiesSessionCalendar.GetRegularClose(buyDate).AddMinutes(-DecisionMinutesBeforeClose),
            DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>
    /// METHOD: GroupOf
    /// PURPOSE: Label for a shadow row: READY (final-hour READY), LATE_READY (observe-only), or the last status of a row that
    /// never signalled (BLOCKED, DATA?, NOT_READY, anything else is OTHER).
    /// WHEN CALLED: By Summarize.
    /// </summary>
    public static string GroupOf(ReadyShadowRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Signalled)
            return string.Equals(row.WindowAtFirstReady, "LATE", StringComparison.OrdinalIgnoreCase) ? "LATE_READY" : "READY";
        return row.LastStatus switch { "BLOCKED" => "BLOCKED", "DATA?" => "DATA?", "NOT_READY" => "NOT_READY", _ => "OTHER" };
    }

    /// <summary>
    /// METHOD: WindowState
    /// PURPOSE: RESOLVED when the Day 2 SIP window has ended (+ the 16-minute SIP delay), is captured and complete;
    /// INCOMPLETE when captured but not complete; otherwise PENDING (not ended or not in the bar store).
    /// WHEN CALLED: By Resolve.
    /// </summary>
    public static string WindowState(BoringOvernightSellWindowAudit? window, DateOnly sellDate, DateTimeOffset nowUtc)
    {
        var endLocal = sellDate.ToDateTime(new TimeOnly(20, 0), DateTimeKind.Unspecified);
        var endUtc = new DateTimeOffset(endLocal, Eastern.GetUtcOffset(endLocal)).ToUniversalTime();
        if (nowUtc < endUtc + AlpacaDailyMarketDataClient.SipDelay || window is null) return "PENDING";
        return window.CoverageComplete && window.HighestEligiblePrice is not null ? "RESOLVED" : "INCOMPLETE";
    }

    /// <summary>
    /// METHOD: Resolve
    /// PURPOSE: Plans and simulates the Stage 0 order for one row at the fixed decision time. referenceBar is the buy-day
    /// decision-time 1m SIP bar (null = not in the store: NO_ORDER_DATA, never a nearby bar); median is the 20-night median
    /// overnight return known at that time (null or not positive = no order). The row's READY timing, price and target are
    /// ignored on purpose.
    /// WHEN CALLED: By the shadow summary for every row, signalled or not.
    /// </summary>
    public static AutomatedOvernightShadowResult Resolve(
        ReadyShadowRow row,
        MarketBar? referenceBar,
        decimal? medianPct,
        string? medianSource,
        BoringOvernightSellWindowAudit? window,
        IReadOnlyList<MarketBar>? day2Bars,
        DateTimeOffset nowUtc,
        AutomatedOvernightShadowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(row);
        var decisionUtc = DecisionUtc(row.BuySessionDate);
        var state = WindowState(window, row.SellSessionDate, nowUtc);
        // The READY-timed fields are replaced by the fixed-time ones. Outcome is only a technical gate for Resolve:
        // NOT_TOUCHED stands for "Day 2 window complete", PENDING/INCOMPLETE pass through.
        var synthetic = row with
        {
            Signalled = true,
            FirstReadyAtUtc = decisionUtc,
            WindowAtFirstReady = "FINAL_HOUR",
            ReferencePriceAtFirstReady = referenceBar is { Close: > 0 } ? (decimal)referenceBar.Close : null,
            MedianOvernightPct20 = medianPct,
            MedianOvernightSource = medianSource,
            Outcome = state == "RESOLVED" ? "NOT_TOUCHED" : state,
            Automation = null,
            Control = null
        };
        return AutomatedOvernightShadow.Resolve(synthetic, window, day2Bars, parameters);
    }

    /// <summary>
    /// METHOD: Summarize
    /// PURPOSE: Groups the control results by label and aggregates each group with the Stage 0 summary rules.
    /// WHEN CALLED: By the shadow summary after Resolve has run on every row.
    /// </summary>
    public static IReadOnlyList<ControlGroupSummary> Summarize(
        IReadOnlyList<ReadyShadowRow> rows, AutomatedOvernightShadowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var order = new[] { "READY", "LATE_READY", "NOT_READY", "BLOCKED", "DATA?", "OTHER" };
        return rows
            .Where(r => r.Control is not null)
            .GroupBy(GroupOf)
            .OrderBy(g => Array.IndexOf(order, g.Key) is var i && i < 0 ? order.Length : i)
            .Select(g => new ControlGroupSummary(g.Key, g.Count(),
                AutomatedOvernightShadow.Summarize(g.Select(r => r.Control!).ToArray(), parameters)))
            .ToArray();
    }
}
