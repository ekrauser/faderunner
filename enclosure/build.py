"""Build everything: printed parts, laser files, coupons, assembly, checks, renders, report.

    uv run python build.py                      # all outputs, default parameters
    uv run python build.py --set btn_hole_d=19  # override a parameter (JSON value)
    uv run python build.py --no-render          # skip the PNGs
    uv run python build.py --quick              # layout numbers only

Outputs go to out/ (STEP, STL, laser SVG/DXF, the printed test plate in
out/printed-plates/, report.md, report.json) and docs/img/enclosure/ (PNG).
The build exits non-zero, after writing the report, if any check fails: a
collision, a clearance short of its minimum, a fader-plate support out of
plane, or a part that does not fit the P1S or the K40.
"""

from __future__ import annotations

import argparse
import json
import math
import sys
import time
from pathlib import Path

from build123d import Compound, Pos, export_step, export_stl

import check
import laser
import model as mdl
import params as P
import printplates

g = P.get
HERE = Path(__file__).parent
OUT = HERE / "out"
LASER = OUT / "laser"
RENDERS = HERE.parent / "docs" / "img" / "enclosure"  # web-sized, so the docs portal shows them
PROBE_H = 80.0  # front height at which the clearances are measured; nothing touches at this height
BEZEL = "display bezel (print orientation)"


def log(msg):
    print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


# ----------------------------------------------------------------- front height

def solve_front_h():
    """The lowest front height at which every vertical clearance holds (check.vertical_gaps).

    Everything that hangs from the plates rises one for one with the front height, and
    everything on the floor or the board stays put. So the gaps, measured once at a height
    where nothing touches, give the answer: lower the front by the smallest spare gap.
    Returns (front height, the binding gap as (fixed item, hanging item, spare at the probe)).
    """
    forced = g("front_h")
    if forced is not None:
        return forced, None
    P.set_value("front_h", PROBE_H)
    lay = mdl.layout()
    st, pa = check.assemble(lay, with_board=False)
    gaps = check.vertical_gaps(lay, st, pa)
    P.set_value("front_h", None)
    spare, fixed, hang = min((gap - req, f, h) for f, _, h, gap, req in gaps)
    fh = max(g("front_h_min"), PROBE_H - spare)
    fh = math.ceil(fh * 2 - 1e-6) / 2
    return fh, (fixed, hang, fh - (PROBE_H - spare))


def front_h_breakdown():
    """What sets the front height, and how much shorter the buttons would have to be to stop setting it.

    Returns dict: front height, the binding gap, the front height with every button gap left out, and the
    shortening of the button (from the bezel down) at which a gap that is not a button's binds instead."""
    keep = g("front_h")
    P.set_value("front_h", PROBE_H)
    lay = mdl.layout()
    st, pa = check.assemble(lay, with_board=False)
    gaps = check.vertical_gaps(lay, st, pa)
    P.set_value("front_h", keep)
    spares = sorted((gap - req, f, h) for f, _, h, gap, req in gaps)
    rnd = lambda spare: math.ceil(max(g("front_h_min"), PROBE_H - spare) * 2 - 1e-6) / 2
    btn = [s for s in spares if s[2].startswith("button")]
    other = [s for s in spares if not s[2].startswith("button")]
    out = {"front_h": rnd(spares[0][0]), "binding": spares[0][1:], "front_h_no_buttons": rnd(other[0][0]),
           "next": other[0][1:], "buttons_bind": spares[0][2].startswith("button")}
    out["shorten_by"] = (other[0][0] - btn[0][0]) if out["buttons_bind"] else 0.0
    out["button_spare"] = btn[0][0] - spares[0][0]   # how much longer the button could be before it binds
    out["button_gap"] = btn[0][1:]
    return out


def set_by(binding):
    """What set the front height, for the report: the binding gap, or front_h itself."""
    return f"{binding[1]} over {binding[0]}" if binding else "`front_h`, fixed"


def layout_with_front_h():
    fh, binding = solve_front_h()
    keep = g("front_h")
    P.set_value("front_h", fh)
    lay = mdl.layout()
    P.set_value("front_h", keep)
    return lay, binding


# ----------------------------------------------------------------- outputs

def printed_parts(lay, statics):
    """Every printed part of the design as exported, in print orientation: {name: (file stem, solid)}.
    The printed stand-ins for the laser plates are printplates.py's."""
    return {"case": ("case", statics["case"]), BEZEL: ("display-bezel", mdl.bezel_print(lay))}


def printed_bboxes(parts):
    return {k: (s.bounding_box().size.X, s.bounding_box().size.Y, s.bounding_box().size.Z)
            for k, (_, s) in parts.items()}


def export_parts(parts):
    OUT.mkdir(exist_ok=True)
    for stem, solid in parts.values():
        export_step(solid, OUT / f"{stem}.step")
        export_stl(solid, OUT / f"{stem}.stl", tolerance=0.02, angular_tolerance=0.2)


