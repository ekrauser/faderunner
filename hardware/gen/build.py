import pcbnew as pn, json, sys, os
B=os.path.dirname(os.path.abspath(__file__)).replace('\\','/')+'/'   # this folder
HW=os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace('\\','/')+'/'   # hardware/
sys.path.insert(0,B); import place
LIB='C:/Program Files/KiCad/10.0/share/kicad/footprints/'
OX,OY=50.0,50.0
mm=pn.FromMM
def V(x,y): return pn.VECTOR2I(mm(x+OX),mm(y+OY))
parts=json.load(open(B+'out/parts.json')); nm=json.load(open(B+'out/netmap.json'))
out=sys.argv[1] if len(sys.argv)>1 else HW+'faderunner.kicad_pcb'
if os.path.exists(out): os.remove(out)
b=pn.NewBoard(out)
ds=b.GetDesignSettings()
b.SetCopperLayerCount(2)
ds.m_HoleClearance=mm(.25); ds.m_HoleToHoleMin=mm(.25); ds.m_CopperEdgeClearance=mm(.3); ds.m_MinClearance=mm(.15); ds.m_TrackMinWidth=mm(.15)
nets={}
for n in sorted({v for p in parts for v in p['nets'].values()}):
    ni=pn.NETINFO_ITEM(b,n); b.Add(ni); nets[n]=ni
tb=b.GetTitleBlock(); tb.SetTitle('faderunner assembled board'); tb.SetRevision('3'); tb.SetDate('2026-12-14'); b.SetTitleBlock(tb)
def line(x1,y1,x2,y2,l,w):
    s=pn.PCB_SHAPE(b,pn.SHAPE_T_SEGMENT); s.SetStart(V(x1,y1)); s.SetEnd(V(x2,y2)); s.SetLayer(l); s.SetWidth(mm(w)); b.Add(s)
def arc(cx,cy,sx,sy,ang):
    s=pn.PCB_SHAPE(b,pn.SHAPE_T_ARC); s.SetCenter(V(cx,cy)); s.SetStart(V(sx,sy)); s.SetArcAngleAndEnd(pn.EDA_ANGLE(ang,pn.DEGREES_T)); s.SetLayer(pn.Edge_Cuts); s.SetWidth(mm(.1)); b.Add(s)
W,H=place.W,place.H; r=2
E=pn.Edge_Cuts
line(r,0,W-r,0,E,.1); line(W,r,W,H-r,E,.1); line(W-r,H,r,H,E,.1); line(0,H-r,0,r,E,.1)
arc(r,r,0,r,90); arc(W-r,r,W-r,0,90); arc(W-r,H-r,W,H-r,90); arc(r,H-r,r,H,90)
fps={}
for p in parts:
    l,n=p['fp'].split(':'); d=(HW+'faderunner.pretty') if l=='faderunner' else LIB+l+'.pretty'
    f=pn.FootprintLoad(d,n); assert f,p['fp']
    f.SetFPID(pn.LIB_ID(l,n)); f.SetReference(p['ref']); f.SetValue(p['val'])
    x,y,a=place.P[p['ref']]
    b.Add(f); f.SetPosition(V(x,y)); f.SetOrientationDegrees(a)
    f.SetPath(pn.KIID_PATH(p['path'])); f.SetSheetname(p['sheet']); f.SetSheetfile(p['sheetfile'])
    f.SetField('LCSC',p['lcsc']); f.SetField('Assembly',{'JLC':'JLCPCB','Owner':'Owner','none':'None'}[p['asm']])
    for fl in f.GetFields():
        if fl.GetName() in('LCSC','Assembly','Datasheet','Description'): fl.SetVisible(False)
    if p['asm']!='JLC': f.SetExcludedFromPosFiles(True)
    f.SetExcludedFromBOM(p['asm']=='none')
    if p['dnp']: f.SetDNP(True)
    for pad in f.Pads():
        k=pad.GetNumber()
        if k in p['nets'] and not p['nets'][k].startswith('unconnected') : pad.SetNet(nets[p['nets'][k]])
        elif k in p['nets']: pad.SetNet(nets[p['nets'][k]])
    f.Reference().SetTextSize(pn.VECTOR2I(mm(.7),mm(.7))); f.Reference().SetTextThickness(mm(.12))
    f.Value().SetVisible(False)
    fps[p['ref']]=f
