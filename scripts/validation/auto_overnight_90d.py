"""Automated Overnight 90-day shadow replay (research only; never READY, a quote or a trade instruction).

Applies the Stage 0 order mechanics (AUTO-OVERNIGHT-SHADOW-1: Limit-on-Close buy with the 25%-of-target allowance capped
at 0.15%, sell limit at fill x (1 + target), one-tick trade-through, fallback exits) to every symbol-session that has
delayed-SIP 1m bars in the MCC bar store, using only data known at the decision time. Nothing is fitted.

Limits that are printed with the result: the universe is the ~62 symbols MCC later tracked (hindsight), a real READY
cannot be rebuilt for past days (5M structure, catalyst sign-off, exclusions were not logged), the reference price is the
15:30 ET 1m close (proxy for the first READY), the buy fill is the 15:59 ET 1m close (proxy for the auction print), and
returns are gross.

Usage: python -I auto_overnight_90d.py <market-bars.jsonl> <pairs.csv> <ready-shadow-log.jsonl> <out.json> <trades.csv> [fixed|median]

Target mode: fixed = the untested +0.5% READY heuristic (default); median = the symbol's 20-night median overnight return
known at that buy close (operator decision 2026-12-15), skipped when it is missing or not positive. Run once, not tuned.
"""
import csv, importlib.util, json, math, os, random, statistics, sys
from collections import defaultdict
from datetime import date, datetime, timedelta, timezone

TICK = 0.01
EDGE_SHARE, CAP_PCT, TARGET_PCT = 0.25, 0.15, 0.50   # Stage 0 defaults; target = the untested +0.5% READY heuristic
EARLY_CLOSE = {"2026-11-27"}
FIRST_DATE = "2026-09-16"                             # 90 calendar days before 2026-12-14
BOOT = 2000


def to_et(ts):
    t = datetime.fromisoformat(ts).astimezone(timezone.utc)
    off = -4 if datetime(2026, 3, 8, 7, tzinfo=timezone.utc) <= t < datetime(2026, 11, 1, 6, tzinfo=timezone.utc) else -5
    return t + timedelta(hours=off)


def load_bars(path):
    bars = defaultdict(dict)   # (symbol, date) -> {minute-of-day: (o,h,l,c)}; last observation in file order wins
    with open(path, "rb") as f:
        for line in f:
            if b'"feed":"sip"' not in line or b'"5m"' in line or b'"provider":"Alpaca"' not in line:
                continue
            try:
                o = json.loads(line)
            except ValueError:
                continue
            b = o["bar"]
            if b.get("feed") != "sip" or b.get("timeframe") != "1m" or b.get("provider") != "Alpaca":
                continue
            e = to_et(b["timestamp"])
            bars[(b["symbol"], e.date().isoformat())][e.hour * 60 + e.minute] = (b["open"], b["high"], b["low"], b["close"])
    return bars


def rc_min(d):
    return 13 * 60 if d in EARLY_CLOSE else 16 * 60


def floor_tick(x): return math.floor(round(x / TICK, 6)) * TICK


def ceil_tick(x): return math.ceil(round(x / TICK, 6)) * TICK


def simulate(day1, day2, d1, d2, ref_before_close, target_pct):
    """Returns dict or a skip reason string."""
    rc1, rc2 = rc_min(d1), rc_min(d2)
    ref_bar, close_bar = day1.get(rc1 - ref_before_close), day1.get(rc1 - 1)
    if ref_bar is None: return "NO_REF_BAR"
    if close_bar is None: return "NO_CLOSE_BAR"
    ref = ref_bar[3]
    allowance = max(TICK / ref * 100, min(EDGE_SHARE * target_pct, CAP_PCT))
    limit = floor_tick(ref * (1 + allowance / 100))
    close_px = close_bar[3]
    out = {"ref": ref, "limit": limit, "close": close_px, "pre_complete": 420 in day2, "filled": close_px <= limit}
    open_bar, close2 = day2.get(570), day2.get(rc2 - 1)
    out["open"] = open_bar[0] if open_bar else None
    out["close2"] = close2[3] if close2 else None
    if not out["filled"]: return out
    fill = close_px
    sell = ceil_tick(fill * (1 + target_pct / 100))
    out["fill"], out["sell"] = fill, sell
    out["plain_open"] = (open_bar[0] / fill - 1) * 100 if open_bar else None

    def walk(start, end, fb_price, fb_min):
        for m in sorted(k for k in day2 if start <= k < end):
            if day2[m][1] >= sell + TICK:
                # A resting limit sell fills at the opening price when the regular session opens at or above it
                # (price improvement); anywhere else the limit price is used (conservative).
                if m == 570 and day2[m][0] >= sell:
                    return (day2[m][0] / fill - 1) * 100, "LIMIT"
                return (sell / fill - 1) * 100, "LIMIT"
        if fb_price is None: return None, "DATA?"
        return (fb_price / fill - 1) * 100, "FALLBACK"

    cutoff2 = rc2 - 10
    out["v1"] = walk(420, 570, out["open"], 570) if out["pre_complete"] else None          # 07:00-09:29 then 09:30 open
    out["v2"] = walk(420, cutoff2, out["close2"], rc2 - 1) if out["pre_complete"] else None   # 07:00-cutoff then final close
    out["v3"] = walk(570, cutoff2, out["close2"], rc2 - 1)                                  # regular hours only, then close
    return out


