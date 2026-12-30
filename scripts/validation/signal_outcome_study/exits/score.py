import json,glob,random,statistics as st,collections
rows=[json.loads(l) for f in sorted(glob.glob('trades-*.jsonl')) for l in open(f)]
ORIG={'2026-12-'+d for d in '08 09 11 14 16 17 22 23 24'.split()}
def s(rs):
    days=collections.defaultdict(list)
    for r in rs:
        if 'pct' in r: days[r['session']].append(r)
    v=list(days.values()); a=[x for d in v for x in d]
    med=[st.median(x['pct'] for x in d) for d in v]
    rel=[st.median(x['pct']-x['spy'] for x in d if x['spy'] is not None) for d in v if any(x['spy'] is not None for x in d)]
    w=min(a,key=lambda x:x['pct'])
    return 'n=%d days=%d typical=%+.2f pos=%d(%.0f%%) mean=%+.2f vsSPY=%+.2f winners=%.0f%% heldmedian=%.0fmin worst=%+.1f(%s %s) lowpoint_median=%+.2f eod=%d avgtrade=%+.2f'%(
      len(a),len(v),st.median(med),sum(m>0 for m in med),100*sum(m>0 for m in med)/len(med),st.mean(st.mean(x['pct'] for x in d) for d in v),st.median(rel),
      100*sum(x['pct']>0 for x in a)/len(a),st.median(x['minutes'] for x in a),w['pct'],w['symbol'],w['session'],st.median(x['worst'] for x in a),sum(x['reason']!='signal' for x in a),st.mean(x['pct'] for x in a))
for ver in 'ABC':
    rs=[r for r in rows if r['version']==ver]
    new=[r for r in rs if r['session'] not in ORIG]; old=[r for r in rs if r['session'] in ORIG]
    ses=sorted({r['session'] for r in new})
    print(ver,'NEW24',s(new),'unscored',sum('pct' not in r for r in new))
    print('   older12',s([r for r in new if r['session'] in ses[:12]]))
    print('   newer12',s([r for r in new if r['session'] in ses[12:]]))
    print('   nine',s(old),'unscored',sum('pct' not in r for r in old))
    random.seed(1); d=collections.defaultdict(list)
    for r in new:
        if 'pct' in r: d[r['session']].append(r['pct'])
    days=list(d.values()); out=[]
    for _ in range(5000):
        p=[random.choice(days) for _ in days]; out.append(st.median(st.median([random.choice(v) for _ in v]) for v in p))
    out.sort(); print('   90%% range %+.2f to %+.2f'%(out[250],out[4750]))
