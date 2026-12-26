"""Renders of the metal wrap concept from the build123d twin: docs/img/enclosure/metal-*.png.

Offscreen VTK, as enclosure/render.py. Colours follow concept image 32: sage panel, walnut cheeks.
The fader caps are black placeholder blocks (caps are a separate job).

Run from enclosure/:  uv run python fusion/render_twin.py   (after fusion/twin.py)
"""
from __future__ import annotations

import json
import math
import sys
from pathlib import Path

import vtk
from build123d import Align, Box, Pos, import_step

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE))
import twin  # noqa: E402

IMG = HERE.parent.parent / "docs" / "img" / "enclosure"
COL = {
    "wrap": (0.58, 0.67, 0.56),        # sage, about RAL 6021
    "cheek": (0.36, 0.21, 0.12),       # walnut
    "chassis": (0.20, 0.20, 0.21),
    "holder": (0.35, 0.35, 0.38),
    "board": (0.10, 0.42, 0.22),
    "plug": (0.92, 0.78, 0.25),
    "fader": (0.42, 0.42, 0.44),
    "lever": (0.80, 0.80, 0.82),
    "cap": (0.08, 0.08, 0.08),
    "button": (0.90, 0.87, 0.76),      # cream
    "display": (0.05, 0.05, 0.08),
    "spacer": (0.2, 0.2, 0.2),
    "desk": (0.80, 0.70, 0.56),
}


def _polydata(shape, tol=0.15):
    verts, tris = shape.tessellate(tol, 0.25)
    pts = vtk.vtkPoints()
    for v in verts:
        pts.InsertNextPoint(v.X, v.Y, v.Z)
    cells = vtk.vtkCellArray()
    for t in tris:
        cells.InsertNextCell(3)
        for i in t:
            cells.InsertCellPoint(i)
    pd = vtk.vtkPolyData()
    pd.SetPoints(pts)
    pd.SetPolys(cells)
    nf = vtk.vtkPolyDataNormals()
    nf.SetInputData(pd)
    nf.SetFeatureAngle(30)
    nf.SplittingOn()
    nf.Update()
    return nf.GetOutput()


def _actors(shape, colour, edges=True):
    pd = _polydata(shape)
    m = vtk.vtkPolyDataMapper()
    m.SetInputData(pd)
    a = vtk.vtkActor()
    a.SetMapper(m)
    a.GetProperty().SetColor(*colour)
    a.GetProperty().SetSpecular(0.2)
    a.GetProperty().SetSpecularPower(25)
    out = [a]
    if edges:
        fe = vtk.vtkFeatureEdges()
        fe.SetInputData(pd)
        fe.BoundaryEdgesOn()
        fe.FeatureEdgesOn()
        fe.SetFeatureAngle(30)
        fe.ManifoldEdgesOff()
        fe.NonManifoldEdgesOff()
        fe.Update()
        em = vtk.vtkPolyDataMapper()
        em.SetInputData(fe.GetOutput())
        em.ScalarVisibilityOff()
        ea = vtk.vtkActor()
        ea.SetMapper(em)
        ea.GetProperty().SetColor(*(c * 0.55 for c in colour))
        ea.GetProperty().SetLineWidth(1.0)
        out.append(ea)
    return out


def render(scene, path, camera, size=(1600, 1100), title=None):
    ren = vtk.vtkRenderer()
    ren.SetBackground(0.97, 0.97, 0.96)
    ren.SetBackground2(0.86, 0.87, 0.89)
    ren.GradientBackgroundOn()
    for shape, key in scene:
        for a in _actors(shape, COL[key], edges=key not in ("desk",)):
            ren.AddActor(a)
    vtk.vtkLightKit().AddLightsToRenderer(ren)
    cam = ren.GetActiveCamera()
    cam.SetPosition(*camera["position"])
    cam.SetFocalPoint(*camera["focal"])
    cam.SetViewUp(*camera.get("up", (0, 0, 1)))
    if camera.get("parallel"):
        cam.ParallelProjectionOn()
        cam.SetParallelScale(camera["parallel"])
    else:
        cam.SetViewAngle(camera.get("angle", 22))
    ren.ResetCameraClippingRange()
    if title:
        txt = vtk.vtkTextActor()
        txt.SetInput(title)
        txt.GetTextProperty().SetFontSize(28)
        txt.GetTextProperty().SetColor(0.15, 0.15, 0.15)
        txt.SetPosition(24, size[1] - 52)
        ren.AddViewProp(txt)
    win = vtk.vtkRenderWindow()
    win.SetOffScreenRendering(1)
    win.AddRenderer(ren)
    win.SetSize(*size)
    win.SetMultiSamples(8)
    win.Render()
    w2i = vtk.vtkWindowToImageFilter()
    w2i.SetInput(win)
    w2i.Update()
    wr = vtk.vtkPNGWriter()
    wr.SetFileName(str(path))
    wr.SetInputConnection(w2i.GetOutputPort())
    wr.Write()
    print("wrote", path)


