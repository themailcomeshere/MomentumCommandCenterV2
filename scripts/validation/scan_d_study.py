"""
Replays Scan D (Market Movers Discovery) and one-filter-at-a-time variants over MCC's logged scan universe.

PURPOSE: Shows which price-based filters improved what happened after a symbol first qualified, separately for an
earlier and a later (held-out) block of sessions.
WHEN CALLED: By hand: python scripts/validation/scan_d_study.py <cache-dir>
DATA: universe per run from %LOCALAPPDATA%/MomentumCommandCenterV2/auto-momentum-scans.jsonl; prior closes from
completed delayed-SIP Daily bars; prices from IEX 1m bars. No bar is filled or substituted. The day-volume minimum
cannot be replayed (no point-in-time consolidated volume is logged for unflagged symbols). No fills or costs.
"""
import json, os, re, sys, time, statistics, collections, urllib.request, urllib.parse, datetime as dt

UTC = dt.timezone.utc
# All replayed sessions (from 2026-11-30, winter) are Eastern Standard Time.
EASTERN = dt.timezone(dt.timedelta(hours=-5))
CACHE = sys.argv[1]
DATA = os.path.join(os.environ["LOCALAPPDATA"], "MomentumCommandCenterV2")
NOT_STOCK = re.compile(r"(\.|^[A-Z]{4}[WRU]$)")


def keys():
    """PURPOSE: Alpaca key headers from the API's user secrets (never printed). WHEN CALLED: Once."""
    path = os.path.join(os.environ["APPDATA"], "Microsoft", "UserSecrets", "MomentumCommandCenterV2-API-Local", "secrets.json")
    with open(path, encoding="utf-8-sig") as f:
        sec = json.load(f)

    def find(*names):
        return next(v for k, v in sec.items() if any(k.lower().endswith(n) for n in names))

    return {"APCA-API-KEY-ID": find("apikeyid", "keyid", "apikey"), "APCA-API-SECRET-KEY": find("secretkey", "apisecret")}


HEADERS = keys()


def bars(symbols, timeframe, start, end, feed):
    """PURPOSE: Paged multi-symbol bars, throttled under the provider limit. WHEN CALLED: Per session download."""
    out = collections.defaultdict(list)
    for i in range(0, len(symbols), 100):
        token = None
        while True:
            q = {"symbols": ",".join(symbols[i:i + 100]), "timeframe": timeframe, "start": start, "end": end,
                 "feed": feed, "limit": 10000, "adjustment": "split", "sort": "asc"}
            if token:
                q["page_token"] = token
            url = "https://data.alpaca.markets/v2/stocks/bars?" + urllib.parse.urlencode(q)
            for attempt in range(6):
                try:
                    with urllib.request.urlopen(urllib.request.Request(url, headers=HEADERS), timeout=60) as r:
                        body = json.load(r)
                    break
                except urllib.error.HTTPError as e:
                    if e.code != 429 or attempt == 5:
                        raise
                    time.sleep(20)
            time.sleep(0.4)
            for s, b in (body.get("bars") or {}).items():
                out[s].extend(b)
            token = body.get("next_page_token")
            if not token:
                break
    return out


def universe_by_session():
    """PURPOSE: For each logged session, each symbol's first time in the scan universe. WHEN CALLED: Once."""
    sessions = collections.defaultdict(dict)
    with open(os.path.join(DATA, "auto-momentum-scans.jsonl"), encoding="utf-8") as f:
        for line in f:
            r = json.loads(line)
            if not r.get("regularSession") or r["sessionDate"] < "2026-11-30":
                continue
            seen = sessions[r["sessionDate"]]
            at = dt.datetime.fromisoformat(r["completedAtUtc"][:19]).replace(tzinfo=UTC)
            for s in r["universe"]:
                if re.fullmatch("[A-Z]{1,5}", s) and not NOT_STOCK.search(s):
                    seen.setdefault(s, at)
    return sessions


