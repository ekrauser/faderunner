"""Printed test plates: 3D-printed stand-ins for the two laser-cut plates, for a fit and wiring check.

The plates are laser-cut wood in the end (owner, 2026-12-21). Until the faders, buttons and displays
have been fitted once they are printed instead: same outline, same thickness, same holes, from the
features the laser files are drawn from (model.fader_plate_features, model.display_plate_features).
What differs from the laser plates:

  one piece        the P1S bed takes each plate whole, so there is no K40 seam
  hole allowance   every hole, slot and opening is print_hole_comp larger; the outline is at size
  countersinks     cut here if fader_csk_d is set; a laser plate is countersunk by hand
  no marks         the laser plate's labels and scale ticks are left off (owner, 2026-12-21)

The bezel is a printed part of the design, not a stand-in (model.bezel_print, out/display-bezel.stl);
it is here only where it hangs from the printed display plate.

Parts, each modelled in plate coordinates (x = s, y = t, the face on z = 0, the print orientation):

  fader plate      five slots, the fader screw holes, five button holes, every plate screw hole
  display plate    the opening for the bezel, every plate screw hole
  channel strip    the centre channel of the fader plate on its own: print it first
  bezel test       the bezel's centre display on its own: print it before the bezel
  bench leg        screws under any plate screw hole, so the plates stand on the bench without the case

    uv run python build.py           # builds, checks and exports these with everything else
    uv run python printplates.py     # these only: out/printed-plates/, a few seconds
"""

from __future__ import annotations

import dataclasses
from pathlib import Path

from build123d import (
    Align, Box, Circle, Cone, Cylinder, Pos, RectangleRounded, Rot, SlotCenterToCenter, Vector,
    export_step, export_stl, extrude,
)

import check
import model as mdl
import params as P

g = P.get
F = mdl.Feature
BASE = (Align.CENTER, Align.CENTER, Align.MIN)
TOP = (Align.CENTER, Align.CENTER, Align.MAX)
DIR = "printed-plates"
STEMS = {"fader plate": "fader-plate", "display plate": "display-plate", "channel strip": "channel-strip",
         "bench leg": "bench-leg", "bezel test": "bezel-test"}
LEG_GAP = 0.5      # least clearance wanted between a bench leg and anything hanging from a plate


# ----------------------------------------------------------------- features to a printable solid

def flat_sketch(feats):
    """The cut features as a sketch: outline at size, every inner cut grown by print_hole_comp."""
    c = g("print_hole_comp") / 2
    outer, holes = None, []
    for ft in feats:
        if ft.layer != "cut":
            continue
        d = ft.data
        if ft.kind == "rrect" and d.get("outer"):
            outer = Pos(d["s"], d["t"]) * RectangleRounded(d["w"], d["h"], d["r"])
        elif ft.kind == "rrect":
            holes.append(Pos(d["s"], d["t"]) * RectangleRounded(d["w"] + 2 * c, d["h"] + 2 * c, d["r"] + c))
        elif ft.kind == "circle":
            holes.append(Pos(d["s"], d["t"]) * Circle(d["d"] / 2 + c))
        elif ft.kind == "slot":
            holes.append(Pos(d["s"], d["t"]) * Rot(0, 0, 90) * SlotCenterToCenter(d["len"] - d["w"], d["w"] + 2 * c))
        else:
            raise ValueError(f"no printed form for a {ft.kind} cut")
    if outer is None:
        raise ValueError("a printed plate needs an outline")
    for h in holes:
        outer = outer - h
    return outer


def plate_from(feats):
    """A printable plate: plate_t thick, underside on z = 0, with fader_csk_d countersinks in the top
    face if it is set. Only the cuts are drawn: the engraved features (labels, scale ticks) are left off."""
    pt = g("plate_t")
    plate = extrude(flat_sketch(feats), pt)
    for ft in feats:
        if ft.layer == "cut" and ft.data.get("csk"):
            r0, r1 = ft.data["d"] / 2, ft.data["csk"] / 2      # 90 degrees: as deep as it widens
            plate -= Pos(ft.data["s"], ft.data["t"], pt - (r1 - r0)) * Cone(r0, r1 + 0.01, r1 - r0 + 0.01, align=BASE)
    return plate.clean()


