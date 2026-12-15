"""Blind Daily-bar replay of the Automated Overnight exits (research only; never READY, a quote or a trade instruction).

At each buy-day close the replay uses only what was known then: the symbol's previous 20 overnight returns (pairs.csv)
for the Boring Winner rule and the Median ON % target. Day 2 data is read only to settle the trade. Nothing is fitted or
tuned. Three exits on the same entries:
  OPEN      sell at the Day 2 Daily open (no limit)
  LIM_0.5   limit sell at fill x 1.005 (ceil to tick), else the Day 2 Daily close
  LIM_MED   limit sell at fill x (1 + Median ON %), else the Day 2 Daily close; skipped when the median is missing or <= 0
Proxies (printed with the result): buy fill = buy-day Daily close (the LOC limit cannot be tested without a 15:30 price, so
every buy is assumed to fill); a limit counts as filled when the Day 2 Daily high >= limit + 1 tick, at the limit (at the
open when the open is at or above it); the Daily high may or may not include extended-hours prints (checked separately
against 1m bars where available); returns are gross; the universe is the ~39 symbols in pairs.csv (hindsight).

Usage: python -I auto_overnight_blind_daily.py <pairs.csv> <daily.csv> <first YYYY-MM-DD> <last YYYY-MM-DD> <out.json> <trades.csv>
"""
import csv, importlib.util, json, math, os, random, statistics, sys
from collections import defaultdict

TICK, BOOT = 0.01, 2000


def ceil_tick(x): return math.ceil(round(x / TICK, 6)) * TICK


def stats(rets, dates):
    n = len(rets)
    if n == 0: return {"n": 0}
    byd = defaultdict(list)
    for r, d in zip(rets, dates): byd[d].append(r)
    ds, rnd, means = list(byd), random.Random(20261215), []
    for _ in range(BOOT):
        pick = [x for d in (rnd.choice(ds) for _ in ds) for x in byd[d]]
        means.append(sum(pick) / len(pick))
    means.sort(); s = sorted(rets)
    return {"n": n, "days": len(ds), "mean_pct": round(sum(rets) / n, 4), "ci95_by_day": [round(means[int(.025 * BOOT)], 4), round(means[int(.975 * BOOT)], 4)],
            "median_pct": round(statistics.median(rets), 4), "up_pct": round(100 * sum(1 for x in rets if x > 0) / n, 1),
            "p5_pct": round(s[int(.05 * (n - 1))], 4), "worst_pct": round(s[0], 4)}


