"""Puts JLCPCB's own footprint at each CPL position and angle and checks its pads land on the board's matching pads."""
import csv,json,math,re,os
G=os.path.dirname(os.path.abspath(__file__))
src=open(G+'/rot.py').read(); E=eval(src[src.index('E={')+2:src.index('R={}')])
pads=json.load(open(G+'/out/pads.json')); parts={p['ref']:p for p in json.load(open(G+'/out/parts.json'))}
n=0; worst=0; bad=[]
for r in csv.DictReader(open(G+'/../fab/faderunner-cpl.csv')):
    c=parts[r['Designator']]['lcsc']
    if c not in E: continue
    x0,y0=float(r['Mid X'][:-2]),-float(r['Mid Y'][:-2]); a=math.radians(float(r['Rotation'])); n+=1
    for num,(x,y) in E[c][1].items():
        X,Y=x0+x*math.cos(a)+y*math.sin(a), y0-x*math.sin(a)+y*math.cos(a)
        near=min(pads[r['Designator']],key=lambda p:math.hypot(p[1]-X,p[2]-Y)); d=math.hypot(near[1]-X,near[2]-Y); worst=max(worst,d)
        if near[0]!=num: bad.append((r['Designator'],num,near[0],round(d,2)))
print('polarised or multi-pin parts checked',n,'worst pad offset %.2f mm'%worst,'wrong:',bad)
