#!/usr/bin/env -S uv run --script
# /// script
# dependencies = ["freetype-py==2.5.1"]
# ///
"""Writes firmware/stm32/src/fr_font.h: the displays' faces and symbols.

    uv run firmware/stm32/tools/gen_font.py           write the header
    uv run firmware/stm32/tools/gen_font.py --show    print every shape as text

The faces are Barlow Condensed SemiBold and Barlow Semi Condensed SemiBold,
turned into one-bit pixels at the exact sizes the displays use. Both font
files are in tools/fonts/ with their licence, the SIL Open Font License 1.1
(OFL.txt); the tables made from them are under the same licence. The Barlow
fonts reserve no font name.

The symbols (speaker, microphone, and each crossed out; a light bulb, lit and
not) were drawn for this project, as the shapes in symbols() below.

The header is never edited by hand. freetype-py carries its own FreeType, and
the version above is pinned because another one may round pixels differently.
"""

import math
import sys
from pathlib import Path

import freetype as ft

HERE = Path(__file__).resolve().parent
CONDENSED = HERE / "fonts" / "BarlowCondensed-SemiBold.ttf"
SEMI = HERE / "fonts" / "BarlowSemiCondensed-SemiBold.ttf"

MONO = ft.FT_LOAD_RENDER | ft.FT_LOAD_TARGET_MONO
AUTO = MONO | ft.FT_LOAD_FORCE_AUTOHINT

# ASCII, then the ellipsis in 0x7F's place, then U+00DF to U+00FF.
TEXT = [chr(c) for c in range(0x20, 0x7F)] + ["\u2026"] + [chr(c) for c in range(0xDF, 0x100)]
DIGITS = list("0123456789")

# name, file, hinting, pixels to the em, rows above the capitals, dark columns
# between two characters (None: as the font has it), characters
FACES = [
    ("small", SEMI, AUTO, 15, 3, 2, TEXT),
    ("large", CONDENSED, MONO, 20, 3, None, TEXT),
    ("level", SEMI, MONO, 29, 0, None, DIGITS),
    ("huge", SEMI, MONO, 46, 0, None, DIGITS),
]
SYMBOL = 22  # a symbol is this many pixels each way


