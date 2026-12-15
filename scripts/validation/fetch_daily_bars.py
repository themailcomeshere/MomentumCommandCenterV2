"""Fetch completed Daily bars (delayed SIP, end >= 16 minutes old) for the Daily research replay. Research only.

Operator decision 2026-12-15 ("Fetch Daily highs"): allowed under the existing Daily exception (completed Daily bars on
delayed SIP). Credentials are read from the local user-secrets file at run time and are never printed or written.
Output goes outside the repo (Alpaca data is not committed).

Usage: python -I fetch_daily_bars.py <pairs.csv> <out.csv> <start YYYY-MM-DD> <end YYYY-MM-DD> [extra symbols...]
"""
import csv, json, os, sys, time, urllib.parse, urllib.request
from datetime import datetime, timedelta, timezone


def creds():
    p = os.path.join(os.environ["APPDATA"], "Microsoft", "UserSecrets", "MomentumCommandCenterV2-API-Local", "secrets.json")
    s = json.load(open(p, encoding="utf-8-sig"))
    return s["MarketData:Alpaca:ApiKey"], s["MarketData:Alpaca:ApiSecret"]


def main(pairs, out, start, end, extra):
    syms = sorted({r["Symbol"] for r in csv.DictReader(open(pairs, encoding="utf-8-sig"))} | set(extra))
    key, sec = creds()
    cutoff = (datetime.now(timezone.utc) - timedelta(minutes=16)).strftime("%Y-%m-%dT%H:%M:%SZ")
    rows, errs = [], []
    for s in syms:
        token = None
        while True:
            q = {"timeframe": "1Day", "start": start, "end": min(end + "T23:59:59Z", cutoff), "limit": 1000, "feed": "sip", "adjustment": "raw"}
            if token: q["page_token"] = token
            req = urllib.request.Request(f"https://data.alpaca.markets/v2/stocks/{s}/bars?" + urllib.parse.urlencode(q),
                                         headers={"APCA-API-KEY-ID": key, "APCA-API-SECRET-KEY": sec})
            try:
                d = json.load(urllib.request.urlopen(req, timeout=30))
            except Exception as e:   # report status only, never headers
                errs.append(f"{s}: {type(e).__name__} {getattr(e, 'code', '')}"); break
            for b in d.get("bars") or []:
                rows.append((s, b["t"][:10], b["o"], b["h"], b["l"], b["c"], b["v"]))
            token = d.get("next_page_token")
            if not token: break
        time.sleep(0.35)
    with open(out, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f); w.writerow(["Symbol", "Date", "Open", "High", "Low", "Close", "Volume"]); w.writerows(rows)
    print(len(syms), "symbols", len(rows), "bars", "errors:", errs or "none")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4], sys.argv[5:])
