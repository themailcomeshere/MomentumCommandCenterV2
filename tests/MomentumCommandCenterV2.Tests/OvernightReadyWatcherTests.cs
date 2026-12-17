using System.Net;
using System.Text;
using MomentumCommandCenterV2.API.BoringOvernight;
using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: OvernightReadyWatcherTests
/// PURPOSE: Proves the server-side Overnight READY watcher (operator "Yes, build it", 2026-12-15): list cleaning, session
/// matching, the recent-evaluation and capture timers, and one full cycle against a stub HTTP handler (no real network,
/// no real provider, no order path).
/// WHEN CALLED: By xUnit. Synthetic symbols and times only.
/// </summary>
public sealed class OvernightReadyWatcherTests
{
    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public string EvaluateJson { get; set; } = "{\"status\":\"READY\"}";
        public HttpStatusCode EvaluateCode { get; set; } = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add(request.RequestUri!.AbsolutePath + " " + body);
            var isEvaluate = request.RequestUri.AbsolutePath.EndsWith("/ready/evaluate", StringComparison.Ordinal);
            return new HttpResponseMessage(isEvaluate ? EvaluateCode : HttpStatusCode.OK)
            { Content = new StringContent(isEvaluate ? EvaluateJson : "{}", Encoding.UTF8, "application/json") };
        }
    }

    // 2026-12-15 is a Tuesday in US standard time: the final-hour buy window is 15:00-16:00 ET (20:00-21:00 UTC).
    private static readonly DateTimeOffset InWindow = DateTimeOffset.Parse("2026-12-15T20:10:00Z");
    private static readonly DateTimeOffset Morning = DateTimeOffset.Parse("2026-12-15T17:00:00Z");

    private static (OvernightReadyWatcher Watcher, OvernightWatchListStore Lists, OvernightWatcherStatusStore Status, string Folder) Build()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-ow-").FullName;
        var lists = new OvernightWatchListStore(Path.Combine(folder, "list.json"));
        var status = new OvernightWatcherStatusStore();
        var watcher = new OvernightReadyWatcher(lists, new ReadyShadowLogStore(Path.Combine(folder, "shadow.jsonl")), status, MarketSessionClock.GetSnapshot);
        return (watcher, lists, status, folder);
    }

    /// <summary>PURPOSE: A list is cleaned: upper case, valid symbols only, no duplicates, capped. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void NormalizeCleansAndCapsTheList()
    {
        var cleaned = OvernightWatchRules.Normalize([" aaon ", "AAON", "", "BAD SYM", "dpc", "BRK.B", "TOOLONGSYMBOL", null, "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L"]);
        Assert.Equal(["AAON", "DPC", "BRK.B", "A", "B", "C", "D", "E", "F", "G", "H", "I"], cleaned);
        Assert.Equal(12, OvernightWatchRules.MaxSymbols);
    }

    /// <summary>PURPOSE: A list for another session, or an empty one, never applies. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ListAppliesOnlyToItsOwnSession()
    {
        var list = new OvernightWatchList("2026-12-15", ["AAON"], DateTimeOffset.UtcNow);
        Assert.True(OvernightWatchRules.AppliesTo(list, new DateOnly(2026, 12, 15)));
        Assert.False(OvernightWatchRules.AppliesTo(list, new DateOnly(2026, 12, 16)));
        Assert.False(OvernightWatchRules.AppliesTo(null, new DateOnly(2026, 12, 15)));
        Assert.False(OvernightWatchRules.AppliesTo(list with { Symbols = [] }, new DateOnly(2026, 12, 15)));
    }

    /// <summary>PURPOSE: The recent-evaluation and capture timers use the stated limits. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void TimersUseTheStatedLimits()
    {
        var now = DateTimeOffset.Parse("2026-12-15T20:10:00Z");
        Assert.True(OvernightWatchRules.RecentlyEvaluated(now.AddSeconds(-99), now));
        Assert.False(OvernightWatchRules.RecentlyEvaluated(now.AddSeconds(-100), now));
        Assert.False(OvernightWatchRules.RecentlyEvaluated(null, now));
        Assert.True(OvernightWatchRules.CaptureDue(null, now));
        Assert.False(OvernightWatchRules.CaptureDue(now.AddMinutes(-9), now));
        Assert.True(OvernightWatchRules.CaptureDue(now.AddMinutes(-10), now));
    }

    /// <summary>PURPOSE: The list store round-trips and treats a damaged file as no list. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void StoreRoundTripsAndIgnoresDamage()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-ow-store-").FullName;
        try
        {
            var path = Path.Combine(folder, "list.json");
            var store = new OvernightWatchListStore(path);
            Assert.Null(store.Read());
            store.Write(new OvernightWatchList("2026-12-15", ["AAON", "DPC"], DateTimeOffset.Parse("2026-12-15T19:00:00Z")));
            Assert.Equal(["AAON", "DPC"], store.Read()!.Symbols);
            File.WriteAllText(path, "{ not json");
            Assert.Null(store.Read());
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: Outside the buy window the watcher sends nothing. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task SendsNothingOutsideTheBuyWindow()
    {
        var (watcher, lists, status, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-15", ["AAON"], Morning));
            var handler = new Recorder();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, Morning, default);

            Assert.Empty(handler.Calls);
            Assert.StartsWith("Waiting for the buy window", status.Current.Status);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: In the window with no list for the session, it sends nothing and says so. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task SendsNothingWithoutTodaysList()
    {
        var (watcher, lists, status, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-14", ["AAON"], InWindow.AddDays(-1)));
            var handler = new Recorder();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, InWindow, default);

            Assert.Empty(handler.Calls);
            Assert.Contains("no watch list", status.Current.Status);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: In the window it captures then evaluates each symbol, records the result, and captures again only after 10 minutes. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task CapturesThenEvaluatesEachListedSymbol()
    {
        var (watcher, lists, status, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-15", ["AAON", "DPC"], Morning));
            var handler = new Recorder();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, InWindow, default);

            Assert.Equal(4, handler.Calls.Count);
            Assert.StartsWith("/api/boring-overnight/capture-history", handler.Calls[0]);
            Assert.Contains("\"symbol\":\"AAON\"", handler.Calls[0]);
            Assert.StartsWith("/api/boring-overnight/ready/evaluate", handler.Calls[1]);
            Assert.Equal(["READY", "READY"], status.Current.PerSymbol.Select(p => p.Result).ToArray());

            handler.Calls.Clear();
            await watcher.RunCycleAsync(http, InWindow.AddMinutes(2), default);
            Assert.Equal(2, handler.Calls.Count);
            Assert.All(handler.Calls, c => Assert.StartsWith("/api/boring-overnight/ready/evaluate", c));

            handler.Calls.Clear();
            await watcher.RunCycleAsync(http, InWindow.AddMinutes(10), default);
            Assert.Equal(4, handler.Calls.Count);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: A failed evaluation is reported as ERROR for that symbol and does not stop the others. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task AFailedEvaluationDoesNotStopTheOtherSymbols()
    {
        var (watcher, lists, status, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-15", ["AAON", "DPC"], Morning));
            var handler = new Recorder { EvaluateCode = HttpStatusCode.InternalServerError };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, InWindow, default);

            Assert.Equal(4, handler.Calls.Count);
            Assert.All(status.Current.PerSymbol, p => Assert.Equal("ERROR", p.Result));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: A list built from yesterday's scan is paused: no capture, no evaluation, a plain reason (stale-scan guard, 2026-12-16). WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task ListFromAnotherDaysScanIsPausedAndSendsNothing()
    {
        var (watcher, lists, status, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-15", ["AAON", "DPC"], Morning, "2026-12-14"));
            var handler = new Recorder();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, InWindow, default);

            Assert.Empty(handler.Calls);
            Assert.Contains("Paused", status.Current.Status);
            Assert.Contains("2026-12-14", status.Current.Status);
            Assert.True(OvernightWatchRules.ScanIsStale(lists.Read(), new DateOnly(2026, 12, 15)));
            Assert.False(OvernightWatchRules.ScanIsStale(new OvernightWatchList("2026-12-15", ["AAON"], Morning, "2026-12-15"), new DateOnly(2026, 12, 15)));
            Assert.False(OvernightWatchRules.ScanIsStale(new OvernightWatchList("2026-12-15", ["AAON"], Morning), new DateOnly(2026, 12, 15)));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: Each watched symbol is tagged TOP4 or SHORTLIST from the Dashboard's Top 4; with no Top 4 sent the tag is null, never guessed. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task EvaluationsCarryThePoolFromTheTopFourList()
    {
        var (watcher, lists, _, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-15", ["AAON", "DPC"], Morning, "2026-12-15", ["AAON"]));
            var handler = new Recorder();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, InWindow, default);

            var evaluations = handler.Calls.Where(c => c.StartsWith("/api/boring-overnight/ready/evaluate", StringComparison.Ordinal)).ToArray();
            Assert.Contains("\"pool\":\"TOP4\"", evaluations.Single(c => c.Contains("AAON")));
            Assert.Contains("\"pool\":\"SHORTLIST\"", evaluations.Single(c => c.Contains("DPC")));
            Assert.Null(OvernightWatchRules.PoolOf(new OvernightWatchList("2026-12-15", ["AAON"], Morning), "AAON"));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: A list from today's scan is evaluated and every evaluation carries the scan date. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task ListFromTodaysScanCarriesTheScanDateIntoEachEvaluation()
    {
        var (watcher, lists, _, folder) = Build();
        try
        {
            lists.Write(new OvernightWatchList("2026-12-15", ["AAON"], Morning, "2026-12-15"));
            var handler = new Recorder();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:1") };

            await watcher.RunCycleAsync(http, InWindow, default);

            var evaluate = Assert.Single(handler.Calls, c => c.StartsWith("/api/boring-overnight/ready/evaluate", StringComparison.Ordinal));
            Assert.Contains("\"scanDate\":\"2026-12-15\"", evaluate);
        }
        finally { Directory.Delete(folder, true); }
    }
}
