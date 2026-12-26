"""Assembly, boolean interference check and clearance figures."""

from __future__ import annotations

import json
import math
from pathlib import Path

from build123d import Align, Box, Compound, Cylinder, Pos, Vector, import_step

import model as mdl
import params as P

g = P.get
HERE = Path(__file__).parent
BOARD = json.loads((HERE / "board" / "board.json").read_text())
_board_cache = {}

TOL = 1.0  # mm^3: smaller overlaps are faces touching, not collisions


def _bbox_rel(fp):
    """Footprint bbox, board-relative: x from the left edge, y in from the rear edge."""
    x0, y0, x1, y1 = BOARD["bbox"]
    b = fp["bbox"]
    return b[0] - x0, y1 - b[3], b[2] - x0, y1 - b[1]


def footprints():
    return {f["ref"]: f for f in BOARD["footprints"]}


def board_solid(lay):
    key = (round(lay.board_x0, 3), round(lay.board_y_rear, 3), round(lay.board_z, 3))
    if key not in _board_cache:
        b = import_step(HERE / "board" / "board.step")
        _board_cache[key] = Pos(lay.board_x0 - 50, lay.board_y_rear + 50, lay.board_z) * b
    return _board_cache[key]


def board_blocks(lay):
    """Parts with no 3D model in KiCad's export, as blocks from docs/pcb.md heights."""
    fps = footprints()
    top = lay.board_z + g("board_t")
    out = {}
    # J1 USB-C shell, J2 barrel jack: bodies from their footprints
    usb_w = g("usb_body_w")
    a = mdl.bw(lay, g("usb_x") - usb_w / 2, 6.35)
    out["J1 USB-C"] = Pos(a.X, a.Y, top) * Box(usb_w, 6.35 + g("usb_proud"), g("usb_body_h"),
                                              align=(Align.MIN, Align.MIN, Align.MIN))
    a = mdl.bw(lay, g("jack_x") - g("jack_w") / 2, 14.0 - g("jack_proud"))
    out["J2 jack"] = Pos(a.X, a.Y, top) * Box(g("jack_w"), 14.0, g("jack_h"), align=(Align.MIN, Align.MIN, Align.MIN))
    for ref, h in g("tall_parts").items():
        if ref == "J2":
            continue
        x0, y0, x1, y1 = _bbox_rel(fps[ref])
        c = mdl.bw(lay, (x0 + x1) / 2, (y0 + y1) / 2)
        if ref == "C14":
            out[ref] = Pos(c.X, c.Y, top) * Cylinder(4.0, h, align=(Align.CENTER, Align.CENTER, Align.MIN))
        else:
            out[ref] = Pos(c.X, c.Y, top) * Box(x1 - x0, y1 - y0, h, align=(Align.CENTER, Align.CENTER, Align.MIN))
    return out


def plug_blocks(lay):
    """Plug solids over the cable headers: the housing plus the room its wire needs."""
    return {k: mdl.box_solid(v["reach"]) for k, v in mdl.plug_boxes(lay).items()}


def assemble(lay, with_board=True, with_plugs=True):
    # the bezel without its grip ribs: they press into the display plate's opening by design
    statics = {"case": mdl.build_case(lay), "display bezel": mdl.build_bezel(lay, grip=False)}
    for which, label in ((1, "fader plate"), (2, "display plate")):
        pieces = mdl.piece_solids(lay, which)
        if len(pieces) == 1:
            statics[label] = pieces[0]
        else:
            for i, pc in enumerate(pieces):
                statics[f"{label} {chr(65 + i)}"] = pc
    parts = {}
    if with_board:
        parts["board"] = board_solid(lay)
    parts.update(board_blocks(lay))
    if with_plugs:
        parts.update(plug_blocks(lay))
    for i, (body, lever) in enumerate(mdl.fader_blocks(lay)):
        parts[f"fader {i + 1} body"] = body
        parts[f"fader {i + 1} lever"] = lever
    for i, (head, thread, nut, body) in enumerate(mdl.button_blocks(lay)):
        parts[f"button {i + 1} head"] = head
        parts[f"button {i + 1} thread"] = thread
        parts[f"button {i + 1} nut"] = nut
        parts[f"button {i + 1} body"] = body
    for i, (pcb, glass, back, plug) in enumerate(mdl.oled_blocks(lay)):
        parts[f"display {i + 1} board"] = pcb
        parts[f"display {i + 1} glass"] = glass
        parts[f"display {i + 1} back parts"] = back
        parts[f"display {i + 1} plug"] = plug
    return statics, parts


