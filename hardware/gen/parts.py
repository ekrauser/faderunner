"""Circuit definition: every part, its LCSC code, footprint, nets, and schematic position.
Positions are in units of 2.54 mm on the named sheet."""
FP_R='Resistor_SMD:R_0603_1608Metric'; FP_C='Capacitor_SMD:C_0603_1608Metric'
FP_C12='Capacitor_SMD:C_1206_3216Metric'; FP_R12='Resistor_SMD:R_1206_3216Metric'
FP_LED='LED_SMD:LED_0805_2012Metric'; FP_23='Package_TO_SOT_SMD:SOT-23'
P=[]; TEXT=[]; BOX=[]
def add(sheet,ref,sym,val,fp,lcsc,x,y,rot,nets,asm='JLC',dnp=False):
    P.append(dict(sheet=sheet,ref=ref,sym=sym,val=val,fp=fp,lcsc=lcsc,x=x,y=y,rot=rot,
                  nets={str(k):v for k,v in nets.items()},asm=asm,dnp=dnp))
RV={'0.1':'C25334','220':'C22962','680':'C23228','1k':'C21190','4.7k':'C23162','5.1k':'C23186','10k':'C25804','27k':'C22967','100k':'C25803'}
def R(s,ref,v,x,y,a,b,rot=0):
    add(s,ref,'Device:R',v,FP_R12 if v=='0.1' else FP_R,RV[v],x,y,rot,{1:a,2:b})
CV={'10u 50V':('C13585',FP_C12),'10u 10V':('C19702',FP_C),'1u 50V':('C15849',FP_C),'0.1u 50V':('C14663',FP_C),'47n 50V':('C1622',FP_C)}
def C(s,ref,v,x,y,a,b='GND',rot=0):
    l,f=CV[v]; add(s,ref,'Device:C',v,f,l,x,y,rot,{1:a,2:b})
def TP(s,ref,net,x,y):
    add(s,ref,'Connector:TestPoint',net,'TestPoint:TestPoint_Pad_D1.5mm','',x,y,0,{1:net},asm='none')
def box(s,x1,y1,x2,y2,title,note=''):
    BOX.append((s,x1,y1,x2,y2)); TEXT.append((s,x1+0.6,y1+1.1,title,2.0,True))
    if note: TEXT.append((s,x1+0.6,y1+2.5,note,1.27,False))

# ------------------------------------------------------------------ POWER
S='power'
box(S,5,5,57,39,'USB-C input, 3.3 V','CC sense: PC5 reads half the live CC voltage. <0.33 V = 0.5 A port, 0.33-0.62 V = 1.5 A, above = 3 A.')
add(S,'J1','Connector:USB_C_Receptacle_USB2.0_16P','USB-C 16P','faderunner:USB_C_SHOUHAN_TYPE-C-16PIN-2MD-073','C2765186',12,20,0,
 {'A1':'GND','A12':'GND','B1':'GND','B12':'GND','SH':'GND','A4':'+5V','A9':'+5V','B4':'+5V','B9':'+5V','A5':'CC1','B5':'CC2','A6':'USB_DP','B6':'USB_DP','A7':'USB_DM','B7':'USB_DM','A8':None,'B8':None})
R(S,'R1','5.1k',28,17.5,'CC1','GND'); R(S,'R2','5.1k',23,18.5,'CC2','GND')
R(S,'R3','100k',33.5,16,'CC1','CC_SENSE',90); R(S,'R4','100k',33.5,20,'CC2','CC_SENSE',90)
C(S,'C1','0.1u 50V',37,21.5,'CC_SENSE')
add(S,'D2','Device:D_TVS','H5VL10B','Diode_SMD:D_SOD-882','C7420372',24,30.5,90,{1:'GND',2:'USB_DP'})
add(S,'D3','Device:D_TVS','H5VL10B','Diode_SMD:D_SOD-882','C7420372',30,30.5,90,{1:'GND',2:'USB_DM'})
add(S,'D1','Device:D_TVS','SMF6.5CA','Diode_SMD:D_SOD-123F','C19077501',36,30.5,90,{1:'GND',2:'+5V'})
C(S,'C2','10u 50V',42,30.5,'+5V')
add(S,'U2','Regulator_Linear:LD1117S33TR_SOT223','LDL1117S33R','Package_TO_SOT_SMD:SOT-223-3_TabPin2','C435835',47,12,0,{1:'GND',2:'+3V3',3:'+5V'})
C(S,'C3','10u 10V',53,13.5,'+3V3')
add(S,'FB1','Device:FerriteBead','600R@100MHz','Inductor_SMD:L_0603_1608Metric','C1002',44,24,0,{1:'+3V3',2:'+3V3A'})
C(S,'C4','1u 50V',53,24,'+3V3A')

