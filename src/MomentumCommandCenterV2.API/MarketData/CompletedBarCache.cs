using System.Collections.Concurrent;

namespace MomentumCommandCenterV2.API.MarketData;

/// <summary>
/// TYPE: CompletedBarCache
/// PURPOSE: Reuses one REST fetch of completed bars while no newer bar can exist, so repeated live assessments (Dashboard
/// refresh every 15 s plus the READY watcher) do not exceed the provider's request limit (HTTP 429, seen 2026-12-03).
/// A cached series is reused only when it already ends with the bar of the last completed interval AND was fetched at
/// least <see cref="Settle"/> after that bar closed. Otherwise it is fetched again; a failed fetch is never answered with
/// older bars, and nothing is filled in.
/// WHEN CALLED: By LiveSymbolAssessmentService for its 1m and 5m REST series.
/// </summary>
public sealed class CompletedBarCache
{
    /// <summary>Time after a bar closes during which the provider may still revise it, so it is fetched again.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);

    /// <summary>Older entries can never be reused for 1m or 5m bars and are dropped.</summary>
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, (DateTimeOffset FetchedAt, IReadOnlyList<MarketBar> Bars)> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// METHOD: CanReuse
    /// PURPOSE: True when no completed bar newer than the cached ones can exist and the last one has settled.
    /// WHEN CALLED: By <see cref="GetAsync"/> and unit tests.
    /// </summary>
    public static bool CanReuse(IReadOnlyList<MarketBar> bars, DateTimeOffset fetchedAt, TimeSpan timeframe, DateTimeOffset now)
    {
        if (bars.Count == 0 || fetchedAt > now) return false;
        var currentStart = new DateTimeOffset(now.UtcDateTime.Ticks - now.UtcDateTime.Ticks % timeframe.Ticks, TimeSpan.Zero);
        var last = bars[^1].Timestamp;
        return last == currentStart - timeframe && fetchedAt >= last + timeframe + Settle;
    }

    /// <summary>
    /// METHOD: GetAsync
    /// PURPOSE: Returns the cached completed bars when <see cref="CanReuse"/> allows it; otherwise fetches, keeps only the
    /// bars completed at <paramref name="now"/> (a forming bar is never cached) and stores them.
    /// WHEN CALLED: Once per timeframe per live assessment.
    /// </summary>
    public async Task<IReadOnlyList<MarketBar>> GetAsync(string key, TimeSpan timeframe, DateTimeOffset now,
        Func<Task<IReadOnlyList<MarketBar>>> fetch)
    {
        var fullKey = key + "/" + timeframe.TotalMinutes;
        if (_entries.TryGetValue(fullKey, out var entry) && CanReuse(entry.Bars, entry.FetchedAt, timeframe, now))
            return entry.Bars;

        var completed = (await fetch())
            .Where(x => x.Timestamp + timeframe <= now)
            .OrderBy(x => x.Timestamp)
            .ToArray();
        foreach (var old in _entries.Where(x => now - x.Value.FetchedAt > Retention).Select(x => x.Key).ToArray())
            _entries.TryRemove(old, out _);
        _entries[fullKey] = (now, completed);
        return completed;
    }
}
