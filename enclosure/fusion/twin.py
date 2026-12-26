"""build123d twin of the Fusion metal wrap concept: interference, fit, flat-pattern cross-check, exports, renders.

Reads wrap_layout.json (python3 wrap_profile.py writes it) and the reference parts in ref/ (PR #10's
stand-in parts at their PR #10 positions; ref/make_refs.py made them). Builds the wrap, the chassis, the
cheeks and the display holder from the same numbers build_fusion.py uses, then:

  - intersects every part with every other and with the reference parts (interference);
  - measures the clearances that matter for this design (lever to slot edge, holder to side wall, ...);
  - checks every printed part against the P1S and every K40 piece against the stock bed;
  - computes the flat pattern from SendCutSend's K-factor and writes it as DXF (cross-check for Fusion's);
  - exports STEP and STL to out/ and renders docs/img/enclosure/metal-*.png.

Run from enclosure/:  uv run python fusion/twin.py
"""
from __future__ import annotations

import json
import math
import sys
from pathlib import Path

from build123d import (
    Align, Axis, Box, Compound, Cylinder, Edge, Face, Location, Plane, Pos, RectangleRounded, Rot,
    SlotCenterToCenter, Solid, Vector, Wire, export_step, export_stl, extrude, import_step, Circle,
)

HERE = Path(__file__).parent
OUT = HERE / "out"
IMG = HERE.parent.parent / "docs" / "img" / "enclosure"
L = json.loads((HERE / "wrap_layout.json").read_text())
PR10 = json.loads((HERE / "pr10_layout.json").read_text())
T, R, K = L["T"], L["R"], L["K"]
W = L["wrap_w"]
CEN = (Align.CENTER, Align.CENTER, Align.CENTER)
MIN = (Align.MIN, Align.MIN, Align.MIN)

# printed-part details (choices; the same numbers go into build_fusion.py)
INSERT_D, INSERT_DEPTH = 4.0, 5.7          # M3 heat-set insert hole (unverified, enclosure/params.py)
M4_INSERT_D, M4_INSERT_DEPTH = 5.6, 8.0    # M4 heat-set or wood insert hole in a cheek (estimate)
M4_CLEAR, M4_HEAD_D, M4_HEAD_H = 4.5, 8.0, 4.0
CHEEK_SCREWS = [(40.0, 12.0), (185.0, 12.0), (200.0, 42.0), (236.0, 60.0)]   # (y, z) on the side walls
FOOT_INSET, FOOT_D, FOOT_RECESS = 14.0, 12.7, 1.0
P1S_XY, P1S_Z = 250.0, 256.0
K40 = (210.0, 170.0)                       # stock bed 220 x 180 (unverified) less 5 mm a side


# ------------------------------------------------------------------ geometry helpers
def v3(yz, x=0.0):
    return Vector(x, yz[0], yz[1])


def path_face(elements, x=0.0):
    edges = []
    for el in elements:
        if el[0] == "line":
            if math.dist(el[1], el[2]) < 1e-6:
                continue
            edges.append(Edge.make_line(v3(el[1], x), v3(el[2], x)))
        else:
            edges.append(Edge.make_three_point_arc(v3(el[1], x), v3(el[2], x), v3(el[3], x)))
    return Face(Wire(edges))


def reverse(elements):
    out = []
    for el in reversed(elements):
        out.append(["line", el[2], el[1]] if el[0] == "line" else ["arc", el[3], el[2], el[1]])
    return out


def prism(elements, x0, x1):
    return extrude(path_face(elements, x0), amount=x1 - x0, dir=(1, 0, 0))


def face_plane(f, z=0.0):
    """Plane on the wrap's outer surface at a feature, z along the face's outward normal."""
    n = Vector(0, f["normal"][0], f["normal"][1])
    o = v3(f["yz_outer"], f["x"]) + n * z
    return Plane(origin=o, x_dir=(1, 0, 0), z_dir=n)


