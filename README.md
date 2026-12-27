# faderunner

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="art/lockup-dark.svg">
  <img src="art/lockup-light.svg" alt="Faderunner" width="480">
</picture>

Five motorized faders that mirror the Windows volume mixer: a master and four
applications. Move a fader and the volume changes in Windows; change it in
Windows and the fader moves by itself.

![The faderunner case: five faders, five mute buttons and five displays](docs/img/enclosure/buttons-above-front.png)

*Render of the case design.*

- **Programs find their own faders.** A program that starts playing sound takes
  a free fader and keeps it. When all four are taken, a new program gets the one
  that has been silent longest. There is nothing to map by hand, and you can
  still give a program a fader of its own.
- **Each channel has a small OLED** with the program's name, its level, a
  stereo level meter and the track it is playing. The number grows while your
  hand is on the fader.
- **The faders feel your hand.** Touch one and its motor lets go.
- **Each channel has a lit mute button.** Holding the master's button for half a
  second switches the master fader between the output volume and the microphone.
- **One USB-C cable** carries data and powers the motors.

## How it works

```
 Windows PC                     USB serial           controller board (STM32F072)
┌─────────────────────────┐                        ┌─────────────────────────────┐
│ tray app (C#, .NET 10)  │  names, levels, mutes, │ position loop per fader     │──► 5 motors
│  reads the volume mixer │  LEDs, meters ───────► │ displays, button LEDs       │──► 5 OLEDs, 5 LEDs
│  assigns the faders     │ ◄─────── touch, fader  │ touch sensing, wiper        │◄── 5 faders
│  sets the volumes       │    position, buttons   │ readings, buttons           │◄── 5 buttons
└─────────────────────────┘                        └─────────────────────────────┘
```

The PC decides which program each fader controls and what its volume is. The
board decides whether a hand is on a fader. A fader reports its position only
while it is touched, so the two directions never chase each other.

The controller is a custom 100 × 100 mm board: an STM32F072, a DRV8870 motor
driver per fader, and a boost converter that makes the motors' 12 V from USB-C.
Faders, buttons and displays plug into its pin headers.

![The controller board](hardware/fab/renders/iso.png)

## The app and the displays

Double-click the tray icon for the control window. It shows the five channels
live, and it is where you give faders their programs, set the button lights and
the names on the displays, calibrate the faders and tune the motors. Its App
page shows the board's firmware beside the firmware the app carries, and loads
the app's onto the board at one click.

