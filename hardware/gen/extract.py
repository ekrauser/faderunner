# extract.py base.kicad_pcb routed.kicad_pcb : keep the router's tracks and vias in out/routes.json, which build.py replays
import pcbnew as pn,json,os,sys
S=os.path.dirname(os.path.abspath(__file__)).replace('\\','/')+'/'
def items(path):
    b=pn.LoadBoard(path); out=[]
    for t in b.GetTracks():
        mmx=lambda v:round(pn.ToMM(v)-50,4)
        if t.Type()==pn.PCB_VIA_T: p=t.GetPosition(); out.append(('v',t.GetNetname(),round(pn.ToMM(t.GetDrill()),3),round(pn.ToMM(t.GetWidth(pn.F_Cu)),3),mmx(p.x),mmx(p.y),0,0))
        else: a,c=t.GetStart(),t.GetEnd(); out.append(('t',t.GetNetname(),'F' if t.GetLayer()==pn.F_Cu else 'B',round(pn.ToMM(t.GetWidth()),3),mmx(a.x),mmx(a.y),mmx(c.x),mmx(c.y)))
    return out
base=items(sys.argv[1]); new=items(sys.argv[2])
def near(a,c): return abs(a[4]-c[4])<.01 and abs(a[5]-c[5])<.01 and (a[0]=='v' or abs(a[6]-c[6])<.01 and abs(a[7]-c[7])<.01)
def same(a,c): return a[0]==c[0] and a[1]==c[1] and (a[0]=='v' or a[2]==c[2]) and (near(a,c) or a[0]=='t' and near(a,c[:4]+c[6:8]+c[4:6]))
keep=[n for n in new if n[1]!='GND' and not any(same(n,c) for c in base)]
json.dump(keep,open(S+'out/routes.json','w'))
L={}
for k in keep: L[k[0]+str(k[2])]=L.get(k[0]+str(k[2]),0)+1
open(S+'out/extract.log','w').write(f'base {len(base)} new {len(new)} keep {len(keep)} {L}\n'); os._exit(0)