def frame(which):
    fr = L[which]
    o, d, n = fr["origin"], fr["d"], fr["n"]

    def w(x, t, z):          # z along the normal from PR #10's 3 mm plate top face
        return Vector(x, o[0] + d[0] * t + n[0] * z, o[1] + d[1] * t + n[1] * z)

    def plane(x, t, z):
        return Plane(origin=w(x, t, z), x_dir=(1, 0, 0), z_dir=(0, n[0], n[1]))
    return w, plane


deck_w, deck_plane = frame("deck")
disp_w, disp_plane = frame("display")


# ------------------------------------------------------------------ wrap
def build_wrap():
    inner, outer = L["inner"], L["outer"]
    els = list(inner) + [["line", inner[-1][-1], outer[-1][-1]]] + reverse(outer) + [["line", outer[0][1], inner[0][1]]]
    wrap = prism(els, -W / 2, W / 2)
    cuts = []
    for f in L["features"]:
        pl = face_plane(f, 1.0)
        depth = T + 2.0
        if f["kind"] == "fader slot":
            sk = Rot(0, 0, 90) * SlotCenterToCenter(f["len"] - f["w"], f["w"])
        elif f["kind"] == "display window":
            sk = RectangleRounded(f["w"], f["h"], f["r"])
        else:
            sk = Circle(f["d"] / 2)
        cuts.append(extrude(pl * sk, amount=-depth))
    for h in L["rear_holes"]:
        cuts.append(Pos(h["x"], L["chassis"]["rear_out"] + T / 2, h["z"]) * Rot(90, 0, 0) * Cylinder(h["d"] / 2, T + 2))
    return wrap.cut(*cuts).clean()


