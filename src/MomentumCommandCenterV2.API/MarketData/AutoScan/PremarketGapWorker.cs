using System.Text.Json;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: PremarketGapLogEntry
/// PURPOSE: The first time a symbol was seen gapping at least the threshold on one Eastern date, with the figures and the
/// newest headline at that moment. Research and audit data only; detection, never a signal.
/// WHEN CALLED: Written by <see cref="PremarketGapStore"/> when the background worker finds a new gap symbol.
/// </summary>
public sealed record PremarketGapLogEntry(string SessionDate, DateTimeOffset FirstSeenUtc, string Symbol, decimal GapPct, decimal LastPrice,
    DateTimeOffset LastTradeUtc, decimal PriorClose, string PriorCloseSource, string? Headline, string? HeadlineUrl, decimal ThresholdPct);

/// <summary>
/// TYPE: PremarketGapLatest
/// PURPOSE: The newest background gap check plus today's first-sightings, so the Dashboard can show them without calling Alpaca.
/// WHEN CALLED: Returned by GET /api/market-data/premarket-gaps/latest.
/// </summary>
public sealed record PremarketGapLatest(bool WorkerEnabled, string? WorkerStatus, DateTimeOffset? LastRunUtc, PremarketGapResult? Result,
    IReadOnlyList<PremarketGapLogEntry> TodayFirstSightings, string LogPath);

