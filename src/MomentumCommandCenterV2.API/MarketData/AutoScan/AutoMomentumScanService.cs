using System.Text.Json;
using MomentumCommandCenterV2.API.Watchlists;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: AutoScanCandidate
/// PURPOSE: One evaluated symbol: universe facts, indicators, the five scanner results and tags.
/// WHEN CALLED: Produced by <see cref="AutoMomentumScanService.RunAsync"/>.
/// </summary>
public sealed record AutoScanCandidate(
    AutoScanUniverseRow Universe,
    AutoScanIndicators Indicators,
    IReadOnlyList<AutoScanScannerResult> Scanners,
    IReadOnlyList<string> Tags,
    int MomentumPassCount,
    bool Flagged,
    bool Excluded,
    double? LatestBarAgeSeconds,
    IReadOnlyList<string>? ChaseReasons = null,
    decimal? PercentFromOpen = null,
    AutoScanHotScore? Hot = null);

/// <summary>
/// TYPE: AutoScanRun
/// PURPOSE: One complete automatic scan run with provenance (sources, feeds, counts, timestamps).
/// WHEN CALLED: Returned by <see cref="AutoMomentumScanService.RunAsync"/> and the scan endpoints.
/// </summary>
public sealed record AutoScanRun(
    string Status,
    string? StatusDetail,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    DateOnly SessionDate,
    bool RegularSession,
    int UniverseCount,
    int EvaluatedCount,
    int FlaggedCount,
    string PriorCloseSource,
    IReadOnlyList<AutoScanSourceStatus> Sources,
    IReadOnlyList<AutoScanCandidate> Candidates,
    string Notes,
    IReadOnlyList<string>? BarSymbols = null,
    AutoScanPhaseInfo? Phase = null,
    IReadOnlyList<AutoScanMorningLeader>? MorningLeaders = null);

/// <summary>
/// TYPE: AutoScanEmailAddResult
/// PURPOSE: What happened to one ticker from a TOS alert email: ADDED (Replaced = the email ticker it pushed out, if
/// any), ALREADY_LISTED, ALREADY_SCANNED (MCC's own screeners already fetch its 5m bars), or FULL_WAITING (all 25 places
/// hold symbols MCC has not evaluated yet, or that the operator typed).
/// WHEN CALLED: Returned by <see cref="AutoMomentumScanService.AddFromEmail"/>.
/// </summary>
public sealed record AutoScanEmailAddResult(string Outcome, string? Replaced = null);

/// <summary>
/// TYPE: AutoScanComparison
/// PURPOSE: One side-by-side record: the operator's TOS watchlist import vs what MCC flagged and saw that session.
/// WHEN CALLED: Created by <see cref="AutoMomentumScanService.RecordTosComparisonAsync"/>.
/// </summary>
public sealed record AutoScanComparison(
    DateTimeOffset RecordedAtUtc,
    DateOnly SessionDate,
    string? FileName,
    IReadOnlyList<string> TosSymbols,
    IReadOnlyList<string> FlaggedByMcc,
    IReadOnlyList<string> SeenButNotFlagged,
    IReadOnlyList<string> NotInMccUniverse,
    IReadOnlyList<string> FlaggedOnlyByMcc,
    int ScanRunsThatSession);

/// <summary>
/// TYPE: AutoScanAddedSymbol
/// PURPOSE: One symbol the operator added to today's automatic-scan universe (for example from a Thinkorswim scanner
/// alert), with when it was added and how: MANUAL (the 2.a box) or TOS_EMAIL (the TOS alert email bridge).
/// WHEN CALLED: Stored and returned by the added-symbol methods of <see cref="AutoMomentumScanService"/>.
/// </summary>
public sealed record AutoScanAddedSymbol(string Symbol, DateTimeOffset AddedAtUtc, string Source = "MANUAL");

/// <summary>
/// TYPE: AutoScanAddedList
/// PURPOSE: The operator-added symbols for one Eastern session date (the file holds one session; a new date starts empty).
/// WHEN CALLED: Read and written as auto-scan-added-symbols.json; returned by the added-symbol endpoints.
/// </summary>
public sealed record AutoScanAddedList(DateOnly SessionDate, IReadOnlyList<AutoScanAddedSymbol> Symbols);

