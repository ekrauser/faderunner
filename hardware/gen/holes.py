"""KiCad's Python: holes.py <board> <out.json>. Pads and holes the back art has to keep clear of."""
import pcbnew,sys,json
b=pcbnew.LoadBoard(sys.argv[1]); mm=pcbnew.ToMM; o=[]
for f in b.GetFootprints():
    for p in f.Pads():
        if p.IsOnLayer(pcbnew.B_Mask) or p.GetDrillSize().x:
            q=p.GetBoundingBox(); o.append([round(v-50,3) for v in(mm(q.GetLeft()),mm(q.GetTop()),mm(q.GetRight()),mm(q.GetBottom()))]+[f.GetReference(),p.GetNumber(),bool(p.IsOnLayer(pcbnew.B_Mask))])
v=[[round(mm(t.GetPosition().x)-50,2),round(mm(t.GetPosition().y)-50,2)] for t in b.GetTracks() if t.Type()==pcbnew.PCB_VIA_T]
json.dump(dict(pads=o,vias=v),open(sys.argv[2],'w'))
