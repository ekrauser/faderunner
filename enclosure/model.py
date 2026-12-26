"""faderunner enclosure: layout, printed parts, plates and stand-in blocks.

World frame: X across the unit (0 at the centre, + to the user's right),
Y from the front face (0) to the back, Z up from the printer bed (0).

Each plate has its own frame (Plate): origin at the plate's top face, front
edge, centre line; local s = world X, t up the slope along the plate, z along
the plate's normal (out of the top face). The plate occupies z in [-plate_t, 0].
"""

from __future__ import annotations

import json
import math
from pathlib import Path
from dataclasses import dataclass, field

from build123d import (
    Align, Axis, Box, Circle, Cone, Cylinder, Location, Matrix, Plane, Polygon, Pos,
    Rectangle, RectangleRounded, Rot, SlotCenterToCenter, Solid, Compound,
    Text, Vector, extrude, Part, Sketch, Line, ThreePointArc, make_face, loft, fillet,
)

import params as P

MIN = (Align.MIN, Align.MIN, Align.MIN)
CEN = (Align.CENTER, Align.CENTER, Align.CENTER)
FONT = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"


def g(name):
    return P.get(name)


# ----------------------------------------------------------------- helpers

@dataclass
class PlateFrame:
    origin: Vector          # world point: plate top face, front edge, x = 0
    angle: float            # degrees from horizontal
    length: float           # along t
    width: float            # along s

    @property
    def d(self) -> Vector:  # up the slope
        a = math.radians(self.angle)
        return Vector(0, math.cos(a), math.sin(a))

    @property
    def n(self) -> Vector:  # normal, out of the top face
        a = math.radians(self.angle)
        return Vector(0, -math.sin(a), math.cos(a))

    def plane(self, s=0.0, t=0.0, z=0.0) -> Plane:
        return Plane(origin=self.w(s, t, z), x_dir=(1, 0, 0), z_dir=self.n)

    def w(self, s, t, z=0.0) -> Vector:
        return self.origin + Vector(s, 0, 0) + self.d * t + self.n * z

    def place(self, shape, s=0.0, t=0.0, z=0.0):
        return self.plane(s, t, z).location * shape

    def box(self, s0, s1, t0, t1, z0, z1):
        return self.place(Box(s1 - s0, t1 - t0, z1 - z0, align=MIN), s0, t0, z0)


def side_prism(pts_yz, x0, x1):
    """Polygon in the world YZ plane (y, z), extruded across X from x0 to x1."""
    face = Plane.YZ * Polygon(*pts_yz, align=None)
    return Pos(x0, 0, 0) * extrude(face, amount=x1 - x0, dir=(1, 0, 0))


def vcyl(x, y, z0, z1, d):
    return Pos(x, y, z0) * Cylinder(d / 2, z1 - z0, align=(Align.CENTER, Align.CENTER, Align.MIN))


def vcone_down(x, y, z_top, d):
    """45-degree cone under a vertical boss, so it prints without support."""
    h = d / 2
    return Pos(x, y, z_top - h) * Cone(0.01, d / 2, h, align=(Align.CENTER, Align.CENTER, Align.MIN))


def fuse_all(shapes):
    shapes = [s for s in shapes if s is not None]
    out = shapes[0]
    if len(shapes) > 1:
        out = out.fuse(*shapes[1:])
    return out.clean()


def yz_on_line(frame: PlateFrame, t, z):
    p = frame.w(0, t, z)
    return (p.Y, p.Z)


def line_intersect(p, dp, q, dq):
    """Intersection of p + a*dp and q + b*dq in 2D."""
    (px, py), (dpx, dpy), (qx, qy), (dqx, dqy) = p, dp, q, dq
    den = dpx * dqy - dpy * dqx
    a = ((qx - px) * dqy - (qy - py) * dqx) / den
    return (px + a * dpx, py + a * dpy)


# ----------------------------------------------------------------- layout

@dataclass
class Layout:
    oled: dict
    pitch: float
    chan_x: list
    rib_x: list
    W: float
    D: float
    H_rear: float
    p1: PlateFrame
    p2: PlateFrame
    crease: tuple
    fader_t0: float
    fader_t1: float
    slot_t: float
    btn_t: float
    module_t: float
    board_x0: float
    board_y_rear: float
    board_z: float
    front_h: float = 0.0
    wall_side: float = 3.0
    front: dict = field(default_factory=dict)      # the front edge's profile, front_edge()
    xribs: list = field(default_factory=list)      # (t0, t1, end) cross ribs under the fader plate
    supports: dict = field(default_factory=dict)   # fader end -> (support, distance from its screw)
    notes: dict = field(default_factory=dict)


def layout() -> Layout:
    oled = g(f"oled_{g('display')}")
    pt = g("plate_t")
    fit = g("plate_fit")
    lw = g("ledge_w")
    lip_above = g("lip_above_plate")
    wall = g("wall")

    # channel pitch: the widest thing a channel holds side by side
    need = {
        "display module": oled["board_w"] + g("module_gap"),
        "fader body and rib": g("fader_body_w") + g("rib_t") + 2 * 3.0,
        "button nut and rib": g("btn_nut_d") + g("rib_t") + 2 * 2.0,
    }
    pitch = g("pitch") or math.ceil(max(need.values()) * 2) / 2
    chan_x = [(i - 2) * pitch for i in range(5)]
    rib_x = [(i - 1.5) * pitch for i in range(4)]

    # plate width: displays (with the holder's tabs) or faders/buttons, whichever is wider
    half_disp = 2 * pitch + oled["board_w"] / 2 + g("module_room_side") + g("display_side_room")
    half_fader = 2 * pitch + max(g("fader_body_w"), g("btn_nut_d"), g("btn_head_d")) / 2 + g("side_margin") + lw
    plate_w = 2 * max(half_disp, half_fader)
    Hf0 = g("front_h") if g("front_h") is not None else g("front_h_min")
    fe = front_edge(Hf0)
    wall_side = wall + (fe["side_setback"] if g("stepback_sides") else 0.0)
    W = plate_w + 2 * (fit + wall_side)

    # fader plate, along t from its front edge. Each fader end needs a support within
    # fader_support_gap of its screw: the front ledge, the bend lip, or a cross rib
    a = lw + g("front_margin")
    L = g("fader_body_len")
    nut_r = g("btn_nut_d") / 2
    head_r = g("btn_head_d") / 2
    scr_r = g("screw_head_d") / 2
    # the holes' midpoint is nearer the motor end; off is that shift along t
    off = g("fader_hole_offset") * (-1 if g("fader_pins_end") == "rear" else 1)
    scr_off = (L - g("fader_screw_pitch")) / 2 if g("fader_screws") else 0.0
    scr_f, scr_b = (scr_off + off, scr_off - off) if g("fader_screws") else (0.0, 0.0)  # from the frame's ends
    gap_max = g("fader_support_gap")
    xt, xg = g("rib_t"), g("xrib_gap")
    xribs, supports = [], {}
    if g("buttons") == "above":
        f0 = a
        if f0 + scr_f - lw > gap_max:          # ledge too far: cross rib in front of the fader
            xribs.append((a, a + xt, "front"))
            f0 = a + xt + xg
            supports["front"] = ("cross rib", f0 + scr_f - (a + xt))
        else:
            supports["front"] = ("front ledge", f0 + scr_f - lw)
        f1 = f0 + L
        # the button is behind the fader, so its rear end always needs a cross rib
        xribs.append((f1 + xg, f1 + xg + xt, "rear"))
        supports["rear"] = ("cross rib", xg + scr_b)
        btn = max(f1 + xg + xt + g("btn_gap") + nut_r, f1 - scr_b + scr_r + 1.0 + head_r)
        L1 = btn + nut_r + g("rear_margin") + lw
    elif g("buttons") == "below":
        btn = a + nut_r
        f0 = max(btn + nut_r + g("btn_gap"), btn + head_r + 1.0 + scr_r - scr_f)
        # the button is in front of the fader, so its front end always needs a cross rib
        x0 = btn + nut_r + g("btn_gap")
        xribs.append((x0, x0 + xt, "front"))
        f0 = max(f0, x0 + xt + xg)
        supports["front"] = ("cross rib", f0 + scr_f - (x0 + xt))
        f1 = f0 + L
        L1 = f1 + g("rear_margin") + lw
        if (L1 - lw) - (f1 - scr_b) > gap_max:  # lip too far: cross rib behind the fader
            xribs.append((f1 + xg, f1 + xg + xt, "rear"))
            L1 = f1 + xg + xt + g("rear_margin") + lw
            supports["rear"] = ("cross rib", xg + scr_b)
        else:
            supports["rear"] = ("bend lip", (L1 - lw) - (f1 - scr_b))
    else:
        raise ValueError("buttons must be 'above' or 'below'")
    slot_t = (f0 + f1) / 2 + off

    # display plate
    mod_h = oled["board_h"] + 2 * g("module_room_side")
    module_t = lw + g("display_margin") + g("module_room_ends") + mod_h / 2
    # the rear ledge's 45 deg face drifts towards the holder as it goes down
    a2r = math.radians(g("display_angle"))
    k = max(0.0, (math.sin(a2r) - math.cos(a2r)) / (math.sin(a2r) + math.cos(a2r)))
    hold_depth = pcb_gap(oled) + oled["board_t"] + oled["back_parts_h"] + g("module_room_back")
    L2 = module_t + mod_h / 2 + g("module_room_ends") + g("display_margin") + lw + k * (hold_depth + 1)

    # place the plates: front wall, fader plate, bend strip, display plate, rear wall
    a1, a2 = math.radians(g("fader_angle")), math.radians(g("display_angle"))
    Hf = g("front_h") if g("front_h") is not None else g("front_h_min")
    # top line 1 passes through (0, Hf); plate 1's top face is lip_above below it
    n1 = Vector(0, -math.sin(a1), math.cos(a1))
    d1 = Vector(0, math.cos(a1), math.sin(a1))
    y0 = g("front_wall") + fit
    top1_at_y0 = Vector(0, y0, Hf + y0 * math.tan(a1))
    o1 = top1_at_y0 - n1 * lip_above
    p1 = PlateFrame(o1, g("fader_angle"), L1, plate_w)
    # crease on the top line, half the bend strip past plate 1's pocket
    crease = top1_at_y0 + d1 * (L1 + fit + g("lip_bar") / 2)
    d2 = Vector(0, math.cos(a2), math.sin(a2))
    n2 = Vector(0, -math.sin(a2), math.cos(a2))
    o2 = crease + d2 * (g("lip_bar") / 2 + fit) - n2 * lip_above
    p2 = PlateFrame(o2, g("display_angle"), L2, plate_w)
    # behind the display plate a flat cap runs back to the rear wall; it is as deep as the
    # holder's lower rear corner needs (a steep plate's underside reaches back past its top edge)
    top_corner = o2 + d2 * (L2 + fit) + n2 * lip_above
    t_hold_rear = module_t + mod_h / 2 + g("module_room_ends")
    hold_corner = o2 + d2 * t_hold_rear - n2 * (pt + hold_depth)
    rear_inner = max(top_corner.Y + g("rear_cap_min"), hold_corner.Y + 2.0)
    D = rear_inner + wall
    H_rear = top_corner.Z

    board_z = g("floor") + g("standoff_h")
    board_y_rear = rear_inner - g("board_rear_gap")
    board_x0 = g("board_x_offset") - g("board_w") / 2

    return Layout(oled, pitch, chan_x, rib_x, W, D, H_rear, p1, p2, (crease.Y, crease.Z),
                  f0, f1, slot_t, btn, module_t + oled["shift"], board_x0, board_y_rear, board_z,
                  front_h=Hf, wall_side=wall_side, front=fe, xribs=xribs, supports=supports,
                  notes={"pitch_need": need, "cap_y": top_corner.Y})


