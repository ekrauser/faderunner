"""Build the metal wrap concept in Autodesk Fusion from wrap_layout.json.

Runs inside Fusion (Python, adsk API), one step at a time, from a loader script:

    import adsk.core
    def run(_context):
        g = {}
        exec(open(r'<this folder>\\build_fusion.py').read(), g)
        g['step_wrap']()

Fusion works in cm; every number here is mm and goes through cm(). World frame as in wrap_profile.py
and the build123d model: X across, Y front to back, Z up, 0 at the chassis floor's underside.

Steps (in order):
  step_params   user parameters from enclosure/params.py and wrap_profile.py
  step_wrap     the wrap as a solid of uniform thickness, then opens Convert to Sheet Metal with its top
                face selected: press OK in the dialog (Fusion's API has no call that makes a sheet metal
                body from an open profile)
  step_cuts     fader slots, screw holes, button holes, display windows, PEM stud holes, rear flange holes
  step_flat     flat pattern
  step_chassis  printed chassis
  step_cheeks   cheeks
  step_refs     reference parts from PR #10's build123d model (STEP) and the display holder
"""
import json
import math
import os

import adsk.core
import adsk.fusion

HERE = os.path.dirname(os.path.abspath(__file__)) if "__file__" in globals() else None
# Fusion gives a script no __file__: name this folder in FADERUNNER_FUSION then.
FOLDER = os.environ.get("FADERUNNER_FUSION") or HERE
REF = os.path.join(FOLDER, "ref")
L = json.load(open(os.path.join(FOLDER, "wrap_layout.json")))
PR10 = json.load(open(os.path.join(FOLDER, "pr10_layout.json")))

app = adsk.core.Application.get()
ui = app.userInterface
design = adsk.fusion.Design.cast(app.activeProduct)
root = design.rootComponent
VI = adsk.core.ValueInput


def cm(v):
    return v / 10.0


def P3(x, y, z):
    return adsk.core.Point3D.create(cm(x), cm(y), cm(z))


def comp_named(name, create=True):
    for i in range(root.occurrences.count):
        o = root.occurrences.item(i)
        if o.component.name == name:
            return o
    if not create:
        return None
    o = root.occurrences.addNewComponent(adsk.core.Matrix3D.create())
    o.component.name = name
    return o


