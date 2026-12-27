#!/usr/bin/env python3
"""Reads what `make sim` produced and says whether the emulated board did what
it should: the boost enable pin and the FAULT LED after each step of
sim/scenario.resc, the LINK LED around the app's connection, a motor's driver
inputs through a calibration, a button LED, the console text, what the
firmware sent to the app, and, for the loader, what it answered, what it
erased, and that it drove nothing."""
import re
import sys

renode_log, uart_log, app_log, loader_log, image_path, midi_log = sys.argv[1:7]
image = open(image_path, "rb").read()

# One row per `runMacro $pins` in the scenario, in order: boost enable, FAULT LED.
STEPS = [
    ("0.9 s: still inside the first second", False, False),
    ("1.1 s: boost enabled on a 3 A port", True, False),
    ("5 V adapter in the barrel jack, 10 ms on: boost off", False, False),
    ("5 V adapter, 0.5 s on: still off, FAULT lit", False, True),
    ("adapter out, 90 ms on: still held off", False, False),
    ("adapter out, 140 ms on: boost back", True, False),
    ("12 V supply in: enable up, the board holds the boost off", True, False),
    ("12 V supply falling through 6 V: enable down", False, False),
    ("supply out, 90 ms on: still held off", False, False),
    ("supply out, 140 ms on: boost back", True, False),
    ("port drops to 0.5 A: boost off, FAULT lit", False, True),
    ("port back at 1.5 A: boost on", True, False),
    ("b: boost off, no fault", False, False),
    ("b again: boost on", True, False),
    ("app connected: nothing about power changes", True, False),
    ("buttons and touch change nothing about power", True, False),
    ("hang, 150 ms in: watchdog has not bitten, pin as it was", True, False),
    ("hang, 350 ms in: reset, enable low", False, False),
    ("1.2 s after that: running again, boost on", True, False),
    ("tick stopped, 150 ms in: pin as it was", True, False),
    ("tick stopped, 350 ms in: reset, enable low", False, False),
    ("1.2 s after that: running again, boost on", True, False),
    ("RUN after the loader kept the chip for three hangs: the firmware runs, boost on", True, False),
    ("loader typed, 30 ms on: boost off, the reset still to come", False, False),
    ("RUN after a file was refused: the firmware that was there runs, boost on", True, False),
    ("RUN after the whole load: the firmware runs, boost on", True, False),
    ("loader chip, and the chip's loader left at once: the firmware runs, boost on", True, False),
    ("the chip's loader never left: the watchdog brought the firmware back, boost on", True, False),
]

# One row per `runMacro $off`: the boost enable, fader 1's first driver
# input, button LED 1 and the master's button LED. All four low, every time.
OFFS = [
    "in the loader after the firmware hung three times",
    "in the loader, asked for by the firmware",
    "in the loader after a power cut in the middle of a load",
    "in the loader with the whole image written",
    "in the stand-in for the chip's loader",
]

# One row per `runMacro $turns`: the LINK and FAULT LEDs four times, 0.3 s
# apart. In the loader one is lit and the other dark, and they change over.
TURNS = [
    "in the loader, asked for by the firmware",
    "in the loader after a power cut in the middle of a load",
]

PAGES = (len(image) + 2047) // 2048

# One row per `runMacro $counts`: how many times the stand-in for the chip's
# loader has started, and how many pages were erased since the last reset.
COUNTS = [
    ("a file that is not firmware: nothing erased", 0, 0),
    ("three blocks of a load: one page erased", 0, 1),
    ("the whole load: each page of the image erased once", 0, PAGES),
    ("loader chip: the chip's loader was started", 1, 0),
    ("CHIP: started again", 2, 0),
]

# One row per `runMacro $link`: three readings of the LINK LED, 0.3 s apart.
# Lit all three times is on; anything else is the 1 Hz blink.
LINKS = [
    ("before the app says HELLO: LINK blinks", False),
    ("after HELLO: LINK is on", True),
    ("6.7 s after the last PING: LINK blinks again", False),
]

