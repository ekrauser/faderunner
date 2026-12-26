"""Metal wrap concept: side profiles, feature positions and SendCutSend rule checks.

Plain Python, no CAD library. Writes wrap_layout.json; build_fusion.py reads it inside Fusion and draws
the wrap, the chassis and the cheeks from it.

World frame as in the build123d model (enclosure/model.py): X across the unit (0 at the centre, + to the
user's right), Y from front to back, Z up, 0 at the underside of the chassis floor. The internal parts keep
their PR #10 positions (enclosure/front-edge: buttons above, right-angle headers, trimmed fader pins, front
height 30.0 with the 3 mm ply plate; pr10_layout.json). The metal deck's underside is the ply plate's
underside, and the display face's underside is the display plate's underside, so every vertical gap in
PR #10's build report still holds.

Every bend in the wrap is a straight line across X. The wrap is described by its inner surface (the side
the faders, buttons and displays sit against) as a chain of straight mould lines. Each corner is rounded:
a bend that is convex seen from outside has the inner surface on the inside of the bend (radius R); the
deck-to-display bend turns the other way, so its inner surface is on the outside (R + T).

Run:  python3 wrap_profile.py      (prints the checks; writes wrap_layout.json next to this file)
"""
from __future__ import annotations

import json
import math
from pathlib import Path

HERE = Path(__file__).parent

# ------------------------------------------------------------------ parameters (status words as in enclosure/params.py)
SCS = "sendcutsend.com/materials/5052-aluminum/ datasheet, read 2026-12-15"
PARAMS = {
    "metal": ("5052-H32 aluminium, .080 in", "choice", "docs/enclosure.md, 'Metal wrap concept', 'Material'"),
    "metal_t": (2.032, "datasheet", f"SendCutSend 5052 .080 in (.080 in = 2.032 mm). {SCS}"),
    "bend_r": (0.965, "datasheet", f"SendCutSend 5052 .080 in effective bend radius, .038 in. {SCS}; same in their Fusion rule '.080\" 5052'"),
    "k_factor": (0.48, "datasheet", f"SendCutSend 5052 .080 in K-factor. {SCS}"),
    "die_w": (11.99, "datasheet", f"SendCutSend die width for 5052 .040-.090 in, .472 in. {SCS}"),
    "feature_to_bend": (6.0, "datasheet",
                        "SendCutSend: cut features at least half the die width from a bend's centre line, .236 in "
                        "(sendcutsend.com/guidelines/bending/, read 2026-12-15)"),
    "window_to_bend": (14.0, "datasheet",
                       "SendCutSend 'window bends': bend line to cutout edge .55 in for the .472 in die "
                       "(sendcutsend.com/guidelines/bending/). Applied to every large cutout (slots, button holes, "
                       "windows): the conservative reading of an unclear rule"),
    "min_flange": (7.95, "datasheet", f"SendCutSend 5052 .080 in minimum flange length after bend, .313 in. {SCS}"),
    "max_bend_angle": (130.0, "datasheet", "SendCutSend maximum bend angle (sendcutsend.com/guidelines/bending/)"),
    "fader_angle": (8.0, "choice", "enclosure/params.py"),
    "display_angle": (60.0, "choice", "enclosure/params.py"),
    "front_rake": (15.0, "owner",
                   "Front face leans back from the top to the floor, as PR #10's raked front (owner 2026-12-15, "
                   "15.8 deg there); an angle here because the metal face has no wall thickness to keep"),
    "lip": ("faceted", "choice",
            "Front lip: 'faceted' (two bends, each half the turn, with a flat between: reads as a soft corner) or "
            "'tight' (one bend at the tooling radius). A separate rail is the third option, drawn in the doc"),
    "lip_facet": (10.0, "choice", "Faceted lip: mould-line length of the flat between the two lip bends"),
    "lip_t": (2.0, "choice",
              "Deck's front mould corner, along the deck from PR #10's plate front edge. 2 leaves the front fader "
              "screw hole's edge 8.3 mm from the bend centre line (SendCutSend asks 6.0) and brings the front as far "
              "back as that allows"),
    "top_t": (53.0, "choice",
              "Display face's mould corner into the top cap, along the face from PR #10's display plate origin. "
              "The holder ends at 49.1 and the windows' top edge at 38.9, 14.1 below it"),
    "rear_flange": (20.0, "choice", "Rear flange mould-line length, down the back from the top cap"),
    "wrap_w": (222.0, "choice",
               "Wrap width. PR #10's plate is 216; 222 puts the wrap's screws at |x| 106.3, outside the display "
               "holder (100.5), with 3.0 mm of metal to the edge"),
    "cheek_gap": (0.75, "choice", "Gap between a wrap edge and a cheek, per side (cut, bend and coat tolerance)"),
    "cheek_t": (12.0, "choice", "Cheek thickness: 12 mm solid wood, 4 x 3 mm ply on the K40, or printed"),
    "cheek_proud": (3.0, "choice", "How far a cheek stands out past the wrap's outer surface, all round"),
    "cheek_material": ("walnut", "choice", "'walnut' (solid wood), 'ply' (laminated 3 mm, K40), 'printed' (P1S)"),
    "slot_w": (4.0, "choice",
               "Fader slot width in metal: lever_across 1.6 (estimate) plus 1.2 a side, so the lever stays clear of "
               "the grounded edge"),
    "slot_extra": (2.0, "choice", "Slot beyond travel plus lever, per end (PR #10)"),
    "screw_x": (106.3, "choice", "Wrap screws into the chassis side walls, |x|: the middle of the side wall"),
    "side_wall_in": (100.9, "choice", "Chassis side wall inner face, |x|: 0.4 mm outside the display holder"),
    "floor": (3.0, "choice", "Chassis floor thickness (PR #10)"),
    "rear_wall": (3.0, "choice", "Chassis rear wall thickness (PR #10)"),
    "floor_gap": (0.5, "choice", "Floor front edge behind the front face's inner surface at the floor"),
    "front_lip_h": (6.0, "choice", "Upstand on the floor behind the front face's bottom edge"),
    "front_lip_w": (3.0, "choice", "Upstand thickness"),
    "stud_x": (97.5, "choice",
               "PEM studs in the display face's underside that carry the holder, |x|: between the outer module's "
               "pocket (94.0) and the holder's end (100.5)"),
}