# zones
def zone(net,layer,polys,prio,name,clr=.2,conn=pn.ZONE_CONNECTION_FULL,minw=.2):
    z=pn.ZONE(b); z.SetLayer(layer); z.SetNet(nets[net]); o=z.Outline()
    for pts in polys:
        q=pn.SHAPE_POLY_SET(); q.NewOutline()
        for x,y in pts: q.Append(mm(x+OX),mm(y+OY))
        o.BooleanAdd(q)
    assert o.OutlineCount()==1,(name,o.OutlineCount())
    z.SetAssignedPriority(prio); z.SetZoneName(name); z.SetLocalClearance(mm(clr)); z.SetPadConnection(conn); z.SetMinThickness(mm(minw))
    z.SetThermalReliefGap(mm(.25)); z.SetThermalReliefSpokeWidth(mm(.35)); z.SetIslandRemovalMode(pn.ISLAND_REMOVAL_MODE_ALWAYS)
    b.Add(z); return z
F,Bk=pn.F_Cu,pn.B_Cu
k_=.5; full=[(1.3,k_),(W-1.3,k_),(W-k_,1.3),(W-k_,H-1.3),(W-1.3,H-k_),(1.3,H-k_),(k_,H-1.3),(k_,1.3)]
zone('GND',Bk,[full],0,'GND plane',clr=.25,conn=pn.ZONE_CONNECTION_THERMAL); zone('GND',F,[full],0,'GND top',clr=.25,conn=pn.ZONE_CONNECTION_THERMAL)
for z in place.ZONES: zone(nm.get(z[0],z[0]),F if z[1]=='F' else Bk,z[2],z[3],z[4],clr=z[5] if len(z)>5 else .2)
# silkscreen
def text(t,x,y,size=1.0,rot=0,just='c',layer=pn.F_SilkS,bold=False):
    s=pn.PCB_TEXT(b); s.SetText(t); s.SetPosition(V(x,y)); s.SetLayer(layer); s.SetTextSize(pn.VECTOR2I(mm(size),mm(size))); s.SetTextThickness(mm(max(.15,size*.16 if not bold else size*.2)))
    s.SetTextAngleDegrees(rot); s.SetHorizJustify({'c':pn.GR_TEXT_H_ALIGN_CENTER,'l':pn.GR_TEXT_H_ALIGN_LEFT,'r':pn.GR_TEXT_H_ALIGN_RIGHT}[just]); b.Add(s)
for s_ in place.SOLID:
    r_,n_=s_.split(':')
    for pad in fps[r_].Pads():
        if pad.GetNumber()==n_: pad.SetLocalZoneConnection(pn.ZONE_CONNECTION_FULL)
for t in place.TEXTS:
    k=dict(t[3])
    if k.get('layer')=='B': k['layer']=pn.B_SilkS
    text(*t[:3],**k)
for l in place.SILK: line(*l,pn.F_SilkS,.2)
for t in place.TRACKS:   # (net, layer, width, [pts])
    n=nets[nm.get(t[0],t[0])]
    for a,c in zip(t[3],t[3][1:]):
        s=pn.PCB_TRACK(b); s.SetStart(V(*a)); s.SetEnd(V(*c)); s.SetWidth(mm(t[2])); s.SetLayer(F if t[1]=='F' else Bk); s.SetNet(n); s.SetLocked(True); b.Add(s)
for net,x,y,*k in place.VIAS:
    v=pn.PCB_VIA(b); v.SetPosition(V(x,y)); v.SetNet(nets[nm.get(net,net)]); d=k[0] if k else .6; v.SetWidth(mm(d)); v.SetDrill(mm(.3)); v.SetLocked(True); b.Add(v)
for t_ in b.GetDrawings():
    if t_.GetLayer()==pn.B_SilkS: t_.SetMirrored(True)
exec(open(B+'finish.py').read())
if os.path.exists(B+'out/routes.json') and 'noroutes' not in sys.argv:
    for k,net,l,w,x1,y1,x2,y2 in json.load(open(B+'out/routes.json')):
        if k=='v':
            v=pn.PCB_VIA(b); v.SetPosition(V(x1,y1)); v.SetWidth(mm(w)); v.SetDrill(mm(l)); v.SetNet(nets[net]); b.Add(v)
        else:
            s=pn.PCB_TRACK(b); s.SetStart(V(x1,y1)); s.SetEnd(V(x2,y2)); s.SetWidth(mm(w)); s.SetLayer(F if l=='F' else Bk); s.SetNet(nets[net]); b.Add(s)
if os.path.exists(B+'out/routes.json'): exec(open(B+'stitch.py').read())
b.BuildConnectivity(); pn.ZONE_FILLER(b).Fill(b.Zones())
b.Save(out); print('saved',out,len(fps))
os._exit(0)
