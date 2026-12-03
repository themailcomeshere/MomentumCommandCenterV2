using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: CompletedBarCacheTests
/// PURPOSE: Verifies when a fetched bar series may be reused instead of calling the provider again.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class CompletedBarCacheTests
{
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);

    private static DateTimeOffset At(string time) => DateTimeOffset.Parse("2026-12-03T" + time + "Z");

    private static MarketBar Bar(string time) => new("AAA", At(time), 1, 1, 1, 1, 100, "Alpaca", "iex", "1m");

    /// <summary>Runs one request and counts provider calls; the "provider" returns the given bar start times.</summary>
    private static async Task<(int Calls, int Count)> Run(CompletedBarCache cache, int calls, string now, params string[] bars)
    {
        var result = await cache.GetAsync("k", OneMinute, At(now), () =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<MarketBar>>(bars.Select(Bar).ToArray());
        });
        return (calls, result.Count);
    }

    /// <summary>A settled series with the last completed minute is reused until the next bar can exist.</summary>
    [Fact]
    public async Task ReusesUntilTheNextBarCanExist()
    {
        var cache = new CompletedBarCache();
        var first = await Run(cache, 0, "15:00:40", "14:58:00", "14:59:00", "15:00:00");
        Assert.Equal((1, 2), first); // the forming 15:00 bar is not kept
        Assert.Equal((1, 2), await Run(cache, first.Calls, "15:00:59", "14:59:00"));
        Assert.Equal(2, (await Run(cache, first.Calls, "15:01:00", "14:59:00", "15:00:00")).Calls);
    }

    /// <summary>Fetched before the bar settled, or without the last completed minute: fetched again.</summary>
    [Fact]
    public async Task FetchesAgainWhenUnsettledOrLastBarMissing()
    {
        var unsettled = new CompletedBarCache();
        await Run(unsettled, 0, "15:00:10", "14:59:00");
        Assert.Equal(1, (await Run(unsettled, 0, "15:00:45", "14:59:00")).Calls);
        Assert.Equal(0, (await Run(unsettled, 0, "15:00:55", "14:59:00")).Calls);

        var missing = new CompletedBarCache();
        await Run(missing, 0, "15:00:40", "14:57:00");
        Assert.Equal(1, (await Run(missing, 0, "15:00:50", "14:57:00")).Calls);
    }

    /// <summary>A failed fetch is not answered with older bars.</summary>
    [Fact]
    public async Task FailedFetchPropagates()
    {
        var cache = new CompletedBarCache();
        await Run(cache, 0, "15:00:40", "14:59:00");
        await Assert.ThrowsAsync<HttpRequestException>(() => cache.GetAsync("k", OneMinute, At("15:01:05"),
            () => Task.FromException<IReadOnlyList<MarketBar>>(new HttpRequestException("429"))));
    }
}
