using System.Text.Json;
using MomentumCommandCenterV2.API.BoringOvernight;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: IntradayPlanTrade
/// PURPOSE: One simulated trade of INTRADAY-PLAN-1 on the first READY alert of a symbol in a session. Status is RESOLVED
/// (entry and a complete path), NO_ENTRY (no 1m bar at the entry minute) or PATH_GAP (a minute was missing before an exit
/// was known; nothing is imputed). Percentages are of the entry price. NetPct subtracts the assumed round-trip cost;
/// AdjustedPct subtracts SPY's move over the same minutes.
/// WHEN CALLED: Built by <see cref="IntradayPlanRules.Simulate"/>; saved by <see cref="IntradayPlanStore"/>.
/// </summary>
public sealed record IntradayPlanTrade(string SessionDate, string Symbol, DateTimeOffset AlertedAtUtc, string Status,
    DateTimeOffset? EntryUtc, double? EntryPrice, DateTimeOffset? ExitUtc, double? ExitPrice, string? ExitReason,
    double? GrossPct, double? NetPct, double? SpyPct, double? AdjustedPct, string? Note);

/// <summary>
/// TYPE: IntradayPlanSummary
/// PURPOSE: Counts and means over the simulated trades. Means are over RESOLVED trades that have the value.
/// WHEN CALLED: Part of <see cref="IntradayPlanReport"/>.
/// </summary>
public sealed record IntradayPlanSummary(int FirstAlerts, int Resolved, int NoEntry, int PathGap, int Sessions,
    double? GrossMeanPct, double? NetMeanPct, double? AdjustedMeanPct, int Targets, int Stops, int TimeExits);

/// <summary>
/// TYPE: IntradayPlanReport
/// PURPOSE: The intraday Stage 0 shadow report (operator "Yes, build it" 2026-12-15): a fixed plan applied to every first
/// READY alert, with costs and a SPY comparison. History only; never a trade instruction. No order is sent.
/// WHEN CALLED: Returned by GET /api/market-data/ready-watch/intraday-plan.
/// </summary>
public sealed record IntradayPlanReport(string PlanId, string Plan, bool CriteriaApproved, IntradayPlanSummary Summary,
    IReadOnlyList<AutomatedScorecardCriterion> Criteria, bool AllMet, IReadOnlyList<IntradayPlanTrade> Trades,
    IReadOnlyList<string> Pending, IReadOnlyList<string> Errors, IReadOnlyList<string> Notes, string LogPath);

/// <summary>
/// TYPE: IntradayPlanRules
/// PURPOSE: The fixed plan and its pure simulation. The numbers are placeholders chosen before any result was scored (a
/// scale check against the spread of the 60-minute high and low after READY alerts, never tuned on outcomes); change them
/// only by operator decision, because a change restarts the evidence.
/// WHEN CALLED: By <see cref="IntradayPlanService"/> and unit tests.
/// </summary>
public static class IntradayPlanRules
{
    /// <summary>Plan identifier written to the report.</summary>
    public const string PlanId = "INTRADAY-PLAN-1";

    /// <summary>Stop distance below the entry price, in percent.</summary>
    public const double StopPct = 1.0;

    /// <summary>Target distance above the entry price, in percent.</summary>
    public const double TargetPct = 1.0;

    /// <summary>Longest hold, in minutes: the exit is the close of the 60th 1m bar (or the last bar before the session close).</summary>
    public const int HoldMinutes = 60;

    /// <summary>
    /// Assumed round-trip cost in percent. Measured median quoted spread on the Overnight shadow-log symbols
    /// (docs/Research/Quote-Spread-Study-20261215.md); NOT measured on intraday alert symbols. Replace when an intraday
    /// quote study exists.
    /// </summary>
    public const double RoundTripCostPct = 0.37;

