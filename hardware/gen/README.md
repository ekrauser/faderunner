# Board scripts

These draw the controller board's schematic and layout and export the files
JLCPCB needs. What the board is: [`docs/pcb.md`](../../docs/pcb.md). KiCad runs on Windows, so every path handed to
it, or to the KiCad MCP server, is `//wsl.localhost/Ubuntu-22.04/home/...`, never `/home/...`.

| Step | Command, from this folder |
|---|---|
| Footprints, schematic | `python3 fp.py && python3 sch.py` |
| Electrical check, netlist | `./check.sh`, then `python3 export.py` and `python3 netcheck.py` |
| Board: placement, power copper, project rules | `./go.sh [board]` |
| Route | Copy the project to a scratch folder and route the copy: KiCad MCP `autoroute` with `boardPath`, `excludeNets: ["GND"]`, `layerTraceCosts: {"B.Cu": 3}` |
| Keep the routing | `./replay.sh <scratch folder>`: takes the tracks from `faderunner.kicad_pcb` there, less those in `base.kicad_pcb` (the copy saved before routing), writes `out/routes.json`, rebuilds and checks |
| Rule check, pictures | `./view.sh <board>`, then `python3 drc.py` |
| Back art | `python3 art.py ../faderunner.kicad_pcb` adds `art.json` to the board; `go.sh` does it too. To redraw: KiCad's Python `holes.py <board> out/holes.json`, then `uv run --with shapely --with pillow python art_gen.py out/holes.json art.json out/art.png` |
| JLCPCB files | `python3 rot.py && python3 fab.py`. Runs `make_fab.py`, a script of the owner's that is not in this repository, from the Windows path in `MAKE_FAB`, adds the rotation offsets to the CPL and drops the owner-soldered parts from the BOM |
| Check the rotations | KiCad's Python: `pads.py <board>`, then `python3 cplcheck.py`: puts JLCPCB's own footprint at each CPL position and checks each pad lands on the right one |

- **`go.sh` deletes and recreates the board.** Anything drawn by hand in KiCad is lost
  unless it is in `place.py` or `out/routes.json`.
- The parts and nets are in `parts.py`, the placement and power copper in `place.py`,
  and the net classes and limits in `pro.py`.
- `../faderunner.kicad_dru` is the JLCPCB rule file from `pcb-fab` plus one rule for U3.
  The router, KiCad and `make_fab.py` all read it.
- `out/` is generated and ignored by git. The routing in use is kept in `routes.json`
  here; copy it to `out/routes.json` before running `go.sh` on a fresh clone. A change in
  `place.py` that moves a part means routing again: delete `out/routes.json` first.
- `art.py` edits the board file as text. Loading and saving a board through `pcbnew`
  refills the zones and changes the copper, so do not add silkscreen that way to a
  board that has been reviewed.
- `rot.py` takes pad positions from EasyEDA. JLCPCB's placement model can differ
  (BAT54C, C22466350, was 90° off), so check the order preview for every new part.
- `stitch.py` adds ground vias after the routes are replayed, so they are not in
  `routes.json`.