# One row per `runMacro $motor`: fader 1's two driver inputs as timer compare
# values of 2000, and whether touch readings were started since the row before.
# Calibration drives at 0.35 of the rail: one input held high (2000), the
# other high for the remaining 0.65 of each period (1300).
MOTORS = [
    ("before cal 1: both inputs low", 0, 0, None),
    ("50 ms into cal 1: driven forward", 2000, 1300, None),
    ("150 ms in: still forward, and no touch reading started", 2000, 1300, False),
    ("300 ms in: no stop found that way, driven back", 1300, 2000, False),
    ("600 ms in: given up, both inputs low", 0, 0, None),
    ("800 ms in: touch readings going again", 0, 0, True),
]

# One row per `runMacro $led`: three readings of button LED 1 through its
# 8 ms dimming cycle. Fully on is lit all three times, off is dark all three.
LEDS = [
    ("app linked, Firefox not muted: dark", [False, False, False]),
    ("LED,1,2,100: lit", [True, True, True]),
    ("LED,1,2,50: lit a quarter of the time", None),
    ("LED,1,1,100: dark", [False, False, False]),
    ("the link dropped: dark", [False, False, False]),
]

TEXT = [
    "faderunner board, firmware 0.5.0. Last reset by power-up.",
    "Last reset by the WATCHDOG: the firmware stopped running.",
    "Last reset by the loader (normal after loading firmware).",
    "Last reset by the chip's own loader (normal after a load through it).",
    "Type a command and press Enter; ? lists them.",
    "calibrating: keep hands off until it reports",
    "fader 1 NOT calibrated: the reading hardly moved.",
    "fader    1 ----    0   2 ----    0   3 ----    0   4 ----    0   M ----    0",
    "Restarting into the loader: the board leaves USB and comes back as the faderunner loader.",
    "Restarting into the chip's loader: the board leaves USB and comes back as the chip's loader.",
    "This is the console. The Windows app uses the board's other serial port.",
    "Chip 0123456789ABCDEF00C0FFEE.",
    "boost off, for the first second",
    "port offers 3 A (PC5 0.840 V)  barrel 0.30 V, nothing plugged in",
    "boost ON, 12 V pad should read 12.2 to 12.8 V",
    "3.3 V analog 3.300 V   VREF pad should read 0.300 V (limit 0.30 A)",
    "wiper V  1 0.000   2 0.550   3 1.100   4 1.650   M 2.200",
    "touch    1  2101   2  2102   3  2103   4  2104   M     0",
    "buttons  1 up  2 up  3 up  4 up  M up   displays -----",
    "barrel 5.00 V, between 2.5 and 8 V",
    "FAULT: wrong supply in the barrel jack, 2.5 to 8 V;",
    "barrel 12.10 V, good",
    "boost ON but held off by the barrel supply",
    "port offers 0.5 A (PC5 0.210 V)",
    "FAULT: no power for the motors;",
    "port offers 1.5 A (PC5 0.460 V)",
    "boost switched off from here",
    "boost switched on from here",
    "buttons  1 DOWN  2 up  3 DOWN  4 up  M up",
    "touch    1  2101   2  1400   3  2103   4  2104   M     0",
    "app      port open, no HELLO yet   lines taken 0, refused 0, answers not sent 0",
    "s  app connected",
    # HELLO, PING, SLOT, METER and two of MIDI taken; the PING with a wrong checksum refused.
    "app      connected   lines taken 6, refused 1, answers not sent 0",
    "midi     to the app 13 bytes, to a program 6 bytes, lines dropped 0",
    "s  app gone",
    # Four LED lines after those, and the PING that came after the link had dropped.
    "app      port open, no HELLO yet   lines taken 11, refused 1, answers not sent 0",
]

NOT_TEXT = [
    "watchdog not set",       # Renode's watchdog took the settings and read them back
    "clock did not start",
    "converter did not start",
    "do not answer",
]

checks = failures = 0


def check(ok, what):
    global checks, failures
    checks += 1
    if not ok:
        failures += 1
        print("FAIL  " + what)


