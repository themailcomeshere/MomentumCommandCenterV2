using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using MomentumCommandCenterV2.API.MarketData;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: OvernightWatchList
/// PURPOSE: The symbols the server-side Overnight READY watcher checks for one buy session (operator "Yes, build it",
/// 2026-12-15). The Dashboard works out the Boring Top 4 in the browser, so it hands the list to the server; the server
/// never invents symbols. A list for another session is never used.
/// WHEN CALLED: Written by POST /api/boring-overnight/ready/watch-list; read by the watcher and the status endpoint.
/// </summary>
public sealed record OvernightWatchList(string TradeDate, IReadOnlyList<string> Symbols, DateTimeOffset UpdatedAtUtc, string? ScanDate = null, IReadOnlyList<string>? TopFour = null);

/// <summary>
/// TYPE: OvernightWatchListStore
/// PURPOSE: Keeps the current watch list in one small JSON file so it survives an MCC restart inside the buy window.
/// WHEN CALLED: By the watch-list endpoints and the watcher.
/// </summary>
public sealed class OvernightWatchListStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _lock = new();
    private readonly string _path = path
        ?? Environment.GetEnvironmentVariable("MCC_OVERNIGHT_WATCH_LIST_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "overnight-watch-list.json");

    /// <summary>PURPOSE: The saved list, or null when none or the file is damaged. WHEN CALLED: Per cycle and per status request.</summary>
    public OvernightWatchList? Read()
    {
        lock (_lock)
        {
            try { return File.Exists(_path) ? JsonSerializer.Deserialize<OvernightWatchList>(File.ReadAllText(_path), JsonOptions) : null; }
            catch (Exception ex) when (ex is JsonException or IOException) { return null; }
        }
    }

    /// <summary>PURPOSE: Replaces the saved list. WHEN CALLED: When the Dashboard posts its symbols.</summary>
    public void Write(OvernightWatchList list)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.WriteAllText(_path, JsonSerializer.Serialize(list, JsonOptions));
        }
    }
}

/// <summary>
/// TYPE: OvernightWatchRules
/// PURPOSE: Pure rules of the server-side Overnight READY watcher: how a symbol list is cleaned, when the saved list
/// applies, when a symbol was checked too recently to check again, and when its 20-session capture is due.
/// WHEN CALLED: By <see cref="OvernightReadyWatcher"/>, the watch-list endpoint and unit tests.
/// </summary>
public static class OvernightWatchRules
{
    /// <summary>The most symbols the watcher checks in one cycle (the Dashboard's Top 4 plus room for typed extras).</summary>
    public const int MaxSymbols = 12;

    /// <summary>A symbol the Dashboard already evaluated this recently is not evaluated again by the watcher.</summary>
    public static readonly TimeSpan RecentEvaluation = TimeSpan.FromSeconds(100);

    /// <summary>The 20-session capture is repeated at most this often per symbol (the Dashboard captures on every pass).</summary>
    public static readonly TimeSpan CaptureEvery = TimeSpan.FromMinutes(10);

