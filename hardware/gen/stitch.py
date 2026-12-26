# after the routes are in: ground vias on a grid wherever both layers are clear, to tie the top pour to the plane
obst[:]=[]; segs[:]=[]
for f in b.GetFootprints():
    for p in f.Pads():
        if p.IsOnCopperLayer() or p.GetDrillSize().x: obst.append(bb(p)+[p.GetNetCode(),'h' if p.GetDrillSize().x else 'p'])
for t in b.GetTracks():
    if t.Type()==pn.PCB_VIA_T: q=t.GetPosition(); r=pn.ToMM(t.GetWidth(F))/2; x,y=pn.ToMM(q.x)-OX,pn.ToMM(q.y)-OY; obst.append([x-r,y-r,x+r,y+r,t.GetNetCode(),'h'])
    else: segs.append((pn.ToMM(t.GetStart().x)-OX,pn.ToMM(t.GetStart().y)-OY,pn.ToMM(t.GetEnd().x)-OX,pn.ToMM(t.GetEnd().y)-OY,pn.ToMM(t.GetWidth())/2,t.GetNetCode()))
ns=0
def near_gnd(x,y,d): return any(o[4]==gnd and o[5]=='h' and math.hypot((o[0]+o[2])/2-x,(o[1]+o[3])/2-y)<d for o in obst)
for i in range(int(W/.5)):
    for j in range(int(H/.5)):
        x,y=.5*i,.5*j
        if not near_gnd(x,y,4.0) and free(x,y): addvia(x,y); ns+=1
open(B+'out/build.log','a').write(f'stitching vias {ns}\n')