# board-relative (x from the left edge, y in from the rear edge) to world
def bw(lay: Layout, x, y, z=None):
    return Vector(lay.board_x0 + x, lay.board_y_rear - y, lay.board_z if z is None else z)


# ----------------------------------------------------------------- board headers and their plugs

BOARD = json.loads((Path(__file__).parent / "board" / "board.json").read_text())
GROUPS = {"FADER": "fader", "DISPLAY": "display", "SWITCH": "switch", "BUTTON LED": "led", "MOTOR": "motor",
          "DEBUG": "debug"}


def bbox_rel(fp):
    """Footprint bbox, board-relative: x from the left edge, y in from the rear edge."""
    x0, y0, x1, y1 = BOARD["bbox"]
    b = fp["bbox"]
    return b[0] - x0, y1 - b[3], b[2] - x0, y1 - b[1]


def cable_headers():
    """Headers that take a cable: faders, motors, displays, switches, button LEDs (and J3 if fitted)."""
    out = {}
    for f in BOARD["footprints"]:
        r = f["ref"]
        if r.startswith("J") and len(r) == 4 and r[1] in "12345":
            out[r] = f
        elif r == "J3" and g("j3") != "unfitted":
            out[r] = f
    return out


def plug_boxes(lay: Layout):
    """Per cable header: world boxes (x0, x1, y0, y1, z0, z1) for the plug's housing and for its reach
    (housing plus the room its wire needs). Straight headers: the two are the same vertical block."""
    top = lay.board_z + g("board_t")
    out = {}
    for ref, fp in cable_headers().items():
        x0, y0, x1, y1 = bbox_rel(fp)
        name = f"{ref} {fp['value']}"
        grp = GROUPS[fp["value"]]
        if grp == "debug":   # fitted straight, no plug in service: the header's own pins
            a, b = bw(lay, x0, y1), bw(lay, x1, y0)
            box = (a.X, b.X, a.Y, b.Y, top, top + 2.5 + 6.0)
            out[f"header {name}"] = dict(housing=box, reach=box, group=grp)
            continue
        if g("headers") == "straight":
            a, b = bw(lay, x0 - 0.3, y1 + 0.3), bw(lay, x1 + 0.3, y0 - 0.3)
            box = (a.X, b.X, a.Y, b.Y, top, top + g("plug_h"))
            out[f"plug {name}"] = dict(housing=box, reach=box, group=grp)
            continue
        d = g("header_dirs")[grp]
        h0 = -1.5
        h1 = g("ra_offset") + g("ra_plug_len")
        r1 = h1 + g("ra_wire_room")
        boxes = []
        for far in (h1, r1):
            if d in ("left", "right"):
                c = (x0 + x1) / 2
                lo, hi = (c - far, c - h0) if d == "left" else (c + h0, c + far)
                bx0, bx1, by0, by1 = lo, hi, y0 - 0.15, y1 + 0.15
            else:
                c = (y0 + y1) / 2
                lo, hi = (c + h0, c + far) if d == "front" else (c - far, c - h0)
                bx0, bx1, by0, by1 = x0 - 0.15, x1 + 0.15, lo, hi
            a, b = bw(lay, bx0, by1), bw(lay, bx1, by0)
            boxes.append((a.X, b.X, a.Y, b.Y, top, top + g("ra_plug_top")))
        out[f"plug {name}"] = dict(housing=boxes[0], reach=boxes[1], group=grp, dir=d)
    return out


def box_solid(b):
    x0, x1, y0, y1, z0, z1 = b
    return Pos(x0, y0, z0) * Box(x1 - x0, y1 - y0, z1 - z0, align=MIN)


# ----------------------------------------------------------------- plate features (2D, plate frame)

@dataclass
class Feature:
    kind: str           # circle | slot | rrect | rect | text | line
    layer: str          # cut | vector | raster
    data: dict


def fader_plate_features(lay: Layout, with_outline=True):
    f = []
    p1 = lay.p1
    if with_outline:
        f.append(Feature("rrect", "cut", dict(s=0, t=p1.length / 2, w=p1.width, h=p1.length, r=2.0, outer=True)))
    slot_len = g("fader_travel") + g("lever_along") + 2 * g("slot_extra")
    for i, x in enumerate(lay.chan_x):
        f.append(Feature("slot", "cut", dict(s=x, t=lay.slot_t, len=slot_len, w=g("slot_w"))))
        if g("fader_screws"):
            for k in (-1, 1):
                f.append(Feature("circle", "cut", dict(s=x, t=lay.slot_t + k * g("fader_screw_pitch") / 2,
                                                       d=g("fader_screw_d"), csk=g("fader_csk_d"))))
        f.append(Feature("circle", "cut", dict(s=x, t=lay.btn_t, d=g("btn_hole_d"))))
        # label beside the button, to its left
        lx = x - g("btn_head_d") / 2 - 2.5 - g("label_h") * 0.5
        f.append(Feature("text", "raster", dict(s=lx, t=lay.btn_t, text=g("labels")[i], h=g("label_h"))))
        # scale ticks to the right of the slot, 0 to 100 % every 10 %
        for k in range(11):
            tt = lay.slot_t - g("fader_travel") / 2 + k * g("fader_travel") / 10
            ln = 4.0 if k % 5 == 0 else 2.0
            s0 = x + g("slot_w") / 2 + 2.5
            f.append(Feature("line", "vector", dict(s0=s0, t0=tt, s1=s0 + ln, t1=tt)))
    for s, t in plate_screws(lay, 1):
        f.append(Feature("circle", "cut", dict(s=s, t=t, d=g("screw_clear_d"))))
    return f


def _dedupe(pts, tol=1.0):
    out = []
    for p in pts:
        if all(math.dist(p, q) > tol for q in out):
            out.append(p)
    return out


def xrib_screws(lay: Layout):
    """Screws into the cross ribs: one at each rib junction and one in each side ledge, per cross rib."""
    ins = g("plate_screw_inset")
    w = lay.p1.width
    pts = []
    for t0, t1, _ in lay.xribs:
        tc = (t0 + t1) / 2
        pts += [(x, tc) for x in [-(w / 2 - ins)] + list(lay.rib_x) + [w / 2 - ins]]
    return pts


def plate_screws(lay: Layout, which):
    """Plate screw positions (s, t) in the plate's frame."""
    ins = g("plate_screw_inset")
    seams = plate_seams(lay, which)
    p = lay.p1 if which == 1 else lay.p2
    edge_x = [-(p.width / 2 - ins), -lay.pitch / 2, lay.pitch / 2, p.width / 2 - ins]
    pts = [(x, ins) for x in edge_x] + [(x, p.length - ins) for x in edge_x]
    pts += [(x, ins) for x in seams] + [(x, p.length - ins) for x in seams]
    if which == 1:
        pts += xrib_screws(lay)
        pts += [(s, t) for (s, t) in rib_posts(lay)]
        pts += [(-(p.width / 2 - ins), p.length / 2), (p.width / 2 - ins, p.length / 2)]
    return _dedupe(pts)


def _clear_y(x, half_w, half_d, y_want, keepouts, margin=2.0):
    """Largest y <= y_want at which a footprint (x +- half_w, y +- half_d) clears every keep-out box."""
    y = y_want
    for _ in range(20):
        moved = False
        for x0, x1, y0, y1 in keepouts:
            if x + half_w + margin <= x0 or x - half_w - margin >= x1:
                continue
            if y - half_d - margin >= y1 or y + half_d + margin <= y0:
                continue
            y = y0 - half_d - margin
            moved = True
        if not moved:
            break
    return y


def plug_keepouts(lay: Layout):
    """XY boxes (x0, x1, y0, y1) the plugs and their wire room take, for floor features to avoid."""
    return [b["reach"][:4] for b in plug_boxes(lay).values()]


