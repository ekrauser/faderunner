import re, uuid, math, os, sys, importlib
import parts
SYM="/mnt/c/Program Files/KiCad/10.0/share/kicad/symbols/"
OUT=os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace('\\','/')+'/'
NS=uuid.UUID('6f0c1a52-5d0e-4c1e-9a5e-0b7a2d1f4e10')
def U(*a): return str(uuid.uuid5(NS,'|'.join(map(str,a))))
G=2.54
# ---------- s-expression
def parse(t):
    tok=re.compile(r'\s*(?:(\()|(\))|"((?:[^"\\]|\\.)*)"|([^\s()"]+))')
    st=[[]]; i=0
    while i<len(t):
        m=tok.match(t,i)
        if not m: break
        i=m.end()
        if m.group(1): st.append([])
        elif m.group(2): x=st.pop(); st[-1].append(x)
        elif m.group(3) is not None: st[-1].append(('s',m.group(3)))
        else: st[-1].append(m.group(4))
    return st[0]
def dump(x,ind=0):
    if isinstance(x,tuple): return '"%s"'%x[1]
    if isinstance(x,str): return x
    if all(not isinstance(e,list) for e in x): return '('+' '.join(dump(e) for e in x)+')'
    s='('+' '.join(dump(e) for e in x if not isinstance(e,list))
    for e in x:
        if isinstance(e,list): s+='\n'+'\t'*(ind+1)+dump(e,ind+1)
    return s+'\n'+'\t'*ind+')'
_libs={}
def lib(name):
    if name not in _libs:
        t=parse(open(SYM+name+'.kicad_sym',encoding='utf-8').read())[0]
        _libs[name]={e[1][1]:e for e in t if isinstance(e,list) and e[0]=='symbol'}
    return _libs[name]
def getsym(full):
    l,n=full.split(':'); s=lib(l)[n]
    ext=[e for e in s if isinstance(e,list) and e[0]=='extends']
    if ext:
        base=lib(l)[ext[0][1][1]]; bn=base[1][1]
        props={e[1][1]:e for e in s if isinstance(e,list) and e[0]=='property'}
        new=['symbol',('s',full)]
        for e in base[2:]:
            if isinstance(e,list) and e[0]=='property':
                new.append(props.pop(e[1][1],e))
            elif isinstance(e,list) and e[0]=='symbol':
                new.append(['symbol',('s',e[1][1].replace(bn,n,1))]+e[2:])
            else: new.append(e)
        k=max(i for i,e in enumerate(new) if isinstance(e,list) and e[0]=='property')
        new[k+1:k+1]=list(props.values())
        return new
    return ['symbol',('s',full)]+s[2:]
def pins_of(sym):
    out=[]
    def walk(x):
        for e in x:
            if isinstance(e,list):
                if e[0]=='pin':
                    at=[q for q in e if isinstance(q,list) and q[0]=='at'][0]
                    num=[q for q in e if isinstance(q,list) and q[0]=='number'][0][1][1]
                    out.append((num,float(at[1]),float(at[2]),float(at[3])))
                elif e[0]=='symbol': walk(e)
    walk(sym); return out
def body_of(sym):
    xs=[];ys=[]
    def walk(x):
        for e in x:
            if isinstance(e,list):
                if e[0] in('start','end','mid','xy','center') and len(e)>=3: xs.append(float(e[1])); ys.append(float(e[2]))
                if e[0]!='property' and e[0]!='pin': walk(e)
    walk(sym)
    return (min(xs),min(ys),max(xs),max(ys)) if xs else (-1,-1,1,1)
def rot(x,y,a):
    a=math.radians(a); c,s=round(math.cos(a)),round(math.sin(a)); return x*c-y*s, x*s+y*c
