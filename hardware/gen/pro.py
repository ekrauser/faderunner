import json,os
G=os.path.dirname(os.path.abspath(__file__)).replace('\\','/')+'/'; HW=os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace('\\','/')+'/'
p=HW+'faderunner.kicad_pro'; d=json.load(open(p))
nm=json.load(open(G+'out/netmap.json'))
r=d['board']['design_settings']['rules']
r.update(min_clearance=.15,min_track_width=.15,min_via_diameter=.5,min_via_annular_width=.13,min_through_hole_diameter=.3,min_hole_clearance=.2,min_hole_to_hole=.25,min_copper_edge_clearance=.3,min_text_height=.7,min_text_thickness=.1,min_silk_clearance=0.0,min_connection=.15,solder_mask_to_copper_clearance=0.0)
base=d['net_settings']['classes'][0]; base.update(clearance=.2,track_width=.2,via_diameter=.6,via_drill=.3)
def cls(n,w,c,pr,vd=.6,vh=.3):
    x=dict(base); x.update(name=n,track_width=w,clearance=c,priority=pr,via_diameter=vd,via_drill=vh); return x
d['net_settings']['classes']=[base,cls('Power',.5,.2,0,.8,.4),cls('Motor',.6,.2,1,.8,.4),cls('Rail',.4,.2,2)]
pw=['+5V','VBST_IN','BST_SW','VBST_OUT','+12V','JACK_TIP','VBARREL']
mo=[f'M{c}_{s}' for c in '1234M' for s in('OUT1','OUT2')]
ra=['+3V3','+12V_LED']+[f'LEDK_{c}' for c in '1234M']+[f'M{c}_ISEN' for c in '1234M']
d['net_settings']['netclass_patterns']=[{'netclass':k,'pattern':nm[n]} for k,l in (('Power',pw),('Motor',mo),('Rail',ra)) for n in l]
json.dump(d,open(p,'w'),indent=2)