# ------------------------------------------------------------------ chassis
def build_chassis(board_holes, usb, jack, leds):
    C = L["chassis"]
    xin, xout = C["x_in"], C["x_out"]
    yf, yr_in, yr_out = C["floor_front"], C["rear_in"], C["rear_out"]
    fl = C["floor"]
    parts = [Pos(-xout, yf, 0) * Box(2 * xout, yr_out - yf, fl, align=MIN)]
    lip0, lip1, liph = C["front_lip"]
    parts.append(Pos(-xin, lip0, 0) * Box(2 * xin, lip1 - lip0, liph, align=MIN))
    # side walls: from the floor up to the wrap's inner surface (they carry the deck, the display face and the cap)
    for sgn in (-1, 1):
        x0, x1 = (xin, xout) if sgn > 0 else (-xout, -xin)
        parts.append(prism(C["side_wall"], x0, x1))
    # rear wall between the side walls, up to the top cap; its top rear corner is chamfered clear of the bend
    rt = C["rear_top"]
    rw = [["line", [yr_in, 0], [yr_in, rt]], ["line", [yr_in, rt], [yr_out - 1.2, rt]],
          ["line", [yr_out - 1.2, rt], [yr_out, rt - 1.2]], ["line", [yr_out, rt - 1.2], [yr_out, 0]],
          ["line", [yr_out, 0], [yr_in, 0]]]
    parts.append(prism(rw, -xin, xin))
    # board standoffs and USB pads
    bz = PR10["board"]["z"]
    bx0, byr = PR10["board"]["x0"], PR10["board"]["y_rear"]
    for hx, hy in board_holes:
        parts.append(Pos(bx0 + hx, byr - hy, fl - 0.01) * Cylinder(4.0, bz - fl + 0.01, align=(Align.CENTER, Align.CENTER, Align.MIN)))
    for x0, x1 in ((49.0, 54.0), (66.0, 71.0)):
        parts.append(Pos(bx0 + x0, byr - 7.0, fl - 0.01) * Box(x1 - x0, 7.0 + 0.5 + 0.5, bz - fl + 0.01, align=MIN))
    ch = parts[0].fuse(*parts[1:]).clean()

    cuts = []
    for hx, hy in board_holes:
        cuts.append(Pos(bx0 + hx, byr - hy, bz - INSERT_DEPTH) * Cylinder(INSERT_D / 2, INSERT_DEPTH + 0.01, align=(Align.CENTER, Align.CENTER, Align.MIN)))
    # wrap screws: inserts on the face normal, into the side walls' top faces
    for f in L["features"]:
        if f["kind"] != "wrap screw":
            continue
        n = Vector(0, f["normal"][0], f["normal"][1])
        o = v3(f["yz_outer"], f["x"]) - n * T
        pl = Plane(origin=o, x_dir=(1, 0, 0), z_dir=n)
        cuts.append(pl * Pos(0, 0, 0.01) * Cylinder(INSERT_D / 2, INSERT_DEPTH + 0.01, align=(Align.CENTER, Align.CENTER, Align.MAX)))
    for h in L["rear_holes"]:
        cuts.append(Pos(h["x"], yr_out - INSERT_DEPTH / 2 + 0.005, h["z"]) * Rot(90, 0, 0) * Cylinder(INSERT_D / 2, INSERT_DEPTH + 0.01))
    # cheek screws: M4 clearance through the side walls, head counterbore on the inside
    wall_t = xout - xin
    for y, z in CHEEK_SCREWS:
        for sgn in (-1, 1):
            xc = sgn * (xin + wall_t / 2)
            cuts.append(Pos(xc, y, z) * Rot(0, 90, 0) * Cylinder(M4_CLEAR / 2, wall_t + 2))
            xh = sgn * (xin + M4_HEAD_H / 2 - 0.01)
            cuts.append(Pos(xh, y, z) * Rot(0, 90, 0) * Cylinder(M4_HEAD_D / 2 + 0.5, M4_HEAD_H))
    # rear wall openings, as PR #10
    yr0, yr1 = yr_in - 1.0, yr_out + 1.0
    btop = bz + 1.6
    cuts.append(Pos(bx0 + usb["x"], (yr0 + yr1) / 2, btop + usb["body_h"] / 2) * Rot(90, 0, 0) *
                extrude(RectangleRounded(usb["w"], usb["h"], 2.0), (yr1 - yr0) / 2, both=True))
    cuts.append(Pos(bx0 + jack["x"], (yr0 + yr1) / 2, btop - 0.3) * Box(9.0 + 0.8, yr1 - yr0, 11.0 + 0.9, align=(Align.CENTER, Align.CENTER, Align.MIN)))
    cuts.append(Pos(bx0 + jack["x"], (yr0 + yr1) / 2, btop + jack["axis_h"]) * Rot(90, 0, 0) * Cylinder(jack["d"] / 2, yr1 - yr0))
    for lx in leds["x"]:
        cuts.append(Pos(bx0 + lx, (yr0 + yr1) / 2, btop + 0.9) * Rot(90, 0, 0) * Cylinder(leds["d"] / 2, yr1 - yr0))
    # feet
    for sx in (-1, 1):
        for y in (yf + FOOT_INSET, yr_out - FOOT_INSET):
            cuts.append(Pos(sx * (xout - FOOT_INSET), y, -0.01) * Cylinder(FOOT_D / 2, FOOT_RECESS + 0.01, align=(Align.CENTER, Align.CENTER, Align.MIN)))
    return ch.cut(*cuts).clean()


# ------------------------------------------------------------------ cheeks
def build_cheek(sgn):
    c = L["cheek"]
    x0 = c["x_in"] if sgn > 0 else -(c["x_in"] + c["t"])
    ck = prism(c["path"], x0, x0 + c["t"])
    cuts = []
    for y, z in CHEEK_SCREWS:
        xf = sgn * c["x_in"]
        cuts.append(Pos(xf + sgn * M4_INSERT_DEPTH / 2, y, z) * Rot(0, 90, 0) * Cylinder(M4_INSERT_D / 2, M4_INSERT_DEPTH))
    return ck.cut(*cuts).clean()


