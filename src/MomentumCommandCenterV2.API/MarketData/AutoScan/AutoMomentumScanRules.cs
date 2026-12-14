namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: AutoScanBar
/// PURPOSE: One completed 5-minute regular-session bar used by the automatic scanner. <see cref="Vwap"/> is the
/// provider's per-bar volume-weighted price (Alpaca "vw") when supplied.
/// WHEN CALLED: Built by <see cref="AlpacaAutoScanClient"/> and consumed by <see cref="AutoMomentumScanRules"/>.
/// </summary>
public sealed record AutoScanBar(
    DateTimeOffset Timestamp,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume,
    decimal? Vwap);

/// <summary>
/// TYPE: AutoScanUniverseRow
/// PURPOSE: One symbol in the scan universe with its live price (IEX latest trade), consolidated day volume (Alpaca
/// most-actives screener, SIP) and percent change from the prior completed Daily close. Null fields are unknown, never estimated.
/// DayVolumeFloor (2026-12-14) is a delayed-SIP lower bound on today's volume for symbols the screener gives no volume for:
/// it can only prove a day-volume minimum is met, never that it is not.
/// WHEN CALLED: Built by <see cref="AutoMomentumScanService"/> before the rules run.
/// </summary>
public sealed record AutoScanUniverseRow(
    string Symbol,
    decimal? LastPrice,
    string? LastPriceSource,
    long? ConsolidatedDayVolume,
    decimal? PriorClose,
    string? PriorCloseSource,
    decimal? PercentChange,
    IReadOnlyList<string> Sources,
    long? DayVolumeFloor = null);

/// <summary>
/// TYPE: AutoScanIndicators
/// PURPOSE: Indicator values on the latest completed 5m bar (and the bar before it) used by the scanner conditions.
/// WHEN CALLED: Returned by <see cref="AutoMomentumScanRules.ComputeIndicators"/>.
/// </summary>
public sealed record AutoScanIndicators(
    int BarCount,
    DateTimeOffset? LatestBarTimestamp,
    decimal? Close,
    decimal? PreviousClose,
    decimal? Vwap,
    decimal? PreviousVwap,
    decimal? Ema9,
    decimal? Ema20,
    decimal? Sma50,
    decimal? Rsi14,
    long? Volume,
    long? PreviousVolume,
    decimal? AverageVolume20,
    decimal? PriorHigh20,
    int MissingSlotsInLast50,
    decimal? SessionOpen = null,
    decimal? SessionHigh = null);

/// <summary>
/// TYPE: AutoScanCondition
/// PURPOSE: One scanner condition. Passed is null when an input is unknown. UsesIexVolume marks conditions computed
/// from IEX bar volume (partial-exchange coverage; diagnostic only).
/// WHEN CALLED: Produced by <see cref="AutoMomentumScanRules.EvaluateScanners"/>.
/// </summary>
public sealed record AutoScanCondition(string Key, string Label, bool? Passed, bool UsesIexVolume);

/// <summary>
/// TYPE: AutoScanScannerResult
/// PURPOSE: The outcome of one of the operator's Thinkorswim scans: PASS when every condition is true, FAIL when any is
/// false, otherwise UNKNOWN.
/// WHEN CALLED: Produced by <see cref="AutoMomentumScanRules.EvaluateScanners"/>.
/// </summary>
public sealed record AutoScanScannerResult(
    string Code,
    string Name,
    string Result,
    bool ApproximateVolume,
    IReadOnlyList<AutoScanCondition> Conditions);

/// <summary>
/// TYPE: AutoScanHotComponent
/// PURPOSE: One input to the Hot score: its raw value (null = unknown, scores nothing and is not counted) and the
/// points it earned out of MaxPoints.
/// WHEN CALLED: Built by <see cref="AutoMomentumScanRules.HotScore"/>.
/// </summary>
public sealed record AutoScanHotComponent(string Key, string Label, decimal? Value, decimal Points, decimal MaxPoints);

/// <summary>
/// TYPE: AutoScanHotScore
/// PURPOSE: The provisional "how exciting is this mover" score, 0–100 (HOT-0.1, operator decision 2026-11-30: show the
/// score, do not reorder). Score is null (band DATA?) with fewer than two known inputs. Display and logging only: it
/// never changes the 2.a order, the Red Zone 4, a flag or a V2 state. Not a probability and not calibrated.
/// WHEN CALLED: Built once per 2.a candidate by <see cref="AutoMomentumScanRules.HotScore"/>.
/// </summary>
public sealed record AutoScanHotScore(string Version, int? Score, string Band, int InputsUsed, IReadOnlyList<AutoScanHotComponent> Components);