def rib_posts(lay: Layout):
    """Posts from the floor to the ribs, in plate-1 (s, t). Kept off the board, the plugs and the cross ribs."""
    p1 = lay.p1
    lw = g("ledge_w")
    r = g("boss_d") / 2
    pts = []
    board_front_y = lay.board_y_rear - g("board_d")
    keep = plug_keepouts(lay)
    xr_t = [(t0 + t1) / 2 for t0, t1, _ in lay.xribs]
    for x in lay.rib_x:
        over_board = abs(x - g("board_x_offset")) < g("board_w") / 2 + g("boss_d") / 2 + 2
        t_lo, t_hi = lw + 20, p1.length - lw - 20
        if over_board:
            # last t whose post foot (vertical below) is 8 mm in front of the board and clear of the plugs
            y_max = _clear_y(x, r, r, board_front_y - 8, keep)
            t_max = (y_max - p1.origin.Y) / p1.d.Y
            cand = [(x, min((t_lo + t_max) / 2, t_max))]
        else:
            cand = [(x, t_lo + (t_hi - t_lo) / 3), (x, t_lo + 2 * (t_hi - t_lo) / 3)]
        # a cross-rib junction nearby already carries the plate there
        pts += [c for c in cand if all(abs(c[1] - t) > 12 for t in xr_t)]
    return pts


# ----------------------------------------------------------------- seams and plate pieces

def laser_work_area():
    """Usable K40 area (x, y) the plates are split for: the design bed less the clamp margin."""
    which = g("laser_bed_design")
    if which == "stock":
        bx, by = g("laser_bed_x_stock"), g("laser_bed_y_stock")
    elif which == "nominal":
        bx, by = g("laser_bed_x"), g("laser_bed_y")
    elif which == "measured":
        bx, by = g("laser_bed_x_measured"), g("laser_bed_y_measured")
        if bx is None or by is None:
            raise ValueError("laser_bed_design is 'measured' but laser_bed_x/y_measured are not set")
    else:
        raise ValueError(f"laser_bed_design {which!r}")
    m = g("laser_clamp_margin")
    return bx - 2 * m, by - 2 * m


def fits_area(w, h, ax, ay):
    return (w <= ax and h <= ay) or (w <= ay and h <= ax)


def choose_seams(width, length, rib_x, area):
    """Fewest seams, all on rib lines, that leave every piece inside the work area. None if none do."""
    from itertools import combinations
    k = g("kerf")
    d = g("seam_tab_depth")
    best = None
    for n in range(len(rib_x) + 1):
        sols = []
        for S in combinations(sorted(rib_x), n):
            edges = [-width / 2] + list(S) + [width / 2]
            ws = [edges[i + 1] - edges[i] + d * ((i > 0) + (i < n)) + k for i in range(n + 1)]
            if all(fits_area(w, length + k, *area) for w in ws):
                sols.append((S, max(ws)))
        if sols:
            if g("seam_preference") == "master":
                right = max(rib_x)
                sols.sort(key=lambda s: (right not in s[0], s[1]))
            else:
                sols.sort(key=lambda s: s[1])
            best = list(sols[0][0])
            break
    return best


def plate_seams(lay: Layout, which):
    p = lay.p1 if which == 1 else lay.p2
    s = choose_seams(p.width, p.length, lay.rib_x, laser_work_area())
    return [] if s is None else s


def plate_split_ok(lay: Layout, which):
    p = lay.p1 if which == 1 else lay.p2
    return choose_seams(p.width, p.length, lay.rib_x, laser_work_area()) is not None


def seam_tabs(lay: Layout, which, xs):
    """Tabs along the seam at x = xs: (t0, t1, owner) with owner 'L' or 'R', alternating up the seam."""
    tl = g("seam_tab_len")
    ts = sorted(t for s, t in plate_screws(lay, which) if abs(s - xs) < 0.01)
    return [(t - tl / 2, t + tl / 2, "L" if i % 2 == 0 else "R") for i, t in enumerate(ts)]


def _boundary(xs, tabs, side, L, pad):
    """Seam boundary from t = -pad to L + pad as (x, t) points. side 'L': the piece to the left of the seam."""
    gp, dp = g("seam_gap") / 2, g("seam_tab_depth")
    sgn = -1 if side == "L" else 1
    base = xs + sgn * gp
    segs = []
    for t0, t1, owner in tabs:
        if owner == side:      # this piece's tab reaches across the seam
            segs.append((max(t0 + gp, -pad), min(t1 - gp, L + pad), xs - sgn * dp + sgn * gp))
        else:                  # the other piece's tab: a notch in this one
            segs.append((max(t0 - gp, -pad), min(t1 + gp, L + pad), xs + sgn * dp + sgn * gp))
    segs.sort()
    runs, t = [], -pad
    for a, b, xv in segs:
        if a < t - 1e-9:
            raise ValueError(f"seam tabs overlap at x {xs:.1f}, t {a:.1f}")
        if a > t:
            runs.append((base, t, a))
        runs.append((xv, a, b))
        t = b
    if t < L + pad:
        runs.append((base, t, L + pad))
    pts = []
    for x, a, b in runs:
        pts += [(x, a), (x, b)]
    return pts


def plate_pieces(lay: Layout, which, pad=0.0):
    """Pieces of a plate as CCW polygons [(s, t, r)], r the corner radius (plate corners only), left to right.

    pad pushes the plate's own edges outward (for intersecting with the full plate solid)."""
    p = lay.p1 if which == 1 else lay.p2
    W, L = p.width, p.length
    seams = plate_seams(lay, which)

    def boundary(xs, side):
        return _boundary(xs, seam_tabs(lay, which, xs), side, L, pad)
    rc = 0.0 if pad else 2.0
    xl0, xr0 = -W / 2 - pad, W / 2 + pad
    out = []
    edges = [None] + seams + [None]
    for i in range(len(edges) - 1):
        left, right = edges[i], edges[i + 1]
        poly = []
        # bottom-left, then right boundary up, top-right, left boundary down
        if left is None:
            poly.append((xl0, -pad, rc))
        if right is None:
            poly.append((xr0, -pad, rc))
            poly.append((xr0, L + pad, rc))
        else:
            for x, t in boundary(right, "L"):
                poly.append((x, t, 0.0))
        if left is None:
            poly.append((xl0, L + pad, rc))
        else:
            for x, t in reversed(boundary(left, "R")):
                poly.append((x, t, 0.0))
        out.append(_clean_poly(poly))
    return out


def _clean_poly(poly):
    """Drop repeated and collinear vertices."""
    pts = []
    for v in poly:
        if pts and math.dist(v[:2], pts[-1][:2]) < 1e-6:
            continue
        pts.append(v)
    if len(pts) > 1 and math.dist(pts[0][:2], pts[-1][:2]) < 1e-6:
        pts.pop()
    changed = True
    while changed and len(pts) > 3:
        changed = False
        for i in range(len(pts)):
            a, b, c = pts[i - 1], pts[i], pts[(i + 1) % len(pts)]
            cross = (b[0] - a[0]) * (c[1] - b[1]) - (b[1] - a[1]) * (c[0] - b[0])
            if abs(cross) < 1e-9 and b[2] == 0:
                pts.pop(i)
                changed = True
                break
    return pts


def point_in_poly(x, y, poly):
    inside = False
    n = len(poly)
    for i in range(n):
        x1, y1 = poly[i][0], poly[i][1]
        x2, y2 = poly[(i + 1) % n][0], poly[(i + 1) % n][1]
        if (y1 > y) != (y2 > y):
            xi = x1 + (y - y1) * (x2 - x1) / (y2 - y1)
            if x < xi:
                inside = not inside
    return inside


def feature_bbox(ft):
    d = ft.data
    if ft.kind in ("rrect", "rect"):
        return d["s"] - d["w"] / 2, d["t"] - d["h"] / 2, d["s"] + d["w"] / 2, d["t"] + d["h"] / 2
    if ft.kind == "circle":
        r = d["d"] / 2
        return d["s"] - r, d["t"] - r, d["s"] + r, d["t"] + r
    if ft.kind == "slot":
        return d["s"] - d["w"] / 2, d["t"] - d["len"] / 2, d["s"] + d["w"] / 2, d["t"] + d["len"] / 2
    if ft.kind == "line":
        return min(d["s0"], d["s1"]), min(d["t0"], d["t1"]), max(d["s0"], d["s1"]), max(d["t0"], d["t1"])
    if ft.kind == "text":
        w = len(d["text"]) * d["h"] * 0.75
        return d["s"] - w / 2, d["t"] - d["h"] / 2, d["s"] + w / 2, d["t"] + d["h"] / 2
    raise ValueError(ft.kind)


def bbox_in_poly(bb, poly, margin=0.5):
    x0, y0, x1, y1 = bb[0] - margin, bb[1] - margin, bb[2] + margin, bb[3] + margin
    if not all(point_in_poly(x, y, poly) for x, y in ((x0, y0), (x1, y0), (x1, y1), (x0, y1))):
        return False
    return not any(x0 < v[0] < x1 and y0 < v[1] < y1 for v in poly)


def plate_features(lay: Layout, which, with_outline=True):
    return (fader_plate_features if which == 1 else display_plate_features)(lay, with_outline)


