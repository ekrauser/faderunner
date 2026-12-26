"""Draws the back-silkscreen art and writes art.json (outlines in board mm, seen from the top).
Run: uv run --with shapely --with pillow python art_gen.py <holes.json> <art.json> [preview.png]
Coordinates here are the back view: u runs left to right as you look at the back, u = 100 - x. Filled = white ink."""
import sys,json,random,math
from shapely.geometry import Polygon,LineString,Point,box,MultiPolygon
from shapely.ops import unary_union as U
from shapely import affinity
random.seed(2049)
LW=.22
def L(*p,w=LW,cap=2): return LineString(p).buffer(w/2,cap_style=cap,join_style=2)
def ring(g,w=LW): return g.difference(g.buffer(-w,join_style=2))
E0=Polygon(); art=E0
GY=81.0                                    # street level
def put(shape,ink,halo=.45):               # draw in front of everything so far
    global art
    art=U([art.difference(shape.buffer(halo,join_style=2)),ink])
# ---- sun: banded disc
sun=Point(47,50).buffer(15.5,64)
bands=[box(0,47+i*3.1,100,47+i*3.1+.45+.23*i) for i in range(8)]
art=U([art,sun.difference(U(bands))])
# ---- far skyline: plain outlines with sparse windows
def tower_far(u,w,top):
    b=box(u,top,u+w,GY); ink=[ring(b,.18)]
    for r in range(int((GY-top)/1.5)-1):
        for c in range(int((w-.8)/1.1)):
            if random.random()<.33: x=u+.65+1.1*c; y=top+.9+1.5*r; ink.append(box(x,y,x+.45,y+.6))
    put(b,U(ink),.3)
for u,w,t in((8.5,6,60),(15.5,5,54),(27,5.5,47),(33.5,4.5,57),(62.5,5.5,53),(75,6,49),(87.6,3,62)): tower_far(u,w,t)
# ---- five fader towers: slot, scale ticks, cap at its own level
def fader(u,w,top,level,crown):
    b=box(u,top,u+w,GY); parts=[b]; c=u+w/2; ink=[]
    if crown=='step': parts+=[box(u+1.2,top-1.6,u+w-1.2,top),box(u+2.4,top-3,u+w-2.4,top-1.6)]
    if crown=='slope': parts+=[Polygon([(u,top),(u+w,top),(u+w,top-3.4)])]
    if crown=='dome': parts+=[Point(c,top).buffer(w/2-.6,32).intersection(box(0,0,100,top))]
    body=U(parts); ink.append(ring(body,.28))
    if crown in('step','dome'):
        tip=min(p[1] for p in body.exterior.coords); ink+=[L((c,tip),(c,tip-4.2),w=.25),Point(c,tip-4.2).buffer(.38)]
    s0,s1=top+2.2,GY-2.4
    ink.append(box(c-.3,s0,c+.3,s1))                      # slot
    n=10
    for i in range(n+1):
        y=s0+(s1-s0)*i/n; l=1.25 if i%5==0 else .7
        ink+=[box(c-1.15-l,y-.1,c-1.15,y+.1),box(c+1.15,y-.1,c+1.15+l,y+.1)]
    for y in [s0+k*1.45 for k in range(int((s1-s0)/1.45)+1)]:
        for x in(u+.75,u+w-1.25):
            if random.random()<.62: ink.append(box(x,y-.35,x+.5,y+.35))
    y=s1-(s1-s0)*level; cap=box(c-2.1,y-1.5,c+2.1,y+1.5)
    ink=U(ink).difference(cap.buffer(.35,join_style=2))
    ink=U([ink,cap.difference(U([box(c-2.1,y-.16,c+2.1,y+.16),box(c-1.6,y-1.02,c+1.6,y-.8),box(c-1.6,y+.8,c+1.6,y+1.02)]))])
    put(body,ink,.5)
fader(10.5,8.4,51,.62,'step'); fader(21.5,8.4,57,.30,'slope')
fader(66.5,8.4,44,.80,'dome'); fader(79.5,8.4,52,.46,'step')
fader(31.5,8.4,63.5,.55,'dome')
ROOF=67.2
hall=box(42.5,ROOF,65,GY); sign=box(50.6,69.0,64.0,73.0)
ink=[ring(hall,.28),box(42,ROOF-.5,65.5,ROOF+.1),ring(sign,.25)]
for y in(75.2,77.2,79.0):
    for k in range(13):
        if random.random()<.7: ink.append(box(44+k*1.6,y,44.8+k*1.6,y+.8))
