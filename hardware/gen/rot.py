# offset to add to KiCad rotation for JLCPCB, from EasyEDA pad positions (y down) vs KiCad pad positions (y down)
import re,math,json,os
G=os.path.dirname(os.path.abspath(__file__)).replace('\\','/')+'/'; HW=os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace('\\','/')+'/'
F="/mnt/c/Program Files/KiCad/10.0/share/kicad/footprints/"; L=HW+'faderunner.pretty/'
E={'C46046':('Package_QFP:LQFP-64_10x10mm_P0.5mm',{'1':(-3.75,5.7),'17':(5.7,3.75),'33':(3.75,-5.7),'49':(-5.7,-3.75)}),
'C86590':('Package_SO:Texas_HSOP-8-1EP_3.9x4.9mm_P1.27mm_ThermalVias',{'1':(-1.905,2.769),'4':(1.905,2.769),'5':(1.905,-2.769),'8':(-1.905,-2.769)}),
'C113659':('Package_SO:VSSOP-8_3x3mm_P0.65mm',{'1':(-.975,2.131),'4':(.975,2.131),'5':(.975,-2.131),'8':(-.975,-2.131)}),
'C435835':('Package_TO_SOT_SMD:SOT-223-3_TabPin2',{'1':(2.835,2.3),'3':(2.835,-2.3)}),
'C20917':('Package_TO_SOT_SMD:SOT-23',{'1':(1,.95),'2':(1,-.95),'3':(-1,0)}),'C15127':('Package_TO_SOT_SMD:SOT-23',{'1':(1.15,.95),'2':(1.15,-.95),'3':(-1.15,0)}),
# JLCPCB's placement model for this one is turned 90 degrees from its EasyEDA footprint: read off the order preview, 2026-12-14
'C22466350':('Package_TO_SOT_SMD:SOT-23',{'1':(-.95,1.12),'2':(.95,1.12),'3':(0,-1.12)}),
'C8678':('Diode_SMD:D_SMA',{'1':(-2.2,0),'2':(2.2,0)}),'C19077400':('Diode_SMD:D_SOD-123',{'1':(-1.635,0),'2':(1.635,0)}),
'C2297':('LED_SMD:LED_0805_2012Metric',{'2':(1.05,0),'1':(-1.05,0)}),'C2296':('LED_SMD:LED_0805_2012Metric',{'2':(1.05,0),'1':(-1.05,0)}),  # EasyEDA pin 1 = anode at +x; KiCad pad 1 = cathode
'C84256':('LED_SMD:LED_0805_2012Metric',{'1':(-1.1,0),'2':(1.1,0)}),
'C2765186':('faderunner:USB_C_SHOUHAN_TYPE-C-16PIN-2MD-073',{'A5':(-1.25,-2.375),'B5':(1.75,-2.375),'A8':(1.25,-2.375)}),
'C360734':('Inductor_SMD:L_TDK_VLS6045EX_VLS6045AF',{'1':(-2.5,0),'2':(2.5,0)})}
R={}
for c,(fp,pads) in E.items():
    l,n=fp.split(':'); t=open((L if l=='faderunner' else F+l+'.pretty/')+n+'.kicad_mod').read()
    K={}
    for m in re.finditer(r'\(pad "([^"]+)" smd \w+\s*\(at ([-\d.]+) ([-\d.]+)',t): K.setdefault(m.group(1),(float(m.group(2)),float(m.group(3))))
    best=[]
    for d in(0,90,180,270):
        a=math.radians(d); e=0
        for k,(x,y) in pads.items():
            X,Y=x*math.cos(a)+y*math.sin(a),-x*math.sin(a)+y*math.cos(a)   # CCW on screen, y down
            e+=math.hypot(X-K[k][0],Y-K[k][1])
        best.append((round(e/len(pads),2),d))
    best.sort(); R[c]=best[0][1]; print(c,n[:40],'offset',best[0][1],'residual',best[0][0],'next',best[1][0])
json.dump(R,open(G+'out/rot.json','w'))
