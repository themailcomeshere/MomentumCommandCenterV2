using MomentumCommandCenterV2.API.MarketData;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: AutomatedOvernightShadowParameters
/// PURPOSE: Provisional Stage 0 (shadow-only) rules for the order plan an automated Boring Overnight would have used:
/// a Limit-on-Close buy whose limit allows at most BuyEdgeShare of the target return (capped at BuyCapPct, at least one
/// tick) above the price at the first READY, and a sell limit from the simulated fill. The target return is the
/// symbol's 20-night median overnight return known at the first READY (operator decision 2026-12-15: the target is not
/// a fixed +0.5%). These are starting values, not fitted or validated. No order is ever submitted.
/// WHEN CALLED: Read by <see cref="AutomatedOvernightShadow"/>; echoed in every shadow summary for provenance.
/// </summary>
public sealed record AutomatedOvernightShadowParameters(
    decimal BuyEdgeShare = 0.25m,
    decimal BuyCapPct = 0.15m,
    decimal Tick = 0.01m,
    int AuctionCutoffMinutesBeforeClose = 10)
{
    /// <summary>Version stamp of the plan and simulation rules; change it whenever a rule or default changes.</summary>
    public const string Version = "AUTO-OVERNIGHT-SHADOW-2";

    /// <summary>The provisional defaults used by the shadow summary.</summary>
    public static AutomatedOvernightShadowParameters Default { get; } = new();
}

/// <summary>
/// TYPE: AutomatedOvernightShadowPlan
/// PURPOSE: The order plan automation would have formed at the session's first READY, using only data known then.
/// Status: PLANNED, NO_SIGNAL, NO_ORDER_LATE_WINDOW, NO_ORDER_AFTER_AUCTION_CUTOFF, NO_ORDER_DATA or
/// NO_ORDER_NO_MEDIAN_TARGET (the 20-night median overnight return is missing or not positive). TargetReturnPct is that
/// median; TargetSource says where it came from.
/// WHEN CALLED: Built by <see cref="AutomatedOvernightShadow.Plan"/>.
/// </summary>
public sealed record AutomatedOvernightShadowPlan(
    string Status,
    string Version,
    decimal? ReferencePrice,
    decimal? TargetReturnPct,
    decimal? BuyAllowancePct,
    decimal? BuyLimit,
    DateTimeOffset? AuctionCutoffUtc,
    string Detail)
{
    /// <summary>Where the target % came from (LOGGED_AT_READY or SNAPSHOT_BEFORE_FIRST_READY); null without a target.</summary>
    public string? TargetSource { get; init; }
}

/// <summary>
/// TYPE: AutomatedOvernightExitResult
/// PURPOSE: Simulated Day 2 exit for one fallback variant (OPEN or CLOSE). Status LIMIT_FILLED (a 1m high traded at
/// least one tick through the sell limit), FALLBACK (exit at the 09:30 bar open or the final regular-session bar close)
/// or DATA? (the fallback bar is absent; no nearest-bar substitution). WorstPricePct is the lowest price held before the
/// exit, relative to the simulated fill. Research only: bars are not quotes and a trade-through is not a fill.
/// WHEN CALLED: Built by <see cref="AutomatedOvernightShadow.Resolve"/>.
/// </summary>
public sealed record AutomatedOvernightExitResult(
    string Variant,
    string Status,
    decimal? ExitPrice,
    DateTimeOffset? ExitAtUtc,
    string? ExitReason,
    decimal? ReturnPct,
    decimal? WorstPricePct,
    bool TouchedWithoutTradeThrough,
    string Detail);

