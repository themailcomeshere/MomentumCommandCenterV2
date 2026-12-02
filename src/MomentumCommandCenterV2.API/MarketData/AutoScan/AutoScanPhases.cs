using MomentumCommandCenterV2.API.BoringOvernight;
using MomentumCommandCenterV2.Core.Models;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: AutoScanPhaseInfo
/// PURPOSE: The intraday phase at one instant (docs/Engineering/Intraday-Phase-Plan-20261201.md): code, name, what to
/// look for, and today's window in UTC (null outside the regular session). The breakpoints are a hypothesis.
/// WHEN CALLED: Built by <see cref="AutoScanPhases.For"/> once per scan run; shown in 2.a and written to the scan log.
/// </summary>
public sealed record AutoScanPhaseInfo(string Code, string Name, string Focus, DateTimeOffset? StartUtc, DateTimeOffset? EndUtc);

/// <summary>
/// TYPE: AutoScanLeaderSeed
/// PURPOSE: One symbol 2.a flagged during today's opening drive: when it was first flagged and the highest % move from
/// today's open seen while flagged (null = never known).
/// WHEN CALLED: Kept in the Morning leaders book of <see cref="AutoMomentumScanService"/>.
/// </summary>
public sealed record AutoScanLeaderSeed(string Symbol, DateTimeOffset FirstFlaggedUtc, decimal? PeakFromOpen);

/// <summary>
/// TYPE: AutoScanMorningLeader
/// PURPOSE: One Morning leader with its current 1m distance from session VWAP, measured like the READY 1M extension
/// block: (close − VWAP) ÷ SMA(true range, 14), signed (+ = above VWAP). <see cref="ExtensionDaily"/> is the same
/// distance in Daily ATR (SMA of the true range of the 14 completed Daily sessions before today, SIP split-adjusted;
/// 2026-12-01, operator request; no threshold is decided, the 1m block is unchanged; null = DATA?). Status: BACK IN RANGE (above VWAP, under the
/// 2.00 block), EXTENDED (above VWAP, at or over it), BELOW VWAP, FORMING (opening drive: not measured yet),
/// NOT MEASURED (outside the session) or DATA? (see <see cref="Detail"/>). Display only: never READY or an order instruction.
/// WHEN CALLED: Built by <see cref="AutoScanPhases.Measure"/> once per leader per scan run.
/// </summary>
public sealed record AutoScanMorningLeader(
    string Symbol,
    DateTimeOffset FirstFlaggedUtc,
    decimal? PeakFromOpen,
    string Status,
    string Detail,
    decimal? Price,
    decimal? Vwap,
    decimal? Atr1m,
    decimal? ExtensionAtr,
    DateTimeOffset? LatestBarUtc,
    int OneMinuteBars,
    decimal? AtrDaily = null,
    decimal? ExtensionDaily = null);

/// <summary>
/// TYPE: AutoScanPhases
/// PURPOSE: Intraday phase clock and the Morning leaders book (operator request 2026-12-01). Phases in America/New_York:
/// OPENING_DRIVE 09:30–10:30, MIDDAY_PULLBACK 10:30–12:30, THIN_AFTERNOON 12:30–15:00, OVERNIGHT_WINDOW 15:00–16:00,
/// otherwise CLOSED (weekends and exchange holidays included). Early closes (UsEquitiesSessionCalendar) move the Overnight window to the final regular hour, 12:00–13:00 ET, and clip the earlier phases to it (2026-12-02). Breakpoints moved from
/// 11:00 / 13:00 to 10:30 / 12:30 on 2026-12-01 (operator decision after the timeframe analysis in
/// docs/Engineering/Intraday-Phase-Plan-20261201.md); the afternoon phase was AFTERNOON_BREAKOUT before that, and scan-log
/// lines written earlier that day keep the old codes and boundaries.
/// WHEN CALLED: By <see cref="AutoMomentumScanService.RunAsync"/> and unit tests.
/// </summary>
public static class AutoScanPhases
{
    /// <summary>Phase codes.</summary>
    public const string OpeningDrive = "OPENING_DRIVE", MiddayPullback = "MIDDAY_PULLBACK", ThinAfternoon = "THIN_AFTERNOON",
        OvernightWindow = "OVERNIGHT_WINDOW", Closed = "CLOSED";

