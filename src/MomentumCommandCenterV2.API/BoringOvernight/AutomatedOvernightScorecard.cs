using System.Globalization;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: AutomatedScorecardCriterion
/// PURPOSE: One proposed Stage 0 pass criterion. Met is null when it cannot be measured yet.
/// WHEN CALLED: Part of <see cref="AutomatedOvernightScorecardReport"/>.
/// </summary>
public sealed record AutomatedScorecardCriterion(int Number, string Name, string PassMark, string Current, bool? Met);

/// <summary>
/// TYPE: AutomatedOvernightScorecardReport
/// PURPOSE: The Stage 0 scorecard. Status is APPROVED once the operator has approved the criteria (PROPOSED_NOT_APPROVED
/// before that). History only: it ends nothing, promotes nothing and is never a trade instruction.
/// WHEN CALLED: Returned on ReadyShadowReport.Scorecard.
/// </summary>
public sealed record AutomatedOvernightScorecardReport(
    string Status,
    int BuySessions,
    int ResolvedTrades,
    bool? AllMet,
    IReadOnlyList<AutomatedScorecardCriterion> Criteria,
    string ExitComparison,
    IReadOnlyList<string> Notes);

/// <summary>
/// TYPE: AutomatedOvernightScorecard
/// PURPOSE: Scores Stage 0 against the criteria proposed by Claude and approved by the operator on 2026-12-15 (see
/// docs/Engineering/Automated-Overnight-Pass-Criteria-Proposed-20261215.md), fixed before the data they judge arrives. The
/// headline measure is the Sell-at-open return minus SPY's close-to-open for the same night (market-adjusted), because
/// the plain overnight gap has been positive for reasons unrelated to MCC's selection. Gross returns; costs are Data not
/// found in sources, so the pass mark leaves headroom. Changes no rule.
/// WHEN CALLED: By GetShadowSummaryAsync and unit tests.
/// </summary>
public static class AutomatedOvernightScorecard
{
    /// <summary>True once the operator approves the criteria in chat. Approved as written on 2026-12-15 ("Approve the 7 pass
    /// criteria as written"); change a mark or this flag only by a new operator decision, editing the constants and the doc together.</summary>
    public const bool CriteriaApproved = true;

    /// <summary>Criterion 1: buy sessions with at least one resolved trade.</summary>
    public const int MinSessions = 20;
    /// <summary>Criterion 1: resolved trades.</summary>
    public const int MinTrades = 60;
    /// <summary>Criterion 2: market-adjusted mean, percentage points.</summary>
    public const decimal MinAdjustedMeanPct = 0.20m;
    /// <summary>Criterion 4: share of buy sessions with a positive market-adjusted mean.</summary>
    public const decimal MinPositiveSessionShare = 0.55m;
    /// <summary>Criterion 5: non-READY control trades needed before the comparison counts.</summary>
    public const int MinControlTrades = 30;
    /// <summary>Criterion 6: planned buys that must fill.</summary>
    public const decimal MinFillRatePct = 50m;
    /// <summary>Criterion 7: no resolved trade may lose more than this, percent.</summary>
    public const decimal MaxSingleLossPct = 10m;

    private const int Bootstrap = 2000;

    /// <summary>
    /// METHOD: Adjusted
    /// PURPOSE: The Sell-at-open return minus SPY's close-to-open, for resolved trades that have both; else null.
    /// WHEN CALLED: Per row by Build.
    /// </summary>
    private static (DateOnly Day, decimal Adjusted)? Adjusted(DateOnly buyDay, AutomatedOvernightShadowResult? result)
    {
        if (result is null || result.Status != "RESOLVED" || result.SpyOvernightPct is null ||
            result.ExitSellAtOpen is not { Status: "SOLD_AT_OPEN", ReturnPct: not null } exit)
            return null;
        return (buyDay, exit.ReturnPct.Value - result.SpyOvernightPct.Value);
    }

