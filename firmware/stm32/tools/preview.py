#!/usr/bin/env -S uv run --script
# /// script
# dependencies = ["pillow"]
# ///
"""Turns preview.c's pictures into PNGs.

    make preview OUT=/some/folder
    preview.py PICTURES OUT [--before OTHER_PICTURES]

Writes one enlarged PNG a screen and sheet.png with all of them: each at three
times the size, and below it at one to one, which on a 96 dpi monitor is
about the size of the panel (29 mm across). Dimmed screens are drawn grey: how
dim they are on the panel is not known. The figure beside a title is how
many of the 8192 pixels are lit. With --before, pictures written in the same
form by another renderer are put beside those with the same id in
before-after.png.
"""

import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

W, H = 128, 64
SHADE = {"full": (235, 245, 255), "dim": (120, 130, 145), "off": (0, 0, 0)}
PAPER, INK, PANEL = (38, 40, 44), (225, 225, 225), (0, 0, 0)
FONT = ImageFont.load_default(13)


def read(path):
    data, at, out = Path(path).read_bytes(), 0, []
    while at < len(data):
        end = data.index(b"\n", at)
        ident, title, light = data[at:end].decode().split("|")
        bits = data[end + 1:end + 1 + W * H // 8]
        at = end + 1 + W * H // 8
        im, lit = Image.new("RGB", (W, H), PANEL), 0
        for y in range(H):
            for x in range(W):
                if bits[y // 8 * W + x] >> y % 8 & 1:
                    im.putpixel((x, y), SHADE[light])
                    lit += 1
        out.append((ident, title, im, lit))
    return out


def framed(im, scale):
    big = im.resize((W * scale, H * scale), Image.NEAREST)
    out = Image.new("RGB", (big.width + 8, big.height + 8), PANEL)
    out.paste(big, (4, 4))
    return out


def sheet(cells, columns, path):
    """cells: [(title, [(image, scale)...])], each one's images stacked."""
    wide = max(W * s + 8 for _, ims in cells for _, s in ims) + 16
    high = max(sum(H * s + 14 for _, s in ims) for _, ims in cells) + 26
    rows = (len(cells) + columns - 1) // columns
    out = Image.new("RGB", (wide * columns, high * rows), PAPER)
    draw = ImageDraw.Draw(out)
    for i, (title, ims) in enumerate(cells):
        x, y = i % columns * wide + 8, i // columns * high + 4
        draw.text((x, y), title, fill=INK, font=FONT)
        y += 19
        for im, scale in ims:
            out.paste(framed(im, scale), (x, y))
            y += H * scale + 14
    out.save(path)


def main():
    args = sys.argv[1:]
    before = {}
    if "--before" in args:
        i = args.index("--before")
        before = {p[0]: p for p in read(args[i + 1])}
        del args[i:i + 2]
    pictures, folder = read(args[0]), Path(args[1])
    folder.mkdir(parents=True, exist_ok=True)
    for ident, _, im, _ in pictures:
        framed(im, 6).save(folder / f"{ident}.png")
    sheet([(f"{t}  ({lit})", [(im, 3), (im, 1)]) for _, t, im, lit in pictures], 4, folder / "sheet.png")
    if before:
        cells = []
        for ident, title, im, lit in pictures:
            if ident in before:
                _, _, old, old_lit = before[ident]
                cells.append((f"BEFORE  {title}  ({old_lit})", [(old, 3), (old, 1)]))
                cells.append((f"AFTER  {title}  ({lit})", [(im, 3), (im, 1)]))
        sheet(cells, 4, folder / "before-after.png")
    print(f"{len(pictures)} pictures in {folder}")


if __name__ == "__main__":
    main()