/// <summary>
/// TYPE: AutoMomentumScanRules
/// PURPOSE: Reproduces the operator's Thinkorswim intraday scans (docs/Scanners: 1 Momentum Hunter, 2A Momentum Bullish,
/// 2B Breakout Trigger, Momentum Pivot) on completed 5m regular-session bars, plus MCC Scan.
/// The four TOS thresholds are as written. MCC Scan replaced D Market Movers Discovery on 2026-12-14
/// (docs/Research/Scan-D-Reevaluation-20261214.md). Thinkorswim formulas: ExpAverage seeded with the first
/// value, Average = simple, RSI = Wilder, VWAP() = session VWAP.
/// WHEN CALLED: By <see cref="AutoMomentumScanService"/> once per symbol per scan run, and by unit tests.
/// </summary>
public static class AutoMomentumScanRules
{
    /// <summary>Scanner code for 1 · Momentum Hunter.</summary>
    public const string MomentumHunter = "1";
    /// <summary>Scanner code for 2A · Momentum Bullish.</summary>
    public const string MomentumBullish = "2A";
    /// <summary>Scanner code for 2B · Breakout Trigger.</summary>
    public const string BreakoutTrigger = "2B";
    /// <summary>Scanner code for Momentum Pivot.</summary>
    public const string MomentumPivot = "PIV";
    /// <summary>Scanner code for MCC Scan (was "D" until 2026-12-14; older log lines keep "D").</summary>
    public const string MccScan = "MCC";
    /// <summary>MCC Scan minimum % change from the prior completed close.</summary>
    public const decimal MccScanMinPercentChange = 5m;

    private static readonly TimeZoneInfo Eastern = ResolveEastern();

    /// <summary>
    /// PURPOSE: Computes the indicators on the latest bar of an ascending list of completed regular-session 5m bars.
    /// Values that need more history than supplied are null.
    /// WHEN CALLED: Once per symbol per scan run, before <see cref="EvaluateScanners"/>.
    /// </summary>
    public static AutoScanIndicators ComputeIndicators(IReadOnlyList<AutoScanBar> bars)
    {
        var n = bars.Count;
        if (n == 0)
            return new AutoScanIndicators(0, null, null, null, null, null, null, null, null, null, null, null, null, null, 0);

        var closes = bars.Select(b => b.Close).ToArray();
        var last = n - 1;
        var vwaps = SessionVwapSeries(bars);
        decimal? ema9 = n >= 20 ? TosEma(closes, 9) : null;
        decimal? ema20 = n >= 20 ? TosEma(closes, 20) : null;
        decimal? sma50 = n >= 50 ? closes.Skip(n - 50).Average() : null;
        decimal? rsi = n >= 15 ? WilderRsi(closes, 14) : null;
        decimal? avgVol = n >= 20 ? bars.Skip(n - 20).Average(b => (decimal)b.Volume) : null;
        decimal? priorHigh = n >= 21 ? bars.Skip(n - 21).Take(20).Max(b => b.High) : null;
        // Chase inputs (2026-11-18): today's regular-session open and high (bars from 09:30 ET on the latest bar's
        // Eastern date; pre-market excluded). Null when today has no regular-session bar yet.
        var today = EasternDate(bars[last].Timestamp);
        var session = bars.Where(b => EasternDate(b.Timestamp) == today && IsRegularSessionBar(b.Timestamp)).ToArray();
        decimal? sessionOpen = session.Length > 0 ? session[0].Open : null;
        decimal? sessionHigh = session.Length > 0 ? session.Max(b => b.High) : null;

        return new AutoScanIndicators(
            n,
            bars[last].Timestamp,
            closes[last],
            n >= 2 ? closes[last - 1] : null,
            vwaps[last],
            n >= 2 ? vwaps[last - 1] : null,
            ema9,
            ema20,
            sma50,
            rsi,
            bars[last].Volume,
            n >= 2 ? bars[last - 1].Volume : null,
            avgVol,
            priorHigh,
            CountMissingSlots(bars, 50),
            sessionOpen,
            sessionHigh);
    }

