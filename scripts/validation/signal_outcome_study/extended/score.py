import json,glob,random,statistics as st,collections,datetime as dt
rows=[json.loads(l) for f in sorted(glob.glob('alerts-*.jsonl')) for l in open(f)]
ORIG={'2026-12-'+d for d in '08 09 11 14 16 17 22 23 24'.split()}
def chg(r,label='60 min'): return next(h['changePct'] for h in r['outcome']['horizons'] if h['label']==label)
def firsts(rs):
    d={}
    for r in sorted(rs,key=lambda r:r['t']): d.setdefault((r['session'],r['symbol']),r)
    return list(d.values())
def s(rs,label='60 min'):
    days=collections.defaultdict(list)
    for r in rs:
        c=chg(r,label)
        if c is not None: days[r['session']].append((c,None if r['spy60'] is None else c-r['spy60']))
    if not days: return None
    med=[st.median(x[0] for x in v) for v in days.values()]
    rel=[st.median(x[1] for x in v if x[1] is not None) for v in days.values() if any(x[1] is not None for x in v)]
    a=[x[0] for v in days.values() for x in v]
    return dict(n=len(a),days=len(med),typ=st.median(med),pos=sum(m>0 for m in med),mean=st.mean(st.mean(x[0] for x in v) for v in days.values()),spy=st.median(rel) if rel else float('nan'),up=100*sum(c>0 for c in a)/len(a))
def f(d): return 'n=0' if not d else 'n=%d days=%d typical=%+.2f pos=%d/%d mean=%+.2f vsSPY=%+.2f up=%.0f%%'%(d['n'],d['days'],d['typ'],d['pos'],d['days'],d['mean'],d['spy'],d['up'])
F=firsts(rows); new=[r for r in F if r['session'] not in ORIG]; orig=[r for r in F if r['session'] in ORIG]
ses=sorted({r['session'] for r in new}); older=set(ses[:len(ses)//2])
print('new sessions',len(ses),ses[0],ses[-1],'older ends',max(older))
for lb in ('5 min','15 min','30 min','60 min','To close'): print(' new',lb,f(s(new,lb)))
print(' older',f(s([r for r in new if r['session'] in older])))
print(' newer',f(s([r for r in new if r['session'] not in older])))
print(' all alerts new',f(s([r for r in rows if r['session'] not in ORIG])))
print('original nine rebuilt',f(s(orig)))
random.seed(1)
d=collections.defaultdict(list)
for r in new:
    if chg(r) is not None: d[r['session']].append(chg(r))
days=list(d.values()); out=[]
for _ in range(20000):
    pick=[random.choice(days) for _ in days]
    out.append(st.median(st.median([random.choice(v) for _ in v]) for v in pick))
out.sort(); print('typical 90%% range %+.2f to %+.2f, share >=0.20 %.1f%%'%(out[1000],out[19000],100*sum(x>=.2 for x in out)/len(out)))
def mins(r): t=dt.datetime.fromisoformat(r['t'].replace('Z','+00:00')); return (t.hour-14)*60+t.minute-30
C={'up>=20%':lambda r:r['priorClose'] and (r['reference']/r['priorClose']-1)*100>=20,
   'price<5':lambda r:r['reference']<5,
   'first45':lambda r:mins(r)<45}
for name,fn in C.items():
    print('##',name)
    for part,rs in (('all',new),('older',[r for r in new if r['session'] in older]),('newer',[r for r in new if r['session'] not in older])):
        sk=[r for r in rs if fn(r)]; keep=[r for r in rs if not fn(r)]
        print('  %-6s skipped %s\n         kept    %s\n         base    %s'%(part,f(s(sk)),f(s(keep)),f(s(rs))))
print('missing priorClose',sum(not r['priorClose'] for r in new))
print('per day')
for x in ses: print(' ',x,f(s([r for r in new if r['session']==x])))
