using System.Globalization;

namespace MomentumCommandCenterV2.API.MarketData;

/// <summary>
/// PURPOSE: Hold the latest version of every stored bar in a fraction of the memory of the full observation objects.
/// WHEN CALLED: Owned by JsonlMarketBarObservationStore; filled by the index load and by appends.
/// IMPORTANT: Every row stays indexed (no age window). Reads rebuild a MarketBarObservation equal to the stored one.
/// A row the compact form cannot reproduce exactly (non-hex id or hash, non-UTC offset) is kept as the full object.
/// Not thread safe: the store's gate serializes access. Pack is stateless and may run in parallel.
/// </summary>
internal sealed class CompactMarketBarIndex
{
    private const int ChunkBits = 16;
    private const int ChunkSize = 1 << ChunkBits;

    // Fixed-size chunks: growth never copies existing rows and leaves at most one partly used chunk.
    private readonly List<Row[]> _chunks = new();
    private readonly Dictionary<(string Provider, string Symbol, string Timeframe, string Feed), Series> _series = new();
    private readonly Dictionary<string, List<Series>> _seriesBySymbol = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Shape, Shape> _shapes = new();

    /// <summary>Number of unique provider/symbol/timeframe/feed/timestamp keys held.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// PURPOSE: Convert one observation into its compact form without touching the index.
    /// WHEN CALLED: For every stored line during the index load (in parallel) and for every appended bar.
    /// </summary>
    public static Packed Pack(MarketBarObservation observation, string normalizedTimeframe)
    {
        var bar = observation.Bar;
        var key = (bar.Provider, bar.Symbol.ToUpperInvariant(), normalizedTimeframe, bar.Feed ?? string.Empty);
        var shape = new Shape(observation.Provider, observation.Symbol, bar.Symbol, bar.Provider, bar.Feed,
            bar.Timeframe, bar.SourceTransport);
        var row = new Row
        {
            Open = bar.Open,
            High = bar.High,
            Low = bar.Low,
            Close = bar.Close,
            Volume = bar.Volume,
            ReceivedTicks = observation.ReceivedAt.UtcTicks
        };
        var exact = observation.ReceivedAt.Offset == TimeSpan.Zero &&
            bar.Timestamp.Offset == TimeSpan.Zero &&
            observation.SourceTimestamp.Offset == TimeSpan.Zero &&
            observation.SourceTimestamp.UtcTicks == bar.Timestamp.UtcTicks &&
            TryPackId(observation.ObservationId, out row.Id) &&
            TryPackHash(observation.ContentHash, out row.Hash0, out row.Hash1, out row.Hash2, out row.Hash3);
        if (exact && observation.SupersedesObservationId is not null)
            exact = TryPackId(observation.SupersedesObservationId, out row.Supersedes) && row.Supersedes != Guid.Empty;
        if (!exact) row.Full = observation;
        return new Packed(key, bar.Timestamp.UtcTicks, shape, row);
    }

    /// <summary>
    /// PURPOSE: Keep this row as the latest version of its key.
    /// WHEN CALLED: In file order during the load, then after each appended line.
    /// </summary>
    public void Set(in Packed packed)
    {
        if (!_series.TryGetValue(packed.Key, out var series))
        {
            _series[packed.Key] = series = new Series(packed.Key.Timeframe, packed.Key.Feed);
            if (!_seriesBySymbol.TryGetValue(packed.Key.Symbol, out var list))
                _seriesBySymbol[packed.Key.Symbol] = list = new List<Series>();
            list.Add(series);
        }
        if (!series.Slots.TryGetValue(packed.Ticks, out var slot))
        {
            slot = Count++;
            if ((slot >> ChunkBits) == _chunks.Count) _chunks.Add(new Row[ChunkSize]);
            series.Slots[packed.Ticks] = slot;
        }
        var row = packed.Row;
        if (!_shapes.TryGetValue(packed.Shape, out var shape)) _shapes[packed.Shape] = shape = packed.Shape;
        row.Shape = shape;
        At(slot) = row;
    }

    /// <summary>
    /// PURPOSE: Report the id and content hash of the version currently held for a packed row's key.
    /// WHEN CALLED: By AppendAsync to skip identical bars and link corrections.
    /// </summary>
    public bool TryGetLatest(in Packed packed, out string observationId, out bool sameContent)
    {
        observationId = string.Empty;
        sameContent = false;
        if (!_series.TryGetValue(packed.Key, out var series) || !series.Slots.TryGetValue(packed.Ticks, out var slot))
            return false;
        ref var row = ref At(slot);
        observationId = row.Full?.ObservationId ?? row.Id.ToString("N");
        sameContent = row.Full is null && packed.Row.Full is null
            ? row.Hash0 == packed.Row.Hash0 && row.Hash1 == packed.Row.Hash1 &&
              row.Hash2 == packed.Row.Hash2 && row.Hash3 == packed.Row.Hash3
            : string.Equals(HashText(row), HashText(packed.Row), StringComparison.Ordinal);
        return true;
    }