    /// <summary>Plain-words description shown on the Dashboard.</summary>
    public const string Description =
        "First READY alert per symbol per session. Entry at the open of the first 1m bar at or after the alert. Stop 1.0% below, " +
        "target 1.0% above, exit at the close of the 60th bar or the last bar before the close. If one bar touches both, the stop " +
        "counts. A gap through the stop fills at that bar's open; a gap over the target fills at the target. Assumed round-trip cost " +
        "0.37% (measured on Overnight names, not intraday names). IEX 1m bars. History only: no order, no sound.";

    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);

    /// <summary>
    /// METHOD: Simulate
    /// PURPOSE: Applies the plan to one alert. A missing entry bar is NO_ENTRY. A missing bar before the plan has exited is
    /// PATH_GAP, never filled from a neighbour. SPY comes from the same minutes of SPY 1m bars; missing SPY leaves the
    /// adjusted value null.
    /// WHEN CALLED: Once per first alert after its session ended.
    /// </summary>
    public static IntradayPlanTrade Simulate(ReadyWatchAlert alert, IReadOnlyList<MarketBar> bars, IReadOnlyList<MarketBar> spy, DateTimeOffset closeUtc)
    {
        IntradayPlanTrade Fail(string status, string note, DateTimeOffset? entry = null, double? price = null) =>
            new(alert.SessionDate, alert.Symbol, alert.AlertedAtUtc, status, entry, price, null, null, null, null, null, null, null, note);

        var from = ReadyOutcomeRules.MeasureFrom(alert.AlertedAtUtc);
        if (from >= closeUtc) return Fail("NO_ENTRY", "alert at or after the close");
        var byStart = bars.GroupBy(b => b.Timestamp.ToUniversalTime()).ToDictionary(g => g.Key, g => g.First());
        if (!byStart.TryGetValue(from, out var entryBar) || entryBar.Open <= 0) return Fail("NO_ENTRY", "no 1m bar at the entry minute");

        var entry = entryBar.Open;
        var stop = entry * (1 - StopPct / 100.0);
        var target = entry * (1 + TargetPct / 100.0);
        var planned = from.AddMinutes(HoldMinutes - 1);
        var lastBar = closeUtc - OneMinute;
        var cutByClose = planned > lastBar;
        var lastStart = cutByClose ? lastBar : planned;

        for (var t = from; t <= lastStart; t = t.AddMinutes(1))
        {
            if (!byStart.TryGetValue(t, out var bar)) return Fail("PATH_GAP", "no 1m bar at " + t.ToString("HH:mm") + " UTC before an exit", from, entry);
            double? exit = null; string? reason = null;
            if (bar.Open <= stop) { exit = bar.Open; reason = "STOP_GAP"; }
            else if (bar.Low <= stop) { exit = stop; reason = "STOP"; }
            else if (bar.Open >= target) { exit = target; reason = "TARGET"; }
            else if (bar.High >= target) { exit = target; reason = "TARGET"; }
            else if (t == lastStart) { exit = bar.Close; reason = cutByClose ? "CLOSE" : "TIME"; }
            if (exit is null) continue;

            var gross = (exit.Value - entry) / entry * 100.0;
            var net = gross - RoundTripCostPct;
            var spyByStart = spy.GroupBy(b => b.Timestamp.ToUniversalTime()).ToDictionary(g => g.Key, g => g.First());
            double? spyPct = null;
            if (spyByStart.TryGetValue(from, out var spyIn) && spyIn.Open > 0 && spyByStart.TryGetValue(t, out var spyOut))
                spyPct = (spyOut.Close - spyIn.Open) / spyIn.Open * 100.0;
            return new IntradayPlanTrade(alert.SessionDate, alert.Symbol, alert.AlertedAtUtc, "RESOLVED", from, entry, t, exit, reason,
                gross, net, spyPct, spyPct is null ? null : net - spyPct, null);
        }
        return Fail("PATH_GAP", "no exit reached", from, entry);
    }
}