    /// <summary>
    /// Chase thresholds (operator approval 2026-11-18, "Yes, build it"; replayed on SLS 2026-11-17: CHASE in 61 of 61
    /// steps). The proposed third rule, EXTENDED (1.5 ATR(14, 5m) above VWAP), was dropped after the live replay the
    /// same day: it tagged 26 of 31 flagged stocks (AMZN 1.18% above VWAP measured 6.7 ATR) because midday 5m ATR is tiny.
    /// Extension stays guarded by the Red Zone / READY 1M rule.
    /// </summary>
    public const decimal ChaseGapPercent = 10m, ChaseOffHighPercent = 10m;

    /// <summary>
    /// PURPOSE: Why a candidate looks like a chase (the move is already over). Codes:
    ///  - GAP_FADING: % change vs the prior close is +10% or more and the price is below today's regular-session open
    ///    (the move happened before the open and is fading; SLS 2026-11-17);
    ///  - OFF_HIGH: the price is 10% or more below today's regular-session high.
    /// Unknown inputs add nothing (no code is guessed). Price = the live last trade, else the latest 5m close.
    /// WHEN CALLED: Once per candidate by AutoMomentumScanService.Evaluate.
    /// </summary>
    public static IReadOnlyList<string> ChaseReasons(AutoScanUniverseRow row, AutoScanIndicators x)
    {
        var reasons = new List<string>();
        var price = row.LastPrice ?? x.Close;
        if (price is null) return reasons;
        if (row.PercentChange is >= ChaseGapPercent && x.SessionOpen is > 0m && price.Value < x.SessionOpen.Value)
            reasons.Add("GAP_FADING");
        if (x.SessionHigh is > 0m && price.Value <= x.SessionHigh.Value * (1m - ChaseOffHighPercent / 100m))
            reasons.Add("OFF_HIGH");
        return reasons;
    }

    /// <summary>PURPOSE: % move from today's regular-session open (today's momentum), or null. WHEN CALLED: Ranking and display.</summary>
    public static decimal? PercentFromOpen(AutoScanUniverseRow row, AutoScanIndicators x)
    {
        var price = row.LastPrice ?? x.Close;
        return price is null || x.SessionOpen is not > 0m ? null : Math.Round((price.Value / x.SessionOpen.Value - 1m) * 100m, 2);
    }

    /// <summary>Hot score version. Change it whenever an input, scale or band changes, so logged scores stay comparable.</summary>
    public const string HotVersion = "HOT-0.1";

    /// <summary>
    /// PURPOSE: Provisional Hot score (0–100) from four inputs, 25 points each, scaled linearly between a floor (0 points)
    /// and a cap (25 points):
    ///  - RVOL: latest 5m bar volume / 20-bar average (IEX, approximate), 1.0x → 3.0x;
    ///  - From open: % move since today's regular-session open, 0% → +8%;
    ///  - % change: vs the prior completed close, 0% → +15%;
    ///  - Day volume: consolidated (screener), 250,000 → 10,000,000 on a log scale.
    /// Score = points earned / points possible from the KNOWN inputs × 100; an unknown input is left out, never
    /// estimated. Fewer than two known inputs → null (DATA?). Bands: HOT ≥ 70, WARM 40–69, COOL &lt; 40. Floors, caps,
    /// equal weights and bands are first guesses, not fitted to outcomes (docs/Opportunity-Quality-and-Ranking.md:
    /// weights only after historical comparison); % change and From open overlap on stocks that did not gap. The CHASE
    /// tag stays separate.
    /// WHEN CALLED: Once per candidate by AutoMomentumScanService.Evaluate, and by unit tests.
    /// </summary>
    public static AutoScanHotScore HotScore(AutoScanUniverseRow row, AutoScanIndicators x)
    {
        decimal? rvol = x.Volume is null || x.AverageVolume20 is not > 0m ? null : Math.Round(x.Volume.Value / x.AverageVolume20.Value, 2);
        var fromOpen = PercentFromOpen(row, x);
        var dayVolume = row.ConsolidatedDayVolume;
        const decimal max = 25m;
        static decimal Scale(decimal value, decimal floor, decimal cap) => Math.Clamp((value - floor) / (cap - floor), 0m, 1m) * 25m;
        decimal? volumePoints = dayVolume is > 0
            ? (decimal)Math.Clamp((Math.Log10(dayVolume.Value) - Math.Log10(250_000)) / (Math.Log10(10_000_000) - Math.Log10(250_000)), 0d, 1d) * max
            : null;
        var components = new[]
        {
            new AutoScanHotComponent("rvol", "5m RVOL (IEX, approx.) 1.0x→3.0x", rvol, rvol is null ? 0m : Math.Round(Scale(rvol.Value, 1m, 3m), 1), max),
            new AutoScanHotComponent("fromOpen", "From open 0%→+8%", fromOpen, fromOpen is null ? 0m : Math.Round(Scale(fromOpen.Value, 0m, 8m), 1), max),
            new AutoScanHotComponent("percentChange", "% change 0%→+15%", row.PercentChange, row.PercentChange is null ? 0m : Math.Round(Scale(row.PercentChange.Value, 0m, 15m), 1), max),
            new AutoScanHotComponent("dayVolume", "Day volume 250K→10M (log)", dayVolume, volumePoints is null ? 0m : Math.Round(volumePoints.Value, 1), max),
        };
        var known = components.Where(c => c.Value is not null).ToList();
        if (known.Count < 2) return new AutoScanHotScore(HotVersion, null, "DATA?", known.Count, components);
        var score = (int)Math.Round(known.Sum(c => c.Points) / known.Sum(c => c.MaxPoints) * 100m, MidpointRounding.AwayFromZero);
        return new AutoScanHotScore(HotVersion, score, score >= 70 ? "HOT" : score >= 40 ? "WARM" : "COOL", known.Count, components);
    }

