using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: AutoScanSourceStatus
/// PURPOSE: Outcome of one provider request in a scan run (shown on the Dashboard so a refused or failed source is visible).
/// WHEN CALLED: Recorded by <see cref="AlpacaAutoScanClient"/> for every request.
/// </summary>
public sealed record AutoScanSourceStatus(string Source, string Feed, int? HttpStatus, bool Ok, int Items, string? Error);

/// <summary>
/// TYPE: AutoScanScreenerRow
/// PURPOSE: One row from Alpaca's most-actives (consolidated day volume and trade count) or movers (percent change) screener.
/// WHEN CALLED: Returned by <see cref="AlpacaAutoScanClient.GetMostActivesAsync"/> and <see cref="AlpacaAutoScanClient.GetGainersAsync"/>.
/// </summary>
public sealed record AutoScanScreenerRow(string Symbol, long? Volume, long? TradeCount, decimal? PercentChange, decimal? Price);

/// <summary>
/// TYPE: AutoScanSnapshot
/// PURPOSE: IEX latest trade for one symbol (live "Last" price), with its timestamp.
/// WHEN CALLED: Returned by <see cref="AlpacaAutoScanClient.GetLatestTradesAsync"/>.
/// </summary>
public sealed record AutoScanSnapshot(string Symbol, decimal? LastPrice, DateTimeOffset? LastTradeUtc, decimal? IexPreviousClose);

/// <summary>
/// TYPE: AlpacaAutoScanClient
/// PURPOSE: Free-plan data access for the automatic scanner.
/// - Universe: Alpaca screener most-actives (by volume and by trades, top 100 each) and movers (top 50 gainers). Alpaca
///   documents these as based on real-time SIP data; they are lists, not bar requests.
/// - Live price: latest trade (multi-symbol snapshots) on <see cref="LiveFeed"/>.
/// - 5m bars: <see cref="LiveFeed"/>. IEX (the default) is partial-exchange; volume conditions are then approximate and
///   labelled. SIP only when MarketData:Alpaca:Feed=sip, which needs a paid real-time entitlement.
/// - Prior close: completed SIP Daily bars with the request end at least 16 minutes old (operator exception
///   2026-11-14, MarketData:Alpaca:DailyFeed=sip_delayed); otherwise the IEX snapshot's previous daily bar, labelled.
/// - Day volume floor: 5m SIP bars that all ended at least 16 minutes ago (operator decision 2026-12-14,
///   MarketData:Alpaca:AllowDelayedSipDayVolume).
/// No recent SIP bar requests are made while the live feed is IEX.
/// WHEN CALLED: By <see cref="AutoMomentumScanService"/> once per scan run.
/// </summary>
public sealed class AlpacaAutoScanClient(HttpClient client, IConfiguration configuration)
{
    private const int SymbolChunk = 100;
    private readonly string? _key = configuration["MarketData:Alpaca:ApiKey"] ?? Environment.GetEnvironmentVariable("ALPACA_API_KEY");
    private readonly string? _secret = configuration["MarketData:Alpaca:ApiSecret"] ?? Environment.GetEnvironmentVariable("ALPACA_API_SECRET");
    private readonly string _dailyFeed = (configuration["MarketData:Alpaca:DailyFeed"] ?? "").Trim().ToLowerInvariant();

    /// <summary>
    /// PURPOSE: The feed for live snapshots and 1m/5m bars: "sip" only when MarketData:Alpaca:Feed is exactly sip,
    /// otherwise "iex", so a missing or mistyped value never sends a recent SIP request.
    /// WHEN CALLED: By every live snapshot and bar request.
    /// </summary>
    public string LiveFeed => string.Equals(configuration["MarketData:Alpaca:Feed"]?.Trim(), "sip", StringComparison.OrdinalIgnoreCase) ? "sip" : "iex";

    /// <summary>PURPOSE: True when Alpaca credentials are configured. WHEN CALLED: Before each scan run.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_key) && !string.IsNullOrWhiteSpace(_secret);

    /// <summary>PURPOSE: True when completed Daily bars may be requested on delayed SIP. WHEN CALLED: When choosing the prior-close source.</summary>
    public bool UsesDelayedSipDaily => _dailyFeed == "sip_delayed";