def export_assembly(statics, parts, path):
    kids = []
    for name, s in list(statics.items()) + list(parts.items()):
        s.label = name
        kids.append(s)
    export_step(Compound(children=kids, label="faderunner enclosure"), path)


def laser_sizes(lay):
    sizes = {k: laser.size(f) for k, (f, _) in laser.plate_files(lay).items()}
    for name, (feats, kerf) in laser.coupons(lay).items():
        sizes[name] = laser.size(feats, kerf)
    return sizes


def export_laser(lay):
    LASER.mkdir(parents=True, exist_ok=True)
    for old in list(LASER.glob("*.svg")) + list(LASER.glob("*.dxf")):
        old.unlink()  # a piece count can change with the bed: no stale files
    sizes = {}
    for name, (feats, title) in laser.plate_files(lay).items():
        sizes[name] = laser.export(feats, LASER / name, title)
    for name, (feats, kerf) in laser.coupons(lay).items():
        sizes[name] = laser.export(feats, LASER / name, f"faderunner {name}", kerf=kerf)
    return sizes


# ----------------------------------------------------------------- renders

def scene(lay, statics, parts, caps=True):
    import render as R  # noqa: F401  (colours only)
    sc = []
    for k, v in statics.items():
        sc.append((v, {"case": "case", "display bezel": "bezel"}.get(k, "plate")))
    for k, v in parts.items():
        if k == "board":
            sc.append((v, "board"))
        elif k.startswith(("J1 ", "J2 ", "C14", "F1", "F2")):
            sc.append((v, "board part"))
        elif k.startswith(("plug", "header")):
            continue  # drawn below: the housing only, not the wire room
        elif k.endswith("plug"):
            sc.append((v, "plug"))
        elif k.endswith("lever"):
            sc.append((v, "lever"))
        elif k.startswith("fader"):
            sc.append((v, "fader"))
        elif k.endswith("head"):
            sc.append((v, "button ring"))
        elif k.startswith("button"):
            sc.append((v, "button"))
        elif k.endswith("glass"):
            sc.append((v, "glass"))
        elif k.endswith("board"):
            sc.append((v, "module"))
        elif k.endswith("back parts"):
            sc.append((v, "module"))
    for v in mdl.plug_boxes(lay).values():
        sc.append((mdl.box_solid(v["housing"]), "plug"))
    # engraving: labels and scale ticks as thin marks on the plate's top face
    from build123d import Align as _A, Text as _T, extrude as _ex
    for fr, feats in ((lay.p1, mdl.fader_plate_features(lay)),):    # the display plate has none
        for f in feats:
            d = f.data
            if f.kind == "text":
                sk = _T(d["text"], d["h"] / 0.72, font_path=mdl.FONT, align=(_A.CENTER, _A.CENTER))
                sc.append((fr.place(Pos(d["s"], d["t"], 0) * _ex(sk, 0.08)), "engrave"))
            elif f.kind == "line":
                sc.append((fr.box(min(d["s0"], d["s1"]), max(d["s0"], d["s1"]), d["t0"] - 0.15, d["t0"] + 0.15,
                                  0, 0.08), "engrave"))
    # seams: a dark line along each, so they read in the renders
    for fr, which in ((lay.p1, 1), (lay.p2, 2)):
        for xs in mdl.plate_seams(lay, which):
            pts = mdl._boundary(xs, mdl.seam_tabs(lay, which, xs), "L", fr.length, 0.0)
            for (x0, t0), (x1, t1) in zip(pts, pts[1:]):
                sc.append((fr.box(min(x0, x1) - 0.25, max(x0, x1) + 0.25, min(t0, t1) - 0.25, max(t0, t1) + 0.25,
                                  0, 0.1), "seam"))
    # lit active areas, so the mock-up reads as a display
    o = lay.oled
    hg = mdl.display_geom(lay)
    for x in lay.chan_x:
        a = lay.p2.box(x - o["active_w"] / 2, x + o["active_w"] / 2, lay.module_t + o["active_dy"] - o["active_h"] / 2,
                       lay.module_t + o["active_dy"] + o["active_h"] / 2, hg["z_glass_top"], hg["z_glass_top"] + 0.05)
        sc.append((a, "active"))
    if caps:
        for c in mdl.cap_placeholders(lay):
            sc.append((c, "cap"))
    return sc


def renders_for(lay, statics, parts, tag):
    import render as R
    RENDERS.mkdir(parents=True, exist_ok=True)
    label = {"above": "Mute buttons above the faders (default)", "below": "Mute buttons below the faders"}[tag]
    sc = scene(lay, statics, parts)
    R.render(sc, RENDERS / f"buttons-{tag}-front.png", R.seated_camera(lay), title=label)
    R.render(sc, RENDERS / f"buttons-{tag}-top.png", R.top_camera(lay),
             title=label + ", top. Seams in dark red")
    return sc