def _overlap(a, b):
    ba, bb = a.bounding_box(), b.bounding_box()
    if (ba.max.X < bb.min.X or bb.max.X < ba.min.X or ba.max.Y < bb.min.Y or bb.max.Y < ba.min.Y
            or ba.max.Z < bb.min.Z or bb.max.Z < ba.min.Z):
        return 0.0
    try:
        v = (a & b).volume
    except Exception:  # a failed boolean is reported, not hidden
        return float("nan")
    return v


def _group(name):
    if name in ("board", "C14", "F1", "F2") or name.startswith(("J1 ", "J2 ")):
        return "board"
    for pre in ("fader", "button", "display", "plug"):
        if name.startswith(pre):
            return name.split(" ")[0] + " " + name.split(" ")[1]
    return name


def interference(statics, parts):
    hits = []
    names = list(parts)
    for sn, s in statics.items():
        for pn in names:
            v = _overlap(s, parts[pn])
            if v != v or v > TOL:
                hits.append((sn, pn, v))
    # parts against each other (not within one part's own blocks)
    for i, an in enumerate(names):
        for bn in names[i + 1:]:
            if _group(an) == _group(bn):
                continue
            if an == "board" and bn.startswith("plug") or bn == "board" and an.startswith("plug"):
                continue  # a plug sits over its header's pins by design
            v = _overlap(parts[an], parts[bn])
            if v != v or v > TOL:
                hits.append((an, bn, v))
    # the statics against each other (the plates sit on the case)
    sn = list(statics)
    for i, an in enumerate(sn):
        for bn in sn[i + 1:]:
            v = _overlap(statics[an], statics[bn])
            if v != v or v > TOL:
                hits.append((an, bn, v))
    return hits


# ----------------------------------------------------------------- vertical clearances

def _is_fader(name):
    return name.startswith("fader") and name.endswith("body")


def _required(kind, hname):
    fb = g("fader_below_clear")
    if kind == "floor":
        return fb if _is_fader(hname) else g("floor_clear")
    if kind == "board":
        return fb if _is_fader(hname) else g("board_clear")
    if kind == "plug":
        if g("headers") == "straight":
            need = g("headroom") - g("plug_h")
            return max(need, fb) if _is_fader(hname) else need
        return fb if _is_fader(hname) else g("plug_clear")
    if kind == "tall":
        return fb if _is_fader(hname) else g("tall_clear")
    raise ValueError(kind)


def fixed_items(lay):
    """(name, kind, (x0, x1, y0, y1), z_top): what sits on the floor or the board and stays put
    when the front height changes."""
    top = lay.board_z + g("board_t")
    out = []
    for k, v in mdl.plug_boxes(lay).items():
        b = v["reach"]
        out.append((k.replace("plug ", ""), "plug", b[:4], b[5]))
    for k, sh in board_blocks(lay).items():
        if k.startswith(("C14", "F1", "F2")):
            bb = sh.bounding_box()
            out.append((k, "tall", (bb.min.X, bb.max.X, bb.min.Y, bb.max.Y), bb.max.Z))
    a, b = mdl.bw(lay, 0, g("board_d")), mdl.bw(lay, g("board_w"), 0)
    out.append(("board", "board", (a.X, b.X, a.Y, b.Y), top))
    w, ws = g("wall"), lay.wall_side
    out.append(("floor", "floor", (-lay.W / 2 + ws, lay.W / 2 - ws, g("front_wall"), lay.D - w), g("floor")))
    return out