/// <summary>
/// TYPE: AutoMomentumScanService
/// PURPOSE: Runs the operator's TOS intraday scans automatically on free Alpaca data, keeps the latest result, appends a
/// compact log of each run, and records side-by-side comparisons with the operator's TOS watchlist imports.
/// Discovery only: a flagged symbol is never READY, a quote or an order instruction.
/// WHEN CALLED: By <see cref="AutoMomentumScanWorker"/> every interval during the regular session, and by the scan endpoints.
/// </summary>
public sealed class AutoMomentumScanService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly AlpacaAutoScanClient _client;
    private readonly ExclusionWatchlistStore _exclusions;
    private readonly ILogger<AutoMomentumScanService> _logger;
    private readonly string _scanLogPath;
    private readonly string _comparisonPath;
    private readonly string _addedPath;
    private readonly object _addedLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The source label for operator-added symbols in the universe and the ADDED tag on their rows.</summary>
    public const string OperatorAddedSource = "OPERATOR_ADDED";

    /// <summary>Most symbols the operator can add per session (keeps the 150-symbol bar request bounded).</summary>
    public const int MaxAddedSymbols = 25;

    /// <summary>The universe source label and tag source for Morning leaders kept in the bar request (2026-12-01).</summary>
    public const string MorningLeaderSource = "MORNING_LEADER";
    private AutoScanRun? _latest;
    private DateOnly? _leaderSession;
    private DateOnly? _floorSession;
    private readonly Dictionary<string, long> _volumeFloors = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, AutoScanLeaderSeed> _leaderBook = new(StringComparer.OrdinalIgnoreCase);
    // Daily ATR per leader for the current session (it does not change intraday); null = fewer than 15 completed sessions.
    private readonly Dictionary<string, decimal?> _leaderDailyAtr = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// PURPOSE: Creates the service; log paths default to %LOCALAPPDATA%\MomentumCommandCenterV2 (override with
    /// MCC_AUTO_SCAN_DIRECTORY for tests).
    /// WHEN CALLED: Once by dependency injection.
    /// </summary>
    public AutoMomentumScanService(AlpacaAutoScanClient client, ExclusionWatchlistStore exclusions, ILogger<AutoMomentumScanService> logger, string? directory = null,
        IReadOnlyList<string>? standingSymbols = null)
    {
        StandingSymbols = (standingSymbols ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToArray();
        _client = client;
        _exclusions = exclusions;
        _logger = logger;
        var dir = directory
            ?? Environment.GetEnvironmentVariable("MCC_AUTO_SCAN_DIRECTORY")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2");
        Directory.CreateDirectory(dir);
        _scanLogPath = Path.Combine(dir, "auto-momentum-scans.jsonl");
        _comparisonPath = Path.Combine(dir, "auto-momentum-tos-comparisons.jsonl");
        _addedPath = Path.Combine(dir, "auto-scan-added-symbols.json");
    }

    /// <summary>
    /// The operator's standing watchlist (MarketData:AutoScan:StandingSymbols): scanned every session, never counted
    /// against the added-list places.
    /// </summary>
    public IReadOnlyList<string> StandingSymbols { get; }

    /// <summary>
    /// PURPOSE: The symbols every scan includes regardless of the screeners: the standing watchlist, then today's added list.
    /// WHEN CALLED: By RunAsync and unit tests.
    /// </summary>
    public IReadOnlyList<string> AlwaysScanned(DateTimeOffset nowUtc) =>
        StandingSymbols.Concat(GetAdded(nowUtc).Symbols.Select(s => s.Symbol)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>
    /// PURPOSE: The symbols the operator added for the current Eastern session; empty on a new date or if the file is
    /// missing or unreadable.
    /// WHEN CALLED: By RunAsync and GET /api/scanner/auto-momentum/added.
    /// </summary>
    public AutoScanAddedList GetAdded(DateTimeOffset nowUtc)
    {
        var today = AutoMomentumScanRules.EasternDate(nowUtc);
        lock (_addedLock)
        {
            try
            {
                if (File.Exists(_addedPath) && JsonSerializer.Deserialize<AutoScanAddedList>(File.ReadAllText(_addedPath), Json) is { } saved && saved.SessionDate == today)
                    return saved;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not read the added-symbol list; starting empty.");
            }
            return new AutoScanAddedList(today, Array.Empty<AutoScanAddedSymbol>());
        }
    }

    /// <summary>
    /// PURPOSE: Adds one symbol to today's list (no duplicate; at most <see cref="MaxAddedSymbols"/>). When the list is
    /// full, a typed (MANUAL) symbol replaces an email-added one (see <see cref="PickReplacement"/>, unevaluated ones
    /// allowed as a last resort); typed symbols are never replaced. Throws InvalidOperationException when all places
    /// hold typed symbols.
    /// WHEN CALLED: By POST /api/scanner/auto-momentum/added (source MANUAL) and tests.
    /// </summary>
    public AutoScanAddedList AddSymbol(string symbol, DateTimeOffset nowUtc, string source = "MANUAL")
    {
        var ticker = symbol.Trim().ToUpperInvariant();
        lock (_addedLock)
        {
            var current = GetAdded(nowUtc);
            if (current.Symbols.Any(s => s.Symbol == ticker)) return current;
            var symbols = current.Symbols.ToList();
            if (symbols.Count >= MaxAddedSymbols)
            {
                var victim = PickReplacement(symbols, Latest, nowUtc, allowUnevaluated: true)
                    ?? throw new InvalidOperationException($"Today's added list is full ({MaxAddedSymbols} typed symbols). Remove one first.");
                symbols.Remove(victim);
            }
            return Save(current with { Symbols = symbols.Append(new AutoScanAddedSymbol(ticker, nowUtc, source)).ToList() });
        }
    }

    /// <summary>
    /// PURPOSE: Adds one ticker from a TOS alert email (operator decision 2026-11-30, "skip known, keep newest"): skips it
    /// when already listed or when MCC's own screeners already fetch its 5m bars; when the list is full, it replaces
    /// the email-added ticker chosen by <see cref="PickReplacement"/>, or waits (FULL_WAITING) when none is replaceable.
    /// WHEN CALLED: By the TOS alert email bridge for each ticker it reads.
    /// </summary>
    public AutoScanEmailAddResult AddFromEmail(string symbol, DateTimeOffset nowUtc)
    {
        var ticker = symbol.Trim().ToUpperInvariant();
        lock (_addedLock)
        {
            var current = GetAdded(nowUtc);
            if (current.Symbols.Any(s => s.Symbol == ticker)) return new("ALREADY_LISTED");
            var latest = Latest;
            if (ScannedByScreeners(latest, ticker, current.SessionDate)) return new("ALREADY_SCANNED");
            var symbols = current.Symbols.ToList();
            string? replaced = null;
            if (symbols.Count >= MaxAddedSymbols)
            {
                var victim = PickReplacement(symbols, latest, nowUtc, allowUnevaluated: false);
                if (victim is null) return new("FULL_WAITING");
                symbols.Remove(victim);
                replaced = victim.Symbol;
            }
            Save(current with { Symbols = symbols.Append(new AutoScanAddedSymbol(ticker, nowUtc, TosEmailSource)).ToList() });
            return new("ADDED", replaced);
        }
    }

    /// <summary>The added-list source for tickers from the TOS alert email bridge.</summary>
    public const string TosEmailSource = "TOS_EMAIL";

    /// <summary>
    /// PURPOSE: True when the latest scan of this session fetched 5m bars for the symbol because a screener (not the
    /// operator's added list) put it in the universe, so adding it would change nothing.
    /// WHEN CALLED: By <see cref="AddFromEmail"/> and unit tests.
    /// </summary>
    public static bool ScannedByScreeners(AutoScanRun? run, string symbol, DateOnly sessionDate)
    {
        if (run?.BarSymbols is null || run.SessionDate != sessionDate || !run.BarSymbols.Contains(symbol, StringComparer.OrdinalIgnoreCase)) return false;
        var candidate = run.Candidates.FirstOrDefault(c => string.Equals(c.Universe.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        return candidate is not null && candidate.Universe.Sources.Any(s => s != OperatorAddedSource);
    }

    /// <summary>
    /// PURPOSE: Chooses which email-added ticker leaves a full list. Only TOS_EMAIL entries added before now qualify, and
    /// only once a scan that started after they were added has evaluated them; among those, the oldest one MCC did not
    /// flag in that scan goes first, then the oldest flagged one. With <paramref name="allowUnevaluated"/> (a typed
    /// add), the oldest unevaluated email ticker is the last resort. Typed symbols are never chosen. Null = none.
    /// WHEN CALLED: By <see cref="AddSymbol"/>, <see cref="AddFromEmail"/> and unit tests.
    /// </summary>
    public static AutoScanAddedSymbol? PickReplacement(IReadOnlyList<AutoScanAddedSymbol> symbols, AutoScanRun? latest, DateTimeOffset nowUtc, bool allowUnevaluated)
    {
        var email = symbols.Where(s => s.Source == TosEmailSource && s.AddedAtUtc < nowUtc).OrderBy(s => s.AddedAtUtc).ToList();
        AutoScanCandidate? Evaluated(AutoScanAddedSymbol s) => latest is not null && latest.StartedAtUtc >= s.AddedAtUtc
            ? latest.Candidates.FirstOrDefault(c => string.Equals(c.Universe.Symbol, s.Symbol, StringComparison.OrdinalIgnoreCase))
            : null;
        return email.FirstOrDefault(s => Evaluated(s) is { Flagged: false })
            ?? email.FirstOrDefault(s => Evaluated(s) is { Flagged: true })
            ?? (allowUnevaluated ? email.FirstOrDefault() : null);
    }

    /// <summary>PURPOSE: Writes today's added list. WHEN CALLED: Inside the added-list lock.</summary>
    private AutoScanAddedList Save(AutoScanAddedList list)
    {
        File.WriteAllText(_addedPath, JsonSerializer.Serialize(list, Json));
        return list;
    }

    /// <summary>PURPOSE: Removes one symbol from today's list. WHEN CALLED: By DELETE /api/scanner/auto-momentum/added/{symbol}.</summary>
    public AutoScanAddedList RemoveSymbol(string symbol, DateTimeOffset nowUtc)
    {
        var ticker = symbol.Trim().ToUpperInvariant();
        lock (_addedLock)
        {
            var current = GetAdded(nowUtc);
            var next = current with { Symbols = current.Symbols.Where(s => s.Symbol != ticker).ToList() };
            File.WriteAllText(_addedPath, JsonSerializer.Serialize(next, Json));
            return next;
        }
    }

    /// <summary>
    /// PURPOSE: Adds extra symbols to a screener universe under <paramref name="source"/> (default OPERATOR_ADDED; the
    /// Morning leaders use MORNING_LEADER): a symbol already listed gets the source appended; a new one joins with no
    /// consolidated day volume (DATA?; nothing is filled in).
    /// WHEN CALLED: By RunAsync and unit tests.
    /// </summary>
    public static Dictionary<string, (long? Volume, IReadOnlyList<string> Sources)> AddOperatorSymbols(
        Dictionary<string, (long? Volume, IReadOnlyList<string> Sources)> universe, IEnumerable<string> added, string source = OperatorAddedSource)
    {
        var merged = new Dictionary<string, (long? Volume, IReadOnlyList<string> Sources)>(universe, StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in added)
        {
            merged[symbol] = merged.TryGetValue(symbol, out var existing)
                ? (existing.Volume, existing.Sources.Contains(source) ? existing.Sources : existing.Sources.Append(source).ToList())
                : (null, new[] { source });
        }
        return merged;
    }

    /// <summary>PURPOSE: The most recent completed run, or null before the first run. WHEN CALLED: By GET /api/scanner/auto-momentum.</summary>
    public AutoScanRun? Latest => Volatile.Read(ref _latest);

    /// <summary>
    /// PURPOSE: Runs one scan unless the latest run is younger than <paramref name="minimumAge"/>; concurrent callers
    /// share one run.
    /// WHEN CALLED: By the worker and by GET /api/scanner/auto-momentum?refresh=true.
    /// </summary>
    public async Task<AutoScanRun> RunIfDueAsync(TimeSpan minimumAge, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var latest = Latest;
            if (latest is not null && DateTimeOffset.UtcNow - latest.CompletedAtUtc < minimumAge) return latest;
            var run = await RunAsync(DateTimeOffset.UtcNow, ct);
            Volatile.Write(ref _latest, run);
            await AppendScanLogAsync(run, ct);
            return run;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// PURPOSE: Builds the universe, reads prices, prior closes and 5m bars, and evaluates every scanner.
    /// WHEN CALLED: By <see cref="RunIfDueAsync"/>.
    /// </summary>
    public async Task<AutoScanRun> RunAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        var sessionDate = AutoMomentumScanRules.EasternDate(nowUtc);
        var regular = AutoMomentumScanRules.IsRegularSessionBar(nowUtc);
        var phase = AutoScanPhases.For(nowUtc);
        var log = new List<AutoScanSourceStatus>();
        if (!_client.IsConfigured)
            return Empty("NOT_CONFIGURED", "Alpaca API credentials are not configured on the server.", nowUtc, sessionDate, regular, log) with { Phase = phase };

        try
        {
            // 1. Universe from the free screeners (consolidated volume / % change lists).
            var byVolume = await _client.GetMostActivesAsync("volume", 100, log, ct);
            var byTrades = await _client.GetMostActivesAsync("trades", 100, log, ct);
            var gainers = await _client.GetGainersAsync(50, log, ct);
            // 2026-11-30: symbols the operator added today (e.g. from a TOS scanner alert) are always scanned.
            // 2026-12-01: Morning leaders stay in the universe after they drop off the screeners (Intraday-Phase-Plan).
            var leaderSeeds = AutoScanPhases.Top(await LeaderBookAsync(sessionDate, ct));
            var universe = AddOperatorSymbols(
                AddOperatorSymbols(MergeUniverse(byVolume, byTrades, gainers), AlwaysScanned(nowUtc)),
                leaderSeeds.Select(s => s.Symbol), MorningLeaderSource);
            if (universe.Count == 0)
                return Empty("NO_UNIVERSE", "Every screener request failed or returned no symbols. See sources.", nowUtc, sessionDate, regular, log);

            var symbols = universe.Keys.OrderBy(s => s, StringComparer.Ordinal).ToArray();

            // 2. Live price (IEX latest trade) and prior completed close.
            var snapshots = await _client.GetIexLatestTradesAsync(symbols, log, ct);
            IReadOnlyDictionary<string, decimal> priorSip = new Dictionary<string, decimal>();
            if (_client.UsesDelayedSipDaily)
                priorSip = await _client.GetPriorSipClosesAsync(symbols, sessionDate, nowUtc, log, ct);
            var priorSource = _client.UsesDelayedSipDaily ? "Alpaca SIP Daily (delayed ≥16 min, completed sessions)" : "IEX previous daily bar (partial exchange; diagnostic)";

            var rows = symbols.Select(symbol =>
            {
                var u = universe[symbol];
                snapshots.TryGetValue(symbol, out var snap);
                decimal? prior = priorSip.TryGetValue(symbol, out var p) ? p : null;
                var priorLabel = prior is not null ? "sip_delayed_daily" : null;
                if (prior is null && !_client.UsesDelayedSipDaily && snap?.IexPreviousClose is not null) { prior = snap.IexPreviousClose; priorLabel = "iex_prev_daily"; }
                var last = snap?.LastPrice;
                decimal? pct = last is not null && prior is > 0m ? Math.Round((last.Value / prior.Value - 1m) * 100m, 2) : null;
                return new AutoScanUniverseRow(symbol, last, last is null ? null : "iex_latest_trade", u.Volume, prior, priorLabel, pct, u.Sources);
            }).ToList();

            // 2b. 2026-12-14: symbols with no screener volume (Top Gainers only, or added) get a delayed-SIP lower bound.
            // A floor already at the largest minimum (500,000) is not requested again that session.
            if (_client.UsesDelayedSipDayVolume)
            {
                if (_floorSession != sessionDate) { _volumeFloors.Clear(); _floorSession = sessionDate; }
                var need = rows.Where(r => r.ConsolidatedDayVolume is null && r.LastPrice is >= 3m and <= 501m &&
                                           _volumeFloors.GetValueOrDefault(r.Symbol) < 500_000)
                    .Select(r => r.Symbol).ToList();
                if (need.Count > 0)
                    try
                    {
                        foreach (var (symbol, floor) in await _client.GetDelayedSipVolumeFloorsAsync(need, sessionDate, nowUtc, log, ct))
                            _volumeFloors[symbol] = floor;
                    }
                    catch (HttpRequestException ex)
                    {
                        // Volume stays unknown; the scan itself still completes.
                        log.Add(new AutoScanSourceStatus("day volume floor (5m bars)", "sip (delayed ≥16 min)", null, false, 0, ex.Message));
                    }
                rows = rows.Select(r => r.ConsolidatedDayVolume is null && _volumeFloors.TryGetValue(r.Symbol, out var floor)
                    ? r with { DayVolumeFloor = floor } : r).ToList();
            }

            // 3. 5m IEX bars for symbols whose live price is inside the widest scan price range ($3–$501).
            // Operator-added symbols go first so the 150-symbol cap never drops them, then Morning leaders (at most 20,
            // 2026-12-01). The rest follow by consolidated day volume (2026-11-30; was alphabetical, so a full added
            // list cut the end of the alphabet).
            var barSymbols = rows.Where(r => r.LastPrice is >= 3m and <= 501m)
                .OrderByDescending(r => r.Sources.Contains(OperatorAddedSource))
                .ThenByDescending(r => r.Sources.Contains(MorningLeaderSource))
                .ThenByDescending(r => r.ConsolidatedDayVolume ?? -1)
                .ThenBy(r => r.Symbol, StringComparer.Ordinal)
                .Select(r => r.Symbol).Take(150).ToArray();
            var bars = barSymbols.Length == 0
                ? new Dictionary<string, List<AutoScanBar>>()
                : await _client.GetIexFiveMinuteBarsAsync(barSymbols, nowUtc.AddDays(-6), nowUtc, log, ct);

            // 4. Exclusion watchlist (hard block).
            HashSet<string> excluded;
            try { excluded = (await _exclusions.GetAsync(ct)).Select(e => e.Symbol.Trim().ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                log.Add(new AutoScanSourceStatus("exclusion watchlist", "local", null, false, 0, ex.Message));
            }

            var candidates = Rank(rows.Select(row => Evaluate(row, bars.TryGetValue(row.Symbol, out var list) ? list : new List<AutoScanBar>(), excluded.Contains(row.Symbol), nowUtc)));

            // 5. Morning leaders (2026-12-01): collected during the opening drive, measured on IEX 1m bars after it.
            var leaders = await MorningLeadersAsync(phase, sessionDate, candidates, nowUtc, log, ct);

            var status = log.Any(s => !s.Ok) ? "COMPLETED_WITH_SOURCE_ERRORS" : "COMPLETED";
            return new AutoScanRun(status, regular ? null : "Outside the regular session: bars are from the last session, so results are stale.",
                nowUtc, DateTimeOffset.UtcNow, sessionDate, regular, rows.Count, barSymbols.Length, candidates.Count(c => c.Flagged),
                priorSource, log, candidates, Notes, barSymbols, phase, leaders);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "Automatic momentum scan failed.");
            return Empty("FAILED", $"{ex.GetType().Name}: {ex.Message}", nowUtc, sessionDate, regular, log) with { Phase = phase };
        }
    }

    /// <summary>
    /// PURPOSE: Today's Morning leaders book; on the first call of a new Eastern session (or after a restart) it is
    /// rebuilt from today's scan-log lines, so leaders survive an MCC restart.
    /// WHEN CALLED: Once per scan run by <see cref="RunAsync"/> (runs are serialised by the run gate).
    /// </summary>
    private async Task<Dictionary<string, AutoScanLeaderSeed>> LeaderBookAsync(DateOnly sessionDate, CancellationToken ct)
    {
        if (_leaderSession == sessionDate) return _leaderBook;
        Dictionary<string, AutoScanLeaderSeed> book;
        try { book = AutoScanPhases.FromLog(await ReadScanLogAsync(ct), sessionDate); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read the scan log to rebuild the Morning leaders; starting empty.");
            book = new Dictionary<string, AutoScanLeaderSeed>(StringComparer.OrdinalIgnoreCase);
        }
        _leaderBook = book;
        _leaderSession = sessionDate;
        _leaderDailyAtr.Clear();
        return book;
    }

    /// <summary>
    /// PURPOSE: Updates the book from this run's flagged candidates during the opening drive, then returns the top
    /// leaders: measured on IEX 1m bars after the opening drive (one request for all leaders), FORMING / NOT MEASURED otherwise.
    /// WHEN CALLED: Once per scan run by <see cref="RunAsync"/>.
    /// </summary>
    private async Task<IReadOnlyList<AutoScanMorningLeader>> MorningLeadersAsync(AutoScanPhaseInfo phase, DateOnly sessionDate,
        IReadOnlyList<AutoScanCandidate> candidates, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        var book = await LeaderBookAsync(sessionDate, ct);
        if (phase.Code == AutoScanPhases.OpeningDrive)
            AutoScanPhases.Absorb(book, candidates.Where(c => c.Flagged).Select(c => (c.Universe.Symbol, c.PercentFromOpen)), nowUtc);
        var top = AutoScanPhases.Top(book);
        if (top.Count == 0) return Array.Empty<AutoScanMorningLeader>();
        if (!AutoScanPhases.MeasuresLeaders(phase.Code)) return top.Select(s => AutoScanPhases.Unmeasured(s, phase.Code)).ToList();
        var open = AutoScanPhases.EasternUtc(sessionDate.ToDateTime(TimeOnly.MinValue), new TimeSpan(9, 30, 0));
        IReadOnlyDictionary<string, List<AutoScanBar>> bars;
        try { bars = await _client.GetIexOneMinuteBarsAsync(top.Select(s => s.Symbol).ToList(), open, nowUtc, log, ct); }
        catch (HttpRequestException ex)
        {
            // The leaders read DATA? (no bars); the scan itself still completes.
            log.Add(new AutoScanSourceStatus("1m bars (Morning leaders)", "iex", null, false, 0, ex.Message));
            bars = new Dictionary<string, List<AutoScanBar>>();
        }
        await EnsureLeaderDailyAtrAsync(top.Select(s => s.Symbol).ToList(), sessionDate, nowUtc, log, ct);
        return top.Select(s => AutoScanPhases.Measure(s, bars.TryGetValue(s.Symbol, out var list) ? list : new List<AutoScanBar>(), nowUtc,
            _leaderDailyAtr.GetValueOrDefault(s.Symbol))).ToList();
    }

    /// <summary>
    /// PURPOSE: Fills the Daily ATR cache for leaders not yet in it (one delayed-SIP Daily request for all of them). A
    /// failed request leaves them uncached so the next run retries; without delayed-SIP Daily the value stays unknown.
    /// WHEN CALLED: Each run that measures leaders, by <see cref="MorningLeadersAsync"/>.
    /// </summary>
    private async Task EnsureLeaderDailyAtrAsync(IReadOnlyList<string> symbols, DateOnly sessionDate, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        if (!_client.UsesDelayedSipDaily) return;
        var missing = symbols.Where(s => !_leaderDailyAtr.ContainsKey(s)).ToList();
        if (missing.Count == 0) return;
        try
        {
            var daily = await _client.GetSipDailyBarsAsync(missing, sessionDate, nowUtc, log, ct);
            foreach (var symbol in missing)
                if (daily.TryGetValue(symbol, out var list)) _leaderDailyAtr[symbol] = AutoScanPhases.DailyAtr14(list, sessionDate);
        }
        catch (HttpRequestException ex)
        {
            log.Add(new AutoScanSourceStatus("Daily bars (Morning leaders)", "sip (delayed ≥16 min)", null, false, 0, ex.Message));
        }
    }

    /// <summary>
    /// PURPOSE: Orders candidates: flagged first; then not a chase (2026-11-18: gap fading or 10% off the high rank
    /// after every fresh candidate); then 5m scans passed; then scan D; then % move since today's open;
    /// then % change vs the prior close; then symbol.
    /// WHEN CALLED: By RunAsync and unit tests.
    /// </summary>
    public static List<AutoScanCandidate> Rank(IEnumerable<AutoScanCandidate> candidates) => candidates
        .OrderByDescending(c => c.Flagged)
        .ThenBy(c => c.ChaseReasons is { Count: > 0 })
        .ThenByDescending(c => c.MomentumPassCount)
        .ThenByDescending(c => c.Scanners.Any(s => s.Code == AutoMomentumScanRules.MarketMovers && s.Result == "PASS"))
        .ThenByDescending(c => c.PercentFromOpen ?? decimal.MinValue)
        .ThenByDescending(c => c.Universe.PercentChange ?? decimal.MinValue)
        .ThenBy(c => c.Universe.Symbol, StringComparer.Ordinal)
        .ToList();

    /// <summary>
    /// PURPOSE: Evaluates one universe row against its bars. Flagged = passes at least one scan (1, 2A, 2B, Pivot or D),
    /// is not excluded and has a completed bar from the current session that closed within the last 10 minutes.
    /// WHEN CALLED: By <see cref="RunAsync"/> and unit tests.
    /// </summary>
    public static AutoScanCandidate Evaluate(AutoScanUniverseRow row, IReadOnlyList<AutoScanBar> bars, bool excluded, DateTimeOffset nowUtc)
    {
        var indicators = AutoMomentumScanRules.ComputeIndicators(bars);
        var scanners = AutoMomentumScanRules.EvaluateScanners(row, indicators);
        var tags = AutoMomentumScanRules.Tags(scanners, indicators).ToList();
        double? age = indicators.LatestBarTimestamp is null ? null : (nowUtc - (indicators.LatestBarTimestamp.Value + TimeSpan.FromMinutes(5))).TotalSeconds;
        var fresh = age is not null && age <= 600 && indicators.LatestBarTimestamp is not null &&
                    AutoMomentumScanRules.EasternDate(indicators.LatestBarTimestamp.Value) == AutoMomentumScanRules.EasternDate(nowUtc);
        if (row.Sources.Contains(OperatorAddedSource)) tags.Add("ADDED");
        if (row.Sources.Contains(MorningLeaderSource)) tags.Add("LEADER");
        if (!fresh) tags.Add("STALE_BARS");
        if (excluded) tags.Add("EXCLUDED_WATCHLIST");
        var passCount = AutoMomentumScanRules.MomentumPassCount(scanners);
        var anyPass = scanners.Any(s => s.Result == "PASS");
        var chase = AutoMomentumScanRules.ChaseReasons(row, indicators);
        if (chase.Count > 0) tags.Add("CHASE");
        tags.AddRange(chase);
        return new AutoScanCandidate(row, indicators, scanners, tags, passCount, anyPass && fresh && !excluded, excluded, age,
            chase, AutoMomentumScanRules.PercentFromOpen(row, indicators), AutoMomentumScanRules.HotScore(row, indicators));
    }

    /// <summary>
    /// PURPOSE: Merges the three screener lists into one universe keyed by symbol, keeping the consolidated volume and
    /// the list names each symbol came from.
    /// WHEN CALLED: By <see cref="RunAsync"/> and unit tests.
    /// </summary>
    public static Dictionary<string, (long? Volume, IReadOnlyList<string> Sources)> MergeUniverse(
        IReadOnlyList<AutoScanScreenerRow> byVolume, IReadOnlyList<AutoScanScreenerRow> byTrades, IReadOnlyList<AutoScanScreenerRow> gainers)
    {
        var volume = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Add(IEnumerable<AutoScanScreenerRow> list, string name)
        {
            foreach (var row in list)
            {
                if (!sources.TryGetValue(row.Symbol, out var s)) sources[row.Symbol] = s = new List<string>();
                if (!s.Contains(name)) s.Add(name);
                if (row.Volume is not null) volume[row.Symbol] = row.Volume;
                else volume.TryAdd(row.Symbol, null);
            }
        }
        Add(byVolume, "MOST_ACTIVE_VOLUME");
        Add(byTrades, "MOST_ACTIVE_TRADES");
        Add(gainers, "TOP_GAINERS");
        return sources.ToDictionary(p => p.Key, p => (volume.GetValueOrDefault(p.Key), (IReadOnlyList<string>)p.Value), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// PURPOSE: Compares the operator's TOS watchlist symbols with every symbol MCC flagged or saw during that session
    /// (from the scan log), then appends the comparison.
    /// WHEN CALLED: By POST /api/scanner/auto-momentum/tos-comparison when the operator imports a TOS CSV in INTRADAY MOMENTUM.
    /// </summary>
    public async Task<AutoScanComparison> RecordTosComparisonAsync(IReadOnlyList<string> tosSymbols, string? fileName, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var sessionDate = AutoMomentumScanRules.EasternDate(nowUtc);
        var runs = (await ReadScanLogAsync(ct)).Where(r => r.SessionDate == sessionDate).ToList();
        var comparison = Compare(tosSymbols, runs, sessionDate, fileName, nowUtc);
        await AppendLineAsync(_comparisonPath, JsonSerializer.Serialize(comparison, Json), ct);
        return comparison;
    }

    /// <summary>
    /// PURPOSE: Pure comparison of TOS symbols with logged scan runs from one session.
    /// WHEN CALLED: By <see cref="RecordTosComparisonAsync"/> and unit tests.
    /// </summary>
    public static AutoScanComparison Compare(IReadOnlyList<string> tosSymbols, IReadOnlyList<AutoScanLogEntry> runs, DateOnly sessionDate, string? fileName, DateTimeOffset nowUtc)
    {
        var tos = tosSymbols.Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        var flagged = runs.SelectMany(r => r.Flagged).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = runs.SelectMany(r => r.Universe).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tosSet = tos.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new AutoScanComparison(
            nowUtc, sessionDate, fileName, tos,
            tos.Where(flagged.Contains).ToList(),
            tos.Where(s => !flagged.Contains(s) && seen.Contains(s)).ToList(),
            tos.Where(s => !seen.Contains(s)).ToList(),
            flagged.Where(s => !tosSet.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList(),
            runs.Count);
    }

    /// <summary>
    /// PURPOSE: Returns the latest comparison per session (most recent first) for the side-by-side report.
    /// WHEN CALLED: By GET /api/scanner/auto-momentum/tos-comparison.
    /// </summary>
    public async Task<IReadOnlyList<AutoScanComparison>> GetComparisonReportAsync(CancellationToken ct)
    {
        if (!File.Exists(_comparisonPath)) return Array.Empty<AutoScanComparison>();
        var items = new List<AutoScanComparison>();
        foreach (var line in await File.ReadAllLinesAsync(_comparisonPath, ct))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<AutoScanComparison>(line, Json) is { } c) items.Add(c); }
            catch (JsonException) { /* a damaged line is skipped, never repaired */ }
        }
        return items.GroupBy(c => c.SessionDate).Select(g => g.OrderBy(c => c.RecordedAtUtc).Last())
            .OrderByDescending(c => c.SessionDate).ToList();
    }

    /// <summary>PURPOSE: Reads the compact scan log. WHEN CALLED: By the comparison.</summary>
    public async Task<IReadOnlyList<AutoScanLogEntry>> ReadScanLogAsync(CancellationToken ct)
    {
        if (!File.Exists(_scanLogPath)) return Array.Empty<AutoScanLogEntry>();
        var items = new List<AutoScanLogEntry>();
        foreach (var line in await File.ReadAllLinesAsync(_scanLogPath, ct))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<AutoScanLogEntry>(line, Json) is { } e) items.Add(e); }
            catch (JsonException) { /* skipped */ }
        }
        return items;
    }

    /// <summary>PURPOSE: Appends one compact line per completed run. WHEN CALLED: After every run.</summary>
    private async Task AppendScanLogAsync(AutoScanRun run, CancellationToken ct)
    {
        if (run.Candidates.Count == 0) return;
        var entry = new AutoScanLogEntry(run.CompletedAtUtc, run.SessionDate, run.RegularSession, run.Status,
            run.Candidates.Select(c => c.Universe.Symbol).ToList(),
            run.Candidates.Where(c => c.Flagged).Select(c => c.Universe.Symbol).ToList(),
            run.Candidates.Where(c => c.Flagged).ToDictionary(c => c.Universe.Symbol, c => string.Join(' ', c.Tags)),
            run.Candidates.Where(c => c.Flagged && c.Hot is not null).ToDictionary(c => c.Universe.Symbol, HotLog),
            run.Phase?.Code,
            LeaderLog(run.MorningLeaders));
        await AppendLineAsync(_scanLogPath, JsonSerializer.Serialize(entry, Json), ct);
    }

    /// <summary>
    /// PURPOSE: The signed 1m distance from VWAP in ATR per measured Morning leader (null = DATA?); null when no leader
    /// was measured in this run (opening drive, outside the session, or no leaders).
    /// WHEN CALLED: By AppendScanLogAsync and tests.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal?>? LeaderLog(IReadOnlyList<AutoScanMorningLeader>? leaders)
    {
        var measured = (leaders ?? Array.Empty<AutoScanMorningLeader>()).Where(l => l.Status is not ("FORMING" or "NOT MEASURED")).ToList();
        return measured.Count == 0 ? null : measured.ToDictionary(l => l.Symbol, l => l.ExtensionAtr);
    }

    /// <summary>PURPOSE: The compact Hot score log record for one candidate. WHEN CALLED: By AppendScanLogAsync and tests.</summary>
    public static AutoScanHotLog HotLog(AutoScanCandidate c)
    {
        decimal? Value(string key) => c.Hot?.Components.FirstOrDefault(x => x.Key == key)?.Value;
        return new AutoScanHotLog(c.Hot?.Version ?? AutoMomentumScanRules.HotVersion, c.Hot?.Score, c.Universe.LastPrice ?? c.Indicators.Close,
            Value("rvol"), Value("fromOpen"), c.Universe.PercentChange, c.Universe.ConsolidatedDayVolume);
    }

    /// <summary>PURPOSE: Appends one line to a JSONL file. WHEN CALLED: By the log writers.</summary>
    private static async Task AppendLineAsync(string path, string line, CancellationToken ct) =>
        await File.AppendAllTextAsync(path, line + Environment.NewLine, ct);

    /// <summary>PURPOSE: Builds a run with no candidates. WHEN CALLED: On configuration or source failure.</summary>
    private static AutoScanRun Empty(string status, string detail, DateTimeOffset now, DateOnly session, bool regular, IReadOnlyList<AutoScanSourceStatus> log) =>
        new(status, detail, now, DateTimeOffset.UtcNow, session, regular, 0, 0, 0, "none", log, Array.Empty<AutoScanCandidate>(), Notes);

    private const string Notes =
        "Discovery only, not READY or an order instruction. Thresholds are the operator's TOS scans as written (docs/Scanners). " +
        "Universe = Alpaca most-actives (volume, trades; top 100 each) + top 50 gainers + symbols the operator added today (ADDED; their day volume is DATA? unless a screener lists them) + today's Morning leaders (LEADER: flagged 09:30–10:30 ET, top 20 by peak % from open): other stocks are not scanned. " +
        "Morning leader distance = (1m close − session VWAP) ÷ SMA(true range, 14) on IEX 1m bars, the READY 1M extension formula; display only. Phase breakpoints (10:30, 12:30, 15:00 ET) come from a 2026-12-01 analysis of 3–20 sessions (moderate evidence)." +
        "Day volume is consolidated (screener); bar volume conditions use IEX 5m bars and are approximate (IEX_VOLUME_APPROX). " +
        "Only completed 5m bars are used; Thinkorswim also evaluates the forming bar. All five scans use 5m bars (Scanner 1 confirmed by the operator 2026-11-16).";
}