def stats(rets, dates):
    n = len(rets)
    if n == 0: return {"n": 0}
    m = sum(rets) / n
    byd = defaultdict(list)
    for r, d in zip(rets, dates): byd[d].append(r)
    ds = list(byd)
    rnd = random.Random(20261215)
    means = []
    for _ in range(BOOT):
        pick = [x for d in (rnd.choice(ds) for _ in ds) for x in byd[d]]
        means.append(sum(pick) / len(pick))
    means.sort()
    s = sorted(rets)
    return {"n": n, "days": len(ds), "mean_pct": round(m, 4), "ci95_by_day": [round(means[int(.025 * BOOT)], 4), round(means[int(.975 * BOOT)], 4)],
            "median_pct": round(statistics.median(rets), 4), "up_pct": round(100 * sum(1 for x in rets if x > 0) / n, 1),
            "p5_pct": round(s[int(.05 * (n - 1))], 4), "worst_pct": round(s[0], 4)}


def main(bars_path, pairs_path, shadow_path, out_path, trades_path, mode="fixed"):
    spec = importlib.util.spec_from_file_location("bw", os.path.join(os.path.dirname(os.path.abspath(__file__)), "boring_winner_walk_forward.py"))
    bw = importlib.util.module_from_spec(spec); spec.loader.exec_module(bw)
    bars = load_bars(bars_path)
    dates = sorted({d for (_, d) in bars})
    # sessions = dates on which most symbols have a regular-session close bar
    cnt = defaultdict(int)
    for (s, d), v in bars.items():
        if 570 in v and (rc_min(d) - 1) in v: cnt[d] += 1
    sessions = sorted(d for d, c in cnt.items() if c >= 5)
    nxt = {sessions[i]: sessions[i + 1] for i in range(len(sessions) - 1)}
    # weekday gaps that are not a known holiday would mean a missing session in the store
    gaps = [(a, b) for a, b in nxt.items() if (date.fromisoformat(b) - date.fromisoformat(a)).days > (3 if date.fromisoformat(a).weekday() == 4 else 1) and not (a, b) == ("2026-11-25", "2026-11-27")]

    # daily history for the Boring Winner rule: pairs.csv, extended by store-derived pairs after its last date
    hist = defaultdict(dict)   # symbol -> buy_date -> (next_date, buy_close, ret)
    for sym, rows in bw.load(pairs_path).items():
        for b, n, c, r in rows: hist[sym][b] = (n, c, r)
    store_syms = sorted({s for (s, _) in bars})
    for sym in store_syms:
        for d in sessions:
            if d not in nxt or (sym, d) not in bars or (sym, nxt[d]) not in bars: continue
            if d in hist[sym]: continue
            a, b2 = bars[(sym, d)], bars[(sym, nxt[d])]
            cl, op = a.get(rc_min(d) - 1), b2.get(570)
            if cl and op and (not hist[sym] or d > max(hist[sym])):
                hist[sym][d] = (nxt[d], cl[3], (op[0] / cl[3] - 1) * 100)

    def history_window(sym, d):
        seq = sorted(hist.get(sym, {}))
        if d not in hist.get(sym, {}): return None
        i = seq.index(d)
        if i < 20: return None
        win = [(b, *hist[sym][b]) for b in seq[i - 20:i + 1]]
        if any(win[k][1] != win[k + 1][0] for k in range(20)): return None
        return [w[3] for w in win[:20]], [w[2] for w in win[1:21]]

    def gate(sym, d):
        w = history_window(sym, d)
        return None if w is None else bw.rule(w[0], w[1])

    def median_on(sym, d):
        w = history_window(sym, d)
        return None if w is None else statistics.median(w[0])

    real = set()
    for line in open(shadow_path, encoding="utf-8"):
        if line.strip():
            e = json.loads(line)
            if e["status"] == "READY": real.add((e["symbol"].upper(), e["buySessionDate"]))

    result = {"first_date": FIRST_DATE, "universe_symbols": len(store_syms), "sessions": len(sessions), "missing_session_gaps": gaps,
              "params": {"target_mode": mode, "fixed_target_pct": TARGET_PCT, "edge_share": EDGE_SHARE, "cap_pct": CAP_PCT}}
    trades = []
    for ref_before in (30, 50, 15):   # 15:30 ET primary; 15:10 and 15:45 are sensitivity only, not for choosing a time
        skips = defaultdict(int); rows = []
        for (sym, d1), day1 in sorted(bars.items(), key=lambda kv: (kv[0][1], kv[0][0])):
            if d1 < FIRST_DATE or d1 not in nxt: continue
            d2 = nxt[d1]
            day2 = bars.get((sym, d2))
            if day2 is None: skips["NO_DAY2_BARS"] += 1; continue
            tgt = TARGET_PCT
            if mode == "median":
                tgt = median_on(sym, d1)
                if tgt is None: skips["NO_MEDIAN_HISTORY"] += 1; continue
                if tgt <= 0: skips["MEDIAN_NOT_POSITIVE"] += 1; continue
            r = simulate(day1, day2, d1, d2, ref_before, tgt)
            if isinstance(r, str): skips[r] += 1; continue
            r["target"] = tgt
            g = gate(sym, d1)
            r.update(sym=sym, d1=d1, d2=d2, bw=g, real=(sym, d1) in real)
            rows.append(r)
        groups = {"ALL": lambda r: True, "BW_PASS": lambda r: r["bw"] is True, "BW_NOT_PASS": lambda r: r["bw"] is False,
                  "BW_UNKNOWN": lambda r: r["bw"] is None, "REAL_READY": lambda r: r["real"],
                  "ALL_PREMARKET_COMPLETE": lambda r: r["pre_complete"]}
        block = {"candidates": len(rows), "skips": dict(skips), "groups": {}}
        for gname, f in groups.items():
            sel = [r for r in rows if f(r)]
            filled = [r for r in sel if r["filled"]]
            gb = {"candidates": len(sel), "loc_filled": len(filled), "loc_fill_rate_pct": round(100 * len(filled) / len(sel), 1) if sel else None,
                  }
            unf = [r for r in sel if not r["filled"] and r["open"]]
            if unf: gb["unfilled_mean_close_to_open_pct"] = round(sum((r["open"] / r["close"] - 1) * 100 for r in unf) / len(unf), 4)
            allc = [r for r in sel if r["open"]]
            gb["baseline_close_to_open_all_candidates"] = stats([(r["open"] / r["close"] - 1) * 100 for r in allc], [r["d1"] for r in allc])
            pl = [r for r in filled if r.get("plain_open") is not None]
            gb["v0_filled_sell_at_open"] = stats([r["plain_open"] for r in pl], [r["d1"] for r in pl])
            for key, label in (("v1", "v1_limit_premarket_then_open"), ("v2", "v2_limit_premarket_to_1550_then_close"), ("v3", "v3_limit_regular_hours_then_close")):
                use = [r for r in filled if r.get(key) and r[key][0] is not None]
                gb[label] = stats([r[key][0] for r in use], [r["d1"] for r in use])
                gb[label]["limit_fills"] = sum(1 for r in use if r[key][1] == "LIMIT")
            block["groups"][gname] = gb
        result["ref_%d_min_before_close" % ref_before] = block
        if ref_before == 30:
            monthly = defaultdict(list)
            for r in rows:
                if r["filled"] and r.get("v3") and r["v3"][0] is not None: monthly[r["d1"][:7]].append((r["v3"][0], r["d1"]))
            result["monthly_v3_primary"] = {m: stats([x for x, _ in v], [d for _, d in v]) for m, v in sorted(monthly.items())}
            for r in rows:
                trades.append([r["d1"], r["sym"], r["bw"], r["real"], r["ref"], r["limit"], r["close"], r["filled"], r["target"], r.get("sell"),
                               r["open"], r["close2"], r["v1"][0] if r.get("v1") else "", r["v2"][0] if r.get("v2") else "", r["v3"][0] if r.get("v3") else ""])
    with open(out_path, "w", encoding="utf-8") as f: json.dump(result, f, indent=1)
    with open(trades_path, "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f); w.writerow(["buy_date", "symbol", "bw_pass", "real_ready", "ref_1530", "loc_limit", "close_1559", "filled", "target_pct", "sell_limit", "next_open", "next_close", "ret_v1", "ret_v2", "ret_v3"]); w.writerows(trades)
    print(json.dumps(result, indent=1)[:200000])


if __name__ == "__main__":
    main(*sys.argv[1:7])