def hanging_items(statics, parts):
    """Everything that hangs from the plates and so rises one for one with the front height."""
    out = {k: v for k, v in statics.items() if k == "case" or k.startswith("display")}
    for k, v in parts.items():
        if k.startswith(("fader", "button")) and k.endswith(("body", "nut")):
            out[k] = v
        elif k.startswith("display") and k.endswith(("board", "back parts", "plug")):
            out[k] = v
    return out


def vertical_gaps(lay, statics, parts):
    """Per fixed item and hanging item above it: (fixed, kind, hanging, gap, required). The gap is from the
    fixed item's top to the lowest point of the hanging item inside the fixed item's footprint."""
    hang = hanging_items(statics, parts)
    res = []
    for fname, kind, (x0, x1, y0, y1), zt in fixed_items(lay):
        col = Pos(x0, y0, zt) * Box(x1 - x0, y1 - y0, 400, align=(Align.MIN, Align.MIN, Align.MIN))
        cb = col.bounding_box()
        for hn, h in hang.items():
            if kind == "floor" and not (hn.startswith("fader") or hn.startswith("button")):
                continue
            hb = h.bounding_box()
            if hb.max.X < cb.min.X or cb.max.X < hb.min.X or hb.max.Y < cb.min.Y or cb.max.Y < hb.min.Y:
                continue
            try:
                inter = col & h
            except Exception:
                res.append((fname, kind, hn, float("nan"), _required(kind, hn)))
                continue
            if inter.volume > 0.01:
                res.append((fname, kind, hn, inter.bounding_box().min.Z - zt, _required(kind, hn)))
    return res


def headroom(lay, gaps):
    """Free height above the board top over each plug, and what limits it."""
    top = lay.board_z + g("board_t")
    zt = {n: z for n, k, _, z in fixed_items(lay) if k == "plug"}
    out = {}
    for fname, kind, hn, gap, req in gaps:
        if kind != "plug":
            continue
        h = zt[fname] - top + gap
        if fname not in out or h < out[fname][0]:
            out[fname] = (h, hn, gap, req)
    for n in zt:
        out.setdefault(n, (250.0, "nothing", 250.0, 0.0))
    return out


def clearances(lay, statics, parts):
    top = lay.board_z + g("board_t")
    fl = g("floor")
    c = {}
    fb = [parts[f"fader {i} body"].bounding_box() for i in range(1, 6)]
    c["fader body lowest point above the floor (mm)"] = min(b.min.Z for b in fb) - fl
    bb = [parts[f"button {i} body"].bounding_box() for i in range(1, 6)]
    c["button body lowest point above the floor (mm)"] = min(b.min.Z for b in bb) - fl
    c["button thread spare (mm)"] = g("btn_thread_len") - (g("plate_t") + g("btn_nut_t") + g("btn_washer_t"))
    a = mdl.bw(lay, 0, g("board_d"))
    prism = Pos(a.X, a.Y, top) * Box(g("board_w"), g("board_d"), 300, align=(Align.MIN, Align.MIN, Align.MIN))
    for kind, n in (("fader", "body"), ("button", "body")):
        zs = []
        for i in range(1, 6):
            inter = parts[f"{kind} {i} {n}"] & prism
            if inter.volume > 0.01:
                zs.append(inter.bounding_box().min.Z - top)
        c[f"{kind} body over the board: lowest point above the board top (mm)"] = min(zs) if zs else None
    c["display plug lowest point above the board top (mm)"] = min(
        parts[f"display {i} plug"].bounding_box().min.Z for i in range(1, 6)) - top
    return c


# ----------------------------------------------------------------- the fader plate's supports