def P(name):
    return PARAMS[name][0]


PR10 = json.loads((HERE / "pr10_layout.json").read_text())

# ------------------------------------------------------------------ 2D vectors in (y, z)


def add(a, b):
    return [a[0] + b[0], a[1] + b[1]]


def sub(a, b):
    return [a[0] - b[0], a[1] - b[1]]


def mul(a, k):
    return [a[0] * k, a[1] * k]


def dot(a, b):
    return a[0] * b[0] + a[1] * b[1]


def cross(a, b):
    return a[0] * b[1] - a[1] * b[0]


def norm(a):
    return math.hypot(*a)


def unit(a):
    n = norm(a)
    return [a[0] / n, a[1] / n]


def ang(deg):
    r = math.radians(deg)
    return [math.cos(r), math.sin(r)]


def left(d):
    return [-d[1], d[0]]


def line_x(p, dp, q, dq):
    a = cross(sub(q, p), dq) / cross(dp, dq)
    return add(p, mul(dp, a))


def foot(p, a, d):
    return add(a, mul(d, dot(sub(p, a), d)))


class Frame:
    """A PR #10 plate frame in YZ: origin on the 3 mm plate's top face, t up the slope, z on the normal."""

    def __init__(self, origin, angle):
        self.o, self.a = origin, angle
        self.d = ang(angle)
        self.n = left(self.d)

    def w(self, t, z=0.0):
        return add(add(self.o, mul(self.d, t)), mul(self.n, z))

    def t_of(self, p):
        return dot(sub(p, self.o), self.d)


