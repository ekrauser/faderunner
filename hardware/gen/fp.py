import os
HW=os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace('\\','/')+'/'; D=HW+'faderunner.pretty/'; os.makedirs(D,exist_ok=True)
def line(x1,y1,x2,y2,l='F.SilkS',w=0.12): return f'\t(fp_line (start {x1} {y1}) (end {x2} {y2}) (stroke (width {w}) (type solid)) (layer "{l}"))\n'
def rect(x1,y1,x2,y2,l,w=0.05): return f'\t(fp_rect (start {x1} {y1}) (end {x2} {y2}) (stroke (width {w}) (type solid)) (fill no) (layer "{l}"))\n'
def circ(x,y,r,l='F.SilkS',w=0.12): return f'\t(fp_circle (center {x} {y}) (end {x+r} {y}) (stroke (width {w}) (type solid)) (fill no) (layer "{l}"))\n'
def th(n,x,y,sx,sy,d,shape='oval',d2=None):
    dr=f'(drill oval {d} {d2})' if d2 else f'(drill {d})'
    return f'\t(pad "{n}" thru_hole {shape} (at {x} {y}) (size {sx} {sy}) {dr} (layers "*.Cu" "*.Mask"))\n'
def smd(n,x,y,sx,sy,shape='rect',layers='"F.Cu" "F.Mask" "F.Paste"',extra=''): return f'\t(pad "{n}" smd {shape} (at {x} {y}) (size {sx} {sy}) (layers {layers}){extra})\n'
def npth(x,y,d): return f'\t(pad "" np_thru_hole circle (at {x} {y}) (size {d} {d}) (drill {d}) (layers "*.Cu" "*.Mask"))\n'
def fp(name,descr,body,refy,valy,attr='through_hole',model=None):
    m=f'\t(model "{model}" (offset (xyz 0 0 0)) (scale (xyz 1 1 1)) (rotate (xyz 0 0 0)))\n' if model else ''
    t=f'''(footprint "{name}"
\t(version 20241229)
\t(generator "pcbnew")
\t(layer "F.Cu")
\t(descr "{descr}")
\t(property "Reference" "REF**" (at 0 {refy} 0) (layer "F.SilkS") (effects (font (size 0.8 0.8) (thickness 0.13))))
\t(property "Value" "{name}" (at 0 {valy} 0) (layer "F.Fab") (effects (font (size 0.8 0.8) (thickness 0.13))))
\t(attr {attr})
{body}{m})
'''
    open(D+name+'.kicad_mod','w').write(t)