def support_probes(lay):
    """Named (s, t) points, one on each surface the fader plate rests on."""
    p1 = lay.p1
    lw, L, w = g("ledge_w"), p1.length, p1.width
    pr = {"front ledge": (0.0, lw / 2), "bend lip": (0.0, L - lw / 2),
          "left side ledge": (-(w / 2 - lw / 2), L / 2 + 12), "right side ledge": (w / 2 - lw / 2, L / 2 + 12)}
    for i, x in enumerate(lay.rib_x):
        pr[f"rib {i + 1}"] = (x, L / 2 + 3.0)
    for t0, t1, end in lay.xribs:
        for i, x in enumerate(lay.chan_x):
            pr[f"{end} cross rib, channel {i + 1}"] = (x, (t0 + t1) / 2)
    for x, t in mdl.xrib_screws(lay):
        if any(abs(x - r) < 0.01 for r in lay.rib_x):
            pr[f"boss at s {x:.0f}, t {t:.0f}"] = (x + 2.5, t)
    for x, t in mdl.rib_posts(lay):
        pr[f"post at s {x:.0f}, t {t:.0f}"] = (x + 2.5, t)
    for x in mdl.plate_seams(lay, 1):
        for sg in (-1, 1):
            pr[f"seam land at s {x:.0f}, {'left' if sg < 0 else 'right'}"] = (x + sg * (g("seam_land_half") - 1), L / 2)
    return pr


def coplanarity(lay, case):
    """Every upward face under the fader plate's footprint near its underside, and how far each is from the
    underside plane. Returns (largest deviation, number of faces, probe results)."""
    from build123d import GeomType
    p1 = lay.p1
    pt = g("plate_t")
    n, d = p1.n, p1.d
    P0 = p1.w(0, 0, -pt)
    worst, count = 0.0, 0
    for f in case.faces():
        if f.geom_type != GeomType.PLANE:
            continue
        if f.normal_at().dot(n) < 0.9999:
            continue
        vs = [v.center() if hasattr(v, "center") else Vector(v) for v in f.vertices()]
        dist = [(v - P0).dot(n) for v in vs]
        if max(abs(x) for x in dist) > 2.0:
            continue
        c = f.center()
        s, t = c.X, (c - P0).dot(d)
        if abs(s) > p1.width / 2 or not (0.0 <= t <= p1.length):
            continue  # only where the plate itself lies (the pocket's 0.3 mm fit gap carries nothing)
        count += 1
        worst = max(worst, max(abs(x) for x in dist))
    probes = {}
    for name, (s, t) in support_probes(lay).items():
        below = case.is_inside(p1.w(s, t, -pt - 0.05))
        above = case.is_inside(p1.w(s, t, -pt + 0.05))
        probes[name] = below and not above
    return worst, count, probes


# ----------------------------------------------------------------- fit on the machines

def printed_fit(bboxes):
    """{part: (x, y, z, fits)} against the P1S design limit."""
    xy, zmax = g("printer_xy_limit"), g("printer_bed")
    out = {}
    for k, (x, y, z) in bboxes.items():
        out[k] = (x, y, z, x <= xy and y <= xy and z <= zmax)
    return out


def laser_fit(sizes):
    """{piece: (w, h, fits the design bed, fits stock, fits nominal)}; sizes are the cut paths' extents."""
    m = g("laser_clamp_margin")
    work = mdl.laser_work_area()
    stock = (g("laser_bed_x_stock") - 2 * m, g("laser_bed_y_stock") - 2 * m)
    nom = (g("laser_bed_x") - 2 * m, g("laser_bed_y") - 2 * m)
    return {k: (w, h, mdl.fits_area(w, h, *work), mdl.fits_area(w, h, *stock), mdl.fits_area(w, h, *nom))
            for k, (w, h) in sizes.items()}


def lever_exposure():
    """Lever tip above the plate top, for 3 mm and 2 mm plates."""
    return {t: g("lever_above_frame") - t for t in (3.0, 2.0)}


# ----------------------------------------------------------------- front edge and tipping

def _dist_seg(p, a, b):
    ax, az = a
    bx, bz = b
    dx, dz = bx - ax, bz - az
    L2 = dx * dx + dz * dz
    k = 0.0 if L2 == 0 else max(0.0, min(1.0, ((p[0] - ax) * dx + (p[1] - az) * dz) / L2))
    return math.hypot(p[0] - ax - k * dx, p[1] - az - k * dz)


