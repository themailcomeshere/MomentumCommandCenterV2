import json,statistics as st,collections,random,datetime as dt
exec(open('score.py').read().split("for feed in ('sip','iex'):")[0])
F={(r['feed'],r['session'],r['symbol'],r['t']):r for r in map(json.loads,open('features.jsonl'))}
cache={}
def bars(feed,tf,s):
    k=(feed,tf,s)
    if k not in cache:
        d=collections.defaultdict(list)
        for l in open(f'bars-{feed}-{tf}-{s}.jsonl'):
            p=l.rstrip().split('|'); d[p[0]].append((p[1],float(p[2]),float(p[3]),float(p[4]),float(p[5]),float(p[6])))
        for v in d.values(): v.sort()
        cache[k]=d
    return cache[k]
def z(t): return t[:19]+'Z'
def feats(r):
    s,sym,feed=r['session'],r['symbol'],r['feed']; f=F[(feed,s,sym,r['t'])]
    one=bars(feed,'1m',s)[sym]; openz=s+'T14:30:00Z'; upto=z(r['bar'])
    day=[b for b in one if openz<=b[0]<=upto]; prior=[b for b in bars(feed,'5m',s)[sym] if b[0]<s+'T00' and b[0][11:16]<'21:00' and b[0][11:16]>='14:30']
    vol=sum(b[5] for b in day); vwap=sum((b[2]+b[3]+b[4])/3*b[5] for b in day)/vol if vol else None
    tr=[]; 
    for a,b in zip(one,one[1:]):
        if b[0]>upto: break
        tr.append(max(b[2]-b[3],abs(b[2]-a[4]),abs(b[3]-a[4])))
    atr=None
    if len(tr)>=14:
        atr=sum(tr[:14])/14
        for x in tr[14:]: atr=(atr*13+x)/14
    c=day[-1][4]; pc=prior[-1][4] if prior else None
    r['ext']=(c-vwap)/atr if atr and vwap else None
    r['move']=(c/pc-1)*100 if pc else None
    r['mins']=(int(upto[11:13])-14)*60+int(upto[14:16])-30
    r['dvol']=vol*c
    r['price']=c
    r['trigger']=f['replay']['executionWindow']['trigger']
    r['age']=f['replay']['executionWindow']['age']
    r['cover']=f['replay']['oneMinuteCoverageLast15']['present']
    e=f['entryNextClose']; h=next(h for h in r['outcome']['horizons'] if h['label']=='60 min')
    r['late']=None if e is None or h['close'] is None else (h['close']/e-1)*100
    return r
S=[feats(r) for r in firsts('sip')]
I=[feats(r) for r in firsts('iex')]
train={'2026-12-08','2026-12-09','2026-12-11','2026-12-14','2026-12-16'}
def q(rs):
    days=collections.defaultdict(list)
    for r in rs:
        c=chg(r)
        if c is not None: days[r['session']].append(c)
    if not days: return 'n=0'
    a=[c for v in days.values() for c in v]
    return 'n=%3d typ=%+.2f avg=%+.2f up=%2.0f%%'%(len(a),st.median(st.median(v) for v in days.values()),st.mean(st.mean(v) for v in days.values()),100*sum(c>0 for c in a)/len(a))
def split(name,fn):
    groups=collections.defaultdict(list)
    for r in S:
        k=fn(r)
        if k is not None: groups[k].append(r)
    print('##',name)
    for k in sorted(groups,key=str):
        g=groups[k]; print('  %-12s all %s | first5 %s | last4 %s'%(k,q(g),q([r for r in g if r['session'] in train]),q([r for r in g if r['session'] not in train])))
def b(x,cuts,labels):
    if x is None: return None
    for c,l in zip(cuts,labels):
        if x<c: return l
    return labels[-1]
split('time (min after open)',lambda r:b(r['mins'],[45,120,240],['1 <45','2 45-120','3 120-240','4 240+']))
split('extension ATR (approx)',lambda r:b(r['ext'],[0,1,2],['1 <0','2 0-1','3 1-2','4 2+']))
split('move from prior close',lambda r:b(r['move'],[0,3,8,20],['1 <0','2 0-3','3 3-8','4 8-20','5 20+']))
split('price',lambda r:b(r['price'],[5,10,25,100],['1 <5','2 5-10','3 10-25','4 25-100','5 100+']))
split('dollar vol so far',lambda r:b(r['dvol'],[2e6,1e7,5e7],['1 <2M','2 2-10M','3 10-50M','4 50M+']))
split('trigger',lambda r:r['trigger'])
split('1m bars in last 15',lambda r:b(r['cover'],[13,15],['1 <13','2 13-14','3 15']))
split('SPY next 60 (hindsight)',lambda r:None if r['spy60'] is None else ('up' if r['spy60']>0 else 'down'))
# realism
for name,rs in (('sip',S),('iex',I)):
    d=collections.defaultdict(list)
    for r in rs:
        if r['late'] is not None: d[r['session']].append(r['late'])
    print(name,'entry one minute later: typ %+.2f avg %+.2f pos %d/%d'%(st.median(st.median(v) for v in d.values()),st.mean(st.mean(v) for v in d.values()),sum(st.median(v)>0 for v in d.values()),len(d)))
# uncertainty: resample sessions and alerts
random.seed(1)
for name,rs in (('sip',S),('iex',I)):
    d=collections.defaultdict(list)
    for r in rs:
        if chg(r) is not None: d[r['session']].append(chg(r))
    days=list(d.values()); out=[]
    for _ in range(20000):
        pick=[random.choice(days) for _ in days]
        out.append(st.median(st.median([random.choice(v) for _ in v]) for v in pick))
    out.sort(); print(name,'typical 90%% range %+.2f to %+.2f, share >=0.20: %.0f%%'%(out[1000],out[19000],100*sum(x>=0.2 for x in out)/len(out)))
# first alert on both feeds
ik={(r['session'],r['symbol']):r for r in I}; sk={(r['session'],r['symbol']):r for r in S}
both=set(ik)&set(sk)
print('both',len(both),'sip',q([sk[k] for k in both]),'iex',q([ik[k] for k in both]))
print('sip only',q([sk[k] for k in set(sk)-both]),'iex only',q([ik[k] for k in set(ik)-both]))
d=[(dt.datetime.fromisoformat(ik[k]['t'])-dt.datetime.fromisoformat(sk[k]['t'])).total_seconds()/60 for k in both]
print('iex minutes after sip: median',st.median(d),'earlier',sum(x<0 for x in d),'same',sum(x==0 for x in d),'later',sum(x>0 for x in d))