box(S,60,5,160,39,'Boost 5 V to 12.5 V, with switch and precharge','Enable closes Q1 and starts U3 together. R9+R10 charge the rail to about 4.5 V first. Cut JP1 to run from the barrel only.')
add(S,'Q1','Transistor_FET:AO3401A','AO3401A',FP_23,'C15127',70,17,180,{1:'SW_GATE',2:'+5V',3:'VBST_IN'})
R(S,'R5','100k',76,12.5,'+5V','SW_GATE'); C(S,'C6','0.1u 50V',80,12.5,'+5V','SW_GATE')
R(S,'R6','10k',76,20.5,'SW_GATE','SW_PULL')
add(S,'Q2','Transistor_FET:AO3400A','AO3400A',FP_23,'C20917',75,29,0,{1:'EN',2:'GND',3:'SW_PULL'})
R(S,'R7','1k',64.5,33,'BOOST_EN','EN',90); R(S,'R8','10k',68,35.5,'EN','GND')
R(S,'R9','220',86,12.5,'+5V','PRECHG'); R(S,'R10','220',86,18.5,'PRECHG','VBST_IN')
C(S,'C7','10u 50V',91,22,'VBST_IN'); C(S,'C8','10u 50V',96,22,'VBST_IN'); C(S,'C9','1u 50V',101,22,'VBST_IN')
add(S,'L1','Device:L','10uH 3.4A','Inductor_SMD:L_TDK_VLS6045EX_VLS6045AF','C360734',112,12,90,{1:'VBST_IN',2:'BST_SW'})
add(S,'U3','Regulator_Switching:TPS61085DGK','TPS61085DGKR','Package_SO:VSSOP-8_3x3mm_P0.65mm','C113659',112,22,0,
 {1:'BST_COMP',2:'BST_FB',3:'EN',4:'GND',5:'BST_SW',6:'VBST_IN',7:'GND',8:'BST_SS'})
add(S,'D4','Device:D_Schottky','SS34','Diode_SMD:D_SMA','C8678',123,12,180,{1:'VBST_OUT',2:'BST_SW'})
C(S,'C12','1u 50V',105,28,'BST_SS')
R(S,'R14','27k',119,28,'BST_COMP','BST_CZ'); C(S,'C13','0.1u 50V',119,33,'BST_CZ')
R(S,'R11','100k',128,16,'VBST_OUT','BST_FB'); R(S,'R12','10k',128,24,'BST_FB','BST_FB2'); R(S,'R13','1k',128,30,'BST_FB2','GND')
C(S,'C10','10u 50V',135,16,'VBST_OUT'); C(S,'C11','10u 50V',141,16,'VBST_OUT')
add(S,'JP1','Jumper:SolderJumper_2_Bridged','CUT = no boost','faderunner:SolderLink_Wide','',146,12,0,{1:'VBST_OUT',2:'+12V'},asm='none')
add(S,'C14','Device:C_Polarized','UHE1E471MPD 470u 25V','Capacitor_THT:CP_Radial_D8.0mm_P3.50mm','',153,16,0,{1:'+12V',2:'GND'},asm='Owner')

box(S,5,42,90,76,'Barrel jack 12 V and override','A live barrel turns Q3 on: EN is held low, so the switch opens and the boost stops. PA5 reads the jack to 16.5 V.')
add(S,'J2','Connector:Barrel_Jack_Switch','PJ-002AH','faderunner:BarrelJack_XKB_DC-005-5A-2.0','',11,53,0,{1:'JACK_TIP',2:'GND',3:None},asm='Owner')
add(S,'F1','Device:Polyfuse','MF-R160 1.6A 30V','faderunner:Fuse_PTC_Radial_P5.1mm','',20,52,90,{1:'JACK_TIP',2:'VBARREL'},asm='Owner')
add(S,'D5','Device:D_Schottky','SS34','Diode_SMD:D_SMA','C8678',80,52,180,{1:'+12V',2:'VBARREL'})
for k in range(4):
    for s_,x in ((0,28),(1,33)):
        a='VBARREL' if k==0 else f'DIV{s_+1}_{k}'; b='BARREL_DIV' if k==3 else f'DIV{s_+1}_{k+1}'
        R(S,f'R{15+s_*5+k}','1k',x,54+4*k,a,b)