# ------------------------------------------------------------------ parameters
USER_PARAMS = [
    # name, value, unit, comment (status and source, as in enclosure/params.py)
    ("board_w", 100.0, "mm", "board: Board outline, board/board.json"),
    ("board_d", 100.0, "mm", "board: Board outline, board/board.json"),
    ("board_t", 1.6, "mm", "board: Board thickness"),
    ("standoff_h", 6.0, "mm", "choice: Board bottom above the floor"),
    ("fader_body_len", 146.0, "mm", "unverified: Bax-shop listing 37 x 18 x 146 mm, read 2026-12-14"),
    ("fader_body_w", 16.6, "mm", "unverified: retailer photo scaled from the listing, 2026-12-15"),
    ("fader_travel", 100.0, "mm", "datasheet: Behringer product page"),
    ("lever_above_frame", 7.2, "mm", "unverified: retailer photo, 2026-12-15"),
    ("lever_across", 1.6, "mm", "estimate: lever thickness across the slot"),
    ("lever_along", 4.0, "mm", "estimate: lever size along the travel"),
    ("fader_screw_pitch", 140.0, "mm", "unverified: guess, listing length less 3 mm a side"),
    ("fader_screw_d", 3.4, "mm", "unverified: clearance hole; thread not measured"),
    ("btn_hole_d", 16.0, "mm", "unverified: common size for this style"),
    ("btn_head_d", 19.0, "mm", "unverified: bezel diameter"),
    ("btn_nut_d", 21.0, "mm", "unverified: nut across corners"),
    ("btn_depth_below_bezel", 22.0, "mm", "measured: owner 2026-12-15, approximate, with wires"),
    ("oled_board_w", 35.4, "mm", "unverified: 1.3 in module, Pololu page"),
    ("oled_board_h", 33.5, "mm", "unverified: 1.3 in module, Pololu page"),
    ("oled_active_w", 29.42, "mm", "unverified: 1.3 in module active area"),
    ("oled_active_h", 14.70, "mm", "unverified: 1.3 in module active area"),
    ("window_margin", 0.5, "mm", "choice: window = active area plus this per side"),
    ("window_r", 0.8, "mm", "choice: window corner radius"),
    ("pitch", 38.0, "mm", "choice: channel pitch (solved in PR #10 for the 1.3 in module)"),
    ("fader_angle", 8.0, "deg", "choice: fader deck slope"),
    ("display_angle", 60.0, "deg", "choice: display face slope"),
    ("headers_right_angle", 1.0, "", "owner 2026-12-15: board headers right-angle (1) not straight (0); plug top 6 mm above the board"),
    ("ra_plug_top", 6.0, "mm", "unverified: right-angle DuPont housing top above the board"),
    ("plug_clear", 4.0, "mm", "choice: least gap above a right-angle housing"),
    ("metal_t", 2.032, "mm", "datasheet: SendCutSend 5052-H32 .080 in"),
    ("bend_r", 0.965, "mm", "datasheet: SendCutSend 5052 .080 in bend radius .038 in"),
    ("k_factor", 0.48, "", "datasheet: SendCutSend 5052 .080 in"),
    ("wrap_w", 222.0, "mm", "choice: wrap width across the bends"),
    ("slot_w", 4.0, "mm", "choice: fader slot width in metal, 1.2 mm a side round the 1.6 mm lever"),
    ("slot_len", 108.0, "mm", "choice: travel + lever_along + 2 x 2"),
    ("front_rake", 15.0, "deg", "owner: raked front, as PR #10"),
    ("lip_facet", 10.0, "mm", "choice: faceted front lip, flat between its two bends"),
    ("cheek_t", 12.0, "mm", "choice: cheek thickness"),
    ("cheek_proud", 3.0, "mm", "choice: cheek stands out past the wrap"),
    ("cheek_gap", 0.75, "mm", "choice: wrap edge to cheek, per side"),
    ("cheek_material", 0.0, "", "choice: 0 walnut (solid wood), 1 laminated 3 mm ply (K40), 2 printed (P1S)"),
    ("screw_x", 106.3, "mm", "choice: wrap screws into the chassis side walls, |x|"),
    ("front_h", L["sizes"]["deck_top_at_lip"][1], "mm",
     "result: deck top surface where the front lip's last bend ends (the round-2 clearances fix it)"),
]


def step_params():
    up = design.userParameters
    for name, val, unit, comment in USER_PARAMS:
        p = up.itemByName(name)
        expr = f"{val} {unit}".strip() if unit else f"{val}"
        if p:
            p.expression = expr
            p.comment = comment
        else:
            up.add(name, VI.createByString(expr), unit, comment)
    print("user parameters:", up.count)


# ------------------------------------------------------------------ sketch helpers
def draw_path(sk, elements, x=0.0):
    """Draw line/arc elements given in world (y, z) on a sketch on a YZ plane at x. Shares end points."""
    pts = {}

    def key(p):
        return (round(p[0], 4), round(p[1], 4))

    def mpt(p):
        return sk.modelToSketchSpace(P3(x, p[0], p[1]))

    arcs = []
    for el in elements:
        if el[0] == "arc":
            a = sk.sketchCurves.sketchArcs.addByThreePoints(mpt(el[1]), mpt(el[2]), mpt(el[3]))
            arcs.append(a)
            for sp in (a.startSketchPoint, a.endSketchPoint):
                g = sk.sketchToModelSpace(sp.geometry)
                pts[(round(g.y * 10, 3), round(g.z * 10, 3))] = sp

    def lookup(p):
        k = (round(p[0], 3), round(p[1], 3))
        best = None
        for kk, sp in pts.items():
            if abs(kk[0] - k[0]) < 2e-3 and abs(kk[1] - k[1]) < 2e-3:
                best = sp
        return best

    lines = []
    for el in elements:
        if el[0] == "line":
            a = lookup(el[1]) or mpt(el[1])
            b = lookup(el[2]) or mpt(el[2])
            ln = sk.sketchCurves.sketchLines.addByTwoPoints(a, b)
            lines.append(ln)
            for sp in (ln.startSketchPoint, ln.endSketchPoint):
                g = sk.sketchToModelSpace(sp.geometry)
                pts[(round(g.y * 10, 3), round(g.z * 10, 3))] = sp
    return arcs, lines