def renders_default(lay, statics, parts, sc):
    import render as R
    x = lay.chan_x[2]
    cut = []
    for s, key in sc:
        c = R.cut_x(s, x)
        if c is not None:
            cut.append((c, key))
    cut = [(s, "case light" if k == "case" else k) for s, k in cut]
    R.render(cut, RENDERS / "section-channel-3.png", R.section_camera(lay, x),
             title="Section through channel 3 (centre), from the right. Plugs in yellow")
    # the bezel: a close view from the seat, and the same section close up
    c = lay.p2.w(0, lay.p2.length / 2, 0)
    R.render(sc, RENDERS / "display-bezel.png",
             dict(position=(c.X + 120, c.Y - 330, c.Z + 190), focal=(c.X, c.Y, c.Z), angle=30),
             title="The display plate and its bezel: one opening, a column between each pair of displays")
    R.render(cut, RENDERS / "display-bezel-section.png",
             dict(position=(x + 1500, c.Y, c.Z), focal=(x, c.Y, c.Z), parallel=34),
             title="Section through the centre display: plate, bezel through it, glass, module board, plug")
    x4 = lay.chan_x[3]
    cut = []
    for s, key in sc:
        c = R.cut_x(s, x4)
        if c is not None:
            cut.append((c, key))
    cut = [(s, "case light" if k == "case" else k) for s, k in cut]
    R.render(cut, RENDERS / "section-channel-4.png", R.section_camera(lay, x4),
             title="Section through channel 4, from the right: connector end over the switch plugs")
    light = [(s, "case light" if k == "case" else k) for s, k in sc]
    R.render(light, RENDERS / "rear-wall.png", R.rear_camera(lay),
             title="Rear wall: USB-C, 12 V jack, status LEDs (case shown light grey)")
    # the supports under the fader plate: the case without its plates, faders as outlines
    sup = [(statics["case"], "case light"), (parts["board"], "board")]
    for k, v in parts.items():
        if k.startswith(("J1 ", "J2 ", "C14", "F1", "F2")):
            sup.append((v, "board part"))
    for v in mdl.plug_boxes(lay).values():
        sup.append((mdl.box_solid(v["housing"]), "plug"))
    R.render(sup, RENDERS / "supports-top.png", R.top_camera(lay),
             title="Case from above, plates off: ribs, cross ribs, seam land, bosses, board and plugs")
    R.render(sup, RENDERS / "supports-front.png", R.seated_camera(lay),
             title="Case, plates off: every fader sits in a frame of ribs, ledge and cross rib")


STEPBACKS = [("raked", False), ("raked", True), ("plinth", False), ("plinth", True)]


def _sb_name(mode, sides):
    return f"{mode}{'-sides' if sides else ''}"


def renders_stepback():
    """Front, three-quarter and channel-3 section for each step-back option, every option from the same
    cameras so they compare directly. Buttons above, the default headers and pins."""
    import render as R
    from build123d import Align as _A, Box as _B
    keep = (g("stepback"), g("stepback_sides"))
    cams = None
    for mode, sides in STEPBACKS:
        P.set_value("stepback", mode)
        P.set_value("stepback_sides", sides)
        lay, _ = layout_with_front_h()
        if cams is None:   # cameras from the widest option, shared by all
            P.set_value("stepback_sides", True)
            wl, _ = layout_with_front_h()
            P.set_value("stepback_sides", sides)
            cams = dict(front=R.front_camera(wl.W, wl.D, wl.H_rear),
                        tq=R.three_quarter_camera(wl.W, wl.D, wl.H_rear),
                        sec=R.section_camera(wl, 0.0))
        statics, parts = check.assemble(lay)
        sc = scene(lay, statics, parts)
        desk = (Pos(0, lay.D / 2, -0.01) * _B(600, 600, 4, align=(_A.CENTER, _A.CENTER, _A.MAX)), "desk")
        name = _sb_name(mode, sides)
        label = {("raked", False): "Raked front, front only (chosen)",
                 ("raked", True): "Raked front, round the sides (option)",
                 ("plinth", False): "Inset plinth, front only (alternative)",
                 ("plinth", True): "Inset plinth, round the sides (alternative)"}[(mode, sides)]
        R.render(sc + [desk], RENDERS / f"stepback-{name}-front.png", cams["front"], title=label + ": front")
        R.render(sc + [desk], RENDERS / f"stepback-{name}-three-quarter.png", cams["tq"],
                 title=label + ": three-quarter, low")
        cut = []
        for s, key in sc:
            c = R.cut_x(s, 0.0)
            if c is not None:
                cut.append((c, "case light" if key == "case" else key))
        R.render(cut, RENDERS / f"stepback-{name}-section.png", cams["sec"],
                 title=label + ": section through channel 3")
        log(f"  rendered step-back {name}")
    P.set_value("stepback", keep[0])
    P.set_value("stepback_sides", keep[1])