    /// <summary>
    /// PURPOSE: Return the matching observations in source-time then provider order, newest <paramref name="limit"/> only.
    /// WHEN CALLED: By GetLatestAsync. Arguments are already trimmed and normalized; null means no filter.
    /// </summary>
    public IReadOnlyList<MarketBarObservation> Query(string symbol, string? provider, string? timeframe, string? feed,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, int limit)
    {
        if (!_seriesBySymbol.TryGetValue(symbol, out var list)) return Array.Empty<MarketBarObservation>();
        var matches = new List<(long Ticks, string Provider, int Slot)>();
        foreach (var series in list)
        {
            if (timeframe is not null && !series.Timeframe.Equals(timeframe, StringComparison.OrdinalIgnoreCase)) continue;
            if (feed is not null && !series.Feed.Equals(feed, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (keyTicks, slot) in series.Slots)
            {
                ref var row = ref At(slot);
                var ticks = row.Full?.SourceTimestamp.UtcTicks ?? keyTicks;
                if (ticks < fromUtc.UtcTicks || ticks > toUtc.UtcTicks) continue;
                var rowProvider = row.Shape!.ObservationProvider;
                if (provider is not null && !rowProvider.Equals(provider, StringComparison.OrdinalIgnoreCase)) continue;
                matches.Add((ticks, rowProvider, slot));
            }
        }
        // Slot order is first-seen order, which keeps ties stable between calls.
        matches.Sort(static (a, b) =>
        {
            var byTime = a.Ticks.CompareTo(b.Ticks);
            if (byTime != 0) return byTime;
            var byProvider = StringComparer.OrdinalIgnoreCase.Compare(a.Provider, b.Provider);
            return byProvider != 0 ? byProvider : a.Slot.CompareTo(b.Slot);
        });
        var skip = Math.Max(0, matches.Count - limit);
        var result = new MarketBarObservation[matches.Count - skip];
        for (var i = 0; i < result.Length; i++) result[i] = Expand(matches[skip + i].Slot, matches[skip + i].Ticks);
        return result;
    }

    private ref Row At(int slot) => ref _chunks[slot >> ChunkBits][slot & (ChunkSize - 1)];

    /// <summary>
    /// PURPOSE: Rebuild the observation record from a compact row.
    /// WHEN CALLED: Only for rows a query returns.
    /// </summary>
    private MarketBarObservation Expand(int slot, long ticks)
    {
        ref var row = ref At(slot);
        if (row.Full is not null) return row.Full;
        var shape = row.Shape!;
        var timestamp = new DateTimeOffset(ticks, TimeSpan.Zero);
        var bar = new MarketBar(shape.BarSymbol, timestamp, row.Open, row.High, row.Low, row.Close, row.Volume,
            shape.BarProvider, shape.Feed, shape.Timeframe, shape.SourceTransport);
        return new MarketBarObservation(row.Id.ToString("N"), new DateTimeOffset(row.ReceivedTicks, TimeSpan.Zero),
            shape.ObservationProvider, shape.ObservationSymbol, timestamp, bar, HashText(row),
            row.Supersedes == Guid.Empty ? null : row.Supersedes.ToString("N"));
    }

    private static string HashText(in Row row)
    {
        if (row.Full is not null) return row.Full.ContentHash;
        return string.Create(64, (row.Hash0, row.Hash1, row.Hash2, row.Hash3), static (chars, hash) =>
        {
            hash.Item1.TryFormat(chars[..16], out _, "X16");
            hash.Item2.TryFormat(chars[16..32], out _, "X16");
            hash.Item3.TryFormat(chars[32..48], out _, "X16");
            hash.Item4.TryFormat(chars[48..], out _, "X16");
        });
    }

    /// <summary>Accepts only the 32 lower-case hex form the store writes, so the text rebuilds exactly.</summary>
    private static bool TryPackId(string? text, out Guid id)
    {
        id = default;
        if (text is not { Length: 32 }) return false;
        foreach (var c in text)
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        return Guid.TryParseExact(text, "N", out id);
    }

    /// <summary>Accepts only the 64 upper-case hex SHA-256 form the store writes.</summary>
    private static bool TryPackHash(string? text, out ulong h0, out ulong h1, out ulong h2, out ulong h3)
    {
        h0 = h1 = h2 = h3 = 0;
        if (text is not { Length: 64 }) return false;
        foreach (var c in text)
            if (c is not ((>= '0' and <= '9') or (>= 'A' and <= 'F'))) return false;
        return ulong.TryParse(text.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h0) &&
               ulong.TryParse(text.AsSpan(16, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h1) &&
               ulong.TryParse(text.AsSpan(32, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h2) &&
               ulong.TryParse(text.AsSpan(48, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h3);
    }

    /// <summary>One converted observation, ready to be placed in the index.</summary>
    internal readonly record struct Packed(
        (string Provider, string Symbol, string Timeframe, string Feed) Key, long Ticks, Shape Shape, Row Row);

    /// <summary>The text fields many rows share; one instance per distinct combination.</summary>
    internal sealed record Shape(string ObservationProvider, string ObservationSymbol, string BarSymbol,
        string BarProvider, string? Feed, string Timeframe, string SourceTransport);

    /// <summary>The per-bar values. The bar timestamp is the key in the series and is not repeated here.</summary>
    internal struct Row
    {
        public double Open, High, Low, Close;
        public long Volume, ReceivedTicks;
        public ulong Hash0, Hash1, Hash2, Hash3;
        public Guid Id, Supersedes;
        public Shape? Shape;
        public MarketBarObservation? Full;
    }

    private sealed class Series(string timeframe, string feed)
    {
        public string Timeframe { get; } = timeframe;
        public string Feed { get; } = feed;
        public Dictionary<long, int> Slots { get; } = new();
    }
}