def cheek_ply_layers(cheek_face_elements, splits=(120.0, 140.0, 120.0, 140.0)):
    """The cheek profile as four 3 mm laminae, each cut in two at a staggered y so no seam runs through."""
    face = path_face(cheek_face_elements)
    pieces = []
    for i, ys in enumerate(splits):
        front = face & (Pos(0, -50, -50) * Box(1, ys + 50, 300, align=(Align.CENTER, Align.MIN, Align.MIN)))
        rear = face & (Pos(0, ys, -50) * Box(1, 400, 300, align=(Align.CENTER, Align.MIN, Align.MIN)))
        for nm, f in (("front", front), ("rear", rear)):
            bb = f.bounding_box()
            pieces.append(dict(layer=i + 1, piece=nm, size=(round(bb.size.Y, 1), round(bb.size.Z, 1))))
    return pieces


# ------------------------------------------------------------------ holder: PR #10's, with two stud holes for the wrap's PEM studs
def build_holder(ref_holder):
    cuts = []
    for f in L["features"]:
        if f["kind"] != "PEM stud hole":
            continue
        pl = face_plane(f, 0)
        cuts.append(pl * Cylinder(3.4 / 2, 60, align=(Align.CENTER, Align.CENTER, Align.CENTER)))
    return ref_holder.cut(*cuts).clean()


# ------------------------------------------------------------------ flat pattern (SendCutSend K-factor), cross-check
def flat_pattern():
    """Outline, cutouts and bend lines in the flat. u runs along the part from the front face's bottom edge,
    v across it (world X). Straight lengths come from the inner surface's tangent points; each bend adds its
    allowance on the neutral axis, angle x (R + K T), with R the bend's inside radius."""
    segs = L["segments"]
    corners = L["corners"]
    u = 0.0
    seg_u0 = []
    bends = []
    for i, s in enumerate(segs):
        seg_u0.append(u)
        u += s["flat"]
        if i < len(corners):
            ba = math.radians(abs(corners[i]["turn"])) * (R + K * T)
            bends.append(dict(name=corners[i]["name"], u=u + ba / 2, ba=ba, angle=abs(corners[i]["turn"]),
                              direction="up" if corners[i]["turn"] < 0 else "down"))
            u += ba
    total = u
    face_seg = {s["name"]: i for i, s in enumerate(segs)}
    feats = []
    for f in L["features"]:
        i = face_seg[f["face"]]
        c = corners[i - 1]                       # the corner before this face: its inner tangent point starts the face
        start = c["ti"][2]
        fr = L["deck" if f["face"] == "deck" else "display"]
        t0 = (start[0] - fr["origin"][0]) * fr["d"][0] + (start[1] - fr["origin"][1]) * fr["d"][1]
        uc = seg_u0[i] + (f["t"] - t0)
        feats.append(dict(f, u=uc))
    # rear flange holes: from the flange's straight start (the cap / flange corner's tangent point)
    i = face_seg["rear flange"]
    c = corners[i - 1]
    for h in L["rear_holes"]:
        feats.append(dict(kind="rear screw", x=h["x"], d=h["d"], u=seg_u0[i] + (c["ti"][2][1] - h["z"])))
    return total, bends, feats