def main(pairs_path, daily_path, first, last, out_path, trades_path):
    bw_spec = importlib.util.spec_from_file_location("bw", os.path.join(os.path.dirname(os.path.abspath(__file__)), "boring_winner_walk_forward.py"))
    bw = importlib.util.module_from_spec(bw_spec); bw_spec.loader.exec_module(bw)
    hist = defaultdict(dict)
    for sym, rows in bw.load(pairs_path).items():
        for b, n, c, r in rows: hist[sym][b] = (n, c, r)
    daily = {}
    for r in csv.DictReader(open(daily_path, encoding="utf-8")):
        daily[(r["Symbol"], r["Date"])] = tuple(float(r[k]) for k in ("Open", "High", "Low", "Close"))
    sessions = sorted({d for (s, d) in daily if s == "SPY"})
    nxt = {sessions[i]: sessions[i + 1] for i in range(len(sessions) - 1)}

    def window(sym, d):
        seq = sorted(hist.get(sym, {}))
        if d not in hist.get(sym, {}): return None
        i = seq.index(d)
        if i < 20: return None
        win = [(b, *hist[sym][b]) for b in seq[i - 20:i + 1]]
        if any(win[k][1] != win[k + 1][0] for k in range(20)): return None
        return [w[3] for w in win[:20]], [w[2] for w in win[1:21]]

    rows, skips = [], defaultdict(int)
    mism = 0
    for (sym, d1), bar1 in sorted(daily.items(), key=lambda kv: (kv[0][1], kv[0][0])):
        if sym == "SPY" or d1 < first or d1 > last or d1 not in nxt: continue
        d2 = nxt[d1]
        bar2 = daily.get((sym, d2))
        if bar2 is None: skips["NO_DAY2_DAILY_BAR"] += 1; continue
        p = hist[sym].get(d1)
        if p and p[0] != d2: skips["PAIR_SESSION_MISMATCH"] += 1; continue
        w = window(sym, d1)
        med = statistics.median(w[0]) if w else None
        gate = bw.rule(w[0], w[1]) if w else None
        fill = bar1[3]
        spy1, spy2 = daily.get(("SPY", d1)), daily.get(("SPY", d2))
        spy_on = (spy2[0] / spy1[3] - 1) * 100 if spy1 and spy2 else None
        if p and abs(p[2] - (bar2[0] / fill - 1) * 100) > 0.01: mism += 1

        def limit_exit(tpct):
            lim = ceil_tick(fill * (1 + tpct / 100))
            if bar2[1] >= lim + TICK:
                px = bar2[0] if bar2[0] >= lim else lim
                return (px / fill - 1) * 100, True
            return (bar2[3] / fill - 1) * 100, False
        r_open = (bar2[0] / fill - 1) * 100
        r05, f05 = limit_exit(0.5)
        rm, fm = (limit_exit(med) if med is not None and med > 0 else (None, None))
        rows.append(dict(sym=sym, d1=d1, d2=d2, fill=fill, med=med, bw=gate, open=r_open, lim05=r05, f05=f05, limmed=rm, fmed=fm,
                         close2=(bar2[3] / fill - 1) * 100, spy_on=spy_on))
    res = {"first": first, "last": last, "candidates": len(rows), "skips": dict(skips), "pair_vs_daily_open_mismatches": mism,
           "symbols": len({r["sym"] for r in rows}), "sessions": len({r["d1"] for r in rows})}
    groups = {"ALL": lambda r: True, "BW_PASS": lambda r: r["bw"] is True, "BW_NOT_PASS": lambda r: r["bw"] is False,
              "BW_UNKNOWN": lambda r: r["bw"] is None}
    res["groups"] = {}
    for gname, f in groups.items():
        sel = [r for r in rows if f(r)]
        med_sel = [r for r in sel if r["limmed"] is not None]
        g = {"candidates": len(sel), "median_eligible": len(med_sel)}
        for label, pool, key in (("OPEN_all", sel, "open"), ("LIM_0.5_all", sel, "lim05"), ("CLOSE2_all", sel, "close2"),
                                 ("OPEN_med_eligible", med_sel, "open"), ("LIM_0.5_med_eligible", med_sel, "lim05"), ("LIM_MED_med_eligible", med_sel, "limmed")):
            g[label] = stats([r[key] for r in pool], [r["d1"] for r in pool])
        g["LIM_0.5_fill_rate_pct"] = round(100 * sum(1 for r in sel if r["f05"]) / len(sel), 1) if sel else None
        g["LIM_MED_fill_rate_pct"] = round(100 * sum(1 for r in med_sel if r["fmed"]) / len(med_sel), 1) if med_sel else None
        spy = [r["spy_on"] for r in sel if r["spy_on"] is not None]
        g["SPY_overnight_mean_pct"] = round(sum(spy) / len(spy), 4) if spy else None
        g["OPEN_minus_SPY"] = stats([r["open"] - r["spy_on"] for r in sel if r["spy_on"] is not None], [r["d1"] for r in sel if r["spy_on"] is not None])
        res["groups"][gname] = g
    mo = defaultdict(list)
    for r in rows: mo[r["d1"][:7]].append(r)
    res["by_month_ALL"] = {m: {"n": len(v), "open_mean": round(sum(x["open"] for x in v) / len(v), 4), "lim05_mean": round(sum(x["lim05"] for x in v) / len(v), 4)} for m, v in sorted(mo.items())}
    json.dump(res, open(out_path, "w"), indent=1)
    with open(trades_path, "w", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
    print(json.dumps(res, indent=1))


if __name__ == "__main__":
    main(*sys.argv[1:7])