    /// <summary>Most Morning leaders kept in the bar request and shown.</summary>
    public const int MaxLeaders = 20;

    /// <summary>Fewest 1m bars today before a distance is shown (15 = one previous close plus 14 true ranges).</summary>
    public const int MinOneMinuteBars = 15;

    /// <summary>A leader's latest 1m bar must have closed within this many seconds, else DATA?.</summary>
    public const int MaxBarAgeSeconds = 600;

    private static readonly TimeZoneInfo Eastern = ResolveEastern();

    private static readonly (string Code, string Name, string Focus, TimeSpan Start, TimeSpan End)[] Windows =
    {
        (OpeningDrive, "Opening drive", "Discovery: fresh movers with volume (D, 1, 2A). Morning leaders are collected now.", new(9, 30, 0), new(10, 30, 0)),
        (MiddayPullback, "Midday pullback", "Entry window: leaders back within 2.0 ATR of VWAP that start up again (2B, Pivot reclaim); most READY signals happen here.", new(10, 30, 0), new(12, 30, 0)),
        (ThinAfternoon, "Thin afternoon", "Lowest volume of the day: new 5m-scan names appear, but the entry block withholds most. Wait for volume.", new(12, 30, 0), new(15, 0, 0)),
        (OvernightWindow, "Overnight window", "Switch to BORING OVERNIGHT for its buy window.", new(15, 0, 0), new(16, 0, 0)),
    };

    /// <summary>
    /// PURPOSE: The phase at <paramref name="nowUtc"/> with today's window in UTC.
    /// WHEN CALLED: Once per scan run and when rebuilding leaders from older log lines without a phase.
    /// </summary>
    public static AutoScanPhaseInfo For(DateTimeOffset nowUtc)
    {
        var local = TimeZoneInfo.ConvertTime(nowUtc, Eastern);
        var date = DateOnly.FromDateTime(local.Date);
        if (!UsEquitiesSessionCalendar.IsTradingSession(date))
            return new AutoScanPhaseInfo(Closed, "Closed", "No regular session today (weekend or exchange holiday).", null, null);

        // Early close (day after Thanksgiving, Dec 24, Jul 3): the Overnight window is the final regular hour, as in the
        // Boring Overnight buy window, and earlier phases are clipped to it. The 10:30 opening-drive end is unchanged.
        var close = UsEquitiesSessionCalendar.GetRegularClose(date).ToTimeSpan();
        var overnightStart = close - TimeSpan.FromHours(1);
        foreach (var w in Windows)
        {
            var start = w.Code == OvernightWindow ? overnightStart : w.Start;
            var end = w.Code == OvernightWindow ? close : (w.End < overnightStart ? w.End : overnightStart);
            if (start >= end) continue;
            if (local.TimeOfDay >= start && local.TimeOfDay < end)
                return new AutoScanPhaseInfo(w.Code, w.Name, w.Focus, EasternUtc(local.Date, start), EasternUtc(local.Date, end));
        }
        return new AutoScanPhaseInfo(Closed, "Closed", "Outside the regular session (09:30–" + close.ToString(@"hh\:mm") + " ET).", null, null);
    }

