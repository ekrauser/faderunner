#!/usr/bin/env python3
"""Writes the lines a PC sends the loader to load one image, as steps of the
emulator's scenario (make sim): the Makefile runs this, and sim/scenario.resc
includes what it writes.

    make_load.py image.bin whole.resc cut.resc

whole.resc is BEGIN, every block, END. cut.resc is BEGIN and the first three
blocks: a load that stops there. Nothing is lost or repeated on the
emulator's serial line, so these are a script and not a client: the checking
of each answer is sim/check.py's, afterwards.

Each block is given 40 ms of the emulator's time. 5 ms was not enough
(2026-12-21): the lines queued up at the emulated serial port, and the reset
that follows the third block found the loader still reading the second."""
import pathlib
import sys

BLOCK = 256


def steps(image, blocks):
    out = ['loader_says "BEGIN,%X"' % len(image), 'emulation RunFor "0.01"']
    for at in range(0, len(image), BLOCK)[:blocks]:
        out.append('loader_says "DATA,%X,%s"' % (at, image[at:at + BLOCK].hex().upper()))
        out.append('emulation RunFor "0.04"')
    return out


def main():
    image = pathlib.Path(sys.argv[1]).read_bytes()
    whole = steps(image, None) + ['loader_says "END"', 'emulation RunFor "0.1"']
    pathlib.Path(sys.argv[2]).write_text("\n".join(whole) + "\n")
    pathlib.Path(sys.argv[3]).write_text("\n".join(steps(image, 3)) + "\n")


if __name__ == "__main__":
    main()