def stepback_table():
    """Size, footprint and tipping margin for every step-back option (layout only)."""
    keep = (g("stepback"), g("stepback_sides"))
    rows = []
    for mode, sides in [("none", False)] + [("raked", False), ("raked", True), ("plinth", False), ("plinth", True)]:
        P.set_value("stepback", mode)
        P.set_value("stepback_sides", sides)
        lay, _ = layout_with_front_h()
        tp = check.tipping(lay)
        yf, yr, hw = mdl.footprint(lay)
        rows.append(dict(mode=mode, sides=sides, W=lay.W, D=lay.D, front_h=lay.front_h, H_rear=lay.H_rear,
                         setback=lay.front["front_setback"] if mode != "none" else 0.0,
                         floor=(2 * hw, yr - yf), tip_n=tp["margin, plate-normal push"],
                         tip_v=tp["margin, vertical push"], fe=check.front_edge_checks(lay)))
    P.set_value("stepback", keep[0])
    P.set_value("stepback_sides", keep[1])
    return rows


# ----------------------------------------------------------------- variants

def fmt(v, nd=1):
    if v is None:
        return "n/a"
    if isinstance(v, float):
        return f"{v:.{nd}f}"
    return str(v)


def run_variant(buttons, do_check, do_render, exports):
    P.set_value("buttons", buttons)
    log(f"variant: buttons {buttons}")
    fh, binding = solve_front_h()
    P.set_value("front_h", fh)
    lay = mdl.layout()
    log(f"  front height {fh} mm, set by {binding[1]} over {binding[0]}" if binding else f"  front height {fh} mm")
    statics, parts = check.assemble(lay)
    res = {"buttons": buttons, "front_h": fh, "binding": binding, "W": lay.W, "D": lay.D, "H_rear": lay.H_rear,
           "pitch": lay.pitch, "supports": lay.supports, "xribs": lay.xribs,
           "seams": {k: mdl.plate_seams(lay, w) for w, k in ((1, "fader plate"), (2, "display plate"))},
           "split_ok": {k: mdl.plate_split_ok(lay, w) for w, k in ((1, "fader plate"), (2, "display plate"))},
           "straddle": {k: mdl.straddling_features(lay, w) for w, k in ((1, "fader plate"), (2, "display plate"))},
           "inserts": count_inserts(lay)}
    printed = printed_parts(lay, statics)
    pp = printplates.build(lay)   # the printed stand-ins for the laser plates
    res["printed_fit"] = check.printed_fit({**printed_bboxes(printed), **printplates.bboxes(pp)})
    res["solids"] = {k: check.solid_health(s) for k, (_, s) in printed.items()}
    res["front_edge"] = check.front_edge_checks(lay)
    res["tipping"] = check.tipping(lay)
    res["footprint"] = mdl.footprint(lay)
    res["laser_fit"] = check.laser_fit(laser_sizes(lay))
    if exports:
        export_parts(printed)
        res["stl"] = {k: check.stl_health(OUT / f"{stem}.stl") for k, (stem, _) in printed.items()}
        log("  exported case and bezel: " + "; ".join(
            f"{k} valid {res['solids'][k]['valid']}, STL open {res['stl'][k]['open']} non-manifold "
            f"{res['stl'][k]['non-manifold']}" for k in printed))
        res["printed_plates_stl"] = printplates.export(pp, OUT / printplates.DIR)
        log("  exported printed test plates")
        export_laser(lay)
        log("  exported laser files")
        export_assembly(statics, parts, OUT / "assembly.step")
        log("  exported assembly")
    if do_check:
        res["hits"] = check.interference(statics, parts)
        res["gaps"] = check.vertical_gaps(lay, statics, parts)
        res["clearances"] = check.clearances(lay, statics, parts)
        res["headroom"] = check.headroom(lay, res["gaps"])
        res["coplanarity"] = check.coplanarity(lay, statics["case"])
        res["printed_plates"] = printplates.checks(lay, pp, statics, parts)
        log(f"  interference: {len(res['hits'])} hits; coplanarity {res['coplanarity'][0]:.4f} mm "
            f"over {res['coplanarity'][1]} faces")
    if do_render:
        sc = renders_for(lay, statics, parts, buttons)
        if exports:
            renders_default(lay, statics, parts, sc)
            printplates.render(lay, pp, RENDERS)
        log("  rendered")
    P.set_value("front_h", None)
    return res, lay


def count_inserts(lay):
    s1, s2 = len(mdl.plate_screws(lay, 1)), len(mdl.plate_screws(lay, 2))
    return {"fader plate": s1, "display plate": s2, "board": len(g("board_holes")),
            "total": s1 + s2 + len(g("board_holes"))}


def size_matrix():
    """Outer size for each header style and pin option, both button positions (layout and solve only)."""
    keep = {k: g(k) for k in ("headers", "fader_pins", "buttons")}
    rows = []
    for buttons in ("above", "below"):
        for headers in ("right_angle", "straight"):
            for pins in ("trimmed", "full"):
                P.set_value("buttons", buttons)
                P.set_value("headers", headers)
                P.set_value("fader_pins", pins)
                lay, binding = layout_with_front_h()
                rows.append(dict(buttons=buttons, headers=headers, pins=pins, W=lay.W, D=lay.D,
                                 front_h=lay.front_h, H_rear=lay.H_rear, binding=binding,
                                 depth=mdl.fader_depth_max()))
    for k, v in keep.items():
        P.set_value(k, v)
    return rows