T, R, K = P("metal_t"), P("bend_r"), P("k_factor")
p1 = Frame(PR10["p1_origin_yz_3mm"], P("fader_angle"))
p2 = Frame(PR10["p2_origin_yz_3mm"], P("display_angle"))


def U1(t):
    return p1.w(t, -3.0)       # deck underside = PR #10 fader plate underside


def U2(t):
    return p2.w(t, -3.0)       # display face underside = PR #10 display plate underside


# ------------------------------------------------------------------ inner mould line, front to back
rake = P("front_rake")
face_up = ang(90 + rake)
V_l = U1(P("lip_t"))
if P("lip") == "faceted":
    V_f = sub(V_l, mul(ang((P("fader_angle") + 90 + rake) / 2), P("lip_facet")))
    top_front = [V_f, V_l]
    names = ["front face", "lip facet", "deck", "display face", "top cap", "rear flange"]
else:
    V_f = V_l
    top_front = [V_l]
    names = ["front face", "deck", "display face", "top cap", "rear flange"]
# bottom edge: cut square to the face, so its outer corner is the lowest point; put that corner on z = 0
z_b = T * math.sin(math.radians(rake))
V_b = sub(V_f, mul(face_up, (V_f[1] - z_b) / face_up[1]))
V_d = line_x(U1(0), p1.d, U2(0), p2.d)
V_t = U2(P("top_t"))
y_rear_in = PR10["D"]                                      # chassis rear wall's outer face (PR #10 case rear)
V_c = [y_rear_in, V_t[1]]
V_e = [y_rear_in, V_t[1] - P("rear_flange")]
chain = [V_b] + top_front + [V_d, V_t, V_c, V_e]


def turn(a, b, c):
    d1, d2 = unit(sub(b, a)), unit(sub(c, b))
    return math.degrees(math.atan2(cross(d1, d2), dot(d1, d2)))


# corners: centre, tangent points on the inner and outer surfaces
corners = []
for i in range(1, len(chain) - 1):
    a, b, c = chain[i - 1], chain[i], chain[i + 1]
    d1, d2 = unit(sub(b, a)), unit(sub(c, b))
    tn = turn(a, b, c)
    side = 1.0 if tn > 0 else -1.0                       # +1: centre on the left (outer side)
    r_in = R if tn < 0 else R + T
    r_out = R + T if tn < 0 else R
    cen = line_x(add(a, mul(left(d1), side * r_in)), d1, add(b, mul(left(d2), side * r_in)), d2)
    ti1, ti2 = foot(cen, a, d1), foot(cen, b, d2)
    to1, to2 = add(ti1, mul(left(d1), T)), add(ti2, mul(left(d2), T))
    # an arc's middle lies between its centre and the sharp mould corner, whichever way the bend turns
    bis = unit(sub(b, cen))
    mi = add(cen, mul(bis, r_in))
    mo = add(cen, mul(bis, r_out))
    corners.append(dict(i=i, name=f"{names[i - 1]} / {names[i]}", turn=tn, r_in=r_in, r_out=r_out, centre=cen,
                        ti=[ti1, mi, ti2], to=[to1, mo, to2], bend_inside_r=R))


def path(which):
    """Inner ('ti') or outer ('to') surface as line and arc elements, front bottom to rear bottom."""
    els = []
    d0 = unit(sub(chain[1], chain[0]))
    start = chain[0] if which == "ti" else add(chain[0], mul(left(d0), T))
    cur = start
    for c in corners:
        p0, pm, p1_ = c[which]
        els.append(["line", cur, p0])
        els.append(["arc", p0, pm, p1_])
        cur = p1_
    dl = unit(sub(chain[-1], chain[-2]))
    end = chain[-1] if which == "ti" else add(chain[-1], mul(left(dl), T))
    els.append(["line", cur, end])
    return els


inner, outer = path("ti"), path("to")

