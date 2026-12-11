import json,statistics,datetime as dt,collections,sys
S=sys.argv[1]
b=json.load(open(S+'/spy.json'))['bars']
k={x.lower():x for x in b[0]}
P=lambda s:dt.datetime.fromisoformat(s[:19])
days=collections.defaultdict(list)
for x in b:
    t=P(x[k['timestamp']])
    if dt.time(14,30)<=t.time()<dt.time(21,0): days[t.date().isoformat()].append((t,x))
state={}
for d,l in days.items():
    l.sort(key=lambda p:p[0]); pv=v=0; o=l[0][1][k['open']]; out=[]
    for t,x in l:
        tp=(x[k['high']]+x[k['low']]+x[k['close']])/3; pv+=tp*x[k['volume']]; v+=x[k['volume']]
        out.append((t+dt.timedelta(minutes=5),x[k['close']]>pv/v,(x[k['close']]/o-1)*100))
    state[d]=out
oc=json.load(open(S+'/oc.json'))['outcomes']
rows=[]
for a in oc:
    if a.get('kind') is not None: continue
    tc=next((h['changePct'] for h in a['horizons'] if h['label']=='To close'),None)
    if tc is None: continue
    t=P(a['alertedAtUtc']); s=[r for r in state.get(a['sessionDate'],[]) if r[0]<=t]
    if not s: rows.append((a['sessionDate'],None,None,tc)); continue
    rows.append((a['sessionDate'],s[-1][1],s[-1][2],tc))
def show(name,f):
    v=[r[3] for r in rows if f(r)]
    if v: print(f'{name:34} n={len(v):3} median {statistics.median(v):+.2f}% above {sum(1 for x in v if x>0)}')
show('all',lambda r:True)
show('SPY above VWAP',lambda r:r[1] is True)
show('SPY below VWAP',lambda r:r[1] is False)
show('no SPY bar yet',lambda r:r[1] is None)
for d in sorted({r[0] for r in rows}):
    show(d+' above',lambda r:r[0]==d and r[1] is True); show(d+' below',lambda r:r[0]==d and r[1] is False)
    l=state.get(d); print('   SPY open->close %+.2f%%'%l[-1][2] if l else '')
