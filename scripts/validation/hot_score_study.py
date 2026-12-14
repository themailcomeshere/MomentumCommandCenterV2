"""
Tests whether the logged Hot score (HOT-0.1) and its four inputs ordered what happened next.

PURPOSE: Compares each symbol's first logged score of a session with IEX prices 15, 30 and 60 minutes later and at
the close, by band, by input and with and without the CHASE tag.
WHEN CALLED: By hand: python scripts/validation/hot_score_study.py <cache-dir>  (same cache as scan_d_study.py).
DATA: flaggedHot and flaggedTags from auto-momentum-scans.jsonl; IEX 1m bars. Entry = open of the next minute's bar;
a missing exact minute is left missing. No filling, fills or costs.
"""
import collections, datetime as dt, json, os, statistics, sys
import scan_d_study as S

HORIZONS = (15, 30, 60, "close")
INPUTS = ("score", "rvol", "fromOpen", "percentChange", "dayVolume")


def first_scores():
    """PURPOSE: Each symbol's first logged, known Hot score per session. WHEN CALLED: Once."""
    first = {}
    with open(os.path.join(S.DATA, "auto-momentum-scans.jsonl"), encoding="utf-8") as f:
        for line in f:
            r = json.loads(line)
            if not r.get("regularSession"):
                continue
            tags = r.get("flaggedTags") or {}
            for symbol, hot in (r.get("flaggedHot") or {}).items():
                key = (r["sessionDate"], symbol)
                if hot.get("score") is None or key in first:
                    continue
                first[key] = dict(hot, at=r["completedAtUtc"][:19], chase="CHASE" in tags.get(symbol, "").split())
    return first


