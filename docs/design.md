---
title: faderunner design
type: architecture
status: draft
---

# faderunner design

Five motorized faders on the desk that mirror the Windows volume mixer: one
master and four applications, each with a small OLED display. Nothing depends
on it; unplugged, Windows behaves as before.

This page is what it has to do, how the parts fit together, how the app and the
firmware are meant to behave, and what is still open. The electrical design is
in [pcb.md](pcb.md), the firmware in [firmware.md](firmware.md), the case in
[enclosure.md](enclosure.md). Anything about the physical parts that did not
come from a measurement is marked *unverified*.

## Requirements

- Motorized faders that stay in sync with Windows in both directions: move the
  fader and Windows changes, change it in Windows and the fader moves.
- Five faders: a master and four programs. Programs are assigned to faders as
  they play audio, with no manual mapping.
- A monochrome OLED at each fader showing what it controls, with a VU-style
  level meter.
- Capacitive touch on the fader, so the motor lets go when a finger is on it.
- A momentary mute button per channel. Its LED is fully controllable by the PC
  and, left alone, shows the channel's mute.
- The master fader switches between the master volume and the microphone.
- Full-speed faders: the motors run at 9 V, not from USB 5 V.
- Everything works over one USB-C to USB-C cable on the PC's USB-C port: power,
  the app, the console and loading firmware (owner, 2026-12-22).

Not in the first build: more than one output device, Linux.

## Components

