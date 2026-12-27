---
title: faderunner serial protocol
type: architecture
status: draft
---

# faderunner serial protocol

What the Windows app and the device say to each other over USB serial.
Version 4. The app's side is `app/Faderunner.Core/Protocol`, the device's is
`firmware/components/fr_core`. Change both together and bump the version.

The rules behind it are in [design.md](design.md#who-owns-what): the PC owns
assignment, level, mute and what each button and LED means; the device owns
touch.

## The port

The board is one USB device with two serial ports and a MIDI port
([firmware.md](firmware.md#console), [midi.md](midi.md)). The protocol is on the first, the one
that starts at USB interface 0. The second serial port is the bench console and carries
plain text.

While the board's loader runs it is another USB device with one serial port,
and what is spoken there is the loader's own protocol
([loader.md](loader.md#protocol)), which shares this one's framing and
nothing else.

- The app finds the port by the board's USB ID. It does not try other serial
  ports.
- The device sends only while the PC holds the port's DTR line, which is how
  it knows a program has the port open. A program that opens the port without
  DTR gets no answer.
- The baud rate and the other serial settings mean nothing over USB.

## Framing

One message per line. ASCII, except the name and text fields, which are UTF-8.

```
<body>*<crc>\n
```

- `<body>` is the message type and its fields, separated by commas.
- `<crc>` is CRC-16/CCITT-FALSE (polynomial 0x1021, initial value 0xFFFF, no
  reflection) over the bytes of `<body>`, as four upper-case hex digits.
- The line ends with `\n`. A `\r` before it is ignored.
- A line with a bad CRC, an unknown type or the wrong number of fields is
  dropped without a reply. The receiver resynchronises at the next `\n`.
- Maximum line length is 96 bytes including the CRC and newline.

Example: `LVL,2,575*ECC8` followed by a newline. A unit test in the app holds
this example to the code.

## Numbers

- **Channel** is 0 to 4. Channel 0 is the master. Channels 1 to 4 are the four
  program slots. The firmware decides which physical strip a channel is on.
- **Level** is 0 to 1000, in tenths of a percent of full volume.
- **Flag** is 0 or 1.
- **Brightness** is 0 to 100, in percent.
- **Bar** is 0 to 100: the length of a meter bar. The app has already put the
  sound level on a decibel scale (0 is 48 dB below full scale or quieter, 100
  is full scale), so the device draws it as it comes.
- **Kind** is what a channel holds:

| Kind | The channel holds | On its display |
|---|---|---|
| 0 | A program | No symbol |
| 1 | The output device | A speaker |
| 2 | The microphone | A microphone |
| 3 | A light. Its level is its brightness, and its mute flag set means it is off | A bulb, "Off" where the others say "Muted", and no meter |
| 4 | A track of a music program. Its level is a place on the program's own scale | No percentage. Its second line, the value the program shows, is in its place |
| 5 | A MIDI controller. Its mute flag set means its button is on | "On" where the others say "Muted", and no meter |

- **LED mode** is one of:

| Mode | The LED is |
|---|---|
| 0 | Lit while the channel is muted, for a light while it is on, and for a controller while its button is on. The default |
| 1 | Off |
| 2 | On |
| 3 | Blinking slowly: 0.5 s on, 0.5 s off |
| 4 | Blinking fast: 0.125 s on, 0.125 s off |
| 5 | Pulsing: fading up for 1 s and down for 1 s |

## PC to device

| Message | Fields | Meaning |
|---|---|---|
| `HELLO` | protocol version | Sent on connect and whenever the app wants a fresh start. The device answers with its own `HELLO` |
| `SLOT` | channel, assigned flag, level, mute flag, kind, name | Everything about one channel. Sent for every channel after the handshake, and whenever a channel is given to something else. An unassigned channel has kind 0 and an empty name; its fader parks at 0 and its display shows the empty-channel scene. The name is the last field and runs to the `*`; it contains no `*`, comma is allowed, at most 24 bytes. A `SLOT` also puts the channel's LED back to mode 0 at brightness 100, clears its second line and empties its meter |
| `LVL` | channel, level | The level changed in Windows, or a light's brightness changed. The device drives the fader there unless it is being touched |
| `MUTE` | channel, mute flag | The mute changed in Windows, or a light went off (1) or on (0). The device marks the display, and lights or clears the button LED if the LED is in mode 0 |
| `LED` | channel, LED mode, brightness | What the button LED does from now on, and how bright it is when lit. Taken for an unassigned channel too. With no `LED` message the LED is in mode 0 at full brightness |
| `METER` | left bar and right bar for channel 0, then channel 1, and so on: ten values | The level meters. Sent about 30 times a second while anything is sounding, and once with every bar at 0 when everything has gone quiet. A bar for an unassigned channel, a light or a controller is ignored |
| `TEXT` | channel, text | The channel's second line, for what is playing. Same rules as the name, at most 64 bytes; empty clears it. Ignored for an unassigned channel. The app sends it for the track a program is playing ([design.md](design.md#windows-app)), and for a track's value |
| `MIDI` | bytes, as hex | One or more whole MIDI messages for the program that has the MIDI port open, 1 to 42 bytes, two digits each. The device passes them on in one piece, or drops all of the line if the port has no room, and counts it |
| `PING` | none | Sent every 2 s. The device answers `PONG` |

## Device to PC

| Message | Fields | Meaning |
|---|---|---|
| `HELLO` | protocol version, firmware version, channel count | Answer to `HELLO`. After it the app sends five `SLOT` messages |
| `TOUCH` | channel, touched flag | A finger went on or came off the fader |
| `POS` | channel, level | Where the fader is. Sent only while that fader is touched, on change, at most 100 times a second, and once more on release |
| `BTN` | channel, pressed flag | The button went down or came up. Each change is sent once. The device debounces; what a press means is the app's decision |
| `MIDI` | bytes, as hex | What a program sent to the MIDI port, in order, 1 to 42 bytes. A message may run over several lines, and a line may hold several messages |
| `PONG` | none | Answer to `PING` |
| `LOG` | text | Free text for the app's log. Never parsed |

## Behaviour

- **Connect:** the app opens the port and sends `HELLO,4`. If no `HELLO`
  comes back within 1 s it sends it again. A device that answers with a
  different protocol version is logged and left alone. The control window's
  App page names both versions and offers the firmware the app carries, if
  that speaks the app's ([loader.md](loader.md#from-the-control-window)).
- **Full state:** after the handshake the app sends `SLOT` for channels 0 to
  4, each followed by an `LED` if that channel's LED is not to be left at its
  default, and by a `TEXT` if the channel has a second line. The device keeps
  nothing across a disconnect.
- **Second line:** the app sends `TEXT` when a channel's line changes, and an
  empty one when there is no longer anything to show. A `SLOT` clears the line
  on the device, so the app sends the line again after every `SLOT` for a
  channel that has one. Only a channel that holds a program (kind 0) or a
  track (kind 4) has one. The text is already in
  characters the display draws ([design.md](design.md#windows-app)), and a
  line the app had to cut to 64 bytes ends in an ellipsis (U+2026), which is
  counted in the 64.
- **Link lost:** if the device sees no `PING` for 6 s it clears the displays
  of what the app put there (each then shows the no-app scene), clears the LEDs and
  the meters, stops the motors and waits for `HELLO`. It does the same at
  once when the app closes the port. If the app sees no
  `PONG` for 6 s it closes the port and reconnects.
- **Touch wins:** while a fader is touched the device does not act on `LVL`
  for that channel. On release it sends a final `POS` and the fader stays
  where the hand left it; the app answers with `LVL` for the value Windows
  ended up with, and the fader settles there. A fader with nothing on it goes
  back to 0 when it is let go.
- **Nothing moves before its `SLOT`:** after a handshake the device drives no
  fader until that channel's `SLOT` has arrived.
- **No echo:** the app does not send `LVL` for a change it made itself in
  response to `POS`.
- **A fader that changes hands:** when a channel is given to something else
  (a `SLOT` with a different name or kind, or the master fader moving between
  the output and the microphone) while a finger is on it, the app ignores `POS`
  from that channel until the next `TOUCH` on. The finger was placed for the
  old owner. When it lifts, the app sends `LVL` and the fader goes to the new
  owner's level.
- **Buttons:** the app times each press. Released within 0.5 s, it is a short
  press and is acted on at the release: the app toggles the mute in Windows and
  answers with `MUTE`. Still down at 0.5 s, it is a long press and is acted on
  then; its release does nothing. A long press on the master's button moves
  the master fader between the output device and the microphone
  ([design.md](design.md#windows-app)); on another
  fader's button it chooses what that fader controls
  ([design.md](design.md#choosing-with-the-button)). The board is only sent
  `SLOT`, `TEXT` and `LED` for it, and knows nothing of choosing. A release with no press before it is ignored, and a press is forgotten
  if the channel changes hands or the link restarts while the button is down.
- **Lights:** the device does nothing for a light but show it. The app turns
  what the lever and the button do into commands for the light, and sends
  `LVL` and `MUTE` when the light itself reports a change
  ([home-assistant.md](home-assistant.md#what-the-fader-does)). After a hand
  lets go of a light's fader the app's `LVL` may come up to a second later
  than for a program, because the light's answer is waited for.
- **MIDI:** the device reads none of the bytes and keeps nothing about them.
  While no app is connected it throws away what a program sends, so that the
  program is never held up by it. While one is, and the app is slow to read, the
  program is made to wait, and the device's other messages go first. Nothing a
  program sends goes back to it. Upper-case digits are sent, and either case is
  taken; an odd number of digits, or none, makes the line one to drop.
- **LEDs:** blink and pulse are timed by the device from its own clock, not
  from when the message arrived, so two LEDs in the same mode move together.
  All LEDs are dark while no app is connected, around a boost enable, and
  whenever the 12 V rail is off
  ([pcb.md](pcb.md#firmware-rules-the-hardware-relies-on)).
- **Meters:** a bar rises to a new value at once. It falls at a fixed rate, a
  full bar in 1.2 s, however low the next value is. A peak mark stays at the
  highest point for 1 s, then falls at the same rate. If no `METER` arrives
  for 250 ms the bars fall to nothing, so a stalled app does not leave a
  frozen meter.