    /// <summary>
    /// PURPOSE: Evaluates the five scans for one symbol. "Last" price and day volume come from the universe row; every
    /// bar condition uses the latest completed 5m bar. Scanner 1 runs on 5m bars (confirmed by the operator 2026-11-16, like the others).
    /// WHEN CALLED: Once per symbol per scan run.
    /// </summary>
    public static IReadOnlyList<AutoScanScannerResult> EvaluateScanners(AutoScanUniverseRow row, AutoScanIndicators x)
    {
        var aboveVwap = Gt(x.Close, x.Vwap);
        var trend = All(Gt(x.Close, x.Ema9), Gt(x.Ema9, x.Ema20), Gt(x.Ema20, x.Sma50));
        var shortTrend = All(Gt(x.Close, x.Ema9), Gt(x.Ema9, x.Ema20));
        var volume15 = x.Volume is null || x.AverageVolume20 is null ? (bool?)null : x.Volume.Value > x.AverageVolume20.Value * 1.5m;
        var rvol2AtLeast = x.Volume is null || x.AverageVolume20 is null || x.AverageVolume20 == 0m ? (bool?)null : x.Volume.Value / x.AverageVolume20.Value >= 2.0m;
        var rvol2Above = x.Volume is null || x.AverageVolume20 is null || x.AverageVolume20 == 0m ? (bool?)null : x.Volume.Value / x.AverageVolume20.Value > 2.0m;
        var accel = x.Volume is null || x.PreviousVolume is null ? (bool?)null : x.Volume.Value > x.PreviousVolume.Value * 1.5m;
        var breakout = Gt(x.Close, x.PriorHigh20);
        var reclaim = All(Gt(x.Close, x.Vwap), Le(x.PreviousClose, x.PreviousVwap));
        var rsi55 = Gt(x.Rsi14, 55m);

        AutoScanCondition Price(decimal min, decimal max) => new("price", $"Last ${min:0.00}–${max:0.00}",
            row.LastPrice is null ? null : row.LastPrice.Value >= min && row.LastPrice.Value <= max, false);
        AutoScanCondition DayVolume(long min) => new("dayVolume", $"Day volume ≥ {min:N0} (consolidated)",
            row.ConsolidatedDayVolume is not null ? row.ConsolidatedDayVolume.Value >= min
            : row.DayVolumeFloor >= min ? true : null, false);
        AutoScanCondition PercentChange(decimal min) => new("percentChange", $"% change ≥ +{min:0.00}%",
            row.PercentChange is null ? null : row.PercentChange.Value >= min, false);
        AutoScanCondition C(string key, string label, bool? passed, bool iex = false) => new(key, label, passed, iex);

        return new[]
        {
            Build(MomentumHunter, "1 · Momentum Hunter", new[]
            {
                Price(3m, 500m),
                C("aboveVwap", "Close > VWAP", aboveVwap),
                C("trend", "Close > EMA9 > EMA20 > SMA50", trend),
                C("volume15", "Volume > 1.5 × 20-bar average", volume15, true)
            }),
            Build(MomentumBullish, "2A · Momentum Bullish", new[]
            {
                Price(4m, 501m),
                DayVolume(500_000),
                PercentChange(2m),
                C("aboveVwap", "Close > VWAP", aboveVwap),
                C("rvol2", "Volume / 20-bar average ≥ 2.0", rvol2AtLeast, true),
                C("rvol2Accel", "Volume / 20-bar average > 2 and volume > 1.5 × previous bar", All(rvol2Above, accel), true),
                C("breakout20", "Close > highest high of prior 20 bars", breakout)
            }),
            Build(BreakoutTrigger, "2B · Breakout Trigger", new[]
            {
                Price(3m, 500m),
                C("aboveVwap", "Close > VWAP", aboveVwap),
                C("shortTrend", "Close > EMA9 > EMA20", shortTrend),
                C("volume15", "Volume > 1.5 × 20-bar average", volume15, true),
                C("breakout20", "Close > highest high of prior 20 bars", breakout)
            }),
            Build(MomentumPivot, "Momentum Pivot", new[]
            {
                Price(3.5m, 500m),
                DayVolume(500_000),
                C("breakoutOrReclaim", "Breakout over 20-bar high, or VWAP reclaim", Any(breakout, reclaim)),
                C("trend", "Close > EMA9 > EMA20 > SMA50", trend),
                C("aboveVwap", "Close > VWAP", aboveVwap),
                C("rsi55", "RSI(14) > 55", rsi55),
                C("volume15", "Volume > 1.5 × 20-bar average", volume15, true)
            }),
            Build(MccScan, "MCC Scan", new[]
            {
                Price(3m, 500m),
                DayVolume(250_000),
                PercentChange(MccScanMinPercentChange)
            })
        };
    }