POWER={'GND':'power:GND','+5V':'power:+5V','+3V3':'power:+3V3','+12V':'power:+12V','+3V3A':'power:+3.3VA'}
SHEETS=[('power','Power','power.kicad_sch'),('controller','Controller','controller.kicad_sch'),('motors','Motor drivers','motors.kicad_sch'),('headers','Headers','headers.kicad_sch')]
TITLE={'power':'Power: USB-C, boost, barrel jack','controller':'Controller, programming, touch','motors':'Motor drivers and button LEDs','headers':'Fader, display and button headers'}
ROOT=U('root')
def r3(v): return ('%.4f'%v).rstrip('0').rstrip('.')
def font(sz,bold=False,just=None,hide=False):
    f=['font',['size',r3(sz),r3(sz)]]
    if bold: f.append(['bold','yes'])
    e=['effects',f]
    if just: e.append(['justify']+just.split())
    if hide: e.append(['hide','yes'])
    return e
def build(sname):
    ps=[p for p in parts.P if p['sheet']==sname]
    inst=f"/{ROOT}/{U('sheet',sname)}"
    libs={}; items=[]; pinpos=[]; bodies=[]
    cnt=[0]
    def need(full):
        if full not in libs: libs[full]=getsym(full)
        return libs[full]
    for p in ps:
        sym=need(p['sym']); px,py=p['x']*G,p['y']*G
        b=body_of(sym); cs=[rot(x,y,p['rot']) for x in(b[0],b[2]) for y in(b[1],b[3])]
        bx=(px+min(c[0] for c in cs),py-max(c[1] for c in cs),px+max(c[0] for c in cs),py-min(c[1] for c in cs))
        p['bbox']=bx
        bodies.append((p['ref'],bx))
        seen={}
        for num,x,y,a in pins_of(sym):
            X,Y=rot(x,y,p['rot']); X,Y=px+X,py-Y
            dx,dy=rot(-math.cos(math.radians(a)),-math.sin(math.radians(a)),p['rot']); dx,dy=round(dx),round(-dy)
            if num not in p['nets']: raise SystemExit(f"{p['ref']} pin {num} has no net entry")
            net=p['nets'][num]; key=(round(X,3),round(Y,3))
            if key in seen:
                assert seen[key]==net,(p['ref'],num,net,seen[key]); continue
            seen[key]=net
            pinpos.append(dict(ref=p['ref'],num=num,net=net,x=key[0],y=key[1],dx=dx,dy=dy))
        assert not set(p['nets'])-{q[0] for q in pins_of(sym)},(p['ref'],p['nets'])
    wires=[]  # (x1,y1,x2,y2,net)
    def segs_conflict(x1,y1,x2,y2,net):
        a1,a2=sorted((x1,x2)); b1,b2=sorted((y1,y2)); e=0.01
        for q in pinpos:
            if q['net']!=net and a1-e<=q['x']<=a2+e and b1-e<=q['y']<=b2+e: return True
        for ref,(l,t,r,b) in bodies:
            if a2>l+0.3 and a1<r-0.3 and b2>t+0.3 and b1<b-0.3: return True
        for w in wires:
            if w[4]==net: continue
            c1,c2=sorted((w[0],w[2])); d1,d2=sorted((w[1],w[3]))
            if a1-e<=c2 and c1<=a2+e and b1-e<=d2 and d1<=b2+e: return True
        return False
    nets={}
    for q in pinpos:
        if q['net'] and q['net'] not in POWER: nets.setdefault(q['net'],[]).append(q)
    clusters=[]
    for net,qs in sorted(nets.items(),key=lambda kv:min(q['y'] for q in kv[1])):
        par=list(range(len(qs)))
        def f(i):
            while par[i]!=i: i=par[i]
            return i
        pairs=sorted((abs(a['x']-b['x'])+abs(a['y']-b['y']),i,j) for i,a in enumerate(qs) for j,b in enumerate(qs) if i<j)
        for d,i,j in pairs:
            if d>G*17 or f(i)==f(j): continue
            a,b=qs[i],qs[j]
            cand=[]
            if abs(a['x']-b['x'])<.01 or abs(a['y']-b['y'])<.01: cand=[[(a['x'],a['y']),(b['x'],b['y'])]]
            else:
                cand=[[(a['x'],a['y']),(b['x'],a['y']),(b['x'],b['y'])],[(a['x'],a['y']),(a['x'],b['y']),(b['x'],b['y'])]]
                for k in (1,2,3):
                    for s_,e_ in ((a,b),(b,a)):
                        if s_['dx']:
                            mx=s_['x']+s_['dx']*G*k
                            cand.append([(s_['x'],s_['y']),(mx,s_['y']),(mx,e_['y']),(e_['x'],e_['y'])])
            for c in cand:
                if all(not segs_conflict(*c[k],*c[k+1],net) for k in range(len(c)-1)):
                    for k in range(len(c)-1): wires.append((*c[k],*c[k+1],net))
                    par[f(i)]=f(j); break
        cl={}
        for i in range(len(qs)): cl.setdefault(f(i),[]).append(qs[i])
        clusters+= [(net,v) for v in cl.values()]
    labels=[]
    def busy(x,y,net):  # wire touching
        return any(w[4]==net and min(w[0],w[2])-.01<=x<=max(w[0],w[2])+.01 and min(w[1],w[3])-.01<=y<=max(w[1],w[3])+.01 for w in wires)
    single={n for n,v in NETSHEETS.items() if len(v)==1 and n not in U1NETS}
    for net,qs in clusters:
        ncl=sum(1 for n,_ in clusters if n==net)
        # choose the pin whose outward label box is free
        best=None
        L=len(net)*1.27*0.95+ (0 if net in single else 3.2)
        for q in sorted(qs,key=lambda q:(busy(q['x'],q['y'],net),q['dy']!=0)):
            for dx,dy in ((q['dx'],q['dy']),(1,0),(-1,0),(0,-1),(0,1)):
                if (dx,dy)==(-q['dx'],-q['dy']): continue
                for st in (1,2,3):
                    ex,ey=q['x']+dx*G*st,q['y']+dy*G*st
                    if segs_conflict(q['x'],q['y'],ex,ey,net): break
                    on=any(w[4]==net and min(w[0],w[2])-.01<=q['x']+dx*1.27<=max(w[0],w[2])+.01 and min(w[1],w[3])-.01<=q['y']+dy*1.27<=max(w[1],w[3])+.01 for w in wires)
                    if on: break
                    bx=(min(ex,ex+dx*L)-(1.2 if dy else 0),min(ey,ey+dy*L)-(1.2 if dx else 0),max(ex,ex+dx*L)+(1.2 if dy else 0),max(ey,ey+dy*L)+(1.2 if dx else 0))
                    hit=any(bx[2]>l and bx[0]<r and bx[3]>t and bx[1]<b for _,(l,t,r,b) in bodies)
                    hit|=any(o['net']!=net and bx[0]<=o['x']<=bx[2] and bx[1]<=o['y']<=bx[3] for o in pinpos)
                    hit|=any(bx[2]>l and bx[0]<r and bx[3]>t and bx[1]<b for (l,t,r,b) in [z[5] for z in labels])
                    hit|=any(bx[2]>min(w[0],w[2])-.1 and bx[0]<max(w[0],w[2])+.1 and bx[3]>min(w[1],w[3])-.1 and bx[1]<max(w[1],w[3])+.1 for w in wires)
                    if not hit: best=(q,dx,dy,ex,ey,bx); break
                if best: break
            if best: break
        if not best:
            print('  label crowded:',sname,net); q=qs[0]; dx,dy=q['dx'],q['dy']; ex,ey=q['x']+dx*G,q['y']+dy*G; best=(q,dx,dy,ex,ey,(ex,ey,ex,ey))
        q,dx,dy,ex,ey,bx=best
        wires.append((q['x'],q['y'],ex,ey,net)); labels.append((net,ex,ey,dx,dy,bx))
    # power symbols: merge pins of the same rail that sit on one line is left to the symbols themselves
    pw=0
    for q in pinpos:
        if q['net'] in POWER:
            full=POWER[q['net']]; need(full); pw+=1
            st=1 if q['dx'] else 0.5
            if q['ref']=='U1': U1N[q['dy']]=U1N.get(q['dy'],-1)+1; st=0.5+1.5*(U1N[q['dy']]%3)
            ex,ey=q['x']+q['dx']*G*st,q['y']+q['dy']*G*st
            wires.append((q['x'],q['y'],ex,ey,q['net']))
            up=(0,-1) if q['net']!='GND' else (0,1)
            d=(q['dx'],q['dy'])
            ang={(0,0):0}
            a=0
            for a in (0,90,180,270):
                v=(0,1) if q['net']!='GND' else (0,-1)   # symbol body direction, y up
                w=rot(v[0],v[1],a)
                if (round(w[0]),round(-w[1]))==d: break
            items.append(sym_inst(full,f'#PWR{SHEETNO[sname]}{pw:03d}',q['net'],ex,ey,a,inst,sname,power=True,d=d))
    for k,(net,x,y) in enumerate(FLAGS.get(sname,[])):
        need('power:PWR_FLAG'); need(POWER.get(net,'power:PWR_FLAG'))
        X,Y=x*G,y*G
        items.append(sym_inst('power:PWR_FLAG',f'#FLG{SHEETNO[sname]}{k:02d}','PWR_FLAG',X,Y,0,inst,sname,power=True,d=(0,-1)))
        if net in POWER:
            items.append(sym_inst(POWER[net],f'#PWR{SHEETNO[sname]}9{k:02d}',net,X,Y+G*(1),0 if net=='GND' else 180,inst,sname,power=True,d=(0,1)))
            wires.append((X,Y,X,Y+G,net))
        else:
            wires.append((X,Y,X,Y+G,net)); labels.append((net,X,Y+G,0,1,None))
    for p in ps: items.append(part_inst(p,inst))
    # no-connects
    for q in pinpos:
        if q['net'] is None: items.append(['no_connect',['at',r3(q['x']),r3(q['y'])],['uuid',('s',U(sname,'nc',q['ref'],q['num']))]])
    # wires + junctions
    uniq=[]
    for w in wires:
        if (w[0],w[1])!=(w[2],w[3]) and w not in uniq: uniq.append(w)
    wires2=[['wire',['pts',['xy',r3(w[0]),r3(w[1])],['xy',r3(w[2]),r3(w[3])]],['stroke',['width','0'],['type','default']],['uuid',('s',U(sname,'w',*w))]] for w in uniq]
    pts={}
    for w in uniq:
        for x,y in((w[0],w[1]),(w[2],w[3])): pts.setdefault((round(x,3),round(y,3)),[0,w[4]])[0]+=1
    for (x,y),v in pts.items():
        for w in uniq:
            if w[4]==v[1] and (round(w[0],3),round(w[1],3))!=(x,y) and (round(w[2],3),round(w[3],3))!=(x,y):
                if abs(w[0]-w[2])<.01 and abs(x-w[0])<.01 and min(w[1],w[3])<y<max(w[1],w[3]) or abs(w[1]-w[3])<.01 and abs(y-w[1])<.01 and min(w[0],w[2])<x<max(w[0],w[2]): v[0]+=2
        v[0]+=sum(1 for q in pinpos if abs(q['x']-x)<.01 and abs(q['y']-y)<.01)
    junc=[['junction',['at',r3(x),r3(y)],['diameter','0'],['color','0','0','0','0'],['uuid',('s',U(sname,'j',x,y))]] for (x,y),v in pts.items() if v[0]>=3]
    labs=[]
    for net,x,y,dx,dy,_ in labels:
        a={(1,0):0,(-1,0):180,(0,-1):90,(0,1):270}[(dx,dy)]; j='left' if a in(0,90) else 'right'
        if net in single: labs.append(['label',('s',net),['at',r3(x),r3(y),str(a)],font(1.27,just=j+' bottom'),['uuid',('s',U(sname,'l',net,x,y))]])
        else: labs.append(['global_label',('s',net),['shape','bidirectional' if net in('USB_DP','USB_DM') else 'passive'],['at',r3(x),r3(y),str(a)],['fields_autoplaced','yes'],font(1.27,just=j),['uuid',('s',U(sname,'g',net,x,y))]])
    gfx=[]
    for s_,x1,y1,x2,y2 in parts.BOX:
        if s_==sname: gfx.append(['rectangle',['start',r3(x1*G),r3(y1*G)],['end',r3(x2*G),r3(y2*G)],['stroke',['width','0.15'],['type','dash']],['fill',['type','none']],['uuid',('s',U(sname,'box',x1,y1))]])
    for s_,x,y,t,sz,b in parts.TEXT:
        if s_==sname: gfx.append(['text',('s',t),['exclude_from_sim','no'],['at',r3(x*G),r3(y*G),'0'],font(sz,b,'left'),['uuid',('s',U(sname,'t',x,y))]])
    doc=['kicad_sch',['version','20250114'],['generator',('s','eeschema')],['generator_version',('s','9.0')],['uuid',('s',U('file',sname))],['paper',('s','A3')],
      ['title_block',['title',('s','faderunner: '+TITLE[sname])],['date',('s','2026-12-14')],['rev',('s','3')]],
      ['lib_symbols']+list(libs.values())]+gfx+junc+wires2+labs+items
    return doc
