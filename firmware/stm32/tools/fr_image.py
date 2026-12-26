#!/usr/bin/env python3
"""Finishes a firmware image and puts images together: the Makefile runs this.
The layout is src/fr_image.h's, and the addresses are read from
src/fr_layout.h, so they are written in one place.

    fr_image.py seal build/faderunner-raw.bin build/faderunner.bin
        Writes the image's length into its header and puts the CRC-32 of
        everything before it on the end. The result is what the loader takes
        (make flash) and what it checks at every start.

    fr_image.py join build/loader/loader.bin build/faderunner.bin build/faderunner-full.bin
        The loader, padded to its 16 KB, then the firmware: all of flash from
        its first byte, for the chip's own loader (make recover).

    fr_image.py check build/faderunner.bin
        Says what an image is, and exits 1 if it would be refused."""
import pathlib
import re
import struct
import sys
import zlib

HERE = pathlib.Path(__file__).resolve().parent

MAGIC = 0x57465246       # "FRFW"
BOARD_ID = 0x00720001    # FR_IMAGE_BOARD_ID
HEADER_AT = 0xC0
HEADER_BYTES = 32


def layout():
    """The numbers in src/fr_layout.h."""
    text = (HERE.parent / "src" / "fr_layout.h").read_text()
    found = dict(re.findall(r"^#define (FR_\w+) (0x[0-9A-Fa-f]+)\s*$", text, re.M))
    return {name: int(value, 16) for name, value in found.items()}


L = layout()


def fields(image):
    magic, board, base, length = struct.unpack_from("<4I", image, HEADER_AT)
    version = image[HEADER_AT + 16:HEADER_AT + 32].split(b"\0")[0].decode("ascii", "replace")
    return magic, board, base, length, version


def problem(image):
    """Why the loader would refuse this image, or None."""
    if len(image) < HEADER_AT + HEADER_BYTES + 8:
        return "too short to be a firmware image"
    magic, board, base, length, _ = fields(image)
    if magic != MAGIC:
        return "no faderunner header at offset 0x%X" % HEADER_AT
    if board != BOARD_ID:
        return "built for board %08X, not %08X" % (board, BOARD_ID)
    if base != L["FR_APP_BASE"]:
        return "built to run at 0x%08X, not 0x%08X" % (base, L["FR_APP_BASE"])
    if length != len(image):
        return "its header says %d bytes and it is %d" % (length, len(image))
    if length % 4 or length > L["FR_APP_SPACE"]:
        return "%d bytes do not fit the %d there is room for" % (length, L["FR_APP_SPACE"])
    stack, entry = struct.unpack_from("<2I", image, 0)
    ram = L["FR_RAM_BASE"]
    if not (ram < stack <= L["FR_KEPT_AT"]) or stack % 4:
        return "its stack would start at 0x%08X, outside RAM" % stack
    if not entry & 1 or not (base + HEADER_AT + HEADER_BYTES <= entry < base + length - 4):
        return "it would start at 0x%08X, outside itself" % entry
    if zlib.crc32(image[:-4]) != struct.unpack_from("<I", image, length - 4)[0]:
        return "its checksum does not match"
    return None


def seal(raw_path, out_path):
    image = bytearray(pathlib.Path(raw_path).read_bytes())
    image += b"\xFF" * (-len(image) % 4)
    if len(image) < HEADER_AT + HEADER_BYTES + 4:
        sys.exit("%s is too short to be the firmware" % raw_path)
    magic, _, _, length, _ = fields(image)
    if magic != MAGIC:
        sys.exit("%s has no header at offset 0x%X: is fr_header.c linked in?" % (raw_path, HEADER_AT))
    if length != 0:
        sys.exit("%s already has a length in its header" % raw_path)
    struct.pack_into("<I", image, HEADER_AT + 12, len(image) + 4)
    image += struct.pack("<I", zlib.crc32(image))
    wrong = problem(image)
    if wrong:
        sys.exit("%s: %s" % (raw_path, wrong))
    pathlib.Path(out_path).write_bytes(image)
    print("%s: firmware %s, %d bytes of %d, CRC-32 %08X" % (
        out_path, fields(image)[4], len(image), L["FR_APP_SPACE"], zlib.crc32(image[:-4])))


def join(loader_path, firmware_path, out_path):
    loader = pathlib.Path(loader_path).read_bytes()
    firmware = pathlib.Path(firmware_path).read_bytes()
    room = L["FR_LOADER_BYTES"]
    if len(loader) > room:
        sys.exit("%s is %d bytes and the loader has %d" % (loader_path, len(loader), room))
    wrong = problem(firmware)
    if wrong:
        sys.exit("%s: %s" % (firmware_path, wrong))
    pathlib.Path(out_path).write_bytes(loader + b"\xFF" * (room - len(loader)) + firmware)
    print("%s: loader %d bytes of %d, then firmware %s, %d bytes" % (
        out_path, len(loader), room, fields(firmware)[4], len(firmware)))


def check(path):
    image = pathlib.Path(path).read_bytes()
    wrong = problem(image)
    if wrong:
        print("%s: %s" % (path, wrong))
        sys.exit(1)
    print("%s: firmware %s, %d bytes, CRC-32 %08X" % (path, fields(image)[4], len(image), zlib.crc32(image[:-4])))


def main():
    commands = {"seal": (seal, 2), "join": (join, 3), "check": (check, 1)}
    if len(sys.argv) < 2 or sys.argv[1] not in commands or len(sys.argv) - 2 != commands[sys.argv[1]][1]:
        sys.exit(__doc__)
    commands[sys.argv[1]][0](*sys.argv[2:])


if __name__ == "__main__":
    main()
