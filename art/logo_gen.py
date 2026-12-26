"""Draws the logo, the wordmark, the README lockup, the Windows icons and the brand palette, from the
motifs of the board's back silkscreen (hardware/gen/art_gen.py): the banded setting sun and the
skyline whose towers are faders.
Run: uv run --with skia-pathops --with resvg-py --with pillow python art/logo_gen.py [preview folder]
Writes art/*.svg, app/Faderunner.App/BrandArt.cs and app/Faderunner.App/Assets/*.ico, then runs
oled_gen.py for the screens' art: one command rebuilds everything. The board's own art is not touched.

SIZES is the drawing. Each icon size has its own row in that size's own pixels, so every straight
edge falls on a pixel boundary; only curves and slopes are antialiased. Every shape comes out as a
closed path of M, L, C and Z in absolute coordinates, with nothing masked or stroked."""
import io,struct,sys
from pathlib import Path
from PIL import Image
import pathops,resvg_py
import oled_gen
ART=Path(__file__).resolve().parent; APP=ART.parent/'app/Faderunner.App'; ASSETS=APP/'Assets'
# ---- palette: name -> (hex, what it is for)
PALETTE={
 'SunHigh':('#ffc04a','top of the sun: the light end of the gradient'),
 'Sun':('#ffa826','the accent, and the sun where only one colour can be used'),
 'Ember':('#ff5c35','foot of the sun: the deep end of the gradient; alerts on a dark ground'),
 'EmberDeep':('#b83a14','the accent for text and thin lines on a light ground'),
 'NightDeep':('#0a0f16','dark: lower end of the ground gradient'),
 'Night':('#101820','dark: the ground. Light: text and faders'),
 'NightHigh':('#1c2a38','dark: upper end of the ground gradient, raised surfaces'),
 'Steel':('#2f4152','dark: borders, idle slots'),
 'Slate':('#73808c','scale ticks, rain and other marks that are not text; the sun with no device'),
 'Ash':('#b9c0c6','dark: secondary text; the faders with no device'),
 'Paper':('#f4f1e8','dark: text and faders. Light: the ground'),
 'PaperHigh':('#fffdf7','light: raised surfaces'),
 'Sand':('#d8d2c2','light: borders, idle slots'),
 'Smoke':('#55616c','light: secondary text'),
}
C={k:v[0] for k,v in PALETTE.items()}
# round: tile corner. sun: cx, cy, r. bands: (y, height) cut out of the sun. slot: width.
# towers: x, width, top, crown step, cap y. cap: height, height of the line across it, inset from the tower.
# base: where the slots end. street: y, height, x from, x to.
SIZES={
 16:dict(round=3,sun=(8.5,8,6.5),bands=[(9,1),(11,1),(13,2)],towers=[(2,3,7,None,9),(7,3,3,None,4),(12,3,8,None,11)],slot=1,cap=(2,0,0),base=14,street=None),
 20:dict(round=4,sun=(10.5,10,8.5),bands=[(11,1),(13,1),(15,1),(17,1)],towers=[(2,5,9,None,11),(8,5,4,None,6),(14,5,10,None,13)],slot=1,cap=(3,1,0),base=17,street=None),
 24:dict(round=5,sun=(12.5,11.5,10.5),bands=[(12,1),(14,1),(16,1),(18,1),(20,3)],towers=[(3,5,10,None,13),(10,5,5,None,8),(17,5,12,None,16)],slot=1,cap=(3,1,0),base=21,street=None),
 32:dict(round=6,sun=(16.5,14.5,13.5),bands=[(16,1),(18,1),(20,1),(22,1),(24,2)],towers=[(4,7,12,'step',17),(13,7,7,'dome',10),(22,7,15,'slope',21)],slot=1,cap=(5,1,1),base=26,street=(27,1,3,30)),
 40:dict(round=8,sun=(20.5,18,17),bands=[(20,1),(23,1),(26,2),(29,2),(33,2)],towers=[(7,7,15,'step',22),(17,7,8,'dome',12),(27,7,19,'slope',27)],slot=1,cap=(5,1,1),base=33,street=(34,1,4,37)),
 48:dict(round=9,sun=(24.5,21.5,20.5),bands=[(24,1),(27,1),(30,2),(34,2),(38,3)],towers=[(8,9,18,'step',27),(20,9,10,'dome',15),(32,9,23,'slope',32)],slot=1,cap=(5,1,1),base=40,street=(41,1,4,45)),
 64:dict(round=12,sun=(32,28,26),bands=[(32,1),(36,2),(41,2),(46,3)],towers=[(11,10,24,'step',36),(27,10,13,'dome',20),(43,10,31,'slope',43)],slot=2,cap=(7,1,1),base=53,street=(55,2,5,59)),
 256:dict(round=48,sun=(128,112,102),bands=[(126,5),(143,7),(161,9),(180,11),(200,12)],towers=[(44,44,96,'step',142),(106,44,50,'dome',80),(168,44,126,'slope',166)],slot=8,cap=(30,4,4),base=210,street=(219,6,20,236)),
}
TICKS=dict(x=5,w=7,h=3,step=12)          # 256 only: the scale beside each slot, from the tower's edge
RAIN=[(24,60),(12,118),(42,18),(216,20),(243,76),(243,140),(22,182),(238,190)]    # 256 only
def path(*polys):
    p=pathops.Path(); n=p.getPen()
    for q in polys:
        n.moveTo(q[0])
        for a in q[1:]: n.lineTo(a)
        n.closePath()
    return p
