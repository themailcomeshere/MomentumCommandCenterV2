"""Independent replay of INTRADAY-PLAN-1 (intraday Stage 0 shadow) on the stored READY alert log. Research only.

Same rules as IntradayPlanRules.cs, written separately so a bug in one shows up as a difference: first READY alert per
symbol per session (from 2026-12-07), entry at the open of the first 1m bar at or after the alert, stop -1.0%, target +1.0%,
exit at the close of the 60th bar or the last bar before the close, stop first if one bar touches both, a gap through the
stop fills at the open, 0.37% assumed round-trip cost, SPY over the same minutes subtracted. Missing bars are never filled.
IEX 1m bars only (completed historical bars). Credentials are read at run time from user secrets and never printed.
Per-trade rows go outside the repo (Alpaca data is not committed).

Usage: python -I intraday_plan_replay.py <ready-watch-log.jsonl> <out.csv>
"""
import csv, json, os, random, sys, time, urllib.parse, urllib.request
from collections import defaultdict
from datetime import datetime, timedelta, timezone

STOP, TARGET, HOLD, COST = 1.0, 1.0, 60, 0.37


def creds():
    p = os.path.join(os.environ["APPDATA"], "Microsoft", "UserSecrets", "MomentumCommandCenterV2-API-Local", "secrets.json")
    s = json.load(open(p, encoding="utf-8-sig"))
    return s["MarketData:Alpaca:ApiKey"], s["MarketData:Alpaca:ApiSecret"]


def parse(t):
    t = t.replace("Z", "+00:00")
    if "." in t:
        head, rest = t.split(".", 1); frac = ""; i = 0
        while i < len(rest) and rest[i].isdigit(): frac += rest[i]; i += 1
        t = head + "." + frac[:6].ljust(6, "0") + rest[i:]
    return datetime.fromisoformat(t).astimezone(timezone.utc)


def bars(sym, start, end, key, sec):
    out, token = {}, None
    while True:
        q = {"timeframe": "1Min", "start": start.strftime("%Y-%m-%dT%H:%M:%SZ"), "end": end.strftime("%Y-%m-%dT%H:%M:%SZ"),
             "limit": 10000, "feed": "iex", "adjustment": "raw"}
        if token: q["page_token"] = token
        req = urllib.request.Request(f"https://data.alpaca.markets/v2/stocks/{sym}/bars?" + urllib.parse.urlencode(q),
                                     headers={"APCA-API-KEY-ID": key, "APCA-API-SECRET-KEY": sec})
        d = json.load(urllib.request.urlopen(req, timeout=30))
        for b in d.get("bars") or []:
            out[parse(b["t"])] = b
        token = d.get("next_page_token")
        if not token: return out
    time.sleep(0.3)


def simulate(alert_t, b, spy, close):
    m = timedelta(minutes=1)
    frm = alert_t.replace(second=0, microsecond=0)
    if frm < alert_t: frm += m
    if frm >= close: return ("NO_ENTRY",)
    if frm not in b or b[frm]["o"] <= 0: return ("NO_ENTRY",)
    entry = b[frm]["o"]; stop = entry * (1 - STOP / 100); target = entry * (1 + TARGET / 100)
    planned = frm + (HOLD - 1) * m; last_bar = close - m
    cut = planned > last_bar; last = last_bar if cut else planned
    t = frm
    while t <= last:
        if t not in b: return ("PATH_GAP",)
        x = b[t]; ex = reason = None
        if x["o"] <= stop: ex, reason = x["o"], "STOP_GAP"
        elif x["l"] <= stop: ex, reason = stop, "STOP"
        elif x["o"] >= target or x["h"] >= target: ex, reason = target, "TARGET"
        elif t == last: ex, reason = x["c"], "CLOSE" if cut else "TIME"
        if ex is not None:
            gross = (ex - entry) / entry * 100; net = gross - COST
            sp = None
            if frm in spy and t in spy and spy[frm]["o"] > 0: sp = (spy[t]["c"] - spy[frm]["o"]) / spy[frm]["o"] * 100
            return ("RESOLVED", gross, net, sp, None if sp is None else net - sp, reason)
        t += m
    return ("PATH_GAP",)


def main(log, out):
    key, sec = creds()
    first = {}
    for line in open(log, encoding="utf-8"):
        try: a = json.loads(line)
        except ValueError: continue
        if a["sessionDate"] < "2026-12-07": continue
        k = (a["sessionDate"], a["symbol"]); t = parse(a["alertedAtUtc"])
        if k not in first or t < first[k]: first[k] = t
    days = defaultdict(list)
    for (d, s), t in first.items(): days[d].append((s, t))
    rows = []
    for d in sorted(days):
        close = datetime.fromisoformat(d + "T21:00:00+00:00")
        start = min(t for _, t in days[d]) - timedelta(minutes=30)
        spy = bars("SPY", start, close, key, sec)
        for s, t in sorted(days[d], key=lambda x: x[1]):
            b = bars(s, t - timedelta(minutes=30), close, key, sec)
            if not b: print("no bars", d, s); continue
            rows.append((d, s, t.isoformat()) + simulate(t, b, spy, close))
    with open(out, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f); w.writerow(["Date", "Symbol", "AlertUtc", "Status", "Gross", "Net", "Spy", "Adjusted", "Reason"])
        for r in rows: w.writerow(list(r[:4]) + list(r[4:]) if len(r) > 4 else list(r))
    res = [r for r in rows if r[3] == "RESOLVED"]
    print("first alerts", len(rows), "resolved", len(res), "no entry", sum(r[3] == "NO_ENTRY" for r in rows), "path gap", sum(r[3] == "PATH_GAP" for r in rows),
          "sessions", len({r[0] for r in res}))
    if not res: return
    mean = lambda v: sum(v) / len(v) if v else None
    print("gross mean", round(mean([r[4] for r in res]), 3), "net mean", round(mean([r[5] for r in res]), 3),
          "adjusted mean", None if not [r for r in res if r[7] is not None] else round(mean([r[7] for r in res if r[7] is not None]), 3))
    from collections import Counter
    print("exits", dict(Counter(r[8] for r in res)))
    print("worst gross", round(min(r[4] for r in res), 2), "net>0:", sum(r[5] > 0 for r in res), "of", len(res))
    adj = defaultdict(list)
    for r in res:
        if r[7] is not None: adj[r[0]].append(r[7])
    if adj:
        days_ = list(adj.values()); rng = random.Random(20261216); ms = []
        for _ in range(4000):
            tot = n = 0
            for _ in days_:
                v = rng.choice(days_); tot += sum(v); n += len(v)
            ms.append(tot / n)
        ms.sort(); print("bootstrap lower bound", round(ms[100], 3), "positive sessions", sum(sum(v) / len(v) > 0 for v in days_), "of", len(days_))
        for d in sorted(adj): print(" ", d, len(adj[d]), "trades, adjusted mean", round(sum(adj[d]) / len(adj[d]), 3))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
