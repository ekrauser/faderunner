---
title: faderunner bench and build guide
type: field-guide
status: draft
---

# faderunner bench and build guide

How to check parts, bring up a board and test it, with a pass criterion for each
step and what the first board has shown so far. [design.md](design.md) says what
is being built; [enclosure.md](enclosure.md) covers printing, cutting and
assembly. Pass criteria marked *provisional* are to be replaced with measured
numbers. The measured values themselves are in
[firmware.md](firmware.md#on-the-board). A section is done when its tests pass
and the numbers are written into the docs.

**Before plugging anything into the board:** the headers are not keyed, and one
plug bridging a 12 V header and a signal header can destroy the controller.
Check every plug against the silkscreen for header and pin 1 before each
power-up ([pcb.md](pcb.md#connectors-and-cables)).

## Where the bench stands

2026-12-26. Two boards are assembled. The first runs the loader and firmware 0.5.0, in the closed
case with five faders, five displays and five mute buttons. The signal cables of
faders 1 and M are on each other's headers, which `swap 1 m` makes up for
([firmware.md](firmware.md#swapped-signal-cables)). The second has never been
powered. The owner calls the hardware done (*stated*, 2026-12-24).

| Section | First board | Still open |
|---|---|---|
| [Arrival checks](#arrival-checks) | One fader measured; five faders, displays and buttons work on the board | The other four faders' multimeter readings, the displays' pull-ups, the button LED's current |
| [The app against its mock](#the-windows-app-against-its-mock-device) | Run once, 2026-12-14, before protocol 2 | The table line by line. Its last seven rows have never been looked at |
| [Before power](#the-board-before-power), [first power-up](#first-power-up-usb-only-nothing-connected) | Passed, 2026-12-21 | |
| [The loader](#the-loader) | Installed and loading on both ports, from a terminal and from the control window, 2026-12-22 | The LEDs while it runs, the cable pulled during a load (rows 5 and 14), a load with a fader moving (rows 8 and 13) |
| [The app's link](#the-apps-link-nothing-connected) | Passed, 2026-12-21 | The LINK LED, RESET with the app connected, leaving from the tray menu |
| [One fader](#one-fader-then-the-rest) | Fader 1 calibrated and tuned, touch felt at rest, displays lit, the no-app scene and the empty channel's seen on them, button and LED work | Motor current, the rail, position noise, touch timing, `touchtest` with a finger, `click`, how the screens look other than those two |
| [One channel with the app](#one-channel-with-the-app) | Seen in passing | The table |
| [A light on a fader](#a-light-on-a-fader) | Not run: needs firmware 0.4.0 or later | All of it |
| [The MIDI port](#the-midi-port) | Windows lists it, bytes go both ways whole, and the board loads as before, 2026-12-26. The app has switched through the three modes on it | The faders, displays and buttons in both modes, the replugging, any real program |
| [All five channels](#all-five-channels) | Each fader, button and display works, without the app, 2026-12-24 | The table, which needs the app |
| [Barrel supply](#barrel-supply) | Not run: the device runs from USB-C | Only if the jack is ever used |
| [Commissioning](#commissioning) | Not reached | |

*Observed* below is from tool output or the console; *stated* is the owner's
report.

## Arrival checks

Multimeter and calipers, no power to the faders.

### Faders

1. **Touch pin.** Continuity from the bare metal lever to each pin. Pass: pin 2
   and no other beeps to the lever ([design.md](design.md#pinout) shows how the
   pins are counted).
2. **Pot.** End to end reads 8 to 12 kΩ. From one end to the wiper the reading
   rises smoothly from near 0 to the full value across the travel.
3. **Motor.** Resistance across the motor pins, about 18 Ω. Stall current is
   roughly the supply voltage divided by this.
4. **Dimensions.** The list, with the parameter each value sets, is in
   [enclosure.md](enclosure.md#what-is-left).

One fader was measured on 2026-12-21: pin 2, 9.98 kΩ, about 18 Ω (owner's
multimeter, *stated*). The other four are
the same model; they have no readings of their own.

### Everything else

| Check | Pass | So far |
|---|---|---|
| OLEDs: count the pins | Four (GND, VCC, SCL, SDA) means I²C. Seven means SPI: stop, the board's display headers carry a clock and a data pin only | Four pins. All five answer on the board |
| OLEDs: pull-ups | R3 and R4 marked `103`. A stronger pull-up changes the board's margins ([pcb.md](pcb.md#display-module)) | Read from a product photo only |
| OLEDs: pin order, printed on the front | Make the display cables by pin name, not straight through | Five cables made; all five displays light |
| Mute buttons: count the terminals and read their markings | Find which are the LED (+ and −) and which are the switch (C, NO, and NC if present), and measure the mounting hole | One button wired and working. The thread is 11.6 mm across, for a 12.0 mm hole |
| Mute buttons: LED on a 12 V bench supply, + terminal to 12 V and − to ground | Lights. Measure the current with the multimeter in series: the board's power budget assumes 20 mA each ([pcb.md](pcb.md#margins-and-fallbacks)) | Not measured |

## The Windows app against its mock device

Needs no hardware, and changes real volumes on the PC. (`--demo` shows the
control window with nothing real behind it.) The mock is a window with five
sliders and labels that speaks the same protocol as the board. In PowerShell on
the workstation:

```powershell
cd \\wsl.localhost\<distribution>\home\<you>\projects\faderunner\app
dotnet build
dotnet Faderunner.App\bin\Debug\net10.0-windows\Faderunner.dll --test-window
```

1. `dotnet build` ends with `Build succeeded` and `0 Error(s)`.
2. The third command opens a window titled "Faderunner test faders" and puts
   an icon in the tray. The terminal stays busy until the app exits.
3. The bottom line of the window begins "Test device connected."
   If it reads "Waiting for the app to connect...", stop and check the log:
   right-click the tray icon, "Open log".
4. The right-hand column, "Master", shows the output device's name and the
   same percentage as the Windows volume slider.
5. Run the table. Open the Windows mixer beside it: Settings, System, Sound,
   Volume mixer.
6. To exit: right-click the tray icon, "Exit".

In the window, dragging a slider is a finger on a fader, and the Mute button
is the mute button; it turns red when Windows says that channel is muted.
Holding the mouse down on it is holding the button. The two narrow bars
beside each slider are that channel's level meter, left and right, each with
a white peak mark.

| Test | Pass |
|---|---|
| Start and stop programs that play audio | Slots fill and free as [design.md](design.md#windows-app), "Assignment", says; no reshuffle |
| Change a volume in the Windows mixer | The mock shows it within 100 ms |
| Move a mock slider | Windows changes; the slider does not bounce back |
| Mute the same program in the Windows mixer and with the mock's button | Each toggles the other within 100 ms |
| A browser with several tabs playing | One slot, one name |
| Fifth program starts | Takes the longest-silent slot; a playing one is never evicted |
| Change the default output device | Master and sessions follow |
| Kill a playing program; restart the app; unplug the mock | No crash; state is rebuilt |
| Click a mute button and let go | The mute changes when the mouse comes up, not when it goes down |
| Hold a program's mute button for a second, click it a few times, hold it again | The column shows each choice in turn, then takes the one shown. Nothing mutes ([design.md](design.md#choosing-with-the-button)) |
| Hold the master's mute button | At half a second the master column shows the recording device's name and level, and its button flashes red for under a second. Windows' own microphone level slider and the fader now follow each other; the master volume does not move |
| Hold it again; or tray icon, "Master fader: output / microphone" | Back to the output device, with the same flash |
| Play something in a program that has a fader | Its two bars move with the sound, fall smoothly when it stops, and leave a peak mark for a second. The master's bars move too, and shrink as the master volume comes down |
| Mute that program | Its bars drop to nothing; the master's keep moving only if something else is playing |
| In the control window (double-click the tray icon), Lights and displays, set the brightness while muted to 40 | A muted channel's button is a paler red |

The owner ran the test window on 2026-12-14 and found nothing wrong
(*stated*). The table has not been gone through line by line, and the rows
from "Click a mute button and let go" on did not exist then.

## The board, before power

1. Solder the through-hole parts: barrel jack, both polyfuses, the
   electrolytic (stripe to ground), the pin headers. Solder the USB socket's
   four shell tabs as well: the stencil puts no paste on them, and they are
   1.0 mm long in a 1.6 mm board, so until then only the signal pads hold the
   socket.
2. Look over every placed part against JLCPCB's placement drawing: pin 1 of
   the controller, the drivers and the boost; the direction of each diode and
   LED.
3. Multimeter, no power: USB 5 V to ground, 3.3 V to ground, 12 V rail to
   ground, barrel input to ground. None reads as a short.

## First power-up, USB only, nothing connected

Use a USB-C to USB-C cable on a port that offers 1.5 A or more. A step that
misses stops the sequence. The test pads are named in
[pcb.md](pcb.md#options-links-and-test-pads).

| Step | Pass | First board, 2026-12-21 |
|---|---|---|
| Plug in USB | USB LED on. 12V LED off | "All good" for this and the next three rows (owner, *stated*). The pad readings were not reported one by one |
| 3.3 V and analog 3.3 V pads | 3.2 to 3.4 V | |
| 12 V rail pad, after two seconds | About 4.5 V: the precharge, with the boost off | |
| Enable pad | 0 V | |
| Hold BOOT, tap RESET | The PC lists an STM32 bootloader device, `0483:df11`. Master button LED output (PA9) goes high; with nothing plugged in, nothing lights | Windows listed it (*observed*) |
| Move the board to a port behind a hub and load the loader and the firmware ([firmware.md](firmware.md#a-board-with-nothing-in-flash)). The firmware enables the boost one second after reset | 12 V rail pad reads 12.2 to 12.8 V. 12V LED on. VREF pad 0.300 V. The controller does not reset as the boost starts | 12.51 V and 0.3 V, USB and 12V LEDs green (owner, *stated*). The boost came on and nothing reset (*observed*) |
| The same on each USB port that will be used | As above, or FAULT where the port offers under 1.5 A | The USB-C port offers 3 A. A USB-A port through a USB-A to USB-C cable read as 1.5 A and the boost came on (*observed*). A power-only cable lit FAULT (*stated*) |

If USB programming fails, [pcb.md](pcb.md#what-the-bootloader-does-to-the-pins)
gives the two other ways in.

## The loader

Nothing has to be plugged into the headers, and nothing in these rows drives a
motor. Rows 1 to 3 are done once for each board; the board is on a USB-A port
for row 1 and may go back to the USB-C port after it.

| | Step | Pass | First board, 2026-12-22 |
|---|---|---|---|
| 1 | Board on a USB-A port, behind the motherboard's hub. `make -C firmware/stm32 recover HUB=1` | Ends "firmware on USB". The console's heading names the firmware's version and says "Last reset by the chip's own loader". `show` lists the calibration and the settings that were there before | Pass, 36 s |
| 2 | Unplug the board and plug it into the USB-C port | The firmware starts as before: LINK blinks slowly, the boost comes on after a second. The heading says "Last reset by power-up" | Pass by the heading and the boost |
| 3 | `make -C firmware/stm32 flash`, on the USB-C port | LINK and FAULT take turns while it runs, the 12V LED goes dark, and no button LED lights. It ends with the firmware on USB. The heading says "Last reset by the loader". `show` lists the calibration and settings unchanged | Pass: 4.7 s in all. LEDs not watched |
| 4 | The same five times in a row | Each ends the same way, with no line saying a block was sent again | Pass, ten times, 4.7 to 5.0 s each |
| 5 | `make flash`, and pull the USB cable when it has printed two or three of its progress lines. Plug it in again | LINK and FAULT take turns: the board is in the loader and has started nothing. `make flash` again loads it, and the firmware runs | **Open.** The PC's program was killed instead, with the cable left in: the board stayed in the loader and the next `make flash` loaded it. The cable has not been pulled |
| 6 | `dotnet.exe Faderunner.dll --flash` with a file that is not firmware, such as `build/loader/loader.bin` | "Nothing was sent." The firmware goes on running | Pass |
| 7 | Type `loader` on the console and load nothing. Then unplug and plug in | The loader while it is asked for; the firmware after the replug | First half pass. The replug was not done |
| 8 | With a fader connected and calibrated: `make flash` while the tray app is running and a fader is moving | The fader stops when the board leaves for the loader. After the load the tray app connects by itself and the fader goes where the app has it | **Not run** |
| 9 | On a USB-A port: `make recover HUB=1` once more, over the loader and firmware that are there | As row 1. This is the way a new loader gets in | Pass, twice |
| 10 | No board needed. `make -C firmware/stm32`, then `dotnet.exe build` in `app/`, then `dotnet.exe Faderunner.dll --carried` | The build says "Faderunner carries the firmware in ...". `--carried` names the firmware's version, its size and the protocol it speaks, and returns 0 | Pass: firmware 0.4.1, 67,724 bytes, protocol 3, from a build folder and from a published one |
| 11 | With the board on other firmware than the app carries, start the tray app and open the control window's App page. (With the same version on both, "Load a file…" and `firmware/stm32/build/faderunner.bin` run the same load in rows 12 to 14.) | "Connected", or "Not usable" where the board's firmware speaks another protocol than the app. "On the board" and "In this app" name the two versions, the line under them says which is newer or names the two protocols, and "Update the board" is there. Nothing loads until it is clicked | Pass: 0.3.2 on protocol 2 against 0.4.1 on protocol 3. "Not usable", both versions and both protocols named, the button there. Nothing loaded in the 25 s before the click |
| 12 | Click "Update the board" | The page counts the bytes in and fills a bar; LINK and FAULT take turns on the board. It ends "The board runs firmware" with the new version and two times, and the window's header says "Board connected" with that version, with the app not restarted. "Calibrate and tune" lists the calibration and settings unchanged. Write the two times down here | Pass, 0.3.2 to 0.4.1: "Loaded and started in 5.8 s, and answering the app 7.3 s after the click." The header said "Board connected", COM3, firmware 0.4.1. `show` on the console gave the same 34 lines before and after, and "Calibrate and tune" lists fader 1's ends as 12 and 2763 |
| 13 | The same with a fader connected and calibrated, clicked while that fader is moving to a volume changed in Windows | The fader stops when the board leaves for the loader. After the load the app connects by itself and the fader goes where the app has it | **Not run** |
| 14 | The same, and pull the USB cable when the bar is part way. Plug it in again | The page says the board went away in the middle of the load, and to plug it in. Plugged in, LINK and FAULT take turns; within a few seconds the page says "In its loader" and that the firmware in its flash is not whole, and offers to load. That load goes through as in row 12 | **Not run** |
| 15 | With the control window showing its App page: `make -C firmware/stm32 flash` in a terminal | Loads as in row 3: the app looking for a board in its loader does not get in its way. The window's header may say "Board in its loader" while it runs, and says "Board connected" after it | Pass: 5.8 s in all, 0.4.1 over 0.4.1, and the app had the board again 1.4 s after. The header went "No board", "Board in its loader", "Board not usable" for half a second, "Board connected". While it ran the page said the loader "could not be asked what it holds" because its port was taken, and that another program may be loading it |

Every result is from the tools' output, the console, the app's log and the
window's own text (*observed*); nobody watched the LEDs, so the LED part of
every row is open. In rows 11, 12 and 15 the window was read and its button
pressed through Windows' UI Automation, not by hand. The second board has had
none of this. Rows 13 and 14 have been run only against the pretend board of
`--demo` and the unit tests ([loader.md](loader.md#tests)).

If the board is ever found with LINK and FAULT taking turns and nobody asked for
the loader, the firmware's watchdog ended three starts in a row
([loader.md](loader.md#what-it-does-at-a-start)): `dotnet.exe Faderunner.dll
--flash` says so when it connects, and so does the control window's App page.

If row 1 ends with the firmware not on USB, tap RESET or unplug and plug in:
either is an ordinary start. If the board then shows LINK and FAULT taking
turns, the loader is running and found no firmware that checks out: run
`make flash`. If it shows nothing on USB at all, hold BOOT, tap RESET and
run row 1 again: the chip's own loader cannot be damaged by anything here.

## The app's link, nothing connected

Needs the firmware on the board and the app built
([firmware.md](firmware.md#console)). A fader that has not been calibrated tells
the app nothing, so nothing here can change a volume or a mute in Windows.

| Step | Pass | First board, 2026-12-21 |
|---|---|---|
| `dotnet Faderunner.dll --device 10`, tray app not running | The handshake line names protocol 3, the firmware and 5 channels; a `PONG` for every `PING`; ends `PASS`. LINK LED on while it runs, blinking again after it | Pass (*observed*). LED not reported |
| Start the tray app, `dotnet Faderunner.dll` | Its log (tray icon, "Open log") says "Device connected" with the firmware's name. LINK LED on. The console's `app` line says `connected`, `lines taken` rises, `refused` and `answers not sent` stay at 0 | Pass (*observed*). LED not reported |
| Start the tray app with the board unplugged or in its bootloader, then plug it in or tap RESET | The app connects by itself | Pass, from the bootloader (*observed*) |
| With the tray app connected, tap RESET on the board | The log shows the port closed, opened again and the device connected. The app is not restarted | RESET not tried. Through two cable moves and a load the app found the board again without a restart (*observed*) |
| Exit the tray app from its tray menu | LINK LED back to a slow blink at once; the console says `app gone` | Done by ending the app's process: `app gone` at once (*observed*). Not from the tray menu |

## One fader, then the rest

Bring the channels up one at a time. Make one fader cable pair, one display
cable and one button's two cables, as in [pcb.md](pcb.md#connectors-and-cables).
Motor pair twisted and kept apart from the signal cable. The commands are the
console's ([firmware.md](firmware.md#console)); `1` is the fader on channel 1.
The control window's "Calibrate and tune" page does the calibration and the
settings without typing; it has not been tried on a board.

| Test | How | Pass | Fader 1, 2026-12-21 |
|---|---|---|---|
| Fader signal cable only | Read `wiper V` and `touch` in the report while moving and touching the lever. The fader shows as `----` until it is calibrated | Wiper moves smoothly end to end, topping out near 2.2 V. Touch count drops when the lever is touched and not when the cable is | 0.000 V and 2.246 V at the stops; count about 650 at rest, 41 to 146 under a finger (*observed*). The cable was not touched |
| Motor cable | `cal 1`. It reports the two stop readings and which way the motor runs, and saves them. "NOT calibrated: the reading hardly moved" is a motor that did not move the fader: the cable, or too little drive (`set calduty 500`) or current (`set ilim 400`). Calibration cannot tell which end of the slot is the top: `move 1 0`, and if the fader goes to the top, `flip 1` and `save` | Calibration finds both ends and the motor's direction | Pass, at the 0.30 A limit (*observed*) |
| Current limit | `log 1` running, then `move 1 0`, `move 1 1000`. If a move is slow, `set ilim 400`; `save` keeps it | Full travel in 0.5 s or less (*provisional*). Record the limit, the running current and the stall current. With a multimeter in series and the fader held, read the current at the 0.40 A and 0.50 A settings and record how far off they are | Full travel in 0.16 s at 0.30 A. **No current measured** |
| Position noise | `log 1` with the fader held and `move 1 1000` pushing. The motor is cut after 150 ms; `set stallms 2000` gives 2 s of it | Noise after averaging is 1 % of travel or less, peak to peak (*provisional*). If not: a capacitor on the motor header's pads ([pcb.md](pcb.md#options-links-and-test-pads)) | **Not run** |
| Touch | The `touch` counts in the report, and `hand` in the `fader` line. `touchon` and `touchoff` are the thresholds. Then drive back and forth for 60 s untouched | Touch seen within 50 ms, release within 100 ms, no false touch in the 60 s. If not: a capacitor on the motor header's pads, then an MPR121 board on the touch header (the same table in pcb.md) | Seen and released with the motor idle (*observed*). **Not timed; the 60 s not run** |
| Closed loop | `move 1 LEVEL` and `log 1`: 0→100 %, 100→0 %, and 10 % steps. The gains are `kp`, `ki`, `kd` | Settles within 1 % in 0.5 s or less (*provisional*); silent and zero drive at rest; no hunting | Full travel in 0.16 s, at rest within 0.4 % of the target, no hunting over nine moves (*observed*). 10 % steps not run; nobody listened at rest |
| Touch readings during a move | `touchtest 1`, hands off, then with a finger riding along ([firmware.md](firmware.md#reading-touch-during-a-move)) | Hands off, no count under the touch limit; with a finger, counts under it | Hands off: pass on all five, no count under the limit, 2026-12-24 (*observed*). **With a finger: not run** |
| A click under the hand | `click 1 500`, then the lever through half way with a finger on it, both ways; then resting on the point; then `click 1 every 100`. The steps and the numbers to change are in [firmware.md](firmware.md#trying-a-click). Needs firmware 0.4.1 | One pulse felt at each crossing and none while resting on a point; the app's level and the display follow the hand as with no click; no FAULT, no reset. Whether it is worth building is the owner's call | **Not tried on the board** |
| Hand on a fader at rest | Take hold and drag it | The motor lets go and the fader follows the hand | Pass: dragged from 1000 to 668, and it stayed (*observed*) |
| Hand on a moving fader | Grab it part way through a move | Motor off within 50 ms; no fight. **This firmware cannot meet it:** no touch is read while a motor moves. A fader that a hand stops is cut after 150 ms (`stallms`) and shows `CUT`; a hand that rides along is felt when the move ends ([design.md](design.md#open-items)) | Cannot pass yet |
| Rail on USB, on a 3 A port | Meter on the 12 V rail pad during a move | The move completes; the rail does not fall below 11 V (*provisional*); nothing resets | Every move was on USB and nothing reset (*observed*). **Rail not measured** |
| Display | Plug it in: it is found within a second and listed in `displays`. If another make of module shows a shifted or scrambled picture, `set oled 1` is for an SSD1306. A name and a level need the app connected with something on that channel | Name, level and meter are right, with no corruption while the motor runs | All five found and lit, as SH1106 (owner, *stated*). In the bezel, pins towards the faders, the no-app scene is right on all five with firmware 0.3.2, which turns the picture half a turn for it (owner, *stated*, 2026-12-22). **No other screen has been looked at** |
| Button and LED | `buttons` in the report shows the pin. The LED needs the app: it lights while that channel is muted | The press and the release are each seen once; the LED follows the mute | The press toggles the mute in Windows and the LED follows (owner, *stated*). The console was not watched for it |

## One channel with the app

Needs the fader calibrated: until then the firmware does not drive it and tells
the app nothing about it.

| Test | Pass |
|---|---|
| Move the fader | Windows volume follows with no visible lag |
| Change the volume in Windows | Fader moves to it and stops silent |
| Hold the fader while Windows changes | Fader does not fight; on release Windows takes the fader's level |
| Reassign the slot | Name changes; fader drives to the new program's level |
| Unplug and replug USB; sleep and wake the PC | Recovers without a restart |
| Play a track with a long title in the program on the fader; pause it; play on; then the next track | The display shows artist and title under the name within half a second, and lights up for it. A line too wide for the display stands for 2 s, runs through it once and stands again, and can be read while it runs; the fader and the other displays do not stutter meanwhile. Paused, the line goes; playing again, it is back; the next track replaces it. An accented letter is drawn as one, and nothing is a row of question marks. With "Show what is playing on the displays" off on the window's "Lights and displays" page, the line goes and stays away |

Not run as a table. Seen in passing on 2026-12-21 (*observed*): the tray app
moved fader 1 to 0 with nothing on its channel and to 1000 with a program
there; a hand dragged it to 668 and the app's answer left it there; and the app
found the board again after a replug. Sleep and wake have not been tried. The
track row has not been run: the line has been seen only in `--demo`.

## A light on a fader

With made-up lights: the house has no part in it, and nothing goes to a
network. Needs firmware 0.4.0 or later on the board
(`make -C firmware/stm32 flash`), the fader calibrated, and the tray app
closed, because two cannot share the board.

```sh
dotnet.exe Faderunner.dll --demo-lights
```

It opens the control window with "Couch lamp" on fader 1 and settings of its
own; the Faders page puts it, or another of the seven lights, on any fader.
The lights answer 0.12 s after a command. Like a plain start it gives the other
faders to the programs that play, and a hand on those changes real volumes.

| Test | Pass |
|---|---|
| Look at the light's display | "Couch lamp", 59 %, a lit bulb at the top right, and no meter under it. The fader drives to 59 % |
| Look at the master's display | A speaker at the top right. "Master fader: output / microphone" in the tray menu: a microphone |
| Press the light's button | "Off" in a lit band, with a bulb that is not lit, and the button's light goes out. The lever stays. Press again: on at 59 %, and the button is lit |
| Move the lever | The percentage follows the hand. Let go: the lever stays where it was left, and does not twitch a second later |
| Pull the lever to the bottom | "Off". The lever stays at the bottom |
| Push it up from the bottom | On, at that brightness |
| With the light off, rest a finger on the lever and take it away | It stays off |
| Give the fader "Hall ceiling", which cannot dim | The lever rests at the top. Below the middle it is off and above it on; let go and it runs to that end |
| Leave it alone for 10 s | The display dims to the name and the level, or the name and "Off". It never shows a meter |

Not run. With a real light the table is in
[home-assistant.md](home-assistant.md#to-measure-with-a-real-light).

## The MIDI port

Needs firmware 0.5.0 on the board and the app that carries it, and
[MIDI-OX](http://www.midiox.com/) or another program that shows and sends MIDI. The
board on the workstation's USB-C port.

"So far" was run on 2026-12-26 on the first board (*observed*), with the tray app closed,
by a script that opens the MIDI port through Windows' old MIDI API and speaks the
app's protocol on the serial port. The board leaves the link after 6 s without a
`PING`, and MIDI lines sent to it after that are lost: a script has to send one.

| Step | Pass | So far |
|---|---|---|
| Load 0.5.0 from the control window's App page | It loads, and the page then says firmware 0.5.0 | Not from the App page. `make flash` loaded it over 0.4.3 in 6.3 s |
| Look in Device Manager and in MIDI-OX's lists | A MIDI input and a MIDI output, with nothing installed. Write down what they are called: the descriptor says "faderunner" | Pass: "faderunner", one input and one output, with Windows' own driver. Not looked at in MIDI-OX |
| Look at the two serial ports | Both are still there, and `--console` and the tray app each find their own | Pass: the same COM numbers as before, and the app connects |
| Unplug and replug the board 20 times, with `--device 3` each time | PASS 20 times of 20 | The cable not pulled. The app's port opened and answered 20 times of 20, and `--device 2` passed after each of 4 loads |
| `make -C firmware/stm32 flash`, from the firmware with the MIDI port | It loads as before, in about 6 s | Pass: 4 of 4, 7.2 s each |
| Tray app closed: `--device 60`, and send `90 10 7F` from MIDI-OX | "Board says: MIDI,90107F" | Pass, by the script |
| The same with a SysEx of 120 bytes | Its bytes in order, over three lines or more, none missing | Pass. Also 5,310 bytes without a pause, 30 changes of bank, in 1.4 s: none lost |
| Tray app running, mode Controls, MIDI-OX on the board's input: move fader 1 from end to end, press its button twice | `BF 14` with values from `00` to `7F`, none twice in a row; then `BF 19 7F` and `BF 19 00` | Not run |
| Rest a finger on the lever in the middle for 10 s | At most one more message | Not run |
| Mode DAW: send `F0 00 00 66 14 12 00 48 65 6C 6C 6F F7`, then `E0 00 40` | Fader 1's display says "Hello", and the fader drives to the middle | Not run |
| Send `F0 00 00 66 14 12 38 2D 33 2E 30 64 42 F7`, then `90 10 7F` | "-3.0dB" in place of a percentage; then "Muted" and the button's light | Not run |
| Touch fader 1, move it, let go | `90 68 7F`, then `E0` messages, then `90 68 00`. The lever does not twitch | Not run |
| Press the master's button, then hold it | Four times `90 31 7F 90 31 00`, then four times `90 30 7F 90 30 00` | Not run |
| Mode Controls: look at a display, and press its button | The name and a percentage, no meter; "On" while the button is on | Not run |
| Tray app closed, MIDI-OX still sending | MIDI-OX is not held up | 300 messages took 6.1 s, the longest 41 ms. Not held up, but slower than with the app's port open; the reason is not known |
| Console, with MIDI flowing both ways for a minute | `lines dropped 0`, `refused 0`, and the control tick under 450 µs of each 1000 (*provisional*) | Not run. With no MIDI flowing the control tick takes 377 µs at most |

From the app to a program, 200 messages, 40 of them SysEx of 42 bytes: all arrived whole and
in order (*observed*, 2026-12-26).

## All five channels

Run on 2026-12-24 without the tray app, by the console and by a script that
speaks the app's protocol (*observed* unless marked):

| What | Result |
|---|---|
| `cal` and `move` on each | All five calibrate and make full travel both ways, again with the case closed |
| Touch and release on each, motors idle | Each felt on its own channel, none on another |
| A slide by hand, end to end in one hold | 0 to 1000 on all five before the case was closed. Faders 1 and M each showed one release more than expected: a second grab or a dropout, not known which. In the closed case each followed the hand over part of its travel, and the owner takes the rest as fine (*stated*) |
| Each button and its LED | The press is seen on the right channel. The owner pressed each as its LED blinked. In the closed case button 2 was pressed twice while 1 was the one told to blink, not explained |
| Displays | All five found, and showing the no-app scene (*stated*). Names, meters, a long title and "Muted" were sent to them; how they looked was not reported |

The table below needs the app and has not been run.

| Test | Pass |
|---|---|
| On USB, connect with all five far from their targets | Faders move one at a time; nothing resets |
| Touch one fader while the others move | Only that motor stops; no false touch on the others. This firmware reads no touch until the motors are still |
| All five displays | Each shows its own channel; none mirrors another |
| Press each mute button | That program mutes in Windows, its LED lights and the display shows it; a second press unmutes. A press during a display redraw is not lost |
| Hold a fader's button, press through the choices, hold on another one | The light pulses, the display names each choice and the lever stands still. On the second hold the fader takes it and drives to its level |
| Hold a fader's button, then leave it for 10 s | The display goes back and nothing has changed |
| Mute a program in the Windows mixer | Its LED lights without a button press |
| An hour of normal use | No missed or false touches, no drift |

## Barrel supply

Not run. Only if you use the optional barrel jack. Read
[pcb.md](pcb.md#automatic-switch-to-the-barrel-jack) first: the wrong supply,
a 5 V adapter above all, can damage the board.

| Step | Pass |
|---|---|
| Plug in the supply with USB connected and the boost running | Rail goes to the supply's voltage less about 0.4 V. Enable pad reads 0 V. Nothing resets |
| Unplug it | Rail returns to about 12.5 V within a second |
| Supply only, USB unplugged | 12V LED on, nothing else. No part warm |
| Unplug it with a fader moving, then restore it | The controller does not reset. On a port that offers 1.5 A or more the boost takes over and hands back; a fader in motion may pause, then resume |
| Command all five faders end to end at once, repeatedly | Every fader arrives. The 12 V rail does not sag enough to upset the drivers and the controller does not reset. Record the peak current against the barrel polyfuse's 1.6 A |

## Commissioning

A normal working day with it on the desk:

- Every program that played audio got a fader and kept it.
- No fader moved by itself, buzzed at rest, or fought a hand.
- Each display dims when nothing changes, goes to the meter and the name while
  sound plays, and brightens on a touch.
- The app starts with Windows ([design.md](design.md#control-window)) and
  survives sleep, wake and a USB replug.