def prop(n,v,x,y,a=0,hide=False,sz=1.27,just=None): return ['property',('s',n),('s',v),['at',r3(x),r3(y),str(a)],font(sz,just=just,hide=hide)]
def sym_inst(full,ref,val,x,y,a,inst,sname,power=False,d=(0,1)):
    vx,vy=x+d[0]*4.6,y+d[1]*3.6
    just=None
    if d[0]: vx=x+d[0]*(3.0+len(val)*0.65)
    e=['symbol',['lib_id',('s',full)],['at',r3(x),r3(y),str(a)],['unit','1'],['exclude_from_sim','no'],['in_bom','yes'],['on_board','yes'],['dnp','no'],['uuid',('s',U(sname,ref))],
       prop('Reference',ref,x,y,hide=True),prop('Value',val,vx,vy,90 if a in(90,270) else 0),prop('Footprint','',x,y,hide=True),prop('Datasheet','',x,y,hide=True),prop('Description','',x,y,hide=True),
       ['pin',('s','1'),['uuid',('s',U(sname,ref,'p'))]],['instances',['project',('s','faderunner'),['path',('s',inst),['reference',('s',ref)],['unit','1']]]]]
    return e
def part_inst(p,inst):
    x,y=p['x']*G,p['y']*G; l,t,r,b=p['bbox']; a=p['rot']
    pins=pins_of(getsym(p['sym'])); fa=90 if a in(90,270) else 0
    pp=[rot(q[1],q[2],a) for q in pins]; vertical=len(pins)==2 and abs(pp[0][0]-pp[1][0])<.1 and not p['ref'].startswith(('J','SW'))
    if p['ref'].startswith('TP'): rp=(x,t-3.2); vp=(x,t-1.2); j=None
    elif p['sym'].startswith(('Connector_Generic','Connector:Barrel','Connector:USB')): rp=((l+r)/2,t-3.2); vp=((l+r)/2,t-1.2); j=None
    elif p['sym'].startswith(('Transistor',)): rp=(r+1.3,y-1.3) if a==0 else (l-1.3,y-1.3); vp=(rp[0],y+1.1); j='left'
    elif p['ref']=='U1': rp=(l,t-3.4); vp=(l,t-1.3); j='left'
    elif p['ref'].startswith('U'): rp=(r-6,t-1.3) ; vp=(r-6,b+1.6); j='left'
    elif p['sym']=='Diode:BAT54C': rp=(l-2,t-1.2); vp=(r+1,t-1.2); j=None
    elif vertical: w=max(r-x,1.2); rp=(x+w+.9,y-1.1); vp=(x+w+.9,y+1.1); j='right' if a==90 else 'left'
    else: rp=((l+r)/2,t-1.2); vp=((l+r)/2,b+1.4); j=None
    # text angle follows symbol rotation in KiCad: store 90 so it reads horizontally on a 90/270 symbol
    fp=p['fp']; own={'JLC':'JLCPCB','Owner':'Owner','none':'None'}[p['asm']]
    tht=p['asm']!='JLC'
    e=['symbol',['lib_id',('s',p['sym'])],['at',r3(x),r3(y),str(a)],['unit','1'],['exclude_from_sim','no'],['in_bom','no' if p['asm']=='none' else 'yes'],['on_board','yes'],['dnp','yes' if p['dnp'] else 'no'],['uuid',('s',U('part',p['ref']))],
      prop('Reference',p['ref'],*rp,fa,just=j),prop('Value',p['val'],*vp,fa,just=j),prop('Footprint',fp,x,y,hide=True),prop('Datasheet','~',x,y,hide=True),prop('Description','',x,y,hide=True),
      prop('LCSC',p['lcsc'],x,y,hide=True),prop('Assembly',own,x,y,hide=True)]
    for q in pins: e.append(['pin',('s',q[0]),['uuid',('s',U('part',p['ref'],q[0]))]])
    e.append(['instances',['project',('s','faderunner'),['path',('s',inst),['reference',('s',p['ref'])],['unit','1']]]])
    return e
