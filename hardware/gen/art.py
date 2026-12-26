"""Back-silkscreen art: art.py <board.kicad_pcb> adds art.json (drawn by art_gen.py) to a
finished board, in a group named "board art", replacing any earlier art. go.sh runs it last.
It edits the file as text on purpose: loading and saving a board through pcbnew refills the zones and changes the copper."""
import json, os, re, sys, uuid
f=sys.argv[1]; OX=OY=50
t=open(f,encoding='utf-8',newline='').read(); nl='\r\n' if '\r\n' in t else '\n'; t=t.replace('\r\n','\n')
U=lambda k: str(uuid.uuid5(uuid.NAMESPACE_URL,'faderunner/art/'+str(k)))
m=re.search(r'\n\t\(group "board art"\n.*?\n\t\)(?=\n)',t,re.S)
if m:                                   # drop the old art
    ids=set(re.findall(r'"([0-9a-f-]{36})"',m.group(0))); t=t[:m.start()]+t[m.end():]
    t=re.sub(r'\n\t\((?:gr_poly|gr_text)\b.*?\n\t\)(?=\n)',lambda q:'' if set(re.findall(r'\(uuid "([0-9a-f-]{36})"\)',q.group(0)))&ids else q.group(0),t,flags=re.S)
o=[]; ids=[]
for i,p in enumerate(json.load(open(os.path.dirname(os.path.abspath(__file__))+'/art.json'))):
    ids.append(U(i)); pts='\n'.join(f'\t\t\t(xy {x+OX:.6g} {y+OY:.6g})' for x,y in p)
    o.append(f'\t(gr_poly\n\t\t(pts\n{pts}\n\t\t)\n\t\t(stroke\n\t\t\t(width 0)\n\t\t\t(type solid)\n\t\t)\n\t\t(fill yes)\n\t\t(layer "B.SilkS")\n\t\t(uuid "{ids[-1]}")\n\t)')
o.append(f'\t(group "board art"\n\t\t(uuid "{U("group")}")\n\t\t(members '+' '.join(f'"{i}"' for i in sorted(ids))+')\n\t)')
e=t.rindex('\n)'); k=t.rfind('\n\t(embedded_fonts',0,e); e=k if k>0 else e
open(f,'w',encoding='utf-8',newline='').write((t[:e]+'\n'+'\n'.join(o)+t[e:]).replace('\n',nl)); print('board art:',len(ids),'items')
