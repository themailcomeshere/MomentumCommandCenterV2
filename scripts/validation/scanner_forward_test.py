"""
Forward test of the Overnight scanner rules on the names Thinkorswim actually picked each day.

PURPOSE: Asks whether each rule, and 5D-vs-20D momentum, separated better nights among one day's picks, on the next open
and on the next day's GTC_EXT window (07:00-20:00 ET) high.
WHEN CALLED: By hand: python scripts/validation/scanner_forward_test.py <cache-dir>
DATA: archived scans in ..\\MCC-Data\\scanner-exports (first export per scan date with no "loading" cells); completed
delayed-SIP Daily bars for the buy close and next open; completed delayed-SIP 1m bars for the sell window. No bar is
filled or substituted. No fills, spread or fees. Rows are compared within one day, so the market's move cancels.
"""
import csv, datetime as dt, glob, json, math, os, re, statistics, sys
import scan_d_study as S

EXPORTS = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))),
                       "MCC-Data", "scanner-exports")
COLUMNS = ("onWin", "avgOn", "medianOn", "fiveDayOn", "onMomentum", "currentOn", "above20Sma")


def number(text):
    """PURPOSE: A scanner cell as a number, or None when missing. WHEN CALLED: Per cell."""
    try:
        return float(text)
    except (TypeError, ValueError):
        return None


def scans():
    """PURPOSE: One scan per scan date, plus the dates dropped for loading cells. WHEN CALLED: Once."""
    chosen, dropped = {}, set()
    for path in sorted(glob.glob(os.path.join(EXPORTS, "*-imported-*.csv")), key=lambda p: p[-19:]):
        date = os.path.basename(path)[:10]
        with open(path, encoding="utf-8-sig", newline="") as f:
            rows = list(csv.DictReader(f))
        if any(str(r[c]).lower().startswith("loading") for r in rows for c in COLUMNS):
            dropped.add(date)
        elif date not in chosen:
            chosen[date] = [r for r in rows if re.fullmatch(r"[A-Z]{1,5}", r["symbol"])]
    return chosen, sorted(dropped - set(chosen))


def outcomes(date, symbols):
    """PURPOSE: Buy close, next open and next sell-window high per symbol, cached. WHEN CALLED: Per scan date."""
    path = os.path.join(S.CACHE, f"fwd-{date}.json")
    if os.path.exists(path):
        with open(path) as f:
            return json.load(f)
    day = dt.date.fromisoformat(date)
    until = min(day + dt.timedelta(days=10), dt.datetime.now(dt.timezone.utc).date())
    daily = S.bars(symbols, "1Day", date, until.isoformat() + "T00:00:00Z", "sip")
    result = {}
    sessions = sorted({x["t"][:10] for bars in daily.values() for x in bars if x["t"][:10] > date})
    if sessions:
        nxt = sessions[0]
        # Eastern Standard Time: 07:00-20:00 ET is 12:00 to 01:00 UTC the next day.
        end = (dt.date.fromisoformat(nxt) + dt.timedelta(days=1)).isoformat() + "T00:59:00Z"
        minutes = S.bars(symbols, "1Min", nxt + "T12:00:00Z", end, "sip")
        for s in symbols:
            by_day = {x["t"][:10]: x for x in daily.get(s, [])}
            if date in by_day and nxt in by_day:
                result[s] = {"next": nxt, "close": by_day[date]["c"], "open": by_day[nxt]["o"],
                             "high": max((x["h"] for x in minutes.get(s, [])), default=None)}
    if result:  # an unfinished next session is not cached, so a later run can still measure it
        with open(path, "w") as f:
            json.dump(result, f)
    return result


RULES = {
    "ON win % at least 60": lambda r: (r["onWin"], lambda v: v >= 60),
    "20-night average at least 0.10%": lambda r: (r["avgOn"], lambda v: v >= 0.10),
    "median at least the average": lambda r: (None if r["medianOn"] is None or r["avgOn"] is None else r["medianOn"] - r["avgOn"], lambda v: v >= 0),
    "5D above 20D average": lambda r: (None if r["fiveDayOn"] is None or r["avgOn"] is None else r["fiveDayOn"] - r["avgOn"], lambda v: v > 0),
    "today's gap under 3%": lambda r: (r["currentOn"], lambda v: v < 3),
    "above the 20-day SMA": lambda r: (r["above20Sma"], lambda v: v == 1),
}


def main():
    """PURPOSE: Prints each rule's within-day difference between passing and failing picks. WHEN CALLED: By hand."""
    chosen, dropped = scans()
    days = {}
    for date in sorted(chosen):
        found = outcomes(date, [r["symbol"] for r in chosen[date]])
        rows = []
        for r in chosen[date]:
            o = found.get(r["symbol"])
            if o and o["close"] and o["high"]:
                row = {c: number(r[c]) for c in COLUMNS}
                row.update(open=(o["open"] / o["close"] - 1) * 100, high=(o["high"] / o["close"] - 1) * 100)
                rows.append(row)
        if rows:
            days[date] = rows
    everything = [r for rows in days.values() for r in rows]
    print(f"{len(days)} scan nights ({min(days)} to {max(days)}), {len(everything)} picks; dropped for loading cells only: {dropped}")
    for label, key in (("next open", "open"), ("sell-window high", "high")):
        print(f"\nAll picks, {label}: mean {statistics.mean(r[key] for r in everything):+.2f}%, median "
              f"{statistics.median(r[key] for r in everything):+.2f}%")
    print(f"Sell-window high at least +1% over the buy close: {100 * sum(r['high'] >= 1 for r in everything) / len(everything):.0f}% of picks")

    def all_rules(r):
        checks = [test(r) for test in RULES.values()]
        return None if any(v is None for v, _ in checks) else all(f(v) for v, f in checks)

    tests = {name: (lambda rule: lambda r: (lambda v, f: None if v is None else f(v))(*rule(r)))(rule) for name, rule in RULES.items()}
    tests["ALL six rules"] = all_rules
    for rows in days.values():
        known = [r["onMomentum"] for r in rows if r["onMomentum"] is not None]
        for r in rows:
            r["momentumHalf"] = None if r["onMomentum"] is None else r["onMomentum"] > statistics.median(known)
    tests["5D minus 20D in the night's upper half"] = lambda r: r["momentumHalf"]
    print("\nRule: passing minus failing picks on the same night (mean of nightly differences, percentage points)")
    for name, test in tests.items():
        line = f"  {name}:"
        for label, key in (("open", "open"), ("high", "high")):
            diffs, n_pass, n_fail = [], 0, 0
            for rows in days.values():
                yes = [r[key] for r in rows if test(r) is True]
                no = [r[key] for r in rows if test(r) is False]
                n_pass, n_fail = n_pass + len(yes), n_fail + len(no)
                if yes and no:
                    diffs.append(statistics.mean(yes) - statistics.mean(no))
            if len(diffs) > 1:
                mean = statistics.mean(diffs)
                t = mean / (statistics.stdev(diffs) / math.sqrt(len(diffs)))
                line += f"  {label} {mean:+.2f} (t {t:+.1f}, better {sum(d > 0 for d in diffs)}/{len(diffs)} nights, {n_pass} pass / {n_fail} fail)"
            else:
                line += f"  {label}: not enough nights ({n_pass} pass / {n_fail} fail)"
        print(line)


if __name__ == "__main__":
    main()