def rect(x,y,w,h): return path([(x,y),(x+w,y),(x+w,y+h),(x,y+h)])
def rounded(x,y,w,h,r):
    p=pathops.Path(); n=p.getPen(); k=r*(1-.5522847)
    n.moveTo((x+r,y)); n.lineTo((x+w-r,y)); n.curveTo((x+w-k,y),(x+w,y+k),(x+w,y+r)); n.lineTo((x+w,y+h-r)); n.curveTo((x+w,y+h-k),(x+w-k,y+h),(x+w-r,y+h))
    n.lineTo((x+r,y+h)); n.curveTo((x+k,y+h),(x,y+h-k),(x,y+h-r)); n.lineTo((x,y+r)); n.curveTo((x,y+k),(x+k,y),(x+r,y)); n.closePath()
    return p
def disc(cx,cy,r): return rounded(cx-r,cy-r,2*r,2*r,r)
def union(ps):
    o=pathops.Path()
    for p in ps: o=pathops.op(o,p,pathops.PathOp.UNION)
    return o
def cut(a,b): return pathops.op(a,b,pathops.PathOp.DIFFERENCE)
def both(a,b): return pathops.op(a,b,pathops.PathOp.INTERSECTION)
def data(p,dx=0,dy=0,k=1):
    num=lambda v:f'{round(v,2):g}'; o=''
    for verb,pts in p.segments:
        o+={'moveTo':'M','lineTo':'L','curveTo':'C','closePath':'Z'}[verb]+' '.join(num(x*k+dx)+','+num(y*k+dy) for x,y in pts)
    return o
# ---- the mark
def tower(n,x,w,top,crown,_cap):
    o=[rect(x,top,w,n-top)]; s=max(1,round(w/7))
    if crown=='step': o+=[rect(x+s,top-s,w-2*s,s),rect(x+2*s,top-2*s,w-4*s,s)]
    if crown=='dome': o.append(disc(x+w/2,top,w/2))
    if crown=='slope': o.append(path([(x,top),(x+w,top),(x+w,top-w*.4)]))
    return union(o)
