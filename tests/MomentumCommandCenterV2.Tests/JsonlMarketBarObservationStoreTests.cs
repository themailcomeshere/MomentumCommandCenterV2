using System.Text.Json;
using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// PURPOSE: Prove the raw market-bar store deduplicates identical observations and retains corrections.
/// WHEN CALLED: CI executes the automated test suite.
/// </summary>
[Collection("MarketBarStorePath")]
public sealed class JsonlMarketBarObservationStoreTests
{
    [Fact]
    public async Task IdenticalObservationIsIdempotentAcrossStoreRestart()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var bar = CreateBar();
            Assert.Equal(1, await new JsonlMarketBarObservationStore().AppendAsync(new[] { bar }, CancellationToken.None));
            Assert.Equal(0, await new JsonlMarketBarObservationStore().AppendAsync(new[] { bar }, CancellationToken.None));
            var lines = await File.ReadAllLinesAsync(path);
            Assert.Single(lines);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ChangedObservationIsAppendedAsCorrectionWithoutOverwritingPriorRecord()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var store = new JsonlMarketBarObservationStore();
            var original = CreateBar();
            var corrected = original with { High = 11.2, Close = 10.8 };
            Assert.Equal(1, await store.AppendAsync(new[] { original }, CancellationToken.None));
            Assert.Equal(1, await store.AppendAsync(new[] { corrected }, CancellationToken.None));

            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(2, lines.Length);
            var observations = lines.Select(line => JsonSerializer.Deserialize<MarketBarObservation>(line,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!).ToArray();
            Assert.NotEqual(observations[0].ContentHash, observations[1].ContentHash);
            Assert.Equal(observations[0].ObservationId, observations[1].SupersedesObservationId);
            Assert.Equal(10.5, observations[0].Bar.Close);
            Assert.Equal(10.8, observations[1].Bar.Close);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(InvalidBars))]
    public async Task InvalidOhlcvIsRejectedBeforeItCanBePersisted(MarketBar invalidBar)
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new JsonlMarketBarObservationStore().AppendAsync(new[] { CreateBar(), invalidBar }, CancellationToken.None));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }


    [Fact]
    public async Task QueryReturnsLatestCorrectionForEachTimestampAndFiltersProviderWindow()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var store = new JsonlMarketBarObservationStore();
            var first = CreateBar();
            var corrected = first with { High = 11.2, Close = 10.8 };
            var second = first with { Timestamp = first.Timestamp.AddMinutes(1), Open = 10.5, High = 11.5, Low = 10.2, Close = 11.1 };
            var otherProvider = second with { Provider = "OtherProvider" };
            Assert.Equal(1, await store.AppendAsync(new[] { first }, CancellationToken.None));
            Assert.Equal(1, await store.AppendAsync(new[] { corrected }, CancellationToken.None));
            Assert.Equal(2, await store.AppendAsync(new[] { second, otherProvider }, CancellationToken.None));

            var result = await store.GetLatestAsync(
                "test", "TestProvider", first.Timestamp, second.Timestamp, 100, CancellationToken.None);

            Assert.Equal(2, result.Count);
            Assert.Equal(10.8, result[0].Bar.Close);
            Assert.Equal(10.0, result[0].Bar.Open);
            Assert.Equal(11.1, result[1].Bar.Close);
            Assert.NotNull(result[0].SupersedesObservationId);
            Assert.Equal(first.Timestamp.AddMinutes(1), result[1].SourceTimestamp);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task QueryCanFilterFeedBeforeApplyingResultLimit()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var store = new JsonlMarketBarObservationStore();
            var sip = CreateBar() with { Timeframe = "1m", Feed = "sip" };
            var iex = sip with { Feed = "iex", High = 12.0, Close = 11.0 };
            Assert.Equal(2, await store.AppendAsync(new[] { sip, iex }, CancellationToken.None));

            var allFeeds = await store.GetLatestAsync(
                "TEST", "TestProvider", sip.Timestamp, sip.Timestamp, 10, CancellationToken.None, "1m");
            var sipOnly = await store.GetLatestAsync(
                "TEST", "TestProvider", sip.Timestamp, sip.Timestamp, 10, CancellationToken.None, "1m", "sip");

            Assert.Equal(2, allFeeds.Count);
            Assert.Single(sipOnly);
            Assert.Equal("sip", sipOnly[0].Bar.Feed);
            Assert.Equal(10.5, sipOnly[0].Bar.Close);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SameProviderSymbolAndTimestampRemainDistinctAcrossTimeframes()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var store = new JsonlMarketBarObservationStore();
            var oneMinute = CreateBar() with { Timeframe = "1m" };
            var fiveMinute = CreateBar() with { Timeframe = "5m", High = 12.0, Close = 11.5 };
            Assert.Equal(1, await store.AppendAsync(new[] { oneMinute }, CancellationToken.None));
            Assert.Equal(1, await store.AppendAsync(new[] { fiveMinute }, CancellationToken.None));
            Assert.Equal(0, await store.AppendAsync(new[] { oneMinute }, CancellationToken.None));

            var oneMinuteRows = await store.GetLatestAsync("TEST", "TestProvider", oneMinute.Timestamp,
                oneMinute.Timestamp, 10, CancellationToken.None, "1m");
            var fiveMinuteRows = await store.GetLatestAsync("TEST", "TestProvider", oneMinute.Timestamp,
                oneMinute.Timestamp, 10, CancellationToken.None, "5m");
            Assert.Single(oneMinuteRows);
            Assert.Single(fiveMinuteRows);
            Assert.Equal("1m", oneMinuteRows[0].Bar.Timeframe);
            Assert.Equal("5m", fiveMinuteRows[0].Bar.Timeframe);
            Assert.Equal(11.5, fiveMinuteRows[0].Bar.Close);
            Assert.Equal(2, (await File.ReadAllLinesAsync(path)).Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LegacyRowsWithoutTimeframeRemainUnknownAndAreExcludedFromFilteredReads()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        var timestamp = DateTimeOffset.Parse("2026-10-22T16:00:00Z");
        try
        {
            Directory.CreateDirectory(directory);
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var legacy = $$"""
            {"observationId":"legacy","receivedAt":"2026-10-22T16:01:00Z","provider":"TestProvider","symbol":"TEST","sourceTimestamp":"{{timestamp:O}}","bar":{"symbol":"TEST","timestamp":"{{timestamp:O}}","open":10,"high":11,"low":9,"close":10.5,"volume":1000,"provider":"TestProvider","feed":"test-feed"},"contentHash":"legacy-hash","supersedesObservationId":null}
            """;
            await File.WriteAllTextAsync(path, legacy + Environment.NewLine);
            var store = new JsonlMarketBarObservationStore();

            var allRows = await store.GetLatestAsync("TEST", "TestProvider", timestamp, timestamp, 10, CancellationToken.None);
            var oneMinuteRows = await store.GetLatestAsync("TEST", "TestProvider", timestamp, timestamp, 10, CancellationToken.None, "1m");

            Assert.Single(allRows);
            Assert.Equal("UNKNOWN", allRows[0].Bar.Timeframe);
            Assert.Empty(oneMinuteRows);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task QueryRejectsInvalidWindowAndLimit()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var store = new JsonlMarketBarObservationStore();
            var now = DateTimeOffset.UtcNow;
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.GetLatestAsync("TEST", null, now.AddMinutes(1), now, 10, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                store.GetLatestAsync("TEST", null, now, now, 0, CancellationToken.None));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TransportChangeIsRecordedEvenWhenOhlcvValuesAreIdentical()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var store = new JsonlMarketBarObservationStore();
            var rest = CreateBar() with { SourceTransport = "REST", Timeframe = "1m" };
            var websocket = rest with { SourceTransport = "WEBSOCKET" };
            Assert.Equal(1, await store.AppendAsync(new[] { rest }, CancellationToken.None));
            Assert.Equal(1, await store.AppendAsync(new[] { websocket }, CancellationToken.None));

            var rows = await store.GetLatestAsync("TEST", "TestProvider", rest.Timestamp, rest.Timestamp, 10, CancellationToken.None, "1m");
            Assert.Single(rows);
            Assert.Equal("WEBSOCKET", rows[0].Bar.SourceTransport);
            Assert.NotNull(rows[0].SupersedesObservationId);
            Assert.Equal(2, (await File.ReadAllLinesAsync(path)).Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task FirstReadAfterRestartLoadsLatestIndexAndLaterCorrectionUpdatesIt()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var original = CreateBar();
            Assert.Equal(1, await new JsonlMarketBarObservationStore().AppendAsync(new[] { original }, CancellationToken.None));

            var restartedStore = new JsonlMarketBarObservationStore();
            var initialRead = await restartedStore.GetLatestAsync(
                "TEST", "TestProvider", original.Timestamp, original.Timestamp, 10, CancellationToken.None);
            Assert.Single(initialRead);
            Assert.Equal(10.5, initialRead[0].Bar.Close);
            var coldLoadDiagnostics = restartedStore.GetDiagnostics();
            Assert.True(coldLoadDiagnostics.IndexLoaded);
            Assert.Equal(1, coldLoadDiagnostics.IndexLoadCount);
            Assert.Equal(1, coldLoadDiagnostics.IndexedUniqueKeyCount);
            Assert.True(coldLoadDiagnostics.LastIndexLoadElapsedMs >= 0);
            Assert.True(coldLoadDiagnostics.LastIndexLoadFileBytes > 0);
            Assert.Equal(1, coldLoadDiagnostics.LastIndexLoadLinesRead);
            Assert.True(coldLoadDiagnostics.LastIndexLoadDeserializeMs >= 0);
            Assert.True(coldLoadDiagnostics.LastIndexLoadIndexMs >= 0);
            Assert.True(coldLoadDiagnostics.LastIndexLoadReadMs >= 0);
            Assert.True(coldLoadDiagnostics.LastIndexLoadOpenMs >= 0);
            Assert.True(coldLoadDiagnostics.LastIndexLoadGateWaitMs >= 0);
            Assert.Equal("READ", coldLoadDiagnostics.LastIndexLoadTrigger);
            Assert.NotNull(coldLoadDiagnostics.LastIndexLoadCompletedAtUtc);
            Assert.True(coldLoadDiagnostics.LastIndexLoadReadMs + coldLoadDiagnostics.LastIndexLoadDeserializeMs + coldLoadDiagnostics.LastIndexLoadIndexMs <= coldLoadDiagnostics.LastIndexLoadElapsedMs + 1);

            var corrected = original with { High = 11.2, Close = 10.8 };
            Assert.Equal(1, await restartedStore.AppendAsync(new[] { corrected }, CancellationToken.None));
            var correctedRead = await restartedStore.GetLatestAsync(
                "TEST", "TestProvider", original.Timestamp, original.Timestamp, 10, CancellationToken.None);
            Assert.Single(correctedRead);
            Assert.Equal(10.8, correctedRead[0].Bar.Close);
            Assert.Equal(initialRead[0].ObservationId, correctedRead[0].SupersedesObservationId);
            Assert.Equal(1, restartedStore.GetDiagnostics().IndexLoadCount);
            Assert.Equal(1, restartedStore.GetDiagnostics().IndexedUniqueKeyCount);
            Assert.Equal(2, (await File.ReadAllLinesAsync(path)).Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StartupWarmUpBuildsIndexOnceAndLaterReadsReuseIt()
    {
        var previousPath = Environment.GetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH");
        var directory = Path.Combine(Path.GetTempPath(), "mcc-bar-store-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "bars.jsonl");
        try
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", path);
            var original = CreateBar();
            Assert.Equal(1, await new JsonlMarketBarObservationStore().AppendAsync(new[] { original }, CancellationToken.None));

            var restartedStore = new JsonlMarketBarObservationStore();
            Assert.Equal("NOT_LOADED", restartedStore.GetDiagnostics().LastIndexLoadTrigger);
            await restartedStore.WarmUpAsync(CancellationToken.None);
            await restartedStore.WarmUpAsync(CancellationToken.None);

            var diagnostics = restartedStore.GetDiagnostics();
            Assert.True(diagnostics.IndexLoaded);
            Assert.Equal(1, diagnostics.IndexLoadCount);
            Assert.Equal("STARTUP_WARMUP", diagnostics.LastIndexLoadTrigger);

            var read = await restartedStore.GetLatestAsync(
                "TEST", "TestProvider", original.Timestamp, original.Timestamp, 10, CancellationToken.None);
            Assert.Single(read);
            Assert.Equal(10.5, read[0].Bar.Close);
            Assert.Equal(1, restartedStore.GetDiagnostics().IndexLoadCount);
            Assert.Equal("STARTUP_WARMUP", restartedStore.GetDiagnostics().LastIndexLoadTrigger);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_MARKET_BAR_STORE_PATH", previousPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    public static IEnumerable<object[]> InvalidBars()
    {
        var valid = CreateBar();
        yield return new object[] { valid with { Close = double.NaN } };
        yield return new object[] { valid with { High = 8.0 } };
        yield return new object[] { valid with { Volume = -1 } };
        yield return new object[] { valid with { Low = 12.0 } };
    }

    private static MarketBar CreateBar() => new(
        "TEST", new DateTimeOffset(2026, 10, 22, 16, 0, 0, TimeSpan.Zero),
        10.0, 11.0, 9.0, 10.5, 1000, "TestProvider", "test-feed");
}
