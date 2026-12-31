using System.Text.Json;
using Microsoft.Extensions.Configuration;
using MomentumCommandCenterV2.API.MarketData;
var cfg = new ConfigurationBuilder().AddUserSecrets("MomentumCommandCenterV2-API-Local").AddEnvironmentVariables().Build();
using var http = new HttpClient();
http.DefaultRequestHeaders.Add("APCA-API-KEY-ID", cfg["MarketData:Alpaca:ApiKey"]);
http.DefaultRequestHeaders.Add("APCA-API-SECRET-KEY", cfg["MarketData:Alpaca:ApiSecret"] ?? cfg["MarketData:Alpaca:SecretKey"]);
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var real = new JsonlMarketBarObservationStore();
foreach (var c in "NUAI:22:07:58:1 USAR:22:07:50:0 SQQQ:22:13:16:0 EROC:23:08:06:0 ANT:29:08:17:0 USAR:29:08:30:1 UAMY:29:08:30:1 RGTI:29:08:35:1 IONQ:29:08:35:1 ALOY:29:08:37:1 VELO:29:08:51:0 MRVL:29:13:37:1 SOXS:31:07:47:0 DRAM:31:08:05:1 PURR:31:08:05:0 EH:31:08:41:1 BB:31:08:41:0".Split(' '))
{
    var p = c.Split(':'); var symbol = p[0];
    var alertBar = DateTimeOffset.Parse($"2026-12-{p[1]}T{p[2]}:{p[3]}:00-07:00").ToUniversalTime();
    var from = alertBar.AddMinutes(-2).AddSeconds(65); var to = alertBar.AddMinutes(2).AddSeconds(65);
    if (to > DateTimeOffset.UtcNow.AddMinutes(-16)) { Console.WriteLine($"{symbol}: not 16 minutes old yet"); continue; }
    var sip = new List<MarketBar>(); string? page = null;
    do
    {
        var url = $"https://data.alpaca.markets/v2/stocks/{symbol}/bars?timeframe=1Min&feed=sip&adjustment=raw&limit=10000&start={to.AddDays(-22):yyyy-MM-ddTHH:mm:ssZ}&end={to:yyyy-MM-ddTHH:mm:ssZ}" + (page is null ? "" : "&page_token=" + page);
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        foreach (var b in doc.RootElement.GetProperty("bars").EnumerateArray())
            sip.Add(new MarketBar(symbol, b.GetProperty("t").GetDateTimeOffset(), b.GetProperty("o").GetDouble(), b.GetProperty("h").GetDouble(), b.GetProperty("l").GetDouble(), b.GetProperty("c").GetDouble(), b.GetProperty("v").GetInt64(), "Alpaca", "iex", "1m", "REST"));
        page = doc.RootElement.TryGetProperty("next_page_token", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
    } while (page is not null);
    MarketBar[] Five(DateTimeOffset t) => sip.Where(b => b.Timestamp.AddMinutes(1) <= t)
        .GroupBy(b => new DateTimeOffset(b.Timestamp.UtcTicks - b.Timestamp.UtcTicks % TimeSpan.FromMinutes(5).Ticks, TimeSpan.Zero))
        .Where(g => g.Key.AddMinutes(5) <= t)
        .Select(g => new MarketBar(symbol, g.Key, g.First().Open, g.Max(x => x.High), g.Min(x => x.Low), g.Last().Close, g.Sum(x => x.Volume), "Alpaca", "iex", "5m", "REST")).ToArray();
    Console.WriteLine($"== {symbol} sip 1m bars={sip.Count}");
    var printed = false;
    foreach (var useSip in new[] { false, true })
        for (var t = from; t <= to; t = t.AddMinutes(1))
        {
            IMarketBarObservationStore store = useSip ? new Memory(sip.Where(b => b.Timestamp.AddMinutes(1) <= t).ToArray(), Five(t)) : real;
            var j = JsonSerializer.SerializeToElement(await new HistoricalDecisionReplayService(store).ReplayAsync(symbol, "Alpaca", "iex", t, false, default, 15), web);
            var bar = t.AddMinutes(-1);
            Console.WriteLine($"{(useSip ? "SIP" : "IEX")}|{c}|{(int)Math.Round((bar - alertBar).TotalMinutes - 0.08)}|" + j.GetRawText());
            printed = true;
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