def notched(poly, hole):
    """A piece's outline with its share of a rounded-rectangle opening cut into the seam edge it crosses.

    poly is counter-clockwise [(x, t, r)]; hole is dict(s, t, w, h, r). The opening's two corners inside the
    piece keep its radius; where its edges meet the seam the corners are square."""
    a0, a1 = hole["s"] - hole["w"] / 2, hole["s"] + hole["w"] / 2
    b0, b1 = hole["t"] - hole["h"] / 2, hole["t"] + hole["h"] / 2
    out, cut = [], 0
    n = len(poly)
    for i in range(n):
        (x, ta, _), (x2, tb, _) = poly[i], poly[(i + 1) % n]
        out.append(poly[i])
        if abs(x - x2) > 1e-9 or not a0 < x < a1:
            continue                                  # not a seam edge inside the opening's width
        lo, hi = min(ta, tb), max(ta, tb)
        if hi <= b0 or lo >= b1:
            continue
        if lo > b0 or hi < b1:
            raise ValueError(f"a seam tab at s {x:.1f} reaches into the bezel's opening")
        if tb > ta:      # going up: the piece is to the left of this edge
            out += [(x, b0, 0.0), (a0, b0, hole["r"]), (a0, b1, hole["r"]), (x, b1, 0.0)]
        else:            # going down: the piece is to the right
            out += [(x, b1, 0.0), (a1, b1, hole["r"]), (a1, b0, hole["r"]), (x, b0, 0.0)]
        cut += 1
    if not cut:
        raise ValueError("no seam edge crosses the bezel's opening")
    return out


def piece_features(lay: Layout, which):
    """[(polygon, features)] per piece of a plate: the outline plus every feature whose centre lies in the
    piece. The display plate's opening for the bezel is wider than a piece once the plate is split: it is
    then cut into each piece's outline and is not a feature."""
    polys = plate_pieces(lay, which)
    feats = plate_features(lay, which, with_outline=False)
    hole = None
    if which == 2 and len(polys) > 1:
        hole = bezel_opening(lay)
        feats = [ft for ft in feats if not ft.data.get("bezel")]
    out = []
    for poly in polys:
        mine = []
        for ft in feats:
            b = feature_bbox(ft)
            if point_in_poly((b[0] + b[2]) / 2, (b[1] + b[3]) / 2, poly):
                mine.append(ft)
        outline = notched(poly, hole) if hole else poly
        out.append((poly, [Feature("poly", "cut", dict(pts=outline, outer=True))] + mine))
    return out


def straddling_features(lay: Layout, which):
    """Features that cross a seam (must be none)."""
    bad = []
    for poly, feats in piece_features(lay, which):
        for ft in feats[1:]:
            if not bbox_in_poly(feature_bbox(ft), poly, margin=0.0 if ft.layer != "cut" else 0.5):
                bad.append((ft.kind, ft.data.get("text", ""), round(ft.data.get("s", ft.data.get("s0", 0)), 1),
                            round(ft.data.get("t", ft.data.get("t0", 0)), 1)))
    return bad


def piece_solids(lay: Layout, which):
    """The plate's pieces as solids: the full plate cut by each piece's region."""
    fr = lay.p1 if which == 1 else lay.p2
    full = plate_solid(fr, plate_features(lay, which))
    out = []
    for poly in plate_pieces(lay, which, pad=5.0):
        face = Polygon(*[(x, t) for x, t, _ in poly], align=None)
        prism = fr.place(Pos(0, 0, -g("plate_t") - 1) * extrude(face, g("plate_t") + 2))
        out.append(full & prism)
    return out


def feature_sketch(feats, kerf=0.0, layer="cut"):
    """Build123d sketch of the cut features (outer outline minus holes), with kerf compensation."""
    outer = None
    holes = []
    k = kerf / 2
    for ft in feats:
        if ft.layer != layer:
            continue
        d = ft.data
        if ft.kind == "rrect" and d.get("outer"):
            outer = Pos(d["s"], d["t"]) * RectangleRounded(d["w"] + 2 * k, d["h"] + 2 * k, d["r"] + k)
        elif ft.kind == "rrect":
            holes.append(Pos(d["s"], d["t"]) * RectangleRounded(d["w"] - 2 * k, d["h"] - 2 * k, max(0.05, d["r"] - k)))
        elif ft.kind == "rect":
            holes.append(Pos(d["s"], d["t"]) * Rectangle(d["w"] - 2 * k, d["h"] - 2 * k))
        elif ft.kind == "circle":
            holes.append(Pos(d["s"], d["t"]) * Circle(d["d"] / 2 - k))
        elif ft.kind == "slot":
            holes.append(Pos(d["s"], d["t"]) * Rot(0, 0, 90) *
                         SlotCenterToCenter(d["len"] - d["w"], d["w"] - 2 * k))
        elif ft.kind == "poly":
            raise ValueError("poly outlines are cut from the full plate, not sketched")
    sk = outer
    for h in holes:
        sk = sk - h
    return sk


# ----------------------------------------------------------------- 3D plates

def plate_solid(frame: PlateFrame, feats):
    sk = feature_sketch(feats)
    return frame.place(Pos(0, 0, -g("plate_t")) * extrude(sk, g("plate_t")))


# ----------------------------------------------------------------- case

def insert_boss(frame: PlateFrame, s, t):
    """Vertical boss under a plate screw, holding a heat-set insert along the plate normal."""
    pt = g("plate_t")
    depth = g("insert_hole_depth")
    top = frame.w(s, t, -pt)
    bot = frame.w(s, t, -pt - depth - 1.5)
    drift = abs(top.Y - bot.Y)
    d = g("boss_d") + drift
    cx, cy = s, (top.Y + bot.Y) / 2
    z_bot = bot.Z - 1.5
    z_top = frame.w(s, t, 0).Z + 2  # trimmed by the plate pocket
    boss = vcyl(cx, cy, z_bot, z_top, d) + vcone_down(cx, cy, z_bot + 0.01, d)
    hole = frame.place(Cylinder(g("insert_hole_d") / 2, depth + 0.01,
                                align=(Align.CENTER, Align.CENTER, Align.MAX)), s, t, -pt + 0.01)
    return boss, hole


def tie_anchor(x, y, along="y"):
    """Floor-mounted cable-tie bridge. The cable runs along 'along'; the tie passes under the bridge."""
    fl = g("floor")
    tw, th = g("tie_w"), g("tie_h")
    bx, by, bz = 8.0, tw + 4.0, th + 3.0
    if along == "x":
        bx, by = by, bx
    blk = Pos(x, y, fl - 0.01) * Box(bx, by, bz, align=(Align.CENTER, Align.CENTER, Align.MIN))
    if along == "y":
        tun = Pos(x, y, fl + 1.0) * Box(bx + 2, tw, th, align=(Align.CENTER, Align.CENTER, Align.MIN))
    else:
        tun = Pos(x, y, fl + 1.0) * Box(tw, by + 2, th, align=(Align.CENTER, Align.CENTER, Align.MIN))
    return blk, tun


def deboss_text(txt, size, plane: Plane, depth, rotate=0):
    sk = Rot(0, 0, rotate) * Text(txt, size, font_path=FONT, align=(Align.CENTER, Align.CENTER))
    return plane.location * Pos(0, 0, -depth) * extrude(sk, depth + 0.5)


# ----------------------------------------------------------------- front edge, step-back, envelope

def front_edge(Hf):
    """The front edge's side profile (y, z), for a front height Hf at y = 0 (the top line's height there).

    The top fillet is tangent to the top line and to the front face line L. L is vertical, or with a raked
    front leans back going down, so that it is rake_setback back at the floor. The fillet's centre is R behind y = 0, so the frontmost point
    of the case is y = 0."""
    a1 = math.radians(g("fader_angle"))
    R = g("front_fillet_r")
    raked = g("stepback") == "raked"
    zc = Hf + R * math.tan(a1) - R / math.cos(a1)

    def setback_at(al):  # how far back the raked face is at the floor, for a lean al
        return R - R * math.cos(al) + (zc - R * math.sin(al)) * math.tan(al)

    al = 0.0
    if raked:  # the lean that puts the face rake_setback back at the floor, whatever the front height
        lo, hi = 0.0, math.radians(45.0)
        if setback_at(hi) < g("rake_setback"):
            raise ValueError("rake_setback needs more than 45 deg of rake at this front height")
        for _ in range(60):
            mid_al = (lo + hi) / 2
            lo, hi = (mid_al, hi) if setback_at(mid_al) < g("rake_setback") else (lo, mid_al)
        al = (lo + hi) / 2
    C = (R, zc)
    Ttop = (R - R * math.sin(a1), zc + R * math.cos(a1))
    T = (R - R * math.cos(al), zc - R * math.sin(al))
    m = math.radians((90 + math.degrees(a1) + 180 + math.degrees(al)) / 2)
    mid = (R + R * math.cos(m), zc + R * math.sin(m))

    def yL(z):  # the front face line
        return T[0] + (T[1] - z) * math.tan(al)

    if raked:
        front_setback = yL(0.0)
        side_setback = (T[1]) * math.tan(al)
    elif g("stepback") == "plinth":
        front_setback = side_setback = g("plinth_setback")
    elif g("stepback") == "none":
        front_setback = side_setback = 0.0
    else:
        raise ValueError(f"stepback {g('stepback')!r}")
    return dict(C=C, R=R, Ttop=Ttop, T=T, mid=mid, alpha=al, yL=yL, front_setback=front_setback,
                side_setback=side_setback)


def _front_lines(lay):
    """The front of the side profile below the fillet, from T down to the floor, as (y, z) points.
    Where the plan stack (envelope_plan) draws the front instead, the profile stands 0.5 mm proud of it."""
    fe = lay.front
    T, c = fe["T"], g("bottom_chamfer")
    mode, sides = g("stepback"), g("stepback_sides")
    if mode == "raked":
        yc = fe["yL"](c)
        return [T, (yc, c), (yc + c, 0.0)]
    if mode == "plinth" and not sides:
        h, sb = g("plinth_h"), g("plinth_setback")
        return [T, (-0.5, T[1] - 0.5), (-0.5, h + sb + 0.5), (sb, h), (sb, c), (sb + c, 0.0)]
    return [T, (-0.5, T[1] - 0.5), (-0.5, 0.0)]


