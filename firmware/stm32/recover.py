#!/usr/bin/env python3
"""Loads the loader and the firmware together through the chip's own built-in
loader, from WSL, start to finish: `make recover` runs this. It is the way in
for a board that has no faderunner loader yet, for a new version of that
loader, and for a board whose loader does not answer. The everyday load is
`make flash`, which needs none of this (docs/firmware.md, "Flash").

    python3 recover.py --behind-a-hub build/faderunner-full.bin

The file is all of flash from its first byte: the loader, then the firmware
(tools/fr_image.py join). The settings page at the end of flash is not in it
and is left as it was.

1. Into the chip's loader. If the board is running firmware or the faderunner
   loader, it is asked to restart into the chip's loader (the Windows app's
   --chip-loader). A board that cannot be asked, or does not know how, is
   started there by hand: this says to hold BOOT and tap RESET, and waits.
2. The chip's loader is handed to WSL (usbipd) and the file is loaded
   (dfu-util), ending with the "leave" request of ST's AN3156, section 5.5.
3. The firmware has to start. By AN3156 the chip's loader then leaves USB and
   jumps to the start of flash, which is the faderunner loader; it resets the
   chip once, checks the firmware and starts it. If the chip's loader is
   still there after a few seconds it did not leave: this hands it back to
   Windows, says to tap RESET or replug USB, and waits.

Only with the board behind a USB hub, and never on the workstation's USB-C
port: the chip's loader fails on that port, and Windows crashed there on
2026-12-21 (docs/firmware.md). This cannot see which port the board is on,
and `make flash` lets the board live on the USB-C port, so it does nothing
until it is told the board has been moved: --behind-a-hub, which
`make recover HUB=1` passes.

Two rules about usbipd, from that crash:

- A device is never handed to WSL within SETTLE_S of appearing on Windows or
  of being handed back. Each hand-over resets the USB port and swaps the
  Windows driver; the crash came with a second hand-over 3 s after a first.
- A loader that is "Shared (forced)" (usbipd bind --force) always uses
  usbipd's own driver, so no Windows driver is started and stopped around a
  load. This warns when the loader is shared without it.

Every line is stamped with the seconds since the start. Exit 0 when the new
firmware is on USB."""
import argparse
import pathlib
import subprocess
import sys
import time

LOADER = "0483:df11"       # the chip's built-in loader
FIRMWARE = "1209:0001"     # src/usb.h
OUR_LOADER = "1209:0002"   # loader/usb.h
HERE = pathlib.Path(__file__).resolve().parent
APP = HERE.parent.parent / "app" / "Faderunner.App" / "bin" / "Debug" / "net10.0-windows"

# How long a device is left alone after it appears on Windows or is handed
# back, before it is handed to WSL. Windows took 11 to 13 s to start its
# driver for the chip's loader on 2026-12-21.
SETTLE_S = 20
# When this last handed a device back to Windows, so that a second run started
# straight after the first still waits.
HANDED_BACK = HERE / "build" / "handed-back"

start = time.monotonic()


def say(text):
    print("%7.1f s  %s" % (time.monotonic() - start, text), flush=True)


def run(args, timeout=60, cwd=None):
    try:
        done = subprocess.run(args, capture_output=True, text=True, timeout=timeout, cwd=cwd)
        return done.returncode, (done.stdout + done.stderr).replace("\r", "")
    except subprocess.TimeoutExpired:
        return 124, "timed out after %d s" % timeout
    except FileNotFoundError:
        return 127, "%s is not installed or not on the path" % args[0]


def usb_row(usb_id):
    """The row of `usbipd list` for a device that is connected now, or None."""
    code, out = run(["usbipd.exe", "list"])
    connected = out.split("Persisted:")[0]
    for line in connected.splitlines():
        if usb_id in line:
            return line.strip()
    return None


def wait_for(usb_id, seconds):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        row = usb_row(usb_id)
        if row:
            return row
        time.sleep(0.5)
    return None


def wait_gone(usb_id, seconds):
    """True once the device is no longer on USB."""
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if not usb_row(usb_id):
            return True
        time.sleep(0.5)
    return False


def settle(appeared):
    """Waits until the device has been left alone for SETTLE_S."""
    since = time.time() - appeared
    try:
        since = min(since, time.time() - float(HANDED_BACK.read_text()))
    except (OSError, ValueError):
        pass
    if since < SETTLE_S:
        say("leaving the chip's loader alone for %.0f s before handing it to WSL" % (SETTLE_S - since))
        time.sleep(SETTLE_S - since)


def hand_back(busid):
    run(["usbipd.exe", "detach", "--busid", busid])
    try:
        HANDED_BACK.parent.mkdir(exist_ok=True)
        HANDED_BACK.write_text("%f" % time.time())
    except OSError:
        pass


