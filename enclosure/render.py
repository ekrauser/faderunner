"""Offscreen renders with VTK: front three-quarter, top, section, rear."""

from __future__ import annotations

import math
from pathlib import Path

import vtk
from build123d import Align, Box, Pos

COLOURS = {
    "case": (0.16, 0.16, 0.17),
    "plate": (0.86, 0.74, 0.55),       # birch ply
    "holder": (0.35, 0.35, 0.38),
    "bezel": (0.09, 0.09, 0.10),
    "board": (0.10, 0.42, 0.22),
    "board part": (0.75, 0.75, 0.70),
    "plug": (0.92, 0.78, 0.25),        # DuPont housings, shown yellow so they stand out
    "fader": (0.30, 0.30, 0.32),
    "lever": (0.80, 0.80, 0.82),
    "cap": (0.08, 0.08, 0.08),
    "button": (0.78, 0.78, 0.80),
    "button ring": (0.95, 0.45, 0.20),
    "glass": (0.05, 0.05, 0.08),
    "active": (0.25, 0.55, 0.95),
    "module": (0.08, 0.25, 0.55),
    "spacer": (0.20, 0.20, 0.20),
    "engrave": (0.33, 0.22, 0.12),
    "case light": (0.50, 0.50, 0.53),
    "desk": (0.82, 0.80, 0.76),
    "seam": (0.55, 0.08, 0.08),
}


def _polydata(shape, tol=0.2):
    verts, tris = shape.tessellate(tol, 0.3)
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
    nf.SetFeatureAngle(35)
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
    a.GetProperty().SetSpecular(0.15)
    a.GetProperty().SetSpecularPower(20)
    out = [a]
    if edges:
        fe = vtk.vtkFeatureEdges()
        fe.SetInputData(pd)
        fe.BoundaryEdgesOn()
        fe.FeatureEdgesOn()
        fe.SetFeatureAngle(35)
        fe.ManifoldEdgesOff()
        fe.NonManifoldEdgesOff()
        fe.Update()
        em = vtk.vtkPolyDataMapper()
        em.SetInputData(fe.GetOutput())
        em.ScalarVisibilityOff()
        ea = vtk.vtkActor()
        ea.SetMapper(em)
        dark = tuple(c * 0.45 for c in colour) if sum(colour) > 0.6 else (0.45, 0.45, 0.47)
        ea.GetProperty().SetColor(*dark)
        ea.GetProperty().SetLineWidth(1.2)
        out.append(ea)
    return out


def render(scene, path: Path, camera: dict, size=(1400, 960), title=None):
    """scene: list of (shape, colour_key). camera: position, focal, up, parallel_scale (optional)."""
    ren = vtk.vtkRenderer()
    ren.SetBackground(0.97, 0.97, 0.96)
    ren.SetBackground2(0.86, 0.87, 0.89)
    ren.GradientBackgroundOn()
    for shape, key in scene:
        if shape is None:
            continue
        for a in _actors(shape, COLOURS[key]):
            ren.AddActor(a)
    light = vtk.vtkLightKit()
    light.AddLightsToRenderer(ren)
    cam = ren.GetActiveCamera()
    cam.SetPosition(*camera["position"])
    cam.SetFocalPoint(*camera["focal"])
    cam.SetViewUp(*camera.get("up", (0, 0, 1)))
    if camera.get("parallel"):
        cam.ParallelProjectionOn()
        cam.SetParallelScale(camera["parallel"])
    else:
        cam.SetViewAngle(camera.get("angle", 24))
    ren.ResetCameraClippingRange()
    if title:
        txt = vtk.vtkTextActor()
        txt.SetInput(title)
        txt.GetTextProperty().SetFontSize(26)
        txt.GetTextProperty().SetColor(0.15, 0.15, 0.15)
        txt.SetPosition(24, size[1] - 50)
        ren.AddViewProp(txt)
    win = vtk.vtkRenderWindow()
    win.SetOffScreenRendering(1)
    win.AddRenderer(ren)
    win.SetSize(*size)
    win.SetMultiSamples(8)
    win.Render()
    f = vtk.vtkWindowToImageFilter()
    f.SetInput(win)
    f.Update()
    w = vtk.vtkPNGWriter()
    w.SetFileName(str(path))
    w.SetInputConnection(f.GetOutputPort())
    w.Write()


def seated_camera(lay):
    """Front three-quarter from about seated eye height: 450 mm above the desk, 550 mm
    in front of the unit, a little to the right."""
    focal = (0, lay.D * 0.45, lay.H_rear * 0.35)
    return dict(position=(260, -550, 450), focal=focal, angle=26)


def front_camera(W, D, H):
    """Front elevation from desk height, orthographic: shows the step-back as a shadow line."""
    return dict(position=(0, -1500, H * 0.45), focal=(0, D / 2, H * 0.45), parallel=max(W * 0.40, H * 0.8))


def three_quarter_camera(W, D, H):
    """Low front three-quarter, from the left, close to desk height."""
    return dict(position=(-420, -430, 150), focal=(0, D * 0.45, H * 0.3), angle=27)


def top_camera(lay):
    return dict(position=(0, lay.D / 2, 1500), focal=(0, lay.D / 2, 0), up=(0, 1, 0),
                parallel=lay.D * 0.56)


def section_camera(lay, x):
    return dict(position=(x + 1500, lay.D / 2, lay.H_rear / 2), focal=(x, lay.D / 2, lay.H_rear / 2),
                parallel=lay.D * 0.42)


def rear_camera(lay):
    return dict(position=(-130, lay.D + 520, 130), focal=(0, lay.D, 35), angle=19)


def cut_x(shape, x_keep_below):
    """Keep the part of a shape at x <= x_keep_below (for a section view)."""
    bb = shape.bounding_box()
    if bb.min.X >= x_keep_below:
        return None
    if bb.max.X <= x_keep_below:
        return shape
    keep = Pos(x_keep_below - 2000, -1000, -1000) * Box(2000, 3000, 3000, align=(Align.MIN, Align.MIN, Align.MIN))
    out = shape & keep
    return out if out.volume > 1e-3 else None
