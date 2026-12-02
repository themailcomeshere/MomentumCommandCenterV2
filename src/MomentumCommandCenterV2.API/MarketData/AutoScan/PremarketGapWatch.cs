using MomentumCommandCenterV2.API.Watchlists;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: PremarketGapRow
/// PURPOSE: One symbol whose latest IEX trade today is at least the threshold away from its prior completed Daily close.
/// Detection only: no rank, no READY, no trade instruction. The headline is the newest Alpaca News item in the lookback
/// window and is source material, not a cause.
/// WHEN CALLED: Returned inside <see cref="PremarketGapResult"/> by GET /api/market-data/premarket-gaps.
/// </summary>
public sealed record PremarketGapRow(string Symbol, decimal GapPct, decimal LastPrice, DateTimeOffset LastTradeUtc, decimal PriorClose,
    string PriorCloseSource, string? Headline, DateTimeOffset? HeadlineUtc, string? HeadlineUrl, string NewsNote);

/// <summary>
/// TYPE: PremarketGapResult
/// PURPOSE: The gap list with the session it was read in, how many symbols were checked, and each source's status.
/// WHEN CALLED: Returned by GET /api/market-data/premarket-gaps.
/// </summary>
public sealed record PremarketGapResult(DateTimeOffset AsOfUtc, string Session, decimal ThresholdPct, int SymbolsChecked,
    IReadOnlyList<PremarketGapRow> Rows, IReadOnlyList<AutoScanSourceStatus> Sources, IReadOnlyList<string> Notes);

/// <summary>
/// TYPE: PremarketGapRules
/// PURPOSE: Pure rules for the gap watch (operator "Yes" 2026-12-02): session label, and the gap of the latest IEX trade
/// against the prior close. A trade from an earlier session, an unknown prior close or a non-positive price yields no row;
/// nothing is estimated.
/// WHEN CALLED: By <see cref="PremarketGapWatchService"/> and unit tests.
/// </summary>
public static class PremarketGapRules
{
    private static readonly TimeSpan PreMarketStart = new(4, 0, 0);
    private static readonly TimeSpan RegularOpen = new(9, 30, 0);
    private static readonly TimeSpan RegularClose = new(16, 0, 0);
    private static readonly TimeSpan AfterHoursEnd = new(20, 0, 0);

    /// <summary>
    /// PURPOSE: Names the Eastern clock session of an instant: PRE_MARKET (04:00-09:30), REGULAR (09:30-16:00),
    /// AFTER_HOURS (16:00-20:00) or CLOSED. Weekends and holidays are not checked here; the caller labels what it read.
    /// WHEN CALLED: By the service for the result and by unit tests.
    /// </summary>
    public static string SessionLabel(DateTimeOffset instant)
    {
        var time = EasternTime(instant).TimeOfDay;
        if (time >= PreMarketStart && time < RegularOpen) return "PRE_MARKET";
        if (time >= RegularOpen && time < RegularClose) return "REGULAR";
        if (time >= RegularClose && time < AfterHoursEnd) return "AFTER_HOURS";
        return "CLOSED";
    }

    /// <summary>
    /// PURPOSE: Gap percent of the latest trade against the prior close, or null when the trade is not from today's
    /// Eastern date at or after 04:00, a price is missing or not positive, or the gap is below the threshold.
    /// WHEN CALLED: Once per snapshot with a prior close.
    /// </summary>
    public static decimal? GapPct(decimal? lastPrice, DateTimeOffset? lastTradeUtc, decimal? priorClose, DateTimeOffset nowUtc, decimal thresholdPct)
    {
        if (lastPrice is not > 0 || priorClose is not > 0 || lastTradeUtc is null) return null;
        var trade = EasternTime(lastTradeUtc.Value);
        var now = EasternTime(nowUtc);
        if (trade.Date != now.Date || trade.TimeOfDay < PreMarketStart) return null;
        var gap = (lastPrice.Value / priorClose.Value - 1m) * 100m;
        return Math.Abs(gap) >= thresholdPct ? Math.Round(gap, 2) : null;
    }

    private static DateTime EasternTime(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).DateTime;
}

/// <summary>
/// TYPE: PremarketGapWatchService
/// PURPOSE: Finds symbols gapping at least the threshold (default 20%) up or down from the prior close, from the same free
/// sources as the automatic scan: Alpaca screeners (gainers, most-actives) plus any extra symbols, IEX latest trade, prior
/// close from delayed SIP Daily (IEX previous daily bar only when SIP is not available, labelled), and the newest Alpaca
/// News headline per gap symbol. Symbols on the exclusion watchlist are never listed. IEX pre-market volume is thin, so a
/// gap can rest on a few trades. Detection only: never READY, never an order.
/// WHEN CALLED: By GET /api/market-data/premarket-gaps (Dashboard button and pre-market refresh).
/// </summary>
public sealed class PremarketGapWatchService(AlpacaAutoScanClient client, AlpacaCatalystAssessmentClient news, ExclusionWatchlistStore exclusions)
{
    private const int MaxHeadlineLookups = 15;

