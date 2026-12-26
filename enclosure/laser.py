"""Laser files: SVG and DXF, mm at 1:1.

K40 Whisperer convention (LightBurn reads the colours as layers):
  cut             red   #FF0000, hairline stroke
  vector engrave  blue  #0000FF, hairline stroke
  raster engrave  black #000000, filled

Cut paths are offset by half the kerf so parts come out at size: holes and
slots shrink, outlines grow. Engraving is not offset.
"""

from __future__ import annotations

import math
from pathlib import Path

import ezdxf
from build123d import Align, Text

import model as mdl
import params as P

g = P.get
COL = {"cut": "#FF0000", "vector": "#0000FF", "raster": "#000000"}
DXF_LAYER = {"cut": ("CUT", 1), "vector": ("ENGRAVE_VECTOR", 5), "raster": ("ENGRAVE_RASTER", 7)}
HAIR = 0.01  # mm


# ----------------------------------------------------------------- geometry to primitives

def _rrect_path(cx, cy, w, h, r):
    """Closed path as a list of ('L', x, y) / ('A', x, y, r) segments, counter-clockwise."""
    r = max(0.0, min(r, w / 2, h / 2))
    x0, x1, y0, y1 = cx - w / 2, cx + w / 2, cy - h / 2, cy + h / 2
    return [("M", x0 + r, y0), ("L", x1 - r, y0), ("A", x1, y0 + r, r), ("L", x1, y1 - r), ("A", x1 - r, y1, r),
            ("L", x0 + r, y1), ("A", x0, y1 - r, r), ("L", x0, y0 + r), ("A", x0 + r, y0, r)]


def _slot_path(cx, cy, length, w):
    """Stadium along y."""
    r = w / 2
    y0, y1 = cy - length / 2 + r, cy + length / 2 - r
    return [("M", cx + r, y0), ("L", cx + r, y1), ("A", cx - r, y1, r), ("L", cx - r, y0), ("A", cx + r, y0, r)]


def _poly_path(poly, k):
    """Closed path round a polygon [(x, y, r)] offset outward by k. Corners with r > 0 are rounded: an
    outside corner to r + k, an inside corner (the bezel opening's, in a split display plate) to r - k.
    Arcs are 'A' counter-clockwise and 'C' clockwise.

    Mitred joins, exact for the right-angled corners the plate pieces have."""
    pts = [(x, y) for x, y, _ in poly]
    rad = [r for _, _, r in poly]
    area = sum(pts[i - 1][0] * pts[i][1] - pts[i][0] * pts[i - 1][1] for i in range(len(pts)))
    if area < 0:
        pts, rad = pts[::-1], rad[::-1]
    n = len(pts)

    def unit(a, b):
        dx, dy = b[0] - a[0], b[1] - a[1]
        ln = math.hypot(dx, dy)
        return dx / ln, dy / ln

    segs = []
    for i in range(n):
        prev, cur, nxt = pts[i - 1], pts[i], pts[(i + 1) % n]
        e1, e2 = unit(prev, cur), unit(cur, nxt)
        n1, n2 = (e1[1], -e1[0]), (e2[1], -e2[0])
        f = k / (1 + n1[0] * n2[0] + n1[1] * n2[1])
        v = (cur[0] + f * (n1[0] + n2[0]), cur[1] + f * (n1[1] + n2[1]))
        outside = e1[0] * e2[1] - e1[1] * e2[0] > 0     # a left turn on a counter-clockwise outline
        r = rad[i] + (k if outside else -k) if rad[i] > 0 else 0.0
        if r > 0:
            segs.append(("L", v[0] - e1[0] * r, v[1] - e1[1] * r))
            segs.append(("A" if outside else "C", v[0] + e2[0] * r, v[1] + e2[1] * r, r))
        else:
            segs.append(("L", v[0], v[1]))
    return [("M", segs[-1][1], segs[-1][2])] + segs


def text_polys(txt, h, cx, cy):
    """Outlines of text as closed polylines (outer and holes), centred on (cx, cy)."""
    size = h / 0.72  # DejaVu digits are about 0.72 em tall
    sk = Text(txt, size, font_path=mdl.FONT, align=(Align.CENTER, Align.CENTER))
    polys = []
    for face in sk.faces():
        for wire in [face.outer_wire()] + list(face.inner_wires()):
            n = max(24, int(wire.length * 4))
            pts = [wire.position_at(i / n) for i in range(n)]
            polys.append([(p.X + cx, p.Y + cy) for p in pts])
    return polys


