"""Gap-and-hold entry test (docs/Research/Gap-And-Hold-Test-Plan-20261231.md). Offline, delayed SIP, read only.
Usage: python -I gap_hold_test.py <work folder>
"""
import json, os, re, sys, time, random, statistics as st, collections
import urllib.request, urllib.parse, urllib.error
from datetime import date, datetime, timedelta, timezone

FIRST, LAST, SKIP = '2026-11-02', '2026-12-30', {'2026-11-27', '2026-12-24'}
work = sys.argv[1]
os.makedirs(work, exist_ok=True)
secrets = json.load(open(os.path.join(os.environ['APPDATA'], 'Microsoft', 'UserSecrets',
                    'MomentumCommandCenterV2-API-Local', 'secrets.json'), encoding='utf-8-sig'))
flat = {}
def walk(d, p=''):
    for k, v in d.items():
        walk(v, p + k + ':') if isinstance(v, dict) else flat.__setitem__((p + k).lower(), v)
walk(secrets)
KEY = next(v for k, v in flat.items() if 'alpaca' in k and re.search('keyid|apikey|key_id', k) and 'secret' not in k)
SECRET = next(v for k, v in flat.items() if 'alpaca' in k and 'secret' in k)

def get(url):
    for attempt in range(8):
        try:
            req = urllib.request.Request(url, headers={'APCA-API-KEY-ID': KEY, 'APCA-API-SECRET-KEY': SECRET})
            return json.load(urllib.request.urlopen(req, timeout=120))
        except urllib.error.HTTPError as e:
            if e.code not in (429, 500, 502, 503, 504):
                raise
        except (urllib.error.URLError, TimeoutError, ConnectionError):
            pass
        time.sleep(15)
    raise RuntimeError('gave up: ' + url[:120])

def bars(symbols, timeframe, start, end, adjustment):
    out, token = collections.defaultdict(list), None
    while True:
        q = dict(symbols=','.join(symbols), timeframe=timeframe, start=start, end=end, feed='sip',
                 adjustment=adjustment, limit=10000)
        if token:
            q['page_token'] = token
        d = get('https://data.alpaca.markets/v2/stocks/bars?' + urllib.parse.urlencode(q))
        for k, v in (d.get('bars') or {}).items():
            out[k].extend(v)
        token = d.get('next_page_token')
        if not token:
            return out

def daily():
    path = os.path.join(work, 'daily.json')
    if os.path.exists(path):
        return json.load(open(path))
    assets = get('https://paper-api.alpaca.markets/v2/assets?asset_class=us_equity')
    fund = re.compile(r'ETF|ETN|2X|3X|Daily|ProShares|Direxion|Index Fund|Fund LP|Trust')
    names = sorted(a['symbol'] for a in assets if a['exchange'] != 'OTC' and re.fullmatch(r'[A-Z]{1,5}(\.[A-Z])?', a['symbol'])
                   and not fund.search(a['name']))
    out = {}
    for i in range(0, len(names), 200):
        for k, v in bars(names[i:i + 200], '1Day', '2026-10-28', LAST + 'T23:00:00Z', 'split').items():
            out[k] = {b['t'][:10]: [b['o'], b['c'], b['v'] * b['vw']] for b in v}
    json.dump(out, open(path, 'w'))
    return out

def sells(b):
    """The Thinkorswim 1M study's SELL condition per completed bar (same formulas as the 12-30 exit test)."""
    e9 = e20 = e12 = e26 = signal = gain = move = pv = vol = 0.0
    day, out = None, []
    for i, x in enumerate(b):
        c = x['c']
        if i == 0:
            e9 = e20 = e12 = e26 = c
        else:
            e9 += (c - e9) * 2 / 10; e20 += (c - e20) * 2 / 21; e12 += (c - e12) * 2 / 13; e26 += (c - e26) * 2 / 27
        macd = e12 - e26
        signal = macd if i == 0 else signal + (macd - signal) * 2 / 10
        if i > 0:
            d = c - b[i - 1]['c']; n = min(i, 14)
            gain += (d - gain) / n; move += (abs(d) - move) / n
        rsi = 50 * (gain / move + 1) if i >= 14 and move > 0 else None
        et = x['at'] - timedelta(hours=5)  # every session in range is Eastern standard time
        if et.date() != day:
            day, pv, vol = et.date(), 0.0, 0.0
        if (9, 30) <= (et.hour, et.minute) < (16, 0):
            pv += (x['h'] + x['l'] + c) / 3 * x['v']; vol += x['v']
        vwap = pv / vol if vol > 0 else c
        out.append(rsi is not None and c < vwap and c < e9 < e20 and rsi < 45 and macd < signal)
    return out

