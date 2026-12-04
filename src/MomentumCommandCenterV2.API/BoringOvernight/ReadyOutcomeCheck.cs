namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: ReadyOutcomeCheckStatus
/// PURPOSE: What the automatic Day 2 outcome check last did. Counts are copied from the shadow-log report; they are null
/// until a check has finished.
/// WHEN CALLED: Returned by GET /api/boring-overnight/ready/outcome-check.
/// </summary>
public sealed record ReadyOutcomeCheckStatus(string Status, DateTimeOffset? CheckedAtUtc, string? CheckedThrough,
    int? LoggedSessions, int? MinimumSessions, int? Resolved, int? Touched, int? Pending, IReadOnlyList<string> Errors);

/// <summary>
/// TYPE: ReadyOutcomeCheckStore
/// PURPOSE: Keeps the last automatic check in memory for the Dashboard.
/// WHEN CALLED: Written by <see cref="ReadyOutcomeCheckWorker"/>; read by the API route.
/// </summary>
public sealed class ReadyOutcomeCheckStore
{
    private volatile ReadyOutcomeCheckStatus _current =
        new("Waiting for the first check after start-up.", null, null, null, null, null, null, null, []);

    /// <summary>The last recorded state.</summary>
    public ReadyOutcomeCheckStatus Current => _current;

    /// <summary>PURPOSE: Records a new state. WHEN CALLED: By the worker.</summary>
    public void Set(ReadyOutcomeCheckStatus status) => _current = status;
}

/// <summary>
/// TYPE: ReadyOutcomeCheckRules
/// PURPOSE: Pure rule for when the automatic check runs.
/// WHEN CALLED: By the worker and unit tests.
/// </summary>
public static class ReadyOutcomeCheckRules
{
    /// <summary>Wait before trying again after a check that had errors.</summary>
    public static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(30);

    /// <summary>
    /// METHOD: IsDue
    /// PURPOSE: Due when a Day 2 window has ended since the last clean check (including the first check after start-up);
    /// after a failed attempt, only once <see cref="RetryAfterError"/> has passed.
    /// WHEN CALLED: On each worker loop.
    /// </summary>
    public static bool IsDue(DateOnly latestCompleted, DateOnly? checkedThrough, DateTimeOffset? lastFailureUtc, DateTimeOffset nowUtc) =>
        (checkedThrough is null || latestCompleted > checkedThrough) &&
        (lastFailureUtc is null || nowUtc - lastFailureUtc.Value >= RetryAfterError);
}

/// <summary>
/// TYPE: ReadyOutcomeCheckWorker
/// PURPOSE: Fills in READY shadow-log Day 2 outcomes without a click (operator "Yes, automate it", 2026-12-04): once
/// after start-up and again after each Day 2 window ends (20:00 ET plus the 16-minute delayed-SIP margin), it runs the
/// same shadow-log summary as the Dashboard button, which captures the delayed-SIP sell-window history it needs.
/// Disabled with BoringOvernight:ReadyOutcomeCheck:Enabled=false. Research only: never READY or an order.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class ReadyOutcomeCheckWorker(IServiceScopeFactory scopes, ReadyOutcomeCheckStore store,
    IConfiguration configuration, ILogger<ReadyOutcomeCheckWorker> logger) : BackgroundService
{
    /// <summary>PURPOSE: The polling loop. WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("BoringOvernight:ReadyOutcomeCheck:Enabled", true))
        {
            store.Set(store.Current with { Status = "Disabled in configuration." });
            return;
        }
        DateOnly? checkedThrough = null;
        DateTimeOffset? lastFailure = null;
        try
        {
            // Let start-up work (index warm-up, first scans) finish first.
            await Task.Delay(TimeSpan.FromSeconds(90), stoppingToken);
            while (true)
            {
                var now = DateTimeOffset.UtcNow;
                var latest = BoringOvernightSellWindowHistoryService.GetLatestCompletedSellSessionDate(now - MarketData.AlpacaDailyMarketDataClient.SipDelay);
                if (ReadyOutcomeCheckRules.IsDue(latest, checkedThrough, lastFailure, now))
                {
                    try
                    {
                        using var scope = scopes.CreateScope();
                        var report = await scope.ServiceProvider.GetRequiredService<BoringOvernightReadyService>()
                            .GetShadowSummaryAsync(now, stoppingToken);
                        var failed = report.Errors.Count > 0;
                        lastFailure = failed ? now : null;
                        if (!failed) checkedThrough = latest;
                        store.Set(new ReadyOutcomeCheckStatus(
                            failed ? "Checked with errors; trying again in 30 minutes." : "Checked automatically.",
                            DateTimeOffset.UtcNow, latest.ToString("yyyy-MM-dd"), report.LoggedSessions, report.MinimumSessionsForLive,
                            report.ResolvedSignals, report.TouchedSignals,
                            report.Rows.Count(r => r.Signalled && r.Outcome == "PENDING"), report.Errors));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                    {
                        lastFailure = now;
                        store.Set(store.Current with { Status = "Last check failed (" + ex.GetType().Name + "); trying again in 30 minutes." });
                        logger.LogWarning(ex, "Automatic Day 2 outcome check failed.");
                    }
                }
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