def load(date, symbols):
    """PURPOSE: One session's IEX 1m bars and prior closes, cached on disk. WHEN CALLED: Per session."""
    path = os.path.join(CACHE, f"scand-{date}.json")
    if os.path.exists(path):
        with open(path) as f:
            return json.load(f)
    day = dt.date.fromisoformat(date)
    opening = dt.datetime.combine(day, dt.time(9, 30), EASTERN).astimezone(UTC)
    closing = dt.datetime.combine(day, dt.time(15, 59), EASTERN).astimezone(UTC)
    daily = bars(symbols, "1Day", (day - dt.timedelta(days=10)).isoformat(),
                 (day - dt.timedelta(days=1)).isoformat() + "T23:00:00Z", "sip")
    prior = {s: b[-1]["c"] for s, b in daily.items() if b}
    # Every symbol with a prior close: a sub-$1 stock can still trade above $3 (ESYN 2026-12-14).
    wanted = [s for s in symbols if s in prior]
    minutes = bars(wanted, "1Min", opening.strftime("%Y-%m-%dT%H:%M:%SZ"), closing.strftime("%Y-%m-%dT%H:%M:%SZ"), "iex")
    result = {"prior": prior, "bars": {s: [[x["t"], x["o"], x["h"], x["l"], x["c"], x["v"], x.get("vw", x["c"])] for x in b]
                                       for s, b in minutes.items()}}
    with open(path, "w") as f:
        json.dump(result, f)
    return result


