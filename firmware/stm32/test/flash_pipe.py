#!/usr/bin/env python3
"""Joins the Windows app's --flash to the loader's logic running on the PC,
each one's output to the other's input: `make test-flash` runs this. The
app's own client then loads the real image into the loader's own code, and
what ends up in the pretend flash is compared with the file byte for byte.

    flash_pipe.py LOADER_HOST APP_DIR IMAGE OUT [DROP]

It needs the Windows app built. Nothing here touches a board or a USB device."""
import pathlib
import subprocess
import sys


def main():
    host, app_dir, image, out = sys.argv[1:5]
    drop = sys.argv[5:6]
    windows_path = subprocess.run(["wslpath", "-w", image], capture_output=True, text=True, check=True).stdout.strip()
    loader = subprocess.Popen([host, out] + drop, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    app = subprocess.Popen(["dotnet.exe", "Faderunner.dll", "--flash", windows_path, "--stdio"],
                           cwd=app_dir, stdin=loader.stdout, stdout=loader.stdin)
    # The two ends are the children's now.
    loader.stdout.close()
    loader.stdin.close()
    app_code = app.wait(timeout=300)
    loader_code = loader.wait(timeout=30)
    if app_code != 0 or loader_code != 0:
        print("FAIL: the app exited %d and the loader %d" % (app_code, loader_code))
        return 1
    sent = pathlib.Path(image).read_bytes()
    got = pathlib.Path(out).read_bytes()
    if sent != got:
        print("FAIL: flash holds %d bytes that are not the file's %d" % (len(got), len(sent)))
        return 1
    print("PASS: the app loaded %d bytes into the loader's logic, and flash holds the file byte for byte" % len(sent))
    return 0


if __name__ == "__main__":
    sys.exit(main())
