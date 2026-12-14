"""
Replays the logged session phases and Morning-leader extension (Intraday-Phase-Plan steps 2-3).

PURPOSE: (a) which scans' flags later reached EXECUTION READY; (b) price after a leader first read BACK IN RANGE,
EXTENDED or BELOW VWAP; (c) how often the 1M block withheld READY on D-only flags after 11:00 Eastern.
WHEN CALLED: By hand: python scripts/validation/phase_replay.py <cache-dir>  (same cache as scan_d_study.py).
DATA: auto-momentum-scans.jsonl, live-signal-log.jsonl, ready-watch-log.jsonl; IEX 1m bars. Exact minutes only; no
filling, fills or costs. Sessions from 2026-12-01 (first logged leaderExtension) to 2026-12-14.
"""
import collections, datetime as dt, json, os, statistics, sys
import scan_d_study as S
from hot_score_study import forward

BLOCK = 2.00
SCANS = ("1", "2A", "2B", "PIV", "D", "MCC")
FIRST, LAST = "2026-12-01", "2026-12-14"


def lines(name):
    """PURPOSE: JSON lines of one MCC log. WHEN CALLED: Per log."""
    with open(os.path.join(S.DATA, name), encoding="utf-8") as f:
        for line in f:
            if line.strip():
                yield json.loads(line)


def eastern_date(text):
    """PURPOSE: Eastern session date and time of a logged UTC timestamp. WHEN CALLED: Per log line."""
    local = dt.datetime.fromisoformat(text[:19]).replace(tzinfo=S.UTC).astimezone(S.EASTERN)
    return local.date().isoformat(), local.time()


def median_line(events):
    """PURPOSE: One printed row of forward medians. WHEN CALLED: Per group."""
    cells = []
    for h in (15, 30, 60, "close"):
        v = [e[h] for e in events if e[h] is not None]
        if v:
            cells.append(f"{h}: {statistics.median(v):+.2f} ({100 * sum(x > 0 for x in v) / len(v):.0f}% up, n={len(v)})")
    return "  ".join(cells) or "no measurable events"


def main():
    """PURPOSE: Builds and prints the three comparisons. WHEN CALLED: By hand."""
    universe = S.universe_by_session()
    cache = {}

    def bars(date, symbol):
        if date not in cache:
            cache[date] = S.load(date, sorted(universe[date]))
        return cache[date]["bars"].get(symbol)

    first_flag, leader = {}, {}
    for r in lines("auto-momentum-scans.jsonl"):
        d = r["sessionDate"]
        if not FIRST <= d <= LAST or not r.get("regularSession"):
            continue
        for s in r["flagged"]:
            tags = (r.get("flaggedTags") or {}).get(s, "").split()
            first_flag.setdefault((d, s), (r["completedAtUtc"], frozenset(t for t in tags if t in SCANS)))
        for s, ext in (r.get("leaderExtension") or {}).items():
            if ext is None:
                continue
            state = "BELOW VWAP" if ext <= 0 else "BACK IN RANGE" if ext < BLOCK else "EXTENDED"
            leader.setdefault((d, s, state), (r["completedAtUtc"], r.get("phase")))

    ready, assessed, blocked = {}, set(), {}
    for r in lines("live-signal-log.jsonl"):
        o = r["observation"]
        d, clock = eastern_date(o["evaluatedAtUtc"])
        if not FIRST <= d <= LAST:
            continue
        key = (d, o["symbol"])
        if o.get("evaluationStatus") == "EVALUATED":
            assessed.add(key)
        if o.get("state") == "EXECUTION READY":
            ready.setdefault(key, o["evaluatedAtUtc"])
        if "ATR from VWAP (entry block" in (o.get("reason") or "") and clock >= dt.time(11, 0):
            blocked[key] = True
    for r in lines("ready-watch-log.jsonl"):
        key = (r.get("sessionDate"), r.get("symbol"))
        if key[0] and FIRST <= key[0] <= LAST:
            ready.setdefault(key, r["alertedAtUtc"])
            assessed.add(key)

    print(f"Sessions {FIRST} to {LAST}\n\n(a) First flag of the day -> EXECUTION READY later the same day")
    for scan in SCANS[:5]:
        for label, keys in ((f"{scan} (with others)", [k for k, v in first_flag.items() if scan in v[1] and len(v[1]) > 1]),
                            (f"{scan} only", [k for k, v in first_flag.items() if v[1] == {scan}])):
            graded = [k for k in keys if k in assessed]
            later = [k for k in graded if k in ready and ready[k] >= first_flag[k][0][:19]]
            if keys:
                print(f"  {label:18s} flagged {len(keys):4d}  graded {len(graded):4d}  READY later {len(later):3d}"
                      f"  ({100 * len(later) / len(graded) if graded else 0:.0f}% of graded)")

    print("\n(b) Price after a leader's first reading of each state (next-minute entry, median %)")
    events = []
    for (d, s, state), (at, phase) in leader.items():
        rows = bars(d, s)
        out = forward(rows, d, at[:19]) if rows else None
        if out:
            events.append(dict(out, state=state, phase=phase, date=d))
    for state in ("BACK IN RANGE", "EXTENDED", "BELOW VWAP"):
        chosen = [e for e in events if e["state"] == state]
        print(f"  {state:14s} {median_line(chosen)}")
        for phase in ("MIDDAY_PULLBACK", "THIN_AFTERNOON"):
            print(f"      {phase:18s} {median_line([e for e in chosen if e['phase'] == phase])}")
    print("  same day, BACK IN RANGE minus EXTENDED median:")
    for h in (15, 30, 60, "close"):
        diffs = []
        for d in sorted({e["date"] for e in events}):
            side = {s: [e[h] for e in events if e["date"] == d and e["state"] == s and e[h] is not None] for s in ("BACK IN RANGE", "EXTENDED")}
            if min(map(len, side.values())) >= 3:
                diffs.append(statistics.median(side["BACK IN RANGE"]) - statistics.median(side["EXTENDED"]))
        print(f"    {h}: {statistics.median(diffs):+.2f}, BACK IN RANGE better in {sum(x > 0 for x in diffs)} of {len(diffs)} sessions")

    d_only = [k for k, v in first_flag.items() if v[1] == {"D"} and eastern_date(v[0])[1] >= dt.time(11, 0)]
    graded = [k for k in d_only if k in assessed]
    print(f"\n(c) D-only flags first seen after 11:00 ET: {len(d_only)}; graded {len(graded)}; "
          f"withheld by the block {sum(k in blocked for k in graded)}; reached READY {sum(k in ready for k in graded)}")


if __name__ == "__main__":
    main()