/// <summary>
/// TYPE: AutoScanLogEntry
/// PURPOSE: Compact JSONL record of one scan run: every symbol evaluated and the flagged symbols with their tags.
/// Since 2026-12-01 also the intraday phase code (<see cref="AutoScanPhases"/>) and each measured Morning leader's
/// signed 1m distance from VWAP in ATR; older lines read back with both null.
/// WHEN CALLED: Written after each run; read for TOS comparisons and to rebuild the Morning leaders after a restart.
/// </summary>
public sealed record AutoScanLogEntry(
    DateTimeOffset CompletedAtUtc,
    DateOnly SessionDate,
    bool RegularSession,
    string Status,
    IReadOnlyList<string> Universe,
    IReadOnlyList<string> Flagged,
    IReadOnlyDictionary<string, string> FlaggedTags,
    IReadOnlyDictionary<string, AutoScanHotLog>? FlaggedHot = null,
    string? Phase = null,
    IReadOnlyDictionary<string, decimal?>? LeaderExtension = null);

/// <summary>
/// TYPE: AutoScanHotLog
/// PURPOSE: The Hot score of one flagged symbol at one scan run, with its inputs and the price at that moment, so the
/// score can later be compared with what the price did next (calibration before any reordering). Lines written before
/// 2026-11-30 have no FlaggedHot and read back as null.
/// WHEN CALLED: Written by AutoMomentumScanService after each run.
/// </summary>
public sealed record AutoScanHotLog(string Version, int? Score, decimal? Price, decimal? Rvol, decimal? FromOpen, decimal? PercentChange, long? DayVolume);

/// <summary>
/// TYPE: AutoMomentumScanWorker
/// PURPOSE: Runs the automatic scan every MarketData:AutoScan:IntervalSeconds (default 120, minimum 60) during the
/// regular session (09:30–16:00 ET; 07:30–14:00 AZ in standard time). Disabled with MarketData:AutoScan:Enabled=false.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class AutoMomentumScanWorker(AutoMomentumScanService service, IConfiguration configuration, ILogger<AutoMomentumScanWorker> logger) : BackgroundService
{
    /// <summary>PURPOSE: The polling loop. WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("MarketData:AutoScan:Enabled", true)) return;
        var interval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("MarketData:AutoScan:IntervalSeconds", 120), 60, 3600));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (AutoMomentumScanRules.IsRegularSessionBar(DateTimeOffset.UtcNow))
                    await service.RunIfDueAsync(interval - TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Automatic momentum scan worker iteration failed.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
