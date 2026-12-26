#!/bin/bash
CLI="/mnt/c/Program Files/KiCad/10.0/bin/kicad-cli.exe"; G="$(cd "$(dirname "$0")" && pwd)"; O=$G/out; mkdir -p $O
SCH="//wsl.localhost/Ubuntu-22.04$(dirname "$G")/faderunner.kicad_sch"; OW="//wsl.localhost/Ubuntu-22.04$O"
cd /mnt/c
"$CLI" sch erc --format json --severity-all -o "$OW/erc.json" "$SCH" | tail -2
"$CLI" sch export netlist --format kicadsexpr -o "$OW/net.net" "$SCH" | tail -1
"$CLI" sch export pdf -o "$OW/sch.pdf" "$SCH" | tail -1