/// <summary>
/// TYPE: AutomatedOvernightShadowResult
/// PURPOSE: Plan plus simulated outcome for one symbol and buy session. Status: NO_ORDER, PENDING, INCOMPLETE,
/// BUY_NOT_FILLED (zero position) or RESOLVED.
/// WHEN CALLED: Attached to each ReadyShadowRow by the shadow summary.
/// </summary>
public sealed record AutomatedOvernightShadowResult(
    AutomatedOvernightShadowPlan Plan,
    string Status,
    decimal? SimulatedFill,
    decimal? SellLimit,
    AutomatedOvernightExitResult? ExitAtOpen,
    AutomatedOvernightExitResult? ExitAtClose,
    string Detail)
{
    /// <summary>Benchmark: sell everything at the Day 2 09:30 bar open with no limit order (status SOLD_AT_OPEN or DATA?).</summary>
    public AutomatedOvernightExitResult? ExitSellAtOpen { get; init; }

    /// <summary>SPY's overnight move for the same buy and sell sessions, percent: Daily close on the buy day to Daily open on
    /// the sell day (delayed SIP). Null when either bar is missing; never estimated. Market-adjusted return = return minus this.</summary>
    public decimal? SpyOvernightPct { get; init; }
}

/// <summary>
/// TYPE: AutomatedOvernightVariantSummary
/// PURPOSE: Aggregate of resolved exits for one fallback variant. Returns are gross percentages from the simulated fill
/// (no fees, spread or slippage: Data not found in sources).
/// WHEN CALLED: Built by <see cref="AutomatedOvernightShadow.Summarize"/>.
/// </summary>
public sealed record AutomatedOvernightVariantSummary(
    string Variant,
    int Resolved,
    int LimitExits,
    int Wins,
    decimal? MeanReturnPct,
    decimal? MedianReturnPct,
    decimal? WorstReturnPct,
    decimal? WorstPricePct);

/// <summary>
/// TYPE: AutomatedOvernightShadowSummary
/// PURPOSE: Report-level Stage 0 counts and the two fallback-variant aggregates, with the parameters used.
/// WHEN CALLED: Returned on ReadyShadowReport.Automation.
/// </summary>
public sealed record AutomatedOvernightShadowSummary(
    string Version,
    AutomatedOvernightShadowParameters Parameters,
    int Signalled,
    int Planned,
    int NoOrder,
    int BuyNotFilled,
    int Resolved,
    int PendingOrIncomplete,
    AutomatedOvernightVariantSummary ExitAtOpen,
    AutomatedOvernightVariantSummary ExitAtClose,
    string Note)
{
    /// <summary>Benchmark aggregate for selling at the Day 2 open with no limit.</summary>
    public AutomatedOvernightVariantSummary? SellAtOpen { get; init; }
}