    /// <summary>PURPOSE: True when today's delayed-SIP volume may be read as a lower bound (operator decision 2026-12-14). WHEN CALLED: Each scan run.</summary>
    public bool UsesDelayedSipDayVolume => bool.TryParse(configuration["MarketData:Alpaca:AllowDelayedSipDayVolume"], out var allowed) && allowed;

    /// <summary>
    /// PURPOSE: Today's consolidated volume so far as a lower bound: the sum of 5m SIP bars from 04:00 Eastern whose
    /// start is at least 21 minutes old, so every bar ended at least 16 minutes ago and no recent SIP data is requested.
    /// A symbol with no bars is left out (unknown), never zero.
    /// WHEN CALLED: Once per scan run for symbols without screener day volume, when <see cref="UsesDelayedSipDayVolume"/> is true.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, long>> GetDelayedSipVolumeFloorsAsync(
        IReadOnlyList<string> symbols, DateOnly sessionDate, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        const string source = "day volume floor (5m bars)";
        const string feed = "sip (delayed ≥16 min)";
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var start = AutoMomentumScanRules.EasternMidnightUtc(sessionDate).AddHours(4);
        var end = nowUtc - AlpacaDailyMarketDataClient.SipDelay - TimeSpan.FromMinutes(5);
        var sessionEnd = start.AddHours(16);
        if (end > sessionEnd) end = sessionEnd;
        if (end <= start) return result;
        foreach (var chunk in symbols.Chunk(SymbolChunk))
        {
            var bars = new Dictionary<string, List<AutoScanBar>>(StringComparer.OrdinalIgnoreCase);
            string? pageToken = null;
            var pages = 0;
            do
            {
                var url = $"v2/stocks/bars?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&timeframe=5Min" +
                          $"&start={Uri.EscapeDataString(start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                          $"&end={Uri.EscapeDataString(end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                          "&limit=10000&feed=sip&sort=asc" +
                          (pageToken is null ? "" : "&page_token=" + Uri.EscapeDataString(pageToken));
                var (status, body) = await SendAsync(url, ct);
                if (status != HttpStatusCode.OK) { log.Add(Fail(source, feed, status, body)); break; }
                pageToken = ParseBars(body, bars, null, null);
                pages++;
            } while (pageToken is not null && pages < 20);
            foreach (var (symbol, list) in bars)
                if (list.Count > 0) result[symbol] = list.Sum(b => b.Volume);
            log.Add(new AutoScanSourceStatus(source, feed, 200, true, chunk.Count(result.ContainsKey), pages >= 20 ? "Stopped after 20 pages." : null));
        }
        return result;
    }

    /// <summary>
    /// PURPOSE: Reads the most-actives screener ranked by "volume" or "trades" (top 1–100).
    /// WHEN CALLED: Twice per scan run.
    /// </summary>
    public async Task<IReadOnlyList<AutoScanScreenerRow>> GetMostActivesAsync(string by, int top, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        var source = $"screener most-actives by {by}";
        var (status, body) = await SendAsync($"v1beta1/screener/stocks/most-actives?by={by}&top={top}", ct);
        if (status != HttpStatusCode.OK) { log.Add(Fail(source, "sip (screener)", status, body)); return Array.Empty<AutoScanScreenerRow>(); }
        var rows = ParseMostActives(body);
        log.Add(new AutoScanSourceStatus(source, "sip (screener)", (int)status, true, rows.Count, null));
        return rows;
    }

    /// <summary>
    /// PURPOSE: Reads the movers screener and returns the gainers.
    /// WHEN CALLED: Once per scan run.
    /// </summary>
    public async Task<IReadOnlyList<AutoScanScreenerRow>> GetGainersAsync(int top, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        const string source = "screener movers (gainers)";
        var (status, body) = await SendAsync($"v1beta1/screener/stocks/movers?top={top}", ct);
        if (status != HttpStatusCode.OK) { log.Add(Fail(source, "sip (screener)", status, body)); return Array.Empty<AutoScanScreenerRow>(); }
        var rows = ParseGainers(body);
        log.Add(new AutoScanSourceStatus(source, "sip (screener)", (int)status, true, rows.Count, null));
        return rows;
    }

    /// <summary>
    /// PURPOSE: Reads live-feed snapshots (latest trade and previous daily bar) for many symbols.
    /// WHEN CALLED: Once per scan run for the whole universe.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, AutoScanSnapshot>> GetLatestTradesAsync(IReadOnlyList<string> symbols, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        var result = new Dictionary<string, AutoScanSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in symbols.Chunk(SymbolChunk))
        {
            var (status, body) = await SendAsync($"v2/stocks/snapshots?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&feed={LiveFeed}", ct);
            if (status != HttpStatusCode.OK) { log.Add(Fail("snapshots (latest trade)", LiveFeed, status, body)); continue; }
            var parsed = ParseSnapshots(body);
            foreach (var pair in parsed) result[pair.Key] = pair.Value;
            log.Add(new AutoScanSourceStatus("snapshots (latest trade)", LiveFeed, (int)status, true, parsed.Count, null));
        }
        return result;
    }

