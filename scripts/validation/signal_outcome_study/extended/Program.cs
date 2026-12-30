using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Row = (string T, double O, double H, double L, double C, long V, long N);

// READY signal outcomes on SIP and IEX bars for past counted sessions (operator "Yes, measure it" 2026-12-29).
// Offline and read-only: the live bar store and logs are never written.
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
var cfg = new ConfigurationBuilder().AddUserSecrets("MomentumCommandCenterV2-API-Local").AddEnvironmentVariables().Build();
var key = cfg["MarketData:Alpaca:ApiKey"] ?? Environment.GetEnvironmentVariable("ALPACA_API_KEY");
var secret = cfg["MarketData:Alpaca:ApiSecret"] ?? cfg["MarketData:Alpaca:SecretKey"] ?? Environment.GetEnvironmentVariable("ALPACA_API_SECRET") ?? Environment.GetEnvironmentVariable("ALPACA_SECRET_KEY");
if (key is null || secret is null) { Console.WriteLine("missing credentials"); return; }
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
http.DefaultRequestHeaders.Add("APCA-API-KEY-ID", key);
http.DefaultRequestHeaders.Add("APCA-API-SECRET-KEY", secret);
var gap = TimeSpan.FromMilliseconds(600); var lastRequest = DateTimeOffset.MinValue; var requests = 0;


