#!/bin/bash
# replay.sh <folder> : keep the routing in <folder>/faderunner.kicad_pcb (unrouted copy: base.kicad_pcb), rebuild the board with it, check it
U=//wsl.localhost/Ubuntu-22.04; G="$(cd "$(dirname "$0")" && pwd)"; R="$(realpath "$1")"
(cd /mnt/c; "/mnt/c/Program Files/KiCad/10.0/bin/python.exe" "$U$G/extract.py" "$U$R/base.kicad_pcb" "$U$R/faderunner.kicad_pcb" </dev/null >/dev/null 2>&1)
cat "$G/out/extract.log"; cd "$G"; ./go.sh | grep -v "refs on fab"; ./view.sh "$(realpath ../faderunner.kicad_pcb)"; python3 drc.py silk_overlap silk_edge_clearance text_height | cut -c1-240
python3 - <<'P'
import json,math,collections
d=json.load(open('out/drc.json'))
for v in d['unconnected_items']: print('OPEN',[(i['description'][:60],round(i['pos']['x']-50,1),round(i['pos']['y']-50,1)) for i in v['items']])
c=collections.Counter(); L=collections.Counter()
for k in json.load(open('out/routes.json')):
    if k[0]=='t': l=math.hypot(k[4]-k[6],k[5]-k[7]); L[k[2]]+=l; c[k[1]]+=l*(k[2]=='B')
print({a:round(b) for a,b in L.items()},'mm; bottom:',[(a,round(b)) for a,b in c.most_common(16)])
P
