"""Sub-$3 gainers, measured on the side (operator request 2026-12-10). Research only: no alert, no signal, no rule change.

MCC already saves Alpaca's top-50 gainers every 30 s in scanner-discoveries.jsonl, so nothing new is logged. For each
symbol and session whose FIRST regular-session sighting is under $3 (warrants, rights and units left out), this reads IEX
5m bars through the running MCC and measures from the first full bar after that sighting to the session's last bar:
close, highest high and lowest low. A symbol with no usable bars is counted as missing, never filled in. Changes are
before fees and spread and are not fills.

Usage: python sub3_gainers.py <scanner-discoveries.jsonl> <from YYYY-MM-DD> <to YYYY-MM-DD> <out.json> [mcc-url]
"""
import json, re, statistics, sys, urllib.request
from datetime import datetime, timedelta, timezone

# This machine has no tzdata. Eastern standard time (UTC-5) runs 2026-11-01 to 2027-03-13; other dates are refused.
ET = timezone(timedelta(hours=-5))
NON_COMMON = re.compile(r"^[A-Z]{4,}[WRU]$|\.(WS|WT|W|U|R|RT)$")

def first_sightings(path, start, end):
    first = {}
    with open(path, encoding="utf-8") as f:
        for line in f:
            if "ALPACA_TOP_GAINERS" not in line: continue
            try:
                d = json.loads(line)["discovery"]
                if d["scannerGroup"] != "ALPACA_TOP_GAINERS": continue
                at = datetime.fromisoformat(d["observedAt"].replace("Z", "+00:00")[:26] + "+00:00") if d["observedAt"].endswith("Z") else datetime.fromisoformat(d["observedAt"])
                price = float(d["rawFields"]["price"]); pct = float(d["rawFields"]["percent_change"]); sym = d["symbol"].upper()
            except (ValueError, KeyError, TypeError): continue
            local = at.astimezone(ET); day = local.date().isoformat()
            if not (start <= day <= end) or local.weekday() > 4 or not (9, 30) <= (local.hour, local.minute) < (15, 30): continue
            key = (day, sym)
            if key not in first or at < first[key][0]: first[key] = (at, price, pct)
    return {k: v for k, v in first.items() if v[1] < 3 and not NON_COMMON.search(k[1])}

def bars(url, sym, start, end):
    q = f"{url}/api/market-data/bars?symbol={sym}&timeframe=5m&from={start}T13:00:00Z&to={end}T22:00:00Z"
    with urllib.request.urlopen(q, timeout=60) as r: data = json.load(r)["bars"]
    out = []
    for b in data:
        k = {x.lower(): x for x in b}
        t = datetime.fromisoformat(b[k["timestamp"]][:19]).replace(tzinfo=timezone.utc)
        out.append((t, b[k["high"]], b[k["low"]], b[k["close"]]))
    return sorted(out)

def stats(rows):
    if not rows: return {"n": 0}
    c = [r["to_close_pct"] for r in rows]
    return {"n": len(rows), "median_to_close_pct": round(statistics.median(c), 2), "mean_to_close_pct": round(sum(c) / len(c), 2),
            "above_entry": sum(1 for x in c if x > 0), "median_high_pct": round(statistics.median(r["high_pct"] for r in rows), 2),
            "median_low_pct": round(statistics.median(r["low_pct"] for r in rows), 2),
            "closed_down_10_or_more": sum(1 for x in c if x <= -10), "closed_up_10_or_more": sum(1 for x in c if x >= 10)}

def main(path, start, end, out, url="http://localhost:53360"):
    if not ("2026-11-02" <= start <= end <= "2027-03-12"): raise SystemExit("dates must be inside Eastern standard time 2026-11-02..2027-03-12")
    first = first_sightings(path, start, end)
    cache, rows, missing = {}, [], []
    for (day, sym), (at, price, pct) in sorted(first.items()):
        if sym not in cache:
            try: cache[sym] = bars(url, sym, start, end)
            except Exception as e: cache[sym] = []; print("no bars", sym, type(e).__name__, file=sys.stderr)
        session = [b for b in cache[sym] if b[0].astimezone(ET).date().isoformat() == day and (b[0].astimezone(ET).hour, b[0].astimezone(ET).minute) < (16, 0)]
        after = [b for b in session if b[0] >= at]
        # entry bar must start within 10 minutes of the sighting; the exit bar must be in the last 30 minutes
        if not after or after[0][0] - at > timedelta(minutes=10) or (after[-1][0].astimezone(ET).hour, after[-1][0].astimezone(ET).minute) < (15, 30) or len(after) < 2:
            missing.append([day, sym]); continue
        entry = after[0][3]; rest = after[1:]
        rows.append({"date": day, "symbol": sym, "first_seen_utc": at.isoformat(), "list_price": price, "list_pct": pct, "entry": entry,
                     "to_close_pct": (rest[-1][3] / entry - 1) * 100, "high_pct": (max(b[1] for b in rest) / entry - 1) * 100,
                     "low_pct": (min(b[2] for b in rest) / entry - 1) * 100})
    res = {"from": start, "to": end, "sightings_under_3": len(first), "measured": len(rows), "missing": len(missing),
           "all": stats(rows), "by_date": {d: stats([r for r in rows if r["date"] == d]) for d in sorted({r["date"] for r in rows})},
           "rows": rows, "missing_rows": missing}
    json.dump(res, open(out, "w"), indent=1)
    print(json.dumps({k: v for k, v in res.items() if k not in ("rows", "missing_rows")}, indent=1))

if __name__ == "__main__":
    main(*sys.argv[1:])