# USB-C SHOU HAN TYPE-C 16PIN 2MD(073), C2765186. Pads from the EasyEDA part, holes from the drawing. Mouth faces +y; board edge at y=+3.97 leaves the shell 1 mm proud.
b=''
pads={'A1':(-3.2,.55),'A4':(-2.4,.55),'A5':(-1.25,.3),'A6':(-.25,.3),'A7':(.25,.3),'A8':(1.25,.3),'B1':(3.2,.55),'B4':(2.4,.55),'B5':(1.75,.3),'B6':(.75,.3),'B7':(-.75,.3),'B8':(-1.75,.3)}
for n,(x,w) in pads.items(): b+=smd(n,x,-2.4,w,1.05)
for n,x in (('B12',-3.2),('B9',-2.4),('A12',3.2),('A9',2.4)): b+=smd(n,x,-2.4,.55,1.05)
for x in (-4.325,4.325): b+=th('SH',x,-1.825,1.1,1.9,.6,d2=1.3)+th('SH',x,2.375,1.2,1.6,.6,d2=1.0)
for x in (-2.89,2.89): b+=npth(x,-1.305,.65)
b+=line(-4.6,.9,-4.6,-.6)+line(4.6,.9,4.6,-.6)
b+=rect(-4.47,-2.37,4.47,4.975,'F.Fab',.1)+line(-5,3.97,5,3.97,'Dwgs.User',.05)+rect(-5.2,-3.2,5.2,5.25,'F.CrtYd')
b+='\t(fp_text user "PCB edge" (at 0 3.4 0) (layer "Dwgs.User") (effects (font (size 0.5 0.5) (thickness 0.08))))\n'
fp('USB_C_SHOUHAN_TYPE-C-16PIN-2MD-073','USB-C 16-pin receptacle, SHOU HAN TYPE-C 16PIN 2MD(073), LCSC C2765186, from the maker drawing',b,-4.2,6.2,'smd')
# Barrel jack XKB DC-005-5A-2.0, C381116. Front face at x=0, mouth faces -x. Drawing: 3 slots 1.0x3.5; 2 at 7.7, 3 at 10.6/4.7, 1 at 13.6
b=th('1',13.6,0,1.9,4.4,1.0,d2=3.5)+th('2',7.7,0,1.9,4.4,1.0,d2=3.5)+th('3',10.6,4.7,4.4,1.9,3.5,d2=1.0)
b+=line(0,-4.6,14.1,-4.6)+line(0,-4.6,0,4.6)+line(0,4.6,8.1,4.6)+line(14.1,-4.6,14.1,-2.5)+line(13.1,4.6,14.1,4.6)+line(14.1,4.6,14.1,2.5)+line(3.4,-4.6,3.4,4.6)
b+=rect(0,-4.5,14.0,4.5,'F.Fab',.1)+rect(-.25,-4.75,14.8,5.9,'F.CrtYd')
fp('BarrelJack_XKB_DC-005-5A-2.0','Barrel jack 5.5x2.0 mm pin, Same Sky PJ-002AH, drawn from XKB DC-005-5A-2.0 (pins within 0.1 mm), pin 1 centre, 2 sleeve, 3 switch',b,-5.6,6.9)
# radial PTC: 5.1 +/-0.75 lead pitch, 0.5 mm leads, 3.0 mm thick, up to 9.2 mm wide
b=th('1',-2.5,-.6,1.8,1.8,1.0,'circle')+th('2',2.5,.6,1.8,1.8,1.0,'circle')+rect(-4.7,-1.6,4.7,1.6,'F.SilkS',.12)+rect(-4.6,-1.5,4.6,1.5,'F.Fab',.1)+rect(-4.95,-1.85,4.95,1.85,'F.CrtYd')
fp('Fuse_PTC_Radial_P5.1mm','Radial polyfuse, 5.1 mm lead pitch, 0.5 mm leads, Bourns MF-R160 (body 10.2 x 3.0 mm) and MF-R050',b,-2.6,2.7)
# pin headers: pin 1 at origin, going +y; courtyard one housing position
for n in (2,3,4,5,9):
    h=2.54*(n-1); b=''
    for i in range(n): b+=th(str(i+1),0,round(2.54*i,2),1.7,1.7,1.0,'rect' if i==0 else 'oval')
    b+=rect(-1.33,-1.33,1.33,round(h+1.33,2),'F.SilkS',.12)+rect(-1.27,-1.27,1.27,round(h+1.27,2),'F.Fab',.1)+rect(-1.5,-1.5,1.5,round(h+1.5,2),'F.CrtYd')
    b+=f'\t(fp_poly (pts (xy -1.95 -0.45) (xy -1.5 0) (xy -1.95 0.45)) (stroke (width 0.12) (type solid)) (fill solid) (layer "F.SilkS"))\n'
    fp(f'Header_1x{n:02d}',f'Pin header 1x{n}, 2.54 mm, straight, 1.0 mm holes',b,-2.3,round(h+2.4,2),
       model='${KICAD10_3DMODEL_DIR}/Connector_PinHeader_2.54mm.3dshapes/'+f'PinHeader_1x{n:02d}_P2.54mm_Vertical.step')
# boost output link: two pads joined by a 1 mm neck that a knife can cut
b=smd('1',-1.4,0,1.6,2.5,layers='"F.Cu" "F.Mask"')+smd('2',1.4,0,1.6,2.5,layers='"F.Cu" "F.Mask"')
b+='\t(fp_poly (pts (xy -0.7 -0.6) (xy 0.7 -0.6) (xy 0.7 0.6) (xy -0.7 0.6)) (stroke (width 0) (type solid)) (fill solid) (layer "F.Cu"))\n'
b+=rect(-2.4,-1.5,2.4,1.5,'F.SilkS',.12)+rect(-2.5,-1.6,2.5,1.6,'F.CrtYd')
b+='\t(net_tie_pad_groups "1, 2")\n'
fp('SolderLink_Wide','Link between two pads, cut the neck to open, bridge with solder to close',b,-2.2,2.4,'smd exclude_from_pos_files exclude_from_bom allow_soldermask_bridges')
open(HW+'fp-lib-table','w').write('(fp_lib_table\n  (version 7)\n  (lib (name "faderunner")(type "KiCad")(uri "${KIPRJMOD}/faderunner.pretty")(options "")(descr "Parts drawn from maker drawings"))\n)\n')