def alt_display(display):
    """Layout numbers for another display module (no parts, no renders)."""
    keep = g("display")
    P.set_value("display", display)
    lay, _ = layout_with_front_h()
    pl = {"fader plate": (lay.p1.width, lay.p1.length), "display plate": (lay.p2.width, lay.p2.length)}
    pieces = {"fader plate": len(mdl.plate_pieces(lay, 1)), "display plate": len(mdl.plate_pieces(lay, 2))}
    P.set_value("display", keep)
    return {"display": display, "pitch": lay.pitch, "W": lay.W, "D": lay.D, "H_rear": lay.H_rear,
            "plates": pl, "pieces": pieces,
            "case_fits_p1s": max(lay.W, lay.D) <= g("printer_xy_limit") and lay.H_rear <= g("printer_bed")}


# ----------------------------------------------------------------- report

HDR = {"right_angle": "right-angle", "straight": "straight"}


def write_report(main, other, matrix, alts, sbt, btn_bd):
    L = []
    L.append("# faderunner enclosure: build report\n")
    L.append(f"Generated by `build.py`. Parameters: `params.py`. Variant: buttons **{main['buttons']}**, "
             f"display **{g('display')} in**, headers **{HDR[g('headers')]}**, fader pins **{g('fader_pins')}**, "
             f"fader plate {g('fader_angle')} deg, display plate {g('display_angle')} deg.\n")

    L.append("## Size\n")
    L.append("| | Width | Depth | Front height | Rear height | Pitch | Front height set by |")
    L.append("|---|---|---|---|---|---|---|")
    for r in (main, other):
        b = r["binding"]
        L.append(f"| buttons {r['buttons']} | {r['W']:.1f} | {r['D']:.1f} | {r['front_h']:.1f} | {r['H_rear']:.1f} | "
                 f"{r['pitch']:.1f} | {set_by(b)} |")
    L.append(f"\nMute button: {g('btn_depth_below_bezel'):.0f} mm below the bezel's underside (owner, measured "
             f"2026-12-15, approximate, with wires), so {mdl.btn_body_len():.0f} mm below the plate's underside. "
             f"Buttons above: the lowest front height is {btn_bd['front_h']:.1f} mm, set by {btn_bd['binding'][1]} over "
             f"{btn_bd['binding'][0]}. ")
    if btn_bd["buttons_bind"]:
        L.append(f"The buttons set it: {btn_bd['shorten_by']:.1f} mm shorter and {btn_bd['next'][1]} over "
                 f"{btn_bd['next'][0]} would set it instead, at {btn_bd['front_h_no_buttons']:.1f} mm.\n")
    else:
        L.append(f"The buttons do not set it. The closest a button comes is {btn_bd['button_gap'][1]} over "
                 f"{btn_bd['button_gap'][0]}: the button could be {btn_bd['button_spare']:.1f} mm longer before it "
                 f"set the front height again.\n")
    L.append("\n### By header style and fader pins\n")
    L.append("Front height is solved: the lowest at which every clearance in `check.vertical_gaps` holds, "
             "rounded up to 0.5 mm. Width and depth do not change.\n")
    L.append("| Buttons | Headers | Fader pins | Fader deepest point | Width | Depth | Front height | Rear height | Set by |")
    L.append("|---|---|---|---|---|---|---|---|---|")
    for r in matrix:
        b = r["binding"]
        L.append(f"| {r['buttons']} | {HDR[r['headers']]} | {r['pins']} | {r['depth']:.0f} | {r['W']:.1f} | "
                 f"{r['D']:.1f} | {r['front_h']:.1f} | {r['H_rear']:.1f} | {set_by(b)} |")

    L.append("\n## Exported parts: solid and mesh\n")
    L.append("The B-rep must be valid (OCC's checker) with one shell per solid, and the STL closed: every "
             "edge shared by exactly two triangles. The build fails otherwise.\n")
    L.append("| Part | Variant | Valid | Solids | Shells | STL triangles | Open edges | Non-manifold edges |")
    L.append("|---|---|---|---|---|---|---|---|")
    for r in (main, other):
        for k, h in r["solids"].items():
            st = r.get("stl", {}).get(k)
            stl = (f"{st['triangles']} | {st['open']} | {st['non-manifold']}" if st else "not exported | | ")
            L.append(f"| {k} | buttons {r['buttons']} | {'yes' if h['valid'] else '**NO**'} | {h['solids']} | "
                     f"{h['shells']} | {stl} |")
    L.append("\n## Front edge and step-back\n")
    L.append(f"Front wall {g('front_wall'):.0f} mm, top fillet R {g('front_fillet_r'):.0f} mm, vertical corners R "
             f"{g('corner_r'):.0f} mm, bottom chamfer {g('bottom_chamfer'):.1f} mm at 45 deg. Built: step-back "
             f"**{g('stepback')}**, {'round the sides' if g('stepback_sides') else 'front only'}"
             f"{', leaning ' + format(main['front_edge']['overhang of the front face, deg from vertical'], '.1f') + ' deg' if g('stepback') == 'raked' else ''}. The front height "
             f"is the top line's height at the front face, as before; the fillet rounds it off.\n")
    L.append("| Step-back | Sides | Width | Depth | Front | Rear | Setback at the floor | Footprint on the floor | "
             "Tipping margin, plate-normal push | Tipping margin, vertical push |")
    L.append("|---|---|---|---|---|---|---|---|---|---|")
    for r in sbt:
        L.append(f"| {r['mode']} | {'yes' if r['sides'] else 'no'} | {r['W']:.1f} | {r['D']:.1f} | {r['front_h']:.1f} | "
                 f"{r['H_rear']:.1f} | {r['setback']:.1f} | {r['floor'][0]:.1f} x {r['floor'][1]:.1f} | "
                 f"{r['tip_n']:.1f} | {r['tip_v']:.1f} |")
    tp = main["tipping"]
    L.append(f"\nTipping, as built: the lever tip at the front end of its travel is at y {tp['lever tip at the front of travel, y']:.1f}, "
             f"{tp['lever tip height above the desk']:.1f} mm above the desk. Pushed along the plate's normal, the "
             f"push line meets the desk at y {tp['plate-normal push meets the desk, y']:.1f}; the front feet are at "
             f"y {tp['front foot line, y']:.1f}. A positive margin means the push lands behind the feet and presses "
             f"the unit onto them.\n")
    L.append("| Front edge figure | mm or deg |\n|---|---|")
    for k, v in main["front_edge"].items():
        L.append(f"| {k} | {v:.2f} |")
    L.append("\n## Fit on the machines\n")
    m = g("laser_clamp_margin")
    work = mdl.laser_work_area()
    L.append(f"P1S: every printed part within {g('printer_xy_limit'):.0f} x {g('printer_xy_limit'):.0f} in X and Y "
             f"and {g('printer_bed'):.0f} in Z. K40: plates split for the **{g('laser_bed_design')}** bed less "
             f"{m:.0f} mm a side for clamping, {work[0]:.0f} x {work[1]:.0f}; either way round. The stock bed "
             f"({g('laser_bed_x_stock'):.0f} x {g('laser_bed_y_stock'):.0f}) and the nominal one "
             f"({g('laser_bed_x'):.0f} x {g('laser_bed_y'):.0f}) are both *unverified*.\n")
    L.append("| Part | Machine | Size, mm | Fits |")
    L.append("|---|---|---|---|")
    for k, (x, y, z, ok) in main["printed_fit"].items():
        L.append(f"| {k} | P1S | {x:.1f} x {y:.1f} x {z:.1f} | {'yes' if ok else '**NO**'} |")
    for k, (w, h, ok, st, nom) in main["laser_fit"].items():
        L.append(f"| {k} | K40 | {w:.1f} x {h:.1f} (kerf applied) | {'yes' if ok else '**NO**'} |")
    L.append("")
    for which, sx in main["seams"].items():
        if sx:
            L.append(f"- **{which}:** {len(sx) + 1} pieces, seam{'s' if len(sx) > 1 else ''} at s = "
                     + ", ".join(f"{x:+.0f}" for x in sx) + " mm (on the rib between channels "
                     + ", ".join(f"{_between(x, main['pitch'])}" for x in sx) + ").")
        else:
            L.append(f"- **{which}:** one piece.")

    L.append("\n## Fader supports\n")
    L.append("| Fader end | Support | From the end screw, mm |\n|---|---|---|")
    for r in (main, other):
        for end, (what, dist) in r["supports"].items():
            L.append(f"| buttons {r['buttons']}, {end} | {what} | {dist:.1f} |")
    if "coplanarity" in main:
        L.append("")
        for r in (main, other):
            worst, n, probes = r["coplanarity"]
            ok = sum(probes.values())
            L.append(f"- Coplanarity, buttons {r['buttons']}: {n} upward faces under the fader plate, largest "
                     f"distance from its underside plane **{worst:.4f} mm**; {ok} of {len(probes)} named supports "
                     f"reach the plane.")
    L.append("\nLever above the plate top: " + ", ".join(
        f"{t:.0f} mm plate {v:.1f} mm{' (**under 4 mm: poor knob grip**)' if v < 4 else ''}"
        for t, v in check.lever_exposure().items()) + ".\n")
    ins = main["inserts"]
    L.append(f"Heat-set inserts: {ins['total']} ({ins['fader plate']} fader plate, {ins['display plate']} display "
             f"plate, {ins['board']} board).\n")
    L += bezel_report(main)

    L += printplates.report_lines(main)
    L.append("\n## Display module options\n")
    L.append("| Display | Pitch | Unit width | Unit depth | Fader plate | Display plate | Pieces on the K40 | P1S |")
    L.append("|---|---|---|---|---|---|---|---|")
    for a in alts:
        pl = a["plates"]
        L.append(f"| {a['display']} in | {a['pitch']:.1f} | {a['W']:.1f} | {a['D']:.1f} | "
                 f"{pl['fader plate'][0]:.1f} x {pl['fader plate'][1]:.1f} | "
                 f"{pl['display plate'][0]:.1f} x {pl['display plate'][1]:.1f} | "
                 f"{a['pieces']['fader plate']}, {a['pieces']['display plate']} | "
                 f"{'fits' if a['case_fits_p1s'] else 'no'} |")

    for r in (main, other):
        if "hits" not in r:
            continue
        L.append(f"\n## Interference, buttons {r['buttons']}\n")
        L.append("Boolean intersection of the board model (KiCad STEP export plus blocks for J1, J2, C14, F1, F2, "
                 "which have no model in it), the header plugs with their wire room, the faders, buttons and display "
                 "modules (blocks from params.py) against the case, every piece of both plates, the bezel "
                 "(without its grip ribs, which press into the plate's opening by design) and each "
                 f"other. Overlaps under {check.TOL} mm^3 are faces touching.\n")
        if r["hits"]:
            for a, b, v in r["hits"]:
                L.append(f"- **{a}** against **{b}**: {fmt(v)} mm^3")
        else:
            L.append("No collisions.")
        L.append("\n| Clearance | mm |\n|---|---|")
        for k, v in r["clearances"].items():
            L.append(f"| {k.replace(' (mm)', '')} | {fmt(v)} |")
        L.append("\nSmallest vertical gaps against their minimum (all of them are checked):\n")
        L.append("| Below | Above | Gap | Minimum |\n|---|---|---|---|")
        for f, k, h, gap, req in sorted(r["gaps"], key=lambda x: x[3] - x[4])[:12]:
            L.append(f"| {f} | {h} | {gap:.1f} | {req:.1f} |")
        L.append(f"\nFree height above the board over each plug ({HDR[g('headers')]} housing top "
                 f"{g('ra_plug_top') if g('headers') == 'right_angle' else g('plug_h'):.1f} mm):\n")
        L.append("| Header | Free height | Limited by |\n|---|---|---|")
        for k, (h, w, _, _) in sorted(r["headroom"].items(), key=lambda kv: kv[1][0]):
            L.append(f"| {k} | {h:.1f} | {w} |")
    L.append("\n## Unverified and estimated dimensions\n")
    L.append(P.table_md(("unverified", "estimate")))
    (OUT / "report.md").write_text("\n".join(L) + "\n")

    def clean(r):
        r = dict(r)
        for k in ("hits", "gaps"):
            if k in r:
                r[k] = [list(h) for h in r[k]]
        return r
    (OUT / "report.json").write_text(json.dumps({"main": clean(main), "other": clean(other), "sizes": matrix,
                                                 "displays": alts}, indent=1, default=str))


