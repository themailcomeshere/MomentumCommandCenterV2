"""VXX intraday +1% target / stop test on Alpaca IEX 1m bars (research only).
Reads the app's Alpaca keys from .NET user secrets or the environment; never prints them.
Writes nothing into MCC's stores."""
import json, os, sys, time, datetime as dt, urllib.request, urllib.parse

out = sys.argv[1]
cache = os.path.join(out, "vxx_iex_1m.json")

def creds():
    k, s = os.environ.get("ALPACA_API_KEY"), os.environ.get("ALPACA_API_SECRET")
    p = os.path.join(os.environ["APPDATA"], "Microsoft", "UserSecrets", "MomentumCommandCenterV2-API-Local", "secrets.json")
    if os.path.exists(p):
        j = json.load(open(p, encoding="utf-8-sig"))
        a = (j.get("MarketData") or {}).get("Alpaca") or {}
        k = j.get("MarketData:Alpaca:ApiKey") or a.get("ApiKey") or k
        s = j.get("MarketData:Alpaca:ApiSecret") or a.get("ApiSecret") or s
    if not (k and s):
        sys.exit("No Alpaca credentials found.")
    return k, s

def fetch():
    k, s = creds()
    bars, token = [], None
    while True:
        q = dict(timeframe="1Min", start="2024-12-01T00:00:00Z", end="2026-12-12T00:00:00Z",
                 limit=10000, feed="iex", adjustment="split", sort="asc")
        if token: q["page_token"] = token
        req = urllib.request.Request("https://data.alpaca.markets/v2/stocks/VXX/bars?" + urllib.parse.urlencode(q),
                                     headers={"APCA-API-KEY-ID": k, "APCA-API-SECRET-KEY": s})
        j = json.load(urllib.request.urlopen(req, timeout=60))
        bars += j.get("bars") or []
        token = j.get("next_page_token")
        if not token: return bars
        time.sleep(1)

def eastern(ts):
    u = dt.datetime.strptime(ts[:19], "%Y-%m-%dT%H:%M:%S")
    def nth_sunday(y, m, n):
        d = dt.date(y, m, 1)
        return d + dt.timedelta(days=(6 - d.weekday()) % 7 + 7 * (n - 1))
    dst = nth_sunday(u.year, 3, 2) <= u.date() < nth_sunday(u.year, 11, 1)
    return u - dt.timedelta(hours=4 if dst else 5)

if os.path.exists(cache):
    bars = json.load(open(cache))
else:
    bars = fetch()
    json.dump(bars, open(cache, "w"))

days = {}
for b in bars:
    e = eastern(b["t"])
    m = e.hour * 60 + e.minute
    if 570 <= m < 960:
        days.setdefault(e.date().isoformat(), []).append((m, b["o"], b["h"], b["l"], b["c"]))

usable = {d: v for d, v in sorted(days.items()) if v[0][0] == 570 and v[-1][0] >= 955}
counts = [len(v) for v in usable.values()]
print(f"bars={len(bars)} sessions_seen={len(days)} usable={len(usable)} "
      f"skipped={len(days)-len(usable)} median_minutes={sorted(counts)[len(counts)//2]} of 390")

def trade(v, target, stop):
    """Returns (return %, outcome). Stop counted first when one bar holds both."""
    entry = v[0][1]
    tp = entry * (1 + target / 100)
    sl = entry * (1 - stop / 100) if stop else None
    for m, o, h, l, c in v:
        if sl is not None and l <= sl:
            return ((min(o, sl) / entry - 1) * 100, "stop")
        if h >= tp:
            return ((max(o, tp) / entry - 1) * 100, "target")
    return ((v[-1][4] / entry - 1) * 100, "close")

def summary(ds, target, stop, cost):
    res = [trade(usable[d], target, stop) for d in ds]
    r = [x - cost for x, _ in res]
    n = len(r)
    eq = 1.0
    for x in r: eq *= 1 + x / 100
    mean = sum(r) / n
    sd = (sum((x - mean) ** 2 for x in r) / (n - 1)) ** 0.5
    share = lambda k: 100 * sum(1 for _, o in res if o == k) / n
    return (f"n={n} target={share('target'):.1f}% stop={share('stop'):.1f}% close={share('close'):.1f}% "
            f"win={100*sum(1 for x in r if x > 0)/n:.1f}% mean={mean:+.3f}% t={mean/(sd/n**0.5):+.2f} "
            f"compounded={(eq-1)*100:+.1f}%")

keys = list(usable)
half = len(keys) // 2
parts = {"first_half": keys[:half], "held_out": keys[half:]}
for name, ds in parts.items():
    print(f"--- {name} {ds[0]}..{ds[-1]}")
    hit = 100 * sum(1 for d in ds if max(x[2] for x in usable[d]) >= usable[d][0][1] * 1.01) / len(ds)
    print(f"touched +1% at any time: {hit:.1f}%")
    for cost in (0.0, 0.05):
        for stop in (0.5, 1.0, 2.0, None):
            print(f"cost={cost:.2f} stop={stop if stop else 'none'}: {summary(ds, 1.0, stop, cost)}")