U1N={}
SHEETNO={s[0]:i+1 for i,s in enumerate(SHEETS)}
NETSHEETS={}
for p in parts.P:
    for n in p['nets'].values():
        if n: NETSHEETS.setdefault(n,set()).add(p['sheet'])
U1NETS={n for p in parts.P if p['ref']=='U1' for n in p['nets'].values() if n}
FLAGS={'power':[('GND',144,58),('+5V',148,58),('VBST_IN',152,58),('+3V3A',156,58)]}
FLAGS['power']=[('GND',142,66),('+5V',146,66),('VBST_IN',150,66),('+3V3A',154,66),('+12V',138,66)]
def main():
    os.makedirs(OUT,exist_ok=True)
    for s,_,fn in SHEETS:
        open(OUT+fn,'w',encoding='utf-8').write(dump(build(s))+'\n')
    sh=[]
    for i,(s,nm,fn) in enumerate(SHEETS):
        x=(15+40*(i%2))*G; y=(30+25*(i//2))*G
        sh.append(['sheet',['at',r3(x),r3(y)],['size',r3(32*G),r3(16*G)],['exclude_from_sim','no'],['in_bom','yes'],['on_board','yes'],['dnp','no'],['fields_autoplaced','yes'],['stroke',['width','0.15'],['type','solid']],['fill',['color','0','0','0','0.0000']],['uuid',('s',U('sheet',s))],
          prop('Sheetname',nm,x,y-0.8,sz=2,just='left bottom'),prop('Sheetfile',fn,x,y+16*G+0.8,just='left top'),
          ['instances',['project',('s','faderunner'),['path',('s','/'+ROOT),['page',('s',str(i+2))]]]]])
    notes=["faderunner assembled board, revision 3. The specification is docs/pcb.md.",
      "All sheets share nets by global label. JLCPCB places every surface-mount part (field Assembly = JLCPCB, part number in field LCSC).",
      "The owner solders the parts marked Assembly = Owner: barrel jack, two polyfuses, the electrolytic and the pin headers.",
      "Parts marked not fitted are spare pads for fault finding."]
    tx=[['text',('s',t),['exclude_from_sim','no'],['at',r3(15*G),r3((12+3*i)*G),'0'],font(2.2 if i==0 else 1.8,i==0,'left'),['uuid',('s',U('rt',i))]] for i,t in enumerate(notes)]
    root=['kicad_sch',['version','20250114'],['generator',('s','eeschema')],['generator_version',('s','9.0')],['uuid',('s',ROOT)],['paper',('s','A3')],['title_block',['title',('s','faderunner assembled board')],['date',('s','2026-12-14')],['rev',('s','3')]],['lib_symbols']]+tx+sh+[['sheet_instances',['path',('s','/'),['page',('s','1')]]]]
    open(OUT+'faderunner.kicad_sch','w',encoding='utf-8').write(dump(root)+'\n')
main()