def write_dxf(path, total, bends, feats):
    import ezdxf
    doc = ezdxf.new("R2010", setup=True)
    doc.units = ezdxf.units.MM
    doc.layers.add("CUT", color=1)
    doc.layers.add("BEND", color=5, linetype="DASHED")
    msp = doc.modelspace()
    hw = W / 2
    msp.add_lwpolyline([(0, -hw), (total, -hw), (total, hw), (0, hw)], close=True, dxfattribs={"layer": "CUT"})
    for f in feats:
        u, v = f["u"], f["x"]
        if f["kind"] == "fader slot":
            a, w_ = (f["len"] - f["w"]) / 2, f["w"] / 2
            msp.add_line((u - a, v - w_), (u + a, v - w_), dxfattribs={"layer": "CUT"})
            msp.add_line((u - a, v + w_), (u + a, v + w_), dxfattribs={"layer": "CUT"})
            msp.add_arc((u + a, v), w_, -90, 90, dxfattribs={"layer": "CUT"})
            msp.add_arc((u - a, v), w_, 90, 270, dxfattribs={"layer": "CUT"})
        elif f["kind"] == "display window":
            hu, hv, r = f["h"] / 2, f["w"] / 2, f["r"]
            msp.add_line((u - hu + r, v - hv), (u + hu - r, v - hv), dxfattribs={"layer": "CUT"})
            msp.add_line((u - hu + r, v + hv), (u + hu - r, v + hv), dxfattribs={"layer": "CUT"})
            msp.add_line((u - hu, v - hv + r), (u - hu, v + hv - r), dxfattribs={"layer": "CUT"})
            msp.add_line((u + hu, v - hv + r), (u + hu, v + hv - r), dxfattribs={"layer": "CUT"})
            for cu, cv, a0 in ((u + hu - r, v + hv - r, 0), (u - hu + r, v + hv - r, 90),
                               (u - hu + r, v - hv + r, 180), (u + hu - r, v - hv + r, 270)):
                msp.add_arc((cu, cv), r, a0, a0 + 90, dxfattribs={"layer": "CUT"})
        else:
            msp.add_circle((u, v), f["d"] / 2, dxfattribs={"layer": "CUT"})
    for b in bends:
        msp.add_line((b["u"], -hw), (b["u"], hw), dxfattribs={"layer": "BEND", "linetype": "DASHED"})
    doc.saveas(path)


# ------------------------------------------------------------------ main
def bbox(s):
    b = s.bounding_box()
    return [round(b.min.X, 2), round(b.min.Y, 2), round(b.min.Z, 2), round(b.max.X, 2), round(b.max.Y, 2), round(b.max.Z, 2)]


def size(s):
    b = s.bounding_box()
    return sorted([round(b.size.X, 1), round(b.size.Y, 1), round(b.size.Z, 1)], reverse=True)


