# faderunner

Five motorized faders that mirror the Windows volume mixer: one master and four
applications, assigned automatically, each with a small OLED and a mute button.
A Windows tray app talks over USB to a custom STM32F072 board that drives the
motors and feels touch.

![Render of the enclosure design](img/enclosure/buttons-above-front.png)

| To | Read |
|---|---|
| Understand what it does, and see what is left to do | [Design](design.md) |
| Change what the app and the board say to each other | [Protocol](protocol.md) |
| Put a DAW or an amp simulator on the faders, or read the plan for OBS | [MIDI modes](midi.md) |
| Build, test, load or tune the firmware | [Firmware](firmware.md) |
| Change the loader, or how firmware gets onto the board | [Loader](loader.md) |
| Install or update the app, or see how a release is made | [Releases](releases.md) |
| Put a light on a fader, or see what of that is built | [Home Assistant lights](home-assistant.md) |
| Wire the controller board, or change it | [Controller board](pcb.md) |
| See what one unit takes | [Parts](bom.md) |
| Bring up a board and test it, or see which tests have been run | [Bench and build guide](bench.md) |
| Print, cut and assemble the case | [Enclosure](enclosure.md) |