/// <summary>
/// TYPE: IntradayPlanStore
/// PURPOSE: Append-only JSONL of simulated trades (default %LOCALAPPDATA%\MomentumCommandCenterV2\intraday-plan-trades.jsonl,
/// override MCC_INTRADAY_PLAN_LOG_PATH), so each symbol-day is requested from the provider once.
/// WHEN CALLED: By <see cref="IntradayPlanService"/>.
/// </summary>
public sealed class IntradayPlanStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The file in use.</summary>
    public string FilePath { get; } = path
        ?? Environment.GetEnvironmentVariable("MCC_INTRADAY_PLAN_LOG_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "intraday-plan-trades.jsonl");

    /// <summary>PURPOSE: All saved trades; a damaged line is skipped. WHEN CALLED: Per report.</summary>
    public IReadOnlyList<IntradayPlanTrade> ReadAll()
    {
        var result = new List<IntradayPlanTrade>();
        if (!File.Exists(FilePath)) return result;
        foreach (var line in File.ReadLines(FilePath))
        {
            try { var item = JsonSerializer.Deserialize<IntradayPlanTrade>(line, JsonOptions); if (item is not null) result.Add(item); }
            catch (JsonException) { /* skipped, never repaired */ }
        }
        return result;
    }

    /// <summary>PURPOSE: Appends one trade. WHEN CALLED: After a symbol-day is simulated.</summary>
    public void Append(IntradayPlanTrade trade)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        File.AppendAllText(FilePath, JsonSerializer.Serialize(trade, JsonOptions) + Environment.NewLine);
    }
}

/// <summary>
/// TYPE: IntradayPlanScorecard
/// PURPOSE: Pass criteria for the intraday plan, fixed before the data arrives. Status: APPROVED by the operator on
/// 2026-12-15 ("Approve as written"), unchanged from the proposal. Passing only lets the operator decide the next stage.
/// Change a mark only by operator decision.
/// WHEN CALLED: By <see cref="IntradayPlanService"/> and unit tests.
/// </summary>
public static class IntradayPlanScorecard
{
    /// <summary>True: the operator approved the six criteria as written on 2026-12-15.</summary>
    public const bool CriteriaApproved = true;

    /// <summary>Criterion 1: sessions with a resolved trade.</summary>
    public const int MinSessions = 20;

    /// <summary>Criterion 1: resolved trades.</summary>
    public const int MinTrades = 60;

    /// <summary>Criterion 2: mean net-of-cost return minus SPY, in percentage points.</summary>
    public const double MinAdjustedMeanPct = 0.10;

    /// <summary>Criterion 4: share of sessions with a positive adjusted mean.</summary>
    public const double MinPositiveSessionShare = 0.55;

    /// <summary>Criterion 5: share of first alerts that give a measurable trade.</summary>
    public const double MinCoveragePct = 70.0;

    /// <summary>Criterion 6: the worst trade's gross loss may not exceed this, in percent.</summary>
    public const double MaxSingleLossPct = 5.0;

    private const int Bootstrap = 4000;