def front_edge_checks(lay):
    """Figures for the front edge: flat lip left by the fillet, wall left round the plate pocket, wall left
    behind the step-back, and the overhangs."""
    fe = lay.front
    pt, fit, fw, wall = g("plate_t"), g("plate_fit"), g("front_wall"), g("wall")
    p1 = lay.p1
    pocket_top = p1.w(0, -fit, 0)
    pocket_bot = p1.w(0, -fit, -pt)
    out = {"lip flat strip between fillet and plate pocket": pocket_top.Y - fe["Ttop"][0]}
    # outer surface near the pocket: the arc, sampled, and the front lines below it
    C, R = fe["C"], fe["R"]
    a0 = math.atan2(fe["Ttop"][1] - C[1], fe["Ttop"][0] - C[0])
    a1 = math.atan2(fe["T"][1] - C[1], fe["T"][0] - C[0])
    if a1 < a0:  # the arc runs anticlockwise from the top tangent, over the front, to the face
        a1 += 2 * math.pi
    arc = [(C[0] + R * math.cos(a0 + (a1 - a0) * i / 200), C[1] + R * math.sin(a0 + (a1 - a0) * i / 200))
           for i in range(201)]
    outline = arc + mdl._front_lines(lay)[1:]
    q = (pocket_bot.Y, pocket_bot.Z)
    out["wall round the plate pocket's front edge"] = min(_dist_seg(q, outline[i], outline[i + 1])
                                                          for i in range(len(outline) - 1))
    fl = g("floor")
    if g("stepback") == "raked":
        out["front wall behind the step-back"] = fw - fe["yL"](fl)
    elif g("stepback") == "plinth":
        out["front wall behind the step-back"] = fw - g("plinth_setback")
    else:
        out["front wall behind the step-back"] = fw
    out["wall at a front corner, at the floor"] = mdl.front_corner_wall(lay, fl)
    out["side wall behind the step-back"] = lay.wall_side - (fe["side_setback"] if g("stepback_sides") else 0.0)
    out["overhang of the front face, deg from vertical"] = math.degrees(fe["alpha"])
    out["overhang of the plinth chamfer, deg from vertical"] = 45.0 if g("stepback") == "plinth" else 0.0
    return out


def tipping(lay):
    """A push on a fader's lever tip at the front end of its travel, along the plate's normal (into the plate)
    and straight down: where each push line meets the desk, against the front foot line. Positive: the push
    falls behind the feet, so it presses the unit onto them and cannot tip it."""
    p1 = lay.p1
    a = math.radians(p1.angle)
    t = lay.slot_t - g("fader_travel") / 2
    P = p1.w(0, t, mdl.lever_top())
    y_feet = min(y for _, y in mdl.foot_positions(lay))
    y_floor_edge = mdl.footprint(lay)[0]
    y_normal = P.Y + P.Z * math.tan(a)
    return {"lever tip at the front of travel, y": P.Y, "lever tip height above the desk": P.Z,
            "front foot line, y": y_feet, "footprint's front edge, y": y_floor_edge,
            "plate-normal push meets the desk, y": y_normal,
            "margin, plate-normal push": y_normal - y_feet, "margin, vertical push": P.Y - y_feet}


# ----------------------------------------------------------------- exported solids and meshes

def solid_health(shape):
    """OCC's validity check, and the solid and shell counts (one shell per solid: no sealed voids)."""
    return {"valid": bool(shape.is_valid), "solids": len(shape.solids()), "shells": len(shape.shells())}