def primitives(feats, kerf):
    """Turn plate features into drawing primitives with kerf applied to cuts."""
    k = kerf / 2
    out = []
    for f in feats:
        d = f.data
        if f.layer == "cut":
            if f.kind == "rrect" and d.get("outer"):
                out.append(("path", "cut", _rrect_path(d["s"], d["t"], d["w"] + 2 * k, d["h"] + 2 * k, d["r"] + k)))
            elif f.kind == "rrect":
                out.append(("path", "cut", _rrect_path(d["s"], d["t"], d["w"] - 2 * k, d["h"] - 2 * k,
                                                       max(0.0, d["r"] - k))))
            elif f.kind == "rect":
                out.append(("path", "cut", _rrect_path(d["s"], d["t"], d["w"] - 2 * k, d["h"] - 2 * k, 0)))
            elif f.kind == "circle":
                out.append(("circle", "cut", (d["s"], d["t"], d["d"] / 2 - k)))
            elif f.kind == "slot":
                out.append(("path", "cut", _slot_path(d["s"], d["t"], d["len"] - 2 * k, d["w"] - 2 * k)))
            elif f.kind == "poly":
                out.append(("path", "cut", _poly_path(d["pts"], k if d.get("outer") else -k)))
        elif f.kind == "line":
            out.append(("line", f.layer, (d["s0"], d["t0"], d["s1"], d["t1"])))
        elif f.kind == "rrect":
            out.append(("path", f.layer, _rrect_path(d["s"], d["t"], d["w"], d["h"], d["r"])))
        elif f.kind == "text":
            out.append(("text", f.layer, text_polys(d["text"], d["h"], d["s"], d["t"])))
    return out


def _bounds(prims):
    xs, ys = [], []
    for kind, _, data in prims:
        if kind == "path":
            for seg in data:
                xs.append(seg[1]); ys.append(seg[2])
        elif kind == "circle":
            x, y, r = data
            xs += [x - r, x + r]; ys += [y - r, y + r]
        elif kind == "line":
            xs += [data[0], data[2]]; ys += [data[1], data[3]]
        elif kind == "text":
            for poly in data:
                for x, y in poly:
                    xs.append(x); ys.append(y)
    return min(xs), min(ys), max(xs), max(ys)


# ----------------------------------------------------------------- writers

def write_svg(prims, path: Path, title: str, margin=1.0):
    x0, y0, x1, y1 = _bounds(prims)
    W, H = x1 - x0 + 2 * margin, y1 - y0 + 2 * margin

    def X(x):
        return x - x0 + margin

    def Y(y):  # flip: plate t grows up the page, SVG y grows down
        return y1 - y + margin

    body = []
    for kind, layer, data in prims:
        col = COL[layer]
        stroke = f'fill="none" stroke="{col}" stroke-width="{HAIR}"'
        if kind == "circle":
            x, y, r = data
            body.append(f'<circle cx="{X(x):.4f}" cy="{Y(y):.4f}" r="{r:.4f}" {stroke}/>')
        elif kind == "line":
            a, b, c, d = data
            body.append(f'<line x1="{X(a):.4f}" y1="{Y(b):.4f}" x2="{X(c):.4f}" y2="{Y(d):.4f}" {stroke}/>')
        elif kind == "path":
            dd = []
            for seg in data:
                if seg[0] == "M":
                    dd.append(f"M {X(seg[1]):.4f} {Y(seg[2]):.4f}")
                elif seg[0] == "L":
                    dd.append(f"L {X(seg[1]):.4f} {Y(seg[2]):.4f}")
                else:  # arc: counter-clockwise in plate coordinates ('A') is sweep 0 after the flip
                    r = seg[3]
                    dd.append(f"A {r:.4f} {r:.4f} 0 0 {0 if seg[0] == 'A' else 1} {X(seg[1]):.4f} {Y(seg[2]):.4f}")
            body.append(f'<path d="{" ".join(dd)} Z" {stroke}/>')
        elif kind == "text":
            dd = []
            for poly in data:
                dd.append("M " + " L ".join(f"{X(x):.3f} {Y(y):.3f}" for x, y in poly) + " Z")
            body.append(f'<path d="{" ".join(dd)}" fill="{col}" fill-rule="evenodd" stroke="none"/>')
    svg = (f'<?xml version="1.0" encoding="UTF-8"?>\n'
           f'<svg xmlns="http://www.w3.org/2000/svg" width="{W:.3f}mm" height="{H:.3f}mm" '
           f'viewBox="0 0 {W:.3f} {H:.3f}">\n<title>{title}</title>\n' + "\n".join(body) + "\n</svg>\n")
    path.write_text(svg)
    return W, H


