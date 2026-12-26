"""Export the PR #10 build123d stand-in parts as STEP, for import into Fusion as reference bodies.

The internal parts keep their PR #10 world positions (buttons above, right-angle headers, trimmed pins,
front height 30.0 with the 3 mm plate). The metal deck's underside is the ply plate's underside, so every
vertical gap in PR #10's report holds unchanged. Only the parts that sit on the top face (button bezels,
lever exposure) move down by (3 - T).

Run from the PR #10 enclosure directory:  python refparts.py T OUTDIR
"""
import sys, json, math
sys.path.insert(0, ".")
import params as P
import model as M
import check as C
from build123d import Compound, export_step, Vector

T = float(sys.argv[1])
out = sys.argv[2]

# Same underside plane as PR #10 (front_h 30.0 with plate_t 3): lower the top line by (3 - T) along the normal
a1 = math.radians(P.get("fader_angle"))
P.set_value("front_h", 30.0)
lay3 = M.layout()
P.set_value("plate_t", T)
P.set_value("front_h", 30.0 - (3.0 - T) / math.cos(a1))
lay = M.layout()
# keep the board exactly where PR #10 has it
lay.board_x0, lay.board_y_rear, lay.board_z = lay3.board_x0, lay3.board_y_rear, lay3.board_z
# and the display face's underside exactly on PR #10's display-plate underside
lay.p2 = M.PlateFrame(lay3.p2.origin - lay3.p2.n * (3.0 - T), lay3.p2.angle, lay3.p2.length, lay3.p2.width)

und3 = lay3.p1.w(0, 0, -3.0)
undT = lay.p1.w(0, 0, -T)
# the frames differ in origin along d as well; compare the plane offsets along the normal
n = lay.p1.n
print("underside plane offset (should be 0):", round((undT - und3).dot(n), 4))
n2 = lay.p2.n
print("display underside offset (should be 0):", round((lay.p2.w(0, 0, -T) - lay3.p2.w(0, 0, -3)).dot(n2), 4))

groups = {}
groups["board"] = [C.board_solid(lay)] + list(C.board_blocks(lay).values())
groups["plugs"] = list(C.plug_blocks(lay).values())
fb = M.fader_blocks(lay)
groups["fader-bodies"] = [b for b, l in fb]
groups["fader-levers"] = [l for b, l in fb]
groups["buttons"] = [s for parts in M.button_blocks(lay) for s in parts]
groups["displays"] = [s for parts in M.oled_blocks(lay) for s in parts]
groups["spacers"] = M.spacer_blocks(lay)
groups["holder"] = [M.build_holder(lay)]
groups["caps"] = M.cap_placeholders(lay)
for k, v in groups.items():
    export_step(Compound(children=v), f"{out}/ref-{k}.step")
    bb = Compound(children=v).bounding_box()
    print(k, len(v), [round(x, 2) for x in (bb.min.X, bb.min.Y, bb.min.Z, bb.max.X, bb.max.Y, bb.max.Z)])

info = dict(
    T=T, pitch=lay.pitch, chan_x=lay.chan_x, rib_x=lay.rib_x,
    p1=dict(o=list(lay.p1.origin), angle=lay.p1.angle, L=lay.p1.length, W=lay.p1.width),
    p2=dict(o=list(lay.p2.origin), angle=lay.p2.angle, L=lay.p2.length, W=lay.p2.width),
    fader_t0=lay.fader_t0, fader_t1=lay.fader_t1, slot_t=lay.slot_t, btn_t=lay.btn_t, module_t=lay.module_t,
    board=dict(x0=lay.board_x0, y_rear=lay.board_y_rear, z=lay.board_z),
    holder=M.holder_geom(lay), D3=lay3.D, H_rear3=lay3.H_rear, W3=lay3.W,
    screw_off=(P.get("fader_body_len") - P.get("fader_screw_pitch")) / 2,
    oled=lay.oled,
)
json.dump(info, open(f"{out}/layout.json", "w"), indent=1, default=float)
print(json.dumps({k: info[k] for k in ("p1", "p2", "board")}, default=float))
