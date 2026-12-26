---
title: faderunner parts
type: note
status: draft
---

# faderunner parts

What one unit takes. What each part does is in
[design.md](design.md#components), and the controller board's own parts are in
[pcb.md](pcb.md).

| Item | Qty | Part |
|---|---|---|
| Faders | 5 | Behringer MOTOR FADER MF100T, 0701-ABV. A 5-pack was about $56 at Sweetwater |
| Controller board | 1 | Made and assembled by JLCPCB ([how to order it](pcb.md#ordering-more-boards), [its parts](pcb.md#placed-by-jlcpcb-all-surface-mount)) |
| Through-hole parts for the board, right-angle pin headers included | 1 set | [pcb.md](pcb.md#soldered-by-the-owner-all-through-hole) |
| Displays | 5 | 1.3" monochrome OLED, 128×64, four-pin I²C, marked "1.30″IIC Ver: 3.0" ([pcb.md](pcb.md#display-module)). Seven pins means SPI, which the board cannot drive |
| Mute buttons | 5 | DMWD illuminated momentary, 12–24 V LED, <https://www.amazon.com/dp/B0D49DWQZW>. The thread is 11.6 mm across (measured 2026-12-22; sold as 1/2 in), for a 12.0 mm hole. It has fixed wire leads, not terminals (owner, 2026-12-22). LED current is *unverified* |
| USB-C to USB-C cable, rated 3 A | 1 | Runs the device |
| USB-A to USB-C cable that carries data | 1 | For `make recover` only, which gives a board its loader through a port behind a hub ([firmware.md](firmware.md#the-first-load-and-recovery)) |
| Jumper leads with 2.54 mm sockets, or housings and crimp contacts | 15 wires a channel, 75 in all | Housings of 5, 4, 3 and 2 positions keep each cable's wires in order; loose single leads do not |
| Hookup wire | | Motor pairs twisted; fader signal cables under about 25 cm |
| Fader caps, conductive | 5 | Not designed yet. Touch reaches the finger through the metal lever, so a plain plastic cap does not work |
| Fader screws, M3 × 6 countersunk | 10 | Two per fader ([enclosure.md](enclosure.md#the-fader)) |
| Enclosure: filament, 3 mm ply, screws, inserts, feet | | [enclosure.md](enclosure.md#hardware) |

## Fallbacks

| Item | Use only if |
|---|---|
| Regulated 12 V supply | USB-C cannot power the motors. Its limits, and the supplies that can damage the board: [pcb.md](pcb.md#automatic-switch-to-the-barrel-jack) |
| MPR121 board. 3.3 V only (3.6 V maximum), usual address 0x5A | Built-in touch fails. It plugs into the board's touch header ([pcb.md](pcb.md#options-links-and-test-pads)) |
| Bourns PSM60-081A-103B2, ×5 ($22.51 each, $18.69 at ten, DigiKey, read 2026-12-13) | Built-in touch and the MPR121 both fail, and detecting the hand from position error is not good enough |