def features(date, rows, prior, first_seen):
    """PURPOSE: Per-minute features for one symbol and the outcomes from each minute. WHEN CALLED: Per symbol."""
    day = dt.date.fromisoformat(date)
    opening = dt.datetime.combine(day, dt.time(9, 30), EASTERN).astimezone(UTC)
    t = [int((dt.datetime.fromisoformat(r[0].replace("Z", "+00:00")) - opening).total_seconds() // 60) for r in rows]
    start = max(5, int((first_seen - opening).total_seconds() // 60))
    pv = v = 0.0
    day_open = rows[0][1]
    out, ranges, prev_close = [], [], None
    for i, r in enumerate(rows):
        _, o, h, l, c, vol, vw = r
        pv += vw * vol
        v += vol
        ranges.append(h - l if prev_close is None else max(h - l, abs(h - prev_close), abs(l - prev_close)))
        prev_close = c
        if t[i] < start or t[i] > 360 or i + 1 >= len(rows) or v <= 0:
            continue
        vwap = pv / v
        atr = statistics.fmean(ranges[-14:]) if len(ranges) >= 14 else None
        window = [j for j in range(max(0, i - 29), i + 1) if t[j] > t[i] - 30]
        out.append(dict(i=i, minute=t[i], price=c, pct=(c / prior - 1) * 100, from_open=(c / day_open - 1) * 100,
                        above_vwap=c > vwap, ext=None if not atr else (c - vwap) / atr,
                        coverage=len(window) / min(30, t[i] + 1), dollars=sum(rows[j][4] * rows[j][5] for j in window)))
    return t, out


def outcome(rows, t, i):
    """PURPOSE: What happened after entry at the next bar's open; exact minutes only. WHEN CALLED: Per first qualification."""
    entry = rows[i + 1][1]
    at = t[i + 1]
    by_minute = {m: rows[k] for k, m in enumerate(t)}
    change = lambda price: (price / entry - 1) * 100
    later = rows[i + 1:]
    return {"m30": change(by_minute[at + 30][4]) if at + 30 in by_minute else None,
            "m60": change(by_minute[at + 60][4]) if at + 60 in by_minute else None,
            "close": change(rows[-1][4]) if t[-1] >= 385 else None,
            "up": change(max(r[2] for r in later)), "down": change(min(r[3] for r in later))}


BASE = lambda f: 3 <= f["price"] <= 500 and f["pct"] >= 2.99
VARIANTS = [
    ("current Scan D", lambda f: True),
    ("% change >= 5", lambda f: f["pct"] >= 5),
    ("% change >= 10", lambda f: f["pct"] >= 10),
    ("% change <= 10", lambda f: f["pct"] <= 10),
    ("% change <= 15", lambda f: f["pct"] <= 15),
    ("% change <= 30", lambda f: f["pct"] <= 30),
    ("price >= 5", lambda f: f["price"] >= 5),
    ("price >= 10", lambda f: f["price"] >= 10),
    ("price >= 20", lambda f: f["price"] >= 20),
    ("above VWAP", lambda f: f["above_vwap"]),
    ("up from open", lambda f: f["from_open"] > 0),
    ("up >= 2% from open", lambda f: f["from_open"] >= 2),
    ("IEX bars >= 50% of last 30 min", lambda f: f["coverage"] >= 0.5),
    ("IEX bars >= 80% of last 30 min", lambda f: f["coverage"] >= 0.8),
    ("IEX dollars >= 250k in 30 min", lambda f: f["dollars"] >= 250_000),
    ("IEX dollars >= 1M in 30 min", lambda f: f["dollars"] >= 1_000_000),
    ("<= 2 ATR above VWAP", lambda f: f["ext"] is not None and f["ext"] <= 2),
    ("first 60 minutes only", lambda f: f["minute"] <= 60),
    ("after first 60 minutes", lambda f: f["minute"] > 60),
]


def combine(names):
    """PURPOSE: A rule requiring every named variant. WHEN CALLED: For the combinations listed on the command line."""
    chosen = [p for n, p in VARIANTS if n in names]
    assert len(chosen) == len(names), names
    return lambda f: all(p(f) for p in chosen)


def summarise(label, events, sessions):
    """PURPOSE: One result row over a block of sessions. WHEN CALLED: Per variant and block."""
    e = [x for d in sessions for x in events[d]]
    cell = lambda k: [x[k] for x in e if x[k] is not None]
    med = lambda k: statistics.median(cell(k)) if cell(k) else float("nan")
    close = cell("close")
    share = lambda test, values: 100 * sum(map(test, values)) / len(values) if values else float("nan")
    print(f"{label:34s} n/day {len(e) / len(sessions):5.1f}  +30m {med('m30'):+.2f}  +60m {med('m60'):+.2f}  "
          f"close {med('close'):+.2f}  up@close {share(lambda x: x > 0, close):3.0f}%  "
          f"ran+5% {share(lambda x: x >= 5, cell('up')):3.0f}%  fell-5% {share(lambda x: x <= -5, cell('down')):3.0f}%")


def main():
    """PURPOSE: Downloads what is missing, replays every variant and prints both blocks. WHEN CALLED: By hand."""
    universe = universe_by_session()
    dates = sorted(universe)
    extra = [a.split(" + ") for a in sys.argv[2:]]
    rules = VARIANTS + [(" + ".join(n), combine(n)) for n in extra]
    events = {name: collections.defaultdict(list) for name, _ in rules}
    for date in dates:
        data = load(date, sorted(universe[date]))
        print(date, "universe", len(universe[date]), "with minute bars", len(data["bars"]), file=sys.stderr)
        for symbol, rows in data["bars"].items():
            if symbol not in universe[date] or symbol not in data["prior"]:
                continue
            t, minutes = features(date, rows, data["prior"][symbol], universe[date][symbol])
            minutes = [f for f in minutes if BASE(f)]
            for name, rule in rules:
                first = next((f for f in minutes if rule(f)), None)
                if first:
                    events[name][date].append(outcome(rows, t, first["i"]))
    half = 6
    for title, block in (("EARLIER", dates[:half]), ("HELD OUT", dates[half:])):
        print(f"\n{title}: {block[0]} to {block[-1]} ({len(block)} sessions)")
        for name, _ in rules:
            summarise(name, events[name], block)


if __name__ == "__main__":
    main()