def forward(rows, date, at):
    """PURPOSE: % change from the next minute's open to each horizon; exact minutes only. WHEN CALLED: Per event."""
    opening = dt.datetime.combine(dt.date.fromisoformat(date), dt.time(9, 30), S.EASTERN)
    minute = lambda text: int((dt.datetime.fromisoformat(text.replace("Z", "+00:00")) - opening).total_seconds() // 60)
    by_minute = {minute(r[0]): r for r in rows}
    scored = minute(at + "+00:00")
    entry = by_minute.get(scored + 1)
    if entry is None:
        return None
    change = lambda price: (price / entry[1] - 1) * 100
    out = {h: change(by_minute[scored + 1 + h][4]) if scored + 1 + h in by_minute else None for h in HORIZONS[:3]}
    last = max(by_minute)
    out["close"] = change(by_minute[last][4]) if last >= 385 else None
    return out


def rank_correlation(pairs):
    """PURPOSE: Spearman correlation with average ranks for ties. WHEN CALLED: Per session, input and horizon."""
    def ranks(values):
        order = sorted(range(len(values)), key=values.__getitem__)
        out = [0.0] * len(values)
        i = 0
        while i < len(order):
            j = i
            while j + 1 < len(order) and values[order[j + 1]] == values[order[i]]:
                j += 1
            for k in range(i, j + 1):
                out[order[k]] = (i + j) / 2
            i = j + 1
        return out

    x, y = ranks([p[0] for p in pairs]), ranks([p[1] for p in pairs])
    mx, my = statistics.fmean(x), statistics.fmean(y)
    spread = (sum((a - mx) ** 2 for a in x) * sum((b - my) ** 2 for b in y)) ** 0.5
    return None if not spread else sum((a - mx) * (b - my) for a, b in zip(x, y)) / spread


def table(title, groups):
    """PURPOSE: Median and share above entry per group and horizon. WHEN CALLED: Per grouping."""
    print("\n" + title)
    for name, events in groups:
        cells = []
        for h in HORIZONS:
            v = [e["out"][h] for e in events if e["out"][h] is not None]
            if v:
                cells.append(f"{h}: {statistics.median(v):+.2f} ({100 * sum(x > 0 for x in v) / len(v):.0f}% up, n={len(v)})")
        spread = [e["out"][60] for e in events if e["out"][60] is not None]
        tails = f"  | 60m up>=5: {100 * sum(x >= 5 for x in spread) / len(spread):.0f}%, down>=5: {100 * sum(x <= -5 for x in spread) / len(spread):.0f}%" if spread else ""
        print(f"  {name:12s} " + "  ".join(cells) + tails)


def main():
    """PURPOSE: Builds the events and prints every comparison. WHEN CALLED: By hand."""
    universe = S.universe_by_session()
    data, events, skipped = {}, [], []
    for (date, symbol), hot in first_scores().items():
        if date not in universe:
            continue
        if date not in data:
            data[date] = S.load(date, sorted(universe[date]))
        rows = data[date]["bars"].get(symbol)
        out = forward(rows, date, hot["at"]) if rows else None
        if out is None:
            skipped.append({"score": hot["score"]})
            continue
        values = {c["key"]: c.get("value") for c in hot.get("components", [])}
        values.update({k: hot.get(k) for k in ("rvol", "fromOpen", "percentChange", "dayVolume") if hot.get(k) is not None})
        values["score"] = hot["score"]
        events.append(dict(date=date, symbol=symbol, chase=hot["chase"], out=out, **{k: values.get(k) for k in INPUTS}))
    dates = sorted({e["date"] for e in events})
    print(f"{len(events)} first scores with an entry bar, {len(skipped)} without; {len(dates)} sessions {dates[0]} to {dates[-1]}")
    band = lambda e: "HOT 70+" if e["score"] >= 70 else "WARM 40-69" if e["score"] >= 40 else "COOL <40"
    bands = ("HOT 70+", "WARM 40-69", "COOL <40")
    for title, keep in (("All", lambda e: True), ("Without CHASE", lambda e: not e["chase"]), ("CHASE only", lambda e: e["chase"])):
        table(title, [(b, [e for e in events if keep(e) and band(e) == b]) for b in bands])
    print("\nRank correlation inside each session (positive = higher value did better): mean, sessions positive")
    for name in INPUTS:
        cells = []
        for h in HORIZONS:
            per_day = []
            for d in dates:
                pairs = [(e[name], e["out"][h]) for e in events if e["date"] == d and e[name] is not None and e["out"][h] is not None]
                r = rank_correlation(pairs) if len(pairs) >= 10 else None
                if r is not None:
                    per_day.append(r)
            if per_day:
                cells.append(f"{h}: {statistics.fmean(per_day):+.3f} {sum(r > 0 for r in per_day)}/{len(per_day)}")
        print(f"  {name:14s} " + "  ".join(cells))
    print("\nSize of move (score vs absolute change), rank correlation inside each session: mean, sessions positive")
    for h in HORIZONS:
        per_day = []
        for d in dates:
            pairs = [(e["score"], abs(e["out"][h])) for e in events if e["date"] == d and e["out"][h] is not None]
            r = rank_correlation(pairs) if len(pairs) >= 10 else None
            if r is not None:
                per_day.append(r)
        print(f"  {h}: {statistics.fmean(per_day):+.3f}  {sum(r > 0 for r in per_day)}/{len(per_day)}")
    print("\nShare of first scores with no entry bar, by band")
    missing = collections.Counter(band(e) for e in skipped)
    for b in bands:
        total = missing[b] + sum(band(e) == b for e in events)
        print(f"  {b:12s} {100 * missing[b] / total:.0f}% of {total}")
    print("\nHOT minus COOL, median per session (sessions where HOT was better)")
    for h in HORIZONS:
        diffs = []
        for d in dates:
            side = {b: [e["out"][h] for e in events if e["date"] == d and band(e) == b and e["out"][h] is not None] for b in bands}
            if len(side["HOT 70+"]) >= 5 and len(side["COOL <40"]) >= 5:
                diffs.append(statistics.median(side["HOT 70+"]) - statistics.median(side["COOL <40"]))
        print(f"  {h}: {statistics.median(diffs):+.2f}  better in {sum(x > 0 for x in diffs)} of {len(diffs)}")


if __name__ == "__main__":
    main()