# ----------------------------------------------------------------- the parts

def strip_channel(lay):
    return len(lay.chan_x) // 2


def strip_features(lay):
    """The centre channel of the fader plate, one pitch wide and the plate's full length: its slot, fader
    screw holes and button hole. The plate screws are on the rib lines, which are the strip's edges, so it
    has none."""
    x = lay.chan_x[strip_channel(lay)]
    L, half = lay.p1.length, lay.pitch / 2
    feats = [F("rrect", "cut", dict(s=x, t=L / 2, w=lay.pitch, h=L, r=2.0, outer=True))]
    for ft in mdl.fader_plate_features(lay, with_outline=False):
        b = mdl.feature_bbox(ft)
        if ft.layer == "cut" and b[0] >= x - half + 1.0 and b[2] <= x + half - 1.0:
            feats.append(ft)
    return feats


def bench_leg():
    """A leg that screws under a plate screw hole: an M3 insert in a boss_d top, widening to the bench."""
    H, neck = g("bench_leg_h"), g("bench_leg_neck")
    r0, r1 = g("bench_leg_base_d") / 2, g("boss_d") / 2
    body = Cone(r0, r1, H - neck, align=BASE) + Pos(0, 0, H - neck - 0.01) * Cylinder(r1, neck + 0.01, align=BASE)
    hole = Pos(0, 0, H + 0.01) * Cylinder(g("insert_hole_d") / 2, g("insert_hole_depth") + 0.01, align=TOP)
    return (body - hole).clean()


def bezel_test(lay):
    """The bezel's centre display on its own, face down: one module fits it. Print it before the bezel."""
    return (mdl.bezel_print(lay) & Box(lay.pitch + 2.5, 200, 40)).clean()


def build(lay):
    """{name: solid}, each in its print orientation."""
    return {"fader plate": plate_from(mdl.fader_plate_features(lay)),
            "display plate": plate_from(mdl.display_plate_features(lay)),
            "channel strip": plate_from(strip_features(lay)),
            "bench leg": bench_leg(),
            "bezel test": bezel_test(lay)}


def bboxes(pp):
    """{name: (x, y, z)} for check.printed_fit."""
    out = {}
    for name, s in pp.items():
        b = s.bounding_box().size
        out[f"printed {name}"] = (b.X, b.Y, b.Z)
    return out


# ----------------------------------------------------------------- on the bench, without the case

def bench_layout(lay):
    """The layout with both plates flat, bench_leg_h above the bench, the display plate behind the fader plate."""
    z = g("bench_leg_h") + g("plate_t")
    p1 = mdl.PlateFrame(Vector(0, 0, z), 0.0, lay.p1.length, lay.p1.width)
    p2 = mdl.PlateFrame(Vector(0, lay.p1.length + 30.0, z), 0.0, lay.p2.length, lay.p2.width)
    return dataclasses.replace(lay, p1=p1, p2=p2)


def in_frame(frame, solid):
    """A print-orientation plate placed in a plate frame."""
    return frame.place(Pos(0, 0, -g("plate_t")) * solid)


def leg_at(frame, s, t):
    """A bench leg under the plate in a flat frame, its top on the plate's underside."""
    top = frame.w(s, t, -g("plate_t"))
    return Pos(top.X, top.Y, top.Z - g("bench_leg_h")) * bench_leg()


