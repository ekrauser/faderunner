---
title: faderunner MIDI mode
type: architecture
status: draft
---

# MIDI mode

**Status, 2026-12-26: both modes, the `MIDI` line and the board's MIDI port are
written and pass their tests on the PC.** Not tried yet: the port on a real board
and in Windows, and any real program. OBS is a plan only. A claim that did not
come from the maker's own document or code is marked *unverified*. What is still to
decide is at the [end](#to-decide).

In a MIDI mode the five faders leave the Windows mixer and work a music program: a DAW's
tracks, an amp simulator's knobs, an audio interface's mixer panel.

- **Two dedicated modes, switched from the PC.** "DAW" is a Mackie Control
  surface: four channel strips and a master. "Controls" is five plain MIDI
  controllers for a program that learns them.
- **The board becomes a USB MIDI port beside its two serial ports.** It carries
  the bytes between the program and the app and reads none of them, so the app
  still owns every name, level and mute
  ([design.md](design.md#who-owns-what)).
- **OBS does not go through MIDI.** OBS takes no MIDI without a plugin, and its
  own websocket sets and reports volume, mute and meters. OBS inputs are to become
  sources in the mixer mode, beside programs. None of that is written.

![DAW mode in the control window, with a made-up program](img/app/daw.png)

*DAW mode, with the made-up program of `--demo`: a hand is on fader 2, and track 3
is muted.*

## Setting it up

The board needs firmware 0.5.0 or later. The control window's MIDI page shows
whether the port is there and whether a program has been heard.

- **DAW:** in the program, add a control surface of the kind Mackie Control, with
  the board's port as its input and its output ([what each program calls
  it](#daws-mackie-control)). Do not use the port for anything else there. Then turn
  the switch in the control window to DAW.
- **Controls:** choose the board's port as a MIDI input in the program. Turn the
  switch to Controls, start the program's MIDI learn on a knob and move one lever.
- **A program that was running before the app** may show no tracks until it writes
  to the surface again: it does not know that nobody was listening. A step to other
  tracks makes it write, or a restart of the program.

## How it works

```text
 Windows PC                                          the board
┌─────────────────────────────┐                   ┌────────────────────────────┐
│ DAW, amp sim, mixer panel   │◄─ USB MIDI port ─►│ carries the bytes, unread  │
│                             │                   │             ▲              │
│ tray app                    │◄─ MIDI lines ─────┼─────────────┘              │
│  speaks Mackie Control      │   (USB serial)    │                            │
│  names, levels, mutes ──────┼─ SLOT, LVL, METER►│ faders, displays, LEDs     │
│                             │◄ TOUCH, POS, BTN ─┤ touch, buttons             │
└─────────────────────────────┘                   └────────────────────────────┘
```

A program sees a MIDI device; the board's USB name is "faderunner". What it
sends there comes out of the app's serial port as `MIDI` lines, and what the
app answers goes back the same way. Everything the faders, displays and LEDs
do is still said with the messages of [protocol.md](protocol.md).

## How the MIDI gets to a program

### The board is the port

The PC this was written on runs Windows 11 version 24H2 (read 2026-12-22). Microsoft's way for an app to make a MIDI port
never comes to that release, so the port is the board's. The other ways:

| Way | Why not |
|---|---|
| A port the app makes with Windows MIDI Services | The API needs Windows 11 25H2. Microsoft: "24H2 never gets the API." On 25H2 it is a preview that ships beside the app under terms that forbid shipping it below 25H2, and it is not on nuget.org. App-made ports locked up the MIDI service after the July 2026 update; the fix is for 25H2 and later |
| Windows' own loopback pair, opened through the old MIDI API | Windows on the workstation lists none, and the tools that make one are for 25H2 and later. Microsoft: the 24H2 service "is an older version that doesn't get fixes" |
| loopMIDI | "Free for private, non-commercial use", and not to be passed on. Its pages were last changed in 2020 and name Windows 7 to 10. Microsoft has an open bug with its ports under the Windows service |
| LoopBe1, LoopBe30 | LoopBe1 is one port, free for personal use only. LoopBe30 2.0 costs 19,90 € and is an add-on to the same Windows service |
| The firmware speaks Mackie Control itself | The board would hold a program's names, levels, mutes and bank: the assignment state the firmware is not to have |

A USB MIDI device needs none of that. Windows loads its own driver for it,
and a program opens it like any keyboard.

What the workstation's Windows has (read 2026-12-22): the Windows MIDI Service
(`MidiSrv.exe` 10.0.26100.9818), started on demand, with the old MIDI API routed
through it (`midi1` is `wdmaud2.drv` under `Drivers32`, and there is no
`UseLegacyMidi` value). No loopback endpoint, none of Microsoft's MIDI tools,
and no loopback driver.

### What it takes from the chip

| | Firmware 0.4.3 | 0.5.0, with the MIDI port | The chip has |
|---|---|---|---|
| Endpoint registers | 5 | 6 | 8 |
| Packet memory | 464 bytes | 592 bytes | 1024 bytes, 768 if CAN were in use |
| Flash | 68,344 bytes | 71,312 bytes | 112,640 bytes for the firmware |
| RAM, with 2 KB for the stack | 11,544 bytes | 12,000 bytes | 16,384 bytes |

- The chip's numbers are ST's (RM0091 Rev 10, p. 868). The firmware does not
  use CAN.
- The firmware's numbers are counted from `usb.c` and TinyUSB 0.21.0's driver
  (`dcd_stm32_fsdev.c`): 64 bytes of buffer table, two 64-byte buffers for the
  control endpoint, and 8 + 64 + 64 for each serial port. A MIDI port is one
  more pair of 64-byte bulk endpoints.
- `usb.c` checks both at compile time: a layout that does not fit does not build.
- The MIDI class is TinyUSB's. The loader is built without it.

### What Windows needs

Nothing to install.

- Windows loads its own drivers by class: the parent driver for a device with
  several functions "automatically, without the help of a vendor-supplied INF
  file", `usbaudio.sys` ("USB Audio Device") for a MIDI 1.0 port, and its
  serial driver for the two serial ports, as it does now.
- **The MIDI port needs an interface association descriptor of its own.** The
  two serial ports already have one each, and Microsoft says: "The operating
  system does not group audio class interfaces in a special way if an interface
  association descriptor (IAD) is present in device firmware." TinyUSB's
  `TUD_MIDI_DESCRIPTOR` has none, so `usb.c` puts one in front of it.
  Its class, subclass and protocol are those of the first interface in it
  (01, 01, 00), as Microsoft asks.
- The MIDI interfaces are the last, 4 and 5. The app's port is USB interface 0 and the
  console interface 2, which is what the app finds them by
  ([firmware.md](firmware.md#rules-that-keep-it-working)).
- With the Windows MIDI Service in use, as on the workstation, several programs
  can open the port at once. In Windows' legacy MIDI mode only one can.
- The loader is another USB device and does not change
  ([loader.md](loader.md)).

### What it does to the split

Nothing, as long as the firmware stays a carrier. These join the firmware's
rules:

- **The firmware reads none of the bytes and keeps nothing about them.** It
  does not know a fader message from a display message.
- **With no app connected, bytes from a program are thrown away,** so a program
  is never held up by a board with no app. With the app connected and its
  buffer full, the program is made to wait, as on the serial ports.
- **A line from the app goes to the program whole or not at all.**
- **Nothing a program sends is ever sent back to it.** RME's TotalMix FX
  switches its MIDI off when it hears its own note come back.

A program that has the port open while the app is not running talks to nobody.

## What each kind of program speaks

### DAWs: Mackie Control

The byte tables are in Apple's manual for the Logic Control (2004), Appendix
B. It calls the Mackie Control "similar to the Logic Control in hardware". No
document from Mackie was found; REAPER's code for the Mackie Control uses the
same messages. All numbers are hexadecimal.

| What | How it travels |
|---|---|
| Fader, both ways | Pitch bend, one MIDI channel per fader: `E0` to `E7` for strips 1 to 8, `E8` for the master. 14 bits are sent; "only the high 10 of the 14 transmitted bits are required" |
| Touch | Note `68` to `6F` for the strips, `70` for the master: velocity `7F` touched, `00` let go |
| Channel buttons | Notes `00`–`07` record-ready, `08`–`0F` solo, `10`–`17` mute, `18`–`1F` select: `7F` down, `00` up |
| Button lights | The same note, from the program: `7F` on, `00` off, `01` flashing |
| Names | SysEx `F0 00 00 66 <model> 12 <offset> <text> F7` writes into a display of 2 rows of 56 characters, 7 to a strip. The upper row holds track names, the lower one the value or parameter the program is showing |
| Meters | Channel pressure `D0 <sl>`: `s` is the strip, `0` to `7`, and `l` the level, `0` to `C` for 0 to 100 %. Strips only, one bar each. The program sends peaks and the surface lets them fall, a full bar in 1.8 s |
| Banks | Notes `2E` and `2F` move the program's eight strips by a bank, `30` and `31` by one channel |
| Keeping alive | Nothing. A surface is online until it is told "go offline" |

- `<model>` is `10` in the manual. REAPER's published surface code sends `14`.
  The app takes both.
- **A program can ask who is there** (`F0 00 00 66 <model> 00 F7`, then a
  challenge and a reply). REAPER does not ask. Cakewalk asks only if its
  "Disable handshake" box is cleared. Logic finds a surface by itself.
  Microsoft's own Mackie Control app does not answer and says "add it by
  hand". The app answers nothing.
- **Position is sent only under a hand,** which is the surface's own rule too:
  the manual has a setting for it. A lever at rest sends nothing.
- **A program may send a move back while the hand is still on the lever.**
  REAPER's code does. The board already ignores a level for a touched fader,
  and a level sent as 14 bits comes back as the same level, so the lever should
  not twitch when it is let go.

**Four strips and a master on a protocol of eight.** The program always sends
eight strips. The app shows the first four and the master and ignores strips 5
to 8. A bank step of eight would skip four tracks, so the app steps by one,
four times. The makers of small surfaces do the same: Behringer's one-fader
X-Touch One and PreSonus's one-fader FaderPort both step one channel at a time
in Mackie Control mode. No four-fader Mackie Control unit was found to copy.

**HUI is not planned.** Only Pro Tools needs it: Avid's reference guide lists
"HUI" among its MIDI controller types and names Mackie Control nowhere. No
maker's document of HUI was found. What is known comes from one
reverse-engineered document (*unverified*), and it has a ping that the surface
has to answer. The board's port carries HUI as it carries anything, so adding
it later changes only the app.

| Program | Takes a Mackie Control surface as | From |
|---|---|---|
| REAPER | "Mackie Control Universal", under Preferences, Control/OSC/Web | Its user guide 7.86 and Cockos's published surface code |
| Cubase, Nuendo | "Mackie Control", in Studio Setup. Also "Mackie HUI" | Steinberg's *Remote Control Devices* |
| Fender Studio Pro, which was Studio One | "Mackie Control", under Options, External Devices | Its manual |
| Bitwig Studio | "Mackie Control", in its controller list | Bitwig's list of supported controllers |
| FL Studio | "Mackie Control Universal" | Its manual's list of control surfaces |
| Ableton Live | A "MackieControl" control surface script. Its manual does not describe it | Live 11's release notes |
| Cakewalk Sonar | "Mackie Control Universal", with "Disable handshake" ticked by default | Cakewalk's published surface code |
| Pro Tools | Not at all: HUI or EUCON | Avid's reference guide 2026.4 |

REAPER's dialog has a "Size tweak" field marked "leave at 9 unless you know
what you're doing". In its code a size under 9 stops the master fader's
feedback. Leave it at 9.

### Amp sims run standalone

A control is bound by "learn": click the knob on screen, move a lever, and the
program remembers the message. Nothing comes back.

| Program | Learns | Sends anything back | From |
|---|---|---|---|
| AmpliTube 5 | "MIDI Control Change and Program Changes messages only". Standalone, it is told which MIDI input to read | Its manual never mentions MIDI out | IK's manual, read from a copy on a manuals site: IK's own site refused the download |
| Guitar Rig | Control change: "Learn MIDI Control" on a right-click. MIDI inputs are chosen in the standalone program only | Its MIDI settings hold a channel and inputs, nothing outgoing | NI's manual for Guitar Rig 7. The workstation has 6.0.4 |
| Neural DSP plugins | Control change, program change and notes: "Enable MIDI Learn" on a right-click. Standalone has a "MIDI Input Devices" list | No output is mentioned | Neural DSP's guide |
| TONEX | *Unverified*: no manual for the PC program could be read | | |
| Helix Native | A plugin only: asked about a standalone program, Line 6 answers "Not at launch", and it lists a host DAW as required | | Line 6's FAQ |

### Interface mixer panels

| Panel | MIDI control | From |
|---|---|---|
| RME TotalMix FX | Mackie Control: faders, mutes, solos, the master on the main out, track names, level meters, and a step of one channel. Also plain control changes and OSC | RME's manual |
| MOTU CueMix FX, for the older FireWire and USB units | Mackie Control and HUI | MOTU's manual |
| Focusrite Control 2 | A fixed table of controller numbers, no learn | Focusrite's release note. The table itself could not be read: *unverified* |
| Universal Audio Console | None for its faders | *Unverified*: UA's help pages refused the download |
| MOTU CueMix 5, Audient iD | Their manuals do not mention any | |

TotalMix FX and CueMix FX work with the DAW mode as it is. Focusrite Control 2
would take the Controls mode set to its numbers. No mixer panel has been tried.

## OBS

Nothing in this section is written.

**OBS inputs go on faders through OBS's websocket, not through MIDI.**

OBS Studio has no MIDI of its own: its source at 33.0.3, the current release,
holds no MIDI code, and the attempts to add it were closed unmerged. OBS
31.1.1 carries obs-websocket 5.6.2.

| | OBS's websocket | MIDI through a plugin |
|---|---|---|
| In OBS | Built in since OBS 28. Switched on in its settings window, under OBS's Tools menu | obs-midi-mg 3.1.5: GPL-2.0, one author who writes "this does not mean that I am back permanently", built against OBS 31.1.1, with an unanswered report of a crash on OBS 32.2.2 |
| Volume and mute, both ways | `SetInputVolume`, `SetInputMute`, and the events `InputVolumeChanged`, `InputMuteStateChanged` | One binding made by hand in the plugin for each input, each control and each direction |
| Which inputs there are, and their names | `GetInputList`, and events when one is added, removed or renamed | Not sent: a controller message is a number |
| Level meters | `InputVolumeMeters`, every 50 ms | Not among the plugin's actions for a source |
| Needs | A password, and nothing on the board | The board's MIDI port and the Controls mode |

**In the mixer mode, beside programs.** An OBS input has a name, a level, a mute
and a meter, which is what a source is
([design.md](design.md#sources-and-modes)).

- What a stream needs on faders is mostly programs, which the mixer has
  already, and one or two OBS inputs such as the microphone.
- The websocket has no master volume to put on a dedicated mode's fifth
  fader.
- A fader is given an OBS input on the Faders page, as it is given
  "Microphone". An input never takes a fader by itself.
- `config.json` keeps it by name: `"faders": {"4": "obs:Mic/Aux"}`. A rename
  in OBS is followed while the app is connected.
- With OBS closed, or the input gone, the fader is empty.

What the app does with it:

- **The lever follows OBS's own slider law,** so it stands where the slider on
  screen does: 0 dB at the top, off at the bottom, dB = 6 − 102 × 17^(−p) for a
  position p from 0 to 1 (`OBS_FADER_LOG` in `libobs/obs-audio-controls.c`).
  The middle is −18.7 dB (worked out from that formula).
- **OBS reports a change back to the client that made it** (read in its
  source, not run). The app already drops a level the lever is at.
- **The server has to be switched on in OBS, with its password.** It listens on every
  network interface and has no setting for this PC only (read in its source),
  so the password stays on.
- **The password** is typed into the app once and kept with Windows' own
  encryption for the signed-in user (DPAPI) under `%LOCALAPPDATA%\Faderunner`,
  not in `config.json`, the log or git.
- **No package is needed.** The protocol is JSON over a WebSocket, which .NET
  has.

## In the app

### The two modes

Both are dedicated modes: each takes all five faders while it is on, and the
mixer goes on out of sight.

| | DAW | Controls |
|---|---|---|
| Faders 1 to 4 | The program's strips 1 to 4 | Controllers 1 to 4 |
| Master fader | The program's master fader | Controller 5 |
| Name on the display | The 7 characters the program writes for the strip. "Master" on the master | The name given on the MIDI page |
| Value | The 7 characters under the name, whatever the program writes there, in place of the percentage. None on the master | The percentage of the lever's travel |
| Meter | The strip's bar. None on the master: the protocol has none | None |
| Button, short press | Mute on that strip: the note's press and release. The master's button: the next four tracks | On or off: sends the button's controller, `7F` or `00` |
| Button, long press | Nothing on a strip. The master's button: the four tracks before | Nothing |
| Button light | Lit while the program says the strip is muted, whoever muted it. Flashing shows as lit | Lit while on |
| Touch | Sent to the program | Not sent |
| With no board, or a board without a MIDI port | Cannot be chosen | Cannot be chosen |

- **The Controls mode sends on MIDI channel 16:** controllers 20 to 24 for the
  levers and 25 to 29 for the buttons, all changeable on the MIDI page, as is the channel. A DAW that still has the
  port open as a Mackie Control hears them too, and the manual's tables use
  no message on channel 16.
- **An empty strip is an empty fader.** A strip the program has written no
  name for shows the empty-channel scene and its lever parks. The master is there
  once the program has sent anything a Mackie Control is sent.
- **After a step to other tracks a hand that is on a lever has to touch it
  again,** as whenever a fader changes hands
  ([protocol.md](protocol.md#behaviour)).
- **A fader dragged in the window** is touched and let go for the program too: from
  the first move until 0.3 s after the last.
- **A program that says "go offline" or resets the surface** leaves five empty
  faders. "Faders to minimum" and "all lights off" do what they say.
- **A level from the program is passed on at most 50 times a second for each
  fader,** and always the last one. The number is a guess until measured.

### Entering and leaving

- From the rotary switch in the control window
  ([design.md](design.md#control-window)) and from the tray menu, as for any
  mode. Nothing on the board changes the mode.
- **A mode that would not work cannot be chosen,** and says why: no board, or a
  board whose firmware has no MIDI port. If the board goes while a MIDI mode is
  on, the mode stays, its faders are empty, and the window says so.
- When the board goes, what the program had written is forgotten: its port went
  with it. What the five controllers were last set to is kept.
- **The port is there whenever the board is plugged in,** so a program can be
  set up once and left running. In every mode the app keeps up with what the
  program sends; entering the mode shows the names and levels as they then
  are, with nothing asked of the program.
- **Outside its mode the app sends the program nothing.** A hand on a fader in
  the mixer mode is not a touch in the DAW.
- Leaving shows the mixer as it then is.

### Level resolution

| Where | Steps | How the board's 0 to 1000 is carried |
|---|---|---|
| Mackie Control fader | 1024 used, of 16,384 sent | Level × 16.383, rounded. The way back gives the same level |
| A controller | 128 | Level × 0.127, rounded. A value changes only once the lever is more than half a step past the edge, so a held lever does not flicker between two values |
| OBS | Decibels | The slider law above. One level is 0.02 dB at the top and 0.3 dB at the bottom |

The board's level stays 0 to 1000. A Mackie Control fader uses 24 steps more
than that, and the lever's noise has not been measured.

### Where it is in the code

| Part | Where |
|---|---|
| A byte stream into messages, wherever it is cut | `Faderunner.Core/Midi/MidiReader.cs` |
| The Mackie Control: eight strips and a master, five of them on faders | `MackieSurface.cs` |
| The five controllers, and their settings | `ControlSurface.cs` |
| Both joined to the engine | `MidiModes.cs` |
| A made-up music program, for the tests and `--demo` | `PretendProgram.cs` |
| What a mode can do with a button, that it needs the board, and that a source is told of a hand | `Mixing/Sources.cs` |
| The MIDI page | `Faderunner.App/Ui/MidiPage.cs` |
| The USB descriptor and the port | `firmware/stm32/src/usb.c` |
| The bytes between the port and the `MIDI` lines | `firmware/stm32/src/main.c` |

There is no MIDI port in `Faderunner.Core`, so all of it is tested on the PC, with
the byte examples printed in the Logic Control manual among the tests
(`MidiTests.cs`).

Cockos's surface code is LGPL and Cakewalk's is MIT. Both were read for how
the programs behave. Copying from either goes in the PR that does it, as for
the GPL projects in `CLAUDE.md`.

### In the protocol

Protocol 4 has the `MIDI` line, in both directions, and two kinds of `SLOT`: a
track and a controller ([protocol.md](protocol.md)). A line carries up to 42
bytes. The app's messages are all shorter; a program's longer ones run over
several lines.

### The settings

In `config.json`, every key optional:

```json
"midi": {
  "channel": 16,
  "controls": {
    "1": { "name": "Drive", "lever": 20, "button": 25 },
    "5": { "name": "Output", "lever": 24, "button": 29 }
  }
}
```

Control 5 is on the master fader. The numbers are controller numbers, 0 to 119.

## What is left

| Step | Needs | Done when |
|---|---|---|
| 1. The MIDI port on the board | The board, with firmware 0.5.0 | The rows of [bench.md](bench.md#the-midi-port) pass |
| 2. One DAW in the DAW mode | Step 1 and the owner's choice of DAW | The list below is filled in for it, here |
| 3. One amp sim in the Controls mode | Step 1. AmpliTube 5 is the draft's choice | A knob is learned from a lever and follows it. What the program sends back, if anything, is written here |
| OBS 1. OBS inputs as sources, on a pretend OBS | Nothing | The tests pass. `--demo` shows an OBS input on a fader |
| OBS 2. The websocket and its settings page | OBS with its server switched on | A wrong password, OBS closed and OBS restarted each say what they are. The page lists the inputs |
| OBS 3. One input on a fader | OBS 2 | The OBS rows below are filled in, here |

The OBS steps and the MIDI steps share nothing but the source interface, and
either can go first. MIDI-OX is a way to look at the port.

### To measure with a real program

On the board:

- What is in [bench.md](bench.md#the-midi-port).
- The fullest burst a DAW sends, a change of bank: two rows of names, nine
  faders and the mutes. No byte lost: the MIDI page counts what came.

With a DAW:

- From moving a lever to the fader moving on screen, and from a fader moved on
  screen to the lever arriving.
- Whether the lever twitches when it is let go. This sets the source's
  `Settle` (`StripSettle` in `MackieSurface.cs`), which is a guess of 0.25 s.
- Five faders moved at once by automation or a change of bank. On USB power
  the levers move one at a time
  ([firmware.md](firmware.md)), so the last arrives late: how late.
- How many levels a second automation sends, against the cap of 50.
- Whether four steps of one channel move the program's strips by four.
- What the program writes into a 7-character name, and what it sends when a
  project closes or it exits, so that the strips can go empty.
- Whether it needs the handshake answered.

With an amp sim:

- Whether it learns from a lever on channel 16, and from a button.
- Whether a held lever makes the knob flicker. The lever's own noise is not
  measured yet ([design.md](design.md#open-items)).
- Whether it sends anything at all, on a knob turned on screen or a preset
  change.

With OBS:

- Whether the lever stands where OBS's slider does over the whole travel.
- Whether the app's own change comes back, and how late.
- Whether meters at 20 a second look right on a display made for 30.

## To decide

What is built follows the draft's choice on each of these, and each is easy to
change.

1. **Which programs first.** The draft takes REAPER for the DAW mode,
   because its surface code is published and it asks for no handshake, and
   AmpliTube 5 for the Controls mode. A mixer panel
   only if the interface is an RME or an older MOTU.
2. **The board becomes a USB MIDI device.** The draft takes it because it needs
   nothing from Windows but its own driver. It changes the USB layout that took
   work to make reliable on the USB-C port. The other course is to wait: move
   the workstation to Windows 11 25H2 or later and use Microsoft's API once it
   is out of preview, which Microsoft puts in 2027.
3. **OBS's websocket server switched on.** It listens on the
   network, behind its password.
4. **A fader given an OBS input, while OBS is closed:** empty, or back to
   programs? The draft leaves it empty, as the [Home Assistant plan](home-assistant.md)
   does for a light that is away.
5. **The buttons in the DAW mode** (`OnPressed` in `MackieSurface.cs`). The draft: mute on a strip, and the
   master's button steps four tracks on, or back on a long press. A strip's
   long press is free: solo and record-ready are the candidates.
6. **Whether a mode may come on by itself,** when a chosen program comes to the
   front. The draft says no: a fader that changes meaning under a hand is the
   failure this design avoids.
7. **Pro Tools.** It needs HUI, for which no maker's document was found. Only
   if it is wanted.

## Sources

Read 2026-12-22, and Microsoft's on interface association descriptors again on
2026-12-26.

The chip and the firmware:

- ST, RM0091 Rev 10, section 30, p. 868:
  <https://www.st.com/resource/en/reference_manual/rm0091-stm32f0x1stm32f0x2stm32f0x8-advanced-armbased-32bit-mcus-stmicroelectronics.pdf>
- TinyUSB 0.21.0, `src/portable/st/stm32_fsdev/dcd_stm32_fsdev.c`,
  `src/common/tusb_mcu.h`, `src/device/usbd.h`:
  <https://github.com/hathach/tinyusb/tree/0.21.0>

Windows:

- Which Windows gets the MIDI API:
  <https://microsoft.github.io/MIDI/kb/minimum-requirements/>
- The terms for shipping the preview API, and where the package is:
  <https://github.com/microsoft/MIDI/releases/tag/inbox-preview-11>
- App-made ports locking up the service, and 24H2 getting no fix:
  <https://github.com/microsoft/MIDI/issues/1386>
- The old and the legacy MIDI modes, and how to tell which is on:
  <https://microsoft.github.io/MIDI/kb/how-to-change-api-mode/>
- The two USB MIDI drivers:
  <https://microsoft.github.io/MIDI/kb/how-to-switch-between-class-drivers/>
- Several programs on one port:
  <https://blogs.windows.com/windowsexperience/2026/02/17/making-music-with-midi-just-got-a-real-boost-in-windows-11/>
- Interface association descriptors and audio interfaces, and no INF for a
  device with several functions:
  <https://learn.microsoft.com/windows-hardware/drivers/usbcon/support-for-interface-collections>,
  and what goes in one:
  <https://learn.microsoft.com/windows-hardware/drivers/usbcon/usb-interface-association-descriptor>
- The audio driver that serves MIDI ports:
  <https://learn.microsoft.com/windows-hardware/drivers/audio/usb-audio-class-system-driver--usbaudio-sys->
- Microsoft's Mackie Control app, over a loopback pair:
  <https://microsoft.github.io/MIDI/kb/midi-glass-mackie-control/>
- The open bug with loopMIDI's ports: <https://github.com/microsoft/MIDI/issues/1275>
- loopMIDI: <https://www.tobias-erichsen.de/software.html>. LoopBe:
  <https://www.nerds.de/en/loopbe1.html>, <https://www.nerds.de/en/loopbe30.html>

Mackie Control and HUI:

- Apple, *Logic 7 Dedicated Control Surface Support* (2004), Appendix B, pp.
  169 to 185, from a reseller's copy:
  <https://www.fullcompass.com/common/files/4705-LogicControlManual.pdf>
- Cockos, REAPER's surface code (LGPL), `csurf_mcu.cpp`:
  <https://github.com/justinfrankel/reaper-sdk/tree/main/reaper-plugins/reaper_csurf>
- Cakewalk's surface code (MIT):
  <https://github.com/Cakewalk/Cakewalk-Control-Surface-SDK/tree/master/Surfaces/MackieControl>
- REAPER user guide 7.86, section 15.30:
  <https://www.reaper.fm/userguide/ReaperUserGuide786c.pdf>
- Steinberg, *Remote Control Devices*:
  <https://www.steinberg.help/api/khub/documents/UIC3PSMJBDrey~joXq4lsQ/content>
- Fender Studio Pro:
  <https://fenderstudiopromanual.fender.com/en/Content/Control_Link_Topics/Mackie_Control.htm>
- Bitwig:
  <https://bitwig.com/support/technical_support/which-controllers-are-supported-in-bitwig-studio-28>
- FL Studio:
  <https://www.image-line.com/fl-studio-learning/fl-studio-online-manual/html/automation_devices.htm>
- Ableton Live 11 release notes: <https://www.ableton.com/en/release-notes/live-11/>
- Avid, Pro Tools Reference Guide 2026.4, pp. 189, 190 and 1485:
  <https://resources.avid.com/SupportFiles/PT/Pro_Tools_Reference_Guide_2026.4.pdf>
- HUI, reverse-engineered (*unverified*): theageman, "MACKIE HUI MIDI
  protocol", 2010:
  <https://forum.bome.com/uploads/short-url/aX7AWqj6FpgMiEMQi0kACDDTSSi.pdf>
- Behringer X-Touch One quick start guide, from a reseller's copy:
  <https://www.adorama.com/col/productManuals/BEXTOUCHONE.pdf>
- PreSonus FaderPort owner's manual, from a reseller's copy:
  <https://img.audiomania.ru/data/presonus_faderport_v2.pdf>

Amp sims and mixer panels:

- AmpliTube 5 manual, pp. 78 and 79, a copy:
  <https://www.search-manual.com/upload/ik-multimedia-amplitube-max-total-bundle-of-guitar-amplifier-and-cabinet-emulation-software-358046-user-manual.pdf>
- Guitar Rig:
  <https://native-instruments.com/ni-tech-manuals/guitar-rig-manual/en/automation-and-midi-control>
- Neural DSP: <https://neuraldsp.com/getting-started/controlling-plugins-with-midi>
- Helix Native: <https://kb.line6.com/helix-native-faq>
- RME TotalMix FX: <https://docs.rme-audio.com/aoxm/850-1c_midi_remote_tmfx/>,
  <https://docs.rme-audio.com/aoxm/816-1c_settings/>
- MOTU CueMix FX, pp. 101 and 102:
  <https://cdn-data.motu.com/manuals/firewire-usb-audio/UltraLite-mk3_Hybrid_Win.pdf>
- Focusrite Control 2:
  <https://us.focusrite.com/articles/focusrite-control-2-updates-midi-control-auto-gain-improvements-and-more/>

OBS:

- The releases, and the source at 33.0.3:
  <https://github.com/obsproject/obs-studio/releases/tag/33.0.3>
- obs-websocket's protocol and its README, as in OBS 31.1.1:
  <https://github.com/obsproject/obs-websocket/blob/5.6.2/docs/generated/protocol.md>,
  <https://github.com/obsproject/obs-websocket/blob/5.6.2/README.md>
- The server's defaults and what it listens on: `src/Config.h` and
  `src/websocketserver/WebSocketServer.cpp` in the same repository
- The slider law: `libobs/obs-audio-controls.c` and
  `frontend/components/VolumeControl.cpp` in obs-studio
- The MIDI attempts: <https://github.com/obsproject/obs-studio/pull/1464>,
  <https://github.com/obsproject/obs-studio/pull/1423>
- obs-midi-mg: <https://github.com/nhielost/obs-midi-mg>
