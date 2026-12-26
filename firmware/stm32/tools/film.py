#!/usr/bin/env -S uv run --script
# /// script
# dependencies = ["pillow"]
# ///
"""The no-app scene as a film, drawn by the firmware's own renderer (preview.c).

    film.py build/host/preview OUT.gif [STEPS] [empty] [--one]

With the word empty, the scene of an empty channel. The five displays in a
row, or with --one the third alone and larger. 80 ms a step, as on the board.
"""
import subprocess
import sys

from PIL import Image

one = "--one" in sys.argv
args = [a for a in sys.argv[1:] if a != "--one"]
steps = args[2] if len(args) > 2 else "128"
data = subprocess.run([args[0], steps, *args[3:4]], capture_output=True, check=True).stdout
size, head = 1024, len(b"film||dim\n")
pictures = []
for at in range(0, len(data), head + size):
    bits = data[at + head:at + head + size]
    im = Image.new("P", (128, 64))
    im.putdata([bits[y // 8 * 128 + x] >> y % 8 & 1 for y in range(64) for x in range(128)])
    pictures.append(im)
frames = []
for n in range(0, len(pictures), 5):
    if one:
        row = pictures[n + 2].resize((768, 384), Image.NEAREST)
    else:
        row = Image.new("P", (5 * 270 - 14, 128), 2)
        for i in range(5):
            row.paste(pictures[n + i].resize((256, 128), Image.NEAREST), (270 * i, 0))
    row.putpalette([0, 0, 0, 215, 235, 255, 45, 47, 52] + [0] * 759)
    frames.append(row)
frames[0].save(args[1], save_all=True, append_images=frames[1:], duration=80, loop=0, optimize=False)
print(len(frames), "steps in", args[1])