def bezel_report(res):
    """The report's section on the display plate, the bezel and how the modules are fixed to it."""
    lay, _ = layout_with_front_h()
    bg, dg, o = mdl.bezel_geom(lay), mdl.display_geom(lay), lay.oled
    op, st, c, pt = mdl.bezel_opening(lay), bg["strips"], g("print_hole_comp"), g("plate_t")
    L = ["\n## Display plate and bezel\n"]
    L.append("Two parts. The display plate is a flat sheet with one opening and its screw holes: laser-cut in "
             "the end, printed for the fit check. The bezel is printed: one wide bezel with a column between "
             "each pair of displays (owner, 2026-12-21). It goes through the opening from behind, stands proud "
             "of the plate's face and carries the modules: each goes on from behind and two M2 screws through "
             "its own holes hold it.\n")
    L.append("| | mm |\n|---|---|")
    rows = [("Bezel, on the face", f"{2 * bg['half']:.1f} x {bg['t1'] - bg['t0']:.1f}, "
                                   f"{bg['z_front']:.1f} above the plate"),
            ("Opening in the plate: laser plate, and printed plate",
             f"{op['w']:.1f} x {op['h']:.1f}, and {op['w'] + c:.1f} x {op['h'] + c:.1f}"),
            ("Plate left below, above and beside the opening",
             f"{st['below']:.1f}, {st['above']:.1f} and {st['beside']:.1f}"),
            ("Each window, at the glass", f"{bg['win_w']:.1f} x {bg['win_h']:.1f}"),
            ("Each window, at the face", f"{bg['win_w'] + 2 * bg['grow']:.1f} x {bg['win_h'] + 2 * bg['grow']:.1f}"),
            ("Column between two windows, at the face and at the glass",
             f"{bg['crest']:.1f} and {lay.pitch - bg['win_w']:.1f}"),
            ("Bezel in front of the glass, face to back of the lip", f"{bg['z_front'] - bg['z_lip']:.1f}"),
            ("Glass behind the back of the lip", f"{bg['z_lip'] - dg['z_glass_top']:.1f}"),
            ("Glass below the bezel's face, and below the plate's", f"{bg['z_front'] - dg['z_glass_top']:.1f} and "
                                                                    f"{-dg['z_glass_top']:.1f}"),
            ("Module board's front face behind the plate's back: the height of the two rails",
             f"{bg['rise']:.1f}"),
            ("Rail along the screws' edge: on the bezel's back, and its flare beyond the edge",
             f"{bg['rail']:.1f} and {bg['flare']:.1f}"),
            ("Lower rail: on the bezel's back beside the glass, and its flare beyond the edge",
             f"{bg['room']:.1f} and {bg['flare']:.1f}"),
            ("Module screw: thread in the bezel, and face left over its pilot hole",
             f"{g('m2_len') - o['board_t']:.1f} and {bg['skin']:.1f}"),
            ("Bezel thickness: through the plate, and at the rail",
             f"{pt + bg['z_front']:.1f} and {pt + bg['z_front'] + bg['rise']:.1f}"),
            ("Bezel's ends over the case's side ledges, each end", f"{bg['hold']:.1f}"),
            ("Grip ribs: how many, and how far each stands off the bezel's side",
             f"{2 * len(mdl.grip_s(lay))} and {bg['grip']:.2f}")]
    L += [f"| {k} | {v} |" for k, v in rows]
    edge = math.degrees(math.atan(g("window_margin") / (g("bezel_glass_gap") + 0.7)))
    L.append(f"\nThe lit area's edge is hidden from about {edge:.0f} deg off square: the window's back edge is "
             f"{g('window_margin'):.1f} mm outside it and about {g('bezel_glass_gap') + 0.7:.1f} mm in front of it "
             f"({g('bezel_glass_gap'):.1f} gap and an estimated 0.7 of glass over the pixels). The windows' sides "
             f"slope at {g('bezel_flank'):.0f} deg.\n")
    L.append(f"What holds the bezel. Forward: the two rails flare out at 45 deg behind the plate and stop "
             f"against its back. Backward, in the case: the bezel's ends lie on the case's side ledges, "
             f"{bg['hold']:.1f} mm at each end. Backward, on the bench: only the grip ribs, which stand "
             f"{g('bezel_grip'):.2f} mm past the printed plate's opening edge (`bezel_grip`, an estimate, not "
             f"tried in a print).\n")
    L.append("Both parts print with the visible face on the bed and no support: the two rails rise from "
             "the bezel's back, and no face overhangs at more than 45 deg.\n")
    return L