# segments: mould length and the straight (flat) length between tangent points
segs = []
for i in range(len(chain) - 1):
    a, b = chain[i], chain[i + 1]
    flat = norm(sub(b, a))
    for c in corners:
        if c["i"] == i:
            flat -= norm(sub(c["ti"][2], chain[i]))
        if c["i"] == i + 1:
            flat -= norm(sub(chain[i + 1], c["ti"][0]))
    segs.append(dict(name=names[i], a=a, b=b, mould=norm(sub(b, a)), flat=flat))
flat_len = sum(s["flat"] for s in segs) + sum(math.radians(abs(c["turn"])) * (R + K * T) for c in corners)

# ------------------------------------------------------------------ features
pitch = PR10["pitch"]
chan_x = [(i - 2) * pitch for i in range(5)]
f0, f1, slot_t, btn_t, module_t = PR10["fader_t0"], PR10["fader_t1"], PR10["slot_t"], PR10["btn_t"], PR10["module_t"]
screw_off = (146.0 - 140.0) / 2           # fader_body_len, fader_screw_pitch (both unverified)
slot_len = 100.0 + 4.0 + 2 * P("slot_extra")
oled = PR10["oled"]
win_w, win_h = oled["active_w"] + 2 * 0.5, oled["active_h"] + 2 * 0.5
win_t = module_t + oled["active_dy"]
sx = P("screw_x")


def deck_pt(t):
    """Point on the deck's outer (top) surface, (y, z)."""
    return add(U1(t), mul(p1.n, T))


def disp_pt(t):
    return add(U2(t), mul(p2.n, T))


features = []
for i, x in enumerate(chan_x):
    features.append(dict(kind="fader slot", face="deck", ch=i + 1, x=x, t=slot_t, len=slot_len, w=P("slot_w"), large=True))
    for tt, end in ((f0 + screw_off, "front"), (f1 - screw_off, "rear")):
        features.append(dict(kind="fader screw", face="deck", ch=i + 1, x=x, t=tt, d=3.4, end=end, large=False))
    features.append(dict(kind="button hole", face="deck", ch=i + 1, x=x, t=btn_t, d=16.0, large=True))
    features.append(dict(kind="display window", face="display face", ch=i + 1, x=x, t=win_t, w=win_w, h=win_h,
                         r=0.8, large=True))
for s in (-sx, sx):
    for tt in (f0 + screw_off, btn_t + 4.0):
        features.append(dict(kind="wrap screw", face="deck", x=s, t=tt, d=3.4, large=False))
    features.append(dict(kind="wrap screw", face="display face", x=s, t=25.0, d=3.4, large=False))
for s in (-P("stud_x"), P("stud_x")):
    features.append(dict(kind="PEM stud hole", face="display face", x=s, t=module_t, d=3.1, large=False,
                         note="FH-M3 stud; hole size from the PEM catalogue (SendCutSend sizes it): 3.1 is a placeholder"))
rear_holes = [dict(kind="wrap screw", face="rear flange", x=s, z=V_c[1] - 12.0, d=3.4) for s in (-sx, sx)]

face_frames = {"deck": p1, "display face": p2}
for f in features:
    fr = face_frames[f["face"]]
    seg = next(s for s in segs if s["name"] == f["face"])
    ta, tb = sorted((fr.t_of(seg["a"]), fr.t_of(seg["b"])))
    half = f.get("len", f.get("h", f.get("d", 0))) / 2
    f["to_bend"] = round(min(f["t"] - half - ta, tb - (f["t"] + half)), 2)
    f["need"] = P("window_to_bend") if f["large"] else P("feature_to_bend")
    p_out = deck_pt(f["t"]) if f["face"] == "deck" else disp_pt(f["t"])
    f["yz_outer"] = p_out
    f["normal"] = fr.n

# ------------------------------------------------------------------ checks
checks = []
for f in features:
    checks.append([f"{f['kind']} to bend ({f['face']})", f["to_bend"], ">=", f["need"], f["to_bend"] >= f["need"]])