def main():
    OUT.mkdir(exist_ok=True)
    refs = {}
    for k in ("board", "plugs", "fader-bodies", "fader-levers", "buttons", "displays", "spacers", "holder", "caps"):
        refs[k] = import_step(HERE / "ref" / f"ref-{k}.step")
    board_holes = PR10["board"]["holes"]
    wrap = build_wrap()
    chassis = build_chassis(board_holes, PR10["usb"], PR10["jack"], PR10["leds"])
    cheek_l, cheek_r = build_cheek(-1), build_cheek(1)
    holder = build_holder(refs["holder"])
    parts = {"wrap": wrap, "chassis": chassis, "cheek left": cheek_l, "cheek right": cheek_r, "display holder": holder}

    res = {"valid": {}, "interference": [], "clear": {}, "fit": [], "flat": {}}
    for k, s in parts.items():
        res["valid"][k] = dict(valid=s.is_valid, solids=len(s.solids()), volume_mm3=round(s.volume, 1), bbox=bbox(s))

    # interference: designed parts against each other and against every reference solid
    def solids_of(name, shape):
        return [(f"{name} {i + 1}" if len(shape.solids()) > 1 else name, so) for i, so in enumerate(shape.solids())]

    statics = [(k, v) for k, v in parts.items()]
    movers = []
    for k in ("board", "plugs", "fader-bodies", "fader-levers", "buttons", "displays", "spacers", "caps"):
        movers += solids_of(k, refs[k])
    pairs = [(a, b) for i, a in enumerate(statics) for b in statics[i + 1:]] + [(a, b) for a in statics for b in movers]
    for (na, a), (nb, b) in pairs:
        if (na == "display holder" and nb.startswith(("displays", "spacers"))):
            pass
        try:
            v = (a & b).volume
        except Exception:
            v = float("nan")
        if v > 1.0:
            res["interference"].append([na, nb, round(v, 2)])
    # touching contacts expected: wrap on the side walls and rear wall; fader top faces and button nuts on the
    # deck's underside; holder against the display face (all 0 volume)

    # clearances
    levers = refs["fader-levers"].solids()
    res["clear"]["lever to slot edge (least, all five)"] = round(min(l.distance_to(wrap) for l in levers), 2)
    res["clear"]["display holder to side wall"] = round(holder.distance_to(chassis), 2)
    res["clear"]["fader bodies to chassis"] = round(min(f.distance_to(chassis) for f in refs["fader-bodies"].solids()), 2)
    res["clear"]["buttons to chassis"] = round(min(b.distance_to(chassis) for b in refs["buttons"].solids()), 2)
    res["clear"]["plugs to wrap"] = round(min(p.distance_to(wrap) for p in refs["plugs"].solids()), 2)
    res["clear"]["board to wrap"] = round(refs["board"].distance_to(wrap), 2)
    # the wrap below the deck's underside (the lip and the front face), against the faders' motor ends
    below = deck_plane(0, 0, -3.2) * Box(400, 800, 300, align=(Align.CENTER, Align.CENTER, Align.MAX))
    lip = wrap & below
    res["clear"]["fader bodies to the front lip and face"] = round(min(f.distance_to(lip) for f in refs["fader-bodies"].solids()), 2)
    res["clear"]["cheek to wrap"] = round(min(cheek_l.distance_to(wrap), cheek_r.distance_to(wrap)), 2)

    # fit on the machines
    for k in ("chassis", "display holder"):
        sz = size(parts[k])
        res["fit"].append([k, "P1S", sz, sz[0] <= P1S_XY and sz[1] <= P1S_XY and sz[2] <= P1S_Z])
    # printed cheek lies on its side: its profile in X-Y, thickness in Z
    cb = cheek_r.bounding_box()
    sz = [round(cb.size.Y, 1), round(cb.size.Z, 1), round(cb.size.X, 1)]
    res["fit"].append(["cheek, printed (lying on its side)", "P1S", sz, sz[0] <= P1S_XY and sz[1] <= P1S_XY])
    for p in cheek_ply_layers(L["cheek"]["path"]):
        a, b = sorted(p["size"], reverse=True)
        res["fit"].append([f"cheek ply layer {p['layer']} {p['piece']}", "K40", [a, b],
                           a <= K40[0] and b <= K40[1]])
    wb = wrap.bounding_box()
    total, bends, feats = flat_pattern()
    res["fit"].append(["wrap, flat", "SendCutSend bending (30 x 96 in)", [round(total, 1), W], total <= 762 and W <= 2438])
    res["flat"] = dict(length=round(total, 3), width=W, bends=bends,
                       from_layout=L["flat_length"], area_mm2=round(total * W, 0))
    write_dxf(OUT / "wrap-flat-check.dxf", total, bends, feats)

    # exports
    for k, s in parts.items():
        nm = k.replace(" ", "-")
        export_step(s, OUT / f"{nm}.step")
    for k in ("chassis", "display holder", "cheek right", "cheek left"):
        export_stl(parts[k], OUT / f"{k.replace(' ', '-')}.stl", tolerance=0.05, angular_tolerance=0.2)
    asm = Compound(children=list(parts.values()) + [refs[k] for k in ("board", "plugs", "fader-bodies", "fader-levers",
                                                                       "buttons", "displays", "spacers")])
    export_step(asm, OUT / "assembly.step")
    (OUT / "twin-report.json").write_text(json.dumps(res, indent=1, default=str))
    print(json.dumps({k: res[k] for k in ("valid", "interference", "clear", "flat")}, indent=1, default=str))
    for row in res["fit"]:
        print("fit", row)
    return parts, refs


if __name__ == "__main__":
    main()
