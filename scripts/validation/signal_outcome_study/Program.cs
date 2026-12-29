using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;

// READY signal outcomes on SIP and IEX bars for past counted sessions (operator "Yes, measure it" 2026-12-29).
// Offline and read-only: the live bar store and logs are never written.
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
var sessions = new[] { "2026-12-08", "2026-12-09", "2026-12-11", "2026-12-14", "2026-12-16", "2026-12-17", "2026-12-22", "2026-12-23", "2026-12-24" };
var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2");

// Watch list over time: the flagged symbols of each regular-session scan run (first 60), as the watcher had them.
var runs = sessions.ToDictionary(s => s, _ => new List<(DateTimeOffset At, string[] Symbols)>());
foreach (var line in File.ReadLines(Path.Combine(data, "auto-momentum-scans.jsonl")))
{
    using var doc = JsonDocument.Parse(line);
    var r = doc.RootElement;
    if (!r.GetProperty("regularSession").GetBoolean() || !runs.TryGetValue(r.GetProperty("sessionDate").GetString()!, out var list)) continue;
    if (!r.TryGetProperty("flagged", out var f) || f.ValueKind != JsonValueKind.Array) continue;
    list.Add((r.GetProperty("completedAtUtc").GetDateTimeOffset(), f.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetProperty("symbol").GetString()!).Take(60).ToArray()));
}
foreach (var s in sessions) { runs[s].Sort((a, b) => a.At.CompareTo(b.At)); Console.WriteLine($"{s}: runs {runs[s].Count}, symbols {runs[s].SelectMany(x => x.Symbols).Distinct().Count()}"); }

var cfg = new ConfigurationBuilder().AddUserSecrets("MomentumCommandCenterV2-API-Local").AddEnvironmentVariables().Build();
var key = cfg["MarketData:Alpaca:ApiKey"] ?? Environment.GetEnvironmentVariable("ALPACA_API_KEY");
var secret = cfg["MarketData:Alpaca:ApiSecret"] ?? cfg["MarketData:Alpaca:SecretKey"] ?? Environment.GetEnvironmentVariable("ALPACA_API_SECRET") ?? Environment.GetEnvironmentVariable("ALPACA_SECRET_KEY");
if (key is null || secret is null) { Console.WriteLine("missing credentials"); return; }
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
http.DefaultRequestHeaders.Add("APCA-API-KEY-ID", key);
http.DefaultRequestHeaders.Add("APCA-API-SECRET-KEY", secret);
var gap = TimeSpan.FromSeconds(2); var lastRequest = DateTimeOffset.MinValue; var requests = 0;