for k in range(4): ink+=[box(44.2+k*1.5,69.4,44.8+k*1.5,70.2),box(44.2+k*1.5,71.6,44.8+k*1.5,72.4)] if k!=2 else []
put(U([hall,box(42,ROOF-.5,65.5,ROOF+.1)]),U(ink),.5)
# ---- flying car with light beam, upper left of the sun
def spinner(u,v,s=1,flip=False):
    hull=Polygon([(0,1.1),(1.0,.55),(2.3,.35),(3.2,-.55),(5.4,-.7),(6.8,.1),(8.6,.35),(8.9,1.2),(7.6,1.75),(1.2,1.75)])
    glass=Polygon([(2.95,.25),(3.5,-.2),(4.35,-.28),(4.35,.25)]); glass2=Polygon([(4.7,.25),(4.7,-.3),(5.3,-.32),(6.0,.1),(6.0,.25)])
    ink=[hull.difference(U([glass,glass2,box(1.6,.95,7.9,1.18)])),box(2.0,2.1,3.6,2.35),box(5.8,2.1,7.4,2.35)]
    beam=[L((-.5,1.1),(-6.5,.2),w=.2),L((-.5,1.35),(-7.2,1.55),w=.2),L((-.5,1.6),(-6.4,3.0),w=.2)]
    g=U(ink+beam); h=U([hull,box(1.5,1.7,7.8,2.4)])
    f=lambda q: affinity.translate(affinity.scale(q,-s if flip else s,s,origin=(0,0)),u,v)
    put(f(h),f(g),.45)
spinner(31,36.5,1.0); spinner(75,32.5,.75,True)
# ---- rain, behind the buildings' halos: only where the sky is still empty
sky=box(7,30,93,GY-6); rain=[]
for _ in range(260):
    u=random.uniform(8,92); v=random.uniform(29,72); l=random.uniform(1.0,2.6)
    r=L((u,v),(u-.28*l,v+l),w=.16)
    if not r.buffer(.75).intersects(art) and not any(r.buffer(.9).intersects(q) for q in rain): rain.append(r)
city=U([box(u,t,u+w,GY) for u,w,t in((8.5,6,60),(15.5,5,54),(27,5.5,47),(33.5,4.5,57),(62.5,5.5,53),(75,6,49),(87.6,3,62),(10.5,8.4,47),(21.5,8.4,53),(66.5,8.4,38),(79.5,8.4,48),(31.5,8.4,59))])
rain=[r for r in rain if not r.intersects(city) and not r.intersects(sun)]
art=U([art]+rain)
# ---- origami unicorn
P=dict(horn=(1.0,-4.6),poll=(4.0,.3),brow=(2.7,1.0),nose=(-.6,4.3),lip=(.3,5.4),jaw=(3.6,4.4),ear=(5.2,-1.2),mane=(6.4,1.6),
 chest=(5.2,9.2),with_=(9.2,6.6),back=(13.0,7.4),rump=(16.6,6.2),hip=(17.6,9.6),belly=(9.6,11.4),flank=(13.6,11.0),
 f1=(6.6,12.6),f1t=(6.0,18.4),f1u=(7.0,18.4),k2=(2.2,11.6),k2b=(3.5,12.9),h2=(3.2,15.4),h2b=(2.4,14.7),
 r1=(15.0,13.4),r1t=(15.9,18.4),r1u=(16.9,18.4),r1k=(17.3,13.6),tail=(21.6,3.6),tail2=(20.6,10.2),tail3=(18.9,12.6))
F=[('horn','brow','poll',2),('poll','ear','mane',1),('brow','nose','lip','jaw',0),('brow','poll','mane','jaw',1),('jaw','mane','chest',0),('mane','with_','chest',2),
 ('chest','with_','belly',0),('with_','back','flank','belly',0),('back','rump','flank',0),('rump','hip','flank',1),
 ('chest','belly','f1',1),('chest','k2','k2b','f1',0),('k2','k2b','h2','h2b',2),('f1','belly','f1u','f1t',0),('flank','hip','r1k','r1',0),('r1','r1k','r1u','r1t',2),
 ('rump','tail','hip',0),('tail','tail2','hip',2),('hip','tail2','tail3',0)]
polys=[(Polygon([P[k] for k in f[:-1]]),f[-1]) for f in F]
sc=.82; ox,oy=41.6,ROOF-.5-18.4*sc
T=lambda g: affinity.translate(affinity.scale(g,sc,sc,origin=(0,0)),ox,oy)
whole=T(U([p.buffer(.01) for p,_ in polys]))
ink=[]
for p,solid in polys:                      # dark paper, white creases; a few lit facets
    q=T(p).buffer(-.11,join_style=2,mitre_limit=3)
    ink.append(q if solid==2 else q.difference(q.buffer(-.2,join_style=2,mitre_limit=3)))
