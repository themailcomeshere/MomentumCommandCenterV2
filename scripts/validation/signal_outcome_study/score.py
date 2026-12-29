import json,statistics as st,collections
rows=[json.loads(l) for l in open('alerts.jsonl')]
def chg(r,label='60 min'):
    return next(h['changePct'] for h in r['outcome']['horizons'] if h['label']==label)
def firsts(feed):
    d={}
    for r in sorted((r for r in rows if r['feed']==feed),key=lambda r:r['t']):
        d.setdefault((r['session'],r['symbol']),r)
    return list(d.values())
def score(rs,label='60 min',rel=True):
    days=collections.defaultdict(list)
    for r in rs:
        c=chg(r,label)
        if c is not None: days[r['session']].append((c,None if r['spy60'] is None else c-r['spy60'],r['symbol']))
    med=[st.median(x[0] for x in v) for v in days.values()]
    mean=[st.mean(x[0] for x in v) for v in days.values()]
    rl=[st.median(x[1] for x in v if x[1] is not None) for v in days.values() if any(x[1] is not None for x in v)]
    n=sum(map(len,days.values()))
    a=[x[0] for v in days.values() for x in v]
    return 'n=%d days=%d typical=%+.2f pos=%d/%d mean=%+.2f vsSPY=%+.2f up=%.0f%%'%(n,len(days),st.median(med),sum(m>0 for m in med),len(med),st.mean(mean),st.median(rl) if rel and rl else float('nan'),100*sum(c>0 for c in a)/n)
for feed in ('sip','iex'):
    f=firsts(feed)
    print(feed,'firsts',len(f))
    for lb in ('5 min','15 min','30 min','60 min','To close'):
        print('  ',lb,score(f,lb,lb=='60 min'))
    for s in sorted({r['session'] for r in f}):
        v=[chg(r) for r in f if r['session']==s and chg(r) is not None]
        print('   ',s,len(v),'med %+.2f mean %+.2f'%(st.median(v),st.mean(v)))
    print('   all alerts',score([r for r in rows if r['feed']==feed]))