def reverse(elements):
    out = []
    for el in reversed(elements):
        if el[0] == "line":
            out.append(["line", el[2], el[1]])
        else:
            out.append(["arc", el[3], el[2], el[1]])
    return out


def largest_profile(sk):
    best = None
    for i in range(sk.profiles.count):
        pr = sk.profiles.item(i)
        a = pr.areaProperties().area
        if best is None or a > best[0]:
            best = (a, pr)
    return best[1]




def yz_plane_at(comp, x):
    pi = comp.constructionPlanes.createInput()
    pi.setByOffset(comp.yZConstructionPlane, VI.createByReal(cm(x)))
    return comp.constructionPlanes.add(pi)


def xy_plane_at(comp, z):
    pi = comp.constructionPlanes.createInput()
    pi.setByOffset(comp.xYConstructionPlane, VI.createByReal(cm(z)))
    return comp.constructionPlanes.add(pi)


def extrude_x(comp, prof, x0, x1, op):
    """Extrude a YZ-plane profile (sketched at x = 0) from x0 to x1."""
    ef = comp.features.extrudeFeatures
    ei = ef.createInput(prof, op)
    ei.startExtent = adsk.fusion.OffsetStartDefinition.create(VI.createByReal(cm(x0)))
    ei.setOneSideExtent(adsk.fusion.DistanceExtentDefinition.create(VI.createByReal(cm(x1 - x0))),
                        adsk.fusion.ExtentDirections.PositiveExtentDirection)
    return ef.add(ei)


def tool_cut(comp, target, tools, name):
    """Cut temporary B-rep tool solids (cylinders, boxes) from a body: base feature plus combine."""
    if not tools:
        return
    bf = comp.features.baseFeatures.add()
    bf.name = name + " (tools)"
    bf.startEdit()
    bodies = adsk.core.ObjectCollection.create()
    for t in tools:
        bodies.add(comp.bRepBodies.add(t, bf))
    bf.finishEdit()
    tool_bodies = adsk.core.ObjectCollection.create()
    for i in range(bf.bodies.count):
        tool_bodies.add(bf.bodies.item(i))
    ci = comp.features.combineFeatures.createInput(target, tool_bodies)
    ci.operation = adsk.fusion.FeatureOperations.CutFeatureOperation
    ci.isKeepToolBodies = False
    cf = comp.features.combineFeatures.add(ci)
    cf.name = name


def tool_add(comp, target, tools, name):
    if not tools:
        return
    bf = comp.features.baseFeatures.add()
    bf.name = name + " (tools)"
    bf.startEdit()
    for t in tools:
        comp.bRepBodies.add(t, bf)
    bf.finishEdit()
    tool_bodies = adsk.core.ObjectCollection.create()
    for i in range(bf.bodies.count):
        tool_bodies.add(bf.bodies.item(i))
    ci = comp.features.combineFeatures.createInput(target, tool_bodies)
    ci.operation = adsk.fusion.FeatureOperations.JoinFeatureOperation
    ci.isKeepToolBodies = False
    cf = comp.features.combineFeatures.add(ci)
    cf.name = name


TB = adsk.fusion.TemporaryBRepManager.get()


def cyl(p_a, p_b, d):
    return TB.createCylinderOrCone(P3(*p_a), cm(d / 2), P3(*p_b), cm(d / 2))


