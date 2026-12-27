---
title: faderunner firmware
type: runbook
status: draft
---

# faderunner firmware

What the firmware does, and how to build, test, load and tune it. It runs on
the STM32F072 of the controller board ([pcb.md](pcb.md)) and speaks
[protocol.md](protocol.md) to the Windows app. The version it reports is
`0.5.0`.

| To | Run, from anywhere in WSL |
|---|---|
| Test the logic on the PC | `make -C ~/projects/faderunner/firmware/test/host` and `make -C ~/projects/faderunner/firmware/stm32 test` |
| Run the image in an emulator | `make -C ~/projects/faderunner/firmware/stm32 sim` |
| Build | `make -C ~/projects/faderunner/firmware/stm32` |
| Load it into the board, on any USB port ([Flash](#flash)) | `make -C ~/projects/faderunner/firmware/stm32 flash` |
| Talk to the board | `dotnet.exe Faderunner.dll --console` ([Console](#console)) |

## What it does

Two things run. The control tick, an interrupt once a millisecond, reads the
analog inputs, applies the board's power rules and moves the faders; what it
decides is on the pins before it returns. The main loop does everything that
may take its time: the app's link, touch, buttons and their LEDs, the
displays, the console, and writing the settings to flash.

- **Power.** Reads what the USB port offers and the barrel jack's voltage 1,000
  times a second, and drives the boost enable by pcb.md's "[Firmware rules the
  hardware relies on](pcb.md#firmware-rules-the-hardware-relies-on)". It sets
  the motor current limit to the `ilim` setting (0.30 A by default) or to what
  the supply allows, whichever is lower: 0.40 A on a 1.5 A port, 0.50 A on a 3 A
  port.
- **Calibration first.** A fader is not driven until it has been calibrated:
  `cal 1` on the console runs it to both stops, finds which way its motor
  and its pot run and how far the wiper reading goes, and keeps that in
  flash. Until then it is not moved, and the app hears nothing of it: no
  touch and no position. A touch on a fader whose levels mean nothing would
  be taken by the app as that program's volume going to 0.
- **Moving a fader.** One driver input is held high and the other is pulsed at
  24 kHz, so the driver goes between driving and braking. The drive is capped at
  9 V ÷ rail, and the loop itself asks for half the rail at most (`maxduty`): at
  the 9 V cap a fader crosses its travel in 0.08 s and hits the stop. On USB one
  fader moves at a time. A motor that is pushing and has not moved for 150 ms is
  cut; it tries twice more, a second apart, then waits for a new level or a
  touch. FAULT is lit while a fader is cut.
- **Touch.** The five levers are read in turn, and only when all ten driver
  inputs have been low for 5 ms. A reading that a motor starts during is
  thrown away. So a touch is not felt while any motor is moving: a hand
  that stops a moving fader is found by the cut above, and one that rides
  along with it is found when the move ends.
- **A click, from the console only.** A fader with a finger on it is not
  driven. The one exception is `click`, an experiment: a pulse of some
  milliseconds as the lever crosses a level under a finger, held to a bound
  that no setting changes ("[Trying a click](#trying-a-click)"). No fader
  clicks until the console says so, and none after a reset.
- **To the app:** `TOUCH`, `POS` while a fader is touched (in steps of 0.3 %
  of travel, so that a wiper's last digit does not chatter), and `BTN` for a
  button that has been down or up for 15 ms.
- **From the app:** a level sends the fader there; a fader with nothing on it
  parks at 0; the button LEDs and the displays show what
  [protocol.md](protocol.md) says. An LED is switched 125 times a second in
  64 steps, and its on-time is the brightness squared, so that 50 % looks
  half as bright.
- **What a channel holds** comes with its `SLOT`: a program, the output, the
  microphone, a light, a music program's track or a MIDI controller. It picks the display's symbol (none, a speaker, a
  microphone, a bulb). A light says "Off" where the others say "Muted", has
  no meter, and its button is lit while it is on. A track has its value where the
  others have a percentage. A controller says "On" for its button, and has no meter.
- **Displays.** Each is asked once a second whether it is there. One that
  appears is started, sent its whole picture, and only then lit. After that
  only the pages that changed are sent, 30 pictures a second at most, to all
  five at once on their shared clock. The picture is the right way up for a
  module with its pins towards the faders, which is how the bezel holds all
  five ([enclosure.md](enclosure.md#display-plate-and-bezel)): the start-up
  commands in `src/fr_display.c` say which way, `0xA0` with `0xC0`, and
  `0xA1` with `0xC8` is the other way up. What they show when is in
  [design.md](design.md#firmware); the layout of each screen, row by row, is at
  the top of `src/fr_display.h`.
- **Two serial ports on USB.** The first is the Windows app's, the second is
  the console ("[Console](#console)").
- **A MIDI port on USB,** the same device's third function. What a program sends
  there goes to the app as `MIDI` lines, and the app's `MIDI` lines go to the
  program. The firmware reads none of it ([midi.md](midi.md)).
    - With no app connected, what a program sends is thrown away.
    - To the app, two lines a pass of the main loop at most, and only while the
      app's port has room for four lines, so that a touch is never dropped for it.
    - To the program, a line goes whole. 126 bytes wait for the port; a line that
      has no room is dropped and counted.
- **Settings.** Every gain and time is a setting that the console can
  change while the board runs. `save` writes them, and the calibrations, to
  the last page of flash. A calibration saves itself. The motors are stopped
  for the write: the chip stands still for up to 40 ms while a page is
  erased.
- **The link.** With no `PING` for 6 s, or at once when the app closes its port,
  the motors stop, the button LEDs go dark and the displays show the no-app
  scene. A line it cannot use is dropped and counted; an answer the PC is not
  taking is dropped and counted, not waited for.
- **Into the loader.** `loader` and Enter on the console restart the chip
  into the loader, which is how `make flash` begins ("[Flash](#flash)").
  `loader chip` restarts it into the chip's own built-in loader instead
  ("[The first load, and recovery](#the-first-load-and-recovery)").
- **Watchdog.** It resets the chip if the loop stops, or the control tick
  stops, for about a quarter of a second. A reset lets go of the boost
  enable and of every driver input: the board's pull-down turns the boost
  off and the drivers go to sleep. If the watchdog does not take its
  settings at start-up, the boost is kept off and FAULT is lit. The loader
  counts the starts that end this way: after three in a row it keeps the
  board and starts no firmware until it is told to
  ([loader.md](loader.md#what-it-does-at-a-start)). Once the loop and the
  control tick have run for 5 s the firmware tells the loader it is well,
  and the count is back to none.
- **Start.** The firmware begins 16 KB into flash, after the loader, so its
  first instructions copy its interrupt table to the start of RAM and have the
  chip show RAM at address 0, where this processor reads the table from
  ([loader.md](loader.md#the-interrupt-table)). Without that, an interrupt would
  run the loader's handler.

What it does not do:

- Feel a touch on a fader while any motor is moving (above).
- Calibrate by itself. A new fader, or one whose plug was turned, needs
  `cal` once, on the console or on the control window's "Calibrate and tune"
  page. Calibrating at every start would run five faders to their stops each
  time the PC wakes, and against a hand that happened to be there.
- Correct the current limit against a meter reading.

### Rules that keep it working

Each of these looks like a detail and is not.

- **Interrupt order: the button LEDs' dimming, USB, then the control tick.**
  With a packet on the control endpoint not yet dealt with, the chip discards a
  SETUP that follows it and answers nothing (RM0091 Rev 10, p. 877), and a host
  that sends requests back to back gives up after three. With USB behind the
  tick, serial ports failed to open on the workstation's USB-C port in 3 of 8
  sessions. The cost: the tick's readings can land up to a USB interrupt late,
  so they are not always in step with the motor PWM. The wiper's filter (4.7 kΩ
  and 47 nF) is what is left to keep the PWM out of them.
- **The loop never holds interrupts off to read what the tick found.** It
  copies, and copies again if the tick's own count moved meanwhile. Holding them
  off for 13 µs each millisecond still failed opens in 2 of 15 sessions.
- **The watchdog is fed only when the tick has run and the power rules have
  just run.** The boost enable is the one output that can damage the board if
  it is left high in the wrong state, and a loop that spins without doing its
  job must not keep the watchdog quiet. There is no separate motor kill: a loop
  that has lost its tick stops feeding the watchdog, and the reset lets go of
  every driver input.
- **Drive, then brake, at 24 kHz.** TI's DRV8870 datasheet says switching
  between driving and braking typically works best. 24 kHz is above hearing,
  and a millisecond is exactly 24 periods.
- **The app's port is the first of the two, and the MIDI port the last thing in the
  device.** Windows tells the serial ports apart by the USB interface each starts at, so the order in `usb.c` is what the app
  relies on. `bcdDevice` goes up when the layout of the ports changes, so that
  a PC that has seen the old one reads the new one.
- **The MIDI port has an interface association descriptor of its own.** With one
  anywhere in the device, Windows no longer puts audio and MIDI interfaces
  together by itself ([midi.md](midi.md#what-windows-needs)). TinyUSB's ready-made
  MIDI descriptor has none.
- **A line from the app is read at most 64 bytes a pass of the main loop,** so
  a PC that sends without a pause cannot keep the loop from its other work.
- **Settings are two records in the last page of flash, each with a version and
  a checksum,** so that a firmware that changes its list of settings does not
  throw away the calibration. A record that does not check out is ignored and
  the defaults stand. Every number is clamped to its range on the way in.
- **Floating point in the control tick.** The chip has no hardware for it, and
  the tick takes a third of each millisecond. Whole-number smoothing of the
  wiper readings is the first thing to change if the loop needs the time.

## The source

| Part | Where |
|---|---|
| Protocol: checksum, encode, decode, line framing. The device's side of it: handshake, keep-alive, what each channel holds, when a position is reported. What each button LED and display shows when, and the meters' motion. The position loop's arithmetic, smoothing, touch detection | `firmware/components/fr_core`: plain C with no hardware in it, shared with the tests on the PC |
| Power rules: the 1 s wait, the quiet rail before an enable, the port's offer, the 2.5 to 8 V barrel band, which source the motors may use and at what limit | `firmware/stm32/src/fr_power.c` |
| Counts to millivolts, current limit to a converter code | `src/fr_scale.h` |
| Moving the faders: which may move, the cap on the drive, cutting a motor that pushes and does not move, calibration, the click and its bound | `src/fr_motion.c` |
| When a touch reading may be taken, and whether one that was taken can be believed | `src/fr_touch_gate.h` |
| The settings and the calibrations as flash holds them, and the settings by name | `src/fr_settings.c` |
| What a display shows, as the bytes its controller takes; the fonts and pictures | `src/fr_display.c`, `src/fr_font.h` (the faces, from Barlow, SIL OFL 1.1, in `tools/fonts/`, and the symbols: speaker, microphone, bulb; made by `tools/gen_font.py`), `src/fr_art.h` (the start-up picture and the mark, made by `art/oled_gen.py`). The SSD1306 command values are from memory of its datasheet and are *unverified* |
| The control tick, the main loop, the console | `src/main.c` |
| The loader | `firmware/stm32/loader` ([loader.md](loader.md)) |
| The image's header, which the loader, the app and `tools/fr_image.py` each check | `src/fr_header.c`, `src/fr_image.h` ([loader.md](loader.md#the-image)) |
| The decision in the first instructions after a reset, which are the loader's: start the firmware, stay, go into the chip's loader, or reset once more | `src/fr_boot.h` |
| Clock, pins, analog inputs, current-limit output, touch, watchdog, motor timers, LED dimming, the displays' bus, the flash page | `src/board.c`, written from ST's datasheet and reference manual (DS9826 Rev 6, RM0091 Rev 10) and TI's DRV8870 datasheet. Registers through ST's header, no vendor HAL |
| Two USB serial ports and a MIDI port in one USB device | `src/usb.c`, on TinyUSB |

## Toolchain

From Ubuntu 22.04's packages in WSL, with `sudo`:

```sh
sudo apt-get install --no-install-recommends gcc-arm-none-eabi libnewlib-arm-none-eabi dfu-util picocom
```

| Package | Version | For |
|---|---|---|
| `gcc-arm-none-eabi` | 10.3-2021.07 | Compiler |
| `libnewlib-arm-none-eabi` | 3.3.0 | C library |
| `dfu-util` | 0.9 | Loading over the chip's own loader (`make recover`) |
| `picocom` | 3.1 | `make monitor` |

- `/etc/udev/rules.d/60-faderunner.rules`, on this workstation, lets the
  `plugdev` group use the chip's loader, so `make recover` needs no `sudo`.
  `make flash` does not use it.
- The outside code is not in git. `firmware/stm32/deps.sh` fetches it into
  `firmware/stm32/third_party/` (70 MB) at fixed commits and refuses anything
  else; the first `make` runs it.
- The emulator is fetched the same way by `firmware/stm32/sim/get-renode.sh`,
  on the first `make sim`: 204 MB in `third_party/renode`, checked against a
  fixed checksum. It carries its own runtime and installs nothing outside
  that folder.

| Code | Version | Licence |
|---|---|---|
| TinyUSB, the USB stack | 0.21.0 | MIT |
| ST `cmsis-device-f0`, register names and start-up code | v2.3.8 | Apache-2.0 |
| ST `cmsis-core`, Cortex-M0 definitions | v5.9.0_20250520 | Apache-2.0 |
| Renode, the emulator | 1.17.1 | MIT |

To remove it all: `sudo apt-get remove gcc-arm-none-eabi libnewlib-arm-none-eabi
dfu-util picocom`, delete the udev rule, delete `firmware/stm32/third_party` and
`firmware/stm32/build`.

## Test on the PC

```sh
make -C ~/projects/faderunner/firmware/test/host      # fr_core
make -C ~/projects/faderunner/firmware/stm32 test     # everything else but board.c and usb.c
```

Each program ends in a line `N checks, 0 failed`. The first command runs one
program, the second seven. The protocol cases are the same lines the Windows
app's tests use, including the example in protocol.md.

| Program | Tests |
|---|---|
| `test_power` | The power rules by themselves |
| `test_boot` | The decision made in the first instructions after a reset (`fr_boot.h`): every way of arriving at the start, the trip into the loader and back, and into the chip's own loader and out |
| `test_loader` | The loader's logic against pretend flash and a line that drops, damages and repeats, with power lost inside every erase and write ([loader.md](loader.md#tests)) |
| `test_motion` | `fr_motion.c` against five pretend faders, each with two stops, a motor that may be wired either way round, friction, lag, a noisy wiper and a hand that can hold it, move it, or give under a pulse. The click: where and which way it pulses, a lever resting or trembling on a point, a lever let go, and its bound, which every millisecond of every test here is held to |
| `test_settings` | What flash holds: defaults, every setting through its range, a blank page, every single bit of the page flipped in turn |
| `test_display` | The pictures, glyph by glyph and page by page, and that a page that changed is never left unsent |
| `test_main` | The whole of `main.c` against a simulated board, started nine times, each a process of its own: power and the link with nothing calibrated (`power`), calibrating and moving from a blank flash page (`faders`), the same from a kept page on every kind of supply (`kept`), `touchtest`, a hand taking levers across click points with the app connected (`click`), the start after that one, which finds no click (`after-click`), a watchdog that did not take its settings (`no-watchdog`), a clock that did not start (`no-clock`), and two minutes with no app (`idle`) |

Whatever a script is doing, every millisecond of every start of `test_main` is
held to pcb.md's rules, from what the program put on the pins:

- the boost is never enabled with the jack between 2.5 and 8 V, or on
  readings that did not arrive;
- every driver input and every button LED has been off for 2 ms before an
  enable that starts the boost;
- a driver's two inputs are both low, both high, or one high and one pulsed,
  never anything else;
- no motor is given more than 9 V, by the rail as it really is;
- no motor is driven with no motor power, from a supply over 16 V, or with
  the converter dead;
- one fader at a time on USB;
- no touch reading is kept that a driver input moved during, or within 5 ms
  before;
- no position is sent for a fader with no finger on it;
- flash is never written with a motor driven;
- the watchdog is fed only when the control tick has run since the last
  feed, and at least every 200 ms.

And to the click's bound, also from the pins. A drive that begins on a fader
whose lever was last read with a finger on it is a click's pulse, since the
firmware gives such a fader nothing else. Every one of them:

- lasts 50 ms at most;
- begins with that motor off for at least 50 ms, and for four times as long
  as its last pulse lasted;
- begins with a reading of that lever taken since any motor was last driven.

`build/host/test_main -v` prints the console text of all nine starts, and
`build/host/test_main -v faders` of one.

`make test-flash` is apart from these because it needs the Windows app built:
it loads the image with the app's own client into the loader's own logic on the
PC ([loader.md](loader.md#tests)).

Not covered: `board.c` and `usb.c`, the two files that touch the chip, and
anything about a real motor, lever or display. The pretend fader has the wiper
range the board should give (5 mV to 2.22 V) and a speed that is a guess. What
a pulse does to a lever under a real finger, and whether it is felt, is not
modelled: the pretend hand holds the lever still, or gives by a guess.

### The displays' screens

```sh
make -C ~/projects/faderunner/firmware/stm32 preview OUT=/some/folder
```

It draws every screen with the firmware's own code, one PNG each and `sheet.png`
with all of them. It needs `uv`. Without `OUT` they go to `build/preview`. The
preview cannot show how dim a dimmed screen is on the panel.

The no-app scene and the empty channel's move 12.5 times a second. As a film, from `firmware/stm32`,
after `make preview`:

```sh
uv run tools/film.py build/host/preview /some/folder/no-app.gif 512
uv run tools/film.py build/host/preview /some/folder/empty.gif 512 empty
```

## Run in the emulator

```sh
make -C ~/projects/faderunner/firmware/stm32 sim
```

It ends with two lines `N checks, 0 failed`. It takes about 90 seconds; the
first run also downloads Renode (72 MB).

This runs both ARM images in Renode, an emulator of the chip, with flash as
`make recover` leaves it: the loader, then the firmware. The chip starts in the
loader, which checks the firmware and jumps to it. The run then plays the power
story of the PC test, a calibration with no fader there, the app's handshake
and messages, a button press, the LEDs, two hangs that the watchdog ends, and
the loader's part: three hangs in a row, `loader` on the console, a file that
is not firmware, a load cut off by a power cut, a whole load, and two trips
into a stand-in for the chip's own loader. A second, short run starts the two
images exactly as they are built for the board, as far as they go without USB.

Not modelled, and so not tested here:

- **USB.** Each serial port and the MIDI port goes out of a UART; neither `usb.c` nor TinyUSB is
  in this build.
- **Faders, motors and displays.** The motor timers are modelled as far as
  their registers. No wiper reading follows a drive, and no display answers.
- **The touch controller and the flash controller** are stand-ins in
  `sim/faderunner.repl`, written from the same reading of the manual as
  `board.c`. They check the firmware's sequence, not that reading.
- **The chip's own loader** is a stand-in of a dozen instructions
  (`sim/chip_loader_stub.s`).
- **The 48 MHz oscillator, the current-limit output, anything analog.**
  Voltages are numbers the scenario sets.
- **Time.** The control tick counts as 62 µs of each 1000 there, with no
  click set. With firmware 0.4.0 it counted as 58 there. On the chip 0.3.2
  took 320, and 0.4.2 took 374 to 423 with no app
  connected, USB interrupts included.

The logs are in `build/sim`: `uart.log` is the console text of the last run,
`app.log` what the firmware sent to the app, `loader.log` what the loader
answered, and `renode.log` and `renode-builds.log` Renode's own.

## Build

```sh
make -C ~/projects/faderunner/firmware/stm32
```

It ends with two size lines (text, data, bss). On 2026-12-26, firmware 0.5.0:

```
  14740      36    4964   build/loader/loader.elf
  70328     980   11020   build/faderunner.elf
```

The loader has 16 KB of flash and uses 14.8; the firmware has the 110 KB
between it and the settings page and uses 70. The firmware uses 12 KB of the
chip's 16 KB of RAM. The linker script, one for both programs, keeps each
inside its part ([loader.md](loader.md#where-everything-is)).

| File in `firmware/stm32/build` | What | For |
|---|---|---|
| `faderunner.bin` | The firmware, with its length and checksum | `make flash` |
| `loader/loader.bin` | The loader | |
| `faderunner-full.bin` | The loader, padded to 16 KB, then the firmware | `make recover` |
| `faderunner-raw.bin` | The firmware before its length and checksum were added | Nothing: the loader and the app refuse it |

## Flash

With the board on any USB port, the workstation's USB-C port included, one
command loads the firmware. No button is pressed, no cable is moved and nothing
is handed to WSL:

```sh
make -C ~/projects/faderunner/firmware/stm32 flash
```

It takes about five seconds: twenty loads of a 46 KB image took 4.1 to 5.0 s
each on 2026-12-22 with no failure, twelve of them on the USB-C port. Firmware
0.3.2 is 64 KB: one load of it that day took 6.5 s, 4.9 s of it to load and
check. 0.4.1 is 68 KB: 5.8 s, 5.2 s of it to load and check. 0.4.2 is
69 KB: 6.3 s, 5.3 s of it, on a port offering 1.5 A. A load leaves the settings and calibrations as they were. It needs the Windows app built (`dotnet.exe build` in `app/`) and the console's
port free, because the command to the board goes in there: no `--console`
window open, and the control window not on its "Calibrate and tune" page. The
tray app may stay running; it finds the board again by itself. `make flash`
runs the app's `--flash`, which:

1. Reads `build/faderunner.bin` and checks that it is firmware for this board. A
   wrong file stops here, with the board not touched.
2. Types `loader` on the console. The board leaves USB and comes back as
   `1209:0002`, the loader, with one serial port. Its LINK and FAULT LEDs take
   turns.
3. Sends the image in blocks of 256 bytes. The loader writes each, reads it
   back, and only then answers.
4. Has the loader check the whole image, tells it to run, and waits for the
   firmware to be back on USB as `1209:0001`.

The console's heading then says "Last reset by the loader (normal after loading
firmware)".

If a load is cut off, by the cable, the power or the PC, the board stays in the
loader at every start from then on, with everything off, until a load goes
through: run `make flash` again.

The control window's App page loads the image the app was built with at one
click, and offers it when the board's firmware is another version
([loader.md](loader.md#from-the-control-window)). The app carries the image
that is in `build/` when the app is built: build the firmware first.

`dotnet.exe Faderunner.dll --image <file>` says what a firmware file is without
touching a board.

### The first load, and recovery

The chip's own built-in loader is the way in when the faderunner loader cannot
be used: a board that has none yet, a new version of the loader, or a loader
that does not answer. The first board has the loader; the second has not had it.
This route writes the loader and the firmware together and leaves the settings
page alone.

**Behind a USB hub only.** Never hand the chip's loader (`0483:df11`) to WSL
with usbipd while the board is on the workstation's USB-C port: Windows crashed
there ([below](#why-behind-a-hub)). Never follow a `usbipd detach` with an
`attach` within 20 s. Move the board to a USB-A port on the workstation, which
sits behind the motherboard's own hub (`174C:2074`), then:

```sh
make -C ~/projects/faderunner/firmware/stm32 recover HUB=1
```

`HUB=1` is what says the board has been moved. Without it the command stops
before it does anything: it cannot see which port the board is on. It takes
about 36 s, 20 s of that a deliberate wait, and needs the Windows app built and
the console's port free. It runs `recover.py`, which:

1. Asks whatever the board is running to restart into the chip's loader, with
   the app's `--chip-loader`. The board leaves USB and comes back a second or
   two later as `0483:df11`, which Windows names "Guillemot STM DFU Device".
2. Leaves it alone for 20 s, hands it to WSL with usbipd, and loads
   `build/faderunner-full.bin` with dfu-util, ending with the "leave" request.
3. Waits for the firmware to be back on USB as `1209:0001`, normally under a
   second after the load.

The console's heading then says "Last reset by the chip's own loader (normal
after a load through it)". From then on `make flash` works, and the board can go
back to the USB-C port.

If it is cut off part way, leave the board plugged in and run it again. The
chip's loader cannot be written over: if the board was unplugged all the same,
hold BOOT, tap RESET, and run it again.

### Once per PC

For `make recover` only. WSL cannot see a USB device until Windows hands it over
with usbipd-win (5.3.0 on this workstation). In PowerShell opened as
Administrator, with the board in the chip's loader:

```powershell
usbipd list
usbipd bind --hardware-id 0483:df11
```

`usbipd list` keeps the loader under "Persisted" while it is not on USB, and it
stays "Shared" when the board moves to another port. Where the loader is not
shared, `recover.py` prints this command with `--force` added. Leave `--force`
off ([Known problems](#known-problems)).

### A board with nothing in flash

Plug it in behind a hub. It cannot be asked for the chip's loader, so
`make recover HUB=1` waits two minutes for you to start it by hand:

1. Hold BOOT, tap RESET, release BOOT.
2. The load runs by itself.
3. If the chip's loader does not leave at the end, `make recover` says to tap
   RESET or to unplug USB and plug it in again, and waits for the firmware.

Take a new board through [bench.md](bench.md#first-power-up-usb-only-nothing-connected)
up to "Hold BOOT, tap RESET" first: it has to pass those steps with no firmware
in it. If no `0483:df11` row ever shows in `usbipd list`, see
[pcb.md](pcb.md#what-the-bootloader-does-to-the-pins).

### Why behind a hub

The chip's only loader version has a fault ST lists (AN2606 Rev 71, Table 43,
V10.1): its USB code misses events when a host controller sends transactions
close together, and transfers then fail. ST's workarounds are a USB hub between
the PC and the board, or another host controller.

| Port on the workstation | Loading 25 KB through the chip's loader | Leaving it |
|---|---|---|
| A USB-A port, behind the motherboard's hub | 5 s | By itself, 0.8 s after the load |
| The 3 A USB-C port, straight on the Intel controller | 126 to 165 s | Never: RESET or a replug every time |

On that USB-C port Windows also crashed, on 2026-12-21 at 16:17:40: bug check
0x10D (`WDF_VIOLATION`, type 5) in `ITEUcmCxClient.sys` 1.3.7.111, the driver
for the workstation's USB Type-C port controller (`ACPI\ITE8853`). The chip's
loader had been handed back to Windows with `usbipd detach` and was to be
handed to WSL again 3 s later. What on the port set the driver off is not
known.

How `recover.py` and the first instructions (`fr_boot.h`) work with the chip's
loader:

- **In.** The firmware or the faderunner loader writes one word into the last
  16 bytes of RAM, which the chip's loader leaves alone (AN2606, Tables 42 and
  239), and resets the chip. The first instructions find the word, map the
  chip's loader at address 0 and jump to it with the peripherals as a reset
  leaves them (AN2606, section 4.1).
- **Out.** dfu-util's `:leave` is an empty download followed by a status
  request, and the chip's loader then jumps to the image (AN3156 Rev 19,
  section 5.5). The program it lands in resets the chip once and starts clean.
- **The watchdog is not a way out.** One is started before the jump, as a net
  for a jump that goes wrong, and the chip's loader keeps it fed, even after
  being told to leave.
- **usbipd.** Every hand-over resets the USB port and swaps the Windows driver,
  and a hand-back followed at once by a hand-over is "too quick" (the
  maintainer, usbipd-win discussion 902). `recover.py` leaves a device alone
  for 20 s after it appears or is handed back, and hands nothing back while the
  chip's loader may be leaving. Windows takes 11 to 13 s to start its driver
  for it.

## Console

The second of the firmware's two serial ports. Windows gives each a COM
number of its own and shows both as "USB Serial Device". The app's port
starts at USB interface 0 and the console at interface 2; the app's own tools
tell them apart, so nobody has to.

On Windows, from `app\Faderunner.App\bin\Debug\net10.0-windows` after a
`dotnet build` in `app` (from WSL the same with `dotnet.exe`):

```powershell
dotnet Faderunner.dll --console
```

It finds the console's port, prints what the firmware prints and passes on
what is typed. The firmware sends back what it is given, so typing shows.
It finds the board again after a reset or a replug. Ctrl+C leaves;
`--console 10` stops after 10 s. The tray app can run at the same time: it
uses the other port, except while the control window shows its "Calibrate and
tune" page, which holds the console's. That page does the calibration and the
settings below without typing.

![The control window's Calibrate and tune page](img/app/calibrate.png)

Input that is piped in is passed on, a line feed as Enter, which is how a
script gives the board commands. From WSL, in that folder:

```sh
(sleep 2; printf 'show\n'; sleep 3) | dotnet.exe Faderunner.dll --console 6
```

To check the app's port without the tray app:

```powershell
dotnet Faderunner.dll --device 10
```

It says `HELLO` to the board and then `PING` once a second for 10 s, prints
every answer and ends with `PASS` or `FAIL`. It changes nothing in Windows.
The tray app must not be running: only one program can have the port.

`make monitor` reads the console in WSL instead, through usbipd and picocom. It
has never been tried, and the Windows app cannot reach the board while WSL has
it.

### The report

It prints a heading when the port is opened, then this once a second:

```
     7.047 s  port offers 1.5 A (PC5 0.352 V)  barrel 0.00 V, nothing plugged in
             boost ON, 12 V pad should read 12.2 to 12.8 V
             3.3 V analog 3.313 V   VREF pad should read 0.300 V (limit 0.30 A)
             wiper V  1 1.311   2 1.563   3 1.668   4 1.685   M 1.656
             fader    1 ----    0   2 ----    0   3 ----    0   4 ----    0   M ----    0
             touch    1  1345   2  1392   3  1061   4  1541   M  1474   (0 = no reading)
             buttons  1 up  2 up  3 up  4 up  M up   displays -----
             app      not connected   lines taken 0, refused 0, answers not sent 0
             midi     to the app 0 bytes, to a program 0 bytes, lines dropped 0
             control  321 of each 1000 us at most; interrupts held off 1 us at most
```

- **`port offers`** is 0.5, 1.5 or 3 A, from the voltage on PC5. The boost
  runs only on 1.5 or 3 A.
- **`barrel`** is the jack's voltage as PA5 reads it. With the boost running
  and nothing plugged in it is not zero: leakage back through the barrel
  diode shows here, up to 1.25 V at 25 °C by pcb.md's figures.
- **`boost`** says whether PB11 is high and why not if it is not. "ON but held
  off by the barrel supply" is the normal state with a good supply in the
  jack: the board is holding the boost off by itself.
- **`VREF pad`** and **`limit`** are the motor current limit as set: the
  `ilim` setting, or less where the supply allows less.
- **`wiper V`** with no fader connected is a floating input: about 1.2 to
  1.7 V and drifting. With a fader it runs from near 0 V to
  about 2.2 V.
- **`fader`** is each fader's state and its level, 0 to 1000.
    - `----`: not calibrated. It is not driven.
    - `rest`: where it should be, or with nothing asking it to be anywhere.
    - `move`: being driven to a level.
    - `hand`: a finger is on the lever.
    - `cal`: being calibrated, or waiting its turn.
    - `CUT`: its motor pushed and nothing moved. FAULT is lit.
- **`touch`** is the count for each lever. It falls when a finger is on the
  lever. 0 means the count ran to its limit, which is what a pin with almost
  nothing on it gives.
- **`buttons`** are the pins as they are, before debouncing. **`displays`**
  lists the displays that answered when last asked.
- **`app`** is the other serial port.
    - `not connected`: no program has it open.
    - `port open, no HELLO yet`: a program has it open and has not said
      `HELLO`, or said it and then sent no `PING` for 6 s.
    - `connected`: the app is there.
    - `lines taken` counts the app's messages that were understood, `refused`
      those with a wrong checksum, an unknown type or the wrong fields, and
      `answers not sent` the answers dropped because the PC was not taking
      them. The last two should stay at 0.
- **`midi`** counts the bytes carried each way since the start. `lines dropped`
  are the app's lines that a program was too slow to take, or that had no program.
- **`control`** is the longest the control tick took in the last second, of the
  1000 µs it has, and the longest the loop held every interrupt off, which
  should stay at a few microseconds
  ([Rules that keep it working](#rules-that-keep-it-working)).
- **`click`** is one more line, printed only while a fader has a click set:
  where each clicks, the pulses it has been given, and the crossings that were
  passed over ([Trying a click](#trying-a-click)).
- A line starting with `*` is printed at once when the offer, the barrel
  state, the boost state, a fault or the app's link changes, with the time to
  the millisecond.
- A `FAULT:` line lists what lights the FAULT LED.

The time at the left is the chip's own, which stands still for the 40 ms of
each write to flash.

### Commands

Commands are typed and ended with Enter. Backspace works; Ctrl+U drops the
line. The once-a-second report waits while a line is being typed. `N` is a
fader: `1` to `4`, or `m` for the master.

| Command | Does |
|---|---|
| `?` | Lists the commands |
| `i` | Prints the heading again, with the cause of the last reset. "Last reset by the WATCHDOG" means the firmware stopped running |
| `b` | Switches the boost off, or on again |
| `cal N`, `cal all` | Calibrates a fader, or all five in turn: it runs to both stops, and reports the two readings and which way the motor runs. It saves itself. Refused with no motor power or with a hand on the lever. Keep hands off until it reports |
| `move N LEVEL` | Sends a fader to a level, 0 to 1000, whether or not the app is connected or has anything on it |
| `free` | Gives the faders back to the app |
| `flip N` | Counts a fader's level from its other end, for a fader mounted the other way up. `save` keeps it |
| `swap N N` | For two faders whose signal cables are on each other's headers: each is read, and its touch felt, from the other's header ([below](#swapped-signal-cables)). The same again puts them back. Both lose their calibration: `cal` each, which saves the swap too |
| `log N` | Prints one fader's time, level, target, drive (in thousandths, + forward) and state 50 times a second, in place of the report. `log` alone stops it |
| `touchtest N` | Runs a fader end to end ten times and prints its touch readings taken with the motor driven ([below](#reading-touch-during-a-move)) |
| `click N LEVEL`, `click N every STEP` | Makes a fader click under a finger: a short pulse from its motor as the lever crosses a level, 50 to 950, or each of the levels a step apart, 20 to 500 ([below](#trying-a-click)). Refused for a fader that is not calibrated. It stays until it is taken off or the board resets; `save` does not keep it |
| `click N off`, `click off` | Takes the click off one fader, or off all of them |
| `click ms VALUE`, `click duty VALUE`, `click gap VALUE`, `click hyst VALUE`, `click against`, `click along` | Changes the pulse, for every fader, at once. A value out of its range becomes the nearest end. Not settings: `show`, `save` and `defaults` leave them alone, and a reset brings back the built ones |
| `click` | Says what the pulse is, where each fader clicks, and how many pulses each has been given |
| `displays` | Starts the displays again, as if they had just been plugged in |
| `show` | Lists every setting and every calibration |
| `set NAME VALUE` | Changes a setting. It is used at once, and kept only after `save` |
| `save` | Writes the settings and calibrations to flash. A moving fader is stopped for it and goes on after |
| `defaults` | Every setting back to what the firmware was built with. Calibrations and a `swap` stay. `save` keeps that |
| `loader` | Restarts the board into the loader ("[Flash](#flash)"), which is what `make flash` types. It stays there until firmware is loaded and run, USB is unplugged, or RESET is tapped |
| `loader chip` | Restarts the board into the chip's own loader ("[The first load, and recovery](#the-first-load-and-recovery)"). With nothing loaded it stays there until USB is unplugged or RESET is tapped |

### Settings

As `show` lists them. Values are whole numbers. The defaults for `kd`,
`maxduty`, `minduty` and `deadband` were tuned on one fader
([On the board](#on-the-board)); the rest are starting points. Another fader may
need other values.

| Setting | Default | Unit | What it is |
|---|---|---|---|
| `kp`, `ki`, `kd` | 4000, 4000, 100 | millionths | The position loop's gains: drive per level of error, per level-second, per level a second. `kd` is what slows the fader as it arrives |
| `maxduty` | 500 | thousandths | The most drive the loop asks for. The 9 V cap applies whatever this says. At 1000 the one fader tested went 0 to 1000 in 80 ms and bounced off the stop |
| `minduty` | 180 | thousandths | The least drive that still moves the fader. At 120 the one fader tested stopped short; at 250 it hunted |
| `deadband` | 60 | tenths of a level | Inside this of the target the motor is off |
| `imax` | 200 | thousandths | The most the integral term may add |
| `slew` | 50 | thousandths | The most the drive may change in a millisecond |
| `alpha` | 400 | thousandths | Smoothing of the wiper reading: 1000 is none |
| `startband` | 10 | levels | A fader at rest starts moving when it is this far off |
| `settle` | 50 | ms | Inside the deadband this long: arrived |
| `stallduty`, `stallcounts`, `stallms` | 250, 12, 150 | thousandths, counts, ms | Driven at least this hard and moved less than this for this long: cut |
| `movemax` | 2000 | ms | A move that takes longer is cut |
| `blocked`, `tries` | 1000, 3 | ms, count | A cut fader waits this long, and is tried this many times in all |
| `calduty` | 350 | thousandths | Drive while calibration looks for a stop |
| `calstill`, `calmax` | 200, 4000 | ms | The reading still this long is a stop; either search gives up after this long |
| `calspan` | 1200 | counts | Fewer counts than this between the two stops is no calibration |
| `calmargin` | 12 | counts | Taken off each end, so that 0 and 1000 can be reached |
| `touchon`, `touchoff` | 900, 950 | thousandths | A touch is a count under this much of its resting value; a release is one back over this much |
| `touchalpha` | 20000 | millionths | How fast the resting value follows drift |
| `touchhold` | 2 | readings | Readings back up before a release counts |
| `ilim` | 300 | mA | The motor current limit asked for. The supply may allow less |
| `oled` | 0 | | The displays' controller: 0 SH1106, which the displays here use; 1 SSD1306, untried |
| `ledgamma` | 1 | | 1: an LED's on-time is its brightness squared. 0: its brightness |

### The board's two LEDs

| LED | Shows |
|---|---|
| LINK, slow blink | Running; no app connected. A terminal on the console does not change it |
| LINK, on | The Windows app is connected: it has said `HELLO`, its `PING`s are arriving and it has the port open |
| LINK, fast blink | The chip's 48 MHz clock did not start, so there is no USB |
| FAULT | A port under 1.5 A with no good barrel supply; a barrel supply at 2.5 to 8 V or over 16 V; analog inputs not answering; the watchdog, the clock or the converter not starting; a fader whose motor was cut, until it next arrives or is calibrated |
| LINK and FAULT taking turns | The loader is running, not the firmware: 0.4 s each, 0.1 s each during a load ([loader.md](loader.md#while-it-stays)) |
| FAULT blinking fast, LINK dark | The loader is running and the 48 MHz clock did not start: no USB |

When the app closes its port, LINK goes back to blinking at once, the motors
stop, the button LEDs go dark and the displays show the no-app scene. When the
app stops without closing it, as a PC going to sleep does, that takes the 6 s
that [protocol.md](protocol.md#behaviour) gives a missing `PING`.

### Swapped signal cables

A fader's motor and its signals plug into two headers. With two faders' signal
cables on each other's headers, each motor moves the lever that is read as the
other, and neither calibrates: "the reading hardly moved" for both, while the
report shows the other one's `wiper V` run. `swap 1 m`, then `cal 1` and
`cal m`, puts it right without moving a plug. The first board is set up this
way.

It covers one pair. A swap of another pair puts the first one back. `show`
ends with "signals of 1 and M swapped" while one is in force. It is kept with
the calibration, survives loads and power cuts, and is refused with a hand on a
lever or during a calibration. Firmware before 0.4.2 ignores it, so on a board that needs it those two faders are driven by
each other's readings until 0.4.2 or later is back. If the cables are put
right, give the same command again and calibrate both.

Motor cables on each other's headers look the same from the board. Tell them
apart by which fader moves for `cal 1`: if it is fader 1, the signals are
crossed, and `swap` is the answer. If it is the other, the motor cables are,
and they have to be moved.

### Reading touch during a move

The firmware reads a lever only while the motors are still
([pcb.md](pcb.md#firmware-rules-the-hardware-relies-on)). That was a
precaution. With hands off, a driven motor does not disturb a reading on any of
the five faders ([On the board](#on-the-board)). A finger on a moving lever has
not been tried.
`touchtest 1` measures it on fader 1. Nothing acts on these readings. The app
is not told of a hand on that fader until a second after the test ends and the
hand is off, so no volume changes. `free` stops it. The fader has to be
calibrated and the motors have to have power.

It prints a line for each reading, `ms, level, drive, count`, and ends with:

```
touchtest over: <n> readings with the motor driven: lowest <a>, average <b>, highest <c>
  resting <r>; <k> of them under <limit>, which is a touch; <m> more did not finish
```

1. Run it with hands off. `<k>` should be 0, and the lowest count well above the
   limit. If it is not, the switching does get into the readings.
2. Run it again and touch the lever while it moves, without stopping it. The
   counts should fall under the limit. Let go between moves: the firmware feels
   a hand on a resting fader as always and then does not drive it.

If both hold, a touch can be told from a driven motor on that fader, and the rule
is stricter than it has to be.

### Trying a click

Not tried on a fader yet. It is there to find out, by hand, whether a detent
is worth building: `click 1 500` makes fader 1's motor give a short pulse as
its lever crosses half way with a finger on it. It is not a spring. Between
pulses the motor is off, as under any touch. The console only: the app and
the protocol know nothing of it, and the app hears `TOUCH` and `POS` as it
does with no click set. Whether a pulse is felt under a finger at all is
what the first try answers.

The fader has to be calibrated and the motors have to have power. A lever
that is not being touched does not click, and neither does one the motor is
moving.

1. `click 1 500`. Take the lever through half way, slowly, both ways. Each
   crossing should give one pulse, pushing back against the hand.
2. Leave the lever resting on the point, then tremble on it. Nothing: a
   point clicks again only after the lever has left it by `hyst`.
3. `click 1 every 100` puts a point at each of 100 to 900. `click 1 every 50`
   is finer. No point is nearer than 50 levels to a stop.
4. Change the pulse with the lever in hand, one number at a time: each is in
   use from the next crossing.
5. `click` says how many pulses were given and how many crossings were passed
   over. If nothing is felt and `given` goes up, the pulse is too weak or too
   short. If only `passed over` goes up, there is no motor power (the `boost`
   line), another fader is moving, or the crossings come faster than the
   pulses may. If neither moves, look at the `fader` line of the report: it
   has to say `hand` while the lever is held.
6. `click off` when done.

| Number | Built as | Range | What it is |
|---|---|---|---|
| `click ms` | 20 | 1 to 50 ms | How long a pulse lasts |
| `click duty` | 500 | 50 to 1000 thousandths | Its drive. The 9 V cap applies: on USB anything over 720 is 720 |
| `click against`, `click along` | against | | Whether the pulse pushes against the way the lever is going, or the same way |
| `click gap` | 80 | 50 to 2000 ms | The least time from the end of one pulse on a fader to the start of its next |
| `click hyst` | 10 | 2 to 50 levels | How far the lever has to leave a point before that point clicks again. Being thrown off the point by its own pulse is not leaving it: the lever has to be that far away once the motor has had its rest |

`ilim`, a setting, also bears on it: the current limit caps the force. At the
0.30 A limit a drive above about 430 pushes a held lever no harder, so the
built 500 is already all that limit gives (*estimate*: 0.30 A through the
motor's 18 Ω, one reading, is 5.4 V of the 12.5 V rail). For a harder click
`set ilim 500` and `click duty 1000`: the port holds the limit to 0.50 A on a
3 A offer and 0.40 A on 1.5 A. `ilim` is every move's limit too, and `save`
would keep it.

**The bound.** Whatever the numbers are set to:

- A pulse lasts 50 ms at most, a third of the 150 ms the stall cut waits as
  built.
- After a pulse that motor is off for at least four times as long as it was
  on, and for at least 50 ms. Clicks therefore drive a motor for a fifth of
  the time at most, however the lever is moved.
- The 9 V cap and the current limit apply to a pulse as to a move. So does
  the stall cut, which ends a pulse without a fault: that matters only where
  `stallms` has been set shorter than the pulse.

**Touch.** A pulse is a motor driven, so no lever is read during one or for
5 ms after, and the touch state stands as it was. Every pulse needs a reading
of its own lever that shows a finger, taken since any motor was last driven.
So:

- A lever that is let go gets one more pulse at most.
- Pulses on one fader come no faster than its lever is read, about 20 times
  a second (*estimate*), and as built no faster than ten a second: 20 ms on,
  80 ms off. A crossing that comes sooner is passed over, not made up for
  later.
- While another fader is being moved there is no click, on USB or on the
  barrel supply. On USB a move that is asked for during a pulse waits until
  it ends, 50 ms at most.

What to look for beyond the feel:

- **A point that clicks again and again as the lever is pushed slowly
  through it.** The pulse throws the lever back off the point by more than
  `hyst`, and it is still there when the motor has had its rest. Raise
  `hyst`, or shorten or weaken the pulse.
- **A click with the lever held still.** It should not happen. If it does,
  watch the level with `log 1`: noise in the wiper's reading larger than
  `hyst` would do it. A reading that leaps as no lever moves is not taken
  for a crossing.
- **A touch or a release that nobody made, at a click.** It should never
  happen: the `fader` line should say `hand` for this fader for as long as
  the lever is held and `rest` for the others, and with the app connected
  the display should stay on the level. If it does, the pulse is reaching a
  touch reading after the 5 ms, and that is a finding for
  [the touch rule](pcb.md#firmware-rules-the-hardware-relies-on).
- **How far the volume jumps at a click.** The pulse moves the lever a
  little under the finger, and the app is told where the lever is, as always.
- **FAULT, or a reset.** Neither should happen.

Not measured: the control tick's time with a click set, the motor's current
in a pulse, and the 12 V rail during one.

## USB ID

`1209:0001` is the pid.codes test ID: for private testing, and never on a device
given to anyone (<https://pid.codes/1209/0001/>, read 2026-12-20). The Windows
app looks for this ID and opens that device's first serial port, so a different
device using the test ID would be greeted with `HELLO` once a second. The board
needs its own ID; that is still to choose. It is set in
`firmware/stm32/src/usb.h` and in `app/Faderunner.App/SerialDevice.cs`. The
loader uses the next test ID, `1209:0002`, under the same rule
(`firmware/stm32/loader/usb.h`): both are replaced together.

## On the board

Values to design and tune against, measured on the first board on 2026-12-21
with power from USB-C. What has and has not been tested is in
[bench.md](bench.md#where-the-bench-stands).

With nothing on the headers:

| What | Value |
|---|---|
| Port offer, workstation's USB-C port | 3 A, PC5 at 0.840 to 0.842 V |
| Port offer, USB-A port behind the motherboard's hub, through a USB-A to USB-C cable | 1.5 A, PC5 at 0.352 to 0.353 V: the boost comes on. By the USB-C standard such a cable should read as 0.5 A |
| 12 V rail pad, boost on | 12.51 V; 12.2 to 12.8 V expected (owner's multimeter, *stated*) |
| VREF pad, 0.30 A setting | 0.3 V; 0.300 V expected (owner's multimeter, *stated*) |
| Analog 3.3 V | 3.313 to 3.317 V |
| Touch counts, levers 1 to 4 and master | About 1345, 1394, 1063, 1543, 1476, steady within a few counts |
| Wipers | 1.13 to 1.69 V and drifting: floating inputs |
| Link with the tray app, sound playing | About 31 lines a second, none refused, no answer dropped over 72 s |

A USB-A to USB-C cable that carries power only lights FAULT, and Windows sees no
device.

With one fader, on the USB-C port:

| What | Value |
|---|---|
| Touch count | Resting 644 to 657; 41 to 146 under a finger |
| Wiper at the two stops | 0.000 V and 2.246 V, counts 12 and 2763 |
| Moves at the 0.30 A limit, with the default settings | 400 levels: within 5 of the target in 100 to 140 ms. Full travel: 160 ms. 20 to 35 levels: 20 ms. Past the target by 0 to 7 levels, at rest 0 to 4 levels from it, no hunting |
| How often a lever is read | About 20 times a second (*estimate*, from a count of 650 at 23 µs a cycle) |
| The control tick | 320 to 332 µs of each 1000; up to 410 with a USB interrupt's time inside the figure |

With all five faders in the closed case, firmware 0.4.2, on a port offering
1.5 A (2026-12-24):

| Fader | 1 | 2 | 3 | 4 | M |
|---|---|---|---|---|---|
| Stops, counts | 12, 2757 | 12, 2756 | 12, 2786 | 12, 2758 | 12, 2764 |
| Touch count, resting | 698 | 577 | 540 | 728 | 592 |
| Under a finger, one or two readings each | 239, 485 | 183 | 167 | 223 | 170 |
| With its motor driven, hands off, 26 to 30 readings each | 700 to 701 | 578 to 579 | 540 to 543 | 728 to 731 | 592 to 594 |

All five motors run "reversed". With the default settings, full travel takes
140 to 185 ms, and a fader comes to rest within 6 levels of its target.

Not measured: the motor's current, the 12 V rail while a fader moves, and the
wiper's noise.

## Known problems

- **`recover.py` breaks the 20 s rule for a loader shared with `--force`.** It
  hands such a loader to WSL without the wait, and for a loader that is not
  shared it prints the `usbipd bind` command with `--force`. Bind it without
  ([Once per PC](#once-per-pc)).
- **`make test-flash` uses whatever app build is there.** If that build is
  older than `--flash`, it opens the tray app and hangs. Run `dotnet.exe build`
  in `app/` first.
- **A serial port may fail to open once.** Windows answers "A device attached to
  the system is not functioning" or, after a wait, "The semaphore timeout period
  has expired". The app tries again and gets in, and a port that is open is not
  affected. Seen once, just after the board was plugged into the USB-C port
  (2026-12-21). The boost starts one second after power-up, and the open may
  have fallen on it: not looked into. A request that arrives during a `save`,
  when the chip stands still for up to 40 ms, can fail the same way.
- **Old console text comes out first.** Text still waiting when a terminal closes
  is printed when the next one opens, ahead of the heading, up to three lines of
  the last report. Emptying the buffer when the port is opened does not help:
  Windows reads the port before the firmware sees it open. Emptying it when the
  port is closed made it worse. On the app's port what is left is a line the app
  drops by its checksum, or an old `PONG`, which does nothing.