// Extended test (docs/Research/Signal-Outcome-Extended-Plan-20261229.md): stocks picked from what was known at each moment.
var inv = CultureInfo.InvariantCulture;
if (args.Length > 0 && args[0].StartsWith("wait="))
{
    var until = DateTimeOffset.Parse(args[0][5..], inv).ToUniversalTime();
    if (until > DateTimeOffset.UtcNow) await Task.Delay(until - DateTimeOffset.UtcNow);
    args = args[1..];
}
async Task<JsonDocument?> Get(string url)
{
    while (true)
    {
        var wait = lastRequest + gap - DateTimeOffset.UtcNow; if (wait > TimeSpan.Zero) await Task.Delay(wait);
        lastRequest = DateTimeOffset.UtcNow; requests++;
        HttpResponseMessage res;
        try { res = await http.GetAsync(url); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { await Task.Delay(10000); continue; }
        using (res)
        {
            if ((int)res.StatusCode == 429 || (int)res.StatusCode >= 500) { await Task.Delay(30000); continue; }
            if (res.StatusCode == System.Net.HttpStatusCode.BadRequest) return null;
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode} {url[..Math.Min(url.Length, 120)]}");
            return JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        }
    }
}
async Task<Dictionary<string, List<Row>>> Fetch(string name, string tf, DateTimeOffset start, DateTimeOffset end, string[] symbols)
{
    var path = name + ".txt";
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
                using var doc = await Get($"https://data.alpaca.markets/v2/stocks/bars?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&timeframe={tf}&feed=sip&adjustment=raw&limit=10000&start={start.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&end={end.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}" + (page is null ? "" : "&page_token=" + Uri.EscapeDataString(page)));
                if (doc is null) { if (chunk.Length > 1) { queue.Enqueue(chunk[..(chunk.Length / 2)]); queue.Enqueue(chunk[(chunk.Length / 2)..]); } break; }
                if (doc.RootElement.TryGetProperty("bars", out var obj) && obj.ValueKind == JsonValueKind.Object)
                    foreach (var p in obj.EnumerateObject())
                        foreach (var b in p.Value.EnumerateArray())
                            w.WriteLine(string.Join('|', p.Name, b.GetProperty("t").GetString(), b.GetProperty("o").GetRawText(), b.GetProperty("h").GetRawText(), b.GetProperty("l").GetRawText(), b.GetProperty("c").GetRawText(), b.GetProperty("v").GetRawText(), b.GetProperty("n").GetRawText()));
                page = doc.RootElement.TryGetProperty("next_page_token", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (page is null) break;
            }
        }
        w.Close(); File.Move(path + ".part", path);
    }
    var by = new Dictionary<string, List<Row>>();
    foreach (var l in File.ReadLines(path))
    {
        var p = l.Split('|');
        if (!by.TryGetValue(p[0], out var list)) by[p[0]] = list = [];
        list.Add((p[1], double.Parse(p[2], inv), double.Parse(p[3], inv), double.Parse(p[4], inv), double.Parse(p[5], inv), (long)double.Parse(p[6], inv), (long)double.Parse(p[7], inv)));
    }
    foreach (var v in by.Values) v.Sort((a, b) => string.CompareOrdinal(a.T, b.T));
    return by;
}
static DateTimeOffset Utc(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

// Every US stock Alpaca lists, active or not, except OTC.
if (!File.Exists("assets.txt"))
{
    using var doc = await Get("https://paper-api.alpaca.markets/v2/assets?asset_class=us_equity") ?? throw new InvalidOperationException("no assets");
    File.WriteAllLines("assets.txt", doc.RootElement.EnumerateArray().Where(a => a.GetProperty("exchange").GetString() != "OTC")
        .Select(a => a.GetProperty("symbol").GetString()!).Where(x => x.All(c => char.IsAsciiLetterUpper(c) || c == '.')).Distinct().Order());
}
var assets = File.ReadAllLines("assets.txt");
var daily = await Fetch("daily", "1Day", Utc("2026-10-20T00:00:00Z"), Utc("2026-12-24T23:00:00Z"), assets);
var calendar = daily["SPY"].Select(b => b.T[..10]).ToArray();
Console.WriteLine($"assets {assets.Length}, with daily bars {daily.Count}");

var newSessions = calendar.Where(d => string.CompareOrdinal(d, "2026-11-02") >= 0 && string.CompareOrdinal(d, "2026-12-07") <= 0 && d != "2026-11-27").OrderDescending().ToArray();
var original = new[] { "2026-12-08", "2026-12-09", "2026-12-11", "2026-12-14", "2026-12-16", "2026-12-17", "2026-12-22", "2026-12-23", "2026-12-24" };
var todo = args.Length > 0 ? args : newSessions.Concat(original).ToArray();
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
Console.WriteLine($"{todo.Length} sessions");
foreach (var session in todo)
{
    var outPath = $"alerts-{session}.jsonl";
    if (File.Exists(outPath)) continue;
    var clock = Stopwatch.StartNew();
    var close = ReadyOutcomeRules.SessionCloseUtc(session)!.Value;
    var open = Utc(session + "T14:30:00Z");
    var prior = daily.Where(x => x.Value.Any(b => b.T.StartsWith(session) && b.V > 0))
        .Select(x => (x.Key, Close: x.Value.LastOrDefault(b => string.CompareOrdinal(b.T[..10], session) < 0).C)).ToDictionary(x => x.Key, x => x.Close);
    var all = await Fetch($"all5m-{session}", "5Min", open, close.AddSeconds(-1), prior.Keys.Order().ToArray());

    // 1. Screener lists every 5 minutes, from completed regular-session bars.
    var scans = new List<(DateTimeOffset At, List<(string Symbol, string Source, long Volume, double Price)> Rows)>();
    var cum = new Dictionary<string, (long V, long N, double C)>(); var index = all.Keys.ToDictionary(k => k, _ => 0);
    for (var t = open.AddMinutes(5); t < close; t = t.AddMinutes(5))
    {
        var last = t.AddMinutes(-5).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", inv);
        foreach (var (s, bars) in all)
        {
            var i = index[s];
            while (i < bars.Count && string.CompareOrdinal(bars[i].T, last) <= 0) { cum.TryGetValue(s, out var c); cum[s] = (c.V + bars[i].V, c.N + bars[i].N, bars[i].C); i++; }
            index[s] = i;
        }
        var rows = new List<(string, string, long, double)>();
        foreach (var (name, list) in new (string, IEnumerable<KeyValuePair<string, (long V, long N, double C)>>)[] {
            ("v", cum.OrderByDescending(x => x.Value.V).Take(100)), ("n", cum.OrderByDescending(x => x.Value.N).Take(100)),
            ("g", cum.Where(x => prior[x.Key] > 0).OrderByDescending(x => x.Value.C / prior[x.Key]).Take(50)) })
            rows.AddRange(list.Select(x => (x.Key, name, x.Value.V, x.Value.C)));
        if (cum.TryGetValue("VXX", out var vxx)) rows.Add(("VXX", "s", vxx.V, vxx.C));
        scans.Add((t, rows));
    }

    // 2. MCC's own scan and ranking on those lists.
    var universe = scans.SelectMany(x => x.Rows.Where(r => r.Price is >= 3 and <= 501).Select(r => r.Symbol)).Distinct().Order().ToArray();
    var five = await Fetch($"five-{session}", "5Min", open.AddDays(-21).AddHours(-1), close, universe);
    var regular = five.ToDictionary(x => x.Key, x => x.Value.Select(b => new AutoScanBar(Utc(b.T), (decimal)b.O, (decimal)b.H, (decimal)b.L, (decimal)b.C, b.V, null))
        .Where(b => AutoMomentumScanRules.IsRegularSessionBar(b.Timestamp)).ToList());
    var runs = new List<(DateTimeOffset At, string[] Symbols)>();
    foreach (var (at, rows) in scans)
    {
        List<AutoScanScreenerRow> Of(string source, bool volume) => rows.Where(r => r.Source == source).Select(r => new AutoScanScreenerRow(r.Symbol, volume ? r.Volume : null, null, null, null)).ToList();
        var merged = AutoMomentumScanService.MergeUniverse(Of("v", true), Of("n", true), Of("g", false));
        var price = rows.GroupBy(r => r.Symbol).ToDictionary(g => g.Key, g => (g.First().Price, g.First().Volume));
        if (price.ContainsKey("VXX") && !merged.ContainsKey("VXX")) merged["VXX"] = (null, []);
        var candidates = merged.Where(m => price[m.Key].Price is >= 3 and <= 501)
            .OrderByDescending(m => m.Value.Volume ?? -1).ThenBy(m => m.Key, StringComparer.Ordinal).Take(150)
            .Select(m =>
            {
                var last = (decimal)price[m.Key].Price; decimal? pc = prior[m.Key] > 0 ? (decimal)prior[m.Key] : null;
                var row = new AutoScanUniverseRow(m.Key, last, "sip_5m_close", m.Value.Volume, pc, "sip_delayed_daily",
                    pc is null ? null : Math.Round((last / pc.Value - 1m) * 100m, 2), m.Value.Sources, m.Value.Volume is null ? price[m.Key].Volume : null);
                var history = regular.TryGetValue(m.Key, out var h) ? h.Where(b => b.Timestamp >= at.AddDays(-6) && b.Timestamp <= at.AddMinutes(-5)).ToList() : [];
                return AutoMomentumScanService.Evaluate(row, history, false, at);
            }).ToList();
        runs.Add((at.AddSeconds(30), AutoMomentumScanService.Rank(candidates).Where(c => c.Flagged).Take(60).Select(c => c.Universe.Symbol).ToArray()));
    }
    var symbols = runs.SelectMany(x => x.Symbols).Distinct().Order().ToArray();
    var oneRows = await Fetch($"one-{session}", "1Min", open.AddDays(-3).AddHours(-1), close, symbols.Append("SPY").Distinct().ToArray());
    static MarketBar[] Bars(string s, string tf, List<Row> rows) => rows.Select(b => new MarketBar(s, Utc(b.T), b.O, b.H, b.L, b.C, b.V, "Alpaca", "iex", tf, "REST")).ToArray();
    var one = oneRows.ToDictionary(x => x.Key, x => Bars(x.Key, "1m", x.Value));
    var spy = one["SPY"].ToDictionary(b => b.Timestamp);

    // 3. Replay each watched symbol minute by minute.
    var results = new ConcurrentBag<string>(); var evaluations = 0; var errors = 0;
    Parallel.ForEach(symbols, new ParallelOptions { MaxDegreeOfParallelism = 8 }, symbol =>
    {
        if (!one.TryGetValue(symbol, out var o) || !five.TryGetValue(symbol, out var fr)) return;
        var f = Bars(symbol, "5m", fr);
        var replay = new HistoricalDecisionReplayService(new Memory(o, f));
        (bool Was, DateTimeOffset? Last) state = (false, null); var first = false; var next = 0; string[] watched = [];
        for (var t = open.AddMinutes(1); t < close; t = t.AddMinutes(1))
        {
            while (next < runs.Count && runs[next].At <= t) watched = runs[next++].Symbols;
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
            results.Add(JsonSerializer.Serialize(new { session, symbol, t, bar = bar.Timestamp, reference = bar.Close, priorClose = prior.GetValueOrDefault(symbol), first = !first, spy60 = spyPct, outcome = JsonSerializer.SerializeToElement(m, web) }, web));
            first = true;
        }
    });
    File.WriteAllLines(outPath, results);
    File.WriteAllText($"watched-{session}.txt", string.Join('\n', symbols));
    File.Delete($"all5m-{session}.txt");
    Console.WriteLine($"{session}: universe {universe.Length}, watched {symbols.Length}, evaluations {evaluations}, alerts {results.Count}, errors {errors}, {clock.Elapsed.TotalSeconds:F0}s, requests {requests}");
}
Console.WriteLine("done");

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