for h in rear_holes:
    d = 12.0 - h["d"] / 2
    checks.append(["rear flange screw to bend", round(d, 2), ">=", P("feature_to_bend"), d >= P("feature_to_bend")])
edge = P("wrap_w") / 2 - sx - 3.4 / 2
checks.append(["wrap screw hole to the wrap's edge", round(edge, 2), ">=", 2 * T / 2, edge >= T])
for s in segs:
    checks.append([f"straight length, {s['name']}", round(s["flat"], 2), ">=", P("min_flange"), s["flat"] >= P("min_flange")])
for c in corners:
    checks.append([f"bend angle, {c['name']}", round(abs(c["turn"]), 2), "<=", P("max_bend_angle"),
                   abs(c["turn"]) <= P("max_bend_angle")])
checks.append(["flat pattern within 30 x 96 in (762 x 2438 mm)", round(flat_len, 1), "<=", 762.0, flat_len <= 762.0])


def seg_dist(p, a, b):
    ab = sub(b, a)
    u = max(0.0, min(1.0, dot(sub(p, a), ab) / dot(ab, ab)))
    return norm(sub(p, add(a, mul(ab, u))))


motor = [U1(t) if dep == 0 else add(U1(t), mul(p1.n, -dep)) for t in (f0, f0 + 49.0) for dep in (0.0, 7.0, 21.0)]
front_segs = [s for s in segs if s["name"] in ("front face", "lip facet")]
mc = min(seg_dist(m, s["a"], s["b"]) for m in motor for s in front_segs)
checks.append(["fader motor end to the lip and front face, side section", round(mc, 2), ">=", 3.0, mc >= 3.0])

# ------------------------------------------------------------------ chassis profiles (YZ), cheeks
floor_front = max(V_b[0] + P("floor_gap"), 0)
deck_start = corners[len(top_front) - 1]["ti"][2]           # inner tangent point where the deck's flat starts
wall_front = max(floor_front, deck_start[0])
# side wall: floor at the front, up to the deck's flat start, along the inner surface to the rear flange's end
zf = line_x([wall_front, 0], [0, 1], U1(0), p1.d)            # the wall's front edge meets the deck underside
side_wall = [["line", [wall_front, 0.0], zf]]
k0 = len(top_front)            # inner path index: after the lip corners
started = False
for el in inner:
    if el[0] == "arc" and el[1] == corners[k0 - 1]["ti"][0]:
        started = True
        continue
    if started:
        if len(side_wall) == 1:          # the deck's line: start it where the wall's front edge meets it
            el = ["line", zf, el[2]]
        side_wall.append(el)
side_wall.append(["line", V_e, [V_e[0], 0.0]])
side_wall.append(["line", [V_e[0], 0.0], [wall_front, 0.0]])

# cheek: the outer surface offset by cheek_proud, down to z = 0 at the front and the back
cp = P("cheek_proud")
cheek = []
d0 = unit(sub(chain[1], chain[0]))
c_start = add(chain[0], mul(left(d0), T + cp))
c_start = line_x(c_start, d0, [0, 0], [1, 0])                # front edge meets z = 0
cur = c_start
for c in corners:
    d1 = unit(sub(chain[c["i"]], chain[c["i"] - 1]))
    d2 = unit(sub(chain[c["i"] + 1], chain[c["i"]]))
    if c["turn"] < 0:          # convex outside: offset arc, radius r_out + proud
        r = c["r_out"] + cp
        a0 = add(c["centre"], mul(left(d1), r))
        a2 = add(c["centre"], mul(left(d2), r))
        am = add(c["centre"], mul(unit(sub(chain[c["i"]], c["centre"])), r))
        cheek.append(["line", cur, a0])
        cheek.append(["arc", a0, am, a2])
        cur = a2
    else:                      # the outer surface is the inside of this bend: the offset is a sharp corner
        q = line_x(add(chain[c["i"] - 1], mul(left(d1), T + cp)), d1, add(chain[c["i"]], mul(left(d2), T + cp)), d2)
        cheek.append(["line", cur, q])
        cur = q