def mark(n,down=False):
    """Its three layers, none over another: the sun with bands and towers cut out, the faders, the scale."""
    p=SIZES[n]; ch,cl,inset=p['cap']; sw=p['slot']; ink=[]; scale=[]
    sun=cut(disc(*p['sun']),union([rect(0,y,n,h) for y,h in p['bands']]+[tower(n,*t) for t in p['towers']]))
    for x,w,top,crown,y in p['towers']:
        if down: y=p['base']-ch                # no device: every fader at the bottom
        g=0 if n<24 else max(1,round(n/50)); s0=top+(1 if n<64 else n//32); sx=x+(w-sw)/2
        if y-g>s0: ink.append(rect(sx,s0,sw,y-g-s0))
        if y+ch+g<p['base']: ink.append(rect(sx,y+ch+g,sw,p['base']-y-ch-g))
        a=(ch-cl)/2 if cl else ch
        ink+=[rect(x+inset,y,w-2*inset,a)]+([rect(x+inset,y+a+cl,w-2*inset,a)] if cl else [])
        if n==256:
            t=TICKS; q=p['base']-t['h']
            while q>=s0:
                if q+t['h']<=y-g or q>=y+ch+g: scale+=[rect(x+t['x'],q,t['w'],t['h']),rect(x+w-t['x']-t['w'],q,t['w'],t['h'])]
                q-=t['step']
    if p['street']: y,h,x0,x1=p['street']; ink.append(rect(x0,y,x1-x0,h))
    return sun,union(ink),union(scale)
# ---- the wordmark: the board's own block letters, centre lines on a 6 by 10 cell
G={'F':[[(0,10),(0,0),(6,0)],[(0,4.6),(4.8,4.6)]],'A':[[(0,10),(0,2.6),(2.6,0),(6,0),(6,10)],[(0,6),(6,6)]],'D':[[(0,0),(3.6,0),(6,2.4),(6,10),(0,10),(0,0)]],
 'E':[[(6,0),(0,0),(0,10),(6,10)],[(0,4.6),(4.8,4.6)]],'R':[[(0,10),(0,0),(6,0),(6,5),(0,5)]],'U':[[(0,0),(0,7.6),(2.4,10),(6,10),(6,0)]],'N':[[(0,10),(0,0),(3.4,0),(6,2.6),(6,10)]]}
PITCH,WEIGHT,HIGH=9.46,1.64,100              # HIGH: the wordmark's height in its own drawing
def word(text='FADERUNNER'):
    """Two layers: the letters down to the first scan cut, and the two slices under it."""
    o=[]
    for i,c in enumerate(text):
        for line in G[c]:
            closed=line[0]==line[-1]; p=pathops.Path(); n=p.getPen(); pts=[(x+i*PITCH,y) for x,y in (line[:-1] if closed else line)]
            n.moveTo(pts[0]); [n.lineTo(a) for a in pts[1:]]
            n.closePath() if closed else n.endPath()
            p.stroke(WEIGHT,pathops.LineCap.SQUARE_CAP,pathops.LineJoin.MITER_JOIN,4); p.simplify(); o.append(p)
        if c=='R': o.append(path([(x+i*PITCH,y) for x,y in((1.8,5),(3.75,5),(6.82,9.9),(6.82,10.82),(5.42,10.82))]))
    w=WEIGHT/2; W=(len(text)-1)*PITCH+6+2*w; k=HIGH/(10+2*w); g=union(o)
    place=lambda p:p.transform(k,0,0,k,w*k,w*k)
    return place(both(g,rect(-1,-1,W+2,7.07))),place(both(g,union([rect(-1,6.39,W+2,1.25),rect(-1,8.07,W+2,3)]))),W*k
# ---- SVG
def fill(d,c,extra=''): return f'<path fill="{c}" fill-rule="evenodd"{extra} d="{d}"/>'
def fade(uid,y0,y1,a,b): return f'<linearGradient id="{uid}" gradientUnits="userSpaceOnUse" x1="0" y1="{y0:g}" x2="0" y2="{y1:g}"><stop stop-color="{a}"/><stop offset="1" stop-color="{b}"/></linearGradient>'
def svg(w,h,*body): return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w:g} {h:g}" width="{w:g}" height="{h:g}">\n<title>Faderunner</title>\n'+'\n'.join(b for b in body if b)+'\n</svg>\n'
def sunfade(n): cx,cy,r=SIZES[n]['sun']; return cy-r*.55,cy+r*.8
def icon(n,on=True):
    """The mark on its night tile. On 256 it rains."""
    sun,ink,scale=mark(n,not on); d=[fade('sky',0,n,C['NightHigh'],C['NightDeep']),fade('sun',*sunfade(n),*((C['SunHigh'],C['Ember']) if on else (C['Slate'],C['Steel'])))]
    rain=''
    if n==256: rain=fill(data(union([path([(x,y),(x+3,y),(x-3,y+22),(x-6,y+22)]) for x,y in RAIN])),C['Slate'],' opacity=".55"')
    return svg(n,n,'<defs>'+''.join(d)+'</defs>',fill(data(rounded(0,0,n,n,SIZES[n]['round'])),'url(#sky)'),rain,
               fill(data(sun),'url(#sun)'),fill(data(scale),C['Slate']) if n==256 else '',fill(data(ink),C['Paper'] if on else C['Ash']))
