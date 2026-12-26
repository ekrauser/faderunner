# ground vias next to every GND SMD pad, then reference designators where they fit
import math
def bb(i): 
    q=i.GetBoundingBox(); return [pn.ToMM(q.GetLeft())-OX,pn.ToMM(q.GetTop())-OY,pn.ToMM(q.GetRight())-OX,pn.ToMM(q.GetBottom())-OY]
gnd=nets['GND'].GetNetCode()
obst=[]   # (x1,y1,x2,y2,net,kind)
for f in b.GetFootprints():
    for p in f.Pads():
        if p.IsOnCopperLayer() or p.GetDrillSize().x: obst.append(bb(p)+[p.GetNetCode(), 'h' if p.GetDrillSize().x else 'p'])
segs=[]
for t in b.GetTracks():
    if t.Type()==pn.PCB_VIA_T: q=t.GetPosition(); r=pn.ToMM(t.GetWidth(F))/2; x,y=pn.ToMM(q.x)-OX,pn.ToMM(q.y)-OY; obst.append([x-r,y-r,x+r,y+r,t.GetNetCode(),'h'])
    else: segs.append((pn.ToMM(t.GetStart().x)-OX,pn.ToMM(t.GetStart().y)-OY,pn.ToMM(t.GetEnd().x)-OX,pn.ToMM(t.GetEnd().y)-OY,pn.ToMM(t.GetWidth())/2,t.GetNetCode()))
def sd(px,py,s):
    x1,y1,x2,y2=s[:4]; dx,dy=x2-x1,y2-y1; L=dx*dx+dy*dy; u=0 if L==0 else max(0,min(1,((px-x1)*dx+(py-y1)*dy)/L)); return math.hypot(px-x1-u*dx,py-y1-u*dy)
def inpoly(x,y):
    for z in b.Zones():
        if z.GetNetCode()!=gnd and z.Outline().Contains(V(x,y)): return True
    return False
def free(x,y,r=.3):
    if not(1<x<W-1 and 1<y<H-1): return False
    for ref in('H1','H2','H3','H4'):
        hx,hy,_=place.P[ref]
        if math.hypot(x-hx,y-hy)<3.9: return False
    for o in obst:
        d=math.hypot(max(o[0]-x,0,x-o[2]),max(o[1]-y,0,y-o[3]))
        if d<r+(.2 if o[4]!=gnd or o[5]=='p' else .3): return False
    for s in segs:
        if s[5]!=gnd and sd(x,y,s)<r+s[4]+.2: return False
    return not any(inpoly(x+a,y+c) for a in(-.5,0,.5) for c in(-.5,0,.5))
def addvia(x,y):
    v=pn.PCB_VIA(b); v.SetPosition(V(x,y)); v.SetNet(nets['GND']); v.SetWidth(mm(.6)); v.SetDrill(mm(.3)); v.SetLocked(True); b.Add(v); obst.append([x-.3,y-.3,x+.3,y+.3,gnd,'h'])
