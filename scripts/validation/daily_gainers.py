"""Daily gainers vs MCC (operator request 2027-01-02). Read-only on MCC's logs.

Usage: python -I scripts/validation/daily_gainers.py [YYYY-MM-DD]   (default: today, Eastern)
Completed SIP daily bars only (request end >= 16 minutes old), per the CLAUDE.md Daily exception.
Prints a Markdown section. Gainers: tradable non-OTC US stocks, previous close >= $2, dollar volume >= $10M,
ETF-like names excluded. Alert prices are MCC's logged IEX prices; "to close" is against the SIP daily close.
"""
import collections, json, os, re, sys, time, urllib.error, urllib.parse, urllib.request
from datetime import date, datetime, timedelta, timezone

AZ = timezone(timedelta(hours=-7))  # Arizona has no daylight time.

def eastern(moment):
    """US Eastern offset by rule (this Python has no tz database): second Sunday of March to first Sunday of November."""
    year = moment.year
    march, november = date(year, 3, 8), date(year, 11, 1)
    spring = march + timedelta(days=(6 - march.weekday()) % 7)
    autumn = november + timedelta(days=(6 - november.weekday()) % 7)
    return timezone(timedelta(hours=-4 if spring <= moment < autumn else -5))
now = datetime.now(timezone.utc)
day = sys.argv[1] if len(sys.argv) > 1 else now.astimezone(AZ).date().isoformat()
if datetime.fromisoformat(day).replace(hour=16, minute=16, tzinfo=eastern(date.fromisoformat(day))) > now:
    sys.exit(f'{day}: too early. Run at least 16 minutes after the close.')

secrets = json.load(open(os.path.join(os.environ['APPDATA'], 'Microsoft', 'UserSecrets',
                                      'MomentumCommandCenterV2-API-Local', 'secrets.json'), encoding='utf-8-sig'))
flat = {}
def walk(node, prefix=''):
    for k, v in node.items():
        if isinstance(v, dict): walk(v, prefix + k + ':')
        else: flat[(prefix + k).lower()] = v
walk(secrets)
key = next(v for k, v in flat.items() if 'alpaca' in k and re.search('keyid|apikey|key_id', k) and 'secret' not in k)
secret = next(v for k, v in flat.items() if 'alpaca' in k and 'secret' in k)

def get(url):
    for _ in range(5):
        try:
            request = urllib.request.Request(url, headers={'APCA-API-KEY-ID': key, 'APCA-API-SECRET-KEY': secret})
            with urllib.request.urlopen(request, timeout=90) as response: return json.load(response)
        except urllib.error.HTTPError as error:
            if error.code != 429: raise
            time.sleep(20)
    sys.exit('Alpaca kept rate limiting. Data not found in sources.')

assets = None
for host in ('paper-api', 'api'):
    try:
        assets = get(f'https://{host}.alpaca.markets/v2/assets?status=active&asset_class=us_equity'); break
    except urllib.error.HTTPError as error:
        print(f'({host} assets: HTTP {error.code})', file=sys.stderr)
if assets is None: sys.exit('No asset list. Data not found in sources.')
names = {a['symbol']: a['name'] for a in assets
         if a['tradable'] and a['exchange'] != 'OTC' and re.fullmatch(r'[A-Z]{1,5}(\.[A-Z])?', a['symbol'])}

bars, symbols = {}, sorted(names)
start = (date.fromisoformat(day) - timedelta(days=10)).isoformat()
end = min(datetime.fromisoformat(day + 'T23:00:00+00:00'), now - timedelta(minutes=17)).strftime('%Y-%m-%dT%H:%M:%SZ')
for i in range(0, len(symbols), 200):
    token = None
    while True:
        query = {'symbols': ','.join(symbols[i:i + 200]), 'timeframe': '1Day', 'start': start, 'end': end,
                 'feed': 'sip', 'adjustment': 'all', 'limit': 10000}
        if token: query['page_token'] = token
        page = get('https://data.alpaca.markets/v2/stocks/bars?' + urllib.parse.urlencode(query))
        for s, b in (page.get('bars') or {}).items(): bars.setdefault(s, []).extend(b)
        token = page.get('next_page_token')
        if not token: break

if 'SPY' not in bars or bars['SPY'][-1]['t'][:10] != day: sys.exit(f'{day}: no SPY daily bar (not a session?).')
previous = bars['SPY'][-2]['t'][:10]
rows = []
for s, b in bars.items():
    by_day = {x['t'][:10]: x for x in b}
    if previous not in by_day or day not in by_day: continue
    prior, today = by_day[previous]['c'], by_day[day]
    dollars = today['v'] * today['vw']
    if prior < 2 or dollars < 10e6 or re.search(r'ETF|ETN|2X|3X|Daily|ProShares|Direxion', names.get(s, '')): continue
    rows.append(((today['c'] / prior - 1) * 100, s, today['c'], dollars / 1e6))
rows.sort(reverse=True)
top = rows[:15]
wanted = {r[1] for r in top}
folder = os.path.join(os.environ['LOCALAPPDATA'], 'MomentumCommandCenterV2')

def log(name):
    path = os.path.join(folder, name)
    if not os.path.exists(path): return
    with open(path, encoding='utf-8-sig', errors='replace') as handle:
        for line in handle:
            if day not in line: continue
            try: yield json.loads(line)
            except ValueError: continue

def arizona(stamp):
    return datetime.fromisoformat(stamp[:19] + '+00:00').astimezone(AZ).strftime('%H:%M')

seen, runs = {}, 0
for r in log('auto-momentum-scans.jsonl'):
    if r.get('sessionDate') != day or not r.get('regularSession'): continue
    runs += 1
    for s in r.get('universe') or []:
        if s in wanted: seen.setdefault(s, arizona(r['completedAtUtc']))
alerts = collections.defaultdict(list)
for name, tag in (('ready-watch-log.jsonl', 'READY'), ('extension-withheld-log.jsonl', 'HELD BACK'),
                  ('hot-extended-log.jsonl', 'HOT')):
    for r in log(name):
        if r.get('sessionDate') == day and r.get('symbol') in wanted:
            alerts[(r['symbol'], tag)].append((arizona(r['alertedAtUtc']), r.get('lastClose')))

spy = {x['t'][:10]: x['c'] for x in bars['SPY']}
print(f'## {day}\n')
print(f'SPY {(spy[day] / spy[previous] - 1) * 100:+.2f}%. MCC regular-session scan runs logged: {runs}.'
      + (' **MCC logged no scan: it was not running, or not scanning.**' if runs == 0 else ''))
print('\n| Gainer | Day | Scanner first saw (AZ) | First alert of each kind (AZ, price, to close) |\n|---|---|---|---|')
for change, s, close, _ in top:
    parts = []
    for tag in ('READY', 'HELD BACK', 'HOT'):
        found = alerts.get((s, tag))
        if not found: continue
        at, price = found[0]
        parts.append(f'{tag} x{len(found)}: {at}' + (f' at {price}, {(close / price - 1) * 100:+.1f}%' if price else ''))
    print(f'| {s} | {change:+.1f}% | {seen.get(s, "not seen")} | {"; ".join(parts) or "none"} |')
print(f'\nScanner saw {sum(1 for r in top if r[1] in seen)} of {len(top)}; '
      f'EXECUTION READY on {sum(1 for r in top if (r[1], "READY") in alerts)}.\n')