def stl_health(path):
    """Triangles, open (boundary) edges and non-manifold edges of an STL, after merging coincident points."""
    import vtk
    r = vtk.vtkSTLReader()
    r.SetFileName(str(path))
    clean = vtk.vtkCleanPolyData()
    clean.SetInputConnection(r.GetOutputPort())
    clean.Update()
    out = {"triangles": clean.GetOutput().GetNumberOfPolys()}
    for name, on in (("open", "BoundaryEdgesOn"), ("non-manifold", "NonManifoldEdgesOn")):
        fe = vtk.vtkFeatureEdges()
        fe.SetInputConnection(clean.GetOutputPort())
        fe.BoundaryEdgesOff()
        fe.FeatureEdgesOff()
        fe.ManifoldEdgesOff()
        fe.NonManifoldEdgesOff()
        getattr(fe, on)()
        fe.Update()
        out[name] = fe.GetOutput().GetNumberOfCells()
    return out


# ----------------------------------------------------------------- the build fails on any of these

def failures(res):
    """Everything in a variant's results that must stop the build."""
    bad = []
    for a, b, v in res.get("hits", []):
        bad.append(f"collision: {a} against {b} ({v:.1f} mm^3)")
    for fname, kind, hn, gap, req in res.get("gaps", []):
        if not gap >= req - 0.05:
            bad.append(f"clearance: {hn} over {fname} has {gap:.1f} mm, needs {req:.1f}")
    if "coplanarity" in res:
        worst, _, probes = res["coplanarity"]
        if worst > 0.01:
            bad.append(f"coplanarity: a fader-plate support is {worst:.3f} mm off the plate's underside plane")
        for k, ok in probes.items():
            if not ok:
                bad.append(f"coplanarity: no support surface in the plate's plane at the {k}")
    for end, (what, dist) in res.get("supports", {}).items():
        if dist > g("fader_support_gap") + 1e-6:
            bad.append(f"fader {end} end: {what} is {dist:.1f} mm from the screw (limit {g('fader_support_gap')})")
    for k, (x, y, z, ok) in res.get("printed_fit", {}).items():
        if not ok:
            bad.append(f"P1S: {k} is {x:.1f} x {y:.1f} x {z:.1f}, over {g('printer_xy_limit'):.0f} x "
                       f"{g('printer_xy_limit'):.0f} x {g('printer_bed'):.0f}")
    for k, (w, h, ok, _, _) in res.get("laser_fit", {}).items():
        if not ok:
            bad.append(f"K40: {k} is {w:.1f} x {h:.1f}, over the work area {mdl.laser_work_area()}")
    for which, items in res.get("straddle", {}).items():
        for it in items:
            bad.append(f"{which}: feature crosses a seam: {it}")
    for k, h in res.get("solids", {}).items():
        if not h["valid"] or h["shells"] != h["solids"]:
            bad.append(f"solid: {k} is not a valid solid (valid {h['valid']}, {h['solids']} solids, "
                       f"{h['shells']} shells)")
    for k, h in res.get("stl", {}).items():
        if h["open"] or h["non-manifold"]:
            bad.append(f"STL: {k} has {h['open']} open and {h['non-manifold']} non-manifold edges")
    fe = res.get("front_edge")
    if fe:
        wall = g("wall")
        for k, v in fe.items():
            if k.startswith("lip flat") and v < g("lip_flat_min") - 1e-6:
                bad.append(f"front edge: {k} is {v:.2f} mm, under lip_flat_min {g('lip_flat_min')}")
            elif k.startswith(("wall", "front wall", "side wall")) and v < wall - 1e-6:
                bad.append(f"front edge: {k} is {v:.2f} mm, under the {wall} mm wall")
            elif k.startswith("overhang") and v > 45.0 + 1e-6:
                bad.append(f"front edge: {k} is {v:.1f}, over 45 (needs support)")
        if g("front_wall") < g("corner_r"):
            bad.append("front edge: front_wall under corner_r leaves the front corners thin")
    tp = res.get("tipping")
    if tp and min(tp["margin, plate-normal push"], tp["margin, vertical push"]) < 0:
        bad.append("tipping: a push on a fader's front end meets the desk in front of the front feet")
    for which, ok in res.get("split_ok", {}).items():
        if not ok:
            bad.append(f"{which}: no set of seams on the ribs fits the K40 work area")
    return bad