    /// <summary>
    /// METHOD: Build
    /// PURPOSE: Scores the READY rows (Automation) and the non-READY control rows (Control) against the proposed criteria.
    /// WHEN CALLED: By the shadow summary after SPY and the control group are attached.
    /// </summary>
    public static AutomatedOvernightScorecardReport Build(IReadOnlyList<ReadyShadowRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ready = rows.Select(r => Adjusted(r.BuySessionDate, r.Automation)).OfType<(DateOnly Day, decimal Adjusted)>().ToArray();
        var control = rows.Where(r => !r.Signalled).Select(r => Adjusted(r.BuySessionDate, r.Control))
            .OfType<(DateOnly Day, decimal Adjusted)>().ToArray();
        var sessions = ready.Select(x => x.Day).Distinct().Count();

        decimal? mean = ready.Length == 0 ? null : ready.Average(x => x.Adjusted);
        decimal? low = ready.Length == 0 ? null : BootstrapLowerBound(ready);
        var perDay = ready.GroupBy(x => x.Day).Select(g => g.Average(x => x.Adjusted)).ToArray();
        decimal? positive = perDay.Length == 0 ? null : perDay.Count(x => x > 0) / (decimal)perDay.Length;
        decimal? controlMean = control.Length == 0 ? null : control.Average(x => x.Adjusted);

        var planned = rows.Where(r => r.Automation is { Plan.Status: "PLANNED" }).ToArray();
        decimal? fillRate = planned.Length == 0 ? null
            : 100m * planned.Count(r => r.Automation!.Status != "BUY_NOT_FILLED" && r.Automation.Status is "RESOLVED" or "PENDING" or "INCOMPLETE") / planned.Length;
        var returns = rows.Where(r => r.Automation is { Status: "RESOLVED", ExitSellAtOpen.ReturnPct: not null })
            .Select(r => r.Automation!.ExitSellAtOpen!.ReturnPct!.Value).ToArray();
        decimal? worst = returns.Length == 0 ? null : returns.Min();

        string F(decimal? v, string unit = "%") => v is null ? "no data" : v.Value.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + unit;
        var criteria = new List<AutomatedScorecardCriterion>
        {
            new(1, "Enough history", $">= {MinSessions} buy sessions and >= {MinTrades} resolved trades",
                $"{sessions} sessions, {ready.Length} trades", sessions >= MinSessions && ready.Length >= MinTrades),
            new(2, "Beats the market by enough", $"mean (Sell at open minus SPY close-to-open) >= +{MinAdjustedMeanPct:0.00}%, headroom for costs we cannot measure",
                F(mean), ready.Length == 0 ? null : mean >= MinAdjustedMeanPct),
            new(3, "Not luck", "95% lower bound of that mean, resampling whole days, is above 0",
                F(low), low is null ? null : low > 0),
            new(4, "Consistent", $">= {MinPositiveSessionShare * 100:0}% of buy sessions have a positive adjusted mean",
                positive is null ? "no data" : $"{positive * 100:0.0}% of {perDay.Length} sessions", positive is null ? null : positive >= MinPositiveSessionShare),
            new(5, "READY beats not-READY", $"READY adjusted mean is above the non-READY control mean, with >= {MinControlTrades} resolved control trades",
                $"READY {F(mean)} vs control {F(controlMean)} ({control.Length} trades)",
                control.Length < MinControlTrades || mean is null ? null : mean > controlMean),
            new(6, "Buys fill", $">= {MinFillRatePct:0}% of planned Limit-on-Close buys fill",
                fillRate is null ? "no data" : $"{fillRate:0.0}% of {planned.Length} planned", fillRate is null ? null : fillRate >= MinFillRatePct),
            new(7, "No disaster", $"no resolved trade loses more than {MaxSingleLossPct:0}%",
                F(worst) + " worst", worst is null ? null : worst >= -MaxSingleLossPct),
        };
        var measured = criteria.All(c => c.Met is not null);
        bool? all = measured ? criteria.All(c => c.Met == true) : criteria.Any(c => c.Met == false) ? false : null;

        var auto = rows.Select(r => r.Automation).OfType<AutomatedOvernightShadowResult>().Where(a => a.Status == "RESOLVED").ToArray();
        var open = auto.Where(a => a.ExitSellAtOpen?.ReturnPct is not null).Select(a => a.ExitSellAtOpen!.ReturnPct!.Value).ToArray();
        var limitOpen = auto.Where(a => a.ExitAtOpen?.ReturnPct is not null).Select(a => a.ExitAtOpen!.ReturnPct!.Value).ToArray();
        var limitClose = auto.Where(a => a.ExitAtClose?.ReturnPct is not null).Select(a => a.ExitAtClose!.ReturnPct!.Value).ToArray();
        string M(decimal[] v) => v.Length == 0 ? "no data" : (v.Average()).ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + "%";
        var comparison = $"Mean over resolved trades: Sell at open {M(open)}, limit then open {M(limitOpen)}, limit then close {M(limitClose)}. " +
                         "Informational, not a pass/fail row: if no limit variant beats Sell at open here, a later stage should start with Sell at open.";

        return new AutomatedOvernightScorecardReport(
            CriteriaApproved ? "APPROVED" : "PROPOSED_NOT_APPROVED", sessions, ready.Length, all, criteria, comparison,
            [
                CriteriaApproved ? "Criteria approved by the operator on 2026-12-15, as written. Passing all seven only lets the operator decide whether to look at Stage 1; it starts nothing." : "These criteria were proposed on 2026-12-15 and are NOT approved. Marks are shown so you can see what they would say; none is a verdict.",
                "Gross returns; spread, fees and slippage: Data not found in sources.",
                "SPY is the Daily close on the buy day to the Daily open on the sell day (delayed SIP). A trade with no SPY pair is left out, never estimated.",
                "Trades on the same night share market moves, so the sample is smaller than the trade count."
            ]);
    }

    /// <summary>
    /// METHOD: BootstrapLowerBound
    /// PURPOSE: 2.5th percentile of the mean when whole trading days are resampled with replacement (fixed seed).
    /// WHEN CALLED: By Build for criterion 3.
    /// </summary>
    private static decimal BootstrapLowerBound((DateOnly Day, decimal Adjusted)[] trades)
    {
        var byDay = trades.GroupBy(t => t.Day).Select(g => g.Select(t => t.Adjusted).ToArray()).ToArray();
        var rng = new Random(20261215);
        var means = new decimal[Bootstrap];
        for (var i = 0; i < Bootstrap; i++)
        {
            decimal sum = 0; var n = 0;
            for (var k = 0; k < byDay.Length; k++)
            {
                var day = byDay[rng.Next(byDay.Length)];
                foreach (var v in day) { sum += v; n++; }
            }
            means[i] = sum / n;
        }
        Array.Sort(means);
        return means[(int)(0.025 * Bootstrap)];
    }
}
