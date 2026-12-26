import json,collections,sys,os
sys.path.insert(0,'.')
import parts
ns={'__file__':os.path.abspath('sch.py')}; exec(open('sch.py').read().split('_libs={}')[0],ns); parse=ns['parse']
import os
W=os.path.dirname(os.path.abspath(__file__)).replace('\\','/')+'/out/'
t=parse(open(W+'net.net',encoding='utf-8').read())[0]
nets=[e for e in t if isinstance(e,list) and e[0]=='nets'][0]
got={}
for n in nets[1:]:
    name=[e for e in n if isinstance(e,list) and e[0]=='name'][0][1][1]
    for e in n:
        if isinstance(e,list) and e[0]=='node':
            d={q[0]:q[1][1] for q in e[1:] if isinstance(q,list)}
            got[(d['ref'],d['pin'])]=name
want={(p['ref'],k):v for p in parts.P for k,v in p['nets'].items()}
m={}; bad=0
for k,v in want.items():
    g=got.get(k)
    if v is None:
        if g and not g.startswith('unconnected'): print('NC pin on net',k,g); bad+=1
        continue
    if g is None: print('missing',k,v); bad+=1; continue
    if m.setdefault(v,g)!=g: print('split net',v,k,g,m[v]); bad+=1
inv=collections.defaultdict(set)
for a,b in m.items(): inv[b].add(a)
for b,a in inv.items():
    if len(a)>1: print('MERGED',b,a); bad+=1
extra=set(got)-set(want)
if extra: print('extra',list(extra)[:10]); bad+=1
print('pins',len(want),'nets',len(m),'problems',bad)
e=json.load(open(W+'erc.json')); c=collections.Counter()
for s in e['sheets']:
    for v in s['violations']: c[(v['severity'],v['type'])]+=1
print(c)
for s in e['sheets']:
    for v in s['violations']:
        if v['type'] not in ('lib_symbol_issues','footprint_link_issues','lib_symbol_mismatch'): print(s['path'],v['type'],v['description'][:90],[i['description'][:60] for i in v['items']][:3])
