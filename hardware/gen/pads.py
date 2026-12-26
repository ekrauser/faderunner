import pcbnew as pn,json,os,sys
b=pn.LoadBoard(sys.argv[1]); o={}
for f in b.GetFootprints():
    o[f.GetReference()]=[[p.GetNumber(),pn.ToMM(p.GetPosition().x),pn.ToMM(p.GetPosition().y),p.GetNetname()] for p in f.Pads() if p.IsOnCopperLayer()]
json.dump(o,open(os.path.dirname(os.path.abspath(__file__))+'/out/pads.json','w')); os._exit(0)