async Task<Dictionary<string, MarketBar[]>> Load(string feed, string tf, string session, DateTimeOffset start, DateTimeOffset end, string[] symbols)
{
    var path = $"bars-{feed}-{tf}-{session}.jsonl";
    if (!File.Exists(path))
    {
        if (end > DateTimeOffset.UtcNow.AddMinutes(-16)) throw new InvalidOperationException("not 16 minutes old");
        using var w = new StreamWriter(path + ".part");
        var queue = new Queue<string[]>(symbols.Chunk(100));
        while (queue.Count > 0)
        {
            var chunk = queue.Dequeue(); string? page = null;
            while (true)
            {
                var wait = lastRequest + gap - DateTimeOffset.UtcNow; if (wait > TimeSpan.Zero) await Task.Delay(wait);
                lastRequest = DateTimeOffset.UtcNow; requests++;
                var url = $"https://data.alpaca.markets/v2/stocks/bars?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&timeframe={(tf == "1m" ? "1Min" : "5Min")}&feed={feed}&adjustment=raw&limit=10000&start={start:yyyy-MM-ddTHH:mm:ssZ}&end={end:yyyy-MM-ddTHH:mm:ssZ}" + (page is null ? "" : "&page_token=" + Uri.EscapeDataString(page));
                HttpResponseMessage res;
                try { res = await http.GetAsync(url); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { await Task.Delay(10000); continue; }
                using (res)
                {
                    if ((int)res.StatusCode == 429 || (int)res.StatusCode >= 500) { Console.WriteLine($"{(int)res.StatusCode}; waiting"); await Task.Delay(30000); continue; }
                    if ((int)res.StatusCode == 400 && chunk.Length > 1) { queue.Enqueue(chunk[..(chunk.Length / 2)]); queue.Enqueue(chunk[(chunk.Length / 2)..]); break; }
                    if (!res.IsSuccessStatusCode) { Console.WriteLine($"{feed} {tf} {session} {chunk[0]}: HTTP {(int)res.StatusCode}"); break; }
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("bars", out var obj) && obj.ValueKind == JsonValueKind.Object)
                        foreach (var p in obj.EnumerateObject())
                            foreach (var b in p.Value.EnumerateArray())
                                w.WriteLine(string.Join('|', p.Name, b.GetProperty("t").GetString(), b.GetProperty("o").GetRawText(), b.GetProperty("h").GetRawText(), b.GetProperty("l").GetRawText(), b.GetProperty("c").GetRawText(), b.GetProperty("v").GetRawText()));
                    page = doc.RootElement.TryGetProperty("next_page_token", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                    if (page is null) break;
                }
            }
        }
        w.Close(); File.Move(path + ".part", path);
    }
    var by = new Dictionary<string, List<MarketBar>>();
    foreach (var l in File.ReadLines(path))
    {
        var p = l.Split('|'); double D(int i) => double.Parse(p[i], CultureInfo.InvariantCulture);
        if (!by.TryGetValue(p[0], out var list)) by[p[0]] = list = [];
        // Labelled "iex" in memory only, so the replay's single-feed filter accepts either arm.
        list.Add(new MarketBar(p[0], DateTimeOffset.Parse(p[1], CultureInfo.InvariantCulture).ToUniversalTime(), D(2), D(3), D(4), D(5), (long)D(6), "Alpaca", "iex", tf, "REST"));
    }
    return by.ToDictionary(x => x.Key, x => x.Value.OrderBy(b => b.Timestamp).ToArray());
}

var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
if (args.Length > 0 && args[0] == "features")
{
    using var fo = new StreamWriter("features.jsonl");
    var alerts = File.ReadLines("alerts.jsonl").Select(l => JsonDocument.Parse(l).RootElement).ToList();
    foreach (var g in alerts.GroupBy(a => (Session: a.GetProperty("session").GetString()!, Feed: a.GetProperty("feed").GetString()!)))
    {
        var close = ReadyOutcomeRules.SessionCloseUtc(g.Key.Session)!.Value;
        var open = DateTimeOffset.Parse(g.Key.Session + "T14:30:00Z", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var one = await Load(g.Key.Feed, "1m", g.Key.Session, open, close, []);
        var five = await Load(g.Key.Feed, "5m", g.Key.Session, open, close, []);
        foreach (var a in g)
        {
            var symbol = a.GetProperty("symbol").GetString()!; var t = a.GetProperty("t").GetDateTimeOffset();
            var replay = new HistoricalDecisionReplayService(new Memory(one[symbol], five[symbol]));
            var r = await replay.ReplayAsync(symbol, "Alpaca", "iex", t, false, default, 15);
            var o = one[symbol]; var next = Memory.End(o, t.AddTicks(-1));
            double? entry = next < o.Length && o[next].Timestamp == t ? o[next].Close : null;
            fo.WriteLine(JsonSerializer.Serialize(new { feed = g.Key.Feed, session = g.Key.Session, symbol, t, entryNextClose = entry, replay = r }, web));
        }
    }
    return;
}
using var output = new StreamWriter("alerts.jsonl");
var only = args.Length > 0 ? args : sessions;
foreach (var session in sessions.Where(only.Contains))
{
    var close = ReadyOutcomeRules.SessionCloseUtc(session)!.Value;
    var open = DateTimeOffset.Parse(session + "T14:30:00Z", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
    var symbols = runs[session].SelectMany(x => x.Symbols).Distinct().Order().ToArray();
    foreach (var feed in new[] { "sip", "iex" })
    {
        var clock = Stopwatch.StartNew();
        var one = await Load(feed, "1m", session, open.AddDays(-3).AddHours(-1), close, symbols.Append("SPY").Distinct().ToArray());
        var five = await Load(feed, "5m", session, open.AddDays(-21).AddHours(-1), close, symbols);
        var spy = one["SPY"].ToDictionary(b => b.Timestamp);
        var results = new ConcurrentBag<string>(); var evaluations = 0; var errors = 0;
        Parallel.ForEach(symbols, new ParallelOptions { MaxDegreeOfParallelism = 4 }, symbol =>
        {
            if (!one.TryGetValue(symbol, out var o) || !five.TryGetValue(symbol, out var f)) return;
            var replay = new HistoricalDecisionReplayService(new Memory(o, f));
            (bool Was, DateTimeOffset? Last) state = (false, null); var first = false; var next = 0; string[] watched = [];
            for (var t = open.AddMinutes(1); t < close; t = t.AddMinutes(1))
            {
                while (next < runs[session].Count && runs[session][next].At <= t) watched = runs[session][next++].Symbols;
                if (!watched.Contains(symbol)) continue;
                var i = Memory.End(o, t.AddMinutes(-1)); var j = Memory.End(f, t.AddMinutes(-5));
                var ready = false;
                if (i > 0 && j > 0 && o[i - 1].Timestamp >= t.AddMinutes(-3) && f[j - 1].Timestamp >= t.AddMinutes(-11))
                {
                    try
                    {
                        Interlocked.Increment(ref evaluations);
                        var r = JsonSerializer.SerializeToElement(replay.ReplayAsync(symbol, "Alpaca", "iex", t, false, default, 15).GetAwaiter().GetResult(), web);
                        ready = r.GetProperty("status").GetString() == "REPLAYED" && r.GetProperty("decision").GetProperty("state").ToString() is "Buy" or "2" && r.GetProperty("decision").GetProperty("entryAllowed").GetBoolean();
                    }
                    catch (Exception e) when (e is InvalidOperationException or ArgumentException or ArithmeticException) { Interlocked.Increment(ref errors); }
                }
                var alert = ReadyWatchRules.ShouldAlert(ready, state.Was, state.Last, t);
                state = (ready, alert ? t : state.Last);
                if (!alert) continue;
                var bar = o[i - 1];
                var m = ReadyOutcomeRules.Measure(new ReadyWatchAlert(session, t.AddSeconds(5), symbol, bar.Close, bar.Timestamp, null, null, null, []), o.Where(b => b.Timestamp >= open && b.Timestamp < close).ToArray(), close);
                var from = ReadyOutcomeRules.MeasureFrom(t.AddSeconds(5));
                double? spyPct = spy.TryGetValue(bar.Timestamp, out var a) && spy.TryGetValue(from.AddMinutes(59), out var z) && from.AddMinutes(59) < close ? (z.Close - a.Close) / a.Close * 100 : null;
                var h = JsonSerializer.SerializeToElement(m, web);
                results.Add(JsonSerializer.Serialize(new { feed, session, symbol, t, bar = bar.Timestamp, reference = bar.Close, first = !first, spy60 = spyPct, outcome = h }, web));
                first = true;
            }
        });
        foreach (var line in results) output.WriteLine(line);
        output.Flush();
        Console.WriteLine($"{session} {feed}: evaluations {evaluations}, alerts {results.Count}, errors {errors}, {clock.Elapsed.TotalSeconds:F0}s, requests so far {requests}");
    }
}

sealed class Memory(MarketBar[] one, MarketBar[] five) : IMarketBarObservationStore
{
    /// <summary>Count of bars with Timestamp at or before the limit (bars are sorted).</summary>
    public static int End(MarketBar[] bars, DateTimeOffset limit)
    {
        int lo = 0, hi = bars.Length;
        while (lo < hi) { var mid = (lo + hi) / 2; if (bars[mid].Timestamp <= limit) lo = mid + 1; else hi = mid; }
        return lo;
    }
    public Task<int> AppendAsync(IReadOnlyCollection<MarketBar> bars, CancellationToken ct) => throw new NotSupportedException("read only");
    public Task<IReadOnlyList<MarketBarObservation>> GetLatestAsync(string symbol, string? provider, DateTimeOffset fromUtc, DateTimeOffset toUtc, int limit, CancellationToken ct, string? timeframe = null, string? feed = null)
    {
        var bars = timeframe == "1m" ? one : five;
        var end = End(bars, toUtc); var start = End(bars, fromUtc.AddTicks(-1));
        IReadOnlyList<MarketBarObservation> result = bars[Math.Max(start, end - limit)..end].Select(b => new MarketBarObservation("m", b.Timestamp, "Alpaca", symbol, b.Timestamp, b, "m", null)).ToArray();
        return Task.FromResult(result);
    }
}