    /// <summary>
    /// PURPOSE: Short tags for the Dashboard (scanners passed, approximate-volume and data-gap flags).
    /// WHEN CALLED: Once per candidate after <see cref="EvaluateScanners"/>.
    /// </summary>
    public static IReadOnlyList<string> Tags(IReadOnlyList<AutoScanScannerResult> scanners, AutoScanIndicators indicators)
    {
        var tags = scanners.Where(s => s.Result == "PASS").Select(s => s.Code).ToList();
        if (scanners.Any(s => s.Result == "PASS" && s.ApproximateVolume)) tags.Add("IEX_VOLUME_APPROX");
        if (indicators.MissingSlotsInLast50 > 0) tags.Add($"IEX_GAPS_{indicators.MissingSlotsInLast50}");
        return tags;
    }

    /// <summary>
    /// PURPOSE: Ranking key part: number of 5m scans passed (1, 2A, 2B, Pivot). Full order (2026-11-18): flagged, not a
    /// chase, this count, scan D, % move since today's open, % change, symbol.
    /// WHEN CALLED: By <see cref="AutoMomentumScanService"/> when ordering candidates.
    /// </summary>
    public static int MomentumPassCount(IReadOnlyList<AutoScanScannerResult> scanners) =>
        scanners.Count(s => s.Code != MccScan && s.Result == "PASS");