    /// <summary>
    /// METHOD: Normalize
    /// PURPOSE: Upper-cases, trims, drops blanks, invalid symbols and duplicates, and keeps at most <see cref="MaxSymbols"/>.
    /// WHEN CALLED: Before a list is saved.
    /// </summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string?>? symbols) =>
        (symbols ?? []).Select(s => (s ?? "").Trim().ToUpperInvariant())
            .Where(s => s.Length is >= 1 and <= 8 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            .Distinct().Take(MaxSymbols).ToArray();

    /// <summary>
    /// METHOD: AppliesTo
    /// PURPOSE: True when the list was made for this buy session. A list from another session is stale and never used.
    /// WHEN CALLED: Each cycle.
    /// </summary>
    public static bool AppliesTo(OvernightWatchList? list, DateOnly buySession) =>
        list is { Symbols.Count: > 0 } && list.TradeDate == buySession.ToString("yyyy-MM-dd");

    /// <summary>
    /// METHOD: PoolOf
    /// PURPOSE: The candidate pool of a watched symbol: TOP4 when the Dashboard listed it among the Top 4, else SHORTLIST;
    /// null when the Dashboard sent no Top 4 (older Dashboard), so the entry is logged untagged and never guessed.
    /// WHEN CALLED: Each time the watcher evaluates a symbol.
    /// </summary>
    public static string? PoolOf(OvernightWatchList list, string symbol) =>
        list.TopFour is null ? null
        : list.TopFour.Contains(symbol, StringComparer.OrdinalIgnoreCase) ? "TOP4" : "SHORTLIST";

    /// <summary>
    /// METHOD: ScanIsStale
    /// PURPOSE: True when the Thinkorswim scan behind the list is dated another day than the buy session (stale-scan guard,
    /// 2026-12-16). A list with no scan date is unknown, not stale.
    /// WHEN CALLED: Each cycle, before any symbol is checked.
    /// </summary>
    public static bool ScanIsStale(OvernightWatchList? list, DateOnly buySession) =>
        list?.ScanDate is { } scan && scan != buySession.ToString("yyyy-MM-dd");

    /// <summary>
    /// METHOD: RecentlyEvaluated
    /// PURPOSE: True when the shadow log already has an evaluation of the symbol inside <see cref="RecentEvaluation"/>.
    /// WHEN CALLED: Before each symbol is checked, so an open Dashboard and the watcher do not double up.
    /// </summary>
    public static bool RecentlyEvaluated(DateTimeOffset? lastEvaluatedUtc, DateTimeOffset nowUtc) =>
        lastEvaluatedUtc is { } last && nowUtc - last < RecentEvaluation;

    /// <summary>
    /// METHOD: CaptureDue
    /// PURPOSE: True when the symbol has no capture yet or the last one is at least <see cref="CaptureEvery"/> old.
    /// WHEN CALLED: Before each symbol is evaluated.
    /// </summary>
    public static bool CaptureDue(DateTimeOffset? lastCaptureUtc, DateTimeOffset nowUtc) =>
        lastCaptureUtc is null || nowUtc - lastCaptureUtc.Value >= CaptureEvery;
}

/// <summary>
/// TYPE: OvernightWatcherSymbolStatus
/// PURPOSE: What the watcher last did for one symbol.
/// WHEN CALLED: Part of <see cref="OvernightWatcherStatus"/>.
/// </summary>
public sealed record OvernightWatcherSymbolStatus(string Symbol, string Result, DateTimeOffset? CheckedAtUtc, string? Note);

/// <summary>
/// TYPE: OvernightWatcherStatus
/// PURPOSE: What the server-side Overnight READY watcher is doing, for the Dashboard line. History only: it never
/// places an order, and READY here is the same shadow-mode signal as a manual check.
/// WHEN CALLED: Returned by GET /api/boring-overnight/ready/watcher-status.
/// </summary>
public sealed record OvernightWatcherStatus(bool Enabled, string Status, string? TradeDate, IReadOnlyList<string> Symbols,
    DateTimeOffset? LastCycleUtc, IReadOnlyList<OvernightWatcherSymbolStatus> PerSymbol);

/// <summary>
/// TYPE: OvernightWatcherStatusStore
/// PURPOSE: Holds the watcher's latest status in memory.
/// WHEN CALLED: Written by the watcher; read by the status endpoint.
/// </summary>
public sealed class OvernightWatcherStatusStore
{
    private readonly object _lock = new();
    private OvernightWatcherStatus _current = new(true, "Starting.", null, [], null, []);

    /// <summary>The latest status.</summary>
    public OvernightWatcherStatus Current { get { lock (_lock) return _current; } }

