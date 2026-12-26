import json,collections,sys,os
d=json.load(open(os.path.dirname(os.path.abspath(__file__))+'/out/drc.json')); c=collections.Counter((v['severity'],v['type']) for k in('violations','schematic_parity') for v in d[k]); print(c,'unconnected',len(d['unconnected_items']))
skip=set(sys.argv[1:])
for k in('violations','schematic_parity'):
    for v in d[k]:
        if v['type'] in skip: continue
        print(v['severity'][0],v['type'],'|',v['description'][:70],'|',' ; '.join(i['description'][:48]+' @%.1f,%.1f'%(i['pos']['x']-50,i['pos']['y']-50) for i in v['items'][:2]))