def envelope_profile(lay):
    """The case's side profile as a face in the YZ plane, extruded across the full width."""
    fe = lay.front
    D = lay.D
    pts = [(D, 0.0), (D, lay.H_rear), (lay.notes["cap_y"], lay.H_rear), lay.crease, fe["Ttop"]]
    front = _front_lines(lay)
    edges = [Line(pts[i], pts[i + 1]) for i in range(len(pts) - 1)]
    edges.append(ThreePointArc(fe["Ttop"], fe["mid"], fe["T"]))
    edges += [Line(front[i], front[i + 1]) for i in range(len(front) - 1)]
    edges.append(Line(front[-1], pts[0]))
    face = Plane.YZ * make_face(edges)
    return Pos(-lay.W / 2, 0, 0) * extrude(face, amount=lay.W, dir=(1, 0, 0))


def _plan_levels(lay):
    """(z, front inset, side inset, rear inset) at which the plan outline changes; linear between."""
    fe = lay.front
    c = g("bottom_chamfer")
    mode, sides = g("stepback"), g("stepback_sides")
    top = lay.H_rear + 5.0
    if mode == "raked":
        # The plan's front follows the profile, 0.02 mm proud of it, so the side profile draws the front face
        # and the rounded corners lean back with it at their full radius: up the raked face, then up the
        # fillet's lower curve to its frontmost point. Above that the corners are vertical.
        T, C, R, al = fe["T"], fe["C"], fe["R"], fe["alpha"]
        eps = 0.02
        f = lambda z: fe["yL"](z) - eps
        arc = lambda z: C[0] - math.sqrt(max(0.0, R * R - (z - C[1]) ** 2)) - eps
        sd = (lambda z: (T[1] - z) * math.tan(al)) if sides else (lambda z: 0.0)
        lv = [(0.0, f(0) + c, sd(0) + c, c), (c, f(c), sd(c), 0.0), (T[1], f(T[1]), 0.0, 0.0)]
        n = 8
        lv += [(T[1] + (C[1] - T[1]) * i / n, arc(T[1] + (C[1] - T[1]) * i / n), 0.0, 0.0) for i in range(1, n + 1)]
        return lv + [(top, -eps, 0.0, 0.0)]
    if sides and mode == "plinth":
        h, sb = g("plinth_h"), g("plinth_setback")
        return [(0.0, sb + c, sb + c, c), (c, sb, sb, 0.0), (h, sb, sb, 0.0), (h + sb, 0.0, 0.0, 0.0),
                (top, 0.0, 0.0, 0.0)]
    return [(0.0, c, c, c), (c, 0.0, 0.0, 0.0), (top, 0.0, 0.0, 0.0)]


def envelope_plan(lay):
    """The case seen from above: rounded vertical corners, the bottom chamfer, and the step-back where it
    runs round the sides, as ruled lofts between rounded rectangles stacked up the height."""
    W, D, r = lay.W, lay.D, g("corner_r")
    secs = []
    for z, fi, si, ri in _plan_levels(lay):
        w, d = W - 2 * si, D - fi - ri
        rr = max(0.5, r - max(0.0, min(fi, si)))
        secs.append(Plane.XY.offset(z) * Pos(0, fi + d / 2) * RectangleRounded(w, d, rr))
    parts = [loft([secs[i], secs[i + 1]], ruled=True) for i in range(len(secs) - 1)]
    out = parts[0]
    for p in parts[1:]:
        out = out.fuse(p)
    return out.clean()


def envelope(lay):
    return (envelope_profile(lay) & envelope_plan(lay)).clean()


def corner_r_inner():
    """Radius of the cavity's four vertical corners: keeps the corners' wall thickness where the outer
    corner leans back with a raked front."""
    return g("corner_r") - g("wall")


def front_corner_wall(lay, z):
    """Least wall thickness at a front corner at height z, from the plan outline there and the cavity."""
    lv = _plan_levels(lay)
    for (z0, f0, s0, _), (z1, f1, s1, _) in zip(lv, lv[1:]):
        if z0 <= z <= z1:
            k = 0 if z1 == z0 else (z - z0) / (z1 - z0)
            f, sd = f0 + k * (f1 - f0), s0 + k * (s1 - s0)
            break
    rr = max(0.5, g("corner_r") - max(0.0, min(f, sd)))
    ri = corner_r_inner()

    def outline(x0, y0, r, n=90, run=40.0):
        """A rounded corner: side face up from the arc, the arc, front face along from it (x from the
        outer side face at the top, y from the front)."""
        cx, cy = x0 + r, y0 + r
        pts = [(x0, cy + run * i / 40) for i in range(41)]
        pts += [(cx - r * math.cos(math.pi / 2 * i / n), cy - r * math.sin(math.pi / 2 * i / n)) for i in range(n + 1)]
        pts += [(cx + run * i / 40, y0) for i in range(41)]
        return pts

    outer = outline(sd, f, rr)
    cav = outline(lay.wall_side, g("front_wall"), ri)
    return min(math.dist(p, q) for p in cav for q in outer)


def footprint(lay):
    """The case's outline on the floor: (y front, y rear, half width)."""
    c = g("bottom_chamfer")
    fe = lay.front
    yf = fe["front_setback"] + c
    side = (fe["side_setback"] if g("stepback_sides") else 0.0) + c
    return yf, lay.D - c, lay.W / 2 - side


def foot_positions(lay):
    yf, yr, hw = footprint(lay)
    k = g("foot_inset")
    return [(sx * (hw - k), y) for sx in (-1, 1) for y in (yf + k, yr - k)]