R(S,'R19','1k',28,71,'BARREL_DIV','GND'); R(S,'R24','1k',33,71,'BARREL_DIV','GND')
R(S,'R25','10k',42,69,'BARREL_DIV','BARREL_SENSE',90); C(S,'C15','0.1u 50V',47,71,'BARREL_SENSE')
add(S,'Q3','Transistor_FET:AO3400A','AO3400A',FP_23,'C20917',65,68,0,{1:'BARREL_DIV',2:'GND',3:'OVR_D'})
add(S,'JP2','Jumper:SolderJumper_2_Bridged','CUT = no override','Jumper:SolderJumper-2_P1.3mm_Bridged_Pad1.0x1.5mm','',71,61,0,{1:'OVR_D',2:'EN'},asm='none')

box(S,93,42,160,76,'Power LEDs and button LED feed','The 12V LED stays dark at the 4.5 V precharge level.')
R(S,'R26','1k',99,54,'+5V','LED_USB_A')
add(S,'LED1','Device:LED','Green USB',FP_LED,'C2297',99,60,90,{1:'GND',2:'LED_USB_A'})
add(S,'D6','Device:D_Zener','BZT52C4V7','Diode_SMD:D_SOD-123','C19077400',112,53,270,{1:'+12V',2:'LED_12V_Z'})
R(S,'R27','4.7k',112,58,'LED_12V_Z','LED_12V_A')
add(S,'LED2','Device:LED','Green 12V',FP_LED,'C2297',112,64,90,{1:'GND',2:'LED_12V_A'})
R(S,'R28','27k',118,64,'LED_12V_A','GND')
add(S,'F2','Device:Polyfuse','MF-R050 0.5A 60V','faderunner:Fuse_PTC_Radial_P5.1mm','',132,54,90,{1:'+12V',2:'+12V_LED'},asm='Owner')

box(S,5,79,160,91,'Test pads')
for i,n in enumerate(['GND','GND','+5V','+3V3','+3V3A','VBST_IN','+12V','VBARREL','EN','VREF','NRST']):
    TP(S,f'TP{i+1}',n,12+13*i,85)

# ------------------------------------------------------------------ CONTROLLER
S='controller'
CH=['1','2','3','4','M']
WIP=['PC0','PC1','PC2','PC3','PC4']; TCH=['PA1','PA2','PA3','PB0','PB1']
box(S,38,5,122,74,'Controller STM32F072RBT6','Pin use is docs/pcb.md, section Pin table.')
mcu={}
pins={8:'WIPER_1',9:'WIPER_2',10:'WIPER_3',11:'WIPER_4',24:'WIPER_M',25:'CC_SENSE',21:'BARREL_SENSE',20:'DAC_ILIM',
14:'TSC_CS1',15:'TOUCH_1',16:'TOUCH_2',17:'TOUCH_3',26:'TOUCH_4',27:'TOUCH_M',28:'TSC_CS3',
37:'M1_IN1',38:'M1_IN2',39:'M2_IN1',40:'M2_IN2',41:'M3_IN1',43:'M3_IN2',35:'M4_IN1',36:'M4_IN2',61:'MM_IN1',62:'MM_IN2',
34:'DISP_SCL',55:'DISP1_SDA',56:'DISP2_SDA',57:'DISP3_SDA',58:'DISP4_SDA',59:'DISPM_SDA',
50:'BTN_1',51:'BTN_2',52:'BTN_3',53:'BTN_4',54:'BTN_M',33:'LEDSW_1',22:'LEDSW_2',23:'LEDSW_3',29:'LEDSW_4',42:'LEDSW_M',
30:'BOOST_EN',5:'LED_LINK',6:'LED_FAULT',44:'USB_DM',45:'USB_DP',46:'SWDIO',49:'SWCLK',2:None,3:None,4:None,
7:'NRST',60:'BOOT0',1:'+3V3',19:'+3V3',32:'+3V3',64:'+3V3',48:'+3V3',13:'+3V3A',12:'GND',18:'GND',31:'GND',47:'GND',63:'GND'}
add(S,'U1','MCU_ST_STM32F0:STM32F072RBTx','STM32F072RBT6','Package_QFP:LQFP-64_10x10mm_P0.5mm','C46046',80,40,0,pins)
box(S,5,5,35,40,'Reset, boot, debug')
add(S,'SW1','Switch:SW_Push','RESET','Button_Switch_SMD:SW_Push_1P1T_XKB_TS-1187A','C318884',12,12,0,{1:'GND',2:'NRST'})
C(S,'C22','0.1u 50V',20,13.5,'NRST')
add(S,'SW2','Switch:SW_Push','BOOT','Button_Switch_SMD:SW_Push_1P1T_XKB_TS-1187A','C318884',12,22,0,{1:'+3V3',2:'BOOT0'})
R(S,'R31','10k',20,23.5,'BOOT0','GND')
add(S,'J3','Connector_Generic:Conn_01x05','DEBUG','faderunner:Header_1x05','',26,33,0,{1:'+3V3',2:'SWDIO',3:'SWCLK',4:'NRST',5:'GND'},asm='Owner')
box(S,5,43,35,74,'Supply capacitors','One 0.1 uF at each supply pin.')
for i,(ref,net) in enumerate([('C16','+3V3'),('C17','+3V3'),('C18','+3V3'),('C19','+3V3'),('C20','+3V3')]):
    C(S,ref,'0.1u 50V',9+5*i,52,net)