def box(x0, y0, z0, x1, y1, z1):
    c = P3((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2)
    obb = adsk.core.OrientedBoundingBox3D.create(c, adsk.core.Vector3D.create(1, 0, 0), adsk.core.Vector3D.create(0, 1, 0),
                                                 cm(x1 - x0), cm(y1 - y0), cm(z1 - z0))
    return TB.createBox(obb)


def along_normal(f, x, depth_out, depth_in, base_offset=0.0):
    """End points of a segment on a feature's outer point, along the face normal (mm)."""
    n = f["normal"]
    y, z = f["yz_outer"]
    y, z = y + n[0] * base_offset, z + n[1] * base_offset
    return (x, y + n[0] * depth_out, z + n[1] * depth_out), (x, y - n[0] * depth_in, z - n[1] * depth_in)


# ------------------------------------------------------------------ document (re-runnable from scratch)
DOC_NAME = "faderunner enclosure - metal wrap concept"
COMPONENTS = ["wrap (5052 .080 sheet metal)", "chassis (printed)", "cheek left", "cheek right",
              "display holder (printed)", "reference parts (PR #10)"]


def step_doc():
    """Activate the design in the faderunner project, creating project and document if they are missing, and
    delete this build's components so every later step starts from nothing. Touches no other document."""
    global design, root
    hub = app.data.activeHub
    proj = None
    for i in range(hub.dataProjects.count):
        if hub.dataProjects.item(i).name == "faderunner":
            proj = hub.dataProjects.item(i)
    if proj is None:
        proj = hub.dataProjects.add("faderunner")
        print("created project faderunner")
    doc = None
    for i in range(app.documents.count):
        d = app.documents.item(i)
        if d.name.startswith(DOC_NAME):
            doc = d
    if doc is None:
        files = proj.rootFolder.dataFiles
        df = None
        for i in range(files.count):
            if files.item(i).name == DOC_NAME:
                df = files.item(i)
        if df is not None:
            doc = app.documents.open(df)
        else:
            doc = app.documents.add(adsk.core.DocumentTypes.FusionDesignDocumentType)
            doc.saveAs(DOC_NAME, proj.rootFolder, "Metal wrap concept for the faderunner enclosure", "")
            print("created document")
    doc.activate()
    design = adsk.fusion.Design.cast(app.activeProduct)
    design.designType = adsk.fusion.DesignTypes.ParametricDesignType
    design.fusionUnitsManager.distanceDisplayUnits = adsk.fusion.DistanceUnits.MillimeterDistanceUnits
    root = design.rootComponent
    for i in range(root.occurrences.count - 1, -1, -1):
        o = root.occurrences.item(i)
        if o.component.name in COMPONENTS or o.component.name.startswith("zz test"):
            o.deleteMe()
    print("document", doc.name, "occurrences left", root.occurrences.count, "timeline", design.timeline.count)


# ------------------------------------------------------------------ the wrap
def wrap_occ():
    return comp_named("wrap (5052 .080 sheet metal)")


def step_wrap():
    """The wrap as a solid of uniform thickness (2.032 mm) with the SendCutSend bend radius at every bend.
    Opens no dialog."""
    occ = wrap_occ()
    comp = occ.component
    comp.activeSheetMetalRule = design.librarySheetMetalRules.itemByName('.080" 5052')
    sk = comp.sketches.add(comp.yZConstructionPlane)
    sk.name = "wrap profile (side section)"
    inner, outer = L["inner"], L["outer"]
    elements = list(inner) + [["line", inner[-1][-1], outer[-1][-1]]] + reverse(outer) + [["line", outer[0][1], inner[0][1]]]
    draw_path(sk, elements)
    prof = largest_profile(sk)
    ei = comp.features.extrudeFeatures.createInput(prof, adsk.fusion.FeatureOperations.NewBodyFeatureOperation)
    ei.setSymmetricExtent(VI.createByString("wrap_w"), True)
    ext = comp.features.extrudeFeatures.add(ei)
    ext.name = "wrap solid"
    body = ext.bodies.item(0)
    body.name = "wrap"
    print("profiles", sk.profiles.count, "volume mm3", round(body.volume * 1000, 1), "faces", body.faces.count,
          "expected", round(L["flat_length"] * L["wrap_w"] * L["T"], 1))


def deck_top_face(body):
    n = L["deck"]["n"]
    best = None
    for f in body.faces:
        if f.geometry.surfaceType != adsk.core.SurfaceTypes.PlaneSurfaceType:
            continue
        ok, nn = f.evaluator.getNormalAtPoint(f.pointOnFace)
        if abs(nn.x) < 1e-6 and abs(nn.y - n[0]) < 1e-3 and abs(nn.z - n[1]) < 1e-3:
            if best is None or f.area > best.area:
                best = f
    return best


def step_convert_open():
    """Selects the deck's top face and opens Convert to Sheet Metal. The owner presses OK. Make no Fusion call
    until the owner confirms."""
    occ = wrap_occ()
    body = occ.component.bRepBodies.itemByName("wrap")
    f = deck_top_face(body)
    sel = ui.activeSelections
    sel.clear()
    sel.add(f.createForAssemblyContext(occ))
    app.executeTextCommand("Commands.Start ConvertToSheetMetalCmd")


def step_check_sheet():
    comp = wrap_occ().component
    for b in comp.bRepBodies:
        print("body", b.name, "sheet metal", b.isSheetMetal)
    r = comp.activeSheetMetalRule
    print("rule", r.name, r.thickness.expression, r.bendRadius.expression, r.kFactor.expression if hasattr(r.kFactor, "expression") else r.kFactor)


def _face_by_normal(body, n, near):
    """Planar face of a body with outward normal n (y, z) that contains the point near (x, y, z), mm."""
    p = P3(*near)
    best = None
    for f in body.faces:
        if f.geometry.surfaceType != adsk.core.SurfaceTypes.PlaneSurfaceType:
            continue
        ok, nn = f.evaluator.getNormalAtPoint(f.pointOnFace)
        if abs(nn.x) > 1e-6 or abs(nn.y - n[0]) > 1e-3 or abs(nn.z - n[1]) > 1e-3:
            continue
        d = abs((p.y - f.pointOnFace.y) * nn.y + (p.z - f.pointOnFace.z) * nn.z)
        if d < 1e-3 and (best is None or f.area > best.area):
            best = f
    return best


def _slot(sk, f):
    """Slot along the face's slope, drawn in world points mapped to the sketch."""
    d = L["deck"]["d"]
    a = (f["len"] - f["w"]) / 2
    r = f["w"] / 2
    y, z = f["yz_outer"]
    n = f["normal"]

    def W_(s, t):   # s across (x), t up the slope from the feature centre
        return sk.modelToSketchSpace(P3(f["x"] + s, y + d[0] * t, z + d[1] * t))
    arcs = sk.sketchCurves.sketchArcs
    lines = sk.sketchCurves.sketchLines
    a1 = arcs.addByThreePoints(W_(-r, a), W_(0, a + r), W_(r, a))
    a2 = arcs.addByThreePoints(W_(r, -a), W_(0, -a - r), W_(-r, -a))
    def ep(arc, target):
        return arc.startSketchPoint if arc.startSketchPoint.geometry.distanceTo(target) < 1e-6 else arc.endSketchPoint
    lines.addByTwoPoints(ep(a1, W_(r, a)), ep(a2, W_(r, -a)))
    lines.addByTwoPoints(ep(a1, W_(-r, a)), ep(a2, W_(-r, -a)))


def _rrect(sk, f, frame):
    d = L[frame]["d"]
    y, z = f["yz_outer"]
    hw, hh, r = f["w"] / 2, f["h"] / 2, f["r"]

    def W_(s, t):
        return sk.modelToSketchSpace(P3(f["x"] + s, y + d[0] * t, z + d[1] * t))
    arcs = sk.sketchCurves.sketchArcs
    lines = sk.sketchCurves.sketchLines
    k = r * (1 - math.sqrt(0.5))
    cs = []
    for sx, st in ((1, 1), (-1, 1), (-1, -1), (1, -1)):
        cs.append(arcs.addByThreePoints(W_(sx * hw, st * (hh - r)), W_(sx * (hw - k), st * (hh - k)), W_(sx * (hw - r), st * hh)))

    def ep(a, target):
        return a.startSketchPoint if a.startSketchPoint.geometry.distanceTo(target) < 1e-6 else a.endSketchPoint
    lines.addByTwoPoints(ep(cs[0], W_(hw - r, hh)), ep(cs[1], W_(-hw + r, hh)))
    lines.addByTwoPoints(ep(cs[1], W_(-hw, hh - r)), ep(cs[2], W_(-hw, -hh + r)))
    lines.addByTwoPoints(ep(cs[2], W_(-hw + r, -hh)), ep(cs[3], W_(hw - r, -hh)))
    lines.addByTwoPoints(ep(cs[3], W_(hw, -hh + r)), ep(cs[0], W_(hw, hh - r)))


def _cut_sketch(comp, body, sk, name):
    profs = adsk.core.ObjectCollection.create()
    face_area = None
    for i in range(sk.profiles.count):
        pr = sk.profiles.item(i)
        a = pr.areaProperties().area
        if a < 50.0:          # cm2: every cutout, not a projected face outline
            profs.add(pr)
    ef = comp.features.extrudeFeatures
    ei = ef.createInput(profs, adsk.fusion.FeatureOperations.CutFeatureOperation)
    ei.setOneSideExtent(adsk.fusion.DistanceExtentDefinition.create(VI.createByReal(cm(L["T"] + 1.0))),
                        adsk.fusion.ExtentDirections.NegativeExtentDirection)
    ei.participantBodies = [body]
    e = ef.add(ei)
    e.name = name
    return profs.count


def step_cuts():
    """Fader slots, fader screw holes, button holes and wrap screw holes in the deck; windows, screw holes and
    PEM stud holes in the display face; screw holes in the rear flange."""
    comp = wrap_occ().component
    body = comp.bRepBodies.item(0)
    feats = L["features"]
    # deck
    f0 = next(f for f in feats if f["face"] == "deck")
    face = _face_by_normal(body, L["deck"]["n"], (0, *f0["yz_outer"]))
    sk = comp.sketches.add(face)
    sk.isComputeDeferred = True
    sk.name = "deck cutouts"
    for f in feats:
        if f["face"] != "deck":
            continue
        if f["kind"] == "fader slot":
            _slot(sk, f)
        else:
            c = P3(f["x"], *f["yz_outer"])
            circ = sk.sketchCurves.sketchCircles.addByCenterRadius(sk.modelToSketchSpace(c), cm(f["d"] / 2))
            dim = sk.sketchDimensions.addDiameterDimension(circ, sk.modelToSketchSpace(P3(f["x"] + 6, *f["yz_outer"])))
            dim.parameter.expression = {"button hole": "btn_hole_d", "fader screw": "fader_screw_d"}.get(f["kind"], "3.4 mm")
    sk.isComputeDeferred = False
    n1 = _cut_sketch(comp, body, sk, "deck cutouts")
    # display face
    f0 = next(f for f in feats if f["face"] == "display face")
    face = _face_by_normal(body, L["display"]["n"], (0, *f0["yz_outer"]))
    sk = comp.sketches.add(face)
    sk.isComputeDeferred = True
    sk.name = "display face cutouts"
    for f in feats:
        if f["face"] != "display face":
            continue
        if f["kind"] == "display window":
            _rrect(sk, f, "display")
        else:
            sk.sketchCurves.sketchCircles.addByCenterRadius(sk.modelToSketchSpace(P3(f["x"], *f["yz_outer"])), cm(f["d"] / 2))
    sk.isComputeDeferred = False
    n2 = _cut_sketch(comp, body, sk, "display face cutouts")
    # rear flange: outer face normal +y
    h0 = L["rear_holes"][0]
    yo = L["chassis"]["rear_out"] + L["T"]
    face = _face_by_normal(body, [1.0, 0.0], (0, yo, h0["z"]))
    sk = comp.sketches.add(face)
    sk.name = "rear flange holes"
    for h in L["rear_holes"]:
        sk.sketchCurves.sketchCircles.addByCenterRadius(sk.modelToSketchSpace(P3(h["x"], yo, h["z"])), cm(h["d"] / 2))
    n3 = _cut_sketch(comp, body, sk, "rear flange holes")
    print("cut profiles: deck", n1, "display", n2, "rear", n3, "volume mm3", round(body.volume * 1000, 1))


def step_flat():
    """Flat pattern from the deck's top face; its size against wrap_profile.py's own calculation."""
    comp = wrap_occ().component
    body = comp.bRepBodies.item(0)
    if comp.flatPattern:
        comp.flatPattern.deleteMe()
    fp = comp.createFlatPattern(deck_top_face(body))
    fb = fp.flatBody.boundingBox
    dims = sorted([round((fb.maxPoint.x - fb.minPoint.x) * 10, 3), round((fb.maxPoint.y - fb.minPoint.y) * 10, 3),
                   round((fb.maxPoint.z - fb.minPoint.z) * 10, 3)], reverse=True)
    print("fusion flat pattern bbox mm", dims, "own calculation", L["flat_length"], "x", L["wrap_w"],
          "difference", round(dims[0] - L["flat_length"], 3))
    nb = fp.bendLinesBody
    print("bend lines", nb.edges.count if nb else None)
    return fp