def build_case(lay: Layout):
    wall, fl, pt, fit = g("wall"), g("floor"), g("plate_t"), g("plate_fit")
    lw, lh = g("ledge_w"), g("ledge_h")
    W, D = lay.W, lay.D
    # Every support under the fader plate is drawn this far proud of the plate's underside, and the plate
    # pocket cuts it back to the plane. Drawn exactly on the plane, the supports' tops coincided with the
    # pocket's floor, and the boolean left one invalid face (OCC: intersecting wires) on that plane.
    ov = 0.5
    p1, p2 = lay.p1, lay.p2
    a1 = math.radians(p1.angle)
    Hf = lay.front_h
    cy, cz = lay.crease

    # outer envelope: side profile (rounded front top edge, step-back) and plan (rounded corners, chamfer)
    env = envelope(lay)
    ws, fw = lay.wall_side, g("front_wall")
    inner = Pos(-W / 2 + ws, fw, fl) * Box(W - 2 * ws, D - fw - wall, 400, align=MIN)
    r_in = corner_r_inner()
    if r_in > 0.5:  # round the inner rear corners to keep the rear corners' wall thickness
        inner = fillet(inner.edges().filter_by(Axis.Z), r_in)
    shell = env - inner

    adds, cuts = [], []
    xi0, xi1 = -W / 2 + ws - 0.5, W / 2 - ws + 0.5

    # front ledge under plate 1 (world side profile; 45 deg underside)
    A = yz_on_line(p1, lw, -pt + ov)
    zf = yz_on_line(p1, lw, -pt)[1] - lh
    y_w = fw - 0.5
    z_w = zf - (A[0] - y_w)
    U = (y_w, Hf + y_w * math.tan(a1) - pt + ov)
    adds.append(side_prism([A, (A[0], zf), (y_w, z_w), U], xi0, xi1))

    # rear ledge and cap behind plate 2: one wedge from the ledge's inner edge back to the rear
    # wall at 45 deg (a face along the plate normal would face down at this slope)
    A = yz_on_line(p2, p2.length - lw, -pt)
    E = yz_on_line(p2, p2.length + fit, -pt)
    y_w = D - wall + 0.5
    capz = lay.H_rear
    adds.append(side_prism([A, E, (lay.notes["cap_y"], capz), (y_w, capz), (y_w, A[1] - (y_w - A[0]))], xi0, xi1))

    # bend lip: a beam across the width under both plate edges, with a 45 deg V underneath
    Pa = yz_on_line(p1, p1.length - lw, -pt + ov)
    Pb = yz_on_line(p1, p1.length + 1, -pt + ov)
    Pc = yz_on_line(p1, p1.length + 1, 5)
    Pd = yz_on_line(p2, -1, 5)
    Pe = yz_on_line(p2, -1, -pt)
    Pf = yz_on_line(p2, lw, -pt)
    ld = g("lip_depth")
    Pg = yz_on_line(p2, lw, -pt - ld)  # along the display plate's normal: this face looks up-slope
    Ph = (Pa[0], yz_on_line(p1, p1.length - lw, -pt)[1] - ld)
    Pv = line_intersect(Ph, (1, -1), Pg, (-1, -1))
    lip = side_prism([Pa, Pb, Pc, Pd, Pe, Pf, Pg, Pv, Ph], xi0, xi1)
    adds.append(lip)

    # side ledges along both plates (45 deg underside towards the wall)
    for fr in (p1, p2):
        pe = fr.width / 2
        for sgn in (-1, 1):
            s_in = pe - lw
            s_w = W / 2 - ws + 0.5
            top = -pt + (ov if fr is p1 else 0.0)
            sec = [(s_in, top), (s_w, top), (s_w, -pt - lh - (s_w - s_in)), (s_in, -pt - lh)]
            sec = [(sgn * a, b) for a, b in sec]
            # section in the plane normal to d: local x = s, local y = -n
            pl = Plane(origin=fr.w(0, -fit - 3, 0), x_dir=(1, 0, 0), z_dir=fr.d)
            face = pl * Polygon(*[(a, -b) for a, b in sec], align=None)
            adds.append(extrude(face, amount=fr.length + 2 * fit + 6, dir=tuple(fr.d)))

    # ribs under the fader plate, between channels, with a 45 deg keel. A rib under a seam has a
    # flat land on top that both pieces' edges rest on
    rt, rh = g("rib_t"), g("rib_h")
    seams1 = plate_seams(lay, 1)
    posts = rib_posts(lay)
    juncs = [(x, t) for x, t in xrib_screws(lay) if any(abs(x - r) < 0.01 for r in lay.rib_x)]
    tie_slots = []
    pl = Plane(origin=p1.w(0, lw - 1, 0), x_dir=(1, 0, 0), z_dir=p1.d)
    for x in lay.rib_x:
        sec = [(x - rt / 2, -pt + ov), (x + rt / 2, -pt + ov), (x + rt / 2, -pt - rh), (x, -pt - rh - rt / 2),
               (x - rt / 2, -pt - rh)]
        face = pl * Polygon(*[(a, -b) for a, b in sec], align=None)
        adds.append(extrude(face, amount=p1.length - 2 * lw + 2, dir=tuple(p1.d)))
        on_seam = any(abs(x - xs) < 0.01 for xs in seams1)
        if on_seam:
            h = g("seam_land_half")
            land = [(x - h, -pt + ov), (x + h, -pt + ov), (x + h, -pt - 1.5), (x + rt / 2, -pt - 1.5 - (h - rt / 2)),
                    (x - rt / 2, -pt - 1.5 - (h - rt / 2)), (x - h, -pt - 1.5)]
            face = pl * Polygon(*[(a, -b) for a, b in land], align=None)
            adds.append(extrude(face, amount=p1.length - 2 * lw + 2, dir=tuple(p1.d)))
        # cable-tie slots through the rib, away from its posts and bosses. Under a seam the land is wider
        # than the rib, so the slot must run right through the land: a rib-wide slot there is sealed in
        # on both sides, an empty void that leaves the case a solid with two shells
        busy = [t for s_, t in posts + juncs if abs(s_ - x) < 0.01]
        half = g("seam_land_half") + 1.0 if on_seam else rt
        for k in range(1, 5):
            t = lw + k * (p1.length - 2 * lw) / 5
            if any(abs(t - b) < g("boss_d") / 2 + g("tie_w") for b in busy):
                continue
            tie_slots.append(p1.box(x - half, x + half, t - g("tie_w") / 2, t + g("tie_w") / 2,
                                    -pt - 2.0 - g("tie_h"), -pt - 2.0))

    # cross ribs: across the full width at each fader end that needs one, into the side ledges, same
    # section as the ribs, so each fader sits in a frame of ribs, ledge or lip, and cross ribs
    for t0, t1, _ in lay.xribs:
        tc = (t0 + t1) / 2
        sec = [(t0, -pt + ov), (t1, -pt + ov), (t1, -pt - rh), (tc, -pt - rh - rt / 2), (t0, -pt - rh)]
        adds.append(side_prism([yz_on_line(p1, t, z) for t, z in sec], xi0, xi1))

    # insert bosses where cross ribs meet ribs. The part that reaches the plate is a cylinder on the plate's
    # normal (the insert's own axis), so it meets the plate plane in a circle. Below the plane the boss is
    # vertical with a 45 deg cone that ends inside the keels, so it prints without support. (A vertical
    # cylinder up through the 8 deg plane met it in an ellipse, and the pocket cut then left the support
    # face invalid: OCC found its edges intersecting at the rib junctions.)
    a1r = math.radians(p1.angle)
    for x, t in juncs:
        top = p1.w(x, t, -pt)
        bot = p1.w(x, t, -pt - g("insert_hole_depth"))
        R = g("boss_d") / 2 + abs(top.Y - bot.Y) / 2
        foot = p1.w(x, t, -pt - 1.5)                        # where the normal cylinder starts
        cy = foot.Y
        z_apex = p1.w(x, t, -pt - rh - rt / 2).Z + 0.3
        z_cb = z_apex + R
        if z_cb > bot.Z - 1.0:
            raise ValueError(f"rib_h too small: the boss at s {x:.1f} t {t:.1f} has under 1 mm below its insert")
        z_vt = top.Z - R * math.tan(a1r) - 0.3              # vertical part stays wholly under the plane
        adds.append(vcyl(x, cy, z_cb, z_vt, 2 * R))
        adds.append(Pos(x, cy, z_apex) * Cone(0.01, R, R, align=(Align.CENTER, Align.CENTER, Align.MIN)))
        adds.append(p1.place(Cylinder(R, 3.5, align=(Align.CENTER, Align.CENTER, Align.MIN)), x, t, -pt - 1.5))

    # posts from the floor to the ribs
    for s, t in posts:
        top = p1.w(s, t, 0)
        adds.append(vcyl(s, top.Y, fl - 0.01, top.Z + 2, g("boss_d")))

    # plate screw insert holes, along each plate's normal, in the ledges, the lip and the posts
    for fr, which in ((p1, 1), (p2, 2)):
        for s, t in plate_screws(lay, which):
            cuts.append(fr.place(Cylinder(g("insert_hole_d") / 2, g("insert_hole_depth") + 0.01,
                                          align=(Align.CENTER, Align.CENTER, Align.MAX)), s, t, -pt + 0.01))

    # board standoffs with M3 inserts, and pads under the rear edge either side of the USB socket
    bz = lay.board_z
    for hx, hy in g("board_holes"):
        c = bw(lay, hx, hy)
        adds.append(vcyl(c.X, c.Y, fl - 0.01, bz, g("boss_d")))
        cuts.append(vcyl(c.X, c.Y, bz - g("insert_hole_depth"), bz + 0.01, g("insert_hole_d")))
    for x0, x1 in g("usb_pads_x"):
        a, b = bw(lay, x0, 7.0), bw(lay, x1, 0.0)
        adds.append(Pos(a.X, a.Y, fl - 0.01) * Box(b.X - a.X, b.Y - a.Y + g("board_rear_gap") + 0.5,
                                                    bz - fl + 0.01, align=MIN))

    # cable-tie anchors on the floor: motor end left of each fader, pin end right
    anchors = cable_anchors(lay)
    for x, y, along in anchors:
        blk, tun = tie_anchor(x, y, along)
        adds.append(blk)
        cuts.append(tun)

    case = shell.fuse(*adds).clean()
    case = case & env

    # plate pockets: the plates drop in flush; cut perpendicular to each plate
    for fr in (p1, p2):
        hw = fr.width / 2 + fit
        cuts.append(fr.box(-hw, hw, -fit, fr.length + fit, -pt, 80))
    cuts += tie_slots

    # rear wall: USB-C, barrel jack, status LEDs, labels
    yr0, yr1 = D - wall - 1.0, D + 1.0
    usb = bw(lay, g("usb_x"), 0, bz + g("board_t") + g("usb_body_h") / 2)
    cuts.append(Pos(usb.X, (yr0 + yr1) / 2, usb.Z) * Rot(90, 0, 0) *
                extrude(RectangleRounded(g("usb_open_w"), g("usb_open_h"), 2.0), (yr1 - yr0) / 2, both=True))
    btop = bz + g("board_t")
    jk = bw(lay, g("jack_x"), 0)
    cuts.append(Pos(jk.X, (yr0 + yr1) / 2, btop - 0.3) *
                Box(g("jack_w") + 0.8, yr1 - yr0, g("jack_h") + 0.9, align=(Align.CENTER, Align.CENTER, Align.MIN)))
    cuts.append(Pos(jk.X, (yr0 + yr1) / 2, btop + g("jack_axis_h")) * Rot(90, 0, 0) *
                Cylinder(g("jack_plug_d") / 2, yr1 - yr0))
    for lx in g("leds_x"):
        c = bw(lay, lx, 0, btop + 0.9)
        cuts.append(Pos(c.X, (yr0 + yr1) / 2, c.Z) * Rot(90, 0, 0) * Cylinder(g("led_hole_d") / 2, yr1 - yr0))
        cuts.append(Pos(c.X, D, c.Z) * Rot(90, 0, 0) *
                    Cone(g("led_hole_d") / 2 + 1.0, g("led_hole_d") / 2, 1.0,
                         align=(Align.CENTER, Align.CENTER, Align.MAX)))
    # labels, read from behind: viewer's right is world -X
    for lx, name in zip(g("leds_x"), g("led_names")):
        c = bw(lay, lx, 0, btop + 3.0 + len(name) * 0.95)
        pl = Plane(origin=(c.X, D, c.Z), x_dir=(-1, 0, 0), z_dir=(0, 1, 0))
        cuts.append(deboss_text(name, 2.6, pl, 0.6, rotate=90))
    for txt, xr, zoff in (("USB-C", g("usb_x"), g("usb_open_h") / 2 + 5.0),
                          ("12V DC", g("jack_x"), g("jack_h") + 4.0)):
        c = bw(lay, xr, 0, btop + zoff)
        cuts.append(deboss_text(txt, 3.5, Plane(origin=(c.X, D, c.Z), x_dir=(-1, 0, 0), z_dir=(0, 1, 0)), 0.6))

    # feet recesses
    for fx, fy in foot_positions(lay):
        cuts.append(vcyl(fx, fy, -0.01, g("foot_recess"), g("foot_d")))

    case = case.cut(*cuts).clean()
    return case


def cable_anchors(lay: Layout):
    """(x, y, cable direction) for each floor tie anchor, kept clear of the plugs and their wire room."""
    p1 = lay.p1
    board_front = lay.board_y_rear - g("board_d") - 8
    keep = plug_keepouts(lay)
    half = (g("tie_w") + 4.0) / 2
    out = []
    pins_rear = g("fader_pins_end") == "rear"
    mz, pl = g("fader_motor_zone_len"), g("fader_motor_pin_len")
    for x in lay.chan_x:
        if pins_rear:   # motor pins at the inner end of the front motor zone; signal pins at the rear end
            motor_y = p1.w(0, lay.fader_t0 + mz - pl / 2, 0).Y
            sig_y = min(p1.w(0, lay.fader_t1 - 6, 0).Y, board_front)
        else:
            motor_y = min(p1.w(0, lay.fader_t1 - mz + pl / 2, 0).Y, board_front)
            sig_y = p1.w(0, lay.fader_t0 + 6, 0).Y
        xm, xs = x - g("fader_body_w") / 2 - 4.5, x + g("fader_body_w") / 2 + 4.5
        out.append((xm, _clear_y(xm, half, 4.0, motor_y, keep), "y"))
        out.append((xs, _clear_y(xs, half, 4.0, sig_y, keep), "y"))
    # bundle anchors in front of the board: motors to the left headers, signals to the right
    for xr in (6, g("board_w") - 6):
        b = bw(lay, xr, g("board_d") + 8)
        out.append((b.X, _clear_y(b.X, 4.0, 4.0, b.Y, keep), "x"))
    return out