C(S,'C21','0.1u 50V',9,62,'+3V3A'); C(S,'C23','10u 10V',19,62,'+3V3'); C(S,'C26','10u 10V',29,62,'+3V3')
box(S,125,5,160,40,'Touch sampling, current limit, status LEDs','VREF is one third of PA4. Limit = VREF / (10 x 0.1 ohm).')
C(S,'C24','47n 50V',131,13,'TSC_CS1'); C(S,'C25','47n 50V',147,13,'TSC_CS3')
for ref,x,net in (('C27',136,'TSC_CS1'),('C28',152,'TSC_CS3')):
    add(S,ref,'Device:C','not fitted','Capacitor_THT:C_Disc_D3.0mm_W2.0mm_P2.50mm','',x,13,0,{1:net,2:'GND'},asm='none',dnp=True)
R(S,'R32','4.7k',134,22,'DAC_ILIM','VREF',90); R(S,'R33','4.7k',140,24.5,'VREF','GND'); R(S,'R34','4.7k',146,24.5,'VREF','GND')
R(S,'R29','1k',133,33,'LED_LINK','LED_LINK_A',90)
add(S,'LED3','Device:LED','Yellow LINK',FP_LED,'C2296',140,33,180,{1:'GND',2:'LED_LINK_A'})
R(S,'R30','1k',133,37,'LED_FAULT','LED_FAULT_A',90)
add(S,'LED4','Device:LED','Red FAULT',FP_LED,'C84256',140,37,180,{1:'GND',2:'LED_FAULT_A'})
box(S,125,43,160,74,'Touch fallback header, pull-ups','J4 takes the MPR121 board if built-in touch fails.')
add(S,'J4','Connector_Generic:Conn_01x09','TOUCH SPARE','faderunner:Header_1x09','',142,53,0,
 {1:'TPAD_1',2:'TPAD_2',3:'TPAD_3',4:'TPAD_4',5:'TPAD_M',6:'+3V3',7:'GND',8:'DISP_SCL',9:'DISP1_SDA'},asm='none',dnp=True)
R(S,'R35','1k',132,68,'M3_IN2','GND'); R(S,'R36','10k',145,68,'+3V3','DISP_SCL')

# ------------------------------------------------------------------ MOTORS (5 channels)
S='motors'
NAME={'1':'Fader 1','2':'Fader 2','3':'Fader 3','4':'Fader 4','M':'Master'}
for i,c in enumerate(CH):
    n=i+1; col=i%2; row=i//2; ox=5+78*col; oy=5+35*row; h=n*100
    box(S,ox,oy,ox+75,oy+32,f'{NAME[c]}: motor driver and button LED')
    add(S,f'U{h+1}','Driver_Motor:DRV8870DDA','DRV8870DDAR','Package_SO:Texas_HSOP-8-1EP_3.9x4.9mm_P1.27mm_ThermalVias','C86590',ox+22,oy+14,0,
      {1:'GND',9:'GND',2:f'M{c}_IN2',3:f'M{c}_IN1',4:'VREF',5:'+12V',6:f'M{c}_OUT1',7:f'M{c}_ISEN',8:f'M{c}_OUT2'})
    C(S,f'C{h+1}','10u 50V',ox+31,oy+7,'+12V'); C(S,f'C{h+2}','0.1u 50V',ox+36,oy+7,'+12V')
    C(S,f'C{h+3}','0.1u 50V',ox+12,oy+23,'VREF')
    R(S,f'R{h+1}','0.1',ox+28,oy+22,f'M{c}_ISEN','GND')
    add(S,f'J{h+5}','Connector_Generic:Conn_01x02','MOTOR','faderunner:Header_1x02','',ox+44,oy+12,0,{1:f'M{c}_OUT1',2:f'M{c}_OUT2'},asm='Owner')
    add(S,f'C{h+5}','Device:C','not fitted','Capacitor_THT:C_Disc_D3.0mm_W2.0mm_P2.50mm','',ox+37,oy+19,0,{1:f'M{c}_OUT1',2:f'M{c}_OUT2'},asm='none',dnp=True)
    add(S,f'J{h+4}','Connector_Generic:Conn_01x03','BUTTON LED','faderunner:Header_1x03','',ox+68,oy+10,0,{1:'+12V_LED',2:None,3:f'LEDK_{c}'},asm='Owner')
    add(S,f'Q{h+1}','Transistor_FET:AO3400A','AO3400A',FP_23,'C20917',ox+61,oy+20,0,{1:f'LEDSW_{c}',2:'GND',3:f'LEDK_{c}'})
    R(S,f'R{h+2}','10k',ox+56,oy+24,f'LEDSW_{c}','GND')