pins, links, leds, motors, offs, turns, counts = [], [], [], [], [], [], []
mark = None
left = 0  # how many more values belong to the row that mark began
for line in open(renode_log, errors="replace"):
    word = line.strip()
    if word in ("link:", "led:"):
        mark, left = word, 1
    elif word == "motor:":
        mark, left = word, 3
        motors.append([])
    elif word == "counts:":
        mark, left = word, 2
        counts.append([])
    elif word == "off:":
        mark, left = word, 4
        offs.append([])
    elif word == "turns:":
        mark, left = word, 8
        turns.append([])
    elif word in ("True", "False"):
        value = word == "True"
        if mark == "off:":
            offs[-1].append(value)
        elif mark == "turns:":
            turns[-1].append(value)
        else:
            {"link:": links, "led:": leds}.get(mark, pins).append(value)
        left -= 1
        if left <= 0:
            mark = None
    elif mark in ("motor:", "counts:") and word.startswith("0x"):
        (motors if mark == "motor:" else counts)[-1].append(int(word, 16))
        left -= 1
        if left <= 0:
            mark = None

check(len(motors) == len(MOTORS), "the scenario printed %d motor rows, expected %d" % (len(motors), len(MOTORS)))
for i, (what, in1, in2, touch_moved) in enumerate(MOTORS):
    if i < len(motors) and len(motors[i]) == 3:
        check(motors[i][:2] == [in1, in2], "%s: the inputs are %d and %d" % (what, motors[i][0], motors[i][1]))
        if touch_moved is not None:
            started = motors[i][2] - motors[i - 1][2]
            check((started > 0) == touch_moved, "%s: %d touch readings started" % (what, started))

check(len(leds) == 3 * len(LEDS), "the scenario printed %d button LED states, expected %d" % (len(leds), 3 * len(LEDS)))
for i, (what, want) in enumerate(LEDS):
    three = leds[3 * i:3 * i + 3]
    if len(three) == 3 and want is not None:
        check(three == want, "%s: read %s" % (what, ", ".join("lit" if lit else "dark" for lit in three)))

check(len(links) == 3 * len(LINKS), "the scenario printed %d LINK LED states, expected %d" % (len(links), 3 * len(LINKS)))
for i, (what, on) in enumerate(LINKS):
    three = links[3 * i:3 * i + 3]
    if len(three) == 3:
        check(all(three) == on, "%s: read %s" % (what, ", ".join("lit" if lit else "dark" for lit in three)))

check(len(pins) == 2 * len(STEPS), "the scenario printed %d pin states, expected %d" % (len(pins), 2 * len(STEPS)))
for i, (what, boost, fault) in enumerate(STEPS):
    if 2 * i + 1 < len(pins):
        check(pins[2 * i] == boost, "%s: boost enable is %s" % (what, "high" if pins[2 * i] else "low"))
        check(pins[2 * i + 1] == fault, "%s: FAULT LED is %s" % (what, "on" if pins[2 * i + 1] else "off"))

text = open(uart_log, errors="replace").read()
for want in TEXT:
    check(want in text, "console never said: " + want)
for bad in NOT_TEXT:
    check(bad not in text, "console said: " + bad)
# Started ten times: at power-up; after four watchdog resets, the fifth
# being the one the loader did not start it after; by RUN three times; and
# after each of the two trips into the chip's loader.
starts = text.count("faderunner board, firmware 0.5.0.")
check(starts == 10, "the firmware started %d times, expected 10" % starts)
for cause, times in (("power-up", 1), ("the WATCHDOG", 4), ("the loader (normal", 3), ("the chip's own loader", 2)):
    seen = text.count("Last reset by " + cause)
    check(seen == times, "the heading named %s %d times, expected %d" % (cause, seen, times))

# The loader: nothing driven, the two LEDs taking turns, what was erased.
check(len(offs) == len(OFFS), "the scenario printed %d rows of outputs in the loader, expected %d" % (len(offs), len(OFFS)))
for what, row in zip(OFFS, offs):
    check(row == [False] * 4, "%s: boost enable, driver input, two button LEDs read %s" % (what, row))
check(len(turns) == len(TURNS), "the scenario printed %d rows of loader LEDs, expected %d" % (len(turns), len(TURNS)))
for what, row in zip(TURNS, turns):
    pairs = [(row[i], row[i + 1]) for i in range(0, len(row) - 1, 2)]
    check(len(pairs) == 4 and all(link != fault for link, fault in pairs) and len(set(pairs)) == 2,
          "%s: LINK and FAULT read %s" % (what, pairs))
