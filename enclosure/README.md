# enclosure

Parametric source for the faderunner case, its two laser-cut plates, the
printed display bezel and the fit-test coupons. What it is, how to print, cut
and assemble it, and what to measure first:
[`docs/enclosure.md`](../docs/enclosure.md).

```sh
cd enclosure
uv run python build.py            # everything: out/ and docs/img/enclosure/ (about 5 minutes)
uv run python build.py --quick    # size and bed fit only, a few seconds
uv run python build.py --set btn_hole_d=19 --set fader_body_len=128
uv run python printplates.py      # the printed test plates, strip and leg only, a few seconds
```

| File | Holds |
|---|---|
| `params.py` | Every dimension, with its source and status (*unverified*, estimate, measured, board, datasheet, choice, owner). Change values here |
| `model.py` | Layout, cross ribs, the case and its front edge (fillet, corners, step-back, feet), both plates' features, the display bezel with its module mounts, how the plates split into pieces at seams, the board's header plugs, stand-in blocks for the faders (with their profile), buttons and displays |
| `laser.py` | SVG and DXF writer (K40 Whisperer colours), kerf compensation, one file per plate piece, the coupons |
| `printplates.py` | The printed test plates: each plate as one printable piece, from the laser plate's features, with a one-channel strip and bench legs; their checks, exports and renders |
| `check.py` | Assembly with the board, boolean interference, the vertical gaps that set the front height, coplanarity of the fader plate's supports, fit on the P1S and the K40, and the list of failures that stop the build |
| `render.py` | Offscreen VTK renders |
| `build.py` | Solves the front height, runs it all, writes `out/report.md`, and exits non-zero if any check fails |
| `board/` | `board.json` and `board.step`, extracted from `hardware/faderunner.kicad_pcb` |

Outputs, committed so the parts can be printed and cut without running the
build:

| File | What |
|---|---|
| `out/case.stl`, `out/case.step` | The case. Print floor down |
| `out/display-bezel.stl`, `.step` | The display bezel, with the module mounts on its back: face down, as it prints. No support |
| `out/printed-plates/*.stl`, `*.step` | The printed fader plate and display plate, the channel strip, the bezel test piece and the bench leg, in print orientation. The plates test the fit before wood is cut |
| `out/assembly.step` | Everything, with the board model. 15 MB, so not committed: the build makes it |
| `out/laser/*.svg`, `*.dxf` | Both plates, one file per piece (`-A`, `-B`, left to right; no letter when a plate is one piece), three coupons. mm at 1:1 |
| `out/report.md` | Sizes by header style and fader pins, fit on both machines, fader supports and coplanarity, interference, clearances, unverified dimensions |
| `../docs/img/enclosure/*.png` | Renders: both button positions, two sections, the rear wall, the supports with the plates off, the display bezel and its section, the printed plates on their bench legs, and front, three-quarter and section views of each step-back option (`stepback-*`) |

## Refreshing the board data

Only if the board file changes. It reads the board and never saves it, so
zones and copper are untouched. Run from WSL with KiCad 10 on Windows:

```sh
'/mnt/c/Program Files/KiCad/10.0/bin/python.exe' '<folder>\extract_board.py' \
  '<this repository, as Windows sees it>\hardware\faderunner.kicad_pcb' \
  '<this repository, as Windows sees it>\enclosure\board'
```

`extract_board.py` is a script of the owner's that is not in this repository.

KiCad's STEP export has no model for J1, J2, F1, F2 and C14. `check.py` adds
blocks for them from the heights in `docs/pcb.md`.