![The control window's live page](docs/img/app/live.png)

*The window with pretend programs and a pretend board (`--demo`).*

| Normal | Hand on the fader | Muted | Master on the microphone |
|---|---|---|---|
| ![](docs/img/displays/label.png) | ![](docs/img/displays/focus.png) | ![](docs/img/displays/muted.png) | ![](docs/img/displays/microphone.png) |

*The displays, drawn by the firmware's own code.*

## Where it stands

2026-12-26. The first of two boards runs the loader and firmware 0.4.3, in the
closed case with five faders, five displays and five mute buttons. That firmware
speaks protocol 3 and the app speaks 4: a board on firmware older than 0.5.0 is left alone
until newer firmware is loaded: `make -C firmware/stm32 flash`, or "Update
the board" on the control window's App page.

Working on that board: all five faders are calibrated, go where they are sent
and feel a hand; the five buttons and their LEDs work; the five displays light;
firmware loads over the USB-C cable, from a terminal and from the control
window. With the app, one fader has been seen to move to the level Windows has
and follow a hand, and its button to mute; five together have not been tried
with it.

Left to do:

- **Five faders with the app,** through a normal working day.
- **Touch during a move.** A fader does not feel a hand while a motor is
  moving. One that a hand stops gives up after 0.15 s.
- **Measurements:** motor current, the 12 V rail under load, position noise,
  how fast a touch is seen.
- **The screens on the panels.** Only the no-app scene has been seen on them.
- **The control window against the board.** Its firmware update has loaded the
  board, and its App and "Calibrate and tune" pages read the board as the
  console does. Calibrating, tuning and assigning from it have been done only
  with the pretend board.
- **Now playing on a display.** The app sends the track a program is playing;
  it has been seen only with the pretend board.
- **The case:** a way in for the board, the display bezel on five modules, the
  wooden plates, fader caps.
- **Home Assistant lights on faders.** The app's side and the board's run on
  pretend lights: `--demo`, and `--demo-lights` on the board, where a light has
  not been seen yet. The connection is written and tried against a throwaway
  broker. The house's side, a label, a broker login and two automations, is not
  set up ([docs/home-assistant.md](docs/home-assistant.md)).
- **MIDI.** In DAW mode the faders are a Mackie Control for a music program, in
  Controls mode five MIDI controllers for an amp simulator
  ([docs/midi.md](docs/midi.md)). Both work with a made-up program in `--demo`. The
  firmware they need, 0.5.0, has not been on a board, and no real program has been
  tried.
- **Planned, not written:** OBS inputs on faders.

The full list is under [Open items](docs/design.md#open-items), and the bench
tests row by row in [docs/bench.md](docs/bench.md#where-the-bench-stands). On
USB power the faders move one at a time, by design.

## Build and run

### The app, with no hardware

Needs the .NET 10 SDK on Windows. In `app/`:

```powershell
dotnet test
dotnet build
dotnet Faderunner.App\bin\Debug\net10.0-windows\Faderunner.dll --demo
```

The last command opens the control window on pretend programs and a pretend
board, and touches neither your audio nor your settings. `--test-window` instead
opens five on-screen faders that control the real Windows mixer. From WSL, use
`dotnet.exe` and forward slashes.

### The app, with the board

Run the same `Faderunner.dll` with no arguments. It finds the board on USB,
connects, and reconnects by itself. With `--demo-lights` it does the same with
made-up lights to put on a fader, and settings of its own. A new fader has to be calibrated once, on the
window's "Calibrate and tune" page.

To install it, unpack `Faderunner.zip` from the newest release into
`%LOCALAPPDATA%\Programs\Faderunner`, run `Faderunner.exe` from there and switch
on starting with Windows under "App". It then offers new versions by itself
([docs/releases.md](docs/releases.md)).

To install a build of your own instead, which does not look for updates:

```powershell
dotnet publish Faderunner.App -c Release -o $env:LOCALAPPDATA\Programs\Faderunner
```

A build and a publish put the firmware image that is in `firmware/stm32/build`
into the app, for "Update the board" on its App page, and say in their output
whether they did. Build the firmware first; `Faderunner.dll --carried` says what
a folder carries ([docs/loader.md](docs/loader.md#the-firmware-in-the-app)).

The settings are in a file you can also edit by hand
([docs/design.md](docs/design.md#files)).

### The firmware

Built in WSL or Linux with ARM GCC
([setup](docs/firmware.md#toolchain)):

```sh
make -C firmware/test/host        # test the shared logic
make -C firmware/stm32 test       # test the firmware against a simulated board
make -C firmware/stm32            # build
```

`make -C firmware/stm32 flash` loads it over the same USB-C cable in about five
seconds, with no button to press. "Update the board" in the control window
loads the image the app was built with the same way, with no terminal: 0.3.2 to
0.4.1 took 5.8 s on 2026-12-22. A new board needs a small loader put on it once,
which has rules of its own: read
[The first load, and recovery](docs/firmware.md#the-first-load-and-recovery).

### The hardware

> **Before plugging anything into the board**
>
> - The headers are not keyed. One plug bridging a 12 V header and a signal
>   header can destroy the controller. Check every plug against the silkscreen.
> - Power it from USB-C, on a port that offers 1.5 A or more (3 A is best). The
>   barrel jack is a fallback, and a wrong supply in it can damage the board:
>   read [its limits](docs/pcb.md#automatic-switch-to-the-barrel-jack) first.

The wiring is in [docs/pcb.md](docs/pcb.md#connectors-and-cables), and
[docs/bench.md](docs/bench.md) takes a new board from bare to running, one test
at a time.

## Where to read more

| Doc | What is in it |
|---|---|
| [docs/design.md](docs/design.md) | Requirements, how the parts fit, the fader, the app's rules, what is left to do |
| [docs/protocol.md](docs/protocol.md) | The serial messages between the app and the board |
| [docs/home-assistant.md](docs/home-assistant.md) | Lights on faders: the messages, Home Assistant's side, what is built |
| [docs/firmware.md](docs/firmware.md) | Build, test, load and tune the firmware; the console; measurements |
| [docs/loader.md](docs/loader.md) | The loader at the start of flash: layout, image format, its protocol |
| [docs/pcb.md](docs/pcb.md) | The controller board: power, pins, connectors, parts |
| [docs/bom.md](docs/bom.md) | What one unit takes |
| [docs/bench.md](docs/bench.md) | How to bring up and test a board, and which tests have been run |
| [docs/enclosure.md](docs/enclosure.md) | The case: printing, laser cutting, assembly, what is left |

| Folder | Holds |
|---|---|
| `app/` | The Windows tray app and its tests |
| `art/` | The logo and the displays' pictures, and the scripts that make the app's icons and the firmware's art from them |
| `firmware/` | The firmware: `components/fr_core` is the hardware-free logic, `stm32` the program for the board |
| `hardware/` | KiCad project, fabrication files, and the scripts that generate them ([hardware/gen](hardware/gen/README.md)) |
| `enclosure/` | The parametric model, print and laser files ([enclosure](enclosure/README.md)) |

## How this was made

AI was used in the making of this project: much of the code, the documentation
and the design files were written with Claude, Anthropic's AI model. An
experienced human was in the loop at every step.

## Fonts

Share Tech Mono, Chakra Petch and DotGothic16 in the app and Barlow on the displays are under the
SIL Open Font License 1.1. The licences are in `app/Faderunner.App/Ui/Fonts/` and
`firmware/stm32/tools/fonts/`.

## Related projects

- [OpenFader](https://github.com/PKCubed/OpenFader): a control board for the
  same Behringer MF100T fader (GPL-3.0).
- [Control-Surface-Motor-Fader](https://tttapa.github.io/Pages/Arduino/Control-Theory/Motor-Fader):
  tttapa's write-up of a motorized fader controller, the reference for the
  position loop here (GPL-3.0). No code is copied from either.
- [FaderBoard](https://github.com/rebelonion/FaderBoard): the same idea on a
  Teensy 4.1.

## Licence

[MIT](LICENSE). The fonts keep the licence named above. TinyUSB (MIT) and ST's
CMSIS files (Apache-2.0) are fetched when the firmware is built, and are under
their own licences ([docs/firmware.md](docs/firmware.md)).