check(len(counts) == len(COUNTS), "the scenario printed %d rows of counts, expected %d" % (len(counts), len(COUNTS)))
for (what, started, erased), row in zip(COUNTS, counts):
    check(row == [started, erased], "%s: the chip's loader started %s times, %s pages erased" % (what, row[:1], row[1:]))

# How long the control tick took, as the emulator counts instructions. The
# chip's own figure is on the board's console.
longest = [int(n) for n in re.findall(r"control  (\d+) of each 1000 us at most", text)]
check(len(longest) > 10 and max(longest) < 1000, "the control tick took up to %s us of its 1000" % (max(longest) if longest else "?"))


def framed(body):
    """The line as docs/protocol.md frames it: CRC-16/CCITT-FALSE over the body."""
    crc = 0xFFFF
    for byte in body.encode():
        crc ^= byte << 8
        for _ in range(8):
            crc = ((crc << 1) ^ 0x1021) & 0xFFFF if crc & 0x8000 else (crc << 1) & 0xFFFF
    return "%s*%04X" % (body, crc)


# What the firmware said to the app: one answer to HELLO, one PONG for each of
# the two good PINGs (the second after the link had dropped: a PING is always
# answered), nothing for the bad one, the master's button down and up, the
# bytes a music program sent, and nothing else: no touch and no position from a fader that is not calibrated.
said = open(app_log, errors="replace").read().split("\n")
carried = [line for line in said if line.startswith("MIDI,")]
check([line for line in said if line not in carried]
      == [framed("HELLO,4,0.5.0,5"), framed("PONG"), framed("BTN,0,1"), framed("BTN,0,0"), framed("PONG"), ""],
      "the app's port carried %r" % said)
# A message may run over several lines (docs/protocol.md): the emulated port
# hands the bytes over a few at a time.
sent = "".join(line[5:-5] for line in carried)
check(all(line == framed(line[:-5]) for line in carried) and sent == "F000006610120048656C6C6FF7",
      "the app got the MIDI bytes %s" % sent)

# What the music program got: the app's two messages. What it sent before the
# app said HELLO was thrown away, and what it sent after went to the app
# above: neither came back to it.
got = open(midi_log, "rb").read()
check(got == bytes.fromhex("90687FE04055"), "the MIDI port carried %s" % got.hex())

# What the loader answered, line for line (docs/loader.md, "Protocol").
blocks = ["OK,DATA,%X" % min(at + 256, len(image)) for at in range(0, len(image), 256)]
ASKED = "INFO,1,1.0,8004000,1B800,100,ASKED,%s,0.5.0"
NOFW = "INFO,1,1.0,8004000,1B800,100,NOFW,%s,0.5.0"
HUNG = "INFO,1,1.0,8004000,1B800,100,HUNG,%s,0.5.0"
LOADER = (
    # Kept by the loader after three hangs; RUN.
    [HUNG % "OK", "OK,RUN"]
    # Asked for by the firmware; a file that is not firmware; RUN.
    + [ASKED % "OK", "OK,BEGIN", "ERR,FILE,NONE", "OK,RUN"]
    # Asked for again; three blocks; the power goes.
    + ["OK,BEGIN"] + blocks[:3]
    # After the power cut: firmware that does not check out, and is not run.
    + [NOFW % "CRC", "ERR,NOFW,CRC"]
    # The whole load, and RUN.
    + ["OK,BEGIN"] + blocks + ["OK,END", NOFW % "OK", "OK,RUN"]
    # Asked for a third time, and sent on into the chip's loader.
    + ["OK,CHIP"]
)
answered = open(loader_log, errors="replace").read().replace("\r", "").split("\n")
check(answered == [framed(body) for body in LOADER] + [""],
      "the loader's port carried %d lines, expected %d; the first that differs: %r" % (
          len(answered) - 1, len(LOADER),
          next(((got, framed(want)) for got, want in zip(answered, LOADER) if got != framed(want)), None)))

print("%d checks, %d failed" % (checks, failures))
if longest:
    print("control tick, as the emulator counts it: at most %d of each 1000 us" % max(longest))
sys.exit(1 if failures else 0)
