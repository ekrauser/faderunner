#!/bin/bash
# view.sh board.kicad_pcb out-prefix : render top and bottom copper to png, run DRC
CLI="/mnt/c/Program Files/KiCad/10.0/bin/kicad-cli.exe"; G="$(cd "$(dirname "$0")" && pwd)"; O=$G/out; mkdir -p $O; U="//wsl.localhost/Ubuntu-22.04"
cd /mnt/c
"$CLI" pcb export pdf --mode-single --layers F.Cu,F.Mask,F.SilkS,F.CrtYd,Edge.Cuts -o "$U$O/top.pdf" "$U$1" >/dev/null 2>&1
"$CLI" pcb export pdf --mode-single --layers B.Cu,Edge.Cuts -o "$U$O/bot.pdf" "$U$1" >/dev/null 2>&1
"$CLI" pcb drc --refill-zones --format json --severity-all --schematic-parity -o "$U$O/drc.json" "$U$1" | tail -3