    /// <summary>
    /// PURPOSE: Session VWAP per bar (each bar's own Eastern session date), cumulative over that session's bars up to it.
    /// Uses the provider bar VWAP when present, otherwise the typical price (H+L+C)/3.
    /// WHEN CALLED: By <see cref="ComputeIndicators"/>.
    /// </summary>
    public static decimal?[] SessionVwapSeries(IReadOnlyList<AutoScanBar> bars)
    {
        var result = new decimal?[bars.Count];
        DateOnly? session = null;
        decimal pv = 0m, vol = 0m;
        for (var i = 0; i < bars.Count; i++)
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(bars[i].Timestamp, Eastern).DateTime);
            if (session != date) { session = date; pv = 0m; vol = 0m; }
            var price = bars[i].Vwap ?? (bars[i].High + bars[i].Low + bars[i].Close) / 3m;
            pv += price * bars[i].Volume;
            vol += bars[i].Volume;
            result[i] = vol > 0m ? pv / vol : null;
        }
        return result;
    }

    /// <summary>
    /// PURPOSE: Thinkorswim ExpAverage: EMA seeded with the first value, alpha = 2 / (length + 1).
    /// WHEN CALLED: By <see cref="ComputeIndicators"/>.
    /// </summary>
    public static decimal TosEma(IReadOnlyList<decimal> values, int length)
    {
        var alpha = 2m / (length + 1m);
        var ema = values[0];
        for (var i = 1; i < values.Count; i++) ema += alpha * (values[i] - ema);
        return ema;
    }

    /// <summary>
    /// PURPOSE: Wilder RSI, seeded with the simple average of the first <paramref name="length"/> changes.
    /// WHEN CALLED: By <see cref="ComputeIndicators"/>.
    /// </summary>
    public static decimal WilderRsi(IReadOnlyList<decimal> closes, int length)
    {
        decimal gain = 0m, loss = 0m;
        for (var i = 1; i <= length; i++)
        {
            var change = closes[i] - closes[i - 1];
            gain += Math.Max(0m, change);
            loss += Math.Max(0m, -change);
        }
        gain /= length;
        loss /= length;
        for (var i = length + 1; i < closes.Count; i++)
        {
            var change = closes[i] - closes[i - 1];
            gain = (gain * (length - 1) + Math.Max(0m, change)) / length;
            loss = (loss * (length - 1) + Math.Max(0m, -change)) / length;
        }
        if (loss == 0m) return gain == 0m ? 50m : 100m;
        return 100m - 100m / (1m + gain / loss);
    }

    /// <summary>
    /// PURPOSE: Counts regular-session 5m slots with no bar within the span of the last <paramref name="window"/> bars
    /// (IEX has no bar when no IEX trade printed). Gaps are reported, never filled.
    /// WHEN CALLED: By <see cref="ComputeIndicators"/>.
    /// </summary>
    public static int CountMissingSlots(IReadOnlyList<AutoScanBar> bars, int window)
    {
        if (bars.Count < 2) return 0;
        var slice = bars.Skip(Math.Max(0, bars.Count - window)).ToArray();
        var missing = 0;
        for (var i = 1; i < slice.Length; i++)
        {
            var a = TimeZoneInfo.ConvertTime(slice[i - 1].Timestamp, Eastern);
            var b = TimeZoneInfo.ConvertTime(slice[i].Timestamp, Eastern);
            if (a.Date == b.Date)
                missing += Math.Max(0, (int)Math.Round((b - a).TotalMinutes / 5d) - 1);
        }
        return missing;
    }

    /// <summary>PURPOSE: True when the bar opens inside 09:30–16:00 Eastern on a weekday. WHEN CALLED: When filtering provider bars.</summary>
    public static bool IsRegularSessionBar(DateTimeOffset barOpen)
    {
        var local = TimeZoneInfo.ConvertTime(barOpen, Eastern);
        var t = local.TimeOfDay;
        return local.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday &&
               t >= new TimeSpan(9, 30, 0) && t < new TimeSpan(16, 0, 0);
    }

    /// <summary>PURPOSE: Returns the Eastern calendar date of an instant. WHEN CALLED: When separating today's session from prior sessions.</summary>
    public static DateOnly EasternDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Eastern).DateTime);

    /// <summary>PURPOSE: Returns midnight Eastern of the given Eastern date as UTC. WHEN CALLED: For completed-Daily-bar request bounds.</summary>
    public static DateTimeOffset EasternMidnightUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>PURPOSE: Builds a scanner result (PASS / FAIL / UNKNOWN). WHEN CALLED: By <see cref="EvaluateScanners"/>.</summary>
    private static AutoScanScannerResult Build(string code, string name, IReadOnlyList<AutoScanCondition> conditions)
    {
        var result = conditions.Any(c => c.Passed == false) ? "FAIL"
            : conditions.All(c => c.Passed == true) ? "PASS"
            : "UNKNOWN";
        return new AutoScanScannerResult(code, name, result, conditions.Any(c => c.UsesIexVolume), conditions);
    }

    /// <summary>PURPOSE: Null-aware greater-than. WHEN CALLED: By condition evaluation.</summary>
    private static bool? Gt(decimal? a, decimal? b) => a is null || b is null ? null : a.Value > b.Value;

    /// <summary>PURPOSE: Null-aware less-or-equal. WHEN CALLED: By condition evaluation.</summary>
    private static bool? Le(decimal? a, decimal? b) => a is null || b is null ? null : a.Value <= b.Value;

    /// <summary>PURPOSE: Three-valued AND (false wins, then unknown). WHEN CALLED: By condition evaluation.</summary>
    private static bool? All(params bool?[] values) =>
        values.Any(v => v == false) ? false : values.All(v => v == true) ? true : null;

    /// <summary>PURPOSE: Three-valued OR (true wins, then unknown). WHEN CALLED: By condition evaluation.</summary>
    private static bool? Any(params bool?[] values) =>
        values.Any(v => v == true) ? true : values.All(v => v == false) ? false : null;

    /// <summary>PURPOSE: Resolves America/New_York on Windows or Linux. WHEN CALLED: Once at type initialisation.</summary>
    private static TimeZoneInfo ResolveEastern()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
    }
}