def lockup(dark):
    sun,ink,scale=mark(256); top,low,w=word(); x,y=284,65; W=x+w+8; text=C['Paper'] if dark else C['Night']
    return svg(W,240,'<defs>'+fade('sun',*sunfade(256),C['SunHigh'],C['Ember'])+fade('low',y+HIGH*.6,y+HIGH,C['Sun'] if dark else C['Ember'],C['Ember'] if dark else C['EmberDeep'])+'</defs>',
               fill(data(sun),'url(#sun)'),fill(data(scale),C['Slate']),fill(data(ink),text),
               fill(data(top,x,y),text),fill(data(low,x,y),'url(#low)'),fill(data(rect(x,y+HIGH+15,w,4)),text)),W
def code():
    """The paths and the palette for the app's own windows."""
    sun,ink,scale=mark(256); top,low,w=word(); one=lambda *p:data(union(p)); y0,y1=sunfade(256)
    o=['// Written by art/logo_gen.py: change that, not this.','namespace Faderunner.App;','',
       '/// <summary>','/// The logo and the palette, for the app\'s own windows. A path is SVG path data with only M, L, C and Z,',
       '/// absolute, to be filled even-odd (WPF: Geometry.Parse; Windows Forms: FillMode.Alternate).','/// </summary>','internal static class BrandArt','{']
    def const(kind,name,val,doc): o.extend([f'    /// <summary>{doc}</summary>',f'    public const {kind} {name} = {val};',''])
    const('double','MarkSize','256','The mark\'s drawing is this many units square.')
    const('string','MarkMono',f'"{one(sun,ink)}"','The mark in one colour. The towers are holes that show the ground.')
    const('string','MarkSun',f'"{data(sun)}"','Colour mark, the sun: SunHigh at MarkSunTop to Ember at MarkSunFoot.')
    const('string','MarkFaders',f'"{data(ink)}"','Colour mark, the faders and the street: Paper on dark, Night on light.')
    const('string','MarkScale',f'"{data(scale)}"','Colour mark, the scale ticks: Slate. Leave out below about 96 pixels.')
    const('double','MarkSunTop',f'{y0:g}','Where the sun\'s gradient starts, in the mark\'s units.')
    const('double','MarkSunFoot',f'{y1:g}','Where the sun\'s gradient ends.')
    const('double','WordmarkWidth',f'{w:.2f}','The wordmark\'s drawing: this wide, WordmarkHeight high.')
    const('double','WordmarkHeight',f'{HIGH}','See WordmarkWidth.')
    const('string','WordmarkMono',f'"{one(top,low)}"','The wordmark in one colour.')
    const('string','WordmarkTop',f'"{data(top)}"','Colour wordmark, down to the first cut: Paper on dark, Night on light.')
    const('string','WordmarkSlices',f'"{data(low)}"','Colour wordmark, the slices under the cut: Sun to Ember on dark, Ember to EmberDeep on light.')
    for k,(v,doc) in PALETTE.items(): const('string',k,f'"{v}"',doc[0].upper()+doc[1:]+'.')
    return '\n'.join(o[:-1]+['}',''])