def bezel_failures(res):
    """The bezel must be one solid. check.failures passes any number of valid solids, so a rail come loose
    from the bezel would get through it."""
    h = res.get("solids", {}).get(BEZEL)
    return [f"{BEZEL}: {h['solids']} solids, not one"] if h and h["solids"] != 1 else []


def _between(x, pitch):
    i = int(round(x / pitch + 1.5))
    lab = g("labels")
    return f"{lab[i]} and {lab[i + 1]}"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--set", action="append", default=[], help="name=JSON value")
    ap.add_argument("--no-render", action="store_true")
    ap.add_argument("--no-check", action="store_true")
    ap.add_argument("--quick", action="store_true", help="layout numbers only")
    a = ap.parse_args()
    for kv in a.set:
        k, v = kv.split("=", 1)
        try:
            v = json.loads(v)
        except json.JSONDecodeError:
            pass
        P.set_value(k, v)
    if a.quick:
        for b in ("above", "below"):
            P.set_value("buttons", b)
            lay, binding = layout_with_front_h()
            print(b, f"W {lay.W:.1f} D {lay.D:.1f} front {lay.front_h:.1f} rear {lay.H_rear:.1f} pitch {lay.pitch}",
                  "set by", binding, "seams", mdl.plate_seams(lay, 1), mdl.plate_seams(lay, 2))
        return
    default_buttons = g("buttons")
    other_buttons = "below" if default_buttons == "above" else "above"
    t = time.time()
    main_res, lay = run_variant(default_buttons, not a.no_check, not a.no_render, exports=True)
    other_res, _ = run_variant(other_buttons, not a.no_check, not a.no_render, exports=False)
    P.set_value("buttons", default_buttons)
    log("sizes by header style and fader pins")
    matrix = size_matrix()
    alts = [alt_display(d) for d in ("1.3", "0.96")]
    log("button depth and the front height")
    keep_b = g("buttons")
    P.set_value("buttons", "above")
    btn_bd = front_h_breakdown()
    P.set_value("buttons", keep_b)
    log("step-back options")
    sbt = stepback_table()
    if not a.no_render:
        renders_stepback()
    write_report(main_res, other_res, matrix, alts, sbt, btn_bd)
    log(f"done in {time.time() - t:.0f} s: {OUT / 'report.md'}")
    bad = []
    for r in (main_res, other_res):
        bad += [f"buttons {r['buttons']}: {b}"
                for b in check.failures(r) + printplates.failures(r) + bezel_failures(r)]
    if bad:
        print("\nBUILD FAILED:\n  " + "\n  ".join(bad), file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
