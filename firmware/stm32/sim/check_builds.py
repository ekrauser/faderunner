#!/usr/bin/env python3
"""Reads what sim/board_builds.resc printed and says whether the two images
built for the board did what they should in the emulator: the loader's jump
into the firmware, and the loader staying with everything off when there is
no firmware."""
import sys

log = open(sys.argv[1], errors="replace").read()
checks = failures = 0


def check(ok, what):
    global checks, failures
    checks += 1
    if not ok:
        failures += 1
        print("FAIL  " + what)


def after(mark):
    """The values printed after a mark, up to the next mark."""
    lines = log.split(mark, 1)[1].split("\n") if mark in log else []
    values = []
    for line in lines[1:]:
        word = line.strip()
        if word.endswith(":"):
            break
        if word in ("True", "False"):
            values.append(word == "True")
        elif word.startswith("0x"):
            values.append(int(word, 16))
    return values


check("REACHED the first instruction of the firmware" in log, "the loader jumped to the firmware's first instruction")
check("REACHED main in the firmware" in log, "the firmware got as far as main")
check(log.count("REACHED the first instruction") == 1, "the firmware was started once, and not after flash was emptied")

table = after("table:")
check(len(table) == 3, "the scenario printed %d values about the interrupt table, expected 3" % len(table))
if len(table) == 3:
    check(table[0] == 0x20000000, "the firmware has its interrupt table read from RAM: 0x%X" % table[0])
    check(table[1] == table[2] and table[1] & 1, "the table in RAM is the firmware's own: 0x%X against 0x%X" % (table[1], table[2]))

stay = after("stay:")
check(len(stay) == 10, "the scenario printed %d values with the loader staying, expected 10" % len(stay))
if len(stay) == 10:
    pc, off, leds_a, leds_b, boost_later = stay[0], stay[1:5], stay[5:7], stay[7:9], stay[9]
    check(0x08000000 <= pc < 0x08004000, "with no firmware the processor is in the loader: 0x%X" % pc)
    check(off == [False] * 4 and boost_later is False,
          "the boost enable, a driver input and two button LEDs are low in the loader: %s, %s" % (off, boost_later))
    check(leds_a[0] != leds_a[1] and leds_b[0] != leds_b[1] and leds_a != leds_b,
          "LINK and FAULT take turns: %s, then %s" % (leds_a, leds_b))

print("%d checks, %d failed" % (checks, failures))
sys.exit(1 if failures else 0)
