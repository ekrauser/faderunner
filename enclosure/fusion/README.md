# Metal wrap concept (unfinished)

Another front panel for the case: one bent aluminium sheet from SendCutSend, with side cheeks. It is separate from the build123d model in `enclosure/`.

The geometry has been checked in a build123d twin. The Fusion document holds only its parameters and the wrap as a plain solid.

![Metal wrap concept](../../docs/img/enclosure/metal-three-quarter.png)

## What is here

| File | What it is |
|---|---|
| `wrap_profile.py` | Solves the wrap's side profile from `enclosure/params.py` and PR #10's layout. Writes `wrap_layout.json` |
| `wrap_layout.json` | The solved profile: bends, flats, cut positions |
| `pr10_layout.json` | The numbers taken from PR #10 (front height 30.0 mm, buttons above, right-angle headers, trimmed fader pins) |
| `twin.py` | The build123d twin. It builds the wrap, the chassis, the cheeks and the display holder from the same numbers, then checks interference, clearances and fit, computes the flat pattern, and exports to `out/`. Run it from `enclosure/` with `uv run python fusion/twin.py` |
| `render_twin.py` | Renders `docs/img/enclosure/metal-*.png` |
| `ref/make_refs.py` | Exports PR #10's stand-in parts (board, faders, buttons, displays, plugs) as STEP into `ref/`. The STEP files themselves are not committed; run it to make them. **It runs only against `enclosure/` as of commit `64b98b7`** (PR #10): it exports a display holder and foam spacers, and the enclosure now has a bezel in their place |
| `build_fusion.py` | Builds the same design in Fusion, one step at a time (see its docstring) |
| `out/` | STEP and STL for the wrap, chassis, cheeks and display holder; `wrap-flat-check.dxf`, the flat pattern computed from SendCutSend's K-factor; `twin-report.json` |

The full assembly STEP (12.7 MB) is not committed. `twin.py` writes it.

## Twin results (`out/twin-report.json`)

- **Validity:** every part is one valid solid. No interference.
- **Wrap, flat:** 317.4 × 222.0 mm, 0.080 in (2.032 mm) aluminium, five bends:
  1. front face to lip facet, 48.5°;
  2. lip facet to deck, 48.5°;
  3. deck to display face, 52°;
  4. display face to top cap, 60°;
  5. top cap to rear flange, 90°.

  The front lip is two 48.5° bends, which read as a rounded edge.
- **Fit:**
  - The chassis (233.3 × 223.5 × 106.0) and the display holder fit the P1S.
  - A printed cheek fits lying on its side (249.1 × 111.1).
  - The ply-laminated cheek pieces fit the stock K40 bed.
  - The flat wrap is within SendCutSend's bending size.
- **Least clearances:**

  | Between | Clearance (mm) |
  |---|---|
  | Lever and slot edge | 1.2 |
  | Display holder and side wall | 0.4 |
  | Cheek and wrap | 0.75 |
  | Board and wrap | 22.8 |
  | Plugs and wrap | 27.2 |

  The 1.2 mm between lever and slot edge puts grounded metal next to a touch sensor. Check it on the bench before ordering.

SendCutSend's limits and the material choice have no sources recorded. Check them on sendcutsend.com when this resumes.

The numbers here predate the fader measurements of 2026-12-21: they have the fader screws 140 mm apart (they are 120) and a slot for a 4 mm lever (it is about 8). Correct `wrap_profile.py` and `build_fusion.py` before cutting metal.

## Working in Fusion

- Fusion's API has no call that turns an open profile into a sheet-metal body. `step_wrap` therefore opens the Convert to Sheet Metal dialog, and someone has to press OK.
- Fusion crashed once on 2026-12-15 while that dialog was open and the session was still working. The exact cause is not known.
- **The rule:** ask the owner before opening any dialog, say exactly what to click, and make no Fusion calls while it is open until the owner confirms.
- Still to do in Fusion:
  - the sheet-metal conversion;
  - the cuts;
  - the flat pattern;
  - the chassis;
  - the cheeks;
  - the reference parts.
- The Fusion document ("faderunner enclosure - metal wrap concept") may still exist in the owner's Fusion project, holding the parameters and the solid wrap. Delete it or keep it; `build_fusion.py` rebuilds from scratch.

## Open before this resumes

- Whether metal next to the fader levers keeps touch sensing stable. Bench test: a fader on a scrap of grounded aluminium. The panel must be grounded through the fader frames, with a bare spot under one screw per fader, because powder coat insulates.
- Graphics for the channel lines and scale marks.
- What the cheeks are made of: walnut, laminated ply or printed.