# ------------------------------------------------------------------ FADERS, DISPLAYS, BUTTONS
S='headers'
for i,c in enumerate(CH):
    n=i+1; h=n*100; oy=4+19*i; ox=5
    box(S,ox,oy,ox+155,oy+18.5,f'{NAME[c]}: fader signals, display, button switch')
    add(S,f'J{h+1}','Connector_Generic:Conn_01x05','FADER','faderunner:Header_1x05','',ox+12,oy+9,180,
        {1:f'POTV_{c}',2:f'WIPEC_{c}',3:'GND',4:f'TPAD_{c}',5:'GND'},asm='Owner')
    R(S,f'R{h+3}','4.7k',ox+34,oy+5,f'POTV_{c}','+3V3A',90)
    R(S,f'R{h+4}','4.7k',ox+34,oy+9,f'WIPEC_{c}',f'WIPER_{c}',90); C(S,f'C{h+4}','47n 50V',ox+46,oy+10.5,f'WIPER_{c}')
    R(S,f'R{h+5}','4.7k',ox+34,oy+13,f'TPAD_{c}',f'TOUCH_{c}',90)
    add(S,f'D{h+1}','Device:D_TVS','H15VL10B','Diode_SMD:D_SOD-882','C20615791',ox+25,oy+14.5,90,{1:'GND',2:f'TPAD_{c}'})
    add(S,f'J{h+2}','Connector_Generic:Conn_01x04','DISPLAY','faderunner:Header_1x04','',ox+64,oy+9,180,
        {1:'+3V3',2:f'SCLH_{c}',3:'GND',4:f'SDAH_{c}'},asm='Owner')
    R(S,f'R{h+6}','680',ox+82,oy+7,f'SCLH_{c}','DISP_SCL',90); R(S,f'R{h+7}','680',ox+82,oy+12,f'SDAH_{c}',f'DISP{c}_SDA',90)
    R(S,f'R{h+8}','10k',ox+98,oy+10.5,'+3V3',f'DISP{c}_SDA')
    add(S,f'J{h+3}','Connector_Generic:Conn_01x02','SWITCH','faderunner:Header_1x02','',ox+108,oy+9,180,{1:f'SWH_{c}',2:'GND'},asm='Owner')
    add(S,f'D{h+2}','Device:D_TVS','SMF28CA','Diode_SMD:D_SOD-123F','C19077517',ox+118,oy+10.5,90,{1:'GND',2:f'SWH_{c}'})
    R(S,f'R{h+9}','10k',ox+123,oy+6.5,'+3V3',f'SWH_{c}'); R(S,f'R{h+10}','10k',ox+129,oy+9,f'SWH_{c}',f'BTN_{c}',90)
for ref,i,a,b in (('D7',0,'BTN_1','BTN_2'),('D8',2,'BTN_3','BTN_4'),('D9',4,'BTN_M','BTN_M')):
    add(S,ref,'Diode:BAT54C','BAT54C',FP_23,'C22466350',5+145,4+19*i+9,0,{1:a,2:b,3:'+3V3'})
# mounting holes
for i in range(4):
    add('controller',f'H{i+1}','Mechanical:MountingHole','M3','MountingHole:MountingHole_3.2mm_M3','',10+6*i,78,0,{},asm='none')
