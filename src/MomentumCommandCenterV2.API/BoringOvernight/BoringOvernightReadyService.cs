using System.Collections.Concurrent;
using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.StrategyReports;
using MomentumCommandCenterV2.API.Watchlists;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: BoringOvernightReadyService
/// PURPOSE: Collects READY inputs (latest capture snapshot, exclusion list, catalyst reviews and sign-off, SIP sell-window
/// evidence, latest trade) and runs BoringOvernightReadyEvaluator. Keeps the SIP sell-window history current with one
/// delayed-SIP capture per symbol per completed session. Logs evaluations made inside the buy window to the shadow log.
/// Settings: BoringOvernight:ReadySignalMode (shadow | live; default shadow) and BoringOvernight:ReadyTargetQuantilePct
/// (default 50). Never submits an order.
/// WHEN CALLED: POST /api/boring-overnight/ready/evaluate, GET /api/boring-overnight/ready/shadow-log and the automatic
/// outcome check.
/// </summary>
public sealed class BoringOvernightReadyService(
    IConfiguration configuration,
    BoringOvernightCandidateSnapshotStore snapshotStore,
    ExclusionWatchlistStore exclusionStore,
    PendingCatalystStore pendingCatalystStore,
    CatalystHumanReviewStore reviewStore,
    CatalystAttestationStore attestationStore,
    EarningsAttestationStore earningsAttestationStore,
    IMarketBarObservationStore barStore,
    IThinkorswimAtrObservationStore atrStore,
    AlpacaMarketDataAdapter alpaca,
    ReadyShadowLogStore shadowLog,
    EarningsCalendarService earningsCalendar,
    AlpacaDailyMarketDataClient dailyClient,
    ILogger<BoringOvernightReadyService> logger)
{
    // One delayed-SIP sell-window capture per symbol per latest completed sell session (process-wide).
    private static readonly ConcurrentDictionary<string, DateOnly> CapturedThrough = new(StringComparer.OrdinalIgnoreCase);

    // The Dashboard and the automatic outcome check must not capture the same history at the same time.
    private static readonly SemaphoreSlim OutcomeGate = new(1, 1);

    /// <summary>Requested signal mode from configuration.</summary>
    public string RequestedMode =>
        string.Equals(configuration["BoringOvernight:ReadySignalMode"], "live", StringComparison.OrdinalIgnoreCase) ? "live" : "shadow";

    /// <summary>
    /// Setting BoringOvernight:ControlGroupCapture (default false). When true, the shadow summary may also fetch delayed-SIP
    /// sell-window history for evaluated symbols that never signalled READY. Off by default: control rows then use only the
    /// bars already stored (MCC already captures every symbol it evaluates). Turning it on is a data-use decision for the operator.
    /// </summary>
    private bool ControlGroupCapture =>
        bool.TryParse(configuration["BoringOvernight:ControlGroupCapture"], out var on) && on;

    private int TargetQuantilePct =>
        int.TryParse(configuration["BoringOvernight:ReadyTargetQuantilePct"], out var q) && q is >= 1 and <= 99 ? q : 50;

    /// <summary>
    /// Untested sell-limit heuristic in percent (operator decision 2026-11-16; default +0.5%). Used only when no tested
    /// target exists; the card labels it LIMIT UNTESTED. Setting: BoringOvernight:UntestedLimitPct (0.05-5).
    /// </summary>
    private decimal UntestedLimitPct =>
        decimal.TryParse(configuration["BoringOvernight:UntestedLimitPct"], System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var pct) && pct is >= 0.05m and <= 5m ? pct : 0.5m;

    /// <summary>
    /// METHOD: EvaluateAsync
    /// PURPOSE: Builds the READY evaluation for one symbol at nowUtc and logs it when the buy window is open.
    /// WHEN CALLED: Each READY evaluation request.
    /// </summary>
    public async Task<ReadyEvaluation> EvaluateAsync(string symbol, DateTimeOffset nowUtc, CancellationToken ct, decimal? operatorPrice = null, string? scanDate = null, string? pool = null)
    {
        symbol = symbol.Trim().ToUpperInvariant();
        var clock = MarketSessionClock.GetSnapshot(nowUtc);

        var snapshot = (await snapshotStore.GetLatestAsync(symbol, 1, ct)).FirstOrDefault();

        bool? excluded;
        try { excluded = (await exclusionStore.GetAsync(ct)).Any(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        { excluded = null; logger.LogWarning(ex, "Exclusion list unreadable during READY for {Symbol}", symbol); }

        PendingCatalystEntry? pendingCatalyst = null;
        var pendingUnreadable = false;
        try { pendingCatalyst = await pendingCatalystStore.FindAsync(symbol, ct); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { pendingUnreadable = true; logger.LogWarning(ex, "Pending-catalyst list unreadable during READY for {Symbol}", symbol); }

        var reviews = await reviewStore.GetLatestAsync(symbol, 500, ct);
        var attestation = await attestationStore.GetValidAsync(symbol, clock.OvernightBuySessionDate, nowUtc, ct);

        ReadySellEvidence? sellLimit = null;
        string? sellLimitError = null;
        try
        {
            await EnsureSellWindowHistoryAsync(symbol, nowUtc, ct);
            sellLimit = ReadySellEvidence.FromOrchestration(await new BoringOvernightSellLimitOrchestrator(barStore, atrStore).CalculateAsync(
                new BoringOvernightSellLimitRequest(symbol, "Alpaca", "sip", TargetQuantilePct), nowUtc, ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            sellLimitError = $"{ex.GetType().Name}: {ex.Message}";
        }

        LatestTradeSnapshot? trade = null;
        try { trade = await alpaca.GetLatestTradeAsync(symbol, ct); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or ProviderNotConfiguredException)
        { logger.LogWarning(ex, "Latest trade unavailable during READY for {Symbol}", symbol); }

        // Late window: the regular-session close reference is the last regular-session 1m bar on the configured feed,
        // the same feed as the latest trade, so the after-hours comparison is like for like.
        decimal? regularClose = null;
        string? regularCloseSource = null;
        if (clock.OvernightLateBuyWindowOpen && !clock.OvernightBuyWindowOpen)
        {
            try
            {
                var closeUtc = clock.OvernightBuyDeadlineUtc;
                var bars = await alpaca.GetBarsAsync(symbol, TimeSpan.FromMinutes(1), closeUtc.AddMinutes(-15), closeUtc, ct);
                var lastRegular = bars.Where(b => b.Timestamp < closeUtc).OrderBy(b => b.Timestamp).LastOrDefault();
                if (lastRegular is not null && lastRegular.Close > 0)
                {
                    regularClose = (decimal)lastRegular.Close;
                    regularCloseSource = $"Alpaca {lastRegular.Feed ?? alpaca.ConfiguredFeed} last regular-session 1m bar {lastRegular.Timestamp:O}";
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException or TaskCanceledException or ProviderNotConfiguredException)
            { logger.LogWarning(ex, "Regular-close reference unavailable during late READY for {Symbol}", symbol); }
        }

        // Earnings overnight gate (2026-11-17): every calendar date from the buy session through the sell session.
        var (earningsDays, earningsError) = await earningsCalendar.GetRangeAsync(
            clock.OvernightBuySessionDate, clock.OvernightSellSessionDate, nowUtc, ct);

        var earningsAttestation = await earningsAttestationStore.GetValidAsync(symbol, clock.OvernightBuySessionDate, nowUtc, ct);

        var loggedSessions = ReadyShadowSummary.CountLoggedSessions(await shadowLog.GetCountedAsync(ct));
        var evaluation = BoringOvernightReadyEvaluator.Evaluate(new ReadyInputs(
            symbol, nowUtc, clock, snapshot, excluded, reviews, attestation, sellLimit, sellLimitError,
            RequestedMode, loggedSessions, trade?.Price, trade?.TimestampUtc, trade?.Feed,
            regularClose, regularCloseSource, UntestedLimitPct, operatorPrice, pendingCatalyst, pendingUnreadable,
            earningsDays, earningsError, earningsAttestation));

        if (clock.OvernightBuyWindowOpen || clock.OvernightLateBuyWindowOpen)
            await shadowLog.AppendAsync(evaluation, ct, scanDate, pool);
        return evaluation;
    }

    /// <summary>
    /// METHOD: GetShadowSummaryAsync
    /// PURPOSE: Returns the shadow-log summary with Day 2 outcomes. For signalled sessions whose Day 2 window has ended,
    /// it refreshes the SIP sell-window history once (delayed SIP) so the outcome can be resolved.
    /// WHEN CALLED: GET /api/boring-overnight/ready/shadow-log.
    /// </summary>
    public async Task<ReadyShadowReport> GetShadowSummaryAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        var allEntries = await shadowLog.GetAllAsync(ct);
        var entries = allEntries.Where(e => !e.IsStaleSource).ToArray();
        var staleEntries = allEntries.Count - entries.Length;
        var signalledSymbols = entries.Where(e => e.Status == "READY").Select(e => e.Symbol.ToUpperInvariant()).Distinct().ToArray();
        var windows = new Dictionary<(string, DateOnly), BoringOvernightSellWindowAudit>();
        var errors = new List<string>();
        await OutcomeGate.WaitAsync(ct);
        try
        {
            foreach (var symbol in signalledSymbols)
            {
                try
                {
                    await EnsureSellWindowHistoryAsync(symbol, nowUtc, ct);
                    var history = await new BoringOvernightSellWindowHistoryService(barStore)
                        .GetHistoryAsync(symbol, "Alpaca", "sip", nowUtc - AlpacaDailyMarketDataClient.SipDelay, ct);
                    foreach (var window in history.Windows) windows[(symbol, window.SellSessionDate)] = window;
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException or TaskCanceledException)
                {
                    errors.Add($"{symbol}: {ex.Message}");
                }
            }
        }
        finally { OutcomeGate.Release(); }

        // Control group: windows for every other evaluated symbol, read from the bar store (no provider request unless
        // BoringOvernight:ControlGroupCapture is true).
        var controlNoHistory = 0;
        foreach (var symbol in entries.Select(e => e.Symbol.ToUpperInvariant()).Distinct().Except(signalledSymbols).ToArray())
        {
            try
            {
                if (ControlGroupCapture)
                {
                    await OutcomeGate.WaitAsync(ct);
                    try { await EnsureSellWindowHistoryAsync(symbol, nowUtc, ct); }
                    finally { OutcomeGate.Release(); }
                }
                var history = await new BoringOvernightSellWindowHistoryService(barStore)
                    .GetHistoryAsync(symbol, "Alpaca", "sip", nowUtc - AlpacaDailyMarketDataClient.SipDelay, ct);
                foreach (var window in history.Windows) windows[(symbol, window.SellSessionDate)] = window;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException or TaskCanceledException)
            {
                controlNoHistory++;
            }
        }
        if (controlNoHistory > 0)
            errors.Add($"Control group: {controlNoHistory} evaluated symbol(s) have no readable SIP sell-window history in the bar store.");

        var spySessions = await LoadSpySessionsAsync(nowUtc, errors, ct);
        var rows = await AttachAutomationShadowAsync(ReadyShadowSummary.Build(entries, windows, nowUtc), windows, errors, nowUtc, ct, spySessions);
        var resolved = rows.Where(r => r.Outcome is "TOUCHED" or "NOT_TOUCHED").ToArray();
        return new ReadyShadowReport(RequestedMode, ReadyShadowSummary.CountLoggedSessions(entries),
            BoringOvernightReadyEvaluator.MinimumShadowSessions, rows.Count(r => r.Signalled), resolved.Length,
            resolved.Count(r => r.Outcome == "TOUCHED"), rows, errors,
            "Outcome compares the Day 2 07:00-20:00 ET SIP high with the limit at the first READY of that session. A touch is not a fill. PENDING = window not ended (+16 min) or not yet captured.")
        {
            Automation = AutomatedOvernightShadow.Summarize(
                rows.Select(r => r.Automation).OfType<AutomatedOvernightShadowResult>().ToArray(),
                AutomatedOvernightShadowParameters.Default),
            ControlGroups = ControlGroupShadow.Summarize(rows, AutomatedOvernightShadowParameters.Default),
            Scorecard = AutomatedOvernightScorecard.Build(rows),
            StaleSourceEntries = staleEntries,
            PoolGroups = rows.Where(r => r.Automation is not null).GroupBy(r => r.Pool ?? "UNTAGGED")
                .OrderBy(g => Array.IndexOf(["TOP4", "SHORTLIST", "MANUAL", "UNTAGGED"], g.Key))
                .Select(g => new PoolSummary(g.Key, g.Count(),
                    AutomatedOvernightShadow.Summarize(g.Select(r => r.Automation!).ToArray(), AutomatedOvernightShadowParameters.Default)))
                .ToArray()
        };
    }

    /// <summary>
    /// METHOD: WithMedianTargetAsync
    /// PURPOSE: Stage 0 sell target (operator decision 2026-12-15): the 20-night median overnight return known at the first
    /// READY. Shadow entries written before 2026-12-15 did not store it, so it is read from the latest stored candidate
    /// snapshot taken at or before the first READY (the same input the READY evaluation used). Nothing is estimated: no
    /// snapshot with a median means no target.
    /// WHEN CALLED: By AttachAutomationShadowAsync for each signalled row.
    /// </summary>
    private async Task<ReadyShadowRow> WithMedianTargetAsync(
        ReadyShadowRow row,
        Dictionary<string, IReadOnlyList<BoringOvernightCandidateSnapshot>> cache,
        CancellationToken ct)
    {
        if (!row.Signalled || row.FirstReadyAtUtc is null || row.MedianOvernightPct20 is not null) return row;
        var median = await MedianAtOrBeforeAsync(row.Symbol, row.FirstReadyAtUtc.Value, cache, ct);
        return median is null
            ? row
            : row with { MedianOvernightPct20 = median, MedianOvernightSource = "SNAPSHOT_BEFORE_FIRST_READY" };
    }

    /// <summary>
    /// METHOD: MedianAtOrBeforeAsync
    /// PURPOSE: The 20-night median overnight return (percentage points) from the latest stored candidate snapshot taken at
    /// or before atUtc, or null when none has one. Never estimated.
    /// WHEN CALLED: By WithMedianTargetAsync and by the control-group simulation.
    /// </summary>
    private async Task<decimal?> MedianAtOrBeforeAsync(
        string symbol,
        DateTimeOffset atUtc,
        Dictionary<string, IReadOnlyList<BoringOvernightCandidateSnapshot>> cache,
        CancellationToken ct)
    {
        if (!cache.TryGetValue(symbol, out var snapshots))
        {
            snapshots = await snapshotStore.GetLatestAsync(symbol, 500, ct);
            cache[symbol] = snapshots;
        }
        var match = snapshots.FirstOrDefault(s => s.AsOfUtc <= atUtc && s.EvaluationRequest.MedianOvernightPct20 is not null);
        return match is null ? null : decimal.Round((decimal)match.EvaluationRequest.MedianOvernightPct20!.Value, 4);
    }

    /// <summary>
    /// METHOD: AttachAutomationShadowAsync
    /// PURPOSE: Stage 0 Automated Overnight (2026-12-14): reads the persisted delayed-SIP Day 2 1m bars for each row whose
    /// window is resolved and attaches the shadow order plan and simulated outcome. Reads the bar store only; it fetches
    /// nothing from a provider and submits nothing.
    /// WHEN CALLED: By GetShadowSummaryAsync after the rows are built.
    /// </summary>
    private async Task<IReadOnlyList<ReadyShadowRow>> AttachAutomationShadowAsync(
        IReadOnlyList<ReadyShadowRow> rows,
        IReadOnlyDictionary<(string, DateOnly), BoringOvernightSellWindowAudit> windows,
        List<string> errors,
        DateTimeOffset nowUtc,
        CancellationToken ct,
        IReadOnlyDictionary<DateOnly, DailySessionObservation>? spySessions = null)
    {
        var parameters = AutomatedOvernightShadowParameters.Default;
        var result = new List<ReadyShadowRow>(rows.Count);
        var snapshotsBySymbol = new Dictionary<string, IReadOnlyList<BoringOvernightCandidateSnapshot>>(StringComparer.OrdinalIgnoreCase);
        foreach (var original in rows)
        {
            var row = await WithMedianTargetAsync(original, snapshotsBySymbol, ct);
            windows.TryGetValue((row.Symbol, row.SellSessionDate), out var window);
            IReadOnlyList<MarketBar>? day2Bars = null;
            var controlResolved = ControlGroupShadow.WindowState(window, row.SellSessionDate, nowUtc) == "RESOLVED";
            if (window is not null && (row.Outcome is "TOUCHED" or "NOT_TOUCHED" || controlResolved))
            {
                try
                {
                    var observations = await barStore.GetLatestAsync(row.Symbol, "Alpaca", window.WindowStartUtc,
                        window.WindowEndUtcExclusive, 10000, ct, "1m", "sip");
                    day2Bars = observations.Select(o => o.Bar)
                        .Where(b => string.Equals(b.Provider, "Alpaca", StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(b.Feed, "sip", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
                {
                    errors.Add($"{row.Symbol} automation shadow: {ex.Message}");
                }
            }
            var decisionUtc = ControlGroupShadow.DecisionUtc(row.BuySessionDate);
            MarketBar? referenceBar = null;
            try
            {
                referenceBar = (await barStore.GetLatestAsync(row.Symbol, "Alpaca", decisionUtc, decisionUtc, 10, ct, "1m", "sip"))
                    .Select(o => o.Bar).FirstOrDefault(b => b.Timestamp == decisionUtc);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
            {
                errors.Add($"{row.Symbol} control group: {ex.Message}");
            }
            var controlMedian = await MedianAtOrBeforeAsync(row.Symbol, decisionUtc, snapshotsBySymbol, ct);
            var control = ControlGroupShadow.Resolve(row, referenceBar, controlMedian,
                controlMedian is null ? null : "SNAPSHOT_AT_DECISION_TIME", window, day2Bars, nowUtc, parameters);
            var spy = SpyOvernight(spySessions, row.BuySessionDate, row.SellSessionDate);
            var automation = AutomatedOvernightShadow.Resolve(row, window, day2Bars, parameters);
            result.Add(row with { Automation = automation with { SpyOvernightPct = spy }, Control = control with { SpyOvernightPct = spy } });
        }
        return result;
    }

    private static readonly object SpyLock = new();
    private static (DateTimeOffset At, IReadOnlyDictionary<DateOnly, DailySessionObservation> Sessions)? _spyCache;

    /// <summary>
    /// METHOD: LoadSpySessionsAsync
    /// PURPOSE: SPY completed Daily sessions (about 90 calendar days, raw prices, delayed SIP per the Daily feed rules) keyed by
    /// session date, cached for 10 minutes. A failure adds a message to errors and returns null: SPY columns then show no data.
    /// WHEN CALLED: By GetShadowSummaryAsync once per request.
    /// </summary>
    private async Task<IReadOnlyDictionary<DateOnly, DailySessionObservation>?> LoadSpySessionsAsync(
        DateTimeOffset nowUtc, List<string> errors, CancellationToken ct)
    {
        lock (SpyLock)
            if (_spyCache is { } c && nowUtc - c.At < TimeSpan.FromMinutes(10)) return c.Sessions;
        try
        {
            var history = await dailyClient.GetDailyHistoryAsync("SPY", nowUtc, 90, "raw", ct);
            var sessions = history.Sessions.ToDictionary(s => s.SessionDate);
            lock (SpyLock) _spyCache = (nowUtc, sessions);
            return sessions;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException or TaskCanceledException or ProviderNotConfiguredException)
        {
            errors.Add($"SPY Daily history unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// METHOD: SpyOvernight
    /// PURPOSE: SPY's Daily close on buyDay to Daily open on sellDay, percent; null when either session or price is missing.
    /// WHEN CALLED: Per shadow row.
    /// </summary>
    private static decimal? SpyOvernight(IReadOnlyDictionary<DateOnly, DailySessionObservation>? sessions, DateOnly buyDay, DateOnly sellDay)
    {
        if (sessions is null || !sessions.TryGetValue(buyDay, out var buy) || !sessions.TryGetValue(sellDay, out var sell) ||
            buy.Close <= 0 || sell.Open <= 0) return null;
        return decimal.Round((decimal)(sell.Open / buy.Close - 1) * 100m, 4);
    }

    private async Task EnsureSellWindowHistoryAsync(string symbol, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var latestCompleted = BoringOvernightSellWindowHistoryService.GetLatestCompletedSellSessionDate(nowUtc - AlpacaDailyMarketDataClient.SipDelay);
        if (CapturedThrough.TryGetValue(symbol, out var through) && through >= latestCompleted) return;
        if (!alpaca.DelayedHistoricalSipMinutesAllowed && !string.Equals(alpaca.ConfiguredFeed, "sip", StringComparison.OrdinalIgnoreCase))
            return; // SIP history cannot be fetched; the sell-limit gates will report it.
        var existing = await new BoringOvernightSellWindowHistoryService(barStore)
            .GetHistoryAsync(symbol, "Alpaca", "sip", nowUtc - AlpacaDailyMarketDataClient.SipDelay, ct);
        if (NeedsSellWindowCapture(existing, latestCompleted))
            await new BoringOvernightSellWindowHistoryService(barStore).CaptureHistoryAsync(alpaca, symbol, "sip", nowUtc, ct);
        CapturedThrough[symbol] = latestCompleted;
    }

    /// <summary>
    /// METHOD: NeedsSellWindowCapture
    /// PURPOSE: True when the stored SIP history lacks the latest completed sell window or any of the 40 windows is
    /// incomplete. Fixed 2026-11-30: the old check looked only at the latest window, which the 20-pair close/open capture
    /// already fills with SIP 1m bars, so the 40-window backfill never ran (SBLK and CTRI had 21/40).
    /// WHEN CALLED: By EnsureSellWindowHistoryAsync, at most once per symbol per completed sell session per process.
    /// </summary>
    public static bool NeedsSellWindowCapture(BoringOvernightSellWindowHistoryResult existing, DateOnly latestCompleted) =>
        !existing.AllWindowsComplete ||
        !existing.Windows.Any(w => w.SellSessionDate == latestCompleted && w.ObservedIntervalCount > 0);
}

/// <summary>
/// TYPE: ReadyEvaluateRequest
/// PURPOSE: Request body for POST /api/boring-overnight/ready/evaluate.
/// WHEN CALLED: Bound by the endpoint.
/// </summary>
public sealed record ReadyEvaluateRequest(string Symbol, decimal? OperatorPrice = null, string? ScanDate = null, string? Pool = null);

/// <summary>TYPE: PoolSummary. PURPOSE: One candidate pool's signalled-night count and its Stage 0 summary. WHEN CALLED: Part of the shadow report.</summary>
public sealed record PoolSummary(string Pool, int Rows, AutomatedOvernightShadowSummary Summary);

/// <summary>
/// TYPE: ReadyShadowReport
/// PURPOSE: Shadow-log summary returned to the Dashboard.
/// WHEN CALLED: Returned by GetShadowSummaryAsync.
/// </summary>
public sealed record ReadyShadowReport(
    string RequestedMode,
    int LoggedSessions,
    int MinimumSessionsForLive,
    int SignalledSessions,
    int ResolvedSignals,
    int TouchedSignals,
    IReadOnlyList<ReadyShadowRow> Rows,
    IReadOnlyList<string> Errors,
    string Note)
{
    /// <summary>Stage 0 results per candidate pool (TOP4, SHORTLIST, MANUAL, UNTAGGED) so the Top 4 rule stays measurable on its own.</summary>
    public IReadOnlyList<PoolSummary>? PoolGroups { get; init; }

    /// <summary>Logged evaluations left out because their symbols came from a scan of another day (stale-scan guard). Kept in the file, never counted.</summary>
    public int StaleSourceEntries { get; init; }

    /// <summary>Stage 0 Automated Overnight shadow summary (plans, fills, both fallback exits); research only.</summary>
    public AutomatedOvernightShadowSummary? Automation { get; init; }

    /// <summary>Control group (same fixed 15:30 ET rule on every evaluated symbol), aggregated by READY / not READY label.</summary>
    public IReadOnlyList<ControlGroupSummary>? ControlGroups { get; init; }

    /// <summary>Stage 0 scorecard against the proposed (not yet approved) pass criteria.</summary>
    public AutomatedOvernightScorecardReport? Scorecard { get; init; }
}
