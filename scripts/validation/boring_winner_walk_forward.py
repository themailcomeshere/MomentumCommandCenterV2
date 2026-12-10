"""Boring Winner walk-forward test (research only; never READY, a quote or a trade instruction).

Reads an overnight-history pairs.csv (Symbol, BuySessionDate, NextSessionDate, BuyClose, NextOpen, ReturnPct) and, for
every symbol-night, evaluates the exact Boring Winner rule from ThinkorswimDailyGapCalculator.cs using ONLY data known at
that buy close (the 20 overnight returns ending at that session's open, and the last 20 closes including that close),
then records the NEXT night's close-to-open return. Nothing is tuned: the rule is fixed, so every night is out of sample
for the rule; the halves and the monthly split only check stability.

Usage: python boring_winner_walk_forward.py <pairs.csv> <out.json>
"""
import csv, json, math, statistics, sys
from collections import defaultdict
from datetime import date

def load(path):
    rows = defaultdict(list)
    with open(path, encoding="utf-8-sig", newline="") as f:
        for r in csv.DictReader(f):
            rows[r["Symbol"]].append((r["BuySessionDate"], r["NextSessionDate"], float(r["BuyClose"]), float(r["ReturnPct"])))
    for s in rows: rows[s].sort()
    return rows

def rule(rets, closes):
    """rets: last 20 returns in percent; closes: last 20 closes incl. the current one."""
    win = sum(1 for x in rets if x > 0) * 100 / 20
    avg = sum(rets) / 20
    inr = sum(1 for x in rets if 0.10 <= x <= 3.00)
    sd = statistics.stdev(rets)
    above = closes[-1] > sum(closes) / 20
    return win >= 60 and 0.10 <= avg <= 3.00 and inr >= 10 and sd <= 3.00 and above

def summarize(v):
    n = len(v)
    if n == 0: return {"n": 0}
    m = sum(v) / n
    sd = statistics.stdev(v) if n > 1 else float("nan")
    se = sd / math.sqrt(n) if n > 1 else float("nan")
    return {"n": n, "win_pct": round(100 * sum(1 for x in v if x > 0) / n, 2), "mean_pct": round(m, 4),
            "ci95_low": round(m - 1.96 * se, 4), "ci95_high": round(m + 1.96 * se, 4),
            "median_pct": round(statistics.median(v), 4), "p5_pct": round(sorted(v)[int(0.05 * (n - 1))], 4)}

def main(path, out):
    data = load(path)
    obs = []  # (date, symbol, passed, next_return)
    for sym, pairs in data.items():
        for i in range(20, len(pairs)):
            window = pairs[i - 20:i + 1]  # pairs i-20..i ; pair i is the outcome night
            # contiguity: every pair's NextSession must equal the following pair's BuySession (no missing session)
            if any(window[k][1] != window[k + 1][0] for k in range(20)):
                continue
            rets = [window[k][3] for k in range(20)]            # overnight returns ending at open of buy session t
            closes = [window[k][2] for k in range(1, 21)]        # closes of sessions t-19..t
            obs.append((pairs[i][0], sym, rule(rets, closes), pairs[i][3]))
    obs.sort()
    dates = sorted({o[0] for o in obs})
    mid = dates[len(dates) // 2]
    def grp(f): return [o[3] for o in obs if f(o)]
    res = {"pairs_file": path, "observations": len(obs), "first_date": dates[0], "last_date": dates[-1], "split_date": mid,
           "all": summarize(grp(lambda o: True)), "pass": summarize(grp(lambda o: o[2])), "not_pass": summarize(grp(lambda o: not o[2])),
           "pass_first_half": summarize(grp(lambda o: o[2] and o[0] < mid)), "pass_second_half": summarize(grp(lambda o: o[2] and o[0] >= mid)),
           "not_pass_first_half": summarize(grp(lambda o: not o[2] and o[0] < mid)), "not_pass_second_half": summarize(grp(lambda o: not o[2] and o[0] >= mid))}
    by_year = defaultdict(lambda: ([], []))
    for d, s, p, r in obs: by_year[d[:4]][0 if p else 1].append(r)
    res["by_year"] = {y: {"pass": summarize(a), "not_pass": summarize(b)} for y, (a, b) in sorted(by_year.items())}
    # symbol concentration among PASS nights
    cnt = defaultdict(int)
    for d, s, p, r in obs:
        if p: cnt[s] += 1
    res["pass_symbols"] = len(cnt)
    res["pass_top5_symbols"] = sorted(cnt.items(), key=lambda kv: -kv[1])[:5]
    # difference PASS - NOT_PASS (Welch)
    a, b = grp(lambda o: o[2]), grp(lambda o: not o[2])
    if len(a) > 1 and len(b) > 1:
        se = math.sqrt(statistics.variance(a) / len(a) + statistics.variance(b) / len(b))
        d = sum(a) / len(a) - sum(b) / len(b)
        res["pass_minus_not_pass"] = {"diff_mean_pct": round(d, 4), "t": round(d / se, 2)}
    # distinct trading dates carrying a PASS (clustering: same-day PASS nights share market moves)
    pass_dates = defaultdict(list)
    for d, s, p, r in obs:
        if p: pass_dates[d].append(r)
    day_means = [sum(v) / len(v) for v in pass_dates.values()]
    res["pass_days"] = len(day_means)
    res["pass_day_mean_of_means_pct"] = round(sum(day_means) / len(day_means), 4) if day_means else None
    json.dump(res, open(out, "w"), indent=1)
    print(json.dumps(res, indent=1))

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