    /// <summary>
    /// PURPOSE: Reads completed 5m live-feed bars for many symbols between from and to (paged), keeping only regular-session
    /// bars whose close time is at or before <paramref name="nowUtc"/>.
    /// WHEN CALLED: Once per scan run for symbols that pass the price prefilter.
    /// </summary>
    public Task<IReadOnlyDictionary<string, List<AutoScanBar>>> GetFiveMinuteBarsAsync(
        IReadOnlyList<string> symbols, DateTimeOffset from, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct) =>
        GetLiveBarsAsync(symbols, from, nowUtc, "5Min", TimeSpan.FromMinutes(5), "5m bars", log, ct);

    /// <summary>
    /// PURPOSE: Reads completed 1m live-feed regular-session bars (same rules as the 5m reader) for the Morning leaders'
    /// distance from VWAP, measured like the READY 1M extension block.
    /// WHEN CALLED: Once per scan run after the opening drive, for the Morning leaders only (at most 20 symbols).
    /// </summary>
    public Task<IReadOnlyDictionary<string, List<AutoScanBar>>> GetOneMinuteBarsAsync(
        IReadOnlyList<string> symbols, DateTimeOffset from, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct) =>
        GetLiveBarsAsync(symbols, from, nowUtc, "1Min", TimeSpan.FromMinutes(1), "1m bars (Morning leaders)", log, ct);