def flat_png(path, total, bends, feats, W):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    from matplotlib.patches import FancyBboxPatch, Circle, Rectangle
    fig, ax = plt.subplots(figsize=(13, 9.5), dpi=130)
    ax.add_patch(Rectangle((0, -W / 2), total, W, fc=COL["wrap"], ec="k", lw=1.2))
    for f in feats:
        u, v = f["u"], f["x"]
        if f["kind"] == "fader slot":
            ax.add_patch(FancyBboxPatch((u - f["len"] / 2 + f["w"] / 2, v - f["w"] / 2 + f["w"] / 2 * 0), f["len"] - f["w"], f["w"] - 0.001,
                                        boxstyle=f"round,pad=0,rounding_size={f['w'] / 2 - 0.01}", fc="white", ec="k", lw=0.8,
                                        mutation_aspect=1))
        elif f["kind"] == "display window":
            ax.add_patch(FancyBboxPatch((u - f["h"] / 2, v - f["w"] / 2), f["h"], f["w"],
                                        boxstyle=f"round,pad=0,rounding_size={f['r']}", fc="white", ec="k", lw=0.8))
        else:
            ax.add_patch(Circle((u, v), f["d"] / 2, fc="white", ec="k", lw=0.8))
    for b in bends:
        ax.plot([b["u"], b["u"]], [-W / 2, W / 2], ls="--", color="#1f4fa0", lw=1.0)
        ax.text(b["u"], W / 2 + 4, f"{b['angle']:.1f}° {b['direction']}", rotation=90, ha="center", va="bottom", fontsize=8,
                color="#1f4fa0")
    ax.annotate("", xy=(total, -W / 2 - 10), xytext=(0, -W / 2 - 10), arrowprops=dict(arrowstyle="<->", lw=0.8))
    ax.text(total / 2, -W / 2 - 14, f"{total:.2f} mm (K 0.48, R 0.965, t 2.032)", ha="center", va="top", fontsize=9)
    ax.annotate("", xy=(total + 10, W / 2), xytext=(total + 10, -W / 2), arrowprops=dict(arrowstyle="<->", lw=0.8))
    ax.text(total + 13, 0, f"{W:.0f} mm", rotation=90, va="center", fontsize=9)
    ax.text(2, -W / 2 + 3, "front face's bottom edge", fontsize=8, va="bottom")
    ax.text(total - 2, -W / 2 + 3, "rear flange's edge", fontsize=8, va="bottom", ha="right")
    ax.set_xlim(-10, total + 25)
    ax.set_ylim(-W / 2 - 25, W / 2 + 40)
    ax.set_aspect("equal")
    ax.axis("off")
    ax.set_title("Metal wrap, flat pattern seen from the outer (coated, visible) face. Dashed: bend centre lines; "
                 "'up' bends toward the viewer", fontsize=10)
    fig.tight_layout()
    fig.savefig(path)
    print("wrote", path)


def main():
    parts, refs = twin.main()
    caps = refs["caps"]
    scene = [(parts["wrap"], "wrap"), (parts["cheek left"], "cheek"), (parts["cheek right"], "cheek"),
             (parts["chassis"], "chassis"), (parts["display holder"], "holder"),
             (refs["fader-levers"], "lever"), (caps, "cap"), (refs["buttons"], "button"),
             (refs["displays"], "display")]
    desk = Pos(0, 120, -3.5) * Box(700, 600, 1, align=(Align.CENTER, Align.CENTER, Align.MAX))
    IMG.mkdir(parents=True, exist_ok=True)
    fc = (0, 125, 50)
    render(scene + [(desk, "desk")], IMG / "metal-three-quarter.png",
           dict(position=(-420, -430, 380), focal=fc, angle=24),
           title="Metal wrap concept: sage 5052 wrap, walnut cheeks (render of the build123d twin)")
    render(scene + [(desk, "desk")], IMG / "metal-front.png",
           dict(position=(0, -900, 25), focal=(0, 125, 55), parallel=95),
           title="Front, from desk height")
    # section through channel 3 (x = 0): keep x <= 0, look from +x
    cut = Pos(0, 0, -50) * Box(600, 800, 400, align=(Align.MIN, Align.CENTER, Align.MIN))
    sec = []
    for shape, key in scene + [(refs["fader-bodies"], "fader"), (refs["board"], "board"), (refs["plugs"], "plug"),
                               (refs["spacers"], "spacer")]:
        if key == "cheek":
            continue
        try:
            s2 = shape.cut(cut)
        except Exception:
            continue
        if s2.volume > 1e-6:
            sec.append((s2, key))
    render(sec, IMG / "metal-section-channel-3.png", size=(2000, 1000), camera=dict(position=(700, 126, 55), focal=(0, 126, 55), parallel=72),
           title="Section through channel 3 (x = 0), cheek removed")
    total, bends, feats = twin.flat_pattern()
    flat_png(IMG / "metal-flat-pattern.png", total, bends, feats, twin.W)


if __name__ == "__main__":
    main()