def at(day, hh, mm):
    return datetime.fromisoformat(day).replace(hour=hh, minute=mm, tzinfo=timezone.utc) + timedelta(hours=5)

def session(day, prior, D):
    path = os.path.join(work, 'trades-%s.json' % day)
    if os.path.exists(path):
        return json.load(open(path))
    picks = sorted(s for s, m in D.items() if day in m and prior in m and m[prior][1] >= 2 and m[prior][2] >= 10e6
                   and m[day][0] / m[prior][1] >= 1.05)
    start = (date.fromisoformat(day) - timedelta(days=4)).isoformat()
    trades, rows = [], {}
    for i in range(0, len(picks) + 1, 20):
        chunk = picks[i:i + 20] + (['SPY'] if i == 0 else [])
        if chunk:
            rows.update(bars(chunk, '1Min', start, day + 'T21:00:00Z', 'raw'))
    for v in rows.values():
        for b in v:
            b['at'] = datetime.fromisoformat(b['t'].replace('Z', '+00:00'))
    spy = {b['at']: b['o'] for b in rows['SPY']}
    eod = at(day, 15, 55)
    for s in picks:
        b = rows.get(s, [])
        idx = {x['at']: i for i, x in enumerate(b)}
        opening = [x['h'] for x in b if at(day, 9, 30) <= x['at'] < at(day, 9, 45)]
        if not opening:
            continue
        top = max(opening)
        signal = next((x for x in b if at(day, 9, 45) <= x['at'] < at(day, 15, 30) and x['c'] > top), None)
        if signal is None:
            continue
        entry = signal['at'] + timedelta(minutes=1)
        if entry not in idx:
            trades.append(dict(symbol=s, unscored='no entry bar'))
            continue
        flags = sells(b)
        exit_sell = next((b[i]['at'] + timedelta(minutes=1) for i in range(idx[entry], len(b))
                          if b[i]['at'] < eod - timedelta(minutes=1) and flags[i]), eod)
        row = dict(symbol=s, gap=D[s][day][0] / D[s][prior][1] * 100 - 100, entry=entry.isoformat())
        buy = b[idx[entry]]['o']
        for key, when in (('sell', exit_sell), ('hold', eod)):
            if when in idx and entry in spy and when in spy:
                row[key] = (b[idx[when]]['o'] / buy - 1) * 100
                row[key + '_spy'] = (spy[when] / spy[entry] - 1) * 100
                row[key + '_min'] = (when - entry).total_seconds() / 60
        trades.append(row)
    out = dict(day=day, picks=len(picks), trades=trades)
    json.dump(out, open(path, 'w'))
    print(day, 'gappers', len(picks), 'trades', len(trades), flush=True)
    return out

def report(label, days, key):
    groups = [[t for t in d['trades'] if key in t] for d in days]
    groups = [g for g in groups if g]
    every = [t for g in groups for t in g]
    med = [st.median(t[key] for t in g) for g in groups]
    rel = [st.median(t[key] - t[key + '_spy'] for t in g) for g in groups]
    random.seed(1)
    boot = sorted(st.median(st.median(t[key] for t in random.choices(g, k=len(g))) for g in random.choices(groups, k=len(groups)))
                  for _ in range(3000))
    print('%-22s trades=%d days=%d typical=%+.2f positive=%d(%.0f%%) mean=%+.2f vsSPY=%+.2f winners=%.0f%% held=%.0fmin worst=%+.1f range90=%+.2f..%+.2f'
          % (label, len(every), len(groups), st.median(med), sum(m > 0 for m in med), 100 * sum(m > 0 for m in med) / len(med),
             st.mean(st.mean(t[key] for t in g) for g in groups), st.median(rel), 100 * sum(t[key] > 0 for t in every) / len(every),
             st.median(t[key + '_min'] for t in every), min(t[key] for t in every), boot[150], boot[2850]))

D = daily()
calendar = sorted(D['AAPL'])
results = [session(day, calendar[i - 1], D) for i, day in enumerate(calendar) if FIRST <= day <= LAST and day not in SKIP]
half = len(results) // 2
for key in ('sell', 'hold'):
    report(key + ' all', results, key)
    report(key + ' older half', results[:half], key)
    report(key + ' newer half', results[half:], key)
print('unscored', sum('unscored' in t for d in results for t in d['trades']))