def face_glyphs(path, hinting, size, above, gap, chars):
    """[(char, columns as integers with bit 0 the top row, advance)], the row count and the rows in a capital."""
    face = ft.Face(str(path))
    face.set_pixel_sizes(0, size)
    face.load_char("H", hinting)
    cap = face.glyph.bitmap.rows
    baseline = above + cap
    figure = 0  # the figures share one width, so a number does not jitter as it changes
    for c in "0123456789":
        face.load_char(c, hinting)
        figure = max(figure, face.glyph.bitmap.width + gap if gap else face.glyph.advance.x >> 6)
    out, rows = [], 0
    for char in chars:
        face.load_char(char, hinting)
        g, b = face.glyph, face.glyph.bitmap
        advance = g.advance.x >> 6
        left = max(g.bitmap_left, 0)
        if gap and b.width:
            # At this size the font's own spacing, rounded to whole pixels, is
            # loose and uneven. The letters that lean away from the next one
            # come a column closer.
            left, advance = 1, b.width + gap - (char in "rtfvwyTVWYLPF7/")
        if char.isdigit():
            left += (figure - advance) // 2
            advance = figure
        columns = [0] * (left + b.width if b.width else 0)
        for r in range(b.rows):
            y = baseline - g.bitmap_top + r
            for x in range(b.width):
                if b.buffer[r * b.pitch + x // 8] >> (7 - x % 8) & 1:
                    if y < 0:
                        sys.exit(f"{path.name} {cap}: '{char}' is {-y} rows too tall")
                    columns[left + x] |= 1 << y
                    rows = max(rows, y + 1)
        if not any(columns):
            columns = []
        out.append((char, columns, advance if char.isdigit() else max(advance, len(columns) + 1 if columns else 0)))
    return out, rows, cap


def symbols():
    """{name: columns}: pixels tested at their centres against plain shapes."""
    n = SYMBOL

    def speaker(x, y, waves=True):
        dy = abs(y - n / 2)
        if x < 5 and dy < 4:
            return True
        if 4 < x < 11 and dy < 4 + (x - 4) * 0.95:
            return True
        r = math.hypot(x - 9, y - n / 2)
        ahead = x - 9 > dy * 0.95
        return waves and ahead and (4.6 < r < 6.9 or 9.2 < r < 11.6)

    def microphone(x, y):
        dx = abs(x - n / 2)
        if dx < 4 and math.hypot(dx, max(0, 4 - y, y - 10)) < 4.1:
            return True
        if y > 8.5 and 5.9 < math.hypot(dx, max(0, y - 10)) < 8.1:
            return True
        return dx < 1 and 17 < y < 20 or dx < 5 and y > 20

    def crossed(shape):
        def f(x, y):
            across = (x - y) / math.sqrt(2)
            return abs(across) < 1.5 or abs(across) > 3.2 and shape(x, y)
        return f

    def bulb(x, y, lit=True):
        # The glass is a ball on a short neck, over a screw base of two turns
        # and a tip. Lit, it is full and has five rays. Not lit, it is an
        # outline and has none: an off light is not crossed out, which would
        # say it could not be had.
        dx = abs(x - n / 2)
        r = math.hypot(dx, y - 8.5)
        if y > 13.6:
            return dx < 3 and (14.6 < y < 16.4 or 17.4 < y < 19.2) or dx < 1.5 and 19.2 <= y < 20.6
        if lit:
            if r < 5.3 or dx < 3 and y > 11:
                return True
            for a in (180, 225, 270, 315, 360):
                ux, uy = math.cos(math.radians(a)), math.sin(math.radians(a))
                along = (x - n / 2) * ux + (y - 8.5) * uy
                across = abs((x - n / 2) * uy - (y - 8.5) * ux)
                if 7.3 < along < 10.2 and across < 0.8:
                    return True
            return False
        return 3.9 < r < 5.5 and not (dx < 1.6 and y > 8.5) or 1.6 <= dx < 3.2 and 12.2 < y

    shapes = {
        "speaker": speaker,
        "microphone": microphone,
        "speaker_off": crossed(lambda x, y: speaker(x, y, waves=False)),
        "microphone_off": crossed(microphone),
        "bulb": bulb,
        "bulb_off": lambda x, y: bulb(x, y, lit=False),
    }
    return {k: [sum(1 << y for y in range(n) if f(x + 0.5, y + 0.5)) for x in range(n)] for k, f in shapes.items()}


def split(columns, depth):
    return [c >> 8 * k & 0xFF for c in columns for k in range(depth)]


def rows_of_bytes(data):
    return ["    " + " ".join(f"0x{b:02X}," for b in data[i:i + 16]) for i in range(0, len(data), 16)]


def show(columns, rows):
    for y in range(rows):
        print("".join("#" if c >> y & 1 else "." for c in columns))
    print()


def main():
    showing = "--show" in sys.argv[1:]
    out = [
        "/* The displays' faces and symbols. Written by tools/gen_font.py: change that",
        " * and run it again, do not edit this by hand. Include it from fr_display.c",
        " * and its test only.",
        " *",
        " * The faces are Barlow Condensed SemiBold and Barlow Semi Condensed SemiBold",
        " * as pixels. Copyright 2017 The Barlow Project Authors",
        " * (https://github.com/jpt/barlow), SIL Open Font License 1.1: the licence is",
        " * tools/fonts/OFL.txt, and it covers these tables too. The symbols were drawn",
        " * for this project.",
        " *",
        " * A shape is stored by columns, left first, each in as many bytes as its rows",
        " * need; bit 0 of the first byte is the top row. */",
        "#pragma once",
        "",
        "#include <stdint.h>",
        "",
        "typedef struct {",
        "    uint16_t at;     /* its first byte in the face's columns */",
        "    uint8_t columns; /* stored, the space before the shape included */",
        "    uint8_t advance; /* from this character's left to the next one's */",
        "} fr_glyph_t;",
        "",
        "typedef struct {",
        "    const uint8_t *columns;",
        "    const fr_glyph_t *glyph;",
        "    uint8_t rows;  /* from the top of the tallest shape to the lowest tail */",
        "    uint8_t depth; /* bytes a column */",
        "    uint8_t above; /* rows over a capital's top */",
        "    uint8_t cap;   /* rows in a capital */",
        "} fr_face_t;",
        "",
        "/* Where a character is in the faces that have text: 0x20 to 0x7E, the",
        " * ellipsis, then U+00DF to U+00FF. The other two have 0 to 9. */",
        "#define FR_GLYPH_ELLIPSIS 95",
        "#define FR_GLYPH_LATIN 96 /* U+00DF */",
        f"#define FR_GLYPHS {len(TEXT)}",
        "",
    ]
    total = 0
    for name, path, hinting, size, above, gap, chars in FACES:
        glyphs, rows, cap = face_glyphs(path, hinting, size, above, gap, chars)
        depth = (rows + 7) // 8
        data, table = [], []
        for char, columns, advance in glyphs:
            table.append((len(data), len(columns), advance, char))
            data += split(columns, depth)
            if showing:
                print(f"{name} '{char}'")
                show(columns, rows)
        total += len(data) + 4 * len(table)
        out += [f"/* {path.stem}, {size} pixels to the em. */", f"static const uint8_t fr_{name}_columns[{len(data)}] = {{"]
        out += rows_of_bytes(data)
        out += ["};", f"static const fr_glyph_t fr_{name}_glyph[{len(table)}] = {{"]
        for at, count, advance, char in table:
            label = {" ": "space", "\\": "backslash", "\u2026": "ellipsis"}.get(char, char)
            label = label if label.isascii() else f"U+{ord(char):04X}"
            out.append(f"    {{{at}, {count}, {advance}}}, /* {label} */")
        out += ["};", f"static const fr_face_t fr_{name} = {{fr_{name}_columns, fr_{name}_glyph, {rows}, {depth}, {above}, {cap}}};", ""]
        print(f"{name}: {len(table)} characters, {rows} rows, capitals {cap}, {len(data)} bytes of columns")
    out += [f"#define FR_SYMBOL {SYMBOL} /* columns and rows of a symbol */"]
    for name, columns in symbols().items():
        data = split(columns, 3)
        total += len(data)
        out += [f"static const uint8_t fr_symbol_{name}[FR_SYMBOL * 3] = {{"] + rows_of_bytes(data) + ["};"]
        if showing:
            print(name)
            show(columns, SYMBOL)
    target = HERE.parent / "src" / "fr_font.h"
    target.write_text("\n".join(out) + "\n", encoding="ascii", newline="\n")
    print(f"wrote {target}: {total} bytes of tables")


if __name__ == "__main__":
    main()