put(whole,U(ink),.55)
# ---- street: perspective lines under the city
art=U([art.intersection(box(0,0,100,GY)),box(8,GY,92,GY+.4)])
# ---- title: block letters, two scan cuts through the lower half
G={'F':[[(0,10),(0,0),(6,0)],[(0,4.6),(4.8,4.6)]],'A':[[(0,10),(0,2.6),(2.6,0),(6,0),(6,10)],[(0,6),(6,6)]],'D':[[(0,0),(3.6,0),(6,2.4),(6,10),(0,10),(0,0)]],
 'E':[[(6,0),(0,0),(0,10),(6,10)],[(0,4.6),(4.8,4.6)]],'R':[[(0,10),(0,0),(6,0),(6,5),(0,5)]],'U':[[(0,0),(0,7.6),(2.4,10),(6,10),(6,0)]],'N':[[(0,10),(0,0),(3.4,0),(6,2.6),(6,10)]]}
def word(t,u,v,h,pitch,w):
    o=[]; k=h/10
    for i,c in enumerate(t):
        g=U([LineString(s).buffer(w/2/k,cap_style=3 if c!='R' else 3,join_style=2) for s in G[c]]).intersection(box(-w/k,-w/2/k,6+w/k,10+w/2/k))
        if c=='R': g=U([g,LineString([(2.5,4.6),(6.5,11)]).buffer(w/2/k,cap_style=2).intersection(box(0,5,6+w/2/k,10+w/2/k))])
        o.append(affinity.translate(affinity.scale(g,k,k,origin=(0,0)),u+i*pitch,v))
    return U(o)
title=word('FADERUNNER',23.2,14.95,7.0,6.62,1.15)
title=title.difference(U([box(0,19.2,100,19.42),box(0,20.3,100,20.6)]))
art=U([art,title,box(22.6,24.6,56.0,24.85),box(71.5,24.6,87.6,24.85)])
# ---- keep clear of pads, holes, the order-number marker and the tag lines; drop slivers
d=json.load(open(sys.argv[1])); keep=[]
for x1,y1,x2,y2,ref,num,mask in d['pads']:
    if mask: keep.append(box(100-x2-.35,y1-.35,100-x1+.35,y2+.35))
keep.append(box(40-7.5,30-1.6,40+7.5,30+1.6))       # held an order-number marker; kept so a redraw gives the same art
keep.append(box(2,0,98,12.5))
art=art.difference(U(keep))
art=art.buffer(-.07,join_style=2).buffer(.07,join_style=2)   # nothing thinner than 0.14 mm
art=art.simplify(.01)
gs=[g for g in (art.geoms if hasattr(art,'geoms') else [art]) if g.area>.05]
def keyhole(g):                            # one outline per shape: each hole is joined to the outside by a zero-width cut
    out=list(g.exterior.coords)[:-1]
    for h in sorted((list(r.coords)[:-1] for r in g.interiors),key=lambda h:min(p[0] for p in h)):
        k=min(range(len(h)),key=lambda i:h[i][0]); hx,hy=h[k]; best=None
        for i in range(len(out)):
            (x1,y1),(x2,y2)=out[i],out[(i+1)%len(out)]
            if (y1<=hy<y2) or (y2<=hy<y1):
                x=x1+(hy-y1)*(x2-x1)/(y2-y1)
                if x<=hx and (best is None or x>best[0]): best=(x,i)
        x,i=best; out=out[:i+1]+[(x,hy)]+h[k:]+h[:k]+[h[k],(x,hy)]+out[i+1:]
    return out
shapes=[keyhole(g) for g in gs]
for g,s in zip(gs,shapes): assert abs(abs(sum(p[0]*q[1]-q[0]*p[1] for p,q in zip(s,s[1:]+s[:1]))/2)-g.area)<.01
json.dump([[[round(100-u,3),round(v,3)] for u,v in s] for s in shapes],open(sys.argv[2],'w'),separators=(',',':'))
print(len(gs),'polygons',sum(len(g.exterior.coords) for g in gs),'points, ink',round(sum(g.area for g in gs)),'mm2')
if len(sys.argv)>3:
    from PIL import Image,ImageDraw
    k=14; im=Image.new('RGB',(100*k,100*k),(20,90,45)); dr=ImageDraw.Draw(im)
    for g in gs:
        dr.polygon([(u*k,v*k) for u,v in g.exterior.coords],fill='white')
        for r in g.interiors: dr.polygon([(u*k,v*k) for u,v in r.coords],fill=(20,90,45))
    # interiors may hold other polygons: draw those again, smallest last
    for g in sorted(gs,key=lambda g:-g.envelope.area):
        dr.polygon([(u*k,v*k) for u,v in g.exterior.coords],fill='white')
        for r in g.interiors: dr.polygon([(u*k,v*k) for u,v in r.coords],fill=(20,90,45))
    for x1,y1,x2,y2,ref,num,mask in d['pads']:
        if mask: dr.rectangle([(100-x2)*k,y1*k,(100-x1)*k,y2*k],fill=(200,150,60))
    im.save(sys.argv[3])