    /// <summary>
    /// PURPOSE: Rebuilds today's leaders book from the scan log: every symbol flagged on a line of
    /// <paramref name="sessionDate"/> written in the opening drive of the CURRENT clock (by the line's time, not its stored
    /// phase label, so the rebuild follows the breakpoints in force now), with the % from open logged in its Hot record
    /// when present.
    /// WHEN CALLED: Once per session (first run, or after an MCC restart) by AutoMomentumScanService.
    /// </summary>
    public static Dictionary<string, AutoScanLeaderSeed> FromLog(IEnumerable<AutoScanLogEntry> entries, DateOnly sessionDate)
    {
        var book = new Dictionary<string, AutoScanLeaderSeed>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries.Where(e => e.SessionDate == sessionDate).OrderBy(e => e.CompletedAtUtc))
        {
            if (For(e.CompletedAtUtc).Code != OpeningDrive) continue;
            Absorb(book, e.Flagged.Select(s => (s, e.FlaggedHot is not null && e.FlaggedHot.TryGetValue(s, out var h) ? h.FromOpen : null)), e.CompletedAtUtc);
        }
        return book;
    }

    /// <summary>
    /// PURPOSE: Adds flagged symbols to the book: the first flag time is kept, the peak % from open rises when a higher
    /// value is seen (unknown values never lower or replace a known one).
    /// WHEN CALLED: By <see cref="FromLog"/> and after each opening-drive scan run.
    /// </summary>
    public static void Absorb(Dictionary<string, AutoScanLeaderSeed> book, IEnumerable<(string Symbol, decimal? FromOpen)> flagged, DateTimeOffset atUtc)
    {
        foreach (var (symbol, fromOpen) in flagged)
        {
            var key = symbol.Trim().ToUpperInvariant();
            if (!book.TryGetValue(key, out var seed)) { book[key] = new AutoScanLeaderSeed(key, atUtc, fromOpen); continue; }
            if (fromOpen is not null && (seed.PeakFromOpen is null || fromOpen.Value > seed.PeakFromOpen.Value))
                book[key] = seed with { PeakFromOpen = fromOpen };
        }
    }

    /// <summary>
    /// PURPOSE: The Morning leaders: book entries whose peak % from open is known and above 0, highest first (then
    /// earliest flag, then symbol), at most <see cref="MaxLeaders"/>.
    /// WHEN CALLED: Each scan run, before the bar request and for the 2.a list.
    /// </summary>
    public static IReadOnlyList<AutoScanLeaderSeed> Top(IReadOnlyDictionary<string, AutoScanLeaderSeed> book, int max = MaxLeaders) =>
        book.Values.Where(s => s.PeakFromOpen is > 0m)
            .OrderByDescending(s => s.PeakFromOpen)
            .ThenBy(s => s.FirstFlaggedUtc)
            .ThenBy(s => s.Symbol, StringComparer.Ordinal)
            .Take(max).ToList();

    /// <summary>
    /// PURPOSE: Measures one leader on today's completed regular-session IEX 1m bars with the live assessment's 1M
    /// formulas: session VWAP from (H+L+C)/3 × volume, ATR = simple mean of the last 14 true ranges, distance =
    /// (close − VWAP) ÷ ATR (the READY block uses its absolute value). Nothing is filled: too few bars, a bar older than
    /// <see cref="MaxBarAgeSeconds"/>, zero volume or zero ATR give DATA? with the reason.
    /// WHEN CALLED: Once per leader per scan run after the opening drive, and by unit tests.
    /// </summary>
    public static AutoScanMorningLeader Measure(AutoScanLeaderSeed seed, IReadOnlyList<AutoScanBar> bars, DateTimeOffset nowUtc, decimal? dailyAtr = null)
    {
        var today = AutoMomentumScanRules.EasternDate(nowUtc);
        var session = bars.Where(b => AutoMomentumScanRules.EasternDate(b.Timestamp) == today && AutoMomentumScanRules.IsRegularSessionBar(b.Timestamp))
            .OrderBy(b => b.Timestamp).ToArray();
        AutoScanMorningLeader Data(string why, decimal? price = null, DateTimeOffset? latest = null) =>
            new(seed.Symbol, seed.FirstFlaggedUtc, seed.PeakFromOpen, "DATA?", why, price, null, null, null, latest, session.Length, dailyAtr, null);
        if (session.Length < MinOneMinuteBars) return Data($"Only {session.Length} IEX 1m bars today (need {MinOneMinuteBars}).");
        var last = session[^1];
        var age = (nowUtc - last.Timestamp.AddMinutes(1)).TotalSeconds;
        if (age > MaxBarAgeSeconds) return Data($"Latest IEX 1m bar closed {Math.Round(age / 60d)} min ago (no recent IEX trade).", last.Close, last.Timestamp);

        decimal pv = 0m, volume = 0m;
        foreach (var b in session) { pv += (b.High + b.Low + b.Close) / 3m * b.Volume; volume += b.Volume; }
        if (volume <= 0m) return Data("No IEX volume today.", last.Close, last.Timestamp);
        var vwap = pv / volume;
        decimal trSum = 0m;
        for (var i = session.Length - 14; i < session.Length; i++)
        {
            var prev = session[i - 1].Close;
            trSum += Math.Max(session[i].High - session[i].Low, Math.Max(Math.Abs(session[i].High - prev), Math.Abs(session[i].Low - prev)));
        }
        var atr = trSum / 14m;
        if (atr <= 0m) return Data("1m ATR is zero (no price movement in the last 14 bars).", last.Close, last.Timestamp);

        var block = new V2Config().AtrExtensionEntryBlock;
        var raw = (last.Close - vwap) / atr;   // compared unrounded, like the READY block
        var ext = Math.Round(raw, 2);
        var (status, detail) = last.Close <= vwap
            ? ("BELOW VWAP", $"1m close is at or below VWAP ({ext:0.00} ATR); the entry needs close above VWAP.")
            : raw < block
                ? ("BACK IN RANGE", $"{ext:0.00} ATR above VWAP, under the {block:0.00} entry block. Check the Red Zone / TOS 1M.")
                : ("EXTENDED", $"{ext:0.00} ATR above VWAP, at or over the {block:0.00} entry block (EXECUTION READY would be withheld).");
        return new AutoScanMorningLeader(seed.Symbol, seed.FirstFlaggedUtc, seed.PeakFromOpen, status, detail,
            last.Close, Math.Round(vwap, 4), Math.Round(atr, 4), ext, last.Timestamp, session.Length,
            dailyAtr is > 0m ? Math.Round(dailyAtr.Value, 4) : null,
            dailyAtr is > 0m ? Math.Round((last.Close - vwap) / dailyAtr.Value, 2) : null);
    }

    /// <summary>
    /// PURPOSE: Daily ATR: the simple mean of the true range of the last 14 completed Daily sessions dated before
    /// <paramref name="sessionDate"/> (the previous close comes from the session before each one, so 15 sessions are
    /// needed). Null with fewer, never estimated.
    /// WHEN CALLED: Once per Morning leader per session by AutoMomentumScanService, and by unit tests.
    /// </summary>
    public static decimal? DailyAtr14(IReadOnlyList<AutoScanBar> dailyBars, DateOnly sessionDate)
    {
        var d = dailyBars.Where(b => AutoMomentumScanRules.EasternDate(b.Timestamp) < sessionDate).OrderBy(b => b.Timestamp).ToArray();
        if (d.Length < 15) return null;
        decimal sum = 0m;
        for (var i = d.Length - 14; i < d.Length; i++)
        {
            var prev = d[i - 1].Close;
            sum += Math.Max(d[i].High - d[i].Low, Math.Max(Math.Abs(d[i].High - prev), Math.Abs(d[i].Low - prev)));
        }
        return sum / 14m;
    }

    /// <summary>
    /// PURPOSE: A leader that is not measured: FORMING during the opening drive, NOT MEASURED outside the session.
    /// WHEN CALLED: By AutoMomentumScanService when the phase is not after the opening drive.
    /// </summary>
    public static AutoScanMorningLeader Unmeasured(AutoScanLeaderSeed seed, string phaseCode) => phaseCode == OpeningDrive
        ? new(seed.Symbol, seed.FirstFlaggedUtc, seed.PeakFromOpen, "FORMING", "Opening drive: the list is still forming; distances start at 10:30 ET.", null, null, null, null, null, 0)
        : new(seed.Symbol, seed.FirstFlaggedUtc, seed.PeakFromOpen, "NOT MEASURED", "Outside the regular session.", null, null, null, null, null, 0);

    /// <summary>PURPOSE: True for the phases in which leaders are measured. WHEN CALLED: Each scan run.</summary>
    public static bool MeasuresLeaders(string phaseCode) => phaseCode is MiddayPullback or ThinAfternoon or OvernightWindow;

    /// <summary>PURPOSE: The UTC instant of an Eastern wall-clock time on a date. WHEN CALLED: By <see cref="For"/> and the 1m request start.</summary>
    public static DateTimeOffset EasternUtc(DateTime easternDate, TimeSpan time)
    {
        var local = easternDate.Date + time;
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>PURPOSE: Resolves America/New_York on Windows or Linux. WHEN CALLED: Once at type initialisation.</summary>
    private static TimeZoneInfo ResolveEastern()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
    }
}