def leg_keepout(frame, s, t):
    """The leg grown by LEG_GAP all round, for the clearance check."""
    H, neck = g("bench_leg_h"), g("bench_leg_neck")
    r0, r1 = g("bench_leg_base_d") / 2 + LEG_GAP, g("boss_d") / 2 + LEG_GAP
    body = Cone(r0, r1, H - neck, align=BASE) + Pos(0, 0, H - neck - 0.01) * Cylinder(r1, neck + 0.01, align=BASE)
    top = frame.w(s, t, -g("plate_t"))
    return Pos(top.X, top.Y, top.Z - H) * body


def bench_hanging(lay):
    """What hangs under each plate on the bench, in the bench layout's frames: (the bench layout,
    {name: solid} under the fader plate, {name: solid} under the display plate)."""
    bl = bench_layout(lay)
    one, two = {}, {}
    for i, (body, lever) in enumerate(mdl.fader_blocks(bl)):
        one[f"fader {i + 1}"] = body
    for i, (head, thread, nut, body) in enumerate(mdl.button_blocks(bl)):
        one[f"button {i + 1} nut"] = nut
        one[f"button {i + 1}"] = body
    two["display bezel"] = mdl.build_bezel(bl)             # its two rails are behind the plate
    for i, (pcb, glass, back, plug) in enumerate(mdl.oled_blocks(bl)):
        two[f"display {i + 1}"] = pcb
        two[f"display {i + 1} plug"] = plug
    return bl, one, two


def leg_holes(lay):
    """Per plate: the plate screw holes a leg fits under, the ones it does not (with what is in the way), and
    the recommended set. Fader plate: the four corners and the rib-post holes. Display plate: the corners."""
    bl, one, two = bench_hanging(lay)
    out = {}
    for which, frame, hang in ((1, bl.p1, one), (2, bl.p2, two)):
        ok, blocked = [], {}
        for s, t in mdl.plate_screws(lay, which):
            keep = leg_keepout(frame, s, t)
            hit = [n for n, h in hang.items() if check._overlap(keep, h) > 0.01]
            if hit:
                blocked[(s, t)] = hit
            else:
                ok.append((s, t))
        p = lay.p1 if which == 1 else lay.p2
        ins = g("plate_screw_inset")
        corners = [(sx * (p.width / 2 - ins), t) for sx in (-1, 1) for t in (ins, p.length - ins)]
        want = corners + (list(mdl.rib_posts(lay)) if which == 1 else [])
        out[which] = dict(ok=ok, blocked=blocked, want=want,
                          want_blocked=[w for w in want if not any(_same(w, o) for o in ok)])
    return out


def _same(a, b, tol=0.01):
    return abs(a[0] - b[0]) < tol and abs(a[1] - b[1]) < tol


def bench_clearance(lay):
    """Height left under the deepest thing hanging from each plate when it stands on its legs."""
    bl, one, two = bench_hanging(lay)
    full = max(g("fader_motor_pin_depth"), g("fader_conn_pin_depth"))
    return {"under the faders and buttons, pins as modelled": min(h.bounding_box().min.Z for h in one.values()),
            "under the faders, pins at full length": g("bench_leg_h") - full,
            "under the display plugs": min(h.bounding_box().min.Z for h in two.values())}


# ----------------------------------------------------------------- checks

def in_case_hits(lay, pp, statics, parts):
    """The printed plates in the case, in place of the laser pieces: collisions with the case, the bezel
    (without its grip ribs, as in check.assemble), every part and each other. [(printed plate, other, mm^3)]"""
    placed = {"printed fader plate": in_frame(lay.p1, pp["fader plate"]),
              "printed display plate": in_frame(lay.p2, pp["display plate"])}
    others = {k: v for k, v in statics.items() if k in ("case", "display bezel")}
    others.update({k: v for k, v in parts.items() if k != "board"})
    hits = []
    for pn, ps in placed.items():
        for on, o in others.items():
            v = check._overlap(ps, o)
            if v != v or v > check.TOL:
                hits.append((pn, on, v))
    v = check._overlap(*placed.values())
    if v != v or v > check.TOL:
        hits.append((*placed, v))
    return hits


