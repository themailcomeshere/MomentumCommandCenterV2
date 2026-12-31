using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MomentumCommandCenterV2.API.MarketData;

/// <summary>
/// PURPOSE: Append-only local persistence for raw provider OHLCV observations.
/// WHEN CALLED: The API receives provider bars during comparisons or brief generation.
/// IMPORTANT: Identical observations are idempotent; changed values are appended as corrections.
/// The latest version of every row is indexed in memory (CompactMarketBarIndex) so reads do not rescan the JSONL file.
/// </summary>
public sealed class JsonlMarketBarObservationStore : IMarketBarObservationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MomentumCommandCenterV2", "market-bars.jsonl");

    private const int LoadBatchLines = 8192;
    private readonly CompactMarketBarIndex _index = new();
    private volatile bool _loaded;
    private long _indexLoadCount;
    private long _lastIndexLoadElapsedTicks;
    private long _indexedUniqueKeyCount;
    private long _lastIndexLoadFileBytes;
    private long _lastIndexLoadLinesRead;
    private long _lastIndexLoadDeserializeTicks;
    private long _lastIndexLoadIndexTicks;
    private long _lastIndexLoadReadTicks;
    private long _lastIndexLoadOpenTicks;
    private long _lastIndexLoadGateWaitTicks;
    private string _lastIndexLoadTrigger = "NOT_LOADED";
    private DateTimeOffset? _lastIndexLoadCompletedAtUtc;

    /// <summary>Snapshot of the one-time JSONL index rebuild for runtime diagnostics.</summary>
    public JsonlMarketBarObservationStoreDiagnostics GetDiagnostics() => new(
        _loaded,
        Interlocked.Read(ref _indexLoadCount),
        TimeSpan.FromTicks(Interlocked.Read(ref _lastIndexLoadElapsedTicks)).TotalMilliseconds,
        Interlocked.Read(ref _indexedUniqueKeyCount),
        Interlocked.Read(ref _lastIndexLoadFileBytes),
        Interlocked.Read(ref _lastIndexLoadLinesRead),
        TimeSpan.FromTicks(Interlocked.Read(ref _lastIndexLoadDeserializeTicks)).TotalMilliseconds,
        TimeSpan.FromTicks(Interlocked.Read(ref _lastIndexLoadIndexTicks)).TotalMilliseconds,
        TimeSpan.FromTicks(Interlocked.Read(ref _lastIndexLoadReadTicks)).TotalMilliseconds,
        TimeSpan.FromTicks(Interlocked.Read(ref _lastIndexLoadOpenTicks)).TotalMilliseconds,
        TimeSpan.FromTicks(Interlocked.Read(ref _lastIndexLoadGateWaitTicks)).TotalMilliseconds,
        Volatile.Read(ref _lastIndexLoadTrigger),
        _lastIndexLoadCompletedAtUtc);

    /// <summary>
    /// PURPOSE: Build the in-memory index before any request needs it.
    /// WHEN CALLED: Once at API startup by JsonlMarketBarIndexWarmupService. Requests that arrive while
    /// the build is running wait on the same gate (reported as gate wait); none triggers a second build.
    /// </summary>
    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        var gateWait = Stopwatch.StartNew();
        await _gate.WaitAsync(cancellationToken);
        gateWait.Stop();
        try { await EnsureIndexLoadedAsync(cancellationToken, gateWait.Elapsed, "STARTUP_WARMUP"); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// PURPOSE: Store bars while deduplicating identical source observations and retaining corrections.
    /// WHEN CALLED: A provider response is received by an API request.
    /// </summary>
    public async Task<int> AppendAsync(IReadOnlyCollection<MarketBar> bars, CancellationToken cancellationToken)
    {
        if (bars.Count == 0) return 0;
        var gateWait = Stopwatch.StartNew();
        await _gate.WaitAsync(cancellationToken);
        gateWait.Stop();
        try
        {
            await EnsureIndexLoadedAsync(cancellationToken, gateWait.Elapsed, "APPEND");
            // Validate the entire batch before opening the append stream. A malformed later
            // bar must not leave a partially written batch of otherwise valid observations.
            foreach (var bar in bars) Validate(bar);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var appended = 0;
            await using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read,
                16 * 1024, FileOptions.Asynchronous);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            foreach (var bar in bars)
            {
                var normalized = bar with { Symbol = bar.Symbol.ToUpperInvariant(), Timeframe = NormalizeTimeframe(bar.Timeframe) };
                var observation = new MarketBarObservation(
                    Guid.NewGuid().ToString("N"),
                    DateTimeOffset.UtcNow,
                    normalized.Provider,
                    normalized.Symbol,
                    normalized.Timestamp,
                    normalized,
                    Hash(normalized),
                    null);
                var packed = Pack(observation);
                if (_index.TryGetLatest(packed, out var previousId, out var sameContent))
                {
                    if (sameContent) continue;
                    observation = observation with { SupersedesObservationId = previousId };
                    packed = Pack(observation);
                }

                await writer.WriteLineAsync(JsonSerializer.Serialize(observation, JsonOptions).AsMemory(), cancellationToken);
                Index(packed);
                appended++;
            }
            await writer.FlushAsync(cancellationToken);
            return appended;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// PURPOSE: Read the latest retained observation for each source bar in a requested window.
    /// WHEN CALLED: A consumer needs source-backed historical bars for analysis.
    /// IMPORTANT: Corrections remain in JSONL; this query returns the latest version per provider/symbol/timestamp.
    /// The JSONL history is loaded once per process; subsequent reads use the symbol index in memory.
    /// </summary>
    public async Task<IReadOnlyList<MarketBarObservation>> GetLatestAsync(
        string symbol,
        string? provider,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int limit,
        CancellationToken cancellationToken,
        string? timeframe = null,
        string? feed = null)
    {
        if (string.IsNullOrWhiteSpace(symbol))
            throw new ArgumentException("Symbol is required.", nameof(symbol));
        if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || fromUtc > toUtc)
            throw new ArgumentException("fromUtc and toUtc must be UTC timestamps and fromUtc must not exceed toUtc.");
        if (limit is < 1 or > 10000)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be 1–10000.");

        var normalizedSymbol = symbol.Trim().ToUpperInvariant();
        var normalizedProvider = string.IsNullOrWhiteSpace(provider) ? null : provider.Trim();
        var normalizedTimeframe = timeframe is null ? null : NormalizeTimeframe(timeframe);
        var normalizedFeed = string.IsNullOrWhiteSpace(feed) ? null : feed.Trim();

        var gateWait = Stopwatch.StartNew();
        await _gate.WaitAsync(cancellationToken);
        gateWait.Stop();
        try
        {
            await EnsureIndexLoadedAsync(cancellationToken, gateWait.Elapsed, "READ");
            return _index.Query(normalizedSymbol, normalizedProvider, normalizedTimeframe, normalizedFeed, fromUtc, toUtc, limit);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// PURPOSE: Rebuild the in-memory latest-observation and symbol indexes from append-only JSONL.
    /// WHEN CALLED: The first read or append after process start.
    /// IMPORTANT: This is the only full-file scan in a process lifetime.
    /// </summary>
    private Task EnsureIndexLoadedAsync(CancellationToken cancellationToken, TimeSpan gateWait, string trigger)
    {
        if (_loaded) return Task.CompletedTask;
        var stopwatch = Stopwatch.StartNew();
        long fileBytes = 0;
        long linesRead = 0;
        long readTicks = 0;
        long deserializeTicks = 0;
        long indexTicks = 0;
        long openTicks = 0;
        if (File.Exists(_path))
        {
            // Synchronous sequential read with a 1 MiB buffer. The previous ReadLineAsync loop over a
            // non-asynchronous FileStream issued one thread-pool hop per 4 KiB buffer, which is the
            // overhead not covered by the deserialize/index stage timings. Stage timings use raw
            // Stopwatch timestamps to avoid two allocations per line.
            var openStart = Stopwatch.GetTimestamp();
            fileBytes = new FileInfo(_path).Length;
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                1 << 20, FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, new UTF8Encoding(false), true, 1 << 20);
            openTicks = Stopwatch.GetTimestamp() - openStart;
            var lines = new string[LoadBatchLines];
            var parsed = new CompactMarketBarIndex.Packed?[LoadBatchLines];
            var endOfFile = false;
            while (!endOfFile)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var readStart = Stopwatch.GetTimestamp();
                var count = 0;
                while (count < LoadBatchLines)
                {
                    var line = reader.ReadLine();
                    if (line is null) { endOfFile = true; break; }
                    lines[count++] = line;
                }
                var deserializeStart = Stopwatch.GetTimestamp();
                readTicks += deserializeStart - readStart;
                linesRead += count;
                ParseBatch(lines, parsed, count);
                var indexStart = Stopwatch.GetTimestamp();
                deserializeTicks += indexStart - deserializeStart;
                // Sequential and in file order, so a later correction always replaces the earlier row.
                for (var i = 0; i < count; i++)
                    if (parsed[i] is { } packed) Index(packed);
                indexTicks += Stopwatch.GetTimestamp() - indexStart;
            }
        }
        stopwatch.Stop();
        Interlocked.Exchange(ref _lastIndexLoadElapsedTicks, stopwatch.Elapsed.Ticks);
        Interlocked.Exchange(ref _lastIndexLoadFileBytes, fileBytes);
        Interlocked.Exchange(ref _lastIndexLoadLinesRead, linesRead);
        Interlocked.Exchange(ref _lastIndexLoadReadTicks, ToTimeSpanTicks(readTicks));
        Interlocked.Exchange(ref _lastIndexLoadOpenTicks, ToTimeSpanTicks(openTicks));
        Interlocked.Exchange(ref _lastIndexLoadDeserializeTicks, ToTimeSpanTicks(deserializeTicks));
        Interlocked.Exchange(ref _lastIndexLoadIndexTicks, ToTimeSpanTicks(indexTicks));
        Interlocked.Exchange(ref _lastIndexLoadGateWaitTicks, gateWait.Ticks);
        Volatile.Write(ref _lastIndexLoadTrigger, trigger);
        _lastIndexLoadCompletedAtUtc = DateTimeOffset.UtcNow;
        Interlocked.Increment(ref _indexLoadCount);
        _loaded = true;
        return Task.CompletedTask;
    }

    private static long ToTimeSpanTicks(long stopwatchTicks) =>
        (long)(stopwatchTicks * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));

    /// <summary>
    /// PURPOSE: Deserialize and compact one batch of stored lines on all processors (most of the load time).
    /// WHEN CALLED: By EnsureIndexLoadedAsync for each batch. Blank lines yield no row.
    /// </summary>
    private static void ParseBatch(string[] lines, CompactMarketBarIndex.Packed?[] parsed, int count)
    {
        try
        {
            Parallel.For(0, count, i =>
            {
                parsed[i] = string.IsNullOrWhiteSpace(lines[i])
                    ? null
                    : Pack(JsonSerializer.Deserialize<MarketBarObservation>(lines[i], JsonOptions)
                        ?? throw new InvalidDataException("Market bar JSONL contains an empty observation."));
            });
        }
        catch (AggregateException ex)
        {
            // Callers handle the underlying JsonException / InvalidDataException, not the parallel wrapper.
            ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>
    /// PURPOSE: Put one packed row in the index and keep the unique-key diagnostic current.
    /// WHEN CALLED: During the load and after each appended line.
    /// </summary>
    private void Index(in CompactMarketBarIndex.Packed packed)
    {
        _index.Set(packed);
        Interlocked.Exchange(ref _indexedUniqueKeyCount, _index.Count);
    }

    private static CompactMarketBarIndex.Packed Pack(MarketBarObservation observation) =>
        CompactMarketBarIndex.Pack(observation, NormalizeTimeframe(observation.Bar.Timeframe));

    private static string NormalizeTimeframe(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "UNKNOWN" : value.Trim().ToLowerInvariant() switch
        {
            "1min" or "1minute" => "1m",
            "5min" or "5minute" => "5m",
            var normalized => normalized
        };

    /// <summary>
    /// PURPOSE: Reject malformed OHLCV instead of silently persisting impossible bars.
    /// WHEN CALLED: Before any new source observation is appended.
    /// </summary>
    private static void Validate(MarketBar bar)
    {
        if (string.IsNullOrWhiteSpace(bar.Provider) || string.IsNullOrWhiteSpace(bar.Symbol))
            throw new InvalidDataException("Provider and symbol are required for raw bar storage.");
        if (bar.Timestamp == default || bar.Volume < 0 ||
            !double.IsFinite(bar.Open) || !double.IsFinite(bar.High) ||
            !double.IsFinite(bar.Low) || !double.IsFinite(bar.Close) ||
            bar.Low > Math.Min(bar.Open, bar.Close) || bar.High < Math.Max(bar.Open, bar.Close) ||
            bar.Low > bar.High)
            throw new InvalidDataException($"Invalid OHLCV bar for {bar.Symbol} at {bar.Timestamp:O}.");
    }

    /// <summary>
    /// PURPOSE: Create a stable content fingerprint for idempotency and correction detection.
    /// WHEN CALLED: Every candidate bar is compared against the latest source observation.
    /// </summary>
    private static string Hash(MarketBar bar)
    {
        var canonical = string.Join("|",
            bar.Provider,
            bar.Symbol.ToUpperInvariant(),
            NormalizeTimeframe(bar.Timeframe),
            bar.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            bar.Open.ToString("R", CultureInfo.InvariantCulture),
            bar.High.ToString("R", CultureInfo.InvariantCulture),
            bar.Low.ToString("R", CultureInfo.InvariantCulture),
            bar.Close.ToString("R", CultureInfo.InvariantCulture),
            bar.Volume.ToString(CultureInfo.InvariantCulture),
            bar.Feed ?? string.Empty,
            bar.SourceTransport ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

public sealed record JsonlMarketBarObservationStoreDiagnostics(
    bool IndexLoaded,
    long IndexLoadCount,
    double LastIndexLoadElapsedMs,
    long IndexedUniqueKeyCount,
    long LastIndexLoadFileBytes,
    long LastIndexLoadLinesRead,
    double LastIndexLoadDeserializeMs,
    double LastIndexLoadIndexMs,
    double LastIndexLoadReadMs,
    double LastIndexLoadOpenMs,
    double LastIndexLoadGateWaitMs,
    string LastIndexLoadTrigger,
    DateTimeOffset? LastIndexLoadCompletedAtUtc);
