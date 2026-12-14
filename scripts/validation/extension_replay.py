"""
Replays READY lines withheld by the 2.00 ATR (1m) extension block since 2026-12-02, by extension band and by unit.

PURPOSE: Shows what price did after the block withheld READY, whether a 5m-ATR or Daily-ATR unit would have sorted
those signals better, and whether stocks over 4 ATR (the Red Zone removal line) later reached READY.
WHEN CALLED: By hand: python scripts/validation/extension_replay.py <cache-dir>  (same cache as scan_d_study.py).
DATA: live-signal-log.jsonl and ready-watch-log.jsonl; IEX 1m and 5m bars; completed delayed-SIP Daily bars. Entry =
open of the next minute after the evaluation; exact minutes only; no filling, fills or costs. Same questions as
Replay-ExtensionBlock.ps1 and Compare-ExtensionUnits.ps1, counted once per symbol per day.
"""
import datetime as dt, json, os, re, statistics, sys
import scan_d_study as S
from hot_score_study import forward
from phase_replay import lines, eastern_date, median_line

FIRST, LAST = "2026-12-02", "2026-12-14"


def atr14(rows):
    """PURPOSE: Simple mean of the last 14 true ranges of [t,o,h,l,c] rows; None with fewer than 15. WHEN CALLED: Per unit."""
    if len(rows) < 15:
        return None
    total = sum(max(rows[i][2] - rows[i][3], abs(rows[i][2] - rows[i - 1][4]), abs(rows[i][3] - rows[i - 1][4]))
                for i in range(len(rows) - 14, len(rows)))
    return total / 14


def extra(date, symbols):
    """PURPOSE: Earlier 5m bars and completed Daily bars for one date's signals, cached. WHEN CALLED: Per date."""
    path = os.path.join(S.CACHE, f"ext-{date}.json")
    if os.path.exists(path):
        with open(path) as f:
            return json.load(f)
    day = dt.date.fromisoformat(date)
    five = S.bars(symbols, "5Min", (day - dt.timedelta(days=6)).isoformat(), date + "T20:59:00Z", "iex")
    daily = S.bars(symbols, "1Day", (day - dt.timedelta(days=40)).isoformat(),
                   (day - dt.timedelta(days=1)).isoformat() + "T23:00:00Z", "sip")
    pack = lambda source: {s: [[x["t"], x["o"], x["h"], x["l"], x["c"], x["v"]] for x in b] for s, b in source.items()}
    result = {"five": pack(five), "daily": pack(daily)}
    with open(path, "w") as f:
        json.dump(result, f)
    return result


def main():
    """PURPOSE: Builds the withheld signals and prints every comparison. WHEN CALLED: By hand."""
    withheld, over4, ready = {}, {}, {}
    for r in lines("live-signal-log.jsonl"):
        o = r["observation"]
        d, clock = eastern_date(o["evaluatedAtUtc"])
        if not FIRST <= d <= LAST or not dt.time(9, 30) <= clock < dt.time(16, 0):
            continue
        key, reason = (d, o["symbol"]), o.get("reason") or ""
        if o.get("state") == "EXECUTION READY":
            ready.setdefault(key, []).append(o["evaluatedAtUtc"][:19])
        match = re.search(r"1M is ([0-9.]+) ATR from VWAP", reason)
        if match and "entry block" in reason and o.get("oneMinuteBarUtc") and o.get("lastClose"):
            ext = float(match.group(1))
            withheld.setdefault(key, dict(ext=ext, bar=o["oneMinuteBarUtc"][:19], at=o["evaluatedAtUtc"][:19], close=o["lastClose"]))
            if ext >= 4:
                over4.setdefault(key, o["evaluatedAtUtc"][:19])
    for r in lines("ready-watch-log.jsonl"):
        if FIRST <= (r.get("sessionDate") or "") <= LAST:
            ready.setdefault((r["sessionDate"], r["symbol"]), []).append(r["alertedAtUtc"][:19])

    events = []
    for date in sorted({d for d, _ in withheld}):
        symbols = sorted(s for d, s in withheld if d == date)
        base, more = S.load(date, symbols), extra(date, symbols)
        for symbol in symbols:
            signal, rows = withheld[(date, symbol)], base["bars"].get(symbol)
            out = forward(rows, date, signal["at"]) if rows else None
            if out is None:
                continue
            session = [r for r in rows if r[0][:19] <= signal["bar"]]
            volume = sum(r[5] for r in session)
            if not volume:
                continue
            vwap = sum((r[2] + r[3] + r[4]) / 3 * r[5] for r in session) / volume
            distance = abs(signal["close"] - vwap)
            end = dt.datetime.fromisoformat(signal["bar"]) + dt.timedelta(minutes=1)
            five = [r for r in more["five"].get(symbol, [])
                    if dt.datetime.fromisoformat(r[0][:19]) + dt.timedelta(minutes=5) <= end and "14:30" <= r[0][11:16] < "21:00"]
            unit = lambda a: distance / a if a else None
            events.append(dict(out, ext=signal["ext"], date=date, five=unit(atr14(five)),
                               daily=unit(atr14([r for r in more["daily"].get(symbol, []) if r[0][:10] < date]))))

    print(f"{len(withheld)} symbol-days withheld, {len(events)} measurable, {FIRST} to {LAST}")
    print("\nBy 1m extension band (median %)")
    for low, high in ((2, 4), (4, 8), (8, 15), (15, 10_000)):
        chosen = [e for e in events if low <= e["ext"] < high]
        print(f"  {low}-{high if high < 100 else '+'} ATR  {median_line(chosen)}")
    print("\nSame signals, other units (below the line would have passed)")
    for name, key, line in (("5m ATR", "five", 2.0), ("Daily ATR", "daily", 0.15)):
        for label, test in (("under", lambda v: v < line), ("at or over", lambda v: v >= line)):
            chosen = [e for e in events if e[key] is not None and test(e[key])]
            print(f"  {name} {label} {line}: {median_line(chosen)}")
    later = [k for k, at in over4.items() if any(t > at for t in ready.get(k, []))]
    print(f"\nSymbol-days that read 4+ ATR: {len(over4)}; reached EXECUTION READY later the same day: {len(later)}")


if __name__ == "__main__":
    main()
