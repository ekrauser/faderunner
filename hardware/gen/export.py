# circuit + real net names + symbol ids -> json for the Windows-side board script
import json,sys,io,contextlib
with contextlib.redirect_stdout(io.StringIO()):
    import sch, parts
import os
W=os.path.dirname(os.path.abspath(__file__)).replace('\\','/')+'/out/'
t=sch.parse(open(W+'net.net',encoding='utf-8').read())[0]
got={}
for n in [e for e in t if isinstance(e,list) and e[0]=='nets'][0][1:]:
    name=[e for e in n if isinstance(e,list) and e[0]=='name'][0][1][1]
    for e in n:
        if isinstance(e,list) and e[0]=='node':
            d={q[0]:q[1][1] for q in e[1:] if isinstance(q,list)}; got.setdefault(d['ref'],{})[d['pin']]=name
out=[]
for p in parts.P:
    out.append(dict(ref=p['ref'],val=p['val'],fp=p['fp'],lcsc=p['lcsc'],asm=p['asm'],dnp=p['dnp'],nets=got.get(p['ref'],{}),short=p['nets'],
      path='/'+sch.U('sheet',p['sheet'])+'/'+sch.U('part',p['ref']),sheetfile=p['sheet']+'.kicad_sch',sheet='/'+dict((s[0],s[1]) for s in sch.SHEETS)[p['sheet']]+'/'))
json.dump(out,open(W+'parts.json','w'))
m={}
for p in out:
    for k,v in p['short'].items():
        if v: m[v]=p['nets'][k]
json.dump(m,open(W+'netmap.json','w')); print(len(out),len(m),[v for v in m.values()][:12])
