#!/bin/bash
# go.sh [board.kicad_pcb] : rebuild the board from the scripts (default ../faderunner.kicad_pcb) and apply the project rules.
# The target board is deleted and recreated: anything drawn by hand in KiCad is lost unless it is in place.py or out/routes.json.
PY="/mnt/c/Program Files/KiCad/10.0/bin/python.exe"; U=//wsl.localhost/Ubuntu-22.04
G="$(cd "$(dirname "$0")" && pwd)"; T="$(realpath -m "${1:-$G/../faderunner.kicad_pcb}")"
rm -f "$G/out/build.log"; (cd /mnt/c && timeout 200 "$PY" "$U$G/build.py" "$U$T" </dev/null 2>&1 | tail -5); python3 "$G/pro.py"; python3 "$G/art.py" "$T"; cat "$G/out/build.log"