# ----------------------------------------------------------------- display plate and bezel
#
# Two parts, split at the plate's face. The display plate is a flat sheet with one opening and its screw
# holes: laser-cut in the end, printed for the fit check (printplates.py). The bezel is printed. It goes
# through the opening from behind and stands bezel_proud above the plate's face: five windows with slanted
# sides and a column between each pair. Behind the plate it has a rail the modules' screws go into and a
# second rail under the boards' other edge. Both flare outward at 45 deg, which stops the bezel against
# the plate's back; its ends reach over the case's side ledges, which stops it going back into the case.
#
# As one part with the plate it cannot be printed clean: bezel down, the plate's face hangs bezel_proud
# above the bed; bezel up, the module mounts hang under it and either way its face needs
# support, which marks it. Split here, each part prints with its visible face on the bed and needs no support.

BEZEL_R = 2.0      # corner radius of the bezel's outline
FLARE_LAND = 0.4   # each 45 deg flare ends in a square edge this high, not a knife edge


def lip_back():
    """The back of the bezel's lip, in the plate's frame: bezel_lip behind the bezel's face."""
    return g("bezel_proud") - g("bezel_lip")


def pcb_gap(oled):
    """How far the module board's front face is behind the display plate's back: the glass, with
    bezel_glass_gap between it and the back of the lip."""
    return -g("plate_t") - (lip_back() - g("bezel_glass_gap") - oled["glass_t"])


def display_geom(lay: Layout):
    """The levels of a module behind the display plate, in the plate's frame (z = 0 is the plate's face)."""
    o = lay.oled
    pt = g("plate_t")
    z_pcb_front = -pt - pcb_gap(o)
    z_glass_top = z_pcb_front + o["glass_t"]
    z_pcb_back = z_pcb_front - o["board_t"]
    z_parts = z_pcb_back - o["back_parts_h"]
    return dict(z_back=-pt, z_pcb_front=z_pcb_front, z_pcb_back=z_pcb_back, z_parts=z_parts,
                z_glass_top=z_glass_top)


def bezel_geom(lay: Layout):
    """The bezel's outline and levels in the display plate's frame."""
    o = lay.oled
    pt = g("plate_t")
    dg = display_geom(lay)
    m = g("window_margin")
    W, L = lay.p2.width, lay.p2.length
    tc = lay.module_t + o["active_dy"]                    # the windows' centre line
    win_w, win_h = o["active_w"] + 2 * m, o["active_h"] + 2 * m
    z_front, z_lip = g("bezel_proud"), lip_back()
    if not -pt <= z_lip < 0:
        raise ValueError("bezel_lip must put the lip's back inside the plate's thickness")
    grow = (z_front - z_lip) * math.tan(math.radians(g("bezel_flank")))   # a window's growth per side, back to face
    crest = lay.pitch - win_w - 2 * grow
    if crest < 2.0:
        raise ValueError(f"bezel columns come to {crest:.1f} mm at the face: lower bezel_flank or bezel_lip")
    half = max(lay.chan_x) + win_w / 2 + g("bezel_end")
    t0, t1 = tc - win_h / 2 - g("bezel_rim"), tc + win_h / 2 + g("bezel_rim")
    rise = dg["z_back"] - dg["z_pcb_front"]               # the module boards' front face behind the plate's back
    if rise < FLARE_LAND + 0.6:
        raise ValueError("under 1 mm between the plate's back and the module boards: no room for the rail")
    # the modules' screws: from behind, through the board and the rail, on into the bezel
    pilot = g("m2_len") - o["board_t"] + 0.4
    skin = z_front - (dg["z_pcb_front"] + pilot)
    # every screw's pilot hole must end under the flat of the bezel's face (0.4 chamfer, then 0.5 beyond the
    # hole)
    edge = 0.4 + g("m2_pilot_d") / 2 + 0.5
    for x, t in module_screws(lay):
        if abs(x) > half - edge or not t0 + edge < t < t1 - edge:
            raise ValueError(f"the module screw at s {x:.1f}, t {t:.1f} is not under the bezel")
    if skin < 0.8:
        raise ValueError(f"module screws leave {skin:.1f} mm of the bezel's face over their pilot holes")
    # the rail is on the screws' edge, from the glass's relief out to the bezel's edge; the lower rail is
    # on the other edge
    up = module_hole_pair(lay)[0][1] > 0                  # the screws are on the t1 edge
    gt, gh = lay.module_t + o["glass_dy"], o["glass_h"] / 2 + g("glass_clear")
    rail = (t1 - (gt + gh)) if up else ((gt - gh) - t0)
    room = ((gt - gh) - t0) if up else (t1 - (gt + gh))   # bezel left beyond the glass on the lower rail's edge
    if rail < 1.5 or room < 0.6:
        raise ValueError(f"the glass leaves {rail:.1f} mm of the bezel's back for the rail and {room:.1f} for "
                         "the lower rail: raise bezel_rim")
    # the plate keeps a strip all round the opening, and its screws stay clear of it
    fit = g("bezel_fit")
    lw = g("ledge_w")
    strips = dict(below=t0 - fit, above=L - t1 - fit, beside=W / 2 - half - fit)
    if strips["beside"] < 4.0 or min(strips["below"], strips["above"]) < lw + 2.0:
        raise ValueError(f"the bezel's opening leaves too little of the display plate: {strips}")
    hr = g("screw_head_d") / 2 + 0.5
    for x, t in plate_screws(lay, 2):
        if abs(x) < half + hr and t0 - hr < t < t1 + hr:
            raise ValueError(f"the bezel covers the plate screw at s {x:.1f}, t {t:.1f}")
    # behind the plate the bezel stays between the case's side ledges; in front of them its ends lie on them
    ledge = W / 2 - lw
    hold = half - ledge
    if hold < 1.0:
        raise ValueError(f"the bezel's ends reach {hold:.1f} mm over the case's side ledges: nothing would stop "
                         "it going back into the case")
    hb = min(ledge - g("bezel_ledge_gap"), half - BEZEL_R)
    if max(lay.chan_x) + o["board_w"] / 2 > hb:
        raise ValueError("the outer modules reach past the bezel's rail")
    grip = fit + g("print_hole_comp") / 2 + g("bezel_grip")     # a grip rib's height off the bezel's side
    flare = rise - FLARE_LAND                             # how far the two rails reach past the edges
    return dict(tc=tc, win_w=win_w, win_h=win_h, z_front=z_front, z_lip=z_lip, grow=grow, crest=crest,
                half=half, t0=t0, t1=t1, pilot=pilot, skin=skin, rise=rise, up=up, rail=rail, room=room,
                strips=strips, hold=hold, hb=hb, grip=grip, flare=flare)


def module_hole_pair(lay: Layout):
    """The two module holes the screws use: the pair furthest from the glass ribbon."""
    o = lay.oled
    holes = o["holes"]
    header_low = o["header_dy"] < 0
    ribbon_low = header_low if g("ribbon_edge") == "header" else not header_low
    # screws go in the pair on the edge away from the ribbon
    return [h for h in holes if (h[1] > 0) == ribbon_low]


def module_screws(lay: Layout):
    """(s, t) of the modules' screws in the display plate's frame: two per module."""
    return [(x + hx, lay.module_t + hy) for x in lay.chan_x for hx, hy in module_hole_pair(lay)]


def bezel_opening(lay: Layout):
    """The display plate's opening for the bezel: the bezel's outline plus bezel_fit per side."""
    bg = bezel_geom(lay)
    f = g("bezel_fit")
    return dict(s=0.0, t=bg["tc"], w=2 * bg["half"] + 2 * f, h=bg["t1"] - bg["t0"] + 2 * f, r=BEZEL_R + f)


def display_plate_features(lay: Layout, with_outline=True):
    f = []
    p2 = lay.p2
    if with_outline:
        f.append(Feature("rrect", "cut", dict(s=0, t=p2.length / 2, w=p2.width, h=p2.length, r=2.0, outer=True)))
    f.append(Feature("rrect", "cut", dict(bezel_opening(lay), bezel=True)))
    for s, t in plate_screws(lay, 2):
        f.append(Feature("circle", "cut", dict(s=s, t=t, d=g("screw_clear_d"))))
    return f


def build_display_plate(lay: Layout, frame: PlateFrame | None = None):
    """The display plate in one piece, at the laser plate's size, in a plate frame (its own by default)."""
    return plate_solid(frame or lay.p2, display_plate_features(lay))


def grip_s(lay: Layout):
    """Where the grip ribs are along the bezel's long sides: a quarter pitch either side of the centre
    channel's edges, clear of the plate's seams and of the modules' screws."""
    return [-1.25 * lay.pitch, -0.25 * lay.pitch, 0.25 * lay.pitch, 1.25 * lay.pitch]


def bezel_print(lay: Layout):
    """The bezel as it prints: turned over, its face on z = 0. The turn is written into the geometry.
    Carried there by a location or a turned-over frame, a solid like this one left 4 to 136 open edges in
    its STL (seen 2026-12-21); written in, none."""
    turn = Matrix([[1, 0, 0, 0], [0, -1, 0, 0], [0, 0, -1, g("bezel_proud")]])
    return bezel_local(lay).transform_shape(turn)


def build_bezel(lay: Layout, frame: PlateFrame | None = None, grip=True):
    """The bezel in a plate frame (the display plate's by default)."""
    return (frame or lay.p2).place(bezel_local(lay, grip))