def contrast(a,b):
    def lum(h): return sum(w*(v/12.92 if v<=.04045 else ((v+.055)/1.055)**2.4) for w,v in zip((.2126,.7152,.0722),(int(h[i:i+2],16)/255 for i in(1,3,5))))
    x,y=sorted((lum(a),lum(b))); return (y+.05)/(x+.05)
def png(s,zoom=1): return Image.open(io.BytesIO(bytes(resvg_py.svg_to_bytes(svg_string=s,zoom=zoom)))).convert('RGBA')
def ico(path,images):
    """Bitmaps up to 64 px, PNG for 256: what every Windows icon reader takes."""
    blobs=[]
    for im in images:
        n=im.width; b=io.BytesIO()
        if n>=256: im.save(b,'PNG',optimize=True); blobs.append((n,b.getvalue())); continue
        flip=im.transpose(Image.Transpose.FLIP_TOP_BOTTOM); row=(n+31)//32*4
        mask=b''.join(int(''.join('1' if flip.getpixel((x,y))[3]==0 else '0' for x in range(n)).ljust(row*8,'0'),2).to_bytes(row,'big') for y in range(n))
        blobs.append((n,struct.pack('<IiiHHIIiiII',40,n,2*n,1,32,0,n*n*4+len(mask),0,0,0,0)+flip.tobytes('raw','BGRA')+mask))
    at=6+16*len(blobs); head=struct.pack('<HHH',0,1,len(blobs))
    for n,b in blobs: head+=struct.pack('<BBBBHHII',n%256,n%256,0,0,1,32,len(b),at); at+=len(b)
    path.write_bytes(head+b''.join(b for _,b in blobs))
if __name__=='__main__':
    preview=Path(sys.argv[1]) if len(sys.argv)>1 else None
    ASSETS.mkdir(exist_ok=True); sun,ink,scale=mark(256); top,low,w=word(); locks={}
    files={'mark':icon(256),'mark-mono':svg(256,256,fill(data(union([sun,ink])),C['Night'])),
           'wordmark-mono':svg(w,HIGH,fill(data(union([top,low])),C['Night']))}
    for name in('light','dark'): files['lockup-'+name],LW=lockup(name=='dark')
    for name,t in files.items(): (ART/f'{name}.svg').write_text(t)
    (APP/'BrandArt.cs').write_text(code())
    on=[png(icon(n)) for n in SIZES]; off=[png(icon(n,False)) for n in SIZES]
    ico(ASSETS/'faderunner.ico',on); ico(ASSETS/'faderunner-offline.ico',off)
    print(len(files),'SVG, BrandArt.cs and 2 icon files of',len(SIZES),'sizes'); oled_gen.main(preview)
    for a,b in(('Paper','Night'),('Ash','Night'),('Sun','Night'),('Ember','Night'),('Night','Paper'),('Smoke','Paper'),('EmberDeep','Paper')): print(f'contrast {a} on {b}: {contrast(C[a],C[b]):.1f}')
    if preview:
        im=Image.new('RGB',(1500,650),(128,128,128))
        for r,row in enumerate((on,off)):
            x=10
            for q in row[:-1]: z=q.resize((q.width*(192//q.width),)*2,0); im.paste(z,(x,10+r*210),z); x+=z.width+12
            for bg,x in(((243,243,243),10),((32,32,32),760)):     # as a taskbar shows them, light and dark, and doubled
                y=440+r*100; im.paste(bg,(x,y,x+730,y+90)); xx=x+8
                for q in row[:7]: im.paste(q,(xx,y+12),q); xx+=q.width+8
                for q in row[:4]: z=q.resize((q.width*2,)*2,0); im.paste(z,(xx,y+12),z); xx+=z.width+8
        im.save(preview/'icons.png'); png(files['mark'],4).save(preview/'mark-1024.png')
        im=Image.new('RGB',(round(LW),620),'#ffffff'); im.paste('#0d1117',(0,310,round(LW),620))
        for i,n in enumerate(('light','dark')):
            q=png(files['lockup-'+n]); im.paste(q,(0,i*310),q); z=q.resize((q.width//5,48),Image.LANCZOS); im.paste(z,(10,i*310+250),z)
        im.save(preview/'lockups.png')