def checks(lay, pp, statics, parts):
    legs = leg_holes(lay)
    return {"solids": {k: check.solid_health(s) for k, s in pp.items()},
            "hits": in_case_hits(lay, pp, statics, parts),
            "legs": {("fader plate" if w == 1 else "display plate"): dict(
                ok=len(v["ok"]), holes=len(v["ok"]) + len(v["blocked"]), want=len(v["want"]),
                want_blocked=v["want_blocked"],
                blocked=[(round(s, 1), round(t, 1), hit) for (s, t), hit in v["blocked"].items()])
                for w, v in legs.items()},
            "bench": bench_clearance(lay)}


def failures(res):
    """What in a variant's printed-plate results must stop the build."""
    bad = []
    pr = res.get("printed_plates")
    if not pr:
        return bad
    for k, h in pr["solids"].items():
        if not h["valid"] or h["solids"] != 1 or h["shells"] != 1:
            bad.append(f"printed {k}: not one valid solid ({h})")
    for k, h in res.get("printed_plates_stl", {}).items():
        if h["open"] or h["non-manifold"]:
            bad.append(f"printed {k}: STL not closed ({h['open']} open, {h['non-manifold']} non-manifold edges)")
    for a, b, v in pr["hits"]:
        bad.append(f"collision: {a} against {b} ({v:.1f} mm^3)")
    for plate, lg in pr["legs"].items():
        for s, t in lg["want_blocked"]:
            bad.append(f"bench leg: no room under the {plate}'s screw hole at s {s:.1f}, t {t:.1f}")
    for k, v in pr["bench"].items():
        if v < 5.0:
            bad.append(f"bench legs too short: {v:.1f} mm {k}")
    return bad


# ----------------------------------------------------------------- outputs

def export(pp, out_dir: Path):
    """STEP and STL per part, centred on the origin, in print orientation. Returns each STL's health."""
    out_dir.mkdir(parents=True, exist_ok=True)
    health = {}
    for name, solid in pp.items():
        c = solid.bounding_box().center()
        s = Pos(-c.X, -c.Y, 0) * solid
        stem = out_dir / STEMS[name]
        export_step(s, stem.with_suffix(".step"))
        export_stl(s, stem.with_suffix(".stl"), tolerance=0.02, angular_tolerance=0.2)
        health[name] = check.stl_health(stem.with_suffix(".stl"))
    return health


def bench_scene(lay, pp):
    """Both plates on their legs with the stand-in parts fitted, and the channel strip beside them."""
    import render as R
    R.COLOURS.setdefault("printed", (0.90, 0.90, 0.87))
    R.COLOURS.setdefault("leg", (0.93, 0.55, 0.18))
    bl = bench_layout(lay)
    sc = [(in_frame(bl.p1, pp["fader plate"]), "printed"), (in_frame(bl.p2, pp["display plate"]), "printed"),
          (mdl.build_bezel(bl), "bezel")]
    for body, lever in mdl.fader_blocks(bl):
        sc += [(body, "fader"), (lever, "lever")]
    for head, thread, nut, body in mdl.button_blocks(bl):
        sc += [(head, "button ring"), (nut, "button"), (body, "button")]
    for pcb, glass, back, plug in mdl.oled_blocks(bl):
        sc += [(pcb, "module"), (glass, "glass"), (plug, "plug")]
    legs = leg_holes(lay)
    for which, frame in ((1, bl.p1), (2, bl.p2)):
        for s, t in legs[which]["want"]:
            sc.append((leg_at(frame, s, t), "leg"))
    # the strip lies on the bench to the right, with one loose leg in front of it
    x = lay.p1.width / 2 + 30.0 + lay.pitch / 2 - lay.chan_x[strip_channel(lay)]
    sc.append((Pos(x, 0, 0) * pp["channel strip"], "printed"))
    return sc