def write_dxf(prims, path: Path):
    doc = ezdxf.new("R2010", setup=True)
    doc.units = ezdxf.units.MM
    doc.header["$INSUNITS"] = 4
    for name, aci in DXF_LAYER.values():
        doc.layers.add(name, color=aci)
    msp = doc.modelspace()
    for kind, layer, data in prims:
        lname = DXF_LAYER[layer][0]
        attr = {"layer": lname}
        if layer == "raster":
            attr["true_color"] = 0  # black
        if kind == "circle":
            x, y, r = data
            msp.add_circle((x, y), r, dxfattribs=attr)
        elif kind == "line":
            msp.add_line((data[0], data[1]), (data[2], data[3]), dxfattribs=attr)
        elif kind == "path":
            pts = []  # (x, y, bulge to next)
            for i, seg in enumerate(data):
                if seg[0] in ("M", "L"):
                    pts.append([seg[1], seg[2], 0.0])
                else:
                    # a quarter or half arc from the previous point; bulge = tan(theta / 4)
                    px, py = pts[-1][0], pts[-1][1]
                    chord = math.dist((px, py), (seg[1], seg[2]))
                    r = seg[3]
                    theta = 2 * math.asin(min(1.0, chord / (2 * r))) if r > 0 else 0
                    if chord > 1.999 * r:
                        theta = math.pi
                    pts[-1][2] = math.tan(theta / 4) * (1 if seg[0] == "A" else -1)
                    pts.append([seg[1], seg[2], 0.0])
            # the last point repeats the first: merge its bulge
            if len(pts) > 1 and math.dist(pts[0][:2], pts[-1][:2]) < 1e-6:
                pts.pop()
            msp.add_lwpolyline([(x, y, 0, 0, b) for x, y, b in pts], format="xyseb", close=True, dxfattribs=attr)
        elif kind == "text":
            hatch = msp.add_hatch(color=7, dxfattribs=attr)
            hatch.set_pattern_fill("SOLID")
            hatch.dxf.hatch_style = 0
            for poly in data:
                msp.add_lwpolyline(poly, close=True, dxfattribs=attr)
                hatch.paths.add_polyline_path(poly, is_closed=True)
    doc.saveas(path)


def size(feats, kerf=None):
    """Extents of the cut paths (kerf applied): what has to fit on the bed."""
    kerf = g("kerf") if kerf is None else kerf
    x0, y0, x1, y1 = _bounds(primitives(feats, kerf))
    return x1 - x0, y1 - y0


def export(feats, stem: Path, title: str, kerf=None):
    kerf = g("kerf") if kerf is None else kerf
    prims = primitives(feats, kerf)
    write_svg(prims, stem.with_suffix(".svg"), title)
    write_dxf(prims, stem.with_suffix(".dxf"))
    x0, y0, x1, y1 = _bounds(prims)
    return x1 - x0, y1 - y0


def plate_files(lay):
    """{file stem: (features, title)} for every piece of both plates, lettered A, B, ... left to right."""
    out = {}
    for which, stem, label in ((1, "fader-plate", "fader plate"), (2, "display-plate", "display plate")):
        pieces = mdl.piece_features(lay, which)
        for i, (_, feats) in enumerate(pieces):
            name = stem if len(pieces) == 1 else f"{stem}-{chr(65 + i)}"
            part = "" if len(pieces) == 1 else f", piece {chr(65 + i)} of {len(pieces)} (left to right, seen from the front)"
            out[name] = (feats, f"faderunner {label}{part}, 3 mm, 1:1 mm")
    return out


# ----------------------------------------------------------------- coupons

def coupons(lay):
    """Small fit-test pieces, each from scrap. Returns {name: (features, kerf)}."""
    F = mdl.Feature
    out = {}
    # 1. one fader slot with its screw holes
    slot_len = g("fader_travel") + g("lever_along") + 2 * g("slot_extra")
    span = max(slot_len, g("fader_screw_pitch") + g("fader_screw_d")) if g("fader_screws") else slot_len
    h = span + 14
    feats = [F("rrect", "cut", dict(s=0, t=0, w=34, h=h, r=2, outer=True)),
             F("slot", "cut", dict(s=0, t=0, len=slot_len, w=g("slot_w")))]
    if g("fader_screws"):
        for k in (-1, 1):
            feats.append(F("circle", "cut", dict(s=0, t=k * g("fader_screw_pitch") / 2, d=g("fader_screw_d"))))
    feats.append(F("text", "raster", dict(s=-10, t=-20, text=f"{g('slot_w'):.1f}", h=3.0)))
    feats.append(F("text", "raster", dict(s=-10, t=20, text=f"{g('fader_screw_pitch'):.0f}", h=3.0)))
    out["coupon-fader-slot"] = (feats, None)
    # 2. one button hole
    d = g("btn_hole_d")
    feats = [F("rrect", "cut", dict(s=0, t=0, w=d + 16, h=d + 22, r=2, outer=True)),
             F("circle", "cut", dict(s=0, t=2, d=d)),
             F("text", "raster", dict(s=0, t=-(d / 2 + 5.5), text=f"{d:.1f}", h=3.0))]
    out["coupon-button-hole"] = (feats, None)
    # 3. kerf comb: no kerf compensation. Measure the outline (90.00 nominal; actual = 90 - kerf),
    #    the square hole (20.00 nominal; actual = 20 + kerf), and which slot a 3 mm offcut fits
    feats = [F("rrect", "cut", dict(s=0, t=0, w=90, h=36, r=0.01, outer=True)),
             F("rect", "cut", dict(s=-30, t=3, w=20, h=20))]
    widths = [2.7, 2.8, 2.9, 3.0, 3.1, 3.2, 3.3]
    for i, wdt in enumerate(widths):
        x = -12 + i * 8.5
        feats.append(F("slot", "cut", dict(s=x, t=8, len=16, w=wdt)))
        feats.append(F("text", "raster", dict(s=x, t=-6, text=f"{wdt:.1f}", h=2.2)))
    feats.append(F("text", "raster", dict(s=-30, t=-12, text="20.00", h=2.5)))
    out["coupon-kerf-comb"] = (feats, 0.0)
    return out
