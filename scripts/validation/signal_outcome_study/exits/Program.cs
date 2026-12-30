using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using MomentumCommandCenterV2.API.MarketData;

// READY entry with sell-signal exits (docs/Research/Signal-Exit-Test-Plan-20261230.md). Offline, from the extended test's saved bars.
// Args: <data folder> [wait=ISO] [sessions...]   or   check <symbol> <date>   (prints the rebuilt TOS sell states)
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
var inv = CultureInfo.InvariantCulture;
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
static DateTimeOffset Utc(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

if (args[0] == "check")
{
    var cfg = new ConfigurationBuilder().AddUserSecrets("MomentumCommandCenterV2-API-Local").AddEnvironmentVariables().Build();
    using var http = new HttpClient();
    http.DefaultRequestHeaders.Add("APCA-API-KEY-ID", cfg["MarketData:Alpaca:ApiKey"]);
    http.DefaultRequestHeaders.Add("APCA-API-SECRET-KEY", cfg["MarketData:Alpaca:ApiSecret"] ?? cfg["MarketData:Alpaca:SecretKey"]);
    var day = Utc(args[2] + "T00:00:00Z"); var end = day.AddDays(1) < DateTimeOffset.UtcNow.AddMinutes(-17) ? day.AddDays(1) : DateTimeOffset.UtcNow.AddMinutes(-17);
    var list = new List<MarketBar>(); string? page = null;
    do
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://data.alpaca.markets/v2/stocks/bars?symbols={args[1]}&timeframe=1Min&feed=sip&adjustment=raw&limit=10000&start={day.AddDays(-3):yyyy-MM-ddTHH:mm:ssZ}&end={end.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}" + (page is null ? "" : "&page_token=" + Uri.EscapeDataString(page))));
        foreach (var b in doc.RootElement.GetProperty("bars").GetProperty(args[1]).EnumerateArray())
            list.Add(new MarketBar(args[1], b.GetProperty("t").GetDateTimeOffset(), b.GetProperty("o").GetDouble(), b.GetProperty("h").GetDouble(), b.GetProperty("l").GetDouble(), b.GetProperty("c").GetDouble(), b.GetProperty("v").GetInt64(), "Alpaca", "iex", "1m", "REST"));
        page = doc.RootElement.TryGetProperty("next_page_token", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
    } while (page is not null);
    var st = Tos.States(list.ToArray());
    for (var i = 0; i < list.Count; i++)
        if (list[i].Timestamp >= day.AddHours(15) && list[i].Timestamp < day.AddHours(16.5))
            Console.WriteLine($"{list[i].Timestamp.AddHours(-7):HH:mm} AZ close {list[i].Close} {(st[i].Sell ? "SELL" : st[i].Prepare ? "PREPARE TO SELL" : "")}");
    return;
}

var dir = args[0]; var rest = args[1..];
if (rest.Length > 0 && rest[0].StartsWith("wait="))
{
    var until = Utc(rest[0][5..]);
    if (until > DateTimeOffset.UtcNow) await Task.Delay(until - DateTimeOffset.UtcNow);
    rest = rest[1..];
}
Dictionary<string, MarketBar[]> Load(string name, string tf)
{
    var by = new Dictionary<string, List<MarketBar>>();
    foreach (var l in File.ReadLines(Path.Combine(dir, name + ".txt")))
    {
        var p = l.Split('|');
        if (!by.TryGetValue(p[0], out var list)) by[p[0]] = list = [];
        list.Add(new MarketBar(p[0], Utc(p[1]), double.Parse(p[2], inv), double.Parse(p[3], inv), double.Parse(p[4], inv), double.Parse(p[5], inv), (long)double.Parse(p[6], inv), "Alpaca", "iex", tf, "REST"));
    }
    return by.ToDictionary(x => x.Key, x => x.Value.OrderBy(b => b.Timestamp).ToArray());
}
var sessions = rest.Length > 0 ? rest : Directory.GetFiles(dir, "alerts-*.jsonl").Select(f => Path.GetFileNameWithoutExtension(f)[7..]).Order().ToArray();
foreach (var session in sessions)
{
    var one = Load($"one-{session}", "1m"); var five = Load($"five-{session}", "5m");
    var spy = one["SPY"].ToDictionary(b => b.Timestamp);
    var eod = Utc(session + "T20:55:00Z");
    var firsts = File.ReadLines(Path.Combine(dir, $"alerts-{session}.jsonl")).Select(l => JsonDocument.Parse(l).RootElement)
        .Where(a => a.GetProperty("first").GetBoolean()).ToArray();
    var results = new System.Collections.Concurrent.ConcurrentBag<string>(); var errors = 0;
    Parallel.ForEach(firsts, new ParallelOptions { MaxDegreeOfParallelism = 4 }, a =>
    {
        var symbol = a.GetProperty("symbol").GetString()!; var t = a.GetProperty("t").GetDateTimeOffset();
        var o = one[symbol]; var f = five[symbol];
        var index = o.Select((b, i) => (b.Timestamp, i)).ToDictionary(x => x.Timestamp, x => x.i);
        var tos = Tos.States(o);
        var replay = new HistoricalDecisionReplayService(new Memory(o, f));
        foreach (var version in new[] { "A", "B", "C" })
        {
            string? why = null; DateTimeOffset exitAt = eod;
            if (!index.TryGetValue(t, out var entry)) why = "no entry bar";
            else
            {
                var reason = "end of day";
                for (var i = entry; i < o.Length && o[i].Timestamp < eod.AddMinutes(-1); i++)
                {
                    var sell = version == "A" ? tos[i].Sell || tos[i].Prepare : version == "B" && tos[i].Sell;
                    if (version == "C")
                    {
                        var at = o[i].Timestamp.AddMinutes(1); var j = Memory.End(f, at.AddMinutes(-5));
                        if (j == 0 || f[j - 1].Timestamp < at.AddMinutes(-11)) continue;
                        try
                        {
                            var r = JsonSerializer.SerializeToElement(replay.ReplayAsync(symbol, "Alpaca", "iex", at, true, default, 15).GetAwaiter().GetResult(), web);
                            if (r.GetProperty("status").GetString() == "REPLAYED")
                                sell = r.GetProperty("decision").GetProperty("state").ToString() is "PrepareSell" or "ConfirmedWeakness" or "Breakdown"
                                    || (int.TryParse(r.GetProperty("decision").GetProperty("state").ToString(), out var n) && Enum.GetName(typeof(MomentumCommandCenterV2.Core.Models.Enums.SignalState), n) is "PrepareSell" or "ConfirmedWeakness" or "Breakdown");
                        }
                        catch (Exception e) when (e is InvalidOperationException or ArgumentException or ArithmeticException) { Interlocked.Increment(ref errors); }
                    }
                    if (!sell) continue;
                    exitAt = o[i].Timestamp.AddMinutes(1); reason = "signal"; break;
                }
                if (!index.TryGetValue(exitAt, out var exit)) why = "no exit bar";
                else
                {
                    var buy = o[entry].Open; var sold = o[exit].Open;
                    double? spyPct = spy.TryGetValue(t, out var s0) && spy.TryGetValue(exitAt, out var s1) ? (s1.Open - s0.Open) / s0.Open * 100 : null;
                    var low = exit > entry ? o[entry..exit].Min(b => b.Low) : buy;
                    results.Add(JsonSerializer.Serialize(new { session, symbol, version, t, exitAt, reason, buy, sold, pct = (sold - buy) / buy * 100, spy = spyPct, minutes = (exitAt - t).TotalMinutes, worst = (Math.Min(low, sold) - buy) / buy * 100 }, web));
                    continue;
                }
            }
            results.Add(JsonSerializer.Serialize(new { session, symbol, version, t, unscored = why }, web));
        }
    });
    File.WriteAllLines($"trades-{session}.jsonl", results);
    Console.WriteLine($"{session}: first alerts {firsts.Length}, rows {results.Count}, errors {errors}");
}
Console.WriteLine("done");

/// <summary>The Thinkorswim 1M study's PREPARE TO SELL and SELL conditions, per completed bar.</summary>
static class Tos
{
    public static (bool Prepare, bool Sell)[] States(MarketBar[] b)
    {
        var result = new (bool, bool)[b.Length];
        double e9 = 0, e20 = 0, e12 = 0, e26 = 0, signal = 0, gain = 0, move = 0; double pv = 0, v = 0; var date = DateOnly.MinValue;
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        for (var i = 0; i < b.Length; i++)
        {
            var c = b[i].Close;
            e9 = i == 0 ? c : e9 + (c - e9) * 2 / 10; e20 = i == 0 ? c : e20 + (c - e20) * 2 / 21;
            e12 = i == 0 ? c : e12 + (c - e12) * 2 / 13; e26 = i == 0 ? c : e26 + (c - e26) * 2 / 27;
            var macd = e12 - e26; signal = i == 0 ? macd : signal + (macd - signal) * 2 / 10;
            // RSI(14), Wilder's: seeded with the first 14 changes, then smoothed.
            if (i > 0)
            {
                var d = c - b[i - 1].Close; var n = Math.Min(i, 14);
                gain += (d - gain) / n; move += (Math.Abs(d) - move) / n;
            }
            var rsi = i >= 14 && move > 0 ? 50 * (gain / move + 1) : double.NaN;
            var local = TimeZoneInfo.ConvertTime(b[i].Timestamp, eastern);
            var today = DateOnly.FromDateTime(local.DateTime);
            if (today != date) { date = today; pv = 0; v = 0; }
            if (local.TimeOfDay >= new TimeSpan(9, 30, 0) && local.TimeOfDay < new TimeSpan(16, 0, 0)) { pv += (b[i].High + b[i].Low + c) / 3 * b[i].Volume; v += b[i].Volume; }
            var vwap = v > 0 ? pv / v : c;
            var bear = macd < signal;
            result[i] = ((c < e20 && rsi < 50) || (c < vwap && bear), c < vwap && c < e9 && e9 < e20 && rsi < 45 && bear);
        }
        return result;
    }
}

sealed class Memory(MarketBar[] one, MarketBar[] five) : IMarketBarObservationStore
{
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