def bezel_local(lay: Layout, grip=True):
    """The bezel in the display plate's coordinates: x = s, y = t, z = 0 at the plate's face, the bezel's
    face at +bezel_proud. grip=False leaves the grip ribs off: they press into the plate's opening by
    design, so the assembly that is checked for collisions carries the bezel without them."""
    o = lay.oled
    pt = g("plate_t")
    bg, dg = bezel_geom(lay), display_geom(lay)
    tc, zf, zl, zp = bg["tc"], bg["z_front"], bg["z_lip"], dg["z_pcb_front"]
    t0, t1, hb, fl = bg["t0"], bg["t1"], bg["hb"], bg["flare"]
    e = 1 if bg["up"] else -1                             # the screws' edge: +1 is t1
    ts, tr = (t1, t0) if e > 0 else (t0, t1)              # the screws' edge and the lower rail's edge
    up = (Align.CENTER, Align.CENTER, Align.MIN)
    # through the plate and proud of it, with a chamfer round the face
    ch = min(0.4, zf / 3)
    fp = Pos(0, tc) * RectangleRounded(2 * bg["half"], t1 - t0, BEZEL_R)
    body = Pos(0, 0, -pt) * extrude(fp, pt + zf - ch) + Pos(0, 0, zf - ch) * extrude(fp, ch, taper=45)
    # behind the plate: the rail along the screws' edge, from the glass's relief out to the bezel's edge and
    # on at 45 deg, so it prints face down without support and stops against the plate's back
    ri = ts - e * bg["rail"]
    zl0 = zp + FLARE_LAND                                 # where each flare's square edge starts
    body += side_prism([(ri, -pt + 0.01), (ri, zp), (ts + e * fl, zp), (ts + e * fl, zl0), (ts, -pt),
                        (ts, -pt + 0.01)], -hb, hb)
    # and a rail the boards' other edge lies on, flared the same way, with a gap for each module's ribbon. It is
    # thin beside the glass (bg["room"]) and as wide as the bezel's back between two glasses
    ro = tr + e * bg["room"]
    w = o["ribbon_w"] / 2 + g("ribbon_clear")
    ends = [-hb] + [v for x in lay.chan_x for v in (x - w, x + w)] + [hb]
    for a, b in zip(ends[::2], ends[1::2]):
        body += side_prism([(ro, -pt + 0.01), (ro, zp), (tr - e * fl, zp), (tr - e * fl, zl0), (tr, -pt),
                            (tr, -pt + 0.01)], a, b)
    # grip ribs on the long sides, inside the plate's thickness: half-round, their axes just inside the
    # bezel's side, each ending in a point towards the face so the plate rides up onto it
    if grip:
        r = bg["grip"] + 0.05
        for x in grip_s(lay):
            for tw, sg in ((t0, 1), (t1, -1)):
                body += Pos(x, tw + sg * 0.05, -pt) * Cylinder(r, pt - 1.0, align=up)
                body += Pos(x, tw + sg * 0.05, -1.0) * Cone(r, 0.01, 0.7, align=up)
    cuts = []
    # windows: the lit area plus window_margin at the back of the lip, widening to the face at bezel_flank.
    # Each cutter starts 0.5 behind the lip and ends 0.5 in front of the face
    d0 = 0.5 * math.tan(math.radians(g("bezel_flank")))
    win = RectangleRounded(bg["win_w"] - 2 * d0, bg["win_h"] - 2 * d0, max(0.2, g("window_r") - d0))
    gc = g("glass_clear")
    gt = lay.module_t + o["glass_dy"]
    for x in lay.chan_x:
        cuts.append(Pos(x, tc, zl - 0.5) * extrude(win, zf - zl + 1.0, taper=-g("bezel_flank")))
        # room for the glass: from the back of the lip out through the back
        cuts.append(Pos(x, gt, zl) * Box(o["glass_w"] + 2 * gc, o["glass_h"] + 2 * gc, 20,
                                         align=(Align.CENTER, Align.CENTER, Align.MAX)))
    # a gap through the screw rail for the pins' solder joints, which stand off the board's front
    if (o["header_dy"] > 0) == bg["up"]:
        zj = zp + o["joint_h"] + g("joint_clear")
        for x in lay.chan_x:
            cuts.append(Pos(x, ri + e * 10, zj) * Box(o["joints_w"] + 3.0, 20, 20,
                                                     align=(Align.CENTER, Align.CENTER, Align.MAX)))
    # pilot holes for the modules' screws, blind, from the rail's top
    for x, t in module_screws(lay):
        cuts.append(Pos(x, t, zp - 0.01) * Cylinder(g("m2_pilot_d") / 2, bg["pilot"] + 0.01, align=up))
    return body.cut(*cuts).clean()


# ----------------------------------------------------------------- stand-in parts (from the parameters)

def fader_zones(lay: Layout):
    """The fader's profile as (s half-width, t0, t1, depth below the frame's top face) boxes, per channel-relative s.

    Retailer photos (2026-12-15): shallow in the middle (rail and track), deep at the motor end and at the
    connector end. Depths are to the housing and motor body with trimmed pins, to the pin tips with full pins."""
    t0, t1 = lay.fader_t0, lay.fader_t1
    hw, cw = g("fader_body_w") / 2, g("fader_conn_w") / 2
    full = g("fader_pins") == "full"
    mz, cz = g("fader_motor_zone_len"), g("fader_conn_zone_len")
    pl = g("fader_motor_pin_len")
    if g("fader_pins_end") == "rear":     # motor at the front end, connector at the rear
        motor, pins, conn = (t0, t0 + mz), (t0 + mz - pl, t0 + mz), (t1 - cz, t1)
    else:
        motor, pins, conn = (t1 - mz, t1), (t1 - mz, t1 - mz + pl), (t0, t0 + cz)
    zones = [(hw, t0, t1, g("fader_mid_depth")), (hw, *motor, g("fader_motor_depth"))]
    if full:
        zones.append((hw, *pins, g("fader_motor_pin_depth")))
    zones.append((cw, *conn, g("fader_conn_pin_depth") if full else g("fader_conn_depth")))
    return zones


def fader_depth_max():
    full = g("fader_pins") == "full"
    return max(g("fader_motor_pin_depth") if full else g("fader_motor_depth"),
               g("fader_conn_pin_depth") if full else g("fader_conn_depth"))


def lever_top():
    """Lever tip above the plate's top face."""
    return g("lever_above_frame") - g("plate_t")


def fader_blocks(lay: Layout):
    p1 = lay.p1
    pt = g("plate_t")
    out = []
    for x in lay.chan_x:
        body = fuse_all([p1.box(x - hw, x + hw, a, b, -pt - dep, -pt) for hw, a, b, dep in fader_zones(lay)])
        lever = p1.box(x - g("lever_across") / 2, x + g("lever_across") / 2,
                       lay.slot_t - g("lever_along") / 2, lay.slot_t + g("lever_along") / 2, -pt, lever_top())
        out.append((body, lever))
    return out


def cap_placeholders(lay: Layout):
    """Render-only fader caps (the real caps are a separate job)."""
    p1 = lay.p1
    lt = lever_top()
    return [p1.box(x - 7, x + 7, lay.slot_t - 10, lay.slot_t + 10, max(0.5, lt - 4), lt + 8)
            for x in lay.chan_x]


def btn_body_len():
    """Button depth below the plate's underside: measured from the bezel's underside, less the plate."""
    v = g("btn_body_len")
    return v if v is not None else g("btn_depth_below_bezel") - g("plate_t")


def button_blocks(lay: Layout):
    p1 = lay.p1
    pt = g("plate_t")
    out = []
    for x in lay.chan_x:
        head = p1.place(Cylinder(g("btn_head_d") / 2, g("btn_head_h"),
                                 align=(Align.CENTER, Align.CENTER, Align.MIN)), x, lay.btn_t, 0)
        thread = p1.place(Cylinder(g("btn_hole_d") / 2 - 0.3, pt + 0.02,
                                   align=(Align.CENTER, Align.CENTER, Align.MAX)), x, lay.btn_t, 0.01)
        nut = p1.place(Cylinder(g("btn_nut_d") / 2, g("btn_nut_t") + g("btn_washer_t"),
                                align=(Align.CENTER, Align.CENTER, Align.MAX)), x, lay.btn_t, -pt)
        body = p1.place(Cylinder(g("btn_body_d") / 2, btn_body_len(),
                                 align=(Align.CENTER, Align.CENTER, Align.MAX)), x, lay.btn_t, -pt)
        out.append((head, thread, nut, body))
    return out


def oled_blocks(lay: Layout):
    p2 = lay.p2
    o = lay.oled
    hg = display_geom(lay)
    out = []
    for x in lay.chan_x:
        tc = lay.module_t
        pcb = p2.box(x - o["board_w"] / 2, x + o["board_w"] / 2, tc - o["board_h"] / 2, tc + o["board_h"] / 2,
                     hg["z_pcb_back"], hg["z_pcb_front"])
        glass = p2.box(x - o["glass_w"] / 2, x + o["glass_w"] / 2, tc + o["glass_dy"] - o["glass_h"] / 2,
                       tc + o["glass_dy"] + o["glass_h"] / 2, hg["z_pcb_front"], hg["z_glass_top"])
        parts = p2.box(x - o["board_w"] / 2 + 3, x + o["board_w"] / 2 - 3, tc - o["board_h"] / 2 + 3,
                       tc + o["board_h"] / 2 - 3, hg["z_parts"] + 0.3, hg["z_pcb_back"])
        hy = tc + o["header_dy"]
        plug = p2.box(x - 5.1, x + 5.1, hy - 1.3, hy + 1.3, hg["z_pcb_back"] - g("plug_back_h"), hg["z_pcb_back"])
        out.append((pcb, glass, parts, plug))
    return out