dl = unit(sub(chain[-1], chain[-2]))
c_end = add(chain[-1], mul(left(dl), T + cp))
c_end = [c_end[0], 0.0]
cheek.append(["line", cur, c_end])
cheek.append(["line", c_end, c_start])
cheek_x_in = P("wrap_w") / 2 + P("cheek_gap")

ys = [p[0] for el in cheek for p in el[1:]]
zs = [p[1] for el in cheek for p in el[1:]]
cheek_size = (max(ys) - min(ys), max(zs) - min(zs))

sizes = dict(
    unit_w=round(2 * (cheek_x_in + P("cheek_t")), 2),
    unit_d=round(cheek_size[0], 2),
    unit_h=round(cheek_size[1], 2),
    wrap_d=round(max(p[0] for el in outer for p in el[1:]) - min(p[0] for el in outer for p in el[1:]), 2),
    wrap_h=round(max(p[1] for el in outer for p in el[1:]), 2),
    deck_top_at_lip=[round(c, 2) for c in add(deck_start, mul(p1.n, T))],
    front_face_top_outer=[round(c, 2) for c in corners[0]["to"][0]],
    lever_above_metal=round(7.2 - T, 2),
    flat=[round(flat_len, 2), P("wrap_w")],
    chassis=[round(2 * (cheek_x_in), 2), round(V_e[0] - floor_front, 2), round(V_c[1], 2)],
)

out = dict(
    T=T, R=R, K=K, wrap_w=P("wrap_w"), names=names,
    chain=chain, corners=[{k: v for k, v in c.items()} for c in corners],
    inner=inner, outer=outer,
    segments=[dict(name=s["name"], mould=round(s["mould"], 3), flat=round(s["flat"], 3)) for s in segs],
    flat_length=round(flat_len, 2),
    deck=dict(origin=p1.o, angle=p1.a, d=p1.d, n=p1.n),
    display=dict(origin=p2.o, angle=p2.a, d=p2.d, n=p2.n),
    features=features, rear_holes=rear_holes,
    chan_x=chan_x,
    chassis=dict(side_wall=side_wall, x_in=P("side_wall_in"), x_out=cheek_x_in, floor_front=floor_front,
                 floor=P("floor"), rear_wall=P("rear_wall"), rear_in=V_e[0] - P("rear_wall"), rear_out=V_e[0],
                 rear_top=V_c[1], front_lip=[floor_front, floor_front + P("front_lip_w"), P("floor") + P("front_lip_h")]),
    cheek=dict(path=cheek, x_in=cheek_x_in, t=P("cheek_t"), size=cheek_size),
    sizes=sizes,
    params={k: dict(value=v[0], status=v[1], source=v[2]) for k, v in PARAMS.items()},
    checks=checks,
)

if __name__ == "__main__":
    (HERE / "wrap_layout.json").write_text(json.dumps(out, indent=1, default=float))
    print("inner mould line (y, z):")
    for n, p in zip(["bottom"] + names, chain):
        print(f"  {n:14s} {p[0]:8.2f} {p[1]:8.2f}")
    for s in segs:
        print(f"  {s['name']:14s} mould {s['mould']:7.2f}  straight {s['flat']:7.2f}")
    for c in corners:
        print(f"  bend {c['name']:28s} {c['turn']:7.2f} deg  inner-surface r {c['r_in']:.3f}")
    print("flat", round(flat_len, 2), "x", P("wrap_w"))
    print("sizes", json.dumps(sizes))
    bad = [c for c in checks if not c[4]]
    for c in checks:
        if not c[4] or "fader" not in c[0] and "button" not in c[0] and "window" not in c[0]:
            print("  ", "ok  " if c[4] else "FAIL", c[0], c[1], c[2], c[3])
    print("checks", len(checks), "failures", len(bad))