nv=0; miss=[]; seen=set()
for f in b.GetFootprints():
    for p in f.Pads():
        if p.GetNetCode()!=gnd or p.GetDrillSize().x or p.GetNumber()=='9' : continue
        key=(p.GetPosition().x,p.GetPosition().y)
        if key in seen: continue   # stacked pads, e.g. J1 A1 and B12
        seen.add(key)
        q=bb(p); cx,cy=(q[0]+q[2])/2,(q[1]+q[3])/2; hx,hy=(q[2]-q[0])/2,(q[3]-q[1])/2; ok=False
        if f.GetReference()[0]=='J': cand=[]
        for d in (.55,.7,.9,1.2,1.6):
            cand=[(cx+hx+d,cy),(cx-hx-d,cy),(cx,cy+hy+d),(cx,cy-hy-d),(cx+hx+d,cy+hy),(cx-hx-d,cy+hy),(cx+hx+d,cy-hy),(cx-hx-d,cy-hy),(cx+hx,cy+hy+d),(cx-hx,cy+hy+d),(cx+hx,cy-hy-d),(cx-hx,cy-hy-d)]
            fx,fy=f.GetPosition().x/1e6-OX,f.GetPosition().y/1e6-OY
            cand.sort(key=lambda c:-math.hypot(c[0]-fx,c[1]-fy))
            for x,y in cand:
                if not free(x,y): continue
                # stub must be clear
                s=(cx,cy,x,y); clear=True
                for k in range(11):
                    X,Y=cx+(x-cx)*k/10,cy+(y-cy)*k/10
                    if abs(X-cx)<=hx and abs(Y-cy)<=hy: continue
                    for o in obst:
                        if o[4]!=gnd and math.hypot(max(o[0]-X,0,X-o[2]),max(o[1]-Y,0,Y-o[3]))<.33: clear=False
                    for g in segs:
                        if g[5]!=gnd and sd(X,Y,g)<g[4]+.33: clear=False
                if not clear: continue
                addvia(x,y); t=pn.PCB_TRACK(b); t.SetStart(V(cx,cy)); t.SetEnd(V(x,y)); t.SetWidth(mm(.3)); t.SetLayer(F); t.SetNet(nets['GND']); t.SetLocked(True); b.Add(t); segs.append((cx,cy,x,y,.15,gnd)); nv+=1; ok=True; break
            if ok: break
        if not ok: miss.append(f.GetReference()+'.'+p.GetNumber())
log=open(B+'out/build.log','w'); log.write(f'gnd vias {nv} missing {miss}\n')
# references
boxes=[bb(p) for f in b.GetFootprints() for p in f.Pads()]+[bb(t) for t in b.GetDrawings() if t.Type()==pn.PCB_TEXT_T and t.GetLayer()==pn.F_SilkS]
bodies={}
for f in b.GetFootprints():
    g=[bb(x) for x in f.GraphicalItems() if x.GetLayer()==pn.F_SilkS]
    bodies[f.GetReference()]=g
    for x in g: boxes.append(x)
fab=[]
for f in sorted(b.GetFootprints(),key=lambda f:(f.GetReference()[0] not in'JUFQSL',f.GetReference())):
    ref=f.Reference(); name=f.GetReference()
    if name[0] in 'H' or name.startswith('TP') or (name.startswith('LED')): ref.SetLayer(pn.F_Fab); continue
    ref.SetKeepUpright(True); ref.SetTextAngleDegrees(0); ref.SetHorizJustify(pn.GR_TEXT_H_ALIGN_CENTER); ref.SetVertJustify(pn.GR_TEXT_V_ALIGN_CENTER)
    P_=[bb(p) for p in f.Pads()]+bodies[name]; l,t,r_,o=min(q[0] for q in P_),min(q[1] for q in P_),max(q[2] for q in P_),max(q[3] for q in P_)
    cx,cy=(l+r_)/2,(t+o)/2; done=False
    for sz,x,y in [(sz,)+c for sz in(1.0,.8) for w,h in[(len(name)*.95*sz+.15,sz+.2)] for c in [(cx,t-h/2-.2),(cx,o+h/2+.2),(r_+w/2+.25,cy),(l-w/2-.25,cy),(l+w/2,t-h/2-.2),(r_-w/2,t-h/2-.2),(l+w/2,o+h/2+.2),(r_-w/2,o+h/2+.2)]]:
        w=len(name)*.95*sz+.15; h=sz+.2; q=[x-w/2,y-h/2,x+w/2,y+h/2]
        if q[0]<.5 or q[1]<.5 or q[2]>W-.5 or q[3]>H-.5: continue
        if any(q[0]<z[2]+.16 and q[2]>z[0]-.16 and q[1]<z[3]+.16 and q[3]>z[1]-.16 for z in boxes): continue
        ref.SetTextSize(pn.VECTOR2I(mm(sz),mm(sz))); ref.SetTextThickness(mm(.15)); ref.SetPosition(V(x,y)); boxes.append(q); done=True; break
    if not done: ref.SetLayer(pn.F_Fab); fab.append(name)
log.write(f'refs on fab layer only: {fab}\n'); log.close()