    /// <summary>
    /// METHOD: Build
    /// PURPOSE: Scores the trades against the six criteria. A criterion that cannot be measured is null, never pass or fail.
    /// WHEN CALLED: Per report.
    /// </summary>
    public static (IntradayPlanSummary Summary, IReadOnlyList<AutomatedScorecardCriterion> Criteria, bool AllMet) Build(IReadOnlyList<IntradayPlanTrade> trades)
    {
        var resolved = trades.Where(t => t.Status == "RESOLVED" && t.NetPct is not null).ToList();
        var adjusted = resolved.Where(t => t.AdjustedPct is not null).ToList();
        var sessions = resolved.Select(t => t.SessionDate).Distinct().Count();
        double? Mean(IEnumerable<double> v) { var a = v.ToArray(); return a.Length == 0 ? null : a.Average(); }
        var summary = new IntradayPlanSummary(trades.Count, resolved.Count, trades.Count(t => t.Status == "NO_ENTRY"),
            trades.Count(t => t.Status == "PATH_GAP"), sessions,
            Mean(resolved.Where(t => t.GrossPct is not null).Select(t => t.GrossPct!.Value)),
            Mean(resolved.Select(t => t.NetPct!.Value)), Mean(adjusted.Select(t => t.AdjustedPct!.Value)),
            resolved.Count(t => t.ExitReason == "TARGET"), resolved.Count(t => t.ExitReason is "STOP" or "STOP_GAP"),
            resolved.Count(t => t.ExitReason is "TIME" or "CLOSE"));

        var list = new List<AutomatedScorecardCriterion>();
        var enough = sessions >= MinSessions && resolved.Count >= MinTrades;
        list.Add(new(1, "Enough history", $"At least {MinSessions} sessions with a resolved trade and {MinTrades} resolved trades",
            $"{sessions} sessions, {resolved.Count} trades", resolved.Count == 0 ? null : enough));

        var haveEnoughForStats = adjusted.Count > 0 && enough;
        var meanAdj = summary.AdjustedMeanPct;
        list.Add(new(2, "Beats SPY after costs by enough", $"Mean net minus SPY at least +{MinAdjustedMeanPct:0.00} points",
            meanAdj is null ? "Data not found in sources." : $"{meanAdj:+0.000;-0.000} points over {adjusted.Count} trades",
            !haveEnoughForStats ? null : meanAdj >= MinAdjustedMeanPct));

        double? lower = adjusted.Count == 0 ? null : LowerBound(adjusted);
        list.Add(new(3, "Not luck", "95% lower bound of that mean (whole days resampled, fixed seed) above 0",
            lower is null ? "Data not found in sources." : $"lower bound {lower:+0.000;-0.000}",
            !haveEnoughForStats || lower is null ? null : lower > 0));

        var perSession = adjusted.GroupBy(t => t.SessionDate).Select(g => g.Average(t => t.AdjustedPct!.Value)).ToArray();
        var share = perSession.Length == 0 ? (double?)null : perSession.Count(v => v > 0) / (double)perSession.Length;
        list.Add(new(4, "Consistent", $"At least {MinPositiveSessionShare:P0} of sessions have a positive adjusted mean",
            share is null ? "Data not found in sources." : $"{perSession.Count(v => v > 0)} of {perSession.Length} sessions",
            !haveEnoughForStats || share is null ? null : share >= MinPositiveSessionShare));

        var coverage = trades.Count == 0 ? (double?)null : resolved.Count * 100.0 / trades.Count;
        list.Add(new(5, "Measurable", $"At least {MinCoveragePct:0}% of first alerts give a complete 1m path",
            coverage is null ? "Data not found in sources." : $"{resolved.Count} of {trades.Count} ({coverage:0}%)",
            trades.Count < MinTrades || coverage is null ? null : coverage >= MinCoveragePct));

        var worst = resolved.Where(t => t.GrossPct is not null).Select(t => t.GrossPct!.Value).DefaultIfEmpty(double.NaN).Min();
        list.Add(new(6, "No disaster", $"No resolved trade loses more than {MaxSingleLossPct:0}% before costs",
            double.IsNaN(worst) ? "Data not found in sources." : $"worst {worst:+0.00;-0.00}%",
            double.IsNaN(worst) ? null : worst >= -MaxSingleLossPct));

        return (summary, list, list.All(c => c.Met == true));
    }