def render(lay, pp, out_dir: Path):
    import render as R
    sc = bench_scene(lay, pp)
    yc = (lay.p1.length + 30.0 + lay.p2.length) / 2
    R.render(sc, out_dir / "printed-plates-bench.png",
             dict(position=(300, -330, 430), focal=(22, yc - 12, 20), angle=27),
             title="Both plates on their bench legs; the channel strip on the right")
    R.render(sc, out_dir / "printed-plates-under.png",
             dict(position=(-330, -360, -250), focal=(10, yc - 20, 30), angle=27),
             title="From below: legs in orange, faders, buttons, the modules on the back of the bezel")


def report_lines(res):
    """The build report's section on the printed plates, the strip and the bench legs."""
    pr = res.get("printed_plates")
    L = ["\n## Printed test plates\n"]
    L.append(f"Printed stand-ins for the two laser-cut plates, for a fit and wiring check (`printplates.py`, "
             f"`out/{DIR}/`). Each is one piece: no K40 seam. Holes, slots and the bezel's opening are "
             f"{g('print_hole_comp'):.1f} mm larger than the laser plates' (`print_hole_comp`, an estimate); the "
             f"outlines and the {g('plate_t'):.0f} mm thickness are the same.\n")
    L.append("| Part | File | Size, mm | Fits the P1S | Valid solid | STL triangles | Open edges | Non-manifold edges |")
    L.append("|---|---|---|---|---|---|---|---|")
    for name, stem in STEMS.items():
        x, y, z, ok = res["printed_fit"][f"printed {name}"]
        h = pr["solids"][name] if pr else None
        st = res.get("printed_plates_stl", {}).get(name)
        L.append(f"| {name} | `{DIR}/{stem}.stl` | {x:.1f} x {y:.1f} x {z:.1f} | {'yes' if ok else '**NO**'} | "
                 + (("yes" if h["valid"] and h["solids"] == 1 and h["shells"] == 1 else "**NO**") if h else "not checked")
                 + " | " + (f"{st['triangles']} | {st['open']} | {st['non-manifold']}" if st else "not exported | | ")
                 + " |")
    if not pr:
        return L
    L.append("")
    if pr["hits"]:
        for a, b, v in pr["hits"]:
            L.append(f"- **{a}** against **{b}**: {v:.1f} mm^3")
    else:
        L.append("- In the case, in place of the laser pieces: no collisions with the case, the bezel, the "
                 "faders, the buttons, the displays, the plugs or each other.")
    for plate, lg in pr["legs"].items():
        line = (f"- Bench legs under the {plate}: a leg with {LEG_GAP:.1f} mm to spare fits under {lg['ok']} of its "
                f"{lg['holes']} plate screw holes; the recommended {lg['want']} are "
                f"{'all clear' if not lg['want_blocked'] else '**NOT all clear**'}.")
        if lg["blocked"]:
            line += " No leg at " + "; ".join(f"s {s:+.1f}, t {t:.1f} ({', '.join(hit)})" for s, t, hit in lg["blocked"]) + "."
        L.append(line)
    b = pr["bench"]
    L.append(f"- On {g('bench_leg_h'):.0f} mm legs: {b['under the faders and buttons, pins as modelled']:.1f} mm "
             f"under the faders and buttons with the pins as modelled ({g('fader_pins')}), "
             f"{b['under the faders, pins at full length']:.1f} mm with full-length pins, "
             f"{b['under the display plugs']:.1f} mm under the display plugs.")
    return L


def main():
    import build as B
    lay, _ = B.layout_with_front_h()
    pp = build(lay)
    health = export(pp, B.OUT / DIR)
    for name, s in pp.items():
        b = s.bounding_box().size
        print(f"{name}: {b.X:.1f} x {b.Y:.1f} x {b.Z:.1f}, {check.solid_health(s)}, STL {health[name]}")


if __name__ == "__main__":
    main()
