"""Quoted-spread cost study for the Stage 0 shadow-log symbols (delayed SIP historical quotes). Research only.

Operator decision 2026-12-15 ("Yes, allow it"): MarketData SIP historical QUOTES, request end >= 16 minutes old, for a
spread/cost study of the Automated Overnight shadow log. Nothing here is a quote for a decision, READY, or a trade
instruction. Credentials are read from the local user-secrets file at run time and are never printed or written.
Per-symbol-day output goes outside the repo (Alpaca data is not committed); only aggregates go into docs.

Per (symbol, buy day, sell day) it measures:
  close spread %  = median of (ask - bid) / mid over the last 50 valid quotes before 16:00 ET on the buy day
  open spread %   = median of (ask - bid) / mid over valid quotes in 09:30:00-09:31:00 ET on the sell day (first 400)
  round-trip cost = close spread / 2 + open spread / 2 (buy at the ask, sell at the bid; no fees, no impact)
A valid quote has bid > 0, ask > bid. Anything missing stays missing (no imputation, no nearest-quote substitution).

Usage: python -I quote_spread_study.py <shadow-log.json> <out.csv> <summary.json>
"""
import csv, json, os, statistics, sys, time, urllib.parse, urllib.request
from datetime import datetime, timedelta, timezone

# No tz database on this machine: ET is a fixed UTC-5 and every date is checked to be inside US standard time.
ET = timezone(timedelta(hours=-5))
STANDARD_FROM, STANDARD_TO = "2026-11-02", "2027-03-13"


def creds():
    p = os.path.join(os.environ["APPDATA"], "Microsoft", "UserSecrets", "MomentumCommandCenterV2-API-Local", "secrets.json")
    s = json.load(open(p, encoding="utf-8-sig"))
    return s["MarketData:Alpaca:ApiKey"], s["MarketData:Alpaca:ApiSecret"]


def utc(date, hh, mm, ss=0):
    if not (STANDARD_FROM <= date <= STANDARD_TO):
        raise ValueError(f"{date} is outside US standard time; ET offset would be wrong")
    y, m, d = map(int, date.split("-"))
    return datetime(y, m, d, hh, mm, ss, tzinfo=ET).astimezone(timezone.utc)


def fetch(sym, start, end, sort, limit, key, sec, cutoff):
    end = min(end, cutoff)
    if end <= start:
        return None, "request end is inside the 16-minute delay"
    q = {"symbols": sym, "start": start.strftime("%Y-%m-%dT%H:%M:%SZ"), "end": end.strftime("%Y-%m-%dT%H:%M:%SZ"),
         "feed": "sip", "limit": limit, "sort": sort}
    req = urllib.request.Request("https://data.alpaca.markets/v2/stocks/quotes?" + urllib.parse.urlencode(q),
                                 headers={"APCA-API-KEY-ID": key, "APCA-API-SECRET-KEY": sec})
    try:
        return (json.load(urllib.request.urlopen(req, timeout=30)).get("quotes") or {}).get(sym) or [], None
    except Exception as e:   # status only, never headers
        return None, f"{type(e).__name__} {getattr(e, 'code', '')}"


def spreads(quotes):
    out, bad = [], 0
    for q in quotes:
        b, a = q.get("bp") or 0, q.get("ap") or 0
        if b > 0 and a > b:
            out.append((a - b) / ((a + b) / 2) * 100)
        else:
            bad += 1
    return out, bad


def main(shadow, out, summary):
    rows = json.load(open(shadow, encoding="utf-8"))["rows"]
    pairs = sorted({(r["symbol"], r["buySessionDate"], r["sellSessionDate"], bool(r["signalled"])) for r in rows})
    key, sec = creds()
    cutoff = datetime.now(timezone.utc) - timedelta(minutes=16)
    res, errs = [], []
    for sym, bd, sd, sig in pairs:
        cq, e1 = fetch(sym, utc(bd, 15, 59), utc(bd, 16, 0), "desc", 50, key, sec, cutoff)
        oq, e2 = fetch(sym, utc(sd, 9, 30), utc(sd, 9, 31), "asc", 400, key, sec, cutoff)
        cs, cb = spreads(cq or [])
        os_, ob = spreads(oq or [])
        if e1 or e2:
            errs.append(f"{sym} {bd}: {e1 or ''} {e2 or ''}".strip())
        res.append({"symbol": sym, "buy": bd, "sell": sd, "signalled": sig,
                    "close_n": len(cs), "close_spread_pct": round(statistics.median(cs), 4) if cs else None,
                    "open_n": len(os_), "open_spread_pct": round(statistics.median(os_), 4) if os_ else None})
        time.sleep(0.3)
    for r in res:
        r["round_trip_cost_pct"] = round(r["close_spread_pct"] / 2 + r["open_spread_pct"] / 2, 4) \
            if r["close_spread_pct"] is not None and r["open_spread_pct"] is not None else None
    with open(out, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=list(res[0].keys())); w.writeheader(); w.writerows(res)

    def agg(sel):
        v = sorted(r["round_trip_cost_pct"] for r in sel if r["round_trip_cost_pct"] is not None)
        if not v:
            return {"symbolDays": len(sel), "measured": 0}
        return {"symbolDays": len(sel), "measured": len(v), "medianPct": round(statistics.median(v), 4),
                "meanPct": round(statistics.mean(v), 4), "p90Pct": round(v[int(0.9 * (len(v) - 1))], 4), "maxPct": v[-1]}
    s = {"quotesFeed": "sip (delayed >= 16 min, historical)", "all": agg(res), "signalled": agg([r for r in res if r["signalled"]]),
         "notSignalled": agg([r for r in res if not r["signalled"]]), "errors": errs}
    json.dump(s, open(summary, "w", encoding="utf-8"), indent=1)
    print(json.dumps(s, indent=1))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], sys.argv[3])