/// <summary>
/// TYPE: AutomatedOvernightShadow
/// PURPOSE: Stage 0 of Automated Overnight. Pure, deterministic simulation of the orders automation would have placed
/// for each READY session in the shadow log, resolved from the persisted delayed-SIP Day 2 window:
///  1. Plan at the first READY: Limit-on-Close buy limit = round down to tick of price x (1 + allowance), allowance =
///     max(1 tick, min(BuyEdgeShare x target %, BuyCapPct)). No order for an observe-only LATE READY or a READY at or
///     after the closing-auction cutoff (regular close minus AuctionCutoffMinutesBeforeClose).
///  2. Buy fill: the buy-day 15:59 ET (12:59 early close) SIP 1m close stands in for the closing-auction price. It fills
///     at that price when at or below the limit; otherwise BUY_NOT_FILLED (zero position).
///  3. Sell limit = round up to tick of fill x (1 + target %), worked from 07:00 ET on Day 2. A minute counts as filled
///     only when its high is at least one tick above the limit (trade-through), never on a bare touch.
///  4. Fallback OPEN: limit works 07:00-09:29; otherwise exit at the 09:30 bar open.
///     Fallback CLOSE: limit works until the auction cutoff; otherwise exit at the final regular-session bar close.
/// Never READY, never a quote, never an order (order submission stays NOT IMPLEMENTED).
/// WHEN CALLED: By BoringOvernightReadyService.GetShadowSummaryAsync and unit tests.
/// </summary>
public static class AutomatedOvernightShadow
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>
    /// METHOD: Plan
    /// PURPOSE: Builds the order plan from the row's first READY (time, price, target %, window) only.
    /// WHEN CALLED: By Resolve for every shadow row.
    /// </summary>
    public static AutomatedOvernightShadowPlan Plan(ReadyShadowRow row, AutomatedOvernightShadowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(parameters);
        var version = AutomatedOvernightShadowParameters.Version;
        if (!row.Signalled || row.FirstReadyAtUtc is null)
            return new("NO_SIGNAL", version, null, null, null, null, null, "No READY in this session; nothing to plan.");
        if (string.Equals(row.WindowAtFirstReady, "LATE", StringComparison.OrdinalIgnoreCase))
            return new("NO_ORDER_LATE_WINDOW", version, row.ReferencePriceAtFirstReady, row.TargetReturnPct, null, null, null,
                "First READY came in the observe-only late window (after the regular close); automation places no order.");
        if (!UsEquitiesSessionCalendar.IsTradingSession(row.BuySessionDate))
            return new("NO_ORDER_DATA", version, row.ReferencePriceAtFirstReady, row.TargetReturnPct, null, null, null,
                $"Buy date {row.BuySessionDate:yyyy-MM-dd} is not a trading session in the MCC calendar.");
        var cutoffUtc = EasternToUtc(row.BuySessionDate,
            UsEquitiesSessionCalendar.GetRegularClose(row.BuySessionDate).AddMinutes(-parameters.AuctionCutoffMinutesBeforeClose));
        if (row.FirstReadyAtUtc.Value >= cutoffUtc)
            return new("NO_ORDER_AFTER_AUCTION_CUTOFF", version, row.ReferencePriceAtFirstReady, row.TargetReturnPct, null, null, cutoffUtc,
                $"First READY at {row.FirstReadyAtUtc.Value:O} is at or after the closing-auction cutoff {cutoffUtc:O}; a Limit-on-Close could not be entered.");
        if (row.ReferencePriceAtFirstReady is not > 0m)
            return new("NO_ORDER_DATA", version, null, null, null, null, cutoffUtc,
                "The first READY has no positive price; no plan is formed. Data not found in sources.");
        if (row.MedianOvernightPct20 is not > 0m)
            return new("NO_ORDER_NO_MEDIAN_TARGET", version, row.ReferencePriceAtFirstReady, row.MedianOvernightPct20, null, null, cutoffUtc,
                row.MedianOvernightPct20 is null
                    ? "No 20-night median overnight return was recorded at the first READY, so there is no target. Data not found in sources."
                    : $"The 20-night median overnight return is {row.MedianOvernightPct20:0.####}%, not positive: no positive expected edge, so no order.");

        var reference = row.ReferencePriceAtFirstReady.Value;
        var target = row.MedianOvernightPct20.Value;
        var tickPct = parameters.Tick / reference * 100m;
        var allowancePct = Math.Max(tickPct, Math.Min(parameters.BuyEdgeShare * target, parameters.BuyCapPct));
        var buyLimit = RoundDownToTick(reference * (1m + allowancePct / 100m), parameters.Tick);
        return new("PLANNED", version, reference, target, decimal.Round(allowancePct, 4), buyLimit, cutoffUtc,
            $"Limit-on-Close buy {buyLimit:0.00} = {reference:0.00} x (1 + {decimal.Round(allowancePct, 4):0.####}%), entered before {cutoffUtc:O}. Sell target {target:0.####}% = 20-night median overnight return.")
        { TargetSource = row.MedianOvernightSource };
    }

    /// <summary>
    /// METHOD: Resolve
    /// PURPOSE: Plans the row and, once its Day 2 window is complete (row outcome TOUCHED or NOT_TOUCHED), simulates the
    /// buy fill and both fallback exits from the window's reference close and the Day 2 1m SIP bars.
    /// WHEN CALLED: By the shadow summary for every row; window and bars are null when not available.
    /// </summary>
    public static AutomatedOvernightShadowResult Resolve(
        ReadyShadowRow row,
        BoringOvernightSellWindowAudit? window,
        IReadOnlyList<MarketBar>? day2Bars,
        AutomatedOvernightShadowParameters parameters)
    {
        var plan = Plan(row, parameters);
        if (plan.Status != "PLANNED")
            return new(plan, "NO_ORDER", null, null, null, null, plan.Detail);
        if (row.Outcome is not ("TOUCHED" or "NOT_TOUCHED") || window is null)
            return new(plan, row.Outcome == "INCOMPLETE" ? "INCOMPLETE" : "PENDING", null, null, null, null,
                $"Day 2 SIP window not resolved yet (shadow outcome {row.Outcome}).");
        if (window.PreviousSessionDate != row.BuySessionDate || window.SellSessionDate != row.SellSessionDate)
            return new(plan, "INCOMPLETE", null, null, null, null,
                $"Window {window.PreviousSessionDate:yyyy-MM-dd}->{window.SellSessionDate:yyyy-MM-dd} does not match the buy/sell dates {row.BuySessionDate:yyyy-MM-dd}->{row.SellSessionDate:yyyy-MM-dd}.");
        if (window.ReferenceClose is not > 0m)
            return new(plan, "INCOMPLETE", null, null, null, null,
                "The buy-day closing 1m SIP bar is missing, so the Limit-on-Close fill cannot be simulated. Data not found in sources.");

        var closeProxy = window.ReferenceClose.Value;
        if (closeProxy > plan.BuyLimit!.Value)
            return new(plan, "BUY_NOT_FILLED", null, null, null, null,
                $"Closing price proxy {closeProxy:0.00} is above the Limit-on-Close limit {plan.BuyLimit:0.00}: no fill, zero position.");
        if (day2Bars is null)
            return new(plan, "INCOMPLETE", closeProxy, null, null, null, "Day 2 1m SIP bars were not read. Data not found in sources.");

        var fill = closeProxy;
        var sellLimit = RoundUpToTick(fill * (1m + plan.TargetReturnPct!.Value / 100m), parameters.Tick);
        var bars = day2Bars
            .Where(b => string.Equals(b.Timeframe, "1m", StringComparison.OrdinalIgnoreCase))
            .Where(b => b.Timestamp >= window.WindowStartUtc && b.Timestamp < window.WindowEndUtcExclusive)
            .GroupBy(b => b.Timestamp).Select(g => g.Last())
            .OrderBy(b => b.Timestamp)
            .ToArray();
        var sellDate = window.SellSessionDate;
        var regularClose = UsEquitiesSessionCalendar.GetRegularClose(sellDate);
        var openUtc = EasternToUtc(sellDate, new TimeOnly(9, 30));
        var closeBarUtc = EasternToUtc(sellDate, regularClose.AddMinutes(-1));
        var cutoffUtc = EasternToUtc(sellDate, regularClose.AddMinutes(-parameters.AuctionCutoffMinutesBeforeClose));
        var openBar = bars.FirstOrDefault(b => b.Timestamp == openUtc);
        var closeBar = bars.FirstOrDefault(b => b.Timestamp == closeBarUtc);

        var atOpen = Exit("OPEN", bars, fill, sellLimit, parameters.Tick, openUtc,
            openBar is null ? null : (decimal)openBar.Open, openUtc, "FALLBACK_OPEN", includeFallbackBarLow: false, openUtc);
        var atClose = Exit("CLOSE", bars, fill, sellLimit, parameters.Tick, cutoffUtc,
            closeBar is null ? null : (decimal)closeBar.Close, closeBarUtc, "FALLBACK_CLOSE", includeFallbackBarLow: true, openUtc);
        var soldAtOpen = SellAtOpen(bars, fill, openUtc, openBar is null ? null : (decimal)openBar.Open);
        return new(plan, "RESOLVED", fill, sellLimit, atOpen, atClose,
            $"Filled at the closing price proxy {fill:0.00} (15:59 ET SIP 1m close, not the official auction print); sell limit {sellLimit:0.00} (+{plan.TargetReturnPct:0.####}%).")
        { ExitSellAtOpen = soldAtOpen };
    }

    /// <summary>
    /// METHOD: Summarize
    /// PURPOSE: Counts plans and outcomes and aggregates each fallback variant over RESOLVED rows.
    /// WHEN CALLED: By the shadow summary after Resolve has run on every row.
    /// </summary>
    public static AutomatedOvernightShadowSummary Summarize(
        IReadOnlyList<AutomatedOvernightShadowResult> results,
        AutomatedOvernightShadowParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(results);
        var signalled = results.Where(r => r.Plan.Status != "NO_SIGNAL").ToArray();
        var resolved = signalled.Where(r => r.Status == "RESOLVED").ToArray();
        return new AutomatedOvernightShadowSummary(
            AutomatedOvernightShadowParameters.Version, parameters,
            signalled.Length,
            signalled.Count(r => r.Plan.Status == "PLANNED"),
            signalled.Count(r => r.Status == "NO_ORDER"),
            signalled.Count(r => r.Status == "BUY_NOT_FILLED"),
            resolved.Length,
            signalled.Count(r => r.Status is "PENDING" or "INCOMPLETE"),
            Aggregate("OPEN", resolved.Select(r => r.ExitAtOpen)),
            Aggregate("CLOSE", resolved.Select(r => r.ExitAtClose)),
            "Stage 0 shadow simulation only: no order is placed. Buy = Limit-on-Close using the buy-day 15:59 ET SIP 1m close as the auction-price proxy; sell = limit (fill + the 20-night median overnight return) worked from 07:00 ET Day 2, counted only on a one-tick trade-through (a limit fills at the 09:30 open when the open is at or above it); fallback OPEN = 09:30 bar open, fallback CLOSE = final regular bar close. Gross returns, no fees, spread or slippage. Provisional parameters, not fitted.")
        {
            SellAtOpen = Aggregate("SELL_AT_OPEN", resolved.Select(r => r.ExitSellAtOpen))
        };
    }

    private static AutomatedOvernightVariantSummary Aggregate(string variant, IEnumerable<AutomatedOvernightExitResult?> exits)
    {
        var usable = exits.Where(e => e is { ReturnPct: not null }).Select(e => e!).ToArray();
        if (usable.Length == 0) return new(variant, 0, 0, 0, null, null, null, null);
        var returns = usable.Select(e => e.ReturnPct!.Value).OrderBy(x => x).ToArray();
        var middle = returns.Length / 2;
        var median = returns.Length % 2 == 1 ? returns[middle] : (returns[middle - 1] + returns[middle]) / 2m;
        return new(variant, usable.Length, usable.Count(e => e.Status == "LIMIT_FILLED"), returns.Count(r => r > 0m),
            decimal.Round(returns.Average(), 4), decimal.Round(median, 4), returns[0],
            usable.Any(e => e.WorstPricePct is not null) ? usable.Where(e => e.WorstPricePct is not null).Min(e => e.WorstPricePct!.Value) : null);
    }

    /// <summary>
    /// METHOD: Exit
    /// PURPOSE: Walks the Day 2 bars before limitEndUtc for a one-tick trade-through of the sell limit; otherwise exits
    /// at the fallback price. The low of the trade-through minute is excluded from the worst price (order inside the
    /// minute is unknown); for the CLOSE fallback the final bar's low is included because it is held through that bar.
    /// WHEN CALLED: By Resolve, once per fallback variant.
    /// </summary>
    private static AutomatedOvernightExitResult Exit(
        string variant,
        IReadOnlyList<MarketBar> bars,
        decimal fill,
        decimal sellLimit,
        decimal tick,
        DateTimeOffset limitEndUtc,
        decimal? fallbackPrice,
        DateTimeOffset fallbackAtUtc,
        string fallbackReason,
        bool includeFallbackBarLow,
        DateTimeOffset regularOpenUtc)
    {
        var worst = fill;
        var touched = false;
        foreach (var bar in bars.Where(b => b.Timestamp < limitEndUtc))
        {
            if ((decimal)bar.High >= sellLimit + tick)
            {
                // A resting limit sell fills at the opening price when the regular session opens at or above it.
                if (bar.Timestamp == regularOpenUtc && (decimal)bar.Open >= sellLimit)
                    return new(variant, "LIMIT_FILLED", (decimal)bar.Open, bar.Timestamp, "TRADE_THROUGH_AT_OPEN", Pct((decimal)bar.Open, fill), Pct(worst, fill), touched,
                        $"The 09:30 bar opened at {(decimal)bar.Open:0.00}, at or above the sell limit {sellLimit:0.00}: filled at the open.");
                return new(variant, "LIMIT_FILLED", sellLimit, bar.Timestamp, "TRADE_THROUGH", Pct(sellLimit, fill), Pct(worst, fill), touched,
                    $"1m high {(decimal)bar.High:0.00} traded through the sell limit {sellLimit:0.00} at {bar.Timestamp:O}.");
            }
            if ((decimal)bar.High >= sellLimit) touched = true;
            worst = Math.Min(worst, (decimal)bar.Low);
        }
        foreach (var bar in bars.Where(b => b.Timestamp >= limitEndUtc &&
                     (includeFallbackBarLow ? b.Timestamp <= fallbackAtUtc : b.Timestamp < fallbackAtUtc)))
            worst = Math.Min(worst, (decimal)bar.Low);
        if (fallbackPrice is null)
            return new(variant, "DATA?", null, null, null, null, Pct(worst, fill), touched,
                $"No SIP 1m bar at {fallbackAtUtc:O}, so the {variant} fallback exit has no price. No nearest-bar substitution. Data not found in sources.");
        worst = Math.Min(worst, fallbackPrice.Value);
        return new(variant, "FALLBACK", fallbackPrice, fallbackAtUtc, fallbackReason, Pct(fallbackPrice.Value, fill), Pct(worst, fill), touched,
            touched
                ? $"Limit {sellLimit:0.00} was touched but never traded through; exit at {fallbackPrice:0.00}."
                : $"Limit {sellLimit:0.00} not reached; exit at {fallbackPrice:0.00}.");
    }

    /// <summary>
    /// METHOD: SellAtOpen
    /// PURPOSE: Benchmark exit: hold from the simulated fill and sell at the Day 2 09:30 bar open with no limit order.
    /// Worst price is the lowest 1m low held before the open. A missing 09:30 bar gives DATA? (no substitution).
    /// WHEN CALLED: By Resolve, once per resolved row.
    /// </summary>
    private static AutomatedOvernightExitResult SellAtOpen(IReadOnlyList<MarketBar> bars, decimal fill, DateTimeOffset openUtc, decimal? openPrice)
    {
        var worst = bars.Where(b => b.Timestamp < openUtc).Select(b => (decimal)b.Low).Append(fill).Min();
        if (openPrice is null)
            return new("SELL_AT_OPEN", "DATA?", null, null, null, null, Pct(worst, fill), false,
                $"No SIP 1m bar at {openUtc:O}, so the sell-at-open benchmark has no price. No nearest-bar substitution. Data not found in sources.");
        worst = Math.Min(worst, openPrice.Value);
        return new("SELL_AT_OPEN", "SOLD_AT_OPEN", openPrice, openUtc, "MARKET_AT_OPEN", Pct(openPrice.Value, fill), Pct(worst, fill), false,
            $"No limit: sold at the 09:30 bar open {openPrice:0.00}.");
    }

    private static decimal Pct(decimal price, decimal fill) => decimal.Round((price / fill - 1m) * 100m, 4);

    private static decimal RoundDownToTick(decimal value, decimal tick) => Math.Floor(value / tick) * tick;

    private static decimal RoundUpToTick(decimal value, decimal tick) => Math.Ceiling(value / tick) * tick;

    private static DateTimeOffset EasternToUtc(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }
}
