# faderunner

Motorized-fader volume mixer for the Windows workstation: five Behringer MF100T
faders, a controller board with an STM32F072 (`docs/pcb.md`), and a tray app
that assigns running audio programs to faders. Read `README.md` first.

## Working rules

- This repo is public. No household details, real addresses, entity names,
  personal paths or quoted speech in code, docs, commits or pull requests.
- Nothing about the physical parts is known until it is measured. A number
  that came from a web page, a forum post or someone else's schematic is
  marked *unverified* in the docs. Replace the mark with the measurement and
  its date; do not just delete it.
- The controller is the STM32F072 on the custom board (`docs/pcb.md`). There
  is no other target: do not write, build, test or document for one.
- The controller's pins and every signal header are 3.3 V. The 12 V rail goes
  to the motor drivers and the button LED + pins and nowhere else. The
  headers are not keyed, and one plug bridging a 12 V header and a signal
  header can destroy the controller: say so whenever cables are being made or
  plugged in.
- The device is powered from USB-C; the barrel jack is an optional fallback.
  The jack takes a regulated 12 V supply, centre positive, measured
  unloaded before it is first plugged in. A regulated 9 V supply with the
  same plug is safe in the board. A 5 V adapter with that
  plug is not harmless: it can leave the board's USB switch half on unless
  the firmware holds the boost off (`docs/pcb.md`, "Automatic switch to the
  barrel jack").
- Firmware that drives the board keeps every row of `docs/pcb.md`, "Firmware
  rules the hardware relies on". Only the firmware holds the motors to 9 V on
  the 12 V rail, and holding the boost off while the barrel reads 2.5 to 8 V
  is the one rule whose failure can damage the board.
- The board is settled on these points (owner, 2026-12-14); do not re-open
  them: no bench test gates an order of it, so every value in `docs/pcb.md`
  comes from a datasheet with its worst case or is marked as an estimate;
  faders, buttons and displays connect to it by cable and are not
  on it; the connectors are plain 2.54 mm pin headers, nothing keyed; it is
  a two-layer board unless a named layout problem shows it cannot be.
- The PC owns assignment and volume; the device owns touch
  (`docs/design.md`, "Who owns what"). Do not add assignment state to the
  firmware, and do not report position from a fader that is not touched: that
  is what keeps the two directions from chasing each other.
- tttapa's Control-Surface-Motor-Fader and OpenFader are GPL-3.0. Code or
  footprints copied from either would make this repo GPL-3.0; it is MIT. Copy
  nothing from them.
- A section of `docs/bench.md` is done when its tests pass and the measured
  numbers are written into the docs, not when the code runs.
- Firmware is loaded with `make -C firmware/stm32 flash`, through the
  loader at the start of flash, on any USB port (`docs/loader.md`). The
  first board has had the loader since 2026-12-22 and loads on the USB-C
  port in under 5 s; the second board has not had it. A board gets the
  loader once, and gets a new one or
  is recovered, with `make -C firmware/stm32 recover HUB=1`, which goes
  through the chip's own loader and usbipd: only with the board moved to a
  port behind a USB hub. Never hand the chip's loader (`0483:df11`) to WSL
  with usbipd while the board is on the workstation's USB-C port: Windows
  crashed there on 2026-12-21. Never follow a `usbipd detach` with an
  `attach` within 20 s (`docs/firmware.md`, "The first load, and recovery").
- The loader never writes its own 16 KB or the settings page, keeps the
  boost, the motor drivers and the button LEDs off for as long as it runs,
  and starts no firmware whose checksum fails. Keep those three whatever
  else changes in `firmware/stm32/loader`. The loader's lines are spoken by
  `fr_loader.c` and by the app's `LoaderClient`: change both together, and
  run `make -C firmware/stm32 test-flash`, which loads an image through the
  two joined on the PC.

## Building and running the app

The repo lives in WSL; the app is built and run by the Windows .NET 10 SDK
through WSL interop. From `app/`:

```sh
dotnet.exe test                                         # unit tests
dotnet.exe build
cd Faderunner.App/bin/Debug/net10.0-windows
dotnet.exe Faderunner.dll --probe 10                    # read-only: prints what Windows reports, meters and media sessions included
dotnet.exe Faderunner.dll --selfcheck                   # nudges the master volume 1 % for 0.3 s and restores it
dotnet.exe Faderunner.dll --demo                        # the control window on made-up audio, made-up lights and a made-up board, with its own config
dotnet.exe Faderunner.dll --demo --shots FOLDER         # saves a picture of every page and stops; also --light, --dark, --silent, --hidden
dotnet.exe Faderunner.dll --test-window                 # tray app with on-screen test faders: no board, but the real audio and config file
dotnet.exe Faderunner.dll --demo-lights                 # tray app on the board and the real audio, with made-up lights and a config of its own
dotnet.exe Faderunner.dll --device 10                   # says HELLO and PING to the board for 10 s; changes nothing in Windows
dotnet.exe Faderunner.dll --console                     # the board's bench console; Ctrl+C leaves
dotnet.exe Faderunner.dll --flash <file>                # loads firmware through the loader; make flash runs it
dotnet.exe Faderunner.dll --image <file>                # says what a firmware file is; touches no board
dotnet.exe Faderunner.dll --carried                     # says what firmware this build carries for "Update the board"; touches no board
dotnet.exe Faderunner.dll --chip-loader                 # restarts the board into the chip's own loader; make recover uses it
dotnet.exe Faderunner.dll                               # the tray app, connected to the board
```

- `dotnet.exe test` runs two projects. `Faderunner.App.Tests` starts MQTTnet's
  own broker on a free port of the PC's loopback address for each test of the
  connection to Home Assistant's broker. It needs no network and nothing
  installed, and it never connects to the house's broker.
- Run it as `dotnet.exe Faderunner.dll`, not `Faderunner.exe`: the exe is a
  windowed program and prints nothing to a terminal.
- An argument the app does not know is refused: `FAIL: "--x" is not an
  argument this program takes`, exit code 2, nothing started. For an argument
  in the list above that means the build is older than the source: run
  `dotnet.exe build`. A build older than this check (added 2026-12-22) does
  not refuse: it starts the tray app on the board instead. A new argument
  goes in `Arguments` in `Program.cs`, or it is refused too.
- A build and a publish put `firmware/stm32/build/faderunner.bin` into the app,
  for "Update the board" on the control window's App page, and say in their
  output whether they did. With no image there, or one older than
  `fr_protocol.h` or `fr_version.h`, the app carries none: run
  `make -C firmware/stm32` first (`docs/loader.md`, "The firmware in the app").
  The build reads the protocol the image speaks from `FR_PROTOCOL_VERSION` in
  `fr_protocol.h`: keep that line a plain `#define` with a number.
- `app/NuGet.Config` must keep that exact capitalisation. The Windows tools
  look for that spelling, and the WSL share is case-sensitive; in lower case
  it is silently ignored and restore fails with "Unable to find package".
- The tray app keeps running after the WSL command that started it ends. Stop
  it from its tray menu, or by process ID with `taskkill.exe /F /PID <id>`.
  Without `/F` it reports success and the app keeps running (seen
  2026-12-21).
- `--demo` is the way to look at the UI: it touches neither the live audio, the
  board nor the owner's settings, and it can run beside the real app. A plain
  start connects to the board. `--test-window` leaves the board alone but changes
  real volumes and the real config file. `--demo-lights` connects to the board
  and changes real volumes, like a plain start; it cannot run beside the tray
  app.
- The control window's "Calibrate and tune" page holds the board's console port
  while it is showing, so `--console`, `--flash`, `--chip-loader`, `make flash`
  and `make recover` cannot use it. "Update the board" on its App page is a
  real load onto the real board in a plain start and in `--demo-lights`: in
  `--demo` it loads a pretend board.
- A merge to `main` that changes `app/` or `firmware/` publishes a release, and
  the owner's installed app offers it (`docs/releases.md`). The title of the pull
  request is what the owner reads as the change. `--finish-update` is the app's
  own argument: do not run it by hand.
- `--selfcheck` changes the owner's live volume briefly. Say so before
  running it.

## Docs map

- `README.md` — read first: what the project is, what it does today, how to
  build and run it.
- `docs/index.md` — read when looking for which doc covers something.
- `docs/design.md` — read before changing hardware, firmware or app behaviour:
  requirements, who owns what, the fader's pinout and motor, the Windows app's
  rules, control window, modes and settings file, and the open items: what is
  left to do across the whole project.
- `docs/home-assistant.md` — read before working on lights on faders: the
  messages between the app and Home Assistant, the two automations, the broker
  login and its certificate, what a fader does with a light, the order of work
  with what is built of it, and what the owner has to decide.
- `docs/protocol.md` — read before changing anything the app and the device say
  to each other. The app's codec and the firmware must change together.
- `docs/midi.md` — read before working on the MIDI modes, the board's MIDI port or
  OBS inputs on faders, and to set a music program up. Why the board is a USB MIDI
  port and what that takes, what DAWs, amp sims and mixer panels speak, the two
  modes and where their code is, OBS through its websocket (a plan, not built),
  what is left to try and measure, and what the owner has to decide.
- `docs/firmware.md` — read before building, testing, flashing or tuning the
  firmware, setting up usbipd, or using the console: what it does and the rules
  that keep it working, toolchain, tests and what they leave untested, loading,
  the first load and recovery behind a hub and why, every console command and
  setting, what was measured on the board, known problems.
- `docs/loader.md` — read before changing the loader, where anything is in flash,
  the firmware image's header, how a load is sent, how the app's build carries
  the firmware, or the App page's "Update the board": when the loader stays, the
  memory layout, the image format, its protocol, the PC's side in a terminal and
  in the control window, its tests, what has and has not been seen on the board.
- `docs/releases.md` — read before changing `.github/workflows/release.yml`, the
  app's version, or how it updates itself, and to install it: how a merge
  becomes a release, the token, the file swap and the way back.
- `docs/pcb.md` — read before changing or ordering the controller board, making
  its cables, plugging anything into it, or writing firmware for it: power, pin
  table, connector pinouts and what each wrong plugging does, the firmware rules
  the hardware relies on, parts lists. It is the electrical design; where
  design.md disagrees with it, this wins.
- `docs/bom.md` — read before ordering anything: what one unit takes, and the
  fallback parts.
- `docs/bench.md` — read before powering a new part or board, and when testing:
  arrival checks, the app against the mock device, the board's first power-up
  and every test after it, with pass criteria, what the first board has shown
  for each, and a table of what is still open.
- `docs/enclosure.md` — read before printing, cutting or changing the case or
  its plates, or when a fader, button or display is measured: what is printed,
  how the parts fit, print and laser settings, assembly, and what is left to
  measure and change. The source is `enclosure/` (`uv run python build.py`);
  every dimension lives in `enclosure/params.py`, and computed sizes and gaps
  are in `enclosure/out/report.md`, which the build writes.
- `enclosure/README.md`, `enclosure/fusion/README.md` — read before running the
  enclosure build, or resuming the bent-aluminium front panel.
- `art/logo_gen.py` — read its header before changing the logo, the app's icons,
  the brand colours or the displays' pictures. It writes `art/*.svg`,
  `BrandArt.cs`, the `.ico` files and `fr_art.h`: change the generator or
  `art/oled_*.txt`, not those.
- `hardware/gen/README.md` — read before regenerating the schematic, the layout
  or the JLCPCB files.