/// <summary>
/// TYPE: PremarketGapStore
/// PURPOSE: Holds the latest automatic gap result in memory and appends each new gap symbol (first sighting per Eastern date)
/// to an append-only JSONL log (default %LOCALAPPDATA%\MomentumCommandCenterV2\premarket-gap-log.jsonl, override with the
/// environment variable MCC_PREMARKET_GAP_LOG_PATH). Operator request 2026-12-02: the check must run without the operator
/// at the screen. Nothing is estimated; the log is research data only.
/// WHEN CALLED: Written by <see cref="PremarketGapWorker"/>; read by the latest and log API routes.
/// </summary>
public sealed class PremarketGapStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _lock = new();
    private readonly string _path = path
        ?? Environment.GetEnvironmentVariable("MCC_PREMARKET_GAP_LOG_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "premarket-gap-log.jsonl");
    private PremarketGapResult? _latest;
    private DateTimeOffset? _lastRun;
    private string? _status;
    private bool _enabled = true;

    /// <summary>PURPOSE: The log file location. WHEN CALLED: By the latest route so the operator can open the file.</summary>
    public string LogPath => _path;

    /// <summary>PURPOSE: Records the worker state (enabled, last status text). WHEN CALLED: By the worker each loop.</summary>
    public void SetStatus(bool enabled, string status) { lock (_lock) { _enabled = enabled; _status = status; } }

    /// <summary>
    /// METHOD: Record
    /// PURPOSE: Stores the latest result and appends every row not already logged for the result's Eastern date.
    /// WHEN CALLED: By the worker after each successful gap check. Returns the entries newly written.
    /// </summary>
    public IReadOnlyList<PremarketGapLogEntry> Record(PremarketGapResult result)
    {
        var sessionDate = AutoMomentumScanRules.EasternDate(result.AsOfUtc).ToString("yyyy-MM-dd");
        var added = new List<PremarketGapLogEntry>();
        lock (_lock)
        {
            _latest = result; _lastRun = result.AsOfUtc;
            var seen = ReadAll().Where(e => e.SessionDate == sessionDate).Select(e => e.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in result.Rows)
            {
                if (!seen.Add(row.Symbol)) continue;
                added.Add(new PremarketGapLogEntry(sessionDate, result.AsOfUtc, row.Symbol, row.GapPct, row.LastPrice, row.LastTradeUtc,
                    row.PriorClose, row.PriorCloseSource, row.Headline, row.HeadlineUrl, result.ThresholdPct));
            }
            if (added.Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                File.AppendAllText(_path, string.Concat(added.Select(e => JsonSerializer.Serialize(e, JsonOptions) + Environment.NewLine)));
            }
        }
        return added;
    }

    /// <summary>PURPOSE: Latest result, worker state and today's first sightings. WHEN CALLED: By GET .../premarket-gaps/latest.</summary>
    public PremarketGapLatest GetLatest(DateTimeOffset nowUtc)
    {
        var today = AutoMomentumScanRules.EasternDate(nowUtc).ToString("yyyy-MM-dd");
        lock (_lock) return new PremarketGapLatest(_enabled, _status, _lastRun, _latest, ReadAll().Where(e => e.SessionDate == today).ToList(), _path);
    }

    /// <summary>PURPOSE: Every logged first sighting, optionally for one Eastern date. WHEN CALLED: By GET .../premarket-gaps/log.</summary>
    public IReadOnlyList<PremarketGapLogEntry> GetLog(string? sessionDate)
    {
        lock (_lock) return ReadAll().Where(e => sessionDate is null || e.SessionDate == sessionDate).ToList();
    }

    private List<PremarketGapLogEntry> ReadAll()
    {
        var list = new List<PremarketGapLogEntry>();
        if (!File.Exists(_path)) return list;
        foreach (var line in File.ReadLines(_path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { var e = JsonSerializer.Deserialize<PremarketGapLogEntry>(line, JsonOptions); if (e is not null) list.Add(e); }
            catch (JsonException) { /* a damaged line is skipped, never repaired */ }
        }
        return list;
    }
}

/// <summary>
/// TYPE: PremarketGapWorker
/// PURPOSE: Runs the gap check automatically every MarketData:PremarketGapWatch:IntervalSeconds (default 300, minimum 120)
/// on weekdays during the pre-market window (04:00-09:30 ET; 02:00-07:30 AZ in standard time), at
/// MarketData:PremarketGapWatch:ThresholdPct (default 20, 5-100). Disabled with MarketData:PremarketGapWatch:Enabled=false.
/// Detection only; it needs MCC to be running, and it logs each new gap symbol once per day.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class PremarketGapWorker(PremarketGapWatchService service, PremarketGapStore store, IConfiguration configuration,
    ILogger<PremarketGapWorker> logger) : BackgroundService
{
    /// <summary>PURPOSE: True on Monday to Friday between 04:00 and 09:30 Eastern. WHEN CALLED: Each loop and unit tests.</summary>
    public static bool InWindow(DateTimeOffset nowUtc)
    {
        var eastern = TimeZoneInfo.ConvertTime(nowUtc, TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        return eastern.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && PremarketGapRules.SessionLabel(nowUtc) == "PRE_MARKET";
    }

    /// <summary>PURPOSE: The polling loop. WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("MarketData:PremarketGapWatch:Enabled", true)) { store.SetStatus(false, "Disabled in configuration."); return; }
        var interval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("MarketData:PremarketGapWatch:IntervalSeconds", 300), 120, 3600));
        var threshold = Math.Clamp(configuration.GetValue("MarketData:PremarketGapWatch:ThresholdPct", 20m), 5m, 100m);
        DateTimeOffset? last = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (!InWindow(now)) store.SetStatus(true, "Waiting: runs weekdays 04:00-09:30 ET (02:00-07:30 AZ in standard time).");
                else if (last is null || now - last >= interval)
                {
                    last = now;
                    var result = await service.GetAsync([], threshold, now, stoppingToken);
                    var added = store.Record(result);
                    store.SetStatus(true, $"Last check {now:HH:mm} UTC: {result.Rows.Count} gap symbol(s), {added.Count} new.");
                    if (added.Count > 0) logger.LogInformation("Pre-market gap watch: new gap symbols {Symbols}.", string.Join(", ", added.Select(a => $"{a.Symbol} {a.GapPct:+0.##;-0.##}%")));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                store.SetStatus(true, "Last check failed: " + ex.GetType().Name + ": " + ex.Message);
                logger.LogWarning(ex, "Pre-market gap watch iteration failed.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