    /// <summary>PURPOSE: 2.5th percentile of the mean when whole days are resampled (fixed seed). WHEN CALLED: By Build for criterion 3.</summary>
    private static double LowerBound(IReadOnlyList<IntradayPlanTrade> trades)
    {
        var byDay = trades.GroupBy(t => t.SessionDate).Select(g => g.Select(t => t.AdjustedPct!.Value).ToArray()).ToArray();
        var rng = new Random(20261216);
        var means = new double[Bootstrap];
        for (var i = 0; i < Bootstrap; i++)
        {
            double sum = 0; var n = 0;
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

/// <summary>
/// TYPE: IntradayPlanService
/// PURPOSE: Simulates the plan on every first READY alert whose session has ended and is not yet saved: one request per
/// symbol and day plus one SPY request per day. A failed or empty request saves nothing and is retried next time.
/// WHEN CALLED: By GET /api/market-data/ready-watch/intraday-plan.
/// </summary>
public sealed class IntradayPlanService(ReadyWatchStore alerts, IntradayPlanStore store,
    Func<string, DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<MarketBar>>> fetchOneMinute)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>PURPOSE: Simulates what is due and returns the report. WHEN CALLED: Per request; calls do not overlap.</summary>
    public async Task<IntradayPlanReport> GetReportAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var first = alerts.ReadAll()
                .Where(a => string.CompareOrdinal(a.SessionDate, ReadyOutcomeRules.ObserveOnlyStart) >= 0)
                .GroupBy(a => (a.SessionDate, a.Symbol)).Select(g => g.OrderBy(a => a.AlertedAtUtc).First()).ToList();
            var saved = store.ReadAll().GroupBy(t => (t.SessionDate, t.Symbol)).ToDictionary(g => g.Key, g => g.First());
            var pending = new List<string>();
            var errors = new List<string>();

            foreach (var day in first.Where(a => !saved.ContainsKey((a.SessionDate, a.Symbol))).GroupBy(a => a.SessionDate).OrderBy(g => g.Key))
            {
                var close = ReadyOutcomeRules.SessionCloseUtc(day.Key);
                if (close is null) { errors.Add($"{day.Key}: not a trading session; {day.Count()} first alert(s) not simulated."); continue; }
                if (nowUtc < close.Value + ReadyOutcomeRules.AfterClose)
                {
                    pending.Add($"{day.Key}: {day.Count()} first alert(s), simulated after " +
                        TimeZoneInfo.ConvertTime(close.Value + ReadyOutcomeRules.AfterClose, TimeZoneInfo.FindSystemTimeZoneById("America/Phoenix")).ToString("HH:mm") + " AZ.");
                    continue;
                }
                try
                {
                    var start = day.Min(a => a.AlertedAtUtc).AddMinutes(-30);
                    var spy = (await fetchOneMinute("SPY", start, close.Value, ct)).Where(b => b.Timestamp < close.Value).OrderBy(b => b.Timestamp).ToList();
                    if (spy.Count == 0) { errors.Add($"{day.Key} SPY: no bars returned; will retry."); continue; }
                    foreach (var alert in day)
                    {
                        var symbolStart = alert.AlertedAtUtc.AddMinutes(-30);
                        var bars = (await fetchOneMinute(alert.Symbol, symbolStart, close.Value, ct)).Where(b => b.Timestamp < close.Value).OrderBy(b => b.Timestamp).ToList();
                        if (bars.Count == 0) { errors.Add($"{day.Key} {alert.Symbol}: no bars returned; will retry."); continue; }
                        var trade = IntradayPlanRules.Simulate(alert, bars, spy, close.Value);
                        store.Append(trade);
                        saved[(trade.SessionDate, trade.Symbol)] = trade;
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
                {
                    errors.Add($"{day.Key}: {ex.Message}");
                }
            }

            var trades = saved.Values.OrderByDescending(t => t.AlertedAtUtc).ToList();
            var (summary, criteria, allMet) = IntradayPlanScorecard.Build(trades);
            string[] notes =
            [
                "Pass marks APPROVED 2026-12-15 (docs/Engineering/Intraday-Stage0-Shadow.md). Passing all six only lets you decide the next stage.",
                "History only: no order is sent, no sound is played, and nothing here is a trade instruction.",
                "Costs are the Overnight-name median spread (0.37%), not measured on intraday alert symbols. Fills are modelled, not real.",
            ];
            return new IntradayPlanReport(IntradayPlanRules.PlanId, IntradayPlanRules.Description, IntradayPlanScorecard.CriteriaApproved,
                summary, criteria, allMet, trades, pending, errors, notes, store.FilePath);
        }
        finally { _gate.Release(); }
    }
}
