using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Any;
using MomentumCommandCenterV2.API.Hosting;
using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using MomentumCommandCenterV2.API.MorningBrief;
using MomentumCommandCenterV2.Application.Interfaces;
using MomentumCommandCenterV2.Application.Services;
using MomentumCommandCenterV2.Infrastructure.Persistence;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // Keep Swagger UI organized by workflow rather than the default minimal-API group.
    options.TagActionsBy(api =>
    {
        var path = "/" + (api.RelativePath ?? string.Empty).Split('?')[0].TrimStart('/');
        string tag;
        if (path == "/api/health" || path == "/api/providers/status")
            tag = "System & Provider Health";
        else if (path == "/api/market-data/compare" || path == "/api/market-data/bars" || path == "/api/market-data/latest-trade" || path == "/api/market-data/instrument" || path == "/api/market-data/yahoo-extended-hours" || path == "/api/market-data/import-csv" || path == "/api/market-data/stored-bars" || path == "/api/market-data/replay" || path == "/api/market-data/stream/status" || path == "/api/market-data/daily" || path == "/api/market-data/catalyst-assessment" || path.StartsWith("/api/market-data/catalyst-reviews", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/market-data/catalyst-re-reviews", StringComparison.OrdinalIgnoreCase))
            tag = "Market Data";
        else if (path == "/api/scanner/universe")
            tag = "Scanner & Discovery";
        else if (path == "/api/market-data/collector/status")
            tag = "Collection & Operations";
        else if (path == "/api/watchlists/exclusions" || path.StartsWith("/api/watchlists/exclusions/", StringComparison.OrdinalIgnoreCase) ||
                 path == "/api/watchlists/pending-catalysts" || path.StartsWith("/api/watchlists/pending-catalysts/", StringComparison.OrdinalIgnoreCase))
            tag = "Watchlists & Exclusions";
        else if (path.StartsWith("/api/strategy-report/", StringComparison.OrdinalIgnoreCase))
            tag = "Strategy Reports";
        else if (path.StartsWith("/api/boring-overnight/", StringComparison.OrdinalIgnoreCase))
            tag = "Boring Overnight";
        else if (path == "/api/morning-brief" || path == "/api/morning-brief/history")
            tag = "Morning Report";
        else
            tag = "Other";
        return new[] { tag };
    });
});
builder.Services.AddSingleton<CatalystHumanReviewStore>();
builder.Services.AddSingleton<CatalystReReviewStore>();
builder.Services.AddSingleton<MomentumCommandCenterV2.API.StrategyReports.IThinkorswimAtrObservationStore, MomentumCommandCenterV2.API.StrategyReports.JsonlThinkorswimAtrObservationStore>();
builder.Services.AddSingleton<IMarketBarObservationStore, JsonlMarketBarObservationStore>();
// Registered first so the one-time index rebuild starts before the other hosted workers.
builder.Services.AddHostedService<JsonlMarketBarIndexWarmupService>();
builder.Services.AddSingleton<LiveSignalLogStore>();
builder.Services.AddSingleton<IntradaySettingsStore>();
builder.Services.AddSingleton<LiveSymbolAssessmentService>();
builder.Services.AddSingleton<AlpacaMinuteBarStreamWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AlpacaMinuteBarStreamWorker>());
builder.Services.AddSingleton<IScannerDiscoveryEventStore>(_ => new JsonlScannerDiscoveryEventStore(
    Environment.GetEnvironmentVariable("MCC_SCANNER_DISCOVERY_PATH")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MomentumCommandCenterV2", "scanner-discoveries.jsonl")));
builder.Services.AddSingleton<ScannerDiscoveryIngestionService>();
builder.Services.AddHttpClient<AlpacaScannerDiscoverySource>(client =>
{
    client.BaseAddress = new Uri("https://data.alpaca.markets/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
// Automatic momentum scanner (2026-11-16): free Alpaca screeners + IEX 5m bars + delayed-SIP prior Daily close.
builder.Services.AddHttpClient<AlpacaAutoScanClient>(client =>
{
    client.BaseAddress = new Uri("https://data.alpaca.markets/");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton(sp => new AutoMomentumScanService(
    sp.GetRequiredService<AlpacaAutoScanClient>(),
    sp.GetRequiredService<MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore>(),
    sp.GetRequiredService<ILogger<AutoMomentumScanService>>(),
    standingSymbols: sp.GetRequiredService<IConfiguration>().GetSection("MarketData:AutoScan:StandingSymbols").Get<string[]>()));
builder.Services.AddHostedService<AutoMomentumScanWorker>();
// Pre-market gap watch (operator "Yes" 2026-12-02): detection only, free Alpaca sources.
builder.Services.AddSingleton(sp => new PremarketGapWatchService(
    sp.GetRequiredService<AlpacaAutoScanClient>(),
    sp.GetRequiredService<AlpacaCatalystAssessmentClient>(),
    sp.GetRequiredService<MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore>()));
// Automatic pre-market gap check (operator request 2026-12-02): runs without the Dashboard, logs each new gap symbol once a day.
builder.Services.AddSingleton<PremarketGapStore>();
builder.Services.AddHostedService<PremarketGapWorker>();
// Server-side READY watcher (operator "Yes, build it" 2026-12-03): no Dashboard needed; decision support only.
builder.Services.AddSingleton<ReadyWatchStore>();
builder.Services.AddSingleton<IReadyAlertSink, WindowsReadyAlertSink>();
builder.Services.AddHostedService<ReadyWatchWorker>();
// Keep the PC awake around market hours so the watchers can alert (operator "Yes, build it" 2027-01-02).
builder.Services.AddSingleton<MomentumCommandCenterV2.API.Hosting.KeepAwakeStatus>();
builder.Services.AddHostedService<MomentumCommandCenterV2.API.Hosting.KeepAwakeWorker>();
// End of Day check of the Day's Winners against MCC's own logs (operator request 2026-12-07). No provider request.
builder.Services.AddSingleton(sp => new DayWinnersService(
    Environment.GetEnvironmentVariable("MCC_SCANNER_DISCOVERY_PATH")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "scanner-discoveries.jsonl"),
    ct => sp.GetRequiredService<AutoMomentumScanService>().ReadScanLogAsync(ct),
    sp.GetRequiredService<LiveSignalLogStore>(), sp.GetRequiredService<ReadyWatchStore>()));
// After-alert price report for the intraday observe-only review (operator "Yes, build it" 2026-12-04). IEX history only.
builder.Services.AddSingleton<ReadyOutcomeStore>();
builder.Services.AddSingleton(sp =>
{
    var alpaca = sp.GetRequiredService<AlpacaMarketDataAdapter>();
    return new ReadyOutcomeService(sp.GetRequiredService<ReadyWatchStore>(), sp.GetRequiredService<ReadyOutcomeStore>(),
        (symbol, from, to, ct) => alpaca.GetBarsAsync(symbol, TimeSpan.FromMinutes(1), from, to, ct));
});
// Intraday Stage 0 shadow (operator "Yes, build it" 2026-12-15): a fixed plan with costs on every first READY alert. History only; sends no order.
builder.Services.AddSingleton<IntradayPlanStore>();
builder.Services.AddSingleton(sp =>
{
    var alpaca = sp.GetRequiredService<AlpacaMarketDataAdapter>();
    return new IntradayPlanService(sp.GetRequiredService<ReadyWatchStore>(), sp.GetRequiredService<IntradayPlanStore>(),
        (symbol, from, to, ct) => alpaca.GetBarsAsync(symbol, TimeSpan.FromMinutes(1), from, to, ct));
});
// Observe-only scorecard (operator "Approve, build scorecard" 2026-12-14). Report only; no signal rule reads it.
builder.Services.AddSingleton(sp =>
{
    var alpaca = sp.GetRequiredService<AlpacaMarketDataAdapter>();
    return new ObserveOnlyScorecardService(sp.GetRequiredService<ReadyOutcomeService>(), sp.GetRequiredService<ReadyWatchStore>(),
        Path.Combine(builder.Environment.ContentRootPath, "App_Data", "observe-only-review.json"),
        (symbol, from, to, ct) => alpaca.GetBarsAsync(symbol, TimeSpan.FromMinutes(1), from, to, ct));
});
// TOS alert email bridge (2026-11-30): scan D alert emails add symbols to 2.a. Off unless MarketData:TosAlertEmail is set
// up; the password lives in user secrets only.
builder.Services.AddSingleton(sp => TosAlertEmailOptions.FromConfiguration(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<ITosAlertMailbox>(sp => new ImapTosAlertMailbox(sp.GetRequiredService<TosAlertEmailOptions>()));
builder.Services.AddSingleton<TosAlertEmailBridge>();
builder.Services.AddHostedService<TosAlertEmailWorker>();
// Header market chip (2026-11-16): SPY/QQQ trend from the live assessment + official event schedule. Awareness only.
builder.Services.AddSingleton(sp => new MarketRegimeService(
    sp.GetRequiredService<LiveSymbolAssessmentService>(),
    Path.Combine(builder.Environment.ContentRootPath, "App_Data", "macro-events.json")));
// Research history export (2026-11-16): one-button daily export from the Dashboard; data outside the repository.
builder.Services.AddSingleton(sp => new MomentumCommandCenterV2.API.BoringOvernight.OvernightHistoryExportService(
    MomentumCommandCenterV2.API.BoringOvernight.OvernightHistoryExportService.ResolveDataRoot(
        builder.Configuration["Research:DataRoot"], builder.Environment.ContentRootPath),
    (symbol, days, ct) => sp.GetRequiredService<AlpacaDailyMarketDataClient>().GetDailyHistoryAsync(symbol, DateTimeOffset.UtcNow, days, "split", ct)));
// "Similar past nights" research line (operator "Yes" 2026-12-02): reads the newest History export pairs.csv.
builder.Services.AddSingleton(_ => new MomentumCommandCenterV2.API.BoringOvernight.SimilarNightsService(
    MomentumCommandCenterV2.API.BoringOvernight.OvernightHistoryExportService.ResolveDataRoot(
        builder.Configuration["Research:DataRoot"], builder.Environment.ContentRootPath)));
builder.Services.AddHttpClient<AlpacaNewsClient>(client =>
{
    client.BaseAddress = new Uri("https://data.alpaca.markets/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<AlpacaDailyMarketDataClient>(client =>
{
    client.BaseAddress = new Uri("https://data.alpaca.markets/");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddHttpClient<MassiveDailyMarketDataClient>(client =>
{
    client.BaseAddress = new Uri("https://api.massive.com/");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddHttpClient<AlpacaCatalystAssessmentClient>(client =>
{
    client.BaseAddress = new Uri("https://data.alpaca.markets/");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddSingleton<IScannerDiscoverySource>(sp => sp.GetRequiredService<AlpacaScannerDiscoverySource>());
builder.Services.AddSingleton<AlpacaScannerDiscoveryHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AlpacaScannerDiscoveryHostedService>());
builder.Services.AddSingleton<MomentumCommandCenterV2.API.MarketData.MarketDataCollectionWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MomentumCommandCenterV2.API.MarketData.MarketDataCollectionWorker>());
builder.Services.AddSingleton<MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore>();
builder.Services.AddSingleton<MomentumCommandCenterV2.API.Watchlists.PendingCatalystStore>();
builder.Services.AddSingleton<MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotStore>();
builder.Services.AddSingleton<MomentumCommandCenterV2.API.BoringOvernight.ThinkorswimDailyGapReferenceStore>();
builder.Services.AddSingleton(_ => new MomentumCommandCenterV2.API.BoringOvernight.CatalystAttestationStore());
builder.Services.AddSingleton(_ => new MomentumCommandCenterV2.API.BoringOvernight.EarningsAttestationStore());
builder.Services.AddSingleton(_ => new MomentumCommandCenterV2.API.BoringOvernight.ReadyShadowLogStore());
builder.Services.AddSingleton(_ => new MomentumCommandCenterV2.API.BoringOvernight.OperatorBlockLogStore());
builder.Services.AddTransient<MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightReadyService>();
builder.Services.AddSingleton<MomentumCommandCenterV2.API.BoringOvernight.ReadyOutcomeCheckStore>();
builder.Services.AddHostedService<MomentumCommandCenterV2.API.BoringOvernight.ReadyOutcomeCheckWorker>();
// Server-side Overnight READY watcher (operator "Yes, build it" 2026-12-15): checks today's watch list in the buy windows with no browser tab.
builder.Services.AddSingleton<MomentumCommandCenterV2.API.BoringOvernight.OvernightWatchListStore>();
builder.Services.AddSingleton<MomentumCommandCenterV2.API.BoringOvernight.OvernightWatcherStatusStore>();
builder.Services.AddSingleton(sp => new MomentumCommandCenterV2.API.BoringOvernight.OvernightReadyWatcher(
    sp.GetRequiredService<MomentumCommandCenterV2.API.BoringOvernight.OvernightWatchListStore>(),
    sp.GetRequiredService<MomentumCommandCenterV2.API.BoringOvernight.ReadyShadowLogStore>(),
    sp.GetRequiredService<MomentumCommandCenterV2.API.BoringOvernight.OvernightWatcherStatusStore>(),
    now => MomentumCommandCenterV2.API.MarketData.MarketSessionClock.GetSnapshot(now)));
builder.Services.AddHostedService<MomentumCommandCenterV2.API.BoringOvernight.OvernightReadyWatchWorker>();
builder.Services.AddSingleton<MorningBriefSnapshotStore>();
// Earnings calendar (operator request 2026-11-17): public Nasdaq calendar, only the date is sent. Nasdaq rejects
// requests without a browser-like User-Agent.
builder.Services.AddHttpClient(EarningsCalendarService.HttpClientName, client =>
{
    client.BaseAddress = new Uri("https://api.nasdaq.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
});
builder.Services.AddSingleton<EarningsCalendarService>();
builder.Services.AddHttpClient<YahooFinanceQuoteClient>(client =>
{
    client.BaseAddress = new Uri("https://query1.finance.yahoo.com/");
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("MomentumCommandCenter/3.0");
});
builder.Services.AddHttpClient<AlpacaMarketDataAdapter>(client =>
{
    client.BaseAddress = new Uri("https://data.alpaca.markets/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<MassiveMarketDataAdapter>(client =>
{
    client.BaseAddress = new Uri("https://api.massive.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<IMarketDataProvider>(sp => sp.GetRequiredService<AlpacaMarketDataAdapter>());
builder.Services.AddSingleton<IMarketDataProvider>(sp => sp.GetRequiredService<MassiveMarketDataAdapter>());

var app = builder.Build();
app.UseExceptionHandler();
app.UseSwagger();
app.UseSwaggerUI();
var frontendPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "..", "frontend"));
if (Directory.Exists(frontendPath))
{
    var frontendProvider = new PhysicalFileProvider(frontendPath);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = frontendProvider });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = frontendProvider,
        OnPrepareResponse = context =>
        {
            var fileName = context.File.Name;
            if (string.Equals(fileName, "index.html", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "app.js", StringComparison.OrdinalIgnoreCase))
            {
                context.Context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                context.Context.Response.Headers.Pragma = "no-cache";
            }
        }
    });
}

var processStartedAtUtc = DateTimeOffset.UtcNow;
app.MapGet("/api/health", () => Results.Ok(new
{
    service = "MomentumCommandCenterV2.API",
    status = "OK",
    mode = "decision-support-only",
    orderSubmission = "NOT IMPLEMENTED",
    timestampUtc = DateTimeOffset.UtcNow,
    processId = Environment.ProcessId,
    processStartedAtUtc,
    // Set by scripts/MCC.ps1 from `git rev-parse HEAD`; UNKNOWN when started another way.
    sourceSha = Environment.GetEnvironmentVariable("MCC_SOURCE_SHA") ?? "UNKNOWN",
    launchedBy = Environment.GetEnvironmentVariable("MCC_LAUNCHED_BY") ?? "UNKNOWN",
    gracefulShutdownEnabled = LocalShutdownPolicy.Evaluate(
        Environment.GetEnvironmentVariable(LocalShutdownPolicy.TokenEnvironmentVariable), null, System.Net.IPAddress.Loopback)
        != LocalShutdownDecision.Disabled
}))
.WithSummary("Check API liveness")
.WithDescription("Example response: { \"status\": \"OK\", \"mode\": \"decision-support-only\", \"orderSubmission\": \"NOT IMPLEMENTED\", \"processId\": 1234, \"sourceSha\": \"<git sha or UNKNOWN>\" }.");

app.MapPost("/api/admin/shutdown", (HttpContext context, IHostApplicationLifetime lifetime) =>
{
    var decision = LocalShutdownPolicy.Evaluate(
        Environment.GetEnvironmentVariable(LocalShutdownPolicy.TokenEnvironmentVariable),
        context.Request.Headers[LocalShutdownPolicy.TokenHeader].FirstOrDefault(),
        context.Connection.RemoteIpAddress);
    if (decision == LocalShutdownDecision.Disabled) return Results.NotFound();
    if (decision == LocalShutdownDecision.Forbidden) return Results.StatusCode(StatusCodes.Status403Forbidden);
    // Stop after the response is sent; hosted workers receive their normal StopAsync cancellation.
    _ = Task.Run(async () => { await Task.Delay(250); lifetime.StopApplication(); });
    return Results.Accepted(value: new { status = "STOPPING", processId = Environment.ProcessId });
})
.ExcludeFromDescription();

app.MapPost("/api/overnight-scanner/thinkorswim-daily-bars", async (
    MomentumCommandCenterV2.API.BoringOvernight.ThinkorswimDailyGapImport request,
    MomentumCommandCenterV2.API.BoringOvernight.ThinkorswimDailyGapReferenceStore store,
    CancellationToken ct) =>
{
    try
    {
        var saved = await store.AppendAsync(request, ct);
        return Results.Ok(new { status = "IMPORTED_REFERENCE_ONLY", saved.ImportId, saved.ImportedAtUtc,
            saved.ContentFingerprint, calculation = saved.Calculation,
            qualification = "NOT_ESTABLISHED", note = "TOS source values are stored as reference evidence. Session parity, source completeness and independent qualification are not inferred." });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithSummary("Import Thinkorswim daily OHLC reference observations and calculate the eight Overnight Scanner columns")
.WithDescription("Requires explicit source, aggregation, extended-hours, corporate-action-adjustment and chart-timezone metadata. At least 21 daily bars are required for all 20 gap observations. Does not substitute provider bars or certify session parity.");

app.MapGet("/api/overnight-scanner/thinkorswim-daily-bars", async (
    string? symbol,
    int? limit,
    MomentumCommandCenterV2.API.BoringOvernight.ThinkorswimDailyGapReferenceStore store,
    CancellationToken ct) =>
{
    try { return Results.Ok(await store.LatestAsync(symbol, limit ?? 50, ct)); }
    catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithSummary("Read imported Thinkorswim daily-gap reference calculations");

// Daily source cross-check: Alpaca Daily (split-adjusted, so the basis matches Massive adjusted=true)
// against Massive Daily over the same exact expected sessions. Diagnostic evidence only; it never
// changes qualification fields. Missing sessions are reported, never filled.
app.MapGet("/api/market-data/daily/cross-check", async (string symbol, AlpacaDailyMarketDataClient dailyClient, MassiveDailyMarketDataClient massiveClient, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (!massiveClient.IsConfigured)
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Massive not configured",
            detail: "Set MarketData:Massive:ApiKey (user secrets) or MASSIVE_API_KEY to run the Daily cross-check.");
    var now = DateTimeOffset.UtcNow;
    try
    {
        var alpaca = await dailyClient.GetMetricsAsync(symbol, now, ct, adjustment: "split");
        var massive = await massiveClient.GetSessionsAsync(symbol, alpaca.ExpectedSessionDates[0], alpaca.ExpectedSessionDates[^1], now, ct);
        var comparison = DailySourceCrossCheck.Compare(alpaca.ExpectedSessionDates, alpaca.Sessions, massive.Sessions);
        return Results.Ok(new
        {
            symbol = alpaca.Symbol,
            retrievedAtUtc = now,
            primary = new { alpaca.Provider, alpaca.Feed, alpaca.FeedCoverage, alpaca.Adjustment, alpaca.SipRequestStatus, alpaca.ValidSessionCount, alpaca.MissingSessionDates },
            reference = new { massive.Provider, massive.Adjustment, sessionCount = massive.Sessions.Count },
            comparison.Verdict,
            comparison.PriceTolerance,
            comparison.VolumeRelativeTolerance,
            comparison.StatusCounts,
            comparison.Rows,
            note = "Primary = Alpaca, reference = Massive; differences are primary minus reference. Both are split-adjusted for this comparison. Massive Basic publishes a session only after midnight Eastern, so the latest session can be MISSING_REFERENCE until then. A PASS is source-parity evidence only; it is not READY and not a quote."
        });
    }
    catch (ProviderNotConfiguredException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Daily provider not configured", detail: ex.Message);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Daily cross-check provider error", detail: ex.Message);
    }
}).WithName("GetDailySourceCrossCheck");

app.MapPost("/api/research/overnight-history/export", async (
    MomentumCommandCenterV2.API.BoringOvernight.HistoryExportRequest request,
    MomentumCommandCenterV2.API.BoringOvernight.OvernightHistoryExportService exportService,
    CancellationToken ct) =>
{
    try
    {
        var run = await exportService.RunAsync(request, DateTimeOffset.UtcNow, Environment.GetEnvironmentVariable("MCC_SOURCE_SHA"), ct);
        return run is null
            ? Results.Conflict(new { error = "An export is already running. Wait for it to finish." })
            : Results.Ok(run);
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (IOException ex) { return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Could not write the export files", detail: ex.Message); }
})
.WithSummary("Research: run the daily overnight-history export (Dashboard button)")
.WithDescription("Same output as scripts/Export-OvernightHistory.ps1: for the posted symbols (the imported TOS scanner), about `days` (default 730) of completed SIP Daily history per symbol, written to <DataRoot>/overnight-history/<UTC stamp>/ (pairs.csv, weekday-by-symbol.csv, weekday-pooled.csv, manifest.json), and the imported scanner rows to <DataRoot>/scanner-exports/. DataRoot = Research:DataRoot or the MCC-Data folder next to the repository. One run at a time. Research only.");

app.MapGet("/api/research/overnight-history/export-status", (MomentumCommandCenterV2.API.BoringOvernight.OvernightHistoryExportService exportService) =>
    Results.Ok(exportService.GetStatus(DateTimeOffset.UtcNow)))
.WithSummary("Research: whether today's overnight-history export has run (Dashboard or script)");

app.MapGet("/api/research/overnight-history", async (string symbol, int? days, AlpacaDailyMarketDataClient dailyClient, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    var calendarDays = days ?? 730;
    if (calendarDays is < 30 or > 1460)
        return Results.BadRequest(new { error = "days must be 30-1460 calendar days." });
    try
    {
        var sessions = await dailyClient.GetDailyHistoryAsync(symbol, DateTimeOffset.UtcNow, calendarDays, "split", ct);
        return Results.Ok(MomentumCommandCenterV2.API.BoringOvernight.OvernightHistoryAnalyzer.Analyze(sessions));
    }
    catch (ProviderNotConfiguredException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Daily market-data provider not configured", detail: ex.Message);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Daily provider request failed", detail: ex.Message);
    }
})
.WithSummary("Research: overnight history and weekday statistics for one symbol")
.WithDescription("Overnight return = next regular-session open / buy-session close - 1 from completed Daily bars (delayed historical SIP when DailyFeed=sip_delayed; split-adjusted), for about `days` calendar days (default 730). Returns every pair, statistics by the buy session's weekday and for all nights, and missing sessions (never bridged). RESEARCH ONLY: never READY or a trade instruction. Used by scripts/Export-OvernightHistory.ps1.");

app.MapGet("/api/boring-overnight/v3-column", async (string symbol, AlpacaDailyMarketDataClient dailyClient, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    try
    {
        var sessions = await dailyClient.GetRecentSessionsAsync(symbol, DateTimeOffset.UtcNow,
            MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightV3Calculator.MinimumBars, "split", ct);
        return Results.Ok(MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightV3ColumnEvaluation.FromSessions(sessions));
    }
    catch (ProviderNotConfiguredException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Daily market-data provider not configured", detail: ex.Message);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Daily provider request failed", detail: ex.Message);
    }
})
.WithSummary("V3 Boring Overnight column values from MCC's Daily source (parity reference for the Thinkorswim V3 columns)")
.WithDescription("Calculates the V3 Edge, Boringness and Status columns (MCC-V3-BORING-0.1, BORING-0.1-PROVISIONAL) from the latest 21 completed Alpaca SIP Daily sessions (split-adjusted, delayed historical query). A missing session or a non-consolidated feed returns DATA?. Never READY: catalyst, exclusion list, freshness and 5M permission are checked by the READY evaluator. Compare with Thinkorswim after the regular close.");

app.MapGet("/api/market-data/daily", async (string symbol, string? adjustment, AlpacaDailyMarketDataClient dailyClient, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    // 2026-11-19: optional adjustment=split for the Dashboard DAY % CHANGE tile (prior close not shifted by dividends).
    var adj = string.IsNullOrWhiteSpace(adjustment) ? "all" : adjustment.Trim().ToLowerInvariant();
    if (adj is not ("all" or "split"))
        return Results.BadRequest(new { error = "adjustment must be all or split." });
    try
    {
        var metrics = await dailyClient.GetMetricsAsync(symbol, DateTimeOffset.UtcNow, ct, adj);
        return Results.Ok(metrics);
    }
    catch (ProviderNotConfiguredException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Daily market-data provider not configured", detail: ex.Message);
    }
    catch (HttpRequestException ex)
    {
        var providerStatus = ex.StatusCode;
        var statusCode = providerStatus == System.Net.HttpStatusCode.UnprocessableEntity
            ? StatusCodes.Status422UnprocessableEntity
            : providerStatus == System.Net.HttpStatusCode.TooManyRequests
                ? StatusCodes.Status503ServiceUnavailable
                : StatusCodes.Status502BadGateway;
        var title = statusCode == StatusCodes.Status422UnprocessableEntity
            ? "Daily market-data symbol or request is not supported"
            : statusCode == StatusCodes.Status503ServiceUnavailable
                ? "Daily market-data provider is rate limited"
                : "Daily market-data provider request failed";
        return Results.Problem(statusCode: statusCode, title: title, detail: ex.Message);
    }
    catch (InvalidOperationException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Daily market-data response invalid", detail: ex.Message);
    }
})
.WithName("GetDailyMarketMetrics")
.WithSummary("Get adjusted Daily close, SMA20 and 20-session average volume")
.WithDescription("Uses Alpaca 1Day bars with adjustment=all (optional ?adjustment=split). SMA20 and average daily volume use the latest 20 completed regular sessions; the current session is excluded until 16:00 America/New_York. Fewer than 20 completed sessions returns null metrics. Feed entitlement, source coverage and adjustment parity require runtime validation.");

app.MapGet("/api/market-data/catalyst-assessment", async (string symbol, int? lookbackHours, AlpacaCatalystAssessmentClient catalystClient, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (lookbackHours is < 1 or > 720)
        return Results.BadRequest(new { error = "lookbackHours must be 1-720 (default 24)." });
    try
    {
        var assessment = await catalystClient.AssessAsync(symbol, DateTimeOffset.UtcNow, ct, lookbackHours ?? 24);
        return Results.Ok(assessment);
    }
    catch (ProviderNotConfiguredException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Catalyst news provider not configured", detail: ex.Message);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Catalyst news provider request failed", detail: ex.Message);
    }
    catch (InvalidOperationException ex)
    {
        return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Catalyst news response invalid", detail: ex.Message);
    }
})
.WithName("GetCatalystAssessment")
.WithSummary("Retrieve ticker-scoped news and apply provisional catalyst triage")
.WithDescription("Retrieves Alpaca News for the symbol over the preceding 24 hours and applies versioned transparent phrase rules. Statuses are RISK_PRESENT, MATERIAL_EVENT_REVIEW, UNCLASSIFIED_NEWS_REVIEW or UNKNOWN. This is not a validated classifier, does not assert CLEAR_WITH_SOURCE, and cannot independently clear a candidate.");

app.MapGet("/api/market-session/clock", () =>
    Results.Ok(MomentumCommandCenterV2.API.MarketData.MarketSessionClock.GetSnapshot(DateTimeOffset.UtcNow)))
.WithSummary("Get the current US-equities session phase and countdown target")
.WithDescription("Returns the next regular close, after-hours end, or regular open using America/New_York and the MCC US equities calendar (rule-based holidays plus a maintained list of unscheduled closures).");

app.MapGet("/api/providers/status", (IEnumerable<IMarketDataProvider> providers, IConfiguration configuration) =>
    Results.Ok(providers.Select(p =>
    {
        var alpaca = p as AlpacaMarketDataAdapter;
        var feedKey = "MarketData:Alpaca:Feed";
        var feedSources = (configuration as IConfigurationRoot)?.Providers
            .Select(provider =>
            {
                provider.TryGet(feedKey, out var value);
                return (Source: provider.ToString() ?? provider.GetType().Name, Value: value);
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Value))
            .ToArray() ?? Array.Empty<(string Source, string? Value)>();
        var effectiveFeedSource = feedSources.LastOrDefault().Source
            ?? "SIP safety default (no explicit configuration value)";
        return new
        {
            provider = p.ProviderName,
            configuredFeed = alpaca?.ConfiguredFeed,
            delayedHistoricalSipMinutes = alpaca?.DelayedHistoricalSipMinutesAllowed,
            configuredFeedSource = string.Equals(p.ProviderName, "Alpaca", StringComparison.OrdinalIgnoreCase)
                ? effectiveFeedSource
                : null,
            feedConfigurationSources = string.Equals(p.ProviderName, "Alpaca", StringComparison.OrdinalIgnoreCase)
                ? feedSources.Select(item => new { source = item.Source, value = item.Value }).ToArray()
                : null,
            configured = p.IsConfigured,
            validated = p.HasSuccessfulDataValidation,
            status = !p.IsConfigured
                ? "NOT_CONFIGURED"
                : p.HasSuccessfulDataValidation
                    ? "VALIDATED_DATA_RETURNED"
                    : "CONFIGURED_NOT_YET_VALIDATED",
            lastSuccessfulDataValidationUtc = p.LastSuccessfulDataValidationUtc,
            lastSuccessfulDataValidationBarCount = p.LastSuccessfulDataValidationBarCount,
            capabilities = p.Capabilities,
            credentialLocation = "server environment / user secrets; never frontend"
        };
    })))
.WithSummary("Show configured provider status")
.WithDescription("Example: Alpaca configured=true, status=VALIDATED_DATA_RETURNED after a non-empty response in this process. This does not prove streaming or complete coverage.");

app.MapGet("/api/market-data/compare", async (
    string symbol,
    string timeframe,
    DateTimeOffset from,
    DateTimeOffset to,
    IEnumerable<IMarketDataProvider> providers,
    IMarketBarObservationStore barStore,
    CancellationToken cancellationToken) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (!TryGetTimeframe(timeframe, out var span))
        return Results.BadRequest(new { error = "Timeframe must be 1m or 5m." });
    if (from >= to || to - from > TimeSpan.FromDays(31))
        return Results.BadRequest(new { error = "Require from < to and a window of 31 days or less." });

    var results = await Task.WhenAll(providers.Select(async provider =>
    {
        try
        {
            var bars = await provider.GetBarsAsync(symbol.ToUpperInvariant(), span, from, to, cancellationToken);
            var ordered = bars.OrderBy(b => b.Timestamp).ToArray();
            var persisted = await barStore.AppendAsync(ordered, cancellationToken);
            var duplicates = ordered.GroupBy(b => b.Timestamp).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
            var gaps = FindGaps(ordered, span);
            return new ProviderComparisonResult(provider.ProviderName, provider.IsConfigured,
                ordered.Length, persisted, ordered.FirstOrDefault(), ordered.LastOrDefault(), duplicates.Length,
                gaps.Count, gaps.Take(25).ToArray(), null, provider.Capabilities);
        }
        catch (ProviderNotConfiguredException ex)
        {
            return ProviderComparisonResult.Unavailable(provider.ProviderName, false, ex.Message, provider.Capabilities);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            return ProviderComparisonResult.Unavailable(provider.ProviderName, provider.IsConfigured,
                $"{ex.GetType().Name}: {ex.Message}", provider.Capabilities);
        }
    }));
    return Results.Ok(new
    {
        symbol = symbol.ToUpperInvariant(),
        timeframe = timeframe.ToLowerInvariant(),
        from,
        to,
        generatedAtUtc = DateTimeOffset.UtcNow,
        results,
        interpretation = "Gap counts are timestamp intervals between returned bars, not proof of provider failure or zero trading. Compare only like-for-like feeds, sessions, entitlements, and aggregation rules."
    });
})
.WithSummary("Compare historical OHLCV bars across configured providers")
.WithDescription("UTC-only example: symbol=SPY, timeframe=5m, from=2026-10-23T13:30:00Z, to=2026-10-23T13:50:00Z. On 2026-10-23, 13:30Z = 06:30 Arizona time (America/Phoenix). Use ISO-8601 UTC timestamps ending in Z for all from/to parameters; maximum window 31 days.");

app.MapGet("/api/scanner/discoveries", async (
    int? limit,
    IScannerDiscoveryEventStore store,
    AlpacaScannerDiscoverySource source,
    AlpacaScannerDiscoveryHostedService worker,
    CancellationToken ct) =>
{
    var take = limit ?? 200;
    if (take is < 1 or > 2000)
        return Results.BadRequest(new { error = "limit must be between 1 and 2000." });
    var all = await store.ReadAllAsync(ct);
    return Results.Ok(new
    {
        provider = "Alpaca",
        source = "SIP-based stock movers endpoint",
        configured = source.IsConfigured,
        health = worker.Health,
        count = all.Count,
        returned = Math.Min(take, all.Count),
        discoveries = all.OrderByDescending(x => x.ReceivedAt).Take(take).ToArray(),
        note = "Top gainers/losers discovery only. These events are not a complete exchange universe and do not create 5M Permission or 1M READY."
    });
})
.WithSummary("Read persisted Alpaca market-mover discoveries")
.WithDescription("Reads append-only top-50 gainers and losers observations collected by the hosted Alpaca screener poller. The endpoint uses Alpaca's SIP-based movers source; an entitlement or API error appears in collector health.");

app.MapGet("/api/scanner/universe", async (
    string symbols,
    string timeframe,
    DateTimeOffset from,
    DateTimeOffset to,
    string? providerName,
    IEnumerable<IMarketDataProvider> providers,
    IMarketBarObservationStore barStore,
    CancellationToken cancellationToken) =>
{
    var requestedSymbols = symbols.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' },
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(s => s.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    if (requestedSymbols.Length == 0 || requestedSymbols.Length > 50 || requestedSymbols.Any(s => !IsValidSymbol(s)))
        return Results.BadRequest(new { error = "Provide 1–50 valid comma-separated symbols (1–8 letters, digits, dot, or hyphen)." });
    if (!TryGetTimeframe(timeframe, out var span))
        return Results.BadRequest(new { error = "Timeframe must be 1m or 5m." });
    if (from >= to || to - from > TimeSpan.FromDays(7))
        return Results.BadRequest(new { error = "Require from < to and a window of 7 days or less for universe scans." });
    var provider = providers.FirstOrDefault(p => string.Equals(p.ProviderName, providerName ?? "Alpaca", StringComparison.OrdinalIgnoreCase));
    if (provider is null) return Results.BadRequest(new { error = "Unknown provider. Use Alpaca or Massive." });

    var results = await Task.WhenAll(requestedSymbols.Select(async symbol =>
    {
        try
        {
            var bars = (await provider.GetBarsAsync(symbol, span, from, to, cancellationToken))
                .OrderBy(b => b.Timestamp).GroupBy(b => b.Timestamp).Select(g => g.First()).ToArray();
            var persisted = await barStore.AppendAsync(bars, cancellationToken);
            if (bars.Length == 0)
                return new {
                    symbol, provider = provider.ProviderName, timeframe, status = "NO_BARS_RETURNED",
                    barCount = 0, persistedObservationCount = persisted, firstTimestampUtc = (DateTimeOffset?)null,
                    latestTimestampUtc = (DateTimeOffset?)null, latestBarAgeMinutes = (double?)null,
                    changePercent = (double?)null, observedRangePercent = (double?)null, summedVolume = (long?)null,
                    interpretation = "No bars returned for this symbol/window; not proof that the symbol had zero trading activity."
                };
            var first = bars[0]; var latest = bars[^1];
            var high = bars.Max(b => b.High); var low = bars.Min(b => b.Low);
            var change = first.Close == 0 ? (double?)null : (latest.Close - first.Close) / first.Close * 100.0;
            var range = first.Close == 0 ? (double?)null : (high - low) / first.Close * 100.0;
            return new {
                symbol, provider = provider.ProviderName, timeframe, status = "OBSERVED",
                barCount = bars.Length, persistedObservationCount = persisted, firstTimestampUtc = (DateTimeOffset?)first.Timestamp,
                latestTimestampUtc = (DateTimeOffset?)latest.Timestamp,
                latestBarAgeMinutes = (double?)Math.Round(Math.Max(0, (DateTimeOffset.UtcNow - latest.Timestamp).TotalMinutes), 2),
                changePercent = change is null ? (double?)null : Math.Round(change.Value, 4),
                observedRangePercent = range is null ? (double?)null : Math.Round(range.Value, 4),
                summedVolume = (long?)bars.Sum(b => b.Volume),
                interpretation = "Observed historical bars only. No relative-volume baseline, quote/spread, catalyst, halt, sector, or Thinkorswim eligibility data is included."
            };
        }
        catch (Exception ex) when (ex is ProviderNotConfiguredException or HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            return new {
                symbol, provider = provider.ProviderName, timeframe, status = "REQUEST_FAILED",
                barCount = 0, persistedObservationCount = 0, firstTimestampUtc = (DateTimeOffset?)null,
                latestTimestampUtc = (DateTimeOffset?)null, latestBarAgeMinutes = (double?)null,
                changePercent = (double?)null, observedRangePercent = (double?)null, summedVolume = (long?)null,
                interpretation = ex.Message
            };
        }
    }));
    return Results.Ok(new {
        generatedAtUtc = DateTimeOffset.UtcNow,
        provider = provider.ProviderName,
        timeframe,
        fromUtc = from,
        toUtc = to,
        requestedSymbolCount = requestedSymbols.Length,
        scannedSymbolCount = results.Length,
        scope = "USER_SUPPLIED_UNIVERSE_ONLY",
        results = results.OrderByDescending(r => Math.Abs(r.changePercent ?? 0)).ToArray(),
        limitations = new[] {
            "This is not market-wide discovery; only supplied symbols are scanned.",
            "Change/range/volume are descriptive, not a recommendation or probability.",
            "No relative-volume baseline, spread/liquidity, catalyst/news, halt, sector, or Thinkorswim state is available.",
            "Do not treat missing bars as zero activity or a clean session."
        }
    });
})
.WithName("ScanUserSuppliedUniverse")
.WithSummary("Scan a user-supplied symbol universe using historical OHLCV")
.WithDescription("UTC-only example: GET /api/scanner/universe?symbols=SPY,QQQ,TTE&timeframe=5m&from=2026-10-26T13:30:00Z&to=2026-10-26T20:00:00Z&providerName=Alpaca. On 2026-10-26, 13:30Z = 06:30 Arizona and 20:00Z = 13:00 Arizona. Use ISO-8601 UTC timestamps ending in Z. This is a bounded, descriptive scan of supplied symbols, not market-wide movers discovery or a trade signal.")
.ProducesProblem(400);

app.MapGet("/api/market-data/stream/status", (AlpacaMinuteBarStreamWorker worker) =>
    Results.Ok(worker.Snapshot()))
.WithSummary("Show Alpaca minute-bar WebSocket stream health")
.WithDescription("The optional stream is disabled by default. Enable MarketData:Alpaca:StreamEnabled and configure StreamSymbols (or collector symbols) as the initial seed. MCC can add symbols dynamically through POST /api/market-data/stream/subscribe. Free Basic accounts use IEX; SIP requires eligible market-data access. The worker persists minute bars and late-bar corrections but does not submit orders.");

app.MapPost("/api/market-data/stream/subscribe", async (string symbol, AlpacaMinuteBarStreamWorker worker, CancellationToken ct) =>
{
    try { return Results.Ok(await worker.SubscribeAsync(symbol, ct)); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithSummary("Dynamically subscribe a symbol to Alpaca 1-minute bars")
.WithDescription("POST with query parameter symbol=XYZ. MCC calls this when a symbol is selected or added to Red Zone. Symbols are held in API memory and are automatically re-subscribed after reconnect; the front end does not need StreamSymbols edits for each symbol. The configured StreamSymbols list remains the initial seed after an API restart.");

app.MapGet("/api/market-data/collector/status", (MomentumCommandCenterV2.API.MarketData.MarketDataCollectionWorker worker) =>
    Results.Ok(worker.Snapshot()))
.WithSummary("Show background historical collector state")
.WithDescription("Configure MarketData:Collector:Symbols as a comma- or semicolon-separated list to enable. Collector polls overlapping recent 1m/5m windows, persists idempotently, and retries via provider adapter. It is not a market-wide scanner or websocket.");

app.MapGet("/api/scanner/auto-momentum", async (bool? refresh, AutoMomentumScanService scanService, CancellationToken ct) =>
{
    var run = refresh == true || scanService.Latest is null
        ? await scanService.RunIfDueAsync(TimeSpan.FromSeconds(60), ct)
        : scanService.Latest;
    return Results.Ok(run);
})
.WithSummary("Automatic momentum scan (operator TOS scans 1, 2A, 2B, Momentum Pivot, D) on free Alpaca data")
.WithDescription("Returns the latest automatic scan run. refresh=true runs a new scan when the latest is older than 60 seconds. The background worker runs every MarketData:AutoScan:IntervalSeconds (default 120) during the regular session. Universe: Alpaca most-actives (volume, trades) and top gainers; live price from IEX; prior close from completed delayed-SIP Daily bars; 5m bar conditions on IEX (volume conditions approximate). Discovery only: never READY or an order instruction.");

app.MapGet("/api/scanner/auto-momentum/added", (AutoMomentumScanService scanService) =>
    Results.Ok(scanService.GetAdded(DateTimeOffset.UtcNow)))
.WithSummary("Symbols the operator added to today's automatic scan");

app.MapPost("/api/scanner/auto-momentum/added", async (AutoScanAddRequest request, AutoMomentumScanService scanService, CancellationToken ct) =>
{
    var symbol = (request.Symbol ?? "").Trim().ToUpperInvariant();
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Enter one valid ticker symbol (letters, digits, '.' or '-')." });
    AutoScanAddedList added;
    try { added = scanService.AddSymbol(symbol, DateTimeOffset.UtcNow); }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
    catch (IOException ex) { return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Could not save the added symbol", detail: ex.Message); }
    // Scan now so the new symbol shows its five scan results without waiting for the next 2-minute run.
    var run = await scanService.RunIfDueAsync(TimeSpan.Zero, ct);
    return Results.Ok(new { added, run });
})
.WithSummary("Add one symbol (for example from a TOS scanner alert) to today's automatic scan, then scan")
.WithDescription("The symbol joins the automatic-scan universe for the current Eastern session (tag ADDED) and is evaluated by the same five scans every run; it is flagged only when a scan passes on a fresh bar and it is not excluded. At most 25 per session; the list resets on a new date. Discovery only.");

app.MapGet("/api/scanner/tos-alert-email/status", (TosAlertEmailBridge bridge) => Results.Ok(bridge.Status()))
.WithSummary("TOS alert email bridge: on/off, last check, last error and recent alert emails (no password, no email body)");

app.MapPost("/api/scanner/tos-alert-email/check-now", async (TosAlertEmailBridge bridge, CancellationToken ct) =>
{
    if (!bridge.Options.Configured) return Results.BadRequest(new { error = "The TOS alert email bridge is not set up (MarketData:TosAlertEmail in user secrets)." });
    var added = await bridge.ProcessAsync(DateTimeOffset.UtcNow, ct);
    return Results.Ok(new { added, status = bridge.Status() });
})
.WithSummary("TOS alert email bridge: check the mailbox now");

app.MapDelete("/api/scanner/auto-momentum/added/{symbol}", (string symbol, AutoMomentumScanService scanService) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Invalid symbol." });
    try { return Results.Ok(scanService.RemoveSymbol(symbol, DateTimeOffset.UtcNow)); }
    catch (IOException ex) { return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "Could not save the added-symbol list", detail: ex.Message); }
})
.WithSummary("Remove one operator-added symbol from today's automatic scan");

app.MapPost("/api/scanner/auto-momentum/tos-comparison", async (AutoScanComparisonRequest request, AutoMomentumScanService scanService, CancellationToken ct) =>
{
    var symbols = (request.Symbols ?? Array.Empty<string>()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToArray();
    if (symbols.Length == 0 || symbols.Length > 500 || symbols.Any(x => !IsValidSymbol(x)))
        return Results.BadRequest(new { error = "Provide 1–500 valid symbols from the imported TOS watchlist." });
    return Results.Ok(await scanService.RecordTosComparisonAsync(symbols, request.FileName, DateTimeOffset.UtcNow, ct));
})
.WithSummary("Record a side-by-side comparison of a TOS watchlist import with the automatic scan")
.WithDescription("Compares the imported TOS symbols with every symbol the automatic scan flagged or evaluated during the same Eastern session, and appends the result to auto-momentum-tos-comparisons.jsonl.");

app.MapGet("/api/scanner/auto-momentum/tos-comparison", async (AutoMomentumScanService scanService, CancellationToken ct) =>
    Results.Ok(new { sessions = await scanService.GetComparisonReportAsync(ct), targetSessions = 5 }))
.WithSummary("Side-by-side report: latest TOS-vs-MCC comparison per session");

app.MapGet("/api/market/earnings/week", async (string? date, EarningsCalendarService earnings, CancellationToken ct) =>
{
    var now = DateTimeOffset.UtcNow;
    DateOnly anchor;
    if (string.IsNullOrWhiteSpace(date)) anchor = EarningsCalendarService.EasternDate(now);
    else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out anchor))
        return Results.BadRequest(new { error = "date must be yyyy-MM-dd." });
    var monday = anchor.AddDays(-(((int)anchor.DayOfWeek + 6) % 7));
    var days = new List<object>();
    for (var i = 0; i < 5; i++)
    {
        var d = monday.AddDays(i);
        try { var day = await earnings.GetDayAsync(d, now, ct); days.Add(new { date = d, rows = day.Rows, error = (string?)null }); }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        { days.Add(new { date = d, rows = Array.Empty<EarningsRow>(), error = ex.Message }); }
    }
    return Results.Ok(new { weekOf = monday, todayEastern = EarningsCalendarService.EasternDate(now), source = "Nasdaq earnings calendar (api.nasdaq.com, unofficial public feed)", days });
})
.WithSummary("Earnings calendar for the Monday-Friday week containing date (default today, Eastern)")
.WithDescription("Every report Nasdaq lists per day: symbol, name, timing (BEFORE_OPEN / AFTER_CLOSE / NOT_SUPPLIED), market cap, EPS estimate. Cached 2 h (24 h for past dates). A day that fails carries an error instead of rows. Also used by the READY EARNINGS gate.");

app.MapGet("/api/market/regime", async (MarketRegimeService regime, CancellationToken ct) => Results.Ok(await regime.GetAsync(ct)))
.WithSummary("Header market chip: SPY/QQQ trend (RISK_ON / MIXED / RISK_OFF / CLOSED / DATA?) and scheduled-event flag")
.WithDescription("MCC-REGIME-0.1. Per symbol: 5m close vs session VWAP and EMA9 vs EMA20 from the live assessment (IEX). Overall: both bullish = RISK_ON, both bearish = RISK_OFF, otherwise MIXED; outside the regular session CLOSED. Event flag from App_Data/macro-events.json (official FOMC/BLS schedules): TODAY or NEXT_SESSION. Awareness only; no MCC gate reads it. Cached 30 s.");

app.MapGet("/api/market-data/live-assessment", async (
    string symbol,
    string? providerName,
    LiveSymbolAssessmentService assessmentService,
    CancellationToken cancellationToken) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    try
    {
        var result = await assessmentService.GetAsync(symbol, providerName ?? "Alpaca", cancellationToken);
        return Results.Ok(result);
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (ProviderNotConfiguredException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
    { return Results.Problem($"Live assessment failed: {ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithSummary("Calculate live 5M permission and 1M execution from provider OHLCV")
.WithDescription("Returns timestamped 1m/5m technical snapshots, same-time-of-day 5m relative volume, freshness, V2 permission/execution state, and recent 1m chart bars. Uses fresh WebSocket-persisted 1m bars when the subscription, 50-bar history, latest-bar freshness, and source-provenance checks pass; otherwise 1m falls back to historical REST. 5M permission remains REST-backed. The API assessment cache is 10 seconds; the browser refreshes every 15 seconds. 5M permission is withheld unless completed history, freshness, and five prior same-slot 5m volume samples are available.");

app.MapGet("/api/market-data/opportunity-quality/rank", async (
    string symbols,
    string? providerName,
    LiveSymbolAssessmentService assessmentService,
    MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore exclusionStore,
    CancellationToken cancellationToken) =>
{
    var requested = symbols.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' },
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(x => x.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    if (requested.Length == 0 || requested.Length > 50 || requested.Any(x => !IsValidSymbol(x)))
        return Results.BadRequest(new { error = "Provide 1–50 unique valid comma-separated symbols. The returned ranking covers this explicit pool only." });

    var selectedProvider = providerName ?? "Alpaca";
    var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    // Exclusion-watchlist symbols are hard-blocked in the pool. If the list cannot be read,
    // the ranking is still returned but flagged so no row is mistaken for exclusion-checked.
    HashSet<string>? excludedSymbols = null;
    string? exclusionError = null;
    try
    {
        excludedSymbols = (await exclusionStore.GetAsync(cancellationToken))
            .Select(x => x.Symbol.Trim().ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
    {
        exclusionError = $"{ex.GetType().Name}: {ex.Message}";
    }
    using var throttle = new SemaphoreSlim(4, 4);
    var assessments = await Task.WhenAll(requested.Select(async symbol =>
    {
        var excluded = excludedSymbols?.Contains(symbol) == true;
        await throttle.WaitAsync(cancellationToken);
        try
        {
            var assessment = await assessmentService.GetAsync(symbol, selectedProvider, cancellationToken);
            var root = JsonSerializer.SerializeToElement(assessment, jsonOptions);
            return OpportunityQualityPoolCandidateMapper.FromAssessment(symbol, root, excluded);
        }
        catch (Exception ex) when (ex is ArgumentException or ProviderNotConfiguredException or HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            return OpportunityQualityPoolCandidateMapper.FromFailure(symbol, ex, excluded, selectedProvider);
        }
        finally
        {
            throttle.Release();
        }
    }));

    var ranked = OpportunityQualityPoolRanker.Rank(assessments);
    return Results.Ok(new
    {
        generatedAtUtc = DateTimeOffset.UtcNow,
        provider = selectedProvider,
        rankingVersion = OpportunityQualityPoolRanker.Version,
        scope = "EXPLICIT_USER_SUPPLIED_POOL",
        candidateCount = ranked.Count,
        excludedCount = ranked.Count(x => x.Excluded),
        dataUnknownCount = ranked.Count(x => x.Status == "DATA?"),
        exclusionListChecked = exclusionError is null,
        exclusionError,
        ranked,
        note = "Exclusion-watchlist symbols are hard-BLOCKED with reason EXCLUDED_WATCHLIST. Each row carries provider, feed and 1m/5m source timestamps. Ranks every symbol supplied in this request. Ordering uses the existing diagnostic classification, then raw 5M RVOL, 30-bar 1M range/ATR, and prior-high distance; no weighted score or calibrated probability is invented. V2 eligibility/execution remain separate and unchanged. Missing/stale evidence sorts last as DATA?. This is not a market-wide scanner or order instruction."
    });
})
.WithName("RankOpportunityQualityPool")
.WithSummary("Rank an explicit candidate pool using diagnostic Opportunity Quality")
.WithDescription("Provide 1–50 unique comma-separated symbols and optional providerName. Every supplied symbol is assessed with bounded concurrency. The response includes all candidates, including DATA? and BLOCKED, and uses a disclosed diagnostic ordering without a composite score or probability claim.");

app.MapGet("/api/intraday/settings", (IntradaySettingsStore store) =>
{
    var now = DateTimeOffset.UtcNow;
    var settings = store.Current;
    var hold = MomentumCommandCenterV2.Core.OpeningEntryHold.Evaluate(now, settings.OpeningEntryHoldMinutes);
    var tradingSession = MomentumCommandCenterV2.API.BoringOvernight.UsEquitiesSessionCalendar.IsTradingSession(hold.EasternDate);
    return Results.Ok(new
    {
        settings.OpeningEntryHoldMinutes,
        settings.Source,
        settings.UpdatedAtUtc,
        maxOpeningEntryHoldMinutes = MomentumCommandCenterV2.Core.OpeningEntryHold.MaxMinutes,
        rulesVersion = MomentumCommandCenterV2.Core.OpeningEntryHold.RulesVersion,
        generatedAtUtc = now,
        today = new
        {
            easternDate = hold.EasternDate,
            tradingSession,
            regularOpenUtc = hold.RegularOpenUtc,
            releaseUtc = hold.ReleaseUtc,
            active = hold.Active && tradingSession,
            minutesRemaining = tradingSession ? hold.MinutesRemaining : 0
        },
        filePath = store.FilePath
    });
})
.WithName("GetIntradaySettings")
.WithSummary("Get the INTRADAY MOMENTUM opening entry hold")
.WithDescription("OpeningEntryHoldMinutes = minutes after the 09:30 ET open during which EXECUTION READY is withheld (shown as PREPARE TO BUY · OPENING HOLD). 0 = off. Exits are never held. Source is OPERATOR_SETTING (saved from the Dashboard) or APPSETTINGS_DEFAULT (MarketData:Intraday:OpeningEntryHoldMinutes). 'today' uses the MCC US-equities holiday calendar.");

app.MapPut("/api/intraday/settings", async (IntradaySettingsUpdate request, IntradaySettingsStore store, LiveSymbolAssessmentService assessmentService, CancellationToken ct) =>
{
    if (request.OpeningEntryHoldMinutes is not int minutes || !MomentumCommandCenterV2.Core.OpeningEntryHold.IsValidMinutes(minutes))
        return Results.BadRequest(new { error = $"openingEntryHoldMinutes is required and must be 0–{MomentumCommandCenterV2.Core.OpeningEntryHold.MaxMinutes}." });
    var saved = await store.SetOpeningEntryHoldAsync(minutes, DateTimeOffset.UtcNow, ct);
    assessmentService.InvalidateCache();
    return Results.Ok(saved);
})
.WithName("UpdateIntradaySettings")
.WithSummary("Set the INTRADAY MOMENTUM opening entry hold")
.WithDescription("Body: { \"openingEntryHoldMinutes\": 0–120 }. Saved to %LOCALAPPDATA%\\MomentumCommandCenterV2\\intraday-settings.json and applied to the next live assessment (the 10-second assessment cache is cleared). Does not change Boring Overnight.");

app.MapGet("/api/market-data/signal-log", async (string? date, string? symbol, LiveSignalLogStore signalLog, CancellationToken ct) =>
{
    DateOnly day;
    if (string.IsNullOrWhiteSpace(date))
        day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime);
    else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out day))
        return Results.BadRequest(new { error = "date must be yyyy-MM-dd (Eastern trading date)." });
    if (!string.IsNullOrWhiteSpace(symbol) && !IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    var entries = await signalLog.ReadAsync(day, symbol, ct);
    return Results.Ok(new { date = day, symbol = symbol?.Trim().ToUpperInvariant(), count = entries.Count, file = signalLog.FilePath, entries });
})
.WithSummary("Audit log of live intraday signals: one line per state change per symbol (Eastern date)")
.WithDescription("Written by every live assessment the Dashboard requests (Red Zone cards, Main Chart, Position watch). A line is added only when the no-position state (WAIT / PREPARE TO BUY / EXECUTION READY …), the holder state or the evaluation status changes; FIRST_SEEN marks the first observation after MCC starts. Includes price, 5M score and permission, 1M coverage of the last 15 minutes, bar times and the reason. Append-only JSONL in the MCC data folder.");

app.MapGet("/api/market-data/replay", async (
    string? symbol,
    DateTimeOffset? asOfUtc,
    string? providerName,
    string? feed,
    bool? hasPosition,
    int? openingHoldMinutes,
    IMarketBarObservationStore barStore,
    IntradaySettingsStore intradaySettings,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(symbol))
        return Results.BadRequest(new { error = "symbol is required. Example: /api/market-data/replay?symbol=SPY&asOfUtc=2026-10-30T14:35:00Z" });
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (asOfUtc is null)
        return Results.BadRequest(new { error = "asOfUtc is required and must be an ISO-8601 UTC timestamp ending in Z." });
    if (asOfUtc.Value.Offset != TimeSpan.Zero)
        return Results.BadRequest(new { error = "asOfUtc must be an ISO-8601 UTC timestamp ending in Z." });
    try
    {
        var service = new HistoricalDecisionReplayService(barStore);
        var result = await service.ReplayAsync(
            symbol, providerName ?? "Alpaca", feed, asOfUtc.Value, hasPosition ?? false, cancellationToken,
            openingHoldMinutes ?? intradaySettings.Current.OpeningEntryHoldMinutes);
        return Results.Ok(result);
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidDataException ex) { return Results.Problem(ex.Message, statusCode: 500); }
})
.WithSummary("Replay a historical V2 decision from persisted 1m/5m OHLCV")
.WithDescription("Query parameters: symbol and asOfUtc (UTC timestamp ending in Z) are required; providerName (default Alpaca), feed, and hasPosition (default false) and openingHoldMinutes (0–120; default = the operator's current Intraday opening hold) are optional. Missing required query parameters return HTTP 400. Uses only stored completed bars at or before asOfUtc and the current V2SignalEngine/default configuration plus the opening hold. It does not fetch missing bars, infer historical broker positions, or submit orders.");

app.MapGet("/api/market-data/yahoo-extended-hours", async (
    string symbol,
    YahooFinanceQuoteClient yahoo,
    CancellationToken cancellationToken) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    try
    {
        var quote = await yahoo.GetQuoteAsync(symbol, cancellationToken);
        return quote is null ? Results.NotFound(new { symbol = symbol.ToUpperInvariant(), error = "Yahoo Finance returned no quote metadata." }) : Results.Ok(quote);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
    { return Results.Problem($"Yahoo Finance reference lookup failed: {ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithSummary("Retrieve Yahoo Finance regular/after-hours reference prices")
.WithDescription("Secondary reference only. Yahoo after-hours metadata may be delayed and is not NBBO or an executable quote.");

app.MapGet("/api/market-data/latest-trade", async (
    string symbol,
    AlpacaMarketDataAdapter alpaca,
    CancellationToken cancellationToken) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    try
    {
        var trade = await alpaca.GetLatestTradeAsync(symbol, cancellationToken);
        return Results.Ok(new
        {
            symbol = symbol.ToUpperInvariant(),
            provider = "Alpaca",
            feed = alpaca.ConfiguredFeed,
            retrievedAtUtc = DateTimeOffset.UtcNow,
            trade,
            coverage = alpaca.ConfiguredFeed.Equals("sip", StringComparison.OrdinalIgnoreCase) ? "SIP" : "IEX_PARTIAL",
            note = "Latest provider trade, not a consolidated NBBO quote. Feed coverage and trade timestamp must be checked before treating it as current."
        });
    }
    catch (ProviderNotConfiguredException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
    { return Results.Problem($"Latest-trade lookup failed: {ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithSummary("Retrieve Alpaca's latest trade for a symbol")
.WithDescription("Returns the latest trade on the configured Alpaca feed with its source timestamp. IEX is partial coverage; this is not NBBO or a guaranteed executable price.");

app.MapGet("/api/market-data/instrument", async (
    string symbol,
    AlpacaMarketDataAdapter alpaca,
    CancellationToken cancellationToken) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    try
    {
        var instrument = await alpaca.GetInstrumentMetadataAsync(symbol, cancellationToken);
        return instrument is null ? Results.NotFound(new { symbol = symbol.ToUpperInvariant(), error = "Instrument metadata not found." }) : Results.Ok(instrument);
    }
    catch (ProviderNotConfiguredException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
    { return Results.Problem($"Instrument metadata lookup failed: {ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithSummary("Retrieve instrument display name and asset metadata")
.WithDescription("Uses Alpaca Trading API asset metadata; supports live and paper credentials. Metadata failure does not block chart rendering.");

app.MapGet("/api/market-data/bars", async (
    string symbol,
    string timeframe,
    DateTimeOffset from,
    DateTimeOffset to,
    string? providerName,
    IEnumerable<IMarketDataProvider> providers,
    IMarketBarObservationStore barStore,
    CancellationToken cancellationToken) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (!TryGetTimeframe(timeframe, out var span)) return Results.BadRequest(new { error = "Timeframe must be 1m or 5m." });
    if (from >= to || to - from > TimeSpan.FromDays(31)) return Results.BadRequest(new { error = "Require from < to and a window of 31 days or less." });
    var selected = providers.FirstOrDefault(p => string.Equals(p.ProviderName, providerName ?? "Alpaca", StringComparison.OrdinalIgnoreCase));
    if (selected is null) return Results.BadRequest(new { error = "Unknown provider. Use Alpaca or Massive." });
    try
    {
        var bars = (await selected.GetBarsAsync(symbol.ToUpperInvariant(), span, from, to, cancellationToken))
            .OrderBy(b => b.Timestamp).ToArray();
        var persisted = await barStore.AppendAsync(bars, cancellationToken);
        var gaps = FindGaps(bars, span);
        return Results.Ok(new
        {
            symbol = symbol.ToUpperInvariant(), timeframe = timeframe.ToLowerInvariant(),
            provider = selected.ProviderName, feed = bars.FirstOrDefault()?.Feed,
            requestedFromUtc = from, requestedToUtc = to, retrievedAtUtc = DateTimeOffset.UtcNow,
            barCount = bars.Length, newlyPersistedObservationCount = persisted,
            firstSourceTimestampUtc = bars.FirstOrDefault()?.Timestamp,
            latestSourceTimestampUtc = bars.LastOrDefault()?.Timestamp,
            gapCount = gaps.Count, sampleGapStartsUtc = gaps.Take(25).ToArray(),
            sessionNote = "Provider timestamps are preserved in UTC. Historical bars may include extended-hours trades; confirm feed entitlement and requested window. Gaps are not automatically treated as zero activity.",
            bars
        });
    }
    catch (ProviderNotConfiguredException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
    { return Results.Problem($"{ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithSummary("Retrieve and persist historical 1m/5m bars from one provider")
.WithDescription("UTC-only example: symbol=TTE, timeframe=1m, from=2026-10-26T13:30:00Z, to=2026-10-26T20:00:00Z, providerName=Alpaca. On 2026-10-26, this is 06:30–13:00 Arizona time (America/Phoenix). Use ISO-8601 UTC timestamps ending in Z for from/to. Returns source timestamps, feed, gaps, raw normalized bars, and newly persisted observation count. Supports up to 31 days per request.");

app.MapGet("/api/morning-brief", async (IEnumerable<IMarketDataProvider> providers, IMarketBarObservationStore barStore, IScannerDiscoveryEventStore discoveryStore, AlpacaScannerDiscoveryHostedService discoveryWorker, AlpacaNewsClient newsClient, IMemoryCache cache, MorningBriefSnapshotStore snapshotStore, ILogger<MorningBriefSnapshotStore> logger, CancellationToken cancellationToken) =>
{
    if (cache.TryGetValue("mcc:morning-brief:v1", out object? cachedReport) && cachedReport is not null)
        return Results.Json(cachedReport);
    var configured = providers.Where(p => p.IsConfigured).ToArray();
    var benchmarkSymbols = new[] { "SPY", "QQQ", "IWM", "XLB", "XLC", "XLE", "XLF", "XLI", "XLK", "XLP", "XLRE", "XLU", "XLV", "XLY" };
    var benchmarkRows = new List<object>();
    foreach (var symbol in benchmarkSymbols)
    {
        var observations = new List<object>();
        foreach (var provider in configured)
        {
            try
            {
                var end = DateTimeOffset.UtcNow;
                var bars = (await provider.GetBarsAsync(symbol, TimeSpan.FromMinutes(5), end.AddHours(-8), end, cancellationToken))
                    .OrderBy(b => b.Timestamp).ToArray();
                var persistedObservationCount = await barStore.AppendAsync(bars, cancellationToken);
                observations.Add(new
                {
                    provider = provider.ProviderName,
                    status = bars.Length == 0 ? "DATA?" : "OBSERVATION_ONLY",
                    barCount = bars.Length,
                    persistedObservationCount,
                    latest = bars.LastOrDefault(),
                    changeFromFirstPercent = bars.Length > 1 && bars[0].Close != 0
                        ? Math.Round((bars[^1].Close / bars[0].Close - 1) * 100, 3)
                        : (double?)null
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
            {
                observations.Add(new { provider = provider.ProviderName, status = "UNKNOWN", error = ex.Message });
            }
        }
        benchmarkRows.Add(new { symbol, observations });
    }

    var recentDiscoveries = (await discoveryStore.ReadAllAsync(cancellationToken))
        .Where(x => x.ReceivedAt >= DateTimeOffset.UtcNow.AddHours(-24))
        .OrderByDescending(x => x.ReceivedAt)
        .Take(100)
        .ToArray();
    IReadOnlyList<AlpacaNewsItem> newsItems;
    string newsStatus;
    try
    {
        newsItems = await newsClient.GetLatestAsync(50, cancellationToken);
        newsStatus = newsItems.Count == 0 ? "NO_HEADLINES_RETURNED" : "OBSERVED — UNCLASSIFIED HEADLINES";
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException or ProviderNotConfiguredException)
    {
        newsItems = Array.Empty<AlpacaNewsItem>();
        newsStatus = "UNKNOWN — " + ex.GetType().Name + ": " + ex.Message;
    }
    var discoveryHealth = discoveryWorker.Health;
    var moversSummary = new
    {
        status = discoveryHealth.LastSuccessAt is null
            ? (discoveryHealth.Status == ScannerCollectorHealthStatus.Degraded ? "SOURCE_DEGRADED" : "DATA? — NO SUCCESSFUL POLL")
            : "OBSERVED — TOP MOVERS ONLY",
        source = "Alpaca SIP stock movers",
        collectorHealth = discoveryHealth,
        recentDiscoveryCount = recentDiscoveries.Length,
        discoveries = recentDiscoveries,
        note = "Top 50 gainers and losers only; not complete-market breadth or a full symbol universe. Verify SIP entitlement and source timestamp freshness."
    };

    var report = new
    {
        generatedAtUtc = DateTimeOffset.UtcNow,
        displayTimezone = "America/Phoenix",
        status = configured.Length == 0 ? "DATA? — NO PROVIDER CONFIGURED" : "PARTIAL — MARKET SNAPSHOT ONLY",
        marketLandscape = benchmarkRows,
        sectorFlow = new { status = "SECTOR ETF PROXIES INCLUDED IN MARKET LANDSCAPE", proxySymbols = new[] { "XLB", "XLC", "XLE", "XLF", "XLI", "XLK", "XLP", "XLRE", "XLU", "XLV", "XLY" }, note = "Read matching symbols in marketLandscape. ETF proxy performance is not constituent-level breadth or industry money flow." },
        movers = moversSummary,
        newsHeadlines = new { status = newsStatus, source = "Alpaca News API", items = newsItems, classification = "UNCLASSIFIED SOURCE HEADLINES" },
        catalysts = new { status = "DATA NOT FOUND IN SOURCES", reason = "No news / catalyst provider is configured." },
        historicalExpectations = new { status = "INSUFFICIENT HISTORY", reason = "No validated out-of-sample outcome dataset is wired into this API." },
        redZone = new { status = "NOT CALCULATED", reason = "No validated discovery, 5M authority, and 1M execution pipeline is connected." },
        overnight = new { status = "NOT CALCULATED", reason = "Boring Overnight scoring and persistence are not wired to live market data." },
        warnings = new[]
        {
            "This brief reports observed bars only; it does not generate buy/sell signals.",
            "No market regime, sector leadership, catalyst, or probability is inferred from missing inputs.",
            "Data freshness, feed entitlements, extended-hours coverage, and bar parity must be validated before trading reliance."
        }
    };
    var response = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(report))!;
    try
    {
        var snapshot = await snapshotStore.AppendAsync(JsonSerializer.SerializeToElement(report), "morning-brief-v1", cancellationToken);
        response["snapshotPersistenceStatus"] = JsonSerializer.SerializeToElement("PERSISTED");
        response["snapshotId"] = JsonSerializer.SerializeToElement(snapshot.SnapshotId);
        response["snapshotVersion"] = JsonSerializer.SerializeToElement(snapshot.ReportVersion);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        logger.LogError(ex, "Morning Brief was generated but its immutable snapshot could not be persisted.");
        response["snapshotPersistenceStatus"] = JsonSerializer.SerializeToElement("FAILED");
        response["snapshotId"] = JsonSerializer.SerializeToElement<string?>(null);
    }
    cache.Set("mcc:morning-brief:v1", response, TimeSpan.FromSeconds(60));
    return Results.Json(response);
})
.WithSummary("Get the partial market Morning Brief")
.WithDescription("No parameters. Example status: PARTIAL — MARKET SNAPSHOT ONLY; missing sector flow, movers, catalysts, and scoring remain DATA? until providers are wired.");

app.MapGet("/api/morning-brief/history", async (
    int? limit,
    MorningBriefSnapshotStore store,
    CancellationToken cancellationToken) =>
{
    try
    {
        var snapshots = await store.GetLatestAsync(limit ?? 20, cancellationToken);
        return Results.Ok(new
        {
            count = snapshots.Count,
            snapshots,
            note = "Immutable generated report snapshots, newest first. Report content hashes identify exact payloads. A snapshot preserves the report's DATA?, PARTIAL, and unknown states; it does not imply source validation."
        });
    }
    catch (ArgumentOutOfRangeException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
})
.WithName("GetMorningBriefHistory")
.WithSummary("Read immutable versioned Morning Brief snapshots")
.WithDescription("Optional limit: 1–200 (default 20). Each record includes snapshotId, generatedAtUtc, recordedAtUtc, reportVersion, SHA-256 content hash, and the complete report payload. The store path is configured with MCC_MORNING_BRIEF_SNAPSHOT_PATH or defaults to the local application-data directory.");

app.MapPost("/api/boring-overnight/snapshots", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotInput input,
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotStore store,
    MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore exclusionStore,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(input.Symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (input.EvaluationRequest is null)
        return Results.BadRequest(new { error = "evaluationRequest is required." });
    var exclusions = await exclusionStore.GetAsync(ct);
    var excluded = exclusions.Any(x => x.Symbol.Equals(input.Symbol, StringComparison.OrdinalIgnoreCase));
    var snapshotInput = input with
    {
        EvaluationRequest = input.EvaluationRequest with { Excluded = excluded }
    };
    try
    {
        var snapshot = await store.AppendAsync(snapshotInput, ct);
        var evaluation = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluator.Evaluate(
            snapshot.EvaluationRequest);
        return Results.Created($"/api/boring-overnight/snapshots?symbol={snapshot.Symbol}&limit=1",
            new { snapshot, evaluation, note = "Persisted caller-supplied evidence; provenance is recorded but not independently verified. Missing required evidence remains DATA?." });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("RecordBoringOvernightSnapshot")
.WithSummary("Append and evaluate a timestamped Boring Overnight candidate snapshot")
.WithDescription("All DateTimeOffset fields in the JSON body (asOfUtc and fieldSourceTimestampsUtc values) must be ISO-8601 UTC timestamps ending in Z; example: 2026-10-29T16:47:00Z. For October 29, 2026, that example is 09:47 Arizona time. Persists source/provider/feed, as-of timestamp, per-field source timestamps, calculation version, and explicit evaluation inputs. Caller-supplied data is not independently verified; this endpoint does not clear catalysts or submit orders.")
.ProducesProblem(400);

app.MapGet("/api/boring-overnight/snapshots", async (
    string? symbol,
    int? limit,
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotStore store,
    CancellationToken ct) =>
{
    try
    {
        var snapshots = await store.GetLatestAsync(symbol, limit ?? 50, ct);
        return Results.Ok(new
        {
            count = snapshots.Count,
            snapshots,
            evaluations = snapshots.Select(snapshot => new
            {
                snapshotId = snapshot.SnapshotId,
                symbol = snapshot.Symbol,
                asOfUtc = snapshot.AsOfUtc,
                evaluation = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluator.Evaluate(snapshot.EvaluationRequest)
            }).ToArray(),
            note = "Append-only input snapshots plus fresh deterministic evaluations under the current rules. Source timestamps and provenance are caller-supplied and are not independently verified."
        });
    }
    catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("GetBoringOvernightSnapshots")
.WithSummary("Read recent persisted Boring Overnight candidate snapshots")
.WithDescription("Optional query parameters: symbol and limit (1–500). Returned asOfUtc, RecordedAtUtc, and field source timestamps are UTC. A count of zero means no records were found at the store path used by this running API instance. Returns persisted snapshots ordered by as-of time, newest first.");

app.MapPost("/api/boring-overnight/capture-history", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCaptureHistoryRequest request,
    IEnumerable<IMarketDataProvider> providers,
    IMarketBarObservationStore barStore,
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotStore snapshotStore,
    MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore exclusionStore,
    AlpacaDailyMarketDataClient dailyClient,
    AlpacaCatalystAssessmentClient catalystClient,
    LiveSymbolAssessmentService liveAssessmentService,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (request.RequiredWindow != 20)
        return Results.BadRequest(new { error = "This capture action is defined for exactly 20 Overnight pairs." });

    var provider = providers.FirstOrDefault(p =>
        string.Equals(p.ProviderName, request.ProviderName, StringComparison.OrdinalIgnoreCase));
    if (provider is null)
        return Results.BadRequest(new { error = "Unknown provider. Use Alpaca or Massive." });
    if (!provider.IsConfigured)
        return Results.Problem($"Provider {provider.ProviderName} is not configured.", statusCode: 503);

    try
    {
        var captureStartedAtUtc = DateTimeOffset.UtcNow;
        var historyWindow = MomentumCommandCenterV2.API.BoringOvernight.UsEquitiesSessionCalendar
            .BuildCurrentHistoryWindow(captureStartedAtUtc, request.RequiredWindow);
        var boundaries = historyWindow.HistoricalBoundaries;
        var currentIntervalBoundary = historyWindow.CurrentIntervalBoundary;
        var captureBoundaries = boundaries.Concat(new[] { currentIntervalBoundary }).ToArray();
        var fromUtc = boundaries[0].PreviousCloseBarTimestampUtc;
        // Operator decision 2026-11-14: the 20-pair close/open history uses delayed historical SIP 1m bars when the
        // running feed is not SIP and AllowDelayedHistoricalSipMinutes is on. IEX often has no trade in the exact
        // 15:59 / 09:30 minute, which left the history incomplete (RTO 14/20, CRBG 13/20). Live 1m/5m technical
        // inputs stay on the configured (IEX) feed. In SIP mode every request ends >= 16 min before now, and the
        // current interval is judged as of now - 16 min so a not-yet-available open bar is PENDING, not MISSING.
        var historyAlpaca = provider as AlpacaMarketDataAdapter;
        var feedPlan = historyAlpaca is null
            ? MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryFeedPolicy.Resolve("", false, captureStartedAtUtc)
            : MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryFeedPolicy.Resolve(
                historyAlpaca.ConfiguredFeed, historyAlpaca.DelayedHistoricalSipMinutesAllowed, captureStartedAtUtc);
        var useDelayedSip = feedPlan.UseDelayedSip;
        var historyAsOfUtc = feedPlan.HistoryAsOfUtc;
        // Never request future bars: before the current 09:30 endpoint, the interval remains PENDING.
        var toUtc = captureBoundaries.Max(x => x.NextOpenBarTimestampUtc).AddMinutes(1);
        if (toUtc > captureStartedAtUtc.AddMinutes(1))
            toUtc = captureStartedAtUtc.AddMinutes(1);
        if (toUtc > feedPlan.MaxRequestEndUtc)
            toUtc = feedPlan.MaxRequestEndUtc;
        var fetched = new List<MarketBar>();
        var cursor = fromUtc;
        while (cursor < toUtc)
        {
            var chunkEnd = cursor.AddDays(30) < toUtc ? cursor.AddDays(30) : toUtc;
            var chunk = useDelayedSip
                ? await historyAlpaca!.GetDelayedSipBarsAsync(
                    request.Symbol.Trim().ToUpperInvariant(), TimeSpan.FromMinutes(1), cursor, chunkEnd, captureStartedAtUtc, ct)
                : await provider.GetBarsAsync(
                    request.Symbol.Trim().ToUpperInvariant(), TimeSpan.FromMinutes(1), cursor, chunkEnd, ct);
            fetched.AddRange(chunk);
            cursor = chunkEnd;
        }
        var fetchedBars = fetched.GroupBy(x => x.Timestamp).Select(g => g.First())
            .OrderBy(x => x.Timestamp).ToArray();
        var persistedCount = await barStore.AppendAsync(fetchedBars, ct);
        var distinctFeeds = fetchedBars.Select(x => x.Feed ?? string.Empty)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (distinctFeeds.Length > 1)
            return Results.Problem("Provider returned multiple feeds in one capture. The capture was persisted but no mixed-feed calculation was performed.", statusCode: 422);
        var actualFeed = distinctFeeds.Length == 0 || string.IsNullOrWhiteSpace(distinctFeeds[0]) ? null : distinctFeeds[0];

        // Prefer one JSONL scan for the complete history window. The store caps a query at
        // 10,000 observations; if this symbol/feed has a denser extended-hours history, fall
        // back to exact per-pair reads so older requested boundaries cannot be truncated.
        // Filter by feed in the store (before the 10,000-row cap) when the history feed is known.
        var historyFeedFilter = feedPlan.HistoryFeed ?? actualFeed;
        var observations = (await barStore.GetLatestAsync(
            request.Symbol, provider.ProviderName, fromUtc, toUtc, 10000, ct, "1m", historyFeedFilter)).ToList();
        if (observations.Count >= 10000)
        {
            observations.Clear();
            foreach (var boundary in captureBoundaries)
            {
                var pairObservations = await barStore.GetLatestAsync(
                    request.Symbol, provider.ProviderName,
                    boundary.PreviousCloseBarTimestampUtc, boundary.NextOpenBarTimestampUtc,
                    10000, ct, "1m", historyFeedFilter);
                observations.AddRange(pairObservations);
            }
        }
        // If the provider returned no bars on this refresh, retain feed provenance only when
        // the persisted boundary observations identify exactly one unambiguous feed.
        var storedFeeds = observations.Select(x => x.Bar.Feed ?? string.Empty)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (actualFeed is null && storedFeeds.Length > 1)
            return Results.Problem("No provider bars were returned and persisted boundary observations span multiple feeds. Select/refresh a single feed; no mixed-feed calculation was performed.", statusCode: 422);
        if (actualFeed is null && storedFeeds.Length == 1 && !string.IsNullOrWhiteSpace(storedFeeds[0]))
            actualFeed = storedFeeds[0];
        if (useDelayedSip && actualFeed is null)
            actualFeed = "sip";

        var history = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryCalculator.Calculate(
            request.Symbol, provider.ProviderName, actualFeed, observations, boundaries, request.RequiredWindow);

        // Operator decision 2026-11-17: when a 09:30 SIP minute bar does not exist (no trade in that minute; HIG
        // 2026-10-21), use the unadjusted SIP Daily bar's open for that session. Only for SIP history, only with
        // unadjusted Daily bars on SIP (the 1m bars are unadjusted), and only after the Daily close of the previous
        // session matches the 15:59 minute close (see the calculator). A Daily refusal or IEX fallback leaves it missing.
        string? dailyOpenFallbackStatus = null;
        if (history.Missing.Any(m => m.ReasonCode == "NEXT_SESSION_OPEN_MISSING")
            && string.Equals(actualFeed, "sip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var rawDaily = await dailyClient.GetDailyHistoryAsync(request.Symbol.Trim().ToUpperInvariant(), captureStartedAtUtc, 60, "raw", ct);
                if (rawDaily.Feed.Equals("sip", StringComparison.OrdinalIgnoreCase))
                {
                    history = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryCalculator.Calculate(
                        request.Symbol, provider.ProviderName, actualFeed, observations, boundaries, request.RequiredWindow,
                        rawDaily.Sessions.ToDictionary(x => x.SessionDate));
                    dailyOpenFallbackStatus = "DAILY_OPEN_FALLBACK_APPLIED_WHERE_BASIS_MATCHED";
                }
                else dailyOpenFallbackStatus = "DAILY_OPEN_FALLBACK_REFUSED: Daily bars were not SIP (" + rawDaily.RequestStatus + ")";
            }
            catch (Exception ex) when (ex is HttpRequestException or ProviderNotConfiguredException or ArgumentException or System.Text.Json.JsonException)
            {
                dailyOpenFallbackStatus = "DAILY_OPEN_FALLBACK_UNAVAILABLE: " + ex.Message;
            }
        }

        // Persist an auditable input snapshot on every explicit 20-session capture.
        // History comes from exact persisted 1m pairs; Daily and catalyst evidence are
        // independently fetched and fail closed. IEX Daily fields remain diagnostic only.
        var exclusions = await exclusionStore.GetAsync(ct);
        var excluded = exclusions.Any(x => x.Symbol.Equals(request.Symbol, StringComparison.OrdinalIgnoreCase));
        var captureInputs = new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluationRequest(
            request.Symbol.Trim().ToUpperInvariant(), null, null, null, null,
            null, null, null, null, null, excluded, "UNKNOWN",
            null, null, null, null, null, null, null);
        captureInputs = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryEvaluationService
            .ApplyHistory(captureInputs, history) with { Excluded = excluded, CatalystStatus = "UNKNOWN" };

        DailyMarketMetrics? dailyMetrics = null;
        string? dailyError = null;
        try
        {
            dailyMetrics = await dailyClient.GetMetricsAsync(request.Symbol, DateTimeOffset.UtcNow, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            dailyError = $"{ex.GetType().Name}: {ex.Message}";
        }

        CatalystAssessment? catalystAssessment = null;
        string? catalystError = null;
        try
        {
            catalystAssessment = await catalystClient.AssessAsync(request.Symbol, DateTimeOffset.UtcNow, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            catalystError = $"{ex.GetType().Name}: {ex.Message}";
        }

        // Retrieve the same source-qualified 1m/5m technical assessment used by Main Chart.
        // Missing/stale observations remain null; no screenshot/manual values are inferred.
        JsonElement? technicalAssessment = null;
        string? technicalAssessmentError = null;
        try
        {
            technicalAssessment = JsonSerializer.SerializeToElement(
                await liveAssessmentService.GetAsync(request.Symbol, provider.ProviderName, ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or ArgumentException)
        {
            technicalAssessmentError = $"{ex.GetType().Name}: {ex.Message}";
        }

        // Fail-closed technical/Daily mapping lives in BoringOvernightCaptureInputMapper (unit-tested).
        // Technical inputs must all come from one declared feed: the history feed normally, or the live configured
        // feed when the history uses delayed SIP (live/intraday decisions stay on IEX by rule).
        var technicalExpectedFeed = feedPlan.TechnicalFeed ?? actualFeed;
        var technical = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCaptureInputMapper
            .MapTechnicalInputs(technicalAssessment, provider.ProviderName, technicalExpectedFeed, technicalAssessmentError);
        var oneMinuteFresh = technical.OneMinuteFresh;
        var fiveMinuteFresh = technical.FiveMinuteFresh;
        var oneMinuteTimestamp = technical.OneMinuteSourceTimestampUtc;
        var fiveMinuteTimestamp = technical.FiveMinuteSourceTimestampUtc;
        var dailyTechnicals = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCaptureInputMapper
            .CalculateDailyTechnicals(dailyMetrics);
        var dailyRangePct = dailyTechnicals.DailyRangePct;
        var atrPct = dailyTechnicals.AtrPct;
        var dailyTechnicalTimestamp = dailyTechnicals.SourceTimestampUtc;

        var intradayFresh = oneMinuteFresh == true && fiveMinuteFresh == true;
        var (currentOvernightPct, currentOvernightTimestamp) = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCaptureInputMapper
            .LatestCompletedOvernightPct(history.Returns, boundaries[^1]);
        captureInputs = captureInputs with
        {
            CurrentOvernightPct = currentOvernightPct is null ? null : (double)currentOvernightPct.Value,
            Price = dailyMetrics?.Price,
            Sma20 = dailyMetrics?.Sma20,
            AverageDailyVolume20 = dailyMetrics?.AverageDailyVolume20,
            DataFresh = dailyMetrics is null || oneMinuteFresh is null || fiveMinuteFresh is null
                ? null
                : dailyMetrics.DataFresh && intradayFresh,
            // Daily-only freshness for the READY late window (after the close intraday bars stop updating).
            DailyDataFresh = dailyMetrics?.DataFresh,
            CatalystStatus = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryEvaluationService.ResolveCatalystStatus(
                catalystAssessment?.Status, catalystAssessment?.ArticleCount, catalystAssessment?.CoverageComplete),
            FiveMinutePermission = technical.FiveMinutePermission,
            FiveMinuteStructure = technical.FiveMinuteStructure,
            OneMinuteState = technical.OneMinuteState,
            ExtensionAtr = technical.ExtensionAtr,
            CurrentVolumeVsAverage = technical.CurrentVolumeVsAverage,
            DailyRangePct = dailyRangePct,
            AtrPct = atrPct
        };
        var captureSourceTimestamps = new Dictionary<string, DateTimeOffset>
        {
            ["overnightHistoryCalculatedAtUtc"] = history.CalculatedAtUtc
        };
        if (currentOvernightTimestamp.HasValue) captureSourceTimestamps["currentOvernightPct"] = currentOvernightTimestamp.Value;
        if (oneMinuteTimestamp.HasValue) captureSourceTimestamps["oneMinuteTechnicalInputs"] = oneMinuteTimestamp.Value;
        if (fiveMinuteTimestamp.HasValue) captureSourceTimestamps["fiveMinuteTechnicalInputs"] = fiveMinuteTimestamp.Value;
        if (dailyTechnicalTimestamp.HasValue)
        {
            captureSourceTimestamps["dailyRangePct"] = dailyTechnicalTimestamp.Value;
            captureSourceTimestamps["atrPct"] = dailyTechnicalTimestamp.Value;
        }
        if (dailyMetrics?.LatestCompletedSessionTimestampUtc is { } dailyTimestamp)
        {
            captureSourceTimestamps["price"] = dailyTimestamp;
            captureSourceTimestamps["sma20"] = dailyTimestamp;
            captureSourceTimestamps["averageDailyVolume20"] = dailyTimestamp;
        }
        if (oneMinuteTimestamp.HasValue) captureSourceTimestamps["extensionAtr"] = oneMinuteTimestamp.Value;
        if (fiveMinuteTimestamp.HasValue) captureSourceTimestamps["fiveMinutePermission"] = fiveMinuteTimestamp.Value;
        if (fiveMinuteTimestamp.HasValue) captureSourceTimestamps["fiveMinuteStructure"] = fiveMinuteTimestamp.Value;
        if (fiveMinuteTimestamp.HasValue) captureSourceTimestamps["currentVolumeVsAverage"] = fiveMinuteTimestamp.Value;
        if (oneMinuteTimestamp.HasValue) captureSourceTimestamps["oneMinuteState"] = oneMinuteTimestamp.Value;
        if (catalystAssessment is not null)
            captureSourceTimestamps["catalystAssessmentRetrievedAt"] = catalystAssessment.RetrievedAtUtc;

        var snapshot = await snapshotStore.AppendAsync(
            new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotInput(
                request.Symbol, DateTimeOffset.UtcNow,
                useDelayedSip
                    ? provider.ProviderName + " delayed historical SIP 1m close/open history + live " + historyAlpaca!.ConfiguredFeed + " 1m/5m technical assessment"
                    : provider.ProviderName + " 1m history + live 1m/5m technical assessment",
                provider.ProviderName, actualFeed, MomentumCommandCenterV2.API.BoringOvernight.UsEquitiesSessionCalendar.Version,
                captureSourceTimestamps, captureInputs,
                new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryAudit(
                    history.RequiredWindow, history.RequestedPairCount, history.ValidPairCount,
                    history.MissingPairCount, history.AllPairsComplete, history.EnoughHistory,
                    history.AllPairsComplete && history.EnoughHistory ? "COMPLETE" : "INCOMPLETE"),
                ToDailyEvidence(dailyMetrics),
                ToCatalystEvidence(catalystAssessment)),
            ct);
        var evaluation = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluator.Evaluate(snapshot.EvaluationRequest);

        var currentCloseBar = observations.Select(x => x.Bar)
            .FirstOrDefault(x => x.Timestamp == currentIntervalBoundary.PreviousCloseBarTimestampUtc);
        var currentOpenBar = observations.Select(x => x.Bar)
            .FirstOrDefault(x => x.Timestamp == currentIntervalBoundary.NextOpenBarTimestampUtc);
        var currentIntervalResult = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCaptureInputMapper
            .ClassifyCurrentInterval(currentIntervalBoundary, currentCloseBar, currentOpenBar,
                useDelayedSip ? historyAsOfUtc : DateTimeOffset.UtcNow);
        var currentInterval = new
        {
            state = currentIntervalResult.State,
            previousSessionDate = currentIntervalBoundary.PreviousSessionDate,
            nextSessionDate = currentIntervalBoundary.NextSessionDate,
            previousCloseBarTimestampUtc = currentIntervalBoundary.PreviousCloseBarTimestampUtc,
            nextOpenBarTimestampUtc = currentIntervalBoundary.NextOpenBarTimestampUtc,
            expectedEndpointAvailableAtUtc = currentIntervalResult.EndpointAvailableAtUtc,
            previousClose = currentIntervalResult.PreviousClose,
            nextOpen = currentIntervalResult.NextOpen,
            returnPct = currentIntervalResult.ReturnPct,
            referenceKind = "ONE_MINUTE_BAR_OPEN_PROXY",
            officialOpeningAuctionVerified = false
        };

        var providerBoundaryBars = fetchedBars.Where(x =>
            actualFeed is null || string.Equals(x.Feed, actualFeed, StringComparison.OrdinalIgnoreCase)).ToArray();
        var storedBoundaryBars = observations.Where(x =>
            actualFeed is null || string.Equals(x.Bar.Feed, actualFeed, StringComparison.OrdinalIgnoreCase)).ToArray();
        var boundaryAuditAtUtc = useDelayedSip ? DateTimeOffset.UtcNow - AlpacaDailyMarketDataClient.SipDelay : DateTimeOffset.UtcNow;
        object BuildBoundaryCoverage(string boundaryType, DateTimeOffset expectedTimestampUtc)
        {
            var providerExact = providerBoundaryBars.Any(x => x.Timestamp == expectedTimestampUtc);
            var storeExact = storedBoundaryBars.Any(x => x.Bar.Timestamp == expectedTimestampUtc);
            var nearest = providerBoundaryBars
                .OrderBy(x => Math.Abs((x.Timestamp - expectedTimestampUtc).TotalSeconds))
                .FirstOrDefault();
            var nearestOffset = nearest is null
                ? (double?)null
                : Math.Round((nearest.Timestamp - expectedTimestampUtc).TotalMinutes, 2);
            var endpointAvailableAtUtc = expectedTimestampUtc.AddMinutes(1);
            var status = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightBoundaryAuditPolicy.GetStatus(
                providerExact, storeExact, endpointAvailableAtUtc, boundaryAuditAtUtc);
            return new
            {
                boundaryType,
                expectedTimestampUtc,
                endpointAvailableAtUtc,
                auditedAtUtc = boundaryAuditAtUtc,
                providerReturnedExactBar = providerExact,
                storeHasExactBar = storeExact,
                nearestProviderBarTimestampUtc = nearest?.Timestamp,
                nearestProviderBarOffsetMinutes = nearestOffset,
                providerBarsWithinFiveMinutes = providerBoundaryBars.Count(x =>
                    Math.Abs((x.Timestamp - expectedTimestampUtc).TotalMinutes) <= 5),
                status
            };
        }
        var boundaryCoverageAudit = captureBoundaries.SelectMany(boundary => new[]
        {
            BuildBoundaryCoverage("PREVIOUS_SESSION_CLOSE", boundary.PreviousCloseBarTimestampUtc),
            BuildBoundaryCoverage("NEXT_SESSION_OPEN", boundary.NextOpenBarTimestampUtc)
        }).ToArray();

        return Results.Ok(new
        {
            symbol = request.Symbol.Trim().ToUpperInvariant(),
            provider = provider.ProviderName,
            feed = actualFeed,
            historyFeedMode = feedPlan.Mode,
            dailyOpenFallbackStatus,
            historyAsOfUtc,
            technicalFeed = technicalExpectedFeed,
            timeframe = "1m",
            calendarVersion = MomentumCommandCenterV2.API.BoringOvernight.UsEquitiesSessionCalendar.Version,
            requestedFromUtc = fromUtc,
            requestedToUtc = toUtc,
            retrievedAtUtc = DateTimeOffset.UtcNow,
            fetchedBarCount = fetchedBars.Length,
            newlyPersistedObservationCount = persistedCount,
            boundaryCoverageAudit,
            history,
            currentInterval,
            dailyMetrics,
            dailyError,
            technicalAssessment = new
            {
                provider = technical.AssessmentProvider ?? provider.ProviderName,
                feed = technical.OneMinuteFeed,
                fiveMinuteFeed = technical.FiveMinuteFeed,
                configuredFeed = technical.ConfiguredFeed,
                feedMatchesCapture = technical.FeedMatchesCapture,
                intradayBarsUsable = technical.IntradayBarsUsable,
                v2DecisionUsable = technical.V2DecisionUsable,
                sourceTransport = technical.SourceTransport,
                evaluationStatus = technical.EvaluationStatus,
                fiveMinutePermission = technical.FiveMinutePermission,
                fiveMinuteStructure = technical.FiveMinuteStructure,
                oneMinuteState = technical.OneMinuteState,
                extensionAtr = technical.ExtensionAtr,
                currentVolumeVsAverage = technical.CurrentVolumeVsAverage,
                oneMinuteSourceTimestampUtc = oneMinuteTimestamp,
                fiveMinuteSourceTimestampUtc = fiveMinuteTimestamp,
                oneMinuteFresh,
                fiveMinuteFresh,
                oneMinuteAgeSeconds = technical.OneMinuteAgeSeconds,
                fiveMinuteAgeSeconds = technical.FiveMinuteAgeSeconds,
                oneMinuteFreshnessLimitSeconds = technical.OneMinuteFreshnessLimitSeconds,
                fiveMinuteFreshnessLimitSeconds = technical.FiveMinuteFreshnessLimitSeconds,
                error = technical.Error,
                dailyRangePct = new { value = dailyRangePct, sourceTimestampUtc = dailyTechnicalTimestamp, basis = "latest completed SIP Daily session high-low divided by close" },
                atrPct = new { value = atrPct, sourceTimestampUtc = dailyTechnicalTimestamp, basis = "14 completed-session simple mean true range divided by latest completed close" }
            },
            catalystAssessment,
            catalystError,
            snapshot,
            evaluation,
            overnightIntervalDefinition = "Previous regular-session close through next regular-session 09:30 ET one-minute bar Open. The net endpoint return spans Day 1 after-hours and Day 2 premarket; this is not a path/extrema calculation.",
            openingReferenceKind = "ONE_MINUTE_BAR_OPEN_PROXY",
            officialOpeningAuctionVerified = false,
            note = "Fetched and persisted 1m provider bars, calculated 20 previous-RTH-close to next-RTH-open pairs, and appended an auditable evaluator-input snapshot. Historical fields are populated only when all exact 09:30 ET one-minute bar pairs exist. The 09:30 bar Open is explicitly a proxy and is not verified as the official opening-auction print. Daily qualification fields require complete 20-session SIP data; IEX values are diagnostic only. Catalyst risk phrases map to RISK; all other news statuses remain UNKNOWN and cannot clear a candidate. No candidate is qualified and no order is submitted."
        });
    }
    catch (ProviderNotConfiguredException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException or TimeZoneNotFoundException)
    { return Results.Problem($"{ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithName("CaptureBoringOvernightTwentySessionHistory")
.WithSummary("Fetch, persist, and calculate the latest 20 regular close/open Overnight pairs")
.WithDescription("POST JSON: { \"symbol\": \"RTO\", \"providerName\": \"Alpaca\", \"requiredWindow\": 20 }. Uses the configured provider/feed and 1-minute bars. The server generates 20 completed historical boundaries plus a separate current Overnight interval using the MCC US equities calendar, fetches and persists raw observations, and returns historical metrics/missing pairs plus current interval state (PENDING, MISSING or OBSERVED). The 20-session capture is separate from GTC_EXT sell-target research. It is evidence capture only, not a READY decision.")
.ProducesProblem(422)
.ProducesProblem(503);

// ---- Boring Overnight READY (decision record docs/Engineering/Boring-Overnight-READY-Semantics-20261114.md) ----
app.MapPost("/api/boring-overnight/ready/evaluate", async (
    MomentumCommandCenterV2.API.BoringOvernight.ReadyEvaluateRequest request,
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightReadyService readyService,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (request.OperatorPrice is { } operatorPrice && (operatorPrice <= 0m || operatorPrice > 100_000m))
        return Results.BadRequest(new { error = "operatorPrice must be a positive price." });
    if (request.ScanDate is not null && !DateOnly.TryParseExact(request.ScanDate, "yyyy-MM-dd", out _))
        return Results.BadRequest(new { error = "scanDate must be yyyy-MM-dd." });
    if (request.Pool is not null and not ("TOP4" or "SHORTLIST" or "MANUAL"))
        return Results.BadRequest(new { error = "pool must be TOP4, SHORTLIST or MANUAL." });
    return Results.Ok(await readyService.EvaluateAsync(request.Symbol, DateTimeOffset.UtcNow, ct, request.OperatorPrice, request.ScanDate, request.Pool));
})
.WithName("EvaluateBoringOvernightReady")
.WithSummary("Evaluate the Boring Overnight READY signal for one symbol")
.WithDescription("POST { \"symbol\": \"RTO\", \"operatorPrice\": 25.10 }. operatorPrice is optional: in the late (after-hours) window, where the free IEX feed has no trades, it is the after-hours price the operator reads in Thinkorswim/Schwab and is labelled OPERATOR-ENTERED. Uses the latest capture-history snapshot (must be at most 10 minutes old), the exclusion list, catalyst reviews and today's operator sign-off, the SIP sell-window evidence and the latest trade. In-window evaluations are logged to the shadow log. Decision support only; no order is submitted.");

app.MapGet("/api/boring-overnight/ready/shadow-log", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightReadyService readyService,
    CancellationToken ct) => Results.Ok(await readyService.GetShadowSummaryAsync(DateTimeOffset.UtcNow, ct)))
.WithName("GetBoringOvernightReadyShadowLog")
.WithSummary("READY shadow log with Day 2 outcomes");

app.MapPost("/api/boring-overnight/ready/watch-list", (
    OvernightWatchListRequest request,
    MomentumCommandCenterV2.API.BoringOvernight.OvernightWatchListStore store) =>
{
    var symbols = MomentumCommandCenterV2.API.BoringOvernight.OvernightWatchRules.Normalize(request.Symbols);
    if (symbols.Count == 0)
        return Results.BadRequest(new { error = "No valid symbols. Use 1-8 letters, digits, dot or hyphen." });
    var snapshot = MomentumCommandCenterV2.API.MarketData.MarketSessionClock.GetSnapshot(DateTimeOffset.UtcNow);
    if (request.ScanDate is not null && !DateOnly.TryParseExact(request.ScanDate, "yyyy-MM-dd", out _))
        return Results.BadRequest(new { error = "scanDate must be yyyy-MM-dd." });
    var list = new MomentumCommandCenterV2.API.BoringOvernight.OvernightWatchList(
        snapshot.OvernightBuySessionDate.ToString("yyyy-MM-dd"), symbols, DateTimeOffset.UtcNow, request.ScanDate,
        request.TopFour is null ? null : MomentumCommandCenterV2.API.BoringOvernight.OvernightWatchRules.Normalize(request.TopFour));
    store.Write(list);
    return Results.Ok(list);
})
.WithName("SetBoringOvernightWatchList")
.WithSummary("Give the server-side Overnight READY watcher today's symbols")
.WithDescription("POST { \"symbols\": [\"AAON\", \"DPC\"] }. The list applies to the next or current buy session only. The Dashboard posts its Top 4 here; nothing is invented by the server and no order is sent.");

app.MapGet("/api/boring-overnight/ready/watcher-status", (
    MomentumCommandCenterV2.API.BoringOvernight.OvernightWatcherStatusStore store) => Results.Ok(store.Current))
.WithName("GetBoringOvernightWatcherStatus")
.WithSummary("What the server-side Overnight READY watcher last did");

app.MapGet("/api/boring-overnight/ready/outcome-check", (
    MomentumCommandCenterV2.API.BoringOvernight.ReadyOutcomeCheckStore store) => Results.Ok(store.Current))
.WithName("GetBoringOvernightReadyOutcomeCheck")
.WithSummary("What the automatic Day 2 outcome check last did");

app.MapGet("/api/research/similar-nights", (
    double winRatePct, double avg20, double avg5, double? prevPct,
    MomentumCommandCenterV2.API.BoringOvernight.SimilarNightsService service) =>
{
    var result = service.Query(winRatePct, avg20, avg5, prevPct);
    return result is null
        ? Results.NotFound(new { error = "Data not found in sources: no History export, or the previous overnight move is missing." })
        : Results.Ok(result);
})
.WithName("GetSimilarPastNights")
.WithSummary("Research: what happened on past nights that looked like this one (history, not a forecast)")
.WithDescription("GET ?winRatePct=70&avg20=0.7&avg5=1.06&prevPct=0.4. Matches nights in the newest History export by previous-overnight-move band and READY history-gate state. Returns count, win rate, mean, median and an approximate 95% range with a small-sample warning. Never READY, a quote or a trade instruction.");

app.MapGet("/api/keep-awake", (MomentumCommandCenterV2.API.Hosting.KeepAwakeStatus status) => Results.Ok(status.Current))
.WithName("GetKeepAwake")
.WithSummary("Whether MCC is holding the PC awake for market hours");

app.MapGet("/api/market-data/ready-watch", (ReadyWatchStore store) => Results.Ok(store.Snapshot(DateTimeOffset.UtcNow)))
.WithName("GetReadyWatch")
.WithSummary("Server-side READY watcher: what it is watching and today's EXECUTION READY alerts (decision support only)");

app.MapGet("/api/market-data/ready-watch/outcomes", async (ReadyOutcomeService service, CancellationToken ct) =>
    Results.Ok(await service.GetReportAsync(DateTimeOffset.UtcNow, ct)))
.WithName("GetReadyWatchOutcomes")
.WithSummary("Research: what the price did after each READY watcher alert (history, not a trade result)");

app.MapGet("/api/market-data/ready-watch/intraday-plan", async (IntradayPlanService service, CancellationToken ct) =>
    Results.Ok(await service.GetReportAsync(DateTimeOffset.UtcNow, ct)))
.WithName("GetIntradayPlanShadow")
.WithSummary("Research: INTRADAY-PLAN-1, a fixed stop/target/time-exit plan with costs on each first READY alert (history, no order)");

app.MapGet("/api/market-data/ready-watch/scorecard", async (ObserveOnlyScorecardService service, CancellationToken ct) =>
    Results.Ok(await service.GetAsync(DateTimeOffset.UtcNow, ct)))
.WithName("GetObserveOnlyScorecard")
.WithSummary("Research: the intraday observe-only pass criteria (history, not a trade instruction)");

app.MapGet("/api/market-data/day-winners", async (string? date, int? top, DayWinnersService service, CancellationToken ct) =>
{
    DateOnly day;
    var now = DateTimeOffset.UtcNow;
    if (string.IsNullOrWhiteSpace(date)) day = AutoMomentumScanRules.EasternDate(now);
    else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out day))
        return Results.BadRequest(new { error = "date must be yyyy-MM-dd (Eastern trading date)." });
    return Results.Ok(await service.GetAsync(day, Math.Clamp(top ?? 25, 5, 100), now, ct));
})
.WithName("GetDayWinners")
.WithSummary("End of Day: the day's top gainers and how far MCC got with each (history, not a signal)");

app.MapPost("/api/market-data/ready-watch/test", async (ReadyWatchStore store, IReadyAlertSink sink, CancellationToken ct) =>
{
    var result = await sink.AlertAsync(["TEST"], ct);
    store.SetSoundStatus(result);
    return Results.Ok(new { result });
})
.WithName("TestReadyWatchSound")
.WithSummary("Plays the READY watcher's Windows alert once for the ticker TEST (nothing is logged)");

app.MapPost("/api/market-data/ready-watch/sound", (ReadyWatchSoundRequest request, ReadyWatchStore store) =>
{
    store.SetSoundMuted(request.Muted);
    return Results.Ok(new { muted = store.SoundMuted });
})
.WithName("SetReadyWatchSoundMuted")
.WithSummary("Mutes or unmutes the READY watcher's spoken alerts (alerts are still found and logged; kept across restarts)");

app.MapGet("/api/market-data/premarket-gaps/latest", (PremarketGapStore store) => Results.Ok(store.GetLatest(DateTimeOffset.UtcNow)))
.WithName("GetPremarketGapsLatest")
.WithSummary("Newest automatic pre-market gap check and today's first sightings (no Alpaca call; detection only)");

app.MapGet("/api/market-data/premarket-gaps/log", (string? date, PremarketGapStore store) =>
    date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", out _)
        ? Results.BadRequest(new { error = "date must be YYYY-MM-DD." })
        : Results.Ok(store.GetLog(date)))
.WithName("GetPremarketGapsLog")
.WithSummary("Every logged first sighting of a gap symbol, optionally for one Eastern date (research data, not signals)");

app.MapGet("/api/market-data/premarket-gaps", async (
    decimal? thresholdPct, string? symbols, PremarketGapWatchService service, CancellationToken ct) =>
{
    var threshold = thresholdPct ?? 20m;
    if (threshold is < 5m or > 100m) return Results.BadRequest(new { error = "thresholdPct must be between 5 and 100." });
    var extra = (symbols ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(x => x.ToUpperInvariant()).Distinct().Take(200).ToList();
    if (extra.Any(x => !IsValidSymbol(x))) return Results.BadRequest(new { error = "symbols must be 1-8 letters, digits, dot, or hyphen." });
    try { return Results.Ok(await service.GetAsync(extra, threshold, DateTimeOffset.UtcNow, ct)); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    { return Results.Problem($"{ex.GetType().Name}: {ex.Message}", statusCode: 502); }
})
.WithName("GetPremarketGaps")
.WithSummary("Pre-market gap watch: symbols at least thresholdPct (default 20) from the prior close, with the newest headline (detection only)")
.WithDescription("GET ?thresholdPct=20&symbols=ABC,DEF. Universe: Alpaca gainers and most-actives screeners plus the symbols given; excluded symbols are skipped. IEX latest trade vs prior completed Daily close (delayed SIP when configured). Not a signal, not READY, not a trade instruction.");

app.MapPost("/api/boring-overnight/operator-blocks", async (
    MomentumCommandCenterV2.API.BoringOvernight.OperatorBlockInput input,
    MomentumCommandCenterV2.API.BoringOvernight.OperatorBlockLogStore store,
    CancellationToken ct) =>
{
    try { return Results.Ok(await store.AppendAsync(input, DateTimeOffset.UtcNow, ct)); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("AddBoringOvernightOperatorBlock")
.WithSummary("Log a Boring Top 4 block or lift (catalyst, Qualification, or the operator mark)")
.WithDescription("POST { symbol, action: SET|LIFT, kind: CATALYST|QUALIFICATION|OPERATOR_NEGATIVE|OPERATOR_QUALIFICATION, source: AUTO_READY_CHECK|OPERATOR_FORM|OPERATOR_LIFT|BACKFILL, buySessionDate, reason }. Append-only research log; it never changes a READY result.");

app.MapGet("/api/boring-overnight/operator-blocks", async (
    string? buySessionDate,
    MomentumCommandCenterV2.API.BoringOvernight.OperatorBlockLogStore store,
    CancellationToken ct) => Results.Ok(await store.GetAllAsync(buySessionDate, ct)))
.WithName("GetBoringOvernightOperatorBlocks")
.WithSummary("Logged Boring Top 4 block events, optionally for one buy-session date");

app.MapPost("/api/boring-overnight/catalyst-attestations", async (
    MomentumCommandCenterV2.API.BoringOvernight.CatalystAttestationInput input,
    MomentumCommandCenterV2.API.BoringOvernight.CatalystAttestationStore store,
    CancellationToken ct) =>
{
    try { return Results.Ok(await store.AppendAsync(input, DateTimeOffset.UtcNow, ct)); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("AddCatalystAttestation")
.WithSummary("Record the operator's catalyst sign-off for today's buy session")
.WithDescription("POST { \"symbol\": \"RTO\", \"sourcesChecked\": [\"SCHWAB_NEWS\",\"SEC_EDGAR\"], \"note\": \"optional\" }. Sources: SCHWAB_NEWS, SEC_EDGAR, COMPANY_IR, OTHER (OTHER needs a note). Valid only on the buy-session day; expires at the buy deadline. Shown as OPERATOR-ATTESTED, never CLEAR.");

app.MapPost("/api/boring-overnight/earnings-attestations", async (
    MomentumCommandCenterV2.API.BoringOvernight.CatalystAttestationInput input,
    MomentumCommandCenterV2.API.BoringOvernight.EarningsAttestationStore store,
    CancellationToken ct) =>
{
    try { return Results.Ok(await store.AppendAsync(input, DateTimeOffset.UtcNow, ct)); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("AddEarningsAttestation")
.WithSummary("Record the operator's earnings confirmation for today's buy session (used only when the calendar cannot answer)");

app.MapGet("/api/boring-overnight/catalyst-attestations", async (
    string? symbol,
    MomentumCommandCenterV2.API.BoringOvernight.CatalystAttestationStore store,
    CancellationToken ct) =>
{
    if (!string.IsNullOrWhiteSpace(symbol) && !IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    return Results.Ok(await store.GetAsync(symbol, 100, ct));
})
.WithName("GetCatalystAttestations");

app.MapPost("/api/boring-overnight/capture-sell-window-history", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightSellWindowCaptureRequest request,
    IEnumerable<IMarketDataProvider> providers,
    IMarketBarObservationStore store,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (string.IsNullOrWhiteSpace(request.ProviderName))
        return Results.BadRequest(new { error = "providerName is required." });
    if (string.IsNullOrWhiteSpace(request.Feed))
        return Results.BadRequest(new { error = "feed is required; specify sip or iex explicitly." });

    var provider = providers.FirstOrDefault(p =>
        string.Equals(p.ProviderName, request.ProviderName, StringComparison.OrdinalIgnoreCase));
    if (provider is null)
        return Results.BadRequest(new { error = "Unknown provider. Use a configured market-data provider." });

    try
    {
        var result = await new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightSellWindowHistoryService(store)
            .CaptureHistoryAsync(provider, request.Symbol, request.Feed, DateTimeOffset.UtcNow, ct);
        return Results.Ok(result);
    }
    catch (ProviderNotConfiguredException ex) { return Results.Problem(ex.Message, statusCode: 503); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: 502); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 422); }
})
.WithName("CaptureBoringOvernightSellWindowHistory")
.WithSummary("Fetch and audit 40 complete 07:00–20:00 ET GTC_EXT sell windows")
.WithDescription("POST JSON: { \"symbol\": \"RTO\", \"providerName\": \"Alpaca\", \"feed\": \"sip\" }. Fetches 1-minute bars from the exact prior regular-session close through the latest completed 20:00 ET sell window, persists raw observations, and returns exact 780-minute coverage per session. IEX is diagnostic partial-exchange data and cannot qualify consolidated target research; SIP is required. Missing intervals are not imputed and no fill probability is claimed.");

app.MapGet("/api/boring-overnight/sell-window-history", async (
    string symbol,
    string provider,
    string feed,
    DateTimeOffset asOfUtc,
    IMarketBarObservationStore store,
    CancellationToken ct) =>
{
    try
    {
        var result = await new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightSellWindowHistoryService(store)
            .GetHistoryAsync(symbol, provider, feed, asOfUtc, ct);
        return Results.Ok(result);
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 502); }
})
.WithName("GetBoringOvernightSellWindowHistory")
.WithSummary("Audit exact 07:00–20:00 ET GTC_EXT coverage from persisted 1-minute bars")
.WithDescription("Requires symbol, provider, feed and an ISO-8601 UTC asOfUtc. Returns the latest 40 completed sell sessions (20 training + 20 later unseen test), each requiring the exact prior regular-session close bar and all 780 1-minute bar-start timestamps from 07:00 through 19:59 ET. This endpoint reads persisted bars only; it does not fetch data, impute gaps, infer executable quotes, or claim fills.");

app.MapPost("/api/boring-overnight/history", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryRequest request,
    IMarketBarObservationStore store,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (string.IsNullOrWhiteSpace(request.Provider))
        return Results.BadRequest(new { error = "provider is required and must match stored observations." });
    if (request.Boundaries is null || request.Boundaries.Count == 0)
        return Results.BadRequest(new { error = "At least one explicit close/open session boundary is required." });

    try
    {
        var fromUtc = request.Boundaries.Min(x => x.PreviousCloseBarTimestampUtc);
        var toUtc = request.Boundaries.Max(x => x.NextOpenBarTimestampUtc);
        if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || fromUtc > toUtc)
            return Results.BadRequest(new { error = "Boundary timestamps must be UTC and form a valid window." });

        var observations = await store.GetLatestAsync(
            request.Symbol, request.Provider, fromUtc, toUtc, 10000, ct, "1m");
        var result = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryCalculator.Calculate(
            request.Symbol, request.Provider, request.Feed, observations, request.Boundaries, request.RequiredWindow);
        return Results.Ok(new
        {
            result,
            note = "Calculated from persisted raw bars using caller-supplied exact session boundary timestamps. Validate exchange-calendar dates, provider/feed coverage, and corporate-action adjustments independently. This endpoint does not mark catalysts clear or authorize a hold."
        });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("CalculateBoringOvernightHistory")
.WithSummary("Calculate historical Overnight returns from persisted bars and explicit session boundaries")
.WithDescription("All boundary timestamps must be ISO-8601 UTC values ending in Z. Example on 2026-10-26 (when US markets are on EDT): next regular-session open bar may have a source timestamp like 2026-10-26T13:30:00Z (06:30 Arizona); the final regular-session 1-minute bar may be timestamped 2026-10-26T19:59:00Z (12:59 Arizona), depending on provider bar-start conventions. Verify both exact timestamps in stored-bars; do not assume these example values exist. Supply symbol, provider, optional feed, requiredWindow (minimum 5), and one boundary per next-session date. Missing pairs suppress rolling metrics.");

app.MapPost("/api/boring-overnight/evaluate-with-history", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryEvaluationRequest request,
    IMarketBarObservationStore barStore,
    MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore exclusionStore,
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotStore snapshotStore,
    AlpacaDailyMarketDataClient dailyClient,
    AlpacaCatalystAssessmentClient catalystClient,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (request.EvaluationRequest is null ||
        !request.Symbol.Equals(request.EvaluationRequest.Symbol, StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "evaluationRequest is required and its symbol must match symbol." });
    if (string.IsNullOrWhiteSpace(request.Provider))
        return Results.BadRequest(new { error = "provider is required and must match stored observations." });
    if (request.RequiredWindow < 5)
        return Results.BadRequest(new { error = "requiredWindow must be at least 5." });
    if (request.Boundaries is null || request.Boundaries.Count < request.RequiredWindow)
        return Results.BadRequest(new { error = "Provide at least requiredWindow explicit close/open boundaries." });
    if (request.AsOfUtc == default || request.AsOfUtc.Offset != TimeSpan.Zero)
        return Results.BadRequest(new { error = "asOfUtc must be a non-default UTC timestamp." });
    if (string.IsNullOrWhiteSpace(request.Source) || string.IsNullOrWhiteSpace(request.CalculationVersion))
        return Results.BadRequest(new { error = "source and calculationVersion are required." });

    try
    {
        var fromUtc = request.Boundaries.Min(x => x.PreviousCloseBarTimestampUtc);
        var toUtc = request.Boundaries.Max(x => x.NextOpenBarTimestampUtc);
        if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || fromUtc > toUtc)
            return Results.BadRequest(new { error = "Boundary timestamps must be UTC and form a valid window." });

        var observations = await barStore.GetLatestAsync(request.Symbol, request.Provider, fromUtc, toUtc, 10000, ct, "1m");
        var history = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryCalculator.Calculate(
            request.Symbol, request.Provider, request.Feed, observations, request.Boundaries, request.RequiredWindow);
        var effectiveRequest = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryEvaluationService
            .ApplyHistory(request.EvaluationRequest, history);
        var exclusions = await exclusionStore.GetAsync(ct);
        var excluded = exclusions.Any(x => x.Symbol.Equals(request.Symbol, StringComparison.OrdinalIgnoreCase));

        DailyMarketMetrics? dailyMetrics = null;
        string? dailyError = null;
        try
        {
            dailyMetrics = await dailyClient.GetMetricsAsync(request.Symbol, DateTimeOffset.UtcNow, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            dailyError = $"{ex.GetType().Name}: {ex.Message}";
        }

        CatalystAssessment? catalystAssessment = null;
        string? catalystError = null;
        try
        {
            catalystAssessment = await catalystClient.AssessAsync(request.Symbol, DateTimeOffset.UtcNow, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            catalystError = $"{ex.GetType().Name}: {ex.Message}";
        }

        // Daily metrics are sourced from completed Daily bars only; never retain caller values
        // when the source is unavailable or its exact 20-session window is incomplete.
        // News triage can identify risk, but it cannot certify CLEAR_WITH_SOURCE.
        effectiveRequest = effectiveRequest with
        {
            Excluded = excluded,
            Price = dailyMetrics?.Price,
            Sma20 = dailyMetrics?.Sma20,
            AverageDailyVolume20 = dailyMetrics?.AverageDailyVolume20,
            DataFresh = dailyMetrics is not null && !dailyMetrics.DataFresh ? false : effectiveRequest.DataFresh,
            CatalystStatus = catalystAssessment?.Status == "RISK_PRESENT" ? "RISK" : "UNKNOWN"
        };

        var sourceTimestamps = request.FieldSourceTimestampsUtc is null
            ? new Dictionary<string, DateTimeOffset>()
            : new Dictionary<string, DateTimeOffset>(request.FieldSourceTimestampsUtc);
        if (dailyMetrics?.LatestCompletedSessionTimestampUtc is { } dailyTimestamp)
        {
            sourceTimestamps["price"] = dailyTimestamp;
            sourceTimestamps["sma20"] = dailyTimestamp;
            sourceTimestamps["averageDailyVolume20"] = dailyTimestamp;
        }
        if (catalystAssessment is not null)
            sourceTimestamps["catalystAssessmentRetrievedAt"] = catalystAssessment.RetrievedAtUtc;

        var snapshotInput = new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCandidateSnapshotInput(
            request.Symbol, request.AsOfUtc, request.Source, request.Provider, request.Feed,
            request.CalculationVersion, sourceTimestamps, effectiveRequest,
            new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightHistoryAudit(
                history.RequiredWindow, history.RequestedPairCount, history.ValidPairCount,
                history.MissingPairCount, history.AllPairsComplete, history.EnoughHistory,
                history.AllPairsComplete && history.EnoughHistory ? "COMPLETE" : "INCOMPLETE"),
            ToDailyEvidence(dailyMetrics),
            ToCatalystEvidence(catalystAssessment));
        var snapshot = await snapshotStore.AppendAsync(snapshotInput, ct);
        var evaluation = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluator.Evaluate(snapshot.EvaluationRequest);
        return Results.Created($"/api/boring-overnight/snapshots?symbol={snapshot.Symbol}&limit=1", new
        {
            snapshot,
            evaluation,
            history,
            dailyMetrics,
            dailyError,
            catalystAssessment,
            catalystError,
            note = "Historical fields come from persisted bars only when all exact pairs exist. Price/SMA20/average daily volume are overwritten from the Daily provider result; missing/incomplete Daily data remains null. Catalyst RISK_PRESENT blocks; all other news statuses remain UNKNOWN and cannot produce CLEAR. Field source timestamps are retained. No orders are submitted."
        });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("EvaluateBoringOvernightWithHistory")
.WithSummary("Calculate persisted-bar Overnight history, evaluate hard gates, and persist the result")
.WithDescription("All date-time values in the body must be ISO-8601 UTC timestamps ending in Z. Arizona conversion example for 2026-10-26: 2026-10-26T13:30:00Z = 06:30 Arizona; 2026-10-26T19:59:00Z = 12:59 Arizona. The sample boundary timestamps are illustrative only and must be replaced with exact timestamps returned by stored-bars. This endpoint calculates from persisted OHLCV, overwrites historical evaluator fields with calculated values (or null if incomplete), resolves the local exclusion list, fetches Daily price/SMA20/20-session average volume and ticker-scoped Alpaca catalyst triage, overwrites caller-supplied Daily/catalyst values, and appends an auditable snapshot. Catalyst triage never returns CLEAR_WITH_SOURCE; material/unclassified news remains UNKNOWN. Other non-history fields remain caller-supplied.");

app.MapPost("/api/boring-overnight/evaluate", async (MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluationRequest request, MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore exclusionStore, CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (request.CatalystStatus is not null &&
        !new[] { "CLEAR", "RISK", "UNKNOWN" }.Contains(request.CatalystStatus, StringComparer.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "catalystStatus must be CLEAR, RISK, or UNKNOWN." });

    var exclusions = await exclusionStore.GetAsync(ct);
    var isExcluded = exclusions.Any(x => x.Symbol.Equals(request.Symbol, StringComparison.OrdinalIgnoreCase));
    var result = MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluator.Evaluate(request with { Excluded = isExcluded });
    return Results.Ok(result);
})
.WithName("EvaluateBoringOvernight")
.WithSummary("Evaluate Boring Overnight hard gates from a supplied, timestamped candidate snapshot")
.WithDescription("Example: { \"symbol\": \"SPY\", \"dataFresh\": true, \"price\": 600, \"sma20\": 590, \"averageDailyVolume20\": 1000000, \"overnightWinRatePct\": 75, \"averageOvernightPct20\": 0.35, \"averageOvernightPct5\": 0.55, \"medianOvernightPct20\": 0.3, \"currentOvernightPct\": 0.25, \"excluded\": false, \"catalystStatus\": \"CLEAR\", \"fiveMinutePermission\": true, \"fiveMinuteStructure\": \"BULLISH\", \"oneMinuteState\": \"EXECUTION READY\", \"extensionAtr\": 0.8, \"currentVolumeVsAverage\": 1.2, \"dailyRangePct\": 1.8, \"atrPct\": 1.5 }. Percent values are percentage points (0.5 = 0.5%). DATA? means missing critical inputs; BLOCKED means hard-gate failure; WATCH means a warning. Caller-supplied data only; no orders are submitted.")
.Produces<MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightEvaluation>()
.ProducesValidationProblem(400)
.WithOpenApi(operation =>
{
    if (operation.RequestBody?.Content.TryGetValue("application/json", out var body) == true)
        body.Example = OpenApiAnyFactory.CreateFromJson("""{"symbol":"SPY","dataFresh":true,"price":600,"sma20":590,"averageDailyVolume20":1000000,"overnightWinRatePct":75,"averageOvernightPct20":0.35,"averageOvernightPct5":0.55,"medianOvernightPct20":0.3,"currentOvernightPct":0.25,"excluded":false,"catalystStatus":"CLEAR","fiveMinutePermission":true,"fiveMinuteStructure":"BULLISH","oneMinuteState":"EXECUTION READY","extensionAtr":0.8,"currentVolumeVsAverage":1.2,"dailyRangePct":1.8,"atrPct":1.5}""");
    return operation;
});

app.MapGet("/api/market-data/catalyst-reviews/validation", async (
    CatalystHumanReviewStore reviewStore,
    CancellationToken ct) =>
{
    try
    {
        var records = await reviewStore.GetLatestAsync(null, 500, ct);
        return Results.Ok(CatalystHumanReviewValidation.Evaluate(records));
    }
    catch (InvalidDataException ex)
    {
        return Results.Problem(ex.Message, statusCode: 500);
    }
})
.WithName("GetCatalystHumanReviewValidation")
.WithSummary("Measure fixed catalyst triage against chronological human-label holdout")
.WithDescription("Reads up to the latest 500 append-only human reviews. Only unique, non-conflicting reviews with a saved RISK/MATERIAL/UNCLASSIFIED prediction and a MATERIAL_RISK/MATERIAL_EVENT/NON_MATERIAL/IRRELEVANT human label are eligible. The later 20% is a chronological holdout. This reports descriptive metrics only; it does not train the classifier or produce catalyst clearance.");

app.MapPost("/api/market-data/catalyst-reviews", async (
    CatalystHumanReviewInput input,
    CatalystHumanReviewStore reviewStore,
    CancellationToken ct) =>
{
    try
    {
        var record = await reviewStore.AppendAsync(input, ct);
        return Results.Created($"/api/market-data/catalyst-reviews?symbol={Uri.EscapeDataString(record.Symbol)}", record);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapGet("/api/market-data/catalyst-reviews", async (
    string? symbol,
    int? limit,
    CatalystHumanReviewStore reviewStore,
    CancellationToken ct) =>
{
    if (!string.IsNullOrWhiteSpace(symbol) && !IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    try
    {
        var records = await reviewStore.GetLatestAsync(symbol, limit ?? 100, ct);
        return Results.Ok(new
        {
            count = records.Count,
            records,
            note = "Human labels are append-only research data. They do not alter the automated catalyst assessment or emit CLEAR_WITH_SOURCE."
        });
    }
    catch (ArgumentOutOfRangeException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});


// Blind re-review (intra-rater agreement). Second labels live in their own file and change nothing else.
app.MapGet("/api/market-data/catalyst-re-reviews/queue", async (
    int? count, int? minDays, CatalystHumanReviewStore reviewStore, CatalystReReviewStore reReviews, CancellationToken ct) =>
    Results.Ok(new
    {
        items = CatalystReReview.Queue(await reviewStore.GetLatestAsync(null, 500, ct), await reReviews.Store.GetLatestAsync(null, 500, ct),
            DateTimeOffset.UtcNow, Math.Clamp(count ?? 20, 1, 100), Math.Clamp(minDays ?? 7, 0, 365))
    }))
.WithSummary("Articles to label again, without the first label, notes or prediction")
.WithDescription("Articles first labelled at least minDays (default 7) days ago and not yet labelled again. Reads the latest 500 reviews.");

app.MapPost("/api/market-data/catalyst-re-reviews", async (
    CatalystHumanReviewInput input, CatalystHumanReviewStore reviewStore, CatalystReReviewStore reReviews, CancellationToken ct) =>
{
    var first = await reviewStore.GetLatestAsync(input.Symbol, 500, ct);
    var key = CatalystReReview.Key(input.Symbol ?? "", input.ArticleId, input.Url ?? "");
    if (!first.Any(r => CatalystReReview.Key(r.Symbol, r.ArticleId, r.Url) == key))
        return Results.BadRequest(new { error = "A second label needs an existing first label for this symbol and article." });
    try
    {
        return Results.Ok(await reReviews.Store.AppendAsync(input with { PredictedSeverity = null, PredictedCategories = null, SupersedesReviewIds = null }, ct));
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
})
.WithSummary("Save a blind second label (separate file; READY and validation ignore it)");

app.MapGet("/api/market-data/catalyst-re-reviews/agreement", async (
    CatalystHumanReviewStore reviewStore, CatalystReReviewStore reReviews, CancellationToken ct) =>
    Results.Ok(CatalystReReview.Agreement(await reviewStore.GetLatestAsync(null, 500, ct), await reReviews.Store.GetLatestAsync(null, 500, ct))))
.WithSummary("Percent agreement and Cohen's kappa between first and second labels");

app.MapGet("/api/market-data/stored-bars", async (
    string symbol,
    DateTimeOffset fromUtc,
    DateTimeOffset toUtc,
    string? provider,
    string? timeframe,
    int? limit,
    IMarketBarObservationStore store,
    CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || fromUtc > toUtc)
        return Results.BadRequest(new { error = "fromUtc and toUtc must be UTC timestamps, and fromUtc must not exceed toUtc." });
    try
    {
        if (timeframe is not null && !TryGetTimeframe(timeframe, out _))
            return Results.BadRequest(new { error = "timeframe must be 1m or 5m when supplied." });
        var observations = await store.GetLatestAsync(symbol, provider, fromUtc, toUtc, limit ?? 1000, ct, timeframe);
        return Results.Ok(new
        {
            symbol = symbol.ToUpperInvariant(),
            provider,
            fromUtc,
            toUtc,
            count = observations.Count,
            observations,
            note = "Returns the latest stored version per provider/symbol/timeframe/feed/source timestamp. Legacy rows without timeframe are UNKNOWN and are excluded when a timeframe filter is requested. These are raw bars; this endpoint does not infer session boundaries or calculate Overnight returns."
        });
    }
    catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("GetStoredMarketBars")
.WithSummary("Query persisted raw OHLCV observations")
.WithDescription("Copy/paste UTC example: /api/market-data/stored-bars?symbol=SPY&fromUtc=2026-10-26T13:30:00Z&toUtc=2026-10-26T20:00:00Z&provider=Alpaca&limit=1000. On 2026-10-26 these are 06:30 and 13:00 Arizona time (America/Phoenix). Always enter UTC ISO-8601 timestamps ending in Z; do not enter Arizona local time directly. Required: symbol, fromUtc, toUtc. Optional: provider, limit (1–10000). Corrections remain in append-only history; the response returns the latest version per provider/symbol/source timestamp.");

app.MapPost("/api/market-data/import-csv", async (HttpRequest request, CancellationToken cancellationToken) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Use multipart/form-data with a file field named 'file', plus optional symbol and timeframe fields." });
    var form = await request.ReadFormAsync(cancellationToken);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
        return Results.BadRequest(new { error = "Upload a non-empty Alpaca/IEX OHLCV CSV in the 'file' field." });
    if (file.Length > 10 * 1024 * 1024)
        return Results.BadRequest(new { error = "Maximum upload size is 10 MB." });
    if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Only .csv files are accepted." });
    try
    {
        using var reader = new StreamReader(file.OpenReadStream());
        var csv = await reader.ReadToEndAsync(cancellationToken);
        var parityRows = MomentumCommandCenterV2.API.MarketData.AlpacaCsvParityParser.Parse(
            csv, form["symbol"].ToString(), form["timeframe"].ToString());
        return Results.Ok(new
        {
            fileName = Path.GetFileName(file.FileName),
            uploadedBytes = file.Length,
            parsedAtUtc = DateTimeOffset.UtcNow,
            headers = MomentumCommandCenterV2.API.MarketData.AlpacaCsvParityParser.ParityHeaders,
            rowCount = parityRows.Count,
            parityRows,
            interpretation = "Alpaca/IEX export values populate Payload* only. Chart* fields remain blank until an independent Thinkorswim/chart export is supplied; this import does not assert parity."
        });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (FormatException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("ImportAlpacaCsvForParity")
.WithSummary("Import Alpaca/IEX OHLCV CSV into MCC parity rows")
.WithDescription("Upload multipart/form-data with file field 'file'. Accepts a comma-delimited OHLCV CSV or an Alpaca historical-bars JSON response (a JSON response may have a .csv filename). Optional form fields: symbol and timeframe (1m or 5m) if absent from the payload. The response has all 17 canonical parity columns. It does not synthesize chart values.")
.ProducesProblem(400)
.WithOpenApi(operation =>
{
    operation.RequestBody = new OpenApiRequestBody
    {
        Required = true,
        Content =
        {
            ["multipart/form-data"] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema
                {
                    Type = "object",
                    Required = new HashSet<string> { "file" },
                    Properties =
                    {
                        ["file"] = new OpenApiSchema { Type = "string", Format = "binary", Description = "Alpaca/IEX OHLCV CSV, max 10 MB." },
                        ["symbol"] = new OpenApiSchema { Type = "string", Description = "Optional fallback symbol when absent from CSV." },
                        ["timeframe"] = new OpenApiSchema { Type = "string", Enum = new List<Microsoft.OpenApi.Any.IOpenApiAny> { new OpenApiString("1m"), new OpenApiString("5m") }, Description = "Optional fallback timeframe when absent from CSV." }
                    }
                }
            }
        }
    };
    return operation;
});

app.MapPost("/api/strategy-report/upload", async (HttpRequest request, CancellationToken cancellationToken) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Use multipart/form-data with a file field named 'file'." });
    var form = await request.ReadFormAsync(cancellationToken);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
        return Results.BadRequest(new { error = "Upload a non-empty CSV in the 'file' field." });
    if (file.Length > 10 * 1024 * 1024)
        return Results.BadRequest(new { error = "Maximum upload size is 10 MB." });
    if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Only .csv files are accepted." });
    try
    {
        using var reader = new StreamReader(file.OpenReadStream());
        var csv = await reader.ReadToEndAsync(cancellationToken);
        var parsed = MomentumCommandCenterV2.API.StrategyReports.StrategyReportCsvParser.Parse(csv);
        return Results.Ok(new
        {
            fileName = Path.GetFileName(file.FileName),
            uploadedBytes = file.Length,
            parsedAtUtc = DateTimeOffset.UtcNow,
            parsed
        });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (FormatException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("UploadStrategyReportCsv")
.WithSummary("Upload and parse a Thinkorswim StrategyReport CSV")
.WithDescription("Swagger example: choose multipart file field 'file' and upload a CSV exported from Thinkorswim. Example response includes headers, row count, up to 100 preview rows, detected likely timestamp/symbol/event columns, and warnings. This preserves report rows; it does not invent missing OHLCV bars or infer unreported fills.")
.Produces<MomentumCommandCenterV2.API.StrategyReports.StrategyReportParseResult>()
.ProducesProblem(400)
.WithOpenApi(operation =>
{
    operation.RequestBody = new OpenApiRequestBody
    {
        Required = true,
        Content =
        {
            ["multipart/form-data"] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema
                {
                    Type = "object",
                    Required = new HashSet<string> { "file" },
                    Properties = { ["file"] = new OpenApiSchema { Type = "string", Format = "binary", Description = "Thinkorswim StrategyReport CSV, max 10 MB." } }
                }
            }
        }
    };
    return operation;
});

app.MapPost("/api/strategy-report/atr-import", async (
    HttpRequest request,
    MomentumCommandCenterV2.API.StrategyReports.IThinkorswimAtrObservationStore atrStore,
    CancellationToken ct) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Use multipart/form-data with a file field named 'file' and explicit chart metadata." });
    var form = await request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
        return Results.BadRequest(new { error = "Upload a non-empty Thinkorswim Strategy Report CSV in the 'file' field." });
    if (file.Length > 10 * 1024 * 1024 || !file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Only CSV files up to 10 MB are accepted." });
    if (!int.TryParse(form["atrPeriod"], out var atrPeriod) || atrPeriod is < 1 or > 200)
        return Results.BadRequest(new { error = "atrPeriod must be an integer from 1 to 200." });
    if (!bool.TryParse(form["extendedHours"], out var extendedHours) ||
        !bool.TryParse(form["corporateActionAdjustment"], out var corporateActionAdjustment))
        return Results.BadRequest(new { error = "Provide explicit true/false values for extendedHours and corporateActionAdjustment." });
    var chartTimezone = form["chartTimezone"].ToString().Trim();
    var averageType = form["atrAverageType"].ToString().Trim();
    if (string.IsNullOrWhiteSpace(chartTimezone) || !averageType.Equals("Wilder", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Provide chartTimezone and atrAverageType=Wilder." });

    try
    {
        using var reader = new StreamReader(file.OpenReadStream());
        var csv = await reader.ReadToEndAsync(ct);
        var parsed = MomentumCommandCenterV2.API.StrategyReports.StrategyReportAtrV2Parser.Parse(csv);
        var metadata = new MomentumCommandCenterV2.API.StrategyReports.StrategyReportAtrImportMetadata(
            Path.GetFileName(file.FileName),
            parsed.PayloadVersion == "v2.1" ? "MCC_OHLCV_ATR_V2.1" : "MCC_OHLCV_ATR_V2.0",
            atrPeriod, "Wilder", chartTimezone, extendedHours, corporateActionAdjustment,
            Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow);
        var persistence = await atrStore.AppendAsync(parsed.Observations, metadata, ct);
        return Results.Ok(new
        {
            fileName = metadata.SourceFileName,
            metadata,
            parsed.Symbol,
            parsed.Timeframe,
            parsed.ReportDataRowCount,
            parsed.AtrObservationCount,
            parsed.FirstTimestampUtc,
            parsed.LastTimestampUtc,
            parsed.GapCount,
            parsed.GapSamples,
            parsed.SessionCoverage,
            persistence,
            interpretation = parsed.Interpretation
        });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (FormatException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("ImportThinkorswimAtrV2Report")
.WithSummary("Parse and persist Thinkorswim ATR V2 observations")
.WithDescription("Upload the MCC_OHLCV_ATR_V2 Strategy Report as multipart/form-data. Required fields: file, atrPeriod, atrAverageType=Wilder, chartTimezone, extendedHours=true/false, corporateActionAdjustment=true/false. ATR observations are persisted separately from provider OHLCV. Re-imports are idempotent; changed values are retained as corrections. Interior gaps and leading/trailing scheduled 04:00–20:00 ET coverage are reported separately and never imputed. Coverage counts are schedule diagnostics, not proof that a trade or chart candle existed.")
.ProducesProblem(400)
.WithOpenApi(operation =>
{
    operation.RequestBody = new OpenApiRequestBody
    {
        Required = true,
        Content =
        {
            ["multipart/form-data"] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema
                {
                    Type = "object",
                    Required = new HashSet<string> { "file", "atrPeriod", "atrAverageType", "chartTimezone", "extendedHours", "corporateActionAdjustment" },
                    Properties =
                    {
                        ["file"] = new OpenApiSchema { Type = "string", Format = "binary", Description = "Thinkorswim Strategy Report CSV, max 10 MB." },
                        ["atrPeriod"] = new OpenApiSchema { Type = "integer", Example = new OpenApiInteger(14) },
                        ["atrAverageType"] = new OpenApiSchema { Type = "string", Enum = new List<IOpenApiAny> { new OpenApiString("Wilder") }, Example = new OpenApiString("Wilder") },
                        ["chartTimezone"] = new OpenApiSchema { Type = "string", Example = new OpenApiString("America/Phoenix") },
                        ["extendedHours"] = new OpenApiSchema { Type = "boolean", Example = new OpenApiBoolean(true) },
                        ["corporateActionAdjustment"] = new OpenApiSchema { Type = "boolean", Example = new OpenApiBoolean(true) }
                    }
                }
            }
        }
    };
    return operation;
});


app.MapGet("/api/strategy-report/atr-session-coverage", async (
    MomentumCommandCenterV2.API.StrategyReports.IThinkorswimAtrObservationStore atrStore,
    string? symbol, string? timeframe, CancellationToken ct) =>
{
    if (!string.IsNullOrWhiteSpace(symbol) && !IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (!string.IsNullOrWhiteSpace(timeframe) && timeframe is not ("1m" or "5m" or "15m" or "30m" or "1h" or "4h"))
        return Results.BadRequest(new { error = "timeframe must be 1m, 5m, 15m, 30m, 1h, or 4h." });
    var rows = await atrStore.GetLatestAsync(symbol, timeframe, null, null, 10000, ct);
    var consistent = rows.Where(x => x.Metadata.StudyVersion == "MCC_OHLCV_ATR_V2.1" &&
            x.Metadata.AtrPeriod == 14 && x.Metadata.AtrAverageType == "Wilder" &&
            x.Metadata.ExtendedHours && x.Metadata.CorporateActionAdjustment &&
            x.Metadata.ChartTimezone.Equals("America/Phoenix", StringComparison.OrdinalIgnoreCase))
        .GroupBy(x => (x.Observation.Symbol, x.Observation.Timeframe));
    var coverage = consistent.SelectMany(group =>
    {
        var ordered = group.OrderBy(x => x.Observation.SourceTimestampUtc).ToArray();
        var interval = ordered.First().Observation.Timeframe switch
        {
            "1m" => TimeSpan.FromMinutes(1), "5m" => TimeSpan.FromMinutes(5),
            "15m" => TimeSpan.FromMinutes(15), "30m" => TimeSpan.FromMinutes(30),
            "1h" => TimeSpan.FromHours(1), "4h" => TimeSpan.FromHours(4), _ => TimeSpan.Zero
        };
        return MomentumCommandCenterV2.API.StrategyReports.StrategyReportAtrV2Parser.BuildSessionCoverage(
            ordered.Select(x => x.Observation).ToArray(), interval).Select(x => new { symbol = group.Key.Symbol, timeframe = group.Key.Timeframe, coverage = x });
    }).ToArray();
    return Results.Ok(new { count = coverage.Length, sessions = coverage,
        interpretation = "Read-only coverage calculated from persisted TOS ATR observations. This does not establish whether absent scheduled timestamps had a chart candle or no trade; no bars are imputed. Only V2.1, ATR14 Wilder, Phoenix, extended-hours and corporate-action-adjusted provenance is included." });
})
.WithName("GetThinkorswimAtrSessionCoverage")
.WithSummary("Read persisted Thinkorswim ATR scheduled-session coverage without importing")
.WithDescription("Optional filters: symbol and timeframe. Returns per-Eastern-date leading/trailing scheduled 04:00–20:00 ET coverage calculated from already persisted qualifying V2.1 observations. It is read-only and does not infer candle existence.");

app.MapPost("/api/boring-overnight/sell-limit", async (
    MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightSellLimitRequest request,
    IMarketBarObservationStore barStore,
    MomentumCommandCenterV2.API.StrategyReports.IThinkorswimAtrObservationStore atrStore,
    CancellationToken ct) =>
{
    try
    {
        var result = await new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightSellLimitOrchestrator(
            barStore, atrStore).CalculateAsync(request, DateTimeOffset.UtcNow, ct);
        return Results.Ok(result);
    }
    catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("CalculateBoringOvernightSellLimit")
.WithSummary("Calculate a fail-closed Overnight sell-limit research candidate")
.WithDescription("Example request: { \"symbol\": \"EVR\", \"providerName\": \"Alpaca\", \"feed\": \"sip\", \"targetQuantilePct\": 75 }. Requires 40/40 exact SIP GTC_EXT sessions (20 chronological training + 20 later unseen test sessions), exact latest regular-session 1m reference close, corrected TOS ATR(14) Wilder provenance, MATCH parity, 99 consecutive 5m bars, exact provider/TOS 5m OHLCV match, a fresh completed 5m ATR, test target-touch rate at least the training empirical rate, and test maximum adverse excursion no worse than the training 95th-percentile bound. All theoretical touches are derived from OHLCV highs and are kept separate from actual broker fills. Returns BLOCKED with explicit gate failures otherwise. PROVISIONAL is research-only; this endpoint never submits an order.")
.ProducesProblem(400);

app.MapGet("/api/strategy-report/atr-observations", async (
    MomentumCommandCenterV2.API.StrategyReports.IThinkorswimAtrObservationStore atrStore,
    string? symbol, string? timeframe, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int? limit, CancellationToken ct) =>
{
    try
    {
        var rows = await atrStore.GetLatestAsync(symbol, timeframe, fromUtc, toUtc, limit ?? 1000, ct);
        return Results.Ok(new
        {
            count = rows.Count,
            observations = rows,
            interpretation = "Latest append-only Thinkorswim ATR observations, kept separate from provider OHLCV. Source chart settings and import provenance are included on every observation."
        });
    }
    catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("GetThinkorswimAtrObservations")
.WithSummary("Query persisted Thinkorswim ATR observations")
.WithDescription("Optional filters: symbol, timeframe (1m/5m), fromUtc, toUtc, limit (1–10000). Timestamps must be UTC. The response includes source OHLCV, ATR, chart settings, source file, and correction provenance.");

app.MapGet("/api/strategy-report/atr-parity", async (
    string symbol, string timeframe,
    MomentumCommandCenterV2.API.StrategyReports.IThinkorswimAtrObservationStore atrStore,
    int? warmupBars, string? studyVersion, int? windowBars, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol))
        return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (timeframe is not ("1m" or "5m" or "15m" or "30m" or "1h" or "4h"))
        return Results.BadRequest(new { error = "timeframe must be 1m, 5m, 15m, 30m, 1h, or 4h." });
    try
    {
        var rows = await atrStore.GetLatestAsync(symbol, timeframe, null, null, 10000, ct);
        var selectedStudyVersion = string.IsNullOrWhiteSpace(studyVersion) ? "MCC_OHLCV_ATR_V2.1" : studyVersion.Trim();
        var selectedRows = rows.Where(x => x.Metadata.StudyVersion.Equals(selectedStudyVersion, StringComparison.Ordinal))
            .OrderBy(x => x.Observation.SourceTimestampUtc)
            .ToArray();
        return Results.Ok(MomentumCommandCenterV2.API.StrategyReports.ThinkorswimAtrParityService.Compare(
            selectedRows,
            warmupBars ?? MomentumCommandCenterV2.API.StrategyReports.ThinkorswimAtrParityService.DefaultWarmupBars,
            Math.Clamp(windowBars ?? 119, 1, 10000)));
    }
    catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
})
.WithName("CompareThinkorswimAtrParity")
.WithSummary("Compare server Wilder ATR with timestamp-matched Thinkorswim ATR")
.WithDescription("Example: /api/strategy-report/atr-parity?symbol=EVR&timeframe=1m. Requires one imported symbol/timeframe and consistent chart provenance. Uses full imported history to seed Wilder ATR, then evaluates the latest 119 observations by default: 99 warm-up plus 20 comparison bars. Timestamp gaps are counted only inside that 119-observation window. Three exact EVR/CBOE 5m intervals were explicitly confirmed by the operator as no-candle periods where the export matches TOS; those exact intervals are classified as verified no-bar periods rather than export omissions. Any other gap blocks MATCH. Tolerance is fixed at 0.00005, half of the V2 export's four-decimal precision. This compares the algorithm on imported TOS OHLCV bars; provider-feed parity is a separate gate.");

app.MapGet("/api/watchlists/exclusions", async (MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore store, CancellationToken ct) =>
    Results.Ok(new { count = (await store.GetAsync(ct)).Count, symbols = await store.GetAsync(ct) }))
.WithSummary("List MCC exclusion-watchlist symbols")
.WithDescription("Example response: { \"count\": 2, \"symbols\": [{ \"symbol\": \"XYZ\", \"reason\": \"User excluded\", \"updatedAtUtc\": \"2026-10-27T15:00:00Z\" }] }. This is MCC's local persisted list, not a sync to Thinkorswim.");

app.MapPost("/api/watchlists/exclusions", async (MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore store, MomentumCommandCenterV2.API.Watchlists.AddExclusionRequest request, CancellationToken ct) =>
{
    if (!IsValidSymbol(request.Symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    var entries = await store.AddAsync(request.Symbol, request.Reason, ct);
    return Results.Ok(new { added = request.Symbol.ToUpperInvariant(), count = entries.Count, symbols = entries });
})
.WithSummary("Add a symbol to MCC's exclusion watchlist")
.WithDescription("Example request: { \"symbol\": \"TTE\", \"reason\": \"Manual exclusion\" }. This prevents the symbol from qualifying once scanner integration reads this list. It does not modify a Thinkorswim watchlist.");

app.MapDelete("/api/watchlists/exclusions/{symbol}", async (string symbol, MomentumCommandCenterV2.API.Watchlists.ExclusionWatchlistStore store, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    var entries = await store.RemoveAsync(symbol, ct);
    return Results.Ok(new { removed = symbol.ToUpperInvariant(), count = entries.Count, symbols = entries });
})
.WithSummary("Remove a symbol from MCC's exclusion watchlist")
.WithDescription("Example: DELETE /api/watchlists/exclusions/TTE. This only edits MCC's local list; it does not remove anything from Thinkorswim.");

app.MapGet("/api/watchlists/pending-catalysts", async (MomentumCommandCenterV2.API.Watchlists.PendingCatalystStore store, CancellationToken ct) =>
{
    var entries = await store.GetAsync(ct);
    return Results.Ok(new { count = entries.Count, catalysts = entries });
})
.WithSummary("List pending binary catalysts")
.WithDescription("Operator-maintained list (App_Data/pending-catalysts.json, git-ignored). A listed symbol is BLOCKED from Boring Overnight READY (gate PENDING_BINARY_CATALYST) and flagged on intraday Red Zone cards. Entries never expire; remove them after the readout.");

app.MapPost("/api/watchlists/pending-catalysts", async (MomentumCommandCenterV2.API.Watchlists.PendingCatalystStore store, MomentumCommandCenterV2.API.Watchlists.AddPendingCatalystRequest request, CancellationToken ct) =>
{
    if (request is null || !IsValidSymbol(request.Symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    if (string.IsNullOrWhiteSpace(request.Event) || request.Event.Length > 200) return Results.BadRequest(new { error = "event is required (max 200 characters), for example \"Phase 3 REGAL topline\"." });
    if (string.IsNullOrWhiteSpace(request.ExpectedWindow) || request.ExpectedWindow.Length > 80) return Results.BadRequest(new { error = "expectedWindow is required (max 80 characters), as the source states it, for example \"Q4 2026\". Write \"Data not found in sources.\" if no window is published." });
    if (request.SourceUrl is { Length: > 0 } url && (url.Length > 500 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        return Results.BadRequest(new { error = "sourceUrl must be an http(s) URL of at most 500 characters." });
    if (request.Notes is { Length: > 500 }) return Results.BadRequest(new { error = "notes must be at most 500 characters." });
    var entries = await store.AddAsync(request, DateTimeOffset.UtcNow, ct);
    return Results.Ok(new { added = request.Symbol.Trim().ToUpperInvariant(), count = entries.Count, catalysts = entries });
})
.WithSummary("Add or replace a pending binary catalyst")
.WithDescription("Example request: { \"symbol\": \"SLS\", \"event\": \"Phase 3 REGAL topline\", \"expectedWindow\": \"Q4 2026\", \"sourceUrl\": \"https://...\", \"notes\": \"80th event reached 2026-10-28\" }.");

app.MapDelete("/api/watchlists/pending-catalysts/{symbol}", async (string symbol, MomentumCommandCenterV2.API.Watchlists.PendingCatalystStore store, CancellationToken ct) =>
{
    if (!IsValidSymbol(symbol)) return Results.BadRequest(new { error = "Symbol must be 1-8 letters, digits, dot, or hyphen." });
    var entries = await store.RemoveAsync(symbol, ct);
    return Results.Ok(new { removed = symbol.ToUpperInvariant(), count = entries.Count, catalysts = entries });
})
.WithSummary("Remove a pending binary catalyst (after the readout)");

static MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightDailyEvidence? ToDailyEvidence(DailyMarketMetrics? metrics) =>
    metrics is null ? null : new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightDailyEvidence(
        metrics.Provider, metrics.Feed, metrics.Adjustment, metrics.RetrievedAtUtc,
        metrics.LatestCompletedSessionTimestampUtc, metrics.DataFresh, metrics.Completeness,
        metrics.FeedCoverage, metrics.QualificationUsable, metrics.ObservedClose,
        metrics.ObservedSma20, metrics.ObservedAverageDailyVolume20);

static MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCatalystEvidence? ToCatalystEvidence(CatalystAssessment? assessment) =>
    assessment is null ? null : new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCatalystEvidence(
        assessment.Provider, assessment.Status, assessment.WindowStartUtc, assessment.WindowEndUtc,
        assessment.RetrievedAtUtc, assessment.CoverageComplete, assessment.PagesRead,
        assessment.ArticleCount, assessment.RuleSetVersion,
        assessment.Articles.Select(article => new MomentumCommandCenterV2.API.BoringOvernight.BoringOvernightCatalystArticleEvidence(
            article.Article.Id, article.Article.Headline, article.Article.PublishedAtUtc,
            article.Article.Url, article.Severity, article.Categories, article.Reason)).ToArray());

app.Run();

static bool IsValidSymbol(string symbol) =>
    !string.IsNullOrWhiteSpace(symbol) && symbol.Length <= 8 &&
    symbol.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');

static bool TryGetTimeframe(string timeframe, out TimeSpan span)
{
    span = timeframe.ToLowerInvariant() switch
    {
        "1m" => TimeSpan.FromMinutes(1),
        "5m" => TimeSpan.FromMinutes(5),
        _ => TimeSpan.Zero
    };
    return span != TimeSpan.Zero;
}

static List<DateTimeOffset> FindGaps(IReadOnlyList<MarketBar> bars, TimeSpan interval)
{
    var gaps = new List<DateTimeOffset>();
    for (var i = 1; i < bars.Count; i++)
    {
        var expected = bars[i - 1].Timestamp + interval;
        if (bars[i].Timestamp - bars[i - 1].Timestamp > interval + TimeSpan.FromSeconds(1))
            gaps.Add(expected);
    }
    return gaps;
}

/// <summary>
/// TYPE: AutoScanComparisonRequest
/// PURPOSE: Body of POST /api/scanner/auto-momentum/tos-comparison: the imported TOS watchlist symbols and file name.
/// WHEN CALLED: Sent by the Dashboard after a TOS CSV import in INTRADAY MOMENTUM.
/// </summary>
public sealed record AutoScanComparisonRequest(IReadOnlyList<string>? Symbols, string? FileName);

/// <summary>
/// TYPE: AutoScanAddRequest
/// PURPOSE: Body of POST /api/scanner/auto-momentum/added: one ticker to add to today's automatic scan.
/// WHEN CALLED: Sent by the Dashboard's 2.a "Add to scan" control.
/// </summary>
public sealed record AutoScanAddRequest(string? Symbol);

/// <summary>PURPOSE: Body of POST /api/boring-overnight/ready/watch-list. WHEN CALLED: By the Dashboard with its Top 4 or typed READY symbols.</summary>
public sealed record OvernightWatchListRequest(IReadOnlyList<string?>? Symbols, string? ScanDate = null, IReadOnlyList<string?>? TopFour = null);

/// <summary>
/// TYPE: IntradaySettingsUpdate
/// PURPOSE: Body of PUT /api/intraday/settings. OpeningEntryHoldMinutes is nullable so a missing value returns HTTP 400.
/// WHEN CALLED: Bound by the endpoint.
/// </summary>
public sealed record IntradaySettingsUpdate(int? OpeningEntryHoldMinutes);

/// <summary>
/// TYPE: ReadyWatchSoundRequest
/// PURPOSE: Body of POST /api/market-data/ready-watch/sound. Muted true silences the watcher's spoken alerts.
/// WHEN CALLED: Bound by the endpoint.
/// </summary>
public sealed record ReadyWatchSoundRequest(bool Muted);
