using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// PURPOSE: Prove the compact bar index returns exactly what is stored, across load batches and after appends.
/// WHEN CALLED: CI executes the automated test suite. Joins the bar-store tests' environment variable usage.
/// </summary>
[Collection("MarketBarStorePath")]
public sealed class CompactMarketBarIndexTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Start = new(2026, 10, 22, 16, 0, 0, TimeSpan.Zero);

    /// <summary>Canonical, legacy, offset-bearing and null-feed rows all come back unchanged.</summary>
    [Fact]
    public async Task ReadsReturnStoredObservationsUnchanged()
    {
        var canonical = Observation(0, 10.5) with { SupersedesObservationId = Guid.NewGuid().ToString("N") };
        var expected = new[]
        {
            canonical,
            Observation(1, 10.6) with { ObservationId = "legacy", ContentHash = "legacy-hash" },
            Observation(2, 10.7) with { ReceivedAt = new DateTimeOffset(2026, 10, 22, 9, 0, 0, TimeSpan.FromHours(-7)) },
            Observation(3, 10.8, feed: null),
            Observation(4, 10.9, timeframe: "UNKNOWN", transport: "WEBSOCKET")
        };

        var actual = await WithFileAsync(expected.Select(Line), store => ReadAllAsync(store));

        Assert.Equal(expected, actual);
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i].ReceivedAt.Offset, actual[i].ReceivedAt.Offset);
    }

    /// <summary>A correction far past the first load batch replaces the row, and newest-first limiting holds.</summary>
    [Fact]
    public async Task LoadSpanningSeveralBatchesKeepsTheLastVersionAndTimeOrder()
    {
        const int count = 20_000;
        // Written newest first so the query has to sort.
        var rows = Enumerable.Range(0, count).Reverse().Select(i => Observation(i, 10.5)).ToList();
        var correction = Observation(count - 1, 10.9);
        rows.Add(correction);

        var actual = await WithFileAsync(rows.Select(Line).Append(""), async store =>
        {
            var latest = await store.GetLatestAsync("test", null, Start, Start.AddMinutes(count), 3, CancellationToken.None);
            Assert.Equal(count, store.GetDiagnostics().IndexedUniqueKeyCount);
            return latest;
        });

        Assert.Equal(new[] { Start.AddMinutes(count - 3), Start.AddMinutes(count - 2), Start.AddMinutes(count - 1) },
            actual.Select(o => o.SourceTimestamp));
        Assert.Equal(correction, actual[2]);
    }

    /// <summary>A row loaded from disk still deduplicates an identical append and links a correction.</summary>
    [Fact]
    public async Task AppendAfterLoadSkipsIdenticalBarsAndLinksCorrections()
    {
        var bar = new MarketBar("TEST", Start, 10, 11, 9, 10.5, 1000, "TestProvider", "test-feed", "1m");

        var actual = await WithFileAsync(Array.Empty<string>(), async store =>
        {
            Assert.Equal(1, await store.AppendAsync(new[] { bar }, CancellationToken.None));
            var restarted = new JsonlMarketBarObservationStore();
            var first = (await ReadAllAsync(restarted))[0];
            Assert.Equal(0, await restarted.AppendAsync(new[] { bar }, CancellationToken.None));
            Assert.Equal(1, await restarted.AppendAsync(new[] { bar with { Close = 10.8 } }, CancellationToken.None));
            var second = (await ReadAllAsync(restarted))[0];
            Assert.Equal(first.ObservationId, second.SupersedesObservationId);
            return new[] { second };
        });

        Assert.Equal(10.8, actual[0].Bar.Close);
    }

    /// <summary>A damaged line surfaces as the JSON error the warm-up service handles, not a parallel wrapper.</summary>
    [Fact]
    public async Task DamagedLineSurfacesAsJsonException() =>
        await Assert.ThrowsAsync<JsonException>(() =>
            WithFileAsync(new[] { Line(Observation(0, 10.5)), "{\"observationId\":" }, store => ReadAllAsync(store)));

    private static Task<IReadOnlyList<MarketBarObservation>> ReadAllAsync(JsonlMarketBarObservationStore store) =>
        store.GetLatestAsync("TEST", "TestProvider", Start, Start.AddDays(30), 10000, CancellationToken.None);

    private static async Task<T> WithFileAsync<T>(IEnumerable<string> lines, Func<JsonlMarketBarObservationStore, Task<T>> act)
    {
        var previous = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllLinesAsync(path, lines);
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            return await act(new JsonlMarketBarObservationStore());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previous);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static string Line(MarketBarObservation observation) => JsonSerializer.Serialize(observation, Json);

    private static MarketBarObservation Observation(int minute, double close, string? feed = "test-feed",
        string timeframe = "1m", string transport = "REST")
    {
        var bar = new MarketBar("TEST", Start.AddMinutes(minute), 10, 11, 9, close, 1000, "TestProvider", feed,
            timeframe, transport);
        return new MarketBarObservation(Guid.NewGuid().ToString("N"), Start.AddDays(1), "TestProvider", "TEST",
            bar.Timestamp, bar, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{minute}|{close}"))), null);
    }
}