    /// <summary>
    /// METHOD: GetAsync
    /// PURPOSE: Builds the gap list as of <paramref name="nowUtc"/>.
    /// WHEN CALLED: By the API route; throws InvalidOperationException when Alpaca credentials are missing.
    /// </summary>
    public async Task<PremarketGapResult> GetAsync(IReadOnlyList<string> extraSymbols, decimal thresholdPct, DateTimeOffset nowUtc, CancellationToken ct)
    {
        if (!client.IsConfigured) throw new InvalidOperationException("Alpaca credentials are not configured.");
        var log = new List<AutoScanSourceStatus>();
        var universe = new List<string>();
        void Add(IEnumerable<string> symbols) { foreach (var s in symbols) if (!universe.Contains(s, StringComparer.OrdinalIgnoreCase)) universe.Add(s.ToUpperInvariant()); }
        Add((await client.GetGainersAsync(50, log, ct)).Select(r => r.Symbol));
        Add((await client.GetMostActivesAsync("volume", 100, log, ct)).Select(r => r.Symbol));
        Add((await client.GetMostActivesAsync("trades", 100, log, ct)).Select(r => r.Symbol));
        Add(extraSymbols);

        var excluded = (await exclusions.GetAsync(ct)).Select(e => e.Symbol.Trim().ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        universe.RemoveAll(excluded.Contains);

        var snapshots = await client.GetIexLatestTradesAsync(universe, log, ct);
        var sessionDate = AutoMomentumScanRules.EasternDate(nowUtc);

        // Prior close: delayed SIP Daily for symbols that already look far from the IEX previous close; else the IEX bar, labelled.
        var maybe = universe.Where(s => snapshots.TryGetValue(s, out var snap) && snap.LastPrice is > 0 && snap.IexPreviousClose is > 0
            && Math.Abs((snap.LastPrice.Value / snap.IexPreviousClose.Value - 1m) * 100m) >= thresholdPct / 2m).ToList();
        IReadOnlyDictionary<string, decimal> sipPrior = new Dictionary<string, decimal>();
        if (client.UsesDelayedSipDaily && maybe.Count > 0) sipPrior = await client.GetPriorSipClosesAsync(maybe, sessionDate, nowUtc, log, ct);

        var rows = new List<(string Symbol, decimal Gap, decimal Last, DateTimeOffset Trade, decimal Prior, string Source)>();
        foreach (var symbol in maybe)
        {
            var snap = snapshots[symbol];
            decimal? prior; string source;
            if (sipPrior.TryGetValue(symbol, out var sip)) { prior = sip; source = "sip_delayed_daily"; }
            else if (!client.UsesDelayedSipDaily) { prior = snap.IexPreviousClose; source = "iex_prev_daily (partial exchange; confirm in TOS)"; }
            else continue; // SIP expected but not returned: no estimate.
            var gap = PremarketGapRules.GapPct(snap.LastPrice, snap.LastTradeUtc, prior, nowUtc, thresholdPct);
            if (gap is null) continue;
            rows.Add((symbol, gap.Value, snap.LastPrice!.Value, snap.LastTradeUtc!.Value, prior!.Value, source));
        }

        var ordered = rows.OrderByDescending(r => Math.Abs(r.Gap)).ToList();
        var result = new List<PremarketGapRow>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var r = ordered[i];
            string? headline = null, url = null; DateTimeOffset? at = null; var note = "Not looked up (list longer than " + MaxHeadlineLookups + ").";
            if (i < MaxHeadlineLookups)
            {
                try
                {
                    var assessment = await news.AssessAsync(r.Symbol, nowUtc, ct, 18);
                    var latest = assessment.Articles.Select(a => a.Article).OrderByDescending(a => a.PublishedAtUtc).FirstOrDefault();
                    if (latest is null) note = "No news returned in the last 18 hours (UNKNOWN, not CLEAR).";
                    else { headline = latest.Headline; url = latest.Url; at = latest.PublishedAtUtc; note = "Newest Alpaca News item; source headline, not a cause."; }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
                { note = "News lookup failed: " + ex.GetType().Name; }
            }
            result.Add(new PremarketGapRow(r.Symbol, r.Gap, r.Last, r.Trade, r.Prior, r.Source, headline, at, url, note));
        }

        var notes = new List<string>
        {
            "Detection only: not a signal, not READY, not a trade instruction.",
            "IEX pre-market volume is thin; a gap can rest on a few trades. Confirm in Thinkorswim.",
            "Universe: Alpaca gainers and most-actives screeners plus the symbols you sent; excluded symbols are skipped."
        };
        return new PremarketGapResult(nowUtc, PremarketGapRules.SessionLabel(nowUtc), thresholdPct, universe.Count, result, log, notes);
    }
}