| Piece | Part | Role |
|---|---|---|
| Faders ×5 | Behringer MF100T (0701-ABV) | 100 mm motorized fader, 10 kΩ linear, touch pin |
| Controller board | STM32F072RBT6, five DRV8870 motor drivers, a 5 V to 12.5 V boost ([pcb.md](pcb.md)) | Position loop, touch, fader inputs, displays, buttons and their LEDs, USB |
| Displays ×5 | 1.3" monochrome OLED, 128×64, I²C | Name, level and level meter per channel |
| Mute buttons ×5 | DMWD illuminated momentary push buttons, 12–24 V LED | One per channel |
| Power | USB-C | 5 V for the logic, boosted on the board to one 12 V rail for the motors and the button LEDs. A barrel jack is an optional fallback ([pcb.md](pcb.md#automatic-switch-to-the-barrel-jack)) |
| Firmware | `firmware/` ([firmware.md](firmware.md)) | Runs on the board |
| Windows app | `app/`, a C# tray app on .NET 10 | Audio sessions, assignment, names |
| Enclosure | `enclosure/` ([enclosure.md](enclosure.md)) | Printed case, two plates, display bezel |

## How it fits together

```
 Windows PC                                 faderunner (the controller board)
┌──────────────────────────┐    USB     ┌───────────────────────────────────┐
│ app (tray)               │   serial   │ STM32F072                         │
│  Core Audio sessions     │            │                                   │
│  allocator: 4 slots ─────┼───────────►│ slot state: name, level, mute ────┼─────► 5 OLEDs, 5 button LEDs
│                          │            │ position loop ×5 ──► 5× DRV8870 ──┼─────► 5 motors
│                          │◄───────────┼─ touch, and position while touched│◄───── 5 wipers, 5 touch pins
│                          │◄───────────┼─ button presses and releases      │◄───── 5 buttons
└──────────────────────────┘            └───────────────────────────────────┘
                                                    ▲
                               12 V rail: a boost from USB-C
```

### Who owns what

- **The PC owns what each slot is and what its volume is.** The device keeps no
  assignment state. On connect, the app sends every slot's name and level.
- **The device owns touch.** While a fader is touched its motor is off and the
  device reports its position; the app writes that to Windows. While it is not
  touched, the fader follows the level the app sends and reports nothing.
- **Mute belongs to the PC, and so does what a button means.** The device
  reports each button going down and coming up. The app decides what that
  was: a short press toggles the mute in Windows and the new state is sent
  back; the device never toggles a mute by itself.
- **The LEDs belong to the PC.** Left alone, each LED shows the mute the app
  last sent. The app can give any LED another job (off, on, a blink, a pulse,
  a brightness); the device only keeps the time for the pattern. All are off
  when the app is not connected.
- **The meters are the PC's numbers and the device's motion.** The app sends
  bar lengths; the device makes them rise, fall and hold a peak.

That split is what stops the two directions from chasing each other. A fader
moved by its motor is never reported as input. On the PC side the app
remembers the level each fader is at and never sends a level the device
already has, so a volume it wrote because a fader moved does not come back as
a command. The messages themselves are in [protocol.md](protocol.md).

## The fader: Behringer MF100T

100 mm travel, a 10 kΩ linear track, a Mabuchi motor and a touch pin. Behringer
publishes no pinout, no dimensions and no motor voltage, so everything here is
measured or marked *unverified*. The dimensions are in
[enclosure.md](enclosure.md#the-fader).

### Pinout

Measured on one fader on 2026-12-21, with a multimeter and nothing connected.
The fader is seen with the lever up, the motor at the far end and the four
control pins at the near end, and the pins are counted left to right:

| Pin | Is | Reading |
|---|---|---|
| 1 | Pot track, the end at the motor end of the travel | 22 Ω to the wiper with the lever at the motor end |
| 2 | Touch | Continuity to the lever. Open to pins 1, 3 and 4 and to the metal frame |
| 3 | Pot track, the end at the pin end of the travel | 9.98 kΩ to pin 1, wherever the lever is |
| 4 | Wiper | 22 Ω at the motor end, 9.89 kΩ at the pin end, against pin 1 |

The motor's two pins are beside the motor.

### Touch

The lever is connected to pin 2 and to nothing else. On the board the count for
an untouched lever is about 650, and 41 to 146 with a finger on it (one fader,
2026-12-21, [firmware.md](firmware.md#on-the-board)). Touch reaches the finger
through the metal lever, so caps must be conductive.

### Motor

- **Resistance:** about 18 Ω across the motor pins of one fader, at rest
  (2026-12-21; one reading, and a brushed motor's reading moves with where the
  rotor stopped). At the 9 V drive cap that is about 0.5 A stalled.
- **Rated voltage, *unverified*:** taken as 9 V, which is what the firmware
  caps the drive at. A forum poster took a Mabuchi FF-050SB-0925 out of an
  MF60T, the 60 mm sibling: 9 V nominal, 5 to 11.5 V accepted. A Pelonis table
  for what looks like the same motor says 8 V nominal.
- **Not measured:** stall and running current.

## Windows app

A tray app in C# using NAudio's Core Audio wrappers. Volumes, mutes and
sessions are event-driven and nothing polls them. The level meters have no
events: Windows offers a peak value to read, so the app reads them on a timer.

- **Master:** the default render device's endpoint volume and mute, with its
  change callback. Follows a change of default device.
- **Microphone:** the default communications recording device's level and
  mute, through the same interface and callback. The master fader has two
  layers, the output device and the microphone, and shows one at a time.
    - A long press on the master's button changes the layer; so does the tray
      menu. The fader drives to the other layer's level, the display shows its
      name, the button and LED work its mute, and the LED blinks fast for
      0.75 s to confirm.
    - The layer stays until it is changed back. The app starts on the output.
    - With no recording device the long press does nothing. If the recording
      device goes away while the fader is on it, the fader goes back to the
      output.
    - A call program that adjusts the microphone level by itself moves the
      fader. That is the fader doing its job; the setting to stop it is in the
      call program.
- **Programs:** the audio sessions on that device. A session-created
  notification announces a new one; each session raises events for volume,
  mute, state (active, inactive, expired) and disconnect.
- **Grouping:** by executable. A browser or Discord opens several sessions;
  one fader sets all of them. The system sounds session is ignored.
- **Assignment:** four slots, sticky.
    - A program that starts playing takes the lowest free slot and keeps it
      for as long as it has a session.
    - A slot is freed when the program's last session expires or disconnects.
    - Slots never reshuffle. A fader that changes meaning under a hand is the
      failure this design avoids.
    - When all four are held and a fifth program starts, it takes the slot of
      the program that has been silent longest. A program that is playing, or
      pinned, is never evicted; if none can be evicted the newcomer waits.
    - The settings can pin an executable to a slot, keep it off the faders, or
      give a slot the output, the microphone, a light or nothing in place of
      programs ("[Files](#files)").
- **On reassignment** the app sends the new name and level; the fader drives
  to the new level. A finger that was on the fader, or on its button, when it
  changed hands was put there for the old program: the app ignores that
  fader's position until it is touched afresh, and drops the press
  ([protocol.md](protocol.md#behaviour)). The same holds when the master
  fader changes layer.
- **Buttons:** released within 0.5 s is a short press, acted on at the
  release: mute. Still down at 0.5 s is a long press, acted on then: the
  master's changes its layer, and any other starts choosing what the fader
  controls ([below](#choosing-with-the-button)).
- **Button LEDs:** lit while the channel is muted and dark otherwise, unless the
  settings say otherwise: a pattern and a brightness for a muted channel, and one
  for a channel that is not. A light has it the other way about: its button is
  lit while it is on, with the pattern set for a muted channel. Nothing is sent for an LED on the default, which the
  device does by itself. The engine can also take one LED over for a pattern, for
  a time or until told otherwise; the layer change uses this.
- **Level meters:** about 30 times a second the app reads the peak meter of
  the output device, of the microphone and of every playing session, and
  sends one `METER` line.
    - A program's bar is the loudest of its sessions. A muted channel's bar
      is zero. A light has no bar.
    - The scale is even in decibels: 0 is 48 dB below full scale, 100 is full
      scale.
    - The output device's meter reads the sound before the master volume
      (Microsoft's documentation, read 2026-12-20), so the app multiplies it
      by the master volume to show what is heard.
    - While a program plays in exclusive mode the output device's meter reads
      zero, unless the audio hardware has a meter of its own (the same
      documentation).
    - Nothing is sent while everything is silent, or with the meters switched off
      in the settings.
- **Names:** the one given in the settings, or else the executable's product
  description, falling back to its file name, shortened to fit the display.
- **Now playing:** the display under a program's fader shows the track that
  program is playing, as its second line ("[Now playing](#now-playing)").
- **Device link:** the first of the board's two USB serial ports
  ([firmware.md](firmware.md#console)). Reconnects by itself and sends full
  state after every connect.
    - The port is found by the board's USB ID in the Windows registry. No
      other serial device on the PC is opened to look for it.
    - With no board there the app looks once a second and says nothing.
    - A port that fails is closed and looked for again: an unplug, a board
      reset, a PC that slept. So is one that gives no `PONG` for 6 s.
    - Reading and writing have a thread each, apart from the audio thread. A
      board that stops taking data cannot hold the audio up: a write that
      takes over 1 s, or 256 messages waiting, closes the port.
    - Another program holding the port is logged once, and the app keeps
      trying.
    - `--test-window` puts a mock in the board's place and keeps the real audio
      and settings. `--demo` replaces those too. `--demo-lights` keeps the
      board and the audio, with made-up lights and settings of its own.
- **Arguments:** with none it is the tray app on the real board and settings,
  so the command line is checked before anything starts. An argument the app
  does not know, or an option of `--demo` or `--flash` without it, is refused:
  it prints `FAIL:` and what it does take, returns 2 and starts nothing. The
  list is `Arguments` in `Program.cs`.

Rules from Microsoft's documentation that the app has to follow (read
2026-12-13):

- Session notifications arrive only if COM is initialised as multithreaded
  (MTA) on a non-UI thread.
- New-session notifications are discarded until the app has called
  `IAudioSessionEnumerator::GetCount` once.
- The app keeps its own list of session controls and holds a reference to
  each; a released control stops delivering events.
- Event callbacks must not block, must not unregister themselves, and must not
  release the last reference to an audio object.

How the app meets them: one worker thread, created as a multithreaded
apartment, makes every audio call and runs the engine. Callbacks only queue
work onto it.

### Choosing with the button

What faders 1 to 4 control can be changed on the board, without the window.

1. Hold the fader's button for half a second. Its light pulses, and the display
   shows what the fader has, with "1/6  Hold to set" under it.
2. Press for the next choice. After the last comes the first.
3. Hold again to take the one shown. The fader drives to its level.

- Left alone for 10 s it ends, with nothing changed. So does holding on what
  the fader already has.
- The choices, in this order: every program with a sound session by name, the
  output, the microphone, each light that is there, "Programs", "Nothing".
  "Programs" gives the fader back to the ordinary rules and is left out while a
  program is on it.
- The rules in the settings hold. A program that is ignored or kept to another
  fader is not offered, and a fader kept for a program offers no other.
- A program is put on the fader as with "Fader now" on the Faders page: it
  stays until it closes, and changes places with one that was there. Anything
  else is written to the settings and stays for good.
- While choosing, the lever stands still and sets nothing, and there is no
  meter.
- The master's button keeps its own long press, which has two choices only.

It is all in the app (`MixerEngine.Picking.cs`): the board needs no new firmware.

### Control window

Double-clicking the tray icon, or "Open Faderunner" in its menu, opens it.
Closing it only hides it, and while it is hidden nothing in it runs.

![The Faders page](img/app/faders.png)

| Page | For |
|---|---|
| Live | The five channels as they are now |
| Faders | What each fader controls: programs, or the microphone, the output, a light or nothing in their place. Move a program to another fader now, or give it a rule: always on one fader, or never on one. The master's output or microphone |
| Lights and displays | What the button LEDs do while muted and while not, the meters, what is playing, the names on the displays |
| Calibrate and tune | Calibration and every setting of the firmware, over the board's console ([firmware.md](firmware.md#console)). It holds the console port while it is showing |
| Home Assistant | The MQTT broker's address, login and password, whether it is connected or what is wrong, and the lights Home Assistant offers ([home-assistant.md](home-assistant.md#the-apps-connection)) |
| MIDI | Whether the MIDI port is there and a program has been heard, how to set a program up, the tracks on the faders, and what the five controls send ([midi.md](midi.md)) |
| App | The board's connection, its firmware beside the firmware the app carries, "Update the board", the app's own version and "Update now", starting with Windows, the settings file, the log |

The pages are keys down the right side. Under them is a rotary switch for the
mode, which is in the tray menu too.

It is a machine: worn metal round one curved glass, and everything on the glass.
Pale is what is written, teal is what runs by itself, amber is what is chosen or
held, red is what is wrong.

- **Live** has a column for each fader: its level, its meter for the left and
  right channel, its number and its name. A column gets corner marks while its
  fader is touched. The ground behind them is made of the sound: each fader
  raises a ridge on the horizon, which comes towards the viewer over 6 s. The
  curve of the glass is on this page alone.
    - A column can be dragged, or pressed where it is to go: the volume is set
      and the motor follows. A press near its edge takes hold without moving it.
      A hand on the real fader wins, and the drag ends when something else comes
      onto the fader.
    - For 0.3 s after a drag the fader stays where the window put it, whatever
      Windows says (`MoveSettle`): its answers to the places passed on the way
      would pull it back.
    - The square under a column is the fader's button: a click mutes and unmutes,
      and switches a light. It is red as the button's own light is.
    - The curve moves what is seen and not where a click lands, so the page looks
      up what is behind the glass at the mouse (`TubeCurve.Behind`).
- **The mode switch** has a position for every mode there is, evenly round the
  knob, with the mode's name at its mark. The pointer and the amber name say which
  is on.
    - A click on a name or its mark goes there. A click on the knob, or a notch of
      the wheel, goes to the next. The knob can be turned with the mouse too, and
      goes to the nearest position when it is let go.
    - It stands at the mode the app is in, whatever changed it.
    - A mode that does not work now has a dim name, which says why under the
      mouse, and the knob goes past it.
    - For the keyboard and a screen reader it is a list. The arrow keys go to the
      next mode that works, and Enter goes on round.
    - With Windows' animations off it does not turn: it is there at once.
- **Faders** has everything that can be on a fader down the left, the five
  faders down the right, and a line between what is joined.
    - A line can be taken hold of anywhere and dragged to another fader, and a
      click on it chooses what it comes from. A fader that cannot take
      it goes dim, and Escape lets go. A program goes only where the mixer lets
      it ([Who owns what](#who-owns-what)).
    - A program that is kept on a fader takes its rule along. Any other stays
      until it closes, as with "Fader now".
    - Teal is automatic, white with a mark in the middle is set here, dashed is
      kept for something that is not there now, amber is what is chosen. A line
      glows with the sound on it.
    - The strip along the foot does all of this with buttons, and sets a
      program's rule.
    - While another mode is on, the page still shows what the faders have in the
      mixer, and says so.
- **Lights and displays** draws each light's pattern as a trace beside its lamp,
  the last 4 s. A click on the lamp is the next pattern. Turning up the
  brightness of a light whose pattern is Off sets it to On.
- **Calibrate and tune** draws each fader's travel on the scale its position is
  read on, 0 to 4095, with the two ends the board has learned and the lever.
- **Home Assistant** shows the app, the broker and Home Assistant as a chain that
  is broken where the connection is. A light's row is lit as far across as the
  light is bright. A click on it switches the light, and dragging across it dims
  it. If the light is on a fader the motor follows, and a hand on that fader wins.
- **App** joins the firmware in the app and the firmware on the board with a
  cable that fills while a load runs.
- It is dark whatever Windows' light or dark setting is.
- With Windows' animations switched off, the ground on Live stays flat.
- **Cost.** What stands still is kept as a picture; what moves is a kept picture
  that is only moved or dimmed. Read in the demo on 2026-12-26 in a Release
  build at 1200 x 800, one reading of 10 s each, as a share of one processor
  core: Live 5.9 %, Faders 2.4 %, Lights and displays 2.8 %, the other three 1.1
  to 1.7 %, the window hidden 1.0 %. Live reads about 7.5 % in its first 15 s.
  The graphics card is under 1 % on every page.
- Read the cost in processor cycles (`QueryProcessCycleTime`). The processor time
  Windows reports for a process misses short bursts of work: it gave 3.7 % for a
  window that takes 7.8 %.
- The colours of everything written or pressed are in `Ui/Theme.cs` and the
  controls in `Ui/Theme.xaml`. The metal is `Ui/Housing.cs`, the glass
  `Ui/Tube.cs`, the mode switch `Ui/ModeSwitch.cs`, the live page's columns `Ui/GlassStrip.cs` and its ground
  `Ui/Terrain.cs`. What the lines on the Faders page join, and where one may be
  dropped, is `Ui/FaderMap.cs`, apart from the drawing in `Ui/Wires.cs`.
- `Ui/Shaders/Tube.ps`, the curve, is compiled from `Tube.hlsl` by hand with the
  Windows SDK's `fxc.exe /T ps_2_0 /E main /O3`; the build does not do it. Model
  2.0 is the newest that WPF can also draw without a graphics card, as `--shots`
  does.

**Updating the board.** The app carries a firmware image, put there by its
build. The App page shows what the board runs beside what the app carries, says
which is newer, and loads the app's onto the board through the board's loader
at one click, with no terminal. It never loads by itself. It also names a board
that speaks another protocol version, and finds a board that is sitting in its
loader. How the image gets into a build, what the page offers and how a load
can end are in [loader.md](loader.md#the-pcs-side).

**Updating the app.** A release build looks for a newer release at the start and
every 3 hours, says so in a notification and the tray menu, and installs it at
one click. A version that does not start is taken out again
([releases.md](releases.md)).

**Starting with Windows** is an entry in the user's Run key. A copy on the WSL
share cannot be registered: the share may not be there at sign-in, and Windows
asks before it runs a program from one. Install the app in a folder on the PC and
switch it on in that copy (`README.md`).

### Sources and modes

A **source** is what a fader controls (`IFaderSource` in
`Faderunner.Core/Mixing/Sources.cs`): a program, the output device, the
microphone, a Home Assistant light. It has a name, a level, a mute and
optionally a meter, and takes a new level or mute. It says which of these
kinds it is. The MIDI modes add two: a music program's track and a MIDI
controller. For a light the level is its brightness, muted means off, and its
button is lit while it is on.

- **In the mixer mode** every fader has a source of its own, so sources of
  different kinds can sit side by side.
- **A dedicated mode** takes all five faders. The mixer goes on out of sight and
  is shown as it then is when the mode ends. There are two, DAW and Controls
  ([midi.md](midi.md)). A dedicated mode has the first say about every button, and
  can need the board: then it cannot be chosen without one.
- A source may answer late (`Settle`): for that long after a hand the fader stays
  where the hand left it, whatever the source reports.
- The mode is switched from the PC only.
- **Home Assistant lights** are sources beside the Windows ones
  ([home-assistant.md](home-assistant.md)). A fader given a light is that
  light's alone: while the light is away the fader is empty. The app's side
  and the board's are built and run on pretend lights: `--demo`, and
  `--demo-lights` on the board. The app talks MQTT over TLS to the house's
  Mosquitto broker, with no Home Assistant user and no token; that connection
  has been tried against a throwaway broker only. The house's side is not set
  up.

Planned on top of this, and not started: **OBS inputs** as sources in the mixer
mode ([midi.md](midi.md#obs)).

### Now playing

The display under a program's fader shows the track that program is playing, as
its second line. The app reads it from Windows' media sessions, the list the
media keys work from (`GlobalSystemMediaTransportControlsSessionManager`), and
only reads: it never plays, pauses or skips. A program has a session only if it
tells Windows about its playback; one that does not shows no track.

- The line is "Artist - Title", or the one of the two there is.
- It is there while the session is playing, and cleared when it is paused,
  stopped or gone.
- Programs only. The master's display never has one, nor does a fader that was
  given the output, the microphone or a light.
- A program with several sessions shows one that is playing: the one Windows
  calls current if it is among them, or else the first listed.
- The sessions are read again 0.25 s after Windows reports a change, so that a
  new title and its artist arrive together. The line is sent when it is
  different, and again after every `SLOT`, which clears it on the board
  ([protocol.md](protocol.md#behaviour)).
- `nowPlaying` in the settings ("[Files](#files)"), or the switch on the
  window's "Lights and displays" page, turns it off.

**Whose session it is.** A session names its program by an app ID and a fader
names its program by executable. Windows has no one call that joins the two, so
the app goes by what kind of ID it is (`AppIds.cs`):

| The ID is | Such as | The program is |
|---|---|---|
| An executable's name, with or without folders before it. A program that chose no ID gets this | `someplayer.exe` | That executable |
| A packaged app's, `Package!App` | The form of `Microsoft.WindowsTerminal_8wekyb3d8bbwe!App` | Every executable with a running process under that ID; Windows tells a process's ID. An app and its helpers share one, and the sound may come from any of them, so the line goes to whichever has a fader |
| Anything else: what the program chose | `308046B0AF4A39CB`, which is Firefox | What the Start menu entry with that ID starts. A program that sets its own ID has to put the same one on its shortcut, and no call gives another process's ID. Failing that, a running process whose name is the ID |

A session whose program is not found this way shows nothing: a program that
chose an ID and has no Start menu entry, for one.

**Characters.** The displays draw ASCII, U+00C0 to U+00FF and the ellipsis, and
a question mark for anything else (`firmware/stm32/src/fr_display.h`), so the
app turns the text into those first (`DisplayText.cs`):

- A letter with an accent the displays lack becomes its base letter, a ligature
  or a full-width form its plain letters, and a typographic quote or dash the
  plain one, which also takes fewer bytes.
- A run of letters with no such form, such as a word in another script, becomes
  one question mark. Nothing is transliterated.
- Other symbols, emoji among them, are left out.
- An artist or a title that would be question marks and nothing else is
  dropped, and with both dropped there is no line.

**Length.** At most 64 bytes ([protocol.md](protocol.md#pc-to-device)). A
longer line is cut and ends in an ellipsis; the artist is cut to 24 bytes
first, so the title keeps most of the room. The display runs a line that is too
wide for it through itself.

**The build.** The media sessions are Windows Runtime types, which a .NET
project gets by naming a Windows version in its target framework. The app names
Windows 10 1809, the first with them (`net10.0-windows10.0.17763.0` in
`Faderunner.App.csproj`). That adds a 24 MB library of Windows' types to the
build and to a published copy, and one package to the first restore. The build
folder keeps its name, `bin/Debug/net10.0-windows`, which the project file sets:
`make flash` and the docs look there. `Faderunner.App.Tests` references the app,
so its project names the same Windows version.

### Files

| File | Holds |
|---|---|
| `%APPDATA%\Faderunner\config.json` | The settings. Optional: every key may be left out |
| `%LOCALAPPDATA%\Faderunner\faderunner.log` | The log |
| `%LOCALAPPDATA%\Faderunner\broker-password.bin` | The MQTT broker's password, encrypted by Windows for the signed-in user. Written by the Home Assistant page and by nothing else |
| `%LOCALAPPDATA%\Faderunner\updates` | The last update's download and a copy of the version before it ([releases.md](releases.md#how-the-files-are-swapped)) |

The tray menu opens both, and the control window writes the first. It can be
edited by hand: "Read it again" on the App page takes it up without a restart.

```json
{
  "pins": { "discord.exe": 1 },
  "ignore": [ "someapp.exe" ],
  "faders": { "4": "microphone" },
  "names": { "vodka.exe": "Vodka", "output": "Desk" },
  "ledMuted": "on",
  "ledBrightness": 60,
  "ledLive": "off",
  "ledLiveBrightness": 20,
  "meters": true,
  "nowPlaying": true,
  "homeAssistant": { "broker": "broker.example", "port": 8883, "login": "faderunner" },
  "midi": { "channel": 16, "controls": { "1": { "name": "Drive", "lever": 20, "button": 25 } } }
}
```

| Key | What it does |
|---|---|
| `pins` | Gives a program a fader of its own, 1 to 4. Nothing else is put on it |
| `ignore` | Programs that never get a fader |
| `faders` | Gives a fader, 1 to 4, `output`, `microphone`, `nothing` or a light instead of programs. A light is named by its Home Assistant entity ID, `light.desk` |
| `names` | What the display shows, by executable, `output` or `microphone`. At most 24 bytes |
| `ledMuted`, `ledLive` | The button's light while the channel is muted, and while it is not: `on`, `off`, `slow`, `fast` or `pulse`. Defaults: `on` and `off`. For a light, `ledMuted` is while it is on and `ledLive` while it is off |
| `ledBrightness`, `ledLiveBrightness` | How bright, 0 to 100, for each. Default 100 |
| `meters` | `false` keeps the level meters off the displays |
| `nowPlaying` | `false` keeps what a program is playing off the displays |
| `homeAssistant` | The MQTT broker for lights: its `broker` address (left out or empty: no lights), `port` (8883 if left out) and `login`. Never a password |
| `midi` | What the Controls mode sends: its `channel`, 1 to 16, and for each of `controls` 1 to 5 its `name` and the controller numbers of its `lever` and `button` ([midi.md](midi.md#the-settings)). 5 is the master fader |

- Keys the app does not know are kept. A file it cannot read is never written to,
  and the App page says what is wrong with it.
- **Comments are lost when the app writes the file.** It first copies the old
  file to `config.with-comments.json` beside it.

### What Windows does

Observed on the workstation (Windows 11 build 26100, .NET 10, NAudio.Wasapi
2.2.1) with the app's `--selfcheck` (which moves the master volume 1 % for 0.3
s) on 2026-12-13 and `--probe` on 2026-12-20:

- Windows reports a write to a program's volume even when the value did not
  change, and reports it twice.
- Windows reports a write to the master volume only when the value changes.
- One reading of every meter (output, microphone, one playing program) takes
  0.1 to 0.4 ms. At 30 readings a second that is at most about 1 % of one
  processor core.
- The microphone's meter read 0.000 with no program recording.
- One playing program (`vodka.exe`) had no meter: Windows reported zero
  channels and a peak of 0.000 for it while the output device's meter read up
  to 0.7. A paused Firefox session reported two channels. The cause is not
  known. Such a program's fader shows no bar.

The media sessions, with `--probe` on 2026-12-22:

- Windows gives the app the list as it is, an ordinary desktop program with no
  package.
- Firefox's session has the ID `308046B0AF4A39CB`. The Start menu entry with
  that ID starts `firefox.exe`, which is the program its fader has.
- A program that chose no ID is listed under its executable's name. Seen with
  a test program that registered a silent session.
- A change of track, a pause and a session going were each in the app's
  reading 0.27 s later, of which 0.25 s is the app's own wait.
- One package ID covers several executables: Windows Terminal's is carried by
  `WindowsTerminal.exe` and `OpenConsole.exe`. Asking every process for its
  ID took about 3 ms.
- The Start menu's entries for `MSEdge`, `Chrome` and a Squirrel-installed
  program's ID each named the right executable.
- Not seen: a packaged player's session, or a Chromium browser's
  ("[Open items](#open-items)").

## Firmware

One STM32F072 does everything. What the firmware does, its settings and how to
load it are in [firmware.md](firmware.md); the rules the board's hardware
relies on are a table in [pcb.md](pcb.md#firmware-rules-the-hardware-relies-on).
The behaviour it is built to:

- **Position loop,** 1 kHz per fader: read the wiper, smooth it, PID to the
  target, drive the H-bridge at 24 kHz, above hearing. Inside a small band
  around the target the drive is zero, so a fader at rest draws nothing.
- **Fader position** is a 12-bit analog reading. The pots and the analog inputs
  share one filtered 3.3 V supply. The same input reads the fader whether a hand
  or the motor moved it, so its non-linearity cancels.
- **Touch:** the chip's touch controller, one pin per lever, with a baseline
  per lever. Touched means motor off at once.
- **Limits:** a cap on the drive (9 V on the 12 V rail), a current limit the
  firmware sets, and a ramp on each move. On USB the faders move one at a time.
- **Calibration:** per fader, the end-stop readings, the motor's direction and
  the pot's direction, found by driving to both ends and stored in flash.
- **Displays:** no display is ever dark, so that each shows it is connected. A
  static picture burns into an OLED, so it is dimmed once nothing has changed for
  a while, and a dimmed picture moves once a minute.
    - For 10 s after a change (assignment, level, mute, second line, a touch)
      and for as long as the fader is touched: name, level, meter and a
      drawn fader that stands where the real one does, bright. The level is as
      large as the name leaves room for, and always large under a hand. A muted
      channel shows a lit band with "Muted", and a light that is off the same
      band with "Off". A light has no meter.
    - After that, while sound is playing: a tall meter with the name beside it,
      dimmed.
    - A second line too long for the display runs through it.
    - After that, with no sound: name and level, dimmed.
    - A display carries a symbol for what the app says its channel holds: a
      speaker for the output, a microphone, a lit bulb for a light.
    - A fader that cannot be moved says why, for example "Not calibrated" or "No
      motor power". One being calibrated says so.
    - At start-up it shows a picture, then a moving scene until the app connects: a
      city at night in the rain with cars flying by. A channel with nothing on it
      has the same city on a dry night, slower, with fewer cars. Neither has any
      words. The picture comes in from the left when the app comes or goes.

| Normal | Playing, dimmed | Calibrating |
|---|---|---|
| ![](img/displays/label.png) | ![](img/displays/meter.png) | ![](img/displays/calibrating.png) |

| Start-up | No app | Empty channel |
|---|---|---|
| ![](img/displays/splash.png) | ![](img/displays/no-app.png) | ![](img/displays/empty.png) |

| A light | A light that is off |
|---|---|
| ![](img/displays/light.png) | ![](img/displays/light-off.png) |

- **Level meters:** the bars go up at once and down at a fixed rate, with a
  peak mark that holds for 1 s.
- **USB:** two serial ports in one USB device. The first is the app's
  ([protocol.md](protocol.md)); the second is a console for the bench.

The loop follows tttapa's Control-Surface-Motor-Fader. That project is GPL-3.0,
as is OpenFader. Nothing has been copied from either.

## Mechanical

The case, the plates and their dimensions are in [enclosure.md](enclosure.md).

- The enclosure holds each fader, and a cable joins it to a pin header on the
  board ([pcb.md](pcb.md#connectors-and-cables)).
- **Channel pitch** is 38 mm: the 1.3" display module's board is 35.5 mm wide
  (measured 2026-12-21), with a 2.5 mm gap.
- Master on the right, as on a mixing desk.
- Caps are conductive: printed in conductive filament, or bought metal ones.

## Open items

What is left, for the whole project. The bench tests still to run, row by row,
are in [bench.md](bench.md#where-the-bench-stands); the case's own list is in
[enclosure.md](enclosure.md#what-is-left).

**To test on the hardware**

- **Choosing with the button.** Its tests pass; it has not been tried on the
  board ([bench.md](bench.md#all-five-channels)).
- **Five faders with the app.** All five are calibrated in the closed case and
  move well with the numbers tuned on the first
  ([firmware.md](firmware.md#on-the-board)). They have not been used with the
  tray app.
- **Touch during a move.** A lever is read only while the driver inputs are
  still, so a touch is not felt while any motor moves. The motors' switching
  does not spoil a reading, hands off, on any of the five. What is left is
  `touchtest` with a finger riding along
  ([firmware.md](firmware.md#reading-touch-during-a-move)). If the finger shows,
  the firmware can read touch during a move and aim at the target, the motor
  off within 50 ms of a grab.
- **A click under the hand.** Firmware 0.4.1's console can pulse a fader's
  motor as its lever crosses a level under a finger, to feel whether a detent
  is worth building ([firmware.md](firmware.md#trying-a-click)). Not tried on
  a fader, and nothing in the app or the protocol knows of it.
- **Motor current,** running and stalled, the 12 V rail while a fader moves,
  and the wiper's noise. They decide the current limit and the deadband.
- **How fast a touch is seen.** A lever is read about 20 times a second by
  estimate; the target is a touch seen within 50 ms.
- **The screens on the panels.** Only the no-app scene has been seen on them
  (2026-12-22). Check how the dimmed screens read and whether the tall meters
  keep up.
- **The control window against the board.** "Update the board" on its App
  page has loaded the first board, and "Calibrate and tune" lists that
  board's calibration and settings as its console does
  ([bench.md](bench.md#the-loader), rows 11, 12 and 15). Calibrating and
  tuning from the window need a try on a real fader, and a load with the
  cable pulled or a fader moving has not been run (rows 13 and 14).
- **The log beside a board on another protocol.** The app writes "Device
  speaks protocol 2, this app speaks 3; ignoring it" once a second for as
  long as such a board is plugged in. Once for each connection is enough.
- **The button LED's current at 12 V.** The power budget assumes 20 mA each.
- **The second board.** It has had no power-up and has no loader
  ([firmware.md](firmware.md#the-first-load-and-recovery)).
- **Now playing on a display.** The app sends the line; it has been seen in
  `--demo` and `--probe` and on no display. A long title has to run through a
  real one ([bench.md](bench.md#one-channel-with-the-app)).
- **A light on the board.** The first board runs 0.4.3, which has what a light needs. A light's screens and its button's light have been seen
  only as the firmware's own drawings
  ([bench.md](bench.md#a-light-on-a-fader)).

- **The MIDI port and the two MIDI modes.** Firmware 0.5.0 has the port and has not been on
  a board. The modes have worked only a made-up program
  ([bench.md](bench.md#the-midi-port), [midi.md](midi.md#what-is-left)).

**To try on the PC**

- **The control window by hand.** Dragging a line on the Faders page, a column on Live or a
  light's row on the Home Assistant page, and clicking a mute square, have been
  run by the program that takes the pictures and not with a mouse. The window has not
  been looked at maximised.
- **An update from GitHub.** The swap and the way back have been run between
  local copies. The whole way from a release on GitHub has not
  been tried
  ([releases.md](releases.md#what-has-been-tried)).

**To write**

- **OBS inputs on faders** ([midi.md](midi.md#obs)).
- **Home Assistant lights, the house's side:** the label, the broker's login
  and the two automations, then one light on one fader with its measurements
  ([home-assistant.md](home-assistant.md#order-of-work)). The app's side is
  written.
- **The board's USB IDs.** The firmware and the app use `1209:0001`, a test ID
  that any hobby device may carry ([firmware.md](firmware.md#usb-id)). It has
  to be replaced before a board is given to anyone.
- **Fader caps.** Conductive, and not designed. They need the lever's size.

**To find out about Windows**

- Whether a program's meter reads its sound before or after that program's own
  volume. The app assumes before and multiplies by the volume
  (`ProgramMeterIsBeforeItsVolume` in `CoreAudioBackend.cs`). To check: play
  one program alone at about half volume, run
  `dotnet.exe Faderunner.dll --probe 5`, and compare its `program` line with
  the `output` line. If the two peaks match, the meter is after the volume and
  the constant is wrong.
- Why one program had no meter ("[What Windows does](#what-windows-does)").
  First check: whether the Windows volume mixer shows a moving bar for it.
- Whether the microphone's meter moves only while a program is recording, and
  whether it reads before or after the microphone level.
- Whether a packaged player (Media Player, or Spotify from the Store) and a
  Chromium browser get their track onto their fader. Only Firefox's session
  and a test program's have been seen. To check: play something in one, run
  `dotnet.exe Faderunner.dll --probe 5`, and read its `media` lines: they give
  the session's ID, the program it was matched to and how, whether that
  program has an audio session, and the line a display would show.

Problems that are known and not fixed are in
[firmware.md](firmware.md#known-problems).

## Sources

- Behringer MF100T: <https://www.behringer.com/en/products/0701-ABV>
- Arduino forum, "Behringer MF60T Motorized faders" (the motor's part number):
  <https://forum.arduino.cc/t/behringer-mf60t-motorized-faders/1087273>
- tttapa, Control-Surface-Motor-Fader (GPL-3.0), the reference for the position
  loop: <https://tttapa.github.io/Pages/Arduino/Control-Theory/Motor-Fader>
- OpenFader (GPL-3.0), a control board for the same fader:
  <https://github.com/PKCubed/OpenFader>
- Peak meters (the device meter reads before the endpoint volume, exclusive
  mode reads zero):
  <https://learn.microsoft.com/windows/win32/coreaudio/peak-meters>
- System media sessions, for now playing:
  <https://learn.microsoft.com/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager>
- Windows Runtime types in a desktop app (the Windows version in the app's
  target framework):
  <https://learn.microsoft.com/windows/apps/desktop/modernize/desktop-to-uwp-enhance>
- App IDs: a program that sets one puts the same ID on its shortcut, and a
  packaged process can be asked for its own:
  <https://learn.microsoft.com/windows/win32/shell/appids>,
  <https://learn.microsoft.com/windows/win32/api/appmodel/nf-appmodel-getapplicationusermodelid>
- MQTTnet, the MQTT library, and its samples: <https://github.com/dotnet/MQTTnet>
- Data protection for the broker's password:
  <https://learn.microsoft.com/dotnet/standard/security/how-to-use-data-protection>
- Core Audio session rules:
  <https://learn.microsoft.com/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionmanager2-registersessionnotification>,
  <https://learn.microsoft.com/windows/win32/api/audiopolicy/nn-audiopolicy-iaudiosessionevents>