def ask_for_loader():
    """True if the firmware, or the faderunner loader, took the command and left USB."""
    dll = APP / "Faderunner.dll"
    if not dll.exists():
        say("the Windows app is not built, so the board cannot be asked (dotnet.exe build, in app/)")
        return False
    code, out = run(["dotnet.exe", "Faderunner.dll", "--chip-loader"], timeout=40, cwd=APP)
    for line in out.strip().splitlines():
        say("app: " + line.strip())
    return code == 0


def load(image):
    """Runs dfu-util, passing on what it says. Returns its exit code."""
    dfu = subprocess.Popen(
        ["dfu-util", "-d", LOADER, "-a", "0", "-s", "0x08000000:leave", "-D", str(image)],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    piece = b""
    last_bar = 0.0
    while True:
        byte = dfu.stdout.read(1)
        if not byte:
            break
        if byte not in (b"\r", b"\n"):
            piece += byte
            continue
        text = piece.decode(errors="replace").strip()
        piece = b""
        if not text or "Copyright" in text or "ABSOLUTELY NO WARRANTY" in text or "report bugs" in text:
            continue
        # The progress bar redraws many times a second; a line of it every 10 s is enough.
        if "%" in text and "[" in text:
            if time.monotonic() - last_bar < 10 and "100%" not in text:
                continue
            last_bar = time.monotonic()
        say("dfu-util: " + text)
    return dfu.wait()


def main():
    parser = argparse.ArgumentParser(
        description="Load the loader and the firmware together through the chip's own loader.")
    parser.add_argument("image", type=pathlib.Path, help="build/faderunner-full.bin")
    parser.add_argument("--behind-a-hub", action="store_true",
                        help="the board is on a USB port behind a hub, not on the workstation's USB-C port")
    parser.add_argument("--wait", type=int, default=120, metavar="SECONDS",
                        help="how long to wait for a button press when one is needed (default 120)")
    args = parser.parse_args()
    if not args.image.is_file():
        say("no such image: %s" % args.image)
        return 2
    if not args.behind_a_hub:
        say("not started. This hands the chip's own loader to WSL, which must not be done with the board on")
        say("the workstation's USB-C port: Windows crashed there on 2026-12-21 (docs/firmware.md).")
        say("Move the board to a USB-A port, which is behind the motherboard's hub, and run: make recover HUB=1")
        return 8

    # 1. Into the chip's loader.
    asked = False
    row = usb_row(LOADER)
    appeared = time.time()
    if row:
        say("the board is in the chip's loader already")
    else:
        if usb_row(FIRMWARE) or usb_row(OUR_LOADER):
            asked = ask_for_loader()
        else:
            say("no board on USB")
        # Looked for even when the asking seemed to fail: the list is what counts.
        row = wait_for(LOADER, 15 if asked else 4)
        if asked and not row:
            say("the board left USB and the chip's loader did not appear")
        if not row:
            say(">>> hold BOOT, tap RESET, release BOOT. Waiting up to %d s." % args.wait)
            row = wait_for(LOADER, args.wait)
        if not row:
            say("the chip's loader is not on USB. Nothing was loaded.")
            return 3
        appeared = time.time()
    say("Windows shows: " + row)
    busid = row.split()[0]

    # 2. Hand it to WSL and load.
    if "Not shared" in row:
        say("Windows has not been told to share the chip's loader with WSL. Once, in PowerShell as Administrator:")
        say("    usbipd bind --force --hardware-id " + LOADER)
        return 4
    if "Attached" not in row:
        if "forced" not in row:
            say("the chip's loader is shared without --force: Windows starts its own driver for it at every hand-over")
            settle(appeared)
        code, out = run(["usbipd.exe", "attach", "--wsl", "--busid", busid])
        if code != 0:
            say("usbipd attach failed: " + " | ".join(line.strip() for line in out.splitlines() if line.strip()))
            return 4
    for _ in range(40):
        code, out = run(["lsusb", "-d", LOADER])
        if code == 0:
            break
        time.sleep(0.5)
    else:
        say("WSL never saw the chip's loader")
        hand_back(busid)
        return 5

    loading = time.monotonic()
    say("loading %s, %d bytes" % (args.image, args.image.stat().st_size))
    code = load(args.image)
    say("dfu-util exit %d after %.0f s" % (code, time.monotonic() - loading))
    if code != 0:
        hand_back(busid)
        say("the load failed. The board is still in the chip's loader: run this again in a minute.")
        return 6

    # 3. Out of the chip's loader. Told to leave, it disconnects and jumps to the
    # firmware (AN3156, 5.5); nothing is handed back while it may be doing so.
    loaded = time.monotonic()
    if wait_gone(LOADER, 10):
        row = wait_for(FIRMWARE, 15)
    else:
        say("the chip's loader did not leave")
        hand_back(busid)
        say(">>> tap RESET, or unplug USB and plug it in again. Waiting up to %d s." % args.wait)
        row = wait_for(FIRMWARE, args.wait)
    if not row:
        say("the image is loaded and the firmware is not on USB")
        return 7
    say("firmware on USB %.1f s after the load: %s" % (time.monotonic() - loaded, row))
    return 0


if __name__ == "__main__":
    sys.exit(main())