    /// <summary>
    /// PURPOSE: Shared paged multi-symbol live-feed bar reader; keeps only completed regular-session bars.
    /// WHEN CALLED: By the 5m and 1m bar readers.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, List<AutoScanBar>>> GetLiveBarsAsync(
        IReadOnlyList<string> symbols, DateTimeOffset from, DateTimeOffset nowUtc, string alpacaTimeframe, TimeSpan timeframe,
        string label, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        var result = new Dictionary<string, List<AutoScanBar>>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in symbols.Chunk(SymbolChunk))
        {
            string? pageToken = null;
            var pages = 0;
            do
            {
                var url = $"v2/stocks/bars?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&timeframe={alpacaTimeframe}" +
                          $"&start={Uri.EscapeDataString(from.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                          $"&end={Uri.EscapeDataString(nowUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                          "&limit=10000&feed=" + LiveFeed + "&adjustment=split&sort=asc" +
                          (pageToken is null ? "" : "&page_token=" + Uri.EscapeDataString(pageToken));
                var (status, body) = await SendAsync(url, ct);
                if (status != HttpStatusCode.OK) { log.Add(Fail(label, LiveFeed, status, body)); break; }
                pageToken = ParseBars(body, result, nowUtc, timeframe);
                pages++;
            } while (pageToken is not null && pages < 20);
            log.Add(new AutoScanSourceStatus(label, LiveFeed, 200, true, chunk.Count(s => result.ContainsKey(s)), pages >= 20 ? "Stopped after 20 pages." : null));
        }
        return result;
    }

    /// <summary>
    /// PURPOSE: Reads the latest completed Daily close before <paramref name="sessionDate"/> on delayed SIP. The request
    /// end is midnight Eastern of the session date, capped at now − 16 minutes, so no recent SIP data is requested.
    /// WHEN CALLED: Once per scan run when <see cref="UsesDelayedSipDaily"/> is true.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, decimal>> GetPriorSipClosesAsync(
        IReadOnlyList<string> symbols, DateOnly sessionDate, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var end = AutoMomentumScanRules.EasternMidnightUtc(sessionDate);
        var cap = nowUtc - AlpacaDailyMarketDataClient.SipDelay;
        if (end > cap) end = cap;
        var start = end.AddDays(-10);
        foreach (var chunk in symbols.Chunk(SymbolChunk))
        {
            var bars = new Dictionary<string, List<AutoScanBar>>(StringComparer.OrdinalIgnoreCase);
            var url = $"v2/stocks/bars?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&timeframe=1Day" +
                      $"&start={Uri.EscapeDataString(start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                      $"&end={Uri.EscapeDataString(end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                      "&limit=10000&feed=sip&adjustment=split&sort=asc";
            var (status, body) = await SendAsync(url, ct);
            if (status != HttpStatusCode.OK) { log.Add(Fail("prior Daily close", "sip (delayed ≥16 min)", status, body)); continue; }
            ParseBars(body, bars, null, null);
            foreach (var (symbol, list) in bars)
            {
                var prior = list.Where(b => AutoMomentumScanRules.EasternDate(b.Timestamp) < sessionDate).LastOrDefault();
                if (prior is not null) result[symbol] = prior.Close;
            }
            log.Add(new AutoScanSourceStatus("prior Daily close", "sip (delayed ≥16 min)", (int)status, true, chunk.Count(s => result.ContainsKey(s)), null));
        }
        return result;
    }

    /// <summary>
    /// PURPOSE: Reads completed Daily bars (about 35 calendar days) before <paramref name="sessionDate"/> on delayed SIP,
    /// split-adjusted, for the Morning leaders' Daily ATR. Same rules as <see cref="GetPriorSipClosesAsync"/>: the end is
    /// midnight Eastern of the session date, capped at now − 16 minutes, so no recent SIP data is requested.
    /// WHEN CALLED: Once per new Morning leader per session, when <see cref="UsesDelayedSipDaily"/> is true.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, List<AutoScanBar>>> GetSipDailyBarsAsync(
        IReadOnlyList<string> symbols, DateOnly sessionDate, DateTimeOffset nowUtc, List<AutoScanSourceStatus> log, CancellationToken ct)
    {
        var result = new Dictionary<string, List<AutoScanBar>>(StringComparer.OrdinalIgnoreCase);
        var end = AutoMomentumScanRules.EasternMidnightUtc(sessionDate);
        var cap = nowUtc - AlpacaDailyMarketDataClient.SipDelay;
        if (end > cap) end = cap;
        var start = end.AddDays(-35);
        foreach (var chunk in symbols.Chunk(SymbolChunk))
        {
            var url = $"v2/stocks/bars?symbols={Uri.EscapeDataString(string.Join(',', chunk))}&timeframe=1Day" +
                      $"&start={Uri.EscapeDataString(start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                      $"&end={Uri.EscapeDataString(end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
                      "&limit=10000&feed=sip&adjustment=split&sort=asc";
            var (status, body) = await SendAsync(url, ct);
            if (status != HttpStatusCode.OK) { log.Add(Fail("Daily bars (Morning leaders)", "sip (delayed ≥16 min)", status, body)); continue; }
            ParseBars(body, result, null, null);
            log.Add(new AutoScanSourceStatus("Daily bars (Morning leaders)", "sip (delayed ≥16 min)", (int)status, true, chunk.Count(s => result.ContainsKey(s)), null));
        }
        return result;
    }

    /// <summary>PURPOSE: Parses a most-actives response. WHEN CALLED: By <see cref="GetMostActivesAsync"/> and unit tests.</summary>
    public static List<AutoScanScreenerRow> ParseMostActives(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var rows = new List<AutoScanScreenerRow>();
        if (!doc.RootElement.TryGetProperty("most_actives", out var items) || items.ValueKind != JsonValueKind.Array) return rows;
        foreach (var item in items.EnumerateArray())
        {
            var symbol = item.TryGetProperty("symbol", out var s) ? s.GetString() : null;
            if (string.IsNullOrWhiteSpace(symbol)) continue;
            rows.Add(new AutoScanScreenerRow(symbol.ToUpperInvariant(), Long(item, "volume"), Long(item, "trade_count"), null, null));
        }
        return rows;
    }

    /// <summary>PURPOSE: Parses the gainers of a movers response. WHEN CALLED: By <see cref="GetGainersAsync"/> and unit tests.</summary>
    public static List<AutoScanScreenerRow> ParseGainers(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var rows = new List<AutoScanScreenerRow>();
        if (!doc.RootElement.TryGetProperty("gainers", out var items) || items.ValueKind != JsonValueKind.Array) return rows;
        foreach (var item in items.EnumerateArray())
        {
            var symbol = item.TryGetProperty("symbol", out var s) ? s.GetString() : null;
            if (string.IsNullOrWhiteSpace(symbol)) continue;
            rows.Add(new AutoScanScreenerRow(symbol.ToUpperInvariant(), null, null, Dec(item, "percent_change"), Dec(item, "price")));
        }
        return rows;
    }

    /// <summary>PURPOSE: Parses a multi-symbol snapshots response (top-level object keyed by symbol). WHEN CALLED: By <see cref="GetLatestTradesAsync"/> and unit tests.</summary>
    public static Dictionary<string, AutoScanSnapshot> ParseSnapshots(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var result = new Dictionary<string, AutoScanSnapshot>(StringComparer.OrdinalIgnoreCase);
        var root = doc.RootElement.TryGetProperty("snapshots", out var nested) ? nested : doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return result;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object) continue;
            decimal? price = null; DateTimeOffset? time = null; decimal? prevClose = null;
            if (property.Value.TryGetProperty("latestTrade", out var trade) && trade.ValueKind == JsonValueKind.Object)
            {
                price = Dec(trade, "p");
                if (trade.TryGetProperty("t", out var t) && DateTimeOffset.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) time = parsed;
            }
            if (property.Value.TryGetProperty("prevDailyBar", out var prev) && prev.ValueKind == JsonValueKind.Object) prevClose = Dec(prev, "c");
            result[property.Name.ToUpperInvariant()] = new AutoScanSnapshot(property.Name.ToUpperInvariant(), price, time, prevClose);
        }
        return result;
    }

    /// <summary>
    /// PURPOSE: Parses a multi-symbol bars page into <paramref name="into"/>; with a timeframe, keeps only regular-session
    /// bars whose close (open + timeframe) is at or before <paramref name="nowUtc"/>. Returns the next page token.
    /// WHEN CALLED: By the bar readers and unit tests.
    /// </summary>
    public static string? ParseBars(string body, Dictionary<string, List<AutoScanBar>> into, DateTimeOffset? nowUtc, TimeSpan? timeframe)
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("bars", out var bars) && bars.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in bars.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Array) continue;
                var symbol = property.Name.ToUpperInvariant();
                if (!into.TryGetValue(symbol, out var list)) into[symbol] = list = new List<AutoScanBar>();
                foreach (var bar in property.Value.EnumerateArray())
                {
                    if (!bar.TryGetProperty("t", out var t) ||
                        !DateTimeOffset.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)) continue;
                    var open = Dec(bar, "o"); var high = Dec(bar, "h"); var low = Dec(bar, "l"); var close = Dec(bar, "c"); var volume = Long(bar, "v");
                    if (open is null || high is null || low is null || close is null || volume is null) continue;
                    if (timeframe is not null)
                    {
                        if (!AutoMomentumScanRules.IsRegularSessionBar(ts)) continue;
                        if (nowUtc is not null && ts + timeframe.Value > nowUtc.Value) continue;
                    }
                    list.Add(new AutoScanBar(ts, open.Value, high.Value, low.Value, close.Value, volume.Value, Dec(bar, "vw")));
                }
            }
        }
        return doc.RootElement.TryGetProperty("next_page_token", out var token) && token.ValueKind == JsonValueKind.String
            ? token.GetString()
            : null;
    }

    /// <summary>PURPOSE: Sends one authenticated GET. WHEN CALLED: By every reader.</summary>
    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string relativeUrl, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
        request.Headers.Add("APCA-API-KEY-ID", _key!);
        request.Headers.Add("APCA-API-SECRET-KEY", _secret!);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await client.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>PURPOSE: Builds a failed-source record with a trimmed body. WHEN CALLED: On a non-200 response.</summary>
    private static AutoScanSourceStatus Fail(string source, string feed, HttpStatusCode status, string body) =>
        new(source, feed, (int)status, false, 0, body.Length > 300 ? body[..300] : body);

    /// <summary>PURPOSE: Reads an optional decimal property. WHEN CALLED: By the parsers.</summary>
    private static decimal? Dec(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d) ? d : null;

    /// <summary>PURPOSE: Reads an optional integer property. WHEN CALLED: By the parsers.</summary>
    private static long? Long(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number) return null;
        if (value.TryGetInt64(out var l)) return l;
        return value.TryGetDecimal(out var d) ? (long)d : null;
    }
}