    /// <summary>PURPOSE: Replaces the status. WHEN CALLED: After each cycle or state change.</summary>
    public void Set(OvernightWatcherStatus status) { lock (_lock) _current = status; }
}

/// <summary>
/// TYPE: OvernightReadyWatcher
/// PURPOSE: One cycle of the server-side Overnight READY watcher (operator "Yes, build it", 2026-12-15). While a buy
/// window is open it does what the Dashboard's "Re-check every 2 min" does, without a browser tab: for each symbol on
/// today's watch list it posts the 20-session capture and then the READY evaluation to the same two endpoints the
/// Dashboard uses, so the shadow log, qualification, exclusions, catalyst sign-offs and gates behave identically. It never
/// types a price, signs off a catalyst, makes a sound or places an order.
/// WHEN CALLED: By <see cref="OvernightReadyWatchWorker"/> every two minutes; by unit tests with a stub HttpClient.
/// </summary>
public sealed class OvernightReadyWatcher(OvernightWatchListStore lists, ReadyShadowLogStore shadowLog,
    OvernightWatcherStatusStore statusStore, Func<DateTimeOffset, MarketSessionClockSnapshot> clock)
{
    private readonly Dictionary<string, DateTimeOffset> _lastCapture = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OvernightWatcherSymbolStatus> _last = new(StringComparer.OrdinalIgnoreCase);
    private string? _stateDate;

    /// <summary>
    /// METHOD: RunCycleAsync
    /// PURPOSE: Runs one pass: nothing outside a buy window or without today's list; otherwise capture (when due) and
    /// evaluate every listed symbol that the Dashboard has not just evaluated.
    /// WHEN CALLED: Every two minutes.
    /// </summary>
    public async Task RunCycleAsync(HttpClient http, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var snapshot = clock(nowUtc);
        var windowOpen = snapshot.OvernightBuyWindowOpen || snapshot.OvernightLateBuyWindowOpen;
        var session = snapshot.OvernightBuySessionDate.ToString("yyyy-MM-dd");
        if (_stateDate != session) { _lastCapture.Clear(); _last.Clear(); _stateDate = session; }
        var list = lists.Read();
        var listed = OvernightWatchRules.AppliesTo(list, snapshot.OvernightBuySessionDate) ? list!.Symbols : [];
        if (!windowOpen)
        {
            statusStore.Set(new(true, "Waiting for the buy window (13:00-15:00 AZ in standard time)." +
                (listed.Count > 0 ? " List for " + session + ": " + string.Join(", ", listed) + "." : " No list for " + session + " yet: open the Dashboard in BORING OVERNIGHT."),
                session, listed, null, [.. _last.Values]));
            return;
        }
        if (listed.Count == 0)
        {
            statusStore.Set(new(true, "Buy window open but no watch list for " + session + ". Open the Dashboard in BORING OVERNIGHT (Use Top 4) once.",
                session, [], nowUtc, [.. _last.Values]));
            return;
        }
        if (OvernightWatchRules.ScanIsStale(list, snapshot.OvernightBuySessionDate))
        {
            statusStore.Set(new(true, "Paused: the list " + string.Join(", ", listed) + " comes from a scan dated " + list!.ScanDate + ", not " + session +
                ". Run the Overnight scan in Thinkorswim, export it, and import it; nothing is checked or logged until then.",
                session, listed, nowUtc, [.. _last.Values]));
            return;
        }

        var entries = await shadowLog.GetAllAsync(ct);
        foreach (var symbol in listed)
        {
            ct.ThrowIfCancellationRequested();
            var lastEvaluated = entries.Where(e => string.Equals(e.Symbol, symbol, StringComparison.OrdinalIgnoreCase) && e.BuySessionDate == snapshot.OvernightBuySessionDate)
                .Select(e => (DateTimeOffset?)e.EvaluatedAtUtc).DefaultIfEmpty(null).Max();
            if (OvernightWatchRules.RecentlyEvaluated(lastEvaluated, nowUtc))
            {
                _last[symbol] = new(symbol, "SKIPPED", lastEvaluated, "The Dashboard evaluated it a moment ago.");
                continue;
            }
            try
            {
                var note = "capture skipped (recent)";
                DateTimeOffset? lastCapture = _lastCapture.TryGetValue(symbol, out var captured) ? captured : null;
                if (OvernightWatchRules.CaptureDue(lastCapture, nowUtc))
                {
                    using var capture = await http.PostAsJsonAsync("/api/boring-overnight/capture-history",
                        new { symbol, providerName = "Alpaca", requiredWindow = 20 }, ct);
                    note = capture.IsSuccessStatusCode ? "capture OK" : "capture failed: HTTP " + (int)capture.StatusCode;
                    if (capture.IsSuccessStatusCode) _lastCapture[symbol] = nowUtc;
                }
                using var evaluate = await http.PostAsJsonAsync("/api/boring-overnight/ready/evaluate", new { symbol, operatorPrice = (decimal?)null, scanDate = list!.ScanDate, pool = OvernightWatchRules.PoolOf(list, symbol) }, ct);
                if (!evaluate.IsSuccessStatusCode)
                {
                    _last[symbol] = new(symbol, "ERROR", nowUtc, note + "; evaluate failed: HTTP " + (int)evaluate.StatusCode);
                    continue;
                }
                using var body = JsonDocument.Parse(await evaluate.Content.ReadAsStringAsync(ct));
                var status = body.RootElement.TryGetProperty("status", out var s) ? s.GetString() ?? "DATA?" : "DATA?";
                _last[symbol] = new(symbol, status, nowUtc, note);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                _last[symbol] = new(symbol, "ERROR", nowUtc, ex.GetType().Name + ": " + ex.Message);
            }
        }
        statusStore.Set(new(true, "Watching " + string.Join(", ", listed) + " for " + session + ". No order is ever sent.", session, listed, nowUtc, [.. _last.Values]));
    }
}

/// <summary>
/// TYPE: OvernightReadyWatchWorker
/// PURPOSE: Runs <see cref="OvernightReadyWatcher"/> every two minutes inside the host, calling this API over loopback so the
/// watcher and the Dashboard use the exact same endpoints. Disabled with BoringOvernight:ReadyWatcher:Enabled=false.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class OvernightReadyWatchWorker(OvernightReadyWatcher watcher, OvernightWatcherStatusStore status, IServer server,
    IConfiguration configuration, ILogger<OvernightReadyWatchWorker> logger) : BackgroundService
{
    /// <summary>The polling interval.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    /// <summary>PURPOSE: The loop. WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("BoringOvernight:ReadyWatcher:Enabled", true))
        {
            status.Set(new(false, "Disabled in configuration.", null, [], null, []));
            return;
        }
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            while (true)
            {
                var started = DateTimeOffset.UtcNow;
                try
                {
                    http.BaseAddress ??= LoopbackAddress();
                    await watcher.RunCycleAsync(http, started, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    status.Set(status.Current with { Status = "Last cycle failed (" + ex.GetType().Name + "); trying again in 2 minutes." });
                    logger.LogWarning(ex, "Overnight READY watcher cycle failed.");
                }
                var wait = Interval - (DateTimeOffset.UtcNow - started);
                await Task.Delay(wait > TimeSpan.FromSeconds(5) ? wait : TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// METHOD: LoopbackAddress
    /// PURPOSE: The address this API listens on, rewritten to localhost so the watcher can call it.
    /// WHEN CALLED: Once, on the first cycle.
    /// </summary>
    private Uri LoopbackAddress()
    {
        var address = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault(a => a.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            ?? configuration["MCC:SelfUrl"] ?? "http://localhost:53360";
        var uri = new Uri(address.Replace("://*", "://localhost").Replace("://+", "://localhost").Replace("://0.0.0.0", "://localhost").Replace("://[::]", "://localhost"));
        return uri;
    }
}
