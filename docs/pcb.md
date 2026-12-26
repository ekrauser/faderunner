---
title: faderunner controller board
type: architecture
status: current
---

# faderunner controller board

One 100 × 100 mm PCB, revision 3, with an STM32F072, five motor drivers and
the boost that makes the motors' 12 V from USB-C. The faders, mute buttons and
displays plug into pin headers along its edges.

This page is the electrical design: controller, drivers, power, pins,
connectors, what each wrong plugging does, and the rules the firmware has to
keep. The KiCad project is in `hardware/`; `hardware/gen/README.md` says how to
rebuild it. What has been measured on a board is in
[firmware.md](firmware.md#on-the-board).

Every value comes from a datasheet with its worst case, or is marked as an
estimate. A figure with a date was measured.

Fixed constraints:

- JLCPCB places the surface-mount parts; what is soldered by hand is
  through-hole.
- Faders, buttons and displays connect by cable.
- The connectors are plain 2.54 mm pin headers, nothing keyed.
- Two layers, unless a named layout problem shows it cannot be.

## Main choices

| Job | Choice | Why |
|---|---|---|
| Controller | STM32F072RBT6, on the board | Touch sensing, USB without a crystal, a 12-bit analog input with its own filtered supply, and 51 usable pins in one chip |
| Motor drivers | DRV8870, one per fader | Runs from 12 V, adjustable current limit, cheapest suitable part |
| Power | USB-C. A barrel jack is an optional fallback | One 12 V rail for motors and button LEDs |
| Boost, 5 V to 12.5 V | TPS61085 | Soft-start pin, a 2.0 to 3.2 A switch limit that bounds the USB draw, and a published way to compensate it for the rail capacitor |
| 3.3 V regulator | LDL1117S33R | 0.35 V dropout: holds 3.3 V with USB pulled down to 3.7 V |
| Faders, buttons, displays | Off the board, on 2.54 mm pin headers | A small board, and one that fits whatever a fader's size is |
| Displays | Shared clock, one data pin each | Five identical displays with no multiplexer chip |
| Buttons and their LEDs | Straight to the controller | No expander chip |

## Power

```
USB-C ─┬─ D+/D− ─────────────────────────► STM32 (PA12, PA11)
       ├─ 5 V ── 3.3 V regulator ─────────► STM32, displays, faders
       └─ 5 V ─┬─ switch ───┬─ boost 12.5 V ─┐
               └─ 440 Ω ────┘                │
Barrel 12 V ─ polyfuse ─┬─ diode ────────────┴─► 12 V rail ─┬─► 5 motor drivers
                        └─ turns switch and boost off       └─ 0.5 A polyfuse ─► 5 button LEDs
```

- **The motors are driven at about 9 V.** They are believed to be 5 to 11.5 V
  parts (*unverified*), so the firmware caps the drive at 9 V ÷ rail: 0.72 on
  the 12.5 V rail. Only firmware enforces this.
- **USB draw is bounded by the boost chip,** not only by firmware: its switch
  limit is 2.0 A minimum, 2.6 A typical, 3.2 A maximum. With logic at 0.15 to
  0.25 A (estimate) the board cannot hold more than about 3.4 A from USB
  whatever the firmware does, and draws 1.3 to 1.9 A while one fader moves
  (estimate).
- **What the boost can deliver:** 0.49 A at 12.5 V in the worst case (limit
  2.0 A, 4.5 V at the board, 85 % efficiency assumed, lowest frequency,
  inductor 20 % low), about 0.7 A typical. One fader at the USB current limit
  plus five button LEDs is 0.46 A.
- **Measured 2026-12-21:** 12.51 V on the 12 V rail pad with the boost on and
  nothing connected, from a port offering 3 A.
- **The workstation's front USB-C header** (ROG STRIX Z790-E) is specified at
  5 V, 3 A. ASUS states no figure for the two rear USB-C ports.
- **The board reads what the port offers** (0.5, 1.5 or 3 A) from the USB-C CC
  pins: each CC pin has 5.1 kΩ to ground and 100 kΩ to PC5, with 0.1 µF at the
  pin. PC5 reads half the live CC voltage: under 0.33 V is 0.5 A, 0.33 to
  0.62 V is 1.5 A, above is 3 A.
- **Use a USB-C to USB-C cable** on a port that offers 1.5 A or more. By the
  USB-C standard a USB-A to USB-C cable reads as 0.5 A, and the faders do not
  move on that. One such cable read as 1.5 A on a USB-A port (2026-12-21), so
  the boost came on. The firmware cannot tell that cable from a 1.5 A port, and
  with motors connected the port may shut off.

### USB path

Values and the reason for each. The TPS61085 values follow its datasheet's
design procedure; the switch and precharge are this board's own.

| Part | Value | Why |
|---|---|---|
| Switch | AO3401A, source on USB 5 V, drain on the boost input | Disconnects the boost. Gate: 100 kΩ and 0.1 µF to source, 10 kΩ to the drain of an AO3400A |
| Precharge | Two 220 Ω in series across the switch | Charges the boost input and, through the inductor and diode, the rail to about 4.5 V. Plug-in current 11 mA; time constant 0.22 s with 500 µF. A shorted rail draws 11 mA, 28 mW per resistor |
| Enable | PB11 through 1 kΩ, 10 kΩ to ground | Drives the AO3400A gate and the TPS61085 EN pin together: 3.0 V high (EN needs 2.0 V), 0 V at reset, in the bootloader and with no firmware |
| Frequency | FREQ to ground, 650 kHz | The datasheet recommends 6 to 13 µH at 650 kHz. Its inductor equation gives 9 µH for 5 V in, 12.5 V and 0.5 A out |
| Inductor | VLS6045EX-100M, 10 µH, 3.4 A | Saturation above the 3.2 A maximum switch limit, the datasheet's conservative rule |
| Diode | SS34 | Datasheet asks for 2 A or more |
| Feedback | 100 kΩ over 10 kΩ + 1 kΩ | 1.238 V × (1 + 100/11) = 12.49 V. The chip stops switching at 3 % over |
| Soft-start | 1 µF on SS | 10 µA into 1 µF ramps the current limit from zero to full over 50 ms (38 to 71 ms) |
| Compensation | 27 kΩ + 0.1 µF on COMP | Below |
| Capacitors | 1 µF at the IN pin, 2 × 10 µF in, 2 × 10 µF out | Datasheet |

- **Start-up current:** the rail is already at 4.5 V. Raising 500 µF to
  12.5 V takes 34 mJ. With the limit ramping over 50 ms that is done in about
  18 ms, at which point the input current is about 0.9 A (1.2 A with the
  fastest ramp and highest limit). Calculated, not measured.
- **Compensation:** the datasheet's equation ties the resistor to the output
  capacitance. With ceramics alone (about 35 µF at 12 V) it gives 44 kΩ; its
  own table gives 27 kΩ for 650 kHz, 5 V in, 12 V out with 6.8 µH. With the
  470 µF fitted the same 27 kΩ puts the loop crossover near 400 Hz
  (estimate), so the capacitor is 0.1 µF to keep the compensation zero at
  59 Hz, below it. The datasheet's capacitor equation gives 57 nF for 505 µF;
  more is slower and more stable. By estimate the phase margin is above 70°
  with 470 µF, with 1000 µF, and with the electrolytic missing; the last has
  the least.
- **Sequence, by hardware:** on enable the switch closes in about 1 ms across
  less than 0.5 V and the boost starts its 50 ms ramp. On disable or barrel
  override the boost stops at once; the switch opens 10 ms later, by which
  time nothing but the button LEDs can draw through it.
- **The precharge holds only on an unloaded rail.** An awake driver draws 3 to
  10 mA, and 440 Ω cannot supply that. The firmware puts all five drivers to
  sleep and turns the button LEDs off before it enables the boost, and waits
  1 s after power-up before the first enable. Getting either wrong is not
  destructive: the switch then closes onto an empty capacitor, about 5 A for
  1 ms by estimate.

### Automatic switch to the barrel jack

The jack is an optional fallback for a PC whose USB-C port cannot power the
motors. It takes a regulated 12 V supply, centre positive, measured unloaded
before it is first plugged in. **Do not use a 5 V adapter with the same plug:**
it can leave the USB switch half on (below).

The switch-over is done in hardware; the firmware is not involved, except for
the band below.

- **Live supply plugged in:** its voltage turns on a transistor that holds the
  enable low. The switch opens, the boost stops and the 12 V rail runs from
  the barrel, whatever the firmware asks for.
- **Unplugged, or the supply dies:** the transistor releases and the boost
  restarts if the firmware has it enabled. The controller runs from USB
  throughout and does not reset. A fader in motion may pause, then resume.
- **Neither source feeds the other:** the barrel diode and the boost's own
  diode block both directions.
- **It senses voltage, not the plug,** so a dead supply left in the jack does
  not disable USB power. The override engages somewhere between 3.3 and 7.3 V
  at the jack (five times the AO3400A's 0.65 to 1.45 V threshold).
- **A supply parked in that band is the one hazard here.** A 5 V adapter with
  the same plug puts 1.0 V on the gate, the typical threshold. The enable can
  then sit between its low and high levels, with the boost running and the
  switch only partly on: up to 2.8 V across a SOT-23 carrying the boost's
  input current. The firmware reads the jack on PA5 and holds PB11 low
  whenever it reads 2.5 to 8 V. Passing through the band as a supply is
  plugged or unplugged is safe: the boost's soft-start restarts from zero.
- **Logic stays on USB 5 V** in both cases. USB is needed for data anyway.
- **The firmware measures the barrel voltage** up to 16.5 V, scales the drive to
  it, and can move several faders at once on it. A regulated 9 V supply with the
  same plug is safe and also works, with dimmer LEDs and slower faders. Above 16
  V or below 8 V the firmware does not drive the motors and shows FAULT.
- **Not looked at on a board:** a supply pulled out while a motor is driven can
  leave the 12 V rail near empty, and the boost is enabled again 0.1 s later:
  the 5 A, 1 ms pulse estimated under "[USB path](#usb-path)".
- **A reversed or 24 V supply damages nothing:** the diode blocks reverse
  polarity; the drivers are rated 45 V, the ceramics 50 V, the electrolytic
  25 V, the button LEDs 12 to 24 V. This assumes the supply's output floats,
  as a plug-in adapter's does. A reversed supply whose output is tied to
  mains earth would return through the USB cable's ground.

Sense circuit: two strings in parallel, each 4 kΩ over 1 kΩ (ten 1 kΩ), ahead of
the diode: 2.4 V at 12 V in, 1.8 V at 9 V, and 3.3 V, the most PA5 reads, at
16.5 V. It drives the gate of an AO3400A that pulls the enable to ground. The
same point reaches PA5 through 10 kΩ, with 0.1 µF at the pin; the 10 kΩ protects
the pin when the barrel is live and USB is not. The divider is low in resistance
on purpose: after unplugging, reverse leakage through the SS34 (0.5 mA maximum
at 25 °C, more when hot) flows into it, and 0.5 mA gives 0.25 V at the gate
against a 0.65 V minimum threshold. If the leakage ever held the override on,
the boost would stall, not be damaged.

### Motor current limit

Set by the firmware. The DRV8870 cuts off at VREF / (10 × 0.1 Ω), and all five
VREF pins are driven from the controller's analog output (PA4).

- **VREF is one third of PA4:** 4.7 kΩ in series, then two 4.7 kΩ in parallel
  to ground. The analog output drives 7 kΩ (it needs 5 kΩ or more) and sees no
  capacitance directly (its limit is 50 pF). Each driver has its own 0.1 µF at
  its VREF pin.
- **Range 0.30 to 1.03 A.** The DRV8870 wants 0.3 V or more on VREF, and the
  analog output reaches 3.1 V. The firmware cannot set more than about
  1.03 A (1.10 A at the low end of the driver's gain tolerance).
- **Measured 2026-12-21:** 0.3 V on the VREF pad at the 0.30 A setting. The
  0.40 and 0.50 A settings have not been measured.
- **The USB settings are approximate until one is measured.** The driver's gain
  is specified at VREF 2.5 V and charted from 1 V up. At the 0.40 and 0.50 A
  settings VREF is 0.4 and 0.5 V. An error here costs speed or trips a 1.5 A
  port; it damages nothing ([bench.md](bench.md#one-fader-then-the-rest)).
- The resistors to ground hold VREF at zero until the firmware starts.
- **One 0.1 Ω, 1206, per driver:** 0.11 W at 1.03 A, rated 0.25 W. With the
  motor pins shorted the driver cuts out 1.5 µs after the current passes its
  trip level, 6.4 A at most: 0.64 V on the sense pin against a 1 V limit.
  The datasheet does not give the peak reached inside those 1.5 µs; its own
  example uses 0.15 Ω.

### Firmware rules the hardware relies on

| Rule | If the firmware gets it wrong |
|---|---|
| Wait 1 s after power-up before enabling the boost | One 5 A, 1 ms pulse from USB (estimate) |
| All ten driver inputs low for 2 ms, and button LEDs off, before each enable | The same pulse |
| Enable the boost only on a 1.5 A or 3 A offer; re-read PC5 continuously | Port may shut off; the boost's own limit still holds |
| Hold the boost off while the barrel reads 2.5 to 8 V | The USB switch can sit half on and overheat. This is the one rule whose failure can damage the board |
| On a 3 A offer set the motor limit to 0.50 A or less | Boost hits its limit, rail sags, fader slows |
| On a 1.5 A offer set the motor limit to 0.40 A or less (estimate: 1.25 A left for the boost) | Port may shut off |
| One fader at a time on USB | Boost hits its limit, rail sags, faders slow |
| Cap the drive at 9 V ÷ rail; rail is 12.5 V on USB, the PA5 reading less 0.4 V on the barrel | Motors run above 9 V |
| No motor drive when the barrel reads above 16 V or below 8 V | Motors over- or under-driven |
| Cut a motor that is driven and not moving | Motor and driver heat at the current limit |
| Read touch only while all ten driver inputs are held still, with the charge pulse long enough for 4.7 kΩ (about 10 µs) | Motor switching may couple into the touch reading, in the cable as well as on the board (untested, see below) |
| Sample the wipers in step with the PWM | Position noise |
| Drive the display clock pin open-drain | With all five display plugs turned round the pin sources 24 mA, at its limit |
| Find each motor's direction and each pot's direction and span at first calibration, and store them | A fader runs away from its target. Nobody should have to turn a plug round for it |

The firmware keeps every row, and its tests hold every millisecond of every
scripted run to them ([firmware.md](firmware.md#test-on-the-pc)). Three rows as
it keeps them:

- **Touch:** no lever is read while any motor is moving, or for 5 ms after. This
  rule was a precaution. The console's `touchtest` reads a lever during a move:
  on all five faders, hands off, a driven motor moved the count by 3 at most,
  where a touch is a fall of a tenth. A finger on a moving lever is not tried
  ([firmware.md](firmware.md#reading-touch-during-a-move)).
- **A motor that is not moving** is cut after 150 ms at a quarter of full drive
  or more, and any move is cut after 2 s. The console's `click` drives a held
  lever on purpose, in pulses of 50 ms at most, with that motor off for at
  least four times as long after each
  ([firmware.md](firmware.md#trying-a-click)).
- **Wiper sampling** is in step with the PWM except when a USB interrupt delays
  it by tens of microseconds. Position noise has not been measured.

## Status LEDs

On the rear edge, to the right of the USB socket, so a hole in the case can
show them.

| LED | Colour | Driven by | Means |
|---|---|---|---|
| USB | Green | USB 5 V through 1 kΩ | Board has USB power |
| 12V | Green | 12 V rail through a 4.7 V Zener and 4.7 kΩ, with 27 kΩ across the LED | Motor power is live, from either source. Lights above about 7.5 V; dark at the 4.5 V idle level |
| LINK | Yellow | PF0 | On: the Windows app is connected. Slow blink: running, no app |
| FAULT | Red | PF1 | Stalled motor, not enough USB power for the motors, or a barrel supply out of range |

The two power LEDs work with no firmware loaded.

## Pin table

STM32F072RBT6, LQFP-64. Analog and touch pins sit on one side of the chip and
motor outputs on the other. All 51 rows match the datasheet's
pinout and alternate-function tables, and no pin is used twice.

| Pin | Name | Use | Function |
|---|---|---|---|
| 8 | PC0 | Fader 1 wiper | ADC_IN10 |
| 9 | PC1 | Fader 2 wiper | ADC_IN11 |
| 10 | PC2 | Fader 3 wiper | ADC_IN12 |
| 11 | PC3 | Fader 4 wiper | ADC_IN13 |
| 24 | PC4 | Master wiper | ADC_IN14 |
| 25 | PC5 | USB-C current offer | ADC_IN15 |
| 21 | PA5 | Barrel voltage | ADC_IN5 |
| 20 | PA4 | Motor current limit | DAC_OUT1 |
| 14 | PA0 | Touch sampling capacitor, group 1 | TSC_G1_IO1 |
| 15 | PA1 | Fader 1 touch | TSC_G1_IO2 |
| 16 | PA2 | Fader 2 touch | TSC_G1_IO3 |
| 17 | PA3 | Fader 3 touch | TSC_G1_IO4 |
| 26 | PB0 | Fader 4 touch | TSC_G3_IO2 |
| 27 | PB1 | Master touch | TSC_G3_IO3 |
| 28 | PB2 | Touch sampling capacitor, group 3 | TSC_G3_IO4 |
| 37 | PC6 | Fader 1 motor IN1 | TIM3_CH1 |
| 38 | PC7 | Fader 1 motor IN2 | TIM3_CH2 |
| 39 | PC8 | Fader 2 motor IN1 | TIM3_CH3 |
| 40 | PC9 | Fader 2 motor IN2 | TIM3_CH4 |
| 41 | PA8 | Fader 3 motor IN1 | TIM1_CH1 |
| 43 | PA10 | Fader 3 motor IN2, with 1 kΩ to ground | TIM1_CH3 |
| 35 | PB14 | Fader 4 motor IN1 | TIM15_CH1 |
| 36 | PB15 | Fader 4 motor IN2 | TIM15_CH2 |
| 61 | PB8 | Master motor IN1 | TIM16_CH1 |
| 62 | PB9 | Master motor IN2 | TIM17_CH1 |
| 34 | PB13 | Display clock, all five | GPIO |
| 55 | PB3 | Display 1 data | GPIO |
| 56 | PB4 | Display 2 data | GPIO |
| 57 | PB5 | Display 3 data | GPIO |
| 58 | PB6 | Display 4 data | GPIO |
| 59 | PB7 | Master display data | GPIO |
| 50 | PA15 | Button 1 | GPIO |
| 51 | PC10 | Button 2 | GPIO |
| 52 | PC11 | Button 3 | GPIO |
| 53 | PC12 | Button 4 | GPIO |
| 54 | PD2 | Master button | GPIO |
| 33 | PB12 | Button LED 1 | GPIO |
| 22 | PA6 | Button LED 2 | GPIO |
| 23 | PA7 | Button LED 3 | GPIO |
| 29 | PB10 | Button LED 4 | GPIO |
| 42 | PA9 | Master button LED | GPIO |
| 30 | PB11 | Boost enable | GPIO |
| 5 | PF0 | LINK LED | GPIO |
| 6 | PF1 | FAULT LED | GPIO |
| 44 | PA11 | USB D− | USB_DM |
| 45 | PA12 | USB D+ | USB_DP |
| 46 | PA13 | Debug header | SWDIO |
| 49 | PA14 | Debug header | SWCLK |
| 2 | PC13 | Spare; cannot drive an LED | |
| 3 | PC14 | Spare; cannot drive an LED | |
| 4 | PC15 | Spare; cannot drive an LED | |

- **Motor drive:** one input of each DRV8870 is held, the other carries PWM
  above 20 kHz. Both low for 1 ms puts that driver to sleep. Each input has
  100 kΩ to ground inside the driver, so a pin the controller is not driving
  reads low.
- **Displays:** all data lines are on port B, so one register write clocks a bit
  into all five at once.
- **Wipers:** the pots run from the same filtered 3.3 V as the analog inputs, so
  a change in that supply cancels. Each pot is fed through 4.7 kΩ, so its
  wiper tops out near 2.2 V (2.246 V on one fader, by the firmware's own
  reading, 2026-12-21); calibration stores the span. Each wiper passes through
  4.7 kΩ to its pin, with 47 nF at the pin.
- **USB data lines** go straight to the socket: the pull-up and the series
  matching are inside the chip (AN4879). D+ pins A6 and B6 are joined at the
  socket, and D− pins A7 and B7.

### What the bootloader does to the pins

Holding BOOT and tapping RESET starts the chip's built-in bootloader, which sets
these pins before any firmware runs (AN2606, Tables 42 and 43). The rest float.

| Pin | Bootloader sets it to | On this board | Result |
|---|---|---|---|
| PA9 | Output, idles high | Master button LED | LED lit while programming, if 12 V is present |
| PA10 | Input, 25 to 55 kΩ pull-up | Fader 3 IN2, 1 kΩ to ground | 0.14 V at most; the driver's low level is 0.5 V. Driver 3 stays asleep |
| PA13 | Output with pull-up | Debug header | Nothing. Do not connect a debugger in this mode |
| PA14 | Output, idles high | Debug header | Nothing |
| PA15 | Input, pull-up | Button 1 | Nothing |
| PB6, PB7 | Open drain, pull-up | Display 4 and master display data | Lines idle high |
| PB11 | Floating | Boost enable, 10 kΩ to ground | Boost off |

AN2606 lists one fault in this chip's only bootloader version: USB transfers
fail on some host controllers, and a hub between the PC and the board is the
workaround. The faderunner loader ([loader.md](loader.md)) is another program,
works on any port, and sets none of these pins: it drives the boost enable, the
driver inputs and the button LEDs low and leaves the rest as a reset does. This
bootloader is for the first load and recovery only, behind a hub
([firmware.md](firmware.md#the-first-load-and-recovery)). If USB programming fails
altogether, the other ways in need no board change: the bootloader also listens
on a serial port at PA14 (out, debug header) and PA15 (in, button 1 header), and
the debug header takes any SWD probe after a normal reset.

**If the bootloader does not answer on USB at all, remove R35** (the 1 kΩ from
PA10 to ground) with the barrel jack unplugged, and try again. PA10 is the
bootloader's serial input. AN2606 section 4.3 asks for unused ones to be held
at a known level, low or high, which R35 does; but it also records that the
first STM32F105/107 bootloader did not work with PA10 low. Nothing says this
chip shares that fault. Without R35, Fader 3's driver can wake during
programming, so keep 12 V off until it is back.

## Connectors and cables

Plain 2.54 mm pin headers, five per channel. Nothing is keyed. **One plug
bridging a 12 V header and a signal header can destroy the controller:** check
every plug against the silkscreen for header and pin 1 before power. Against
every other mistake, three things do the protecting: the pin count of each
header, a resistor on every signal pin, and keeping the 12 V headers away from
the rest.

| Header | Pins | Pin 1 | 2 | 3 | 4 | 5 | Zone |
|---|---|---|---|---|---|---|---|
| Fader signals | 5 | Analog 3.3 V, through 4.7 kΩ | Wiper | Ground | Touch | Frame ground | Signal |
| Display | 4 | 3.3 V | Clock | Ground | Data | | Signal |
| Button switch | 2 | Switch | Ground | | | | Signal |
| Button LED | 3 | LED + (12 V) | Not connected | LED − | | | 12 V |
| Fader motor | 2 | Motor + | Motor − | | | | 12 V |

What each wrong plugging does. "Nothing" means no part on the board or off it
is harmed.

| Mistake | Result |
|---|---|
| Any plug turned round, or one pin over, on its own header | Nothing. A motor runs the other way and calibration finds it. A button LED stays dark until its plug is turned. A display stays blank: its supply and ground wires do not both land on the 3.3 V and ground pins, so each pin carries at most 5 mA through its 680 Ω, and the shared clock pin at most 24 mA with all five displays wrong. One display wired wrong can keep all five dark, because they share the clock: on 2026-12-24 display 2's wrong wiring did, and `displays` listed only that one, `-2---`. Its data line was probably held low, which reads as an answer |
| A display plug turned round and also one pin over towards pin 1 | The display's ground lands on 3.3 V and its supply on ground, with no resistor between. That display may be destroyed. The regulator limits and the controller resets; the board is not harmed |
| Motor or switch plug on a button LED header | Nothing: a 2-pin plug reaches only one live pin |
| Switch plug on a motor header | Pressing the button shorts that driver, which cuts out and retries. Nothing is harmed |
| Motor or switch plug on a display header | Nothing: 3.3 V and ground are not adjacent there, so a 2-pin plug always has a 680 Ω in its loop |
| Any plug on a fader signal header | Nothing: every pin there is ground or behind 4.7 kΩ |
| Display or fader plug on a motor or LED header | That display may be destroyed, or that fader's pot: a driver can pass 1 A through the wiper. The board is not |
| Any plug on the debug header | Nothing, or the controller is held in reset while it is there |
| A fader's four control wires in any wrong order | Nothing: the supply pin can deliver 0.7 mA |
| A motor lead soldered to a fader's pot or touch pin | Nothing: 1.9 mA into the pin, against a 5 mA limit |
| A button wired so that pressing it joins its LED to its switch | Nothing: 0.9 mA into the 3.3 V rail, 3.6 V on the pin |
| One plug bridging a 12 V header and a signal header | **Can destroy the controller.** No circuit prevents it, so the layout does |

- **12 V headers have their own edge.** The motor and button LED headers sit
  with the drivers, the boost and the barrel jack. Every signal header is at
  least 15 mm from any of them, more than the 10.2 mm between the end
  contacts of the longest plug, and the silkscreen boxes and labels the 12 V
  group.
- **No housing can seat across two headers:** the gap between neighbouring
  headers is 3.81 mm, one and a half pin pitches, so a second header's pins
  never line up with a housing seated on the first. A gap of two whole
  pitches would not do: that is exactly the button LED plug's contact
  spacing.
- **Pin 1 is marked on the silkscreen** at every header, with the channel
  number.
- **The display header's order is deliberate:** 3.3 V and ground are pins 1
  and 3. Turned round, the display's supply and ground wires land on the
  clock and data pins; one pin over, they are not across 3.3 V and ground.
  Only turned round and one pin over together are they, and every four-pin
  order has one such position.
- **Ground sits between wiper and touch** in the fader cable, and the frame
  has its own wire, so static on the fader body does not return through the
  pot's ground.
- **Keep each motor pair twisted and tied apart from its signal cable.** Keep
  fader cables under about 25 cm (estimate) and fixed so they cannot move: a
  touch wire that shifts changes its capacitance.
- **A fader is held by the enclosure,** screwed to the top panel or
  to a bracket ([enclosure.md](enclosure.md#the-fader)). Wires solder to its
  pins.

### Display module

The displays are 1.3" four-pin I²C modules, 128 × 64, marked
"1.30″IIC Ver: 3.0", driven as SH1106 (the firmware's `oled` setting, 0). Their
resistors were read from a product photo (*unverified*):

- R3 and R4 are marked `103`, 10 kΩ: the clock and data pull-ups, by the usual
  layout of these modules. The photo does not show every trace.
- R1 and R2 are marked `101`, 100 Ω. If they are in series with clock and data,
  the low level is 0.24 V instead of 0.21 V, against a limit of 0.66 V
  (*unverified*, see "[Protection](#protection)").
- 10 kΩ is a weak pull-up, so edges are slow. On long cables the firmware may
  have to clock the displays below 400 kHz.
- **Make the display cables by pin name, not straight through.** The board's
  order is 3.3 V, clock, ground, data. These modules usually run ground, supply,
  clock, data, or supply, ground, clock, data (from memory); the order is
  printed on the front of the module.

## Protection

- **Fader signal pins:** 4.7 kΩ in series with the supply feed, the wiper and
  the touch pin. The touch pin also has an H15VL10B to ground at the header:
  the finger touches the lever's metal directly, so a static discharge lands
  on this net. ST's range for the touch resistor is 1 to 10 kΩ.
- **Display pins:** 680 Ω in series with clock and data at each header, and 10
  kΩ pull-ups on the controller side. The five displays share the clock pin, so
  680 Ω is sized for all five plugs turned round at once: 24 mA against the
  pin's 25 mA limit. Against a display's own 4.7 kΩ pull-up that leaves a low
  level of 0.42 V; the display's limit is 0.2 of its supply, 0.66 V (from memory
  of the SSD1306 datasheet, *unverified*). The firmware also drives the clock
  open-drain, which takes the turned-plug current on that pin under 1 mA.
- **Switch inputs:** a button wired wrongly puts its LED's 12 V on its switch
  pin. At the header a 28 V protection diode (SMF28CA) and 10 kΩ
  to 3.3 V; then 10 kΩ in series; then a BAT54C diode to 3.3 V at the
  controller pin. With 12 V on the switch pin, 0.9 mA flows through each
  10 kΩ into the 3.3 V rail and the pin sits at 3.6 V. These pins have no
  clamp of their own and are rated 7.3 V at most.
- **Button LED pins:** LED − is an AO3400A drain, rated 30 V. The LED + pins
  share the 0.5 A polyfuse, because a boost converter cannot limit a shorted
  output.
- **Motor pins:** the DRV8870 shuts down on over-current and over-temperature,
  and the 0.1 Ω sense resistor keeps its sense pin inside its rating while it
  does.
- **USB:** SMF6.5CA on 5 V, an H5VL10B on each data line.
- **The boost input never sees the USB plug-in edge:** it charges through
  440 Ω. The TPS61085's limit is 7 V.

## Options, links and test pads

None is fitted. Each turns a fault that would scrap the board into a
soldering job.

| Item | Where | Use it if |
|---|---|---|
| Pads for a leaded capacitor across each 47 nF sampling capacitor | PA0, PB2 | The lever and its cable have a large capacitance and the touch count is too coarse |
| Pads for a leaded capacitor across each motor header | Motor headers | Motor noise reaches touch or position even with the firmware rules |
| Header, 1×9: five touch nets (header side of the 4.7 kΩ), 3.3 V, ground, PB13, PB3 | By the controller | Built-in touch fails: an MPR121 board plugs in (3.3 V only, 3.6 V maximum). It shares display 1's wires; its address (0x5A) does not collide with the display's |
| Cuttable link between the boost's output capacitors and the rail, after the feedback divider's tap | By the boost | The boost misbehaves: cut it and run from the barrel. The boost keeps its capacitors and its feedback |
| Cuttable link between the override transistor's drain and the enable | By the barrel jack | The override misbehaves. The transistor's gate stays on the divider |
| Test pads: ground ×2, USB 5 V, 3.3 V, analog 3.3 V, boost input, 12 V rail, barrel input, enable, VREF, NRST | Top side | Always |

## Board

- **Two layers, 100 × 100 mm. Every part on top; the bottom is the ground
  plane.** The headers set the size.
- **What the bottom layer does, as routed:** it has no tracks under the five
  drivers and their sense resistors, and a few short ones beside the boost.
  It is cut by signal tracks under and around the controller, and some touch
  and wiper traces (the master's and Fader 4's the longest, 4 to 6 cm) run on
  it instead of over it. The cuts run mostly front to back, with copper
  between them, and about 300 vias tie the top ground to it.
- **USB-C, barrel jack and status LEDs on the rear edge,** at the case wall.
- **Two zones.** 12 V: barrel jack, boost, drivers, motor and button LED
  headers. Signal: controller, fader, display and switch headers, with the
  fader headers nearest the controller's analog pins.
- Each DRV8870's sense resistor returns straight to the ground plane beside
  the chip; the boost's 1 µF sits at its IN pin.
- **Mounting:** four M3 holes in the corners (3.2 mm, 7 mm clear of parts).
  One is 11 mm from the barrel jack; the USB socket is 35 mm from the nearest,
  so the case should support the rear edge there.
- **Programming:** over the main USB-C jack, on any USB port, through the loader
  at the start of flash ([firmware.md](firmware.md#flash),
  [loader.md](loader.md)). A new board gets that loader once, through the chip's
  bootloader: hold BOOT, tap RESET. The 5-pin debug header (3.3 V, SWDIO,
  SWCLK, NRST, ground) is for a debugger when one is needed.

## Placed by JLCPCB, all surface-mount

Quantities are per board. Prices are JLCPCB's of 2026-12-13 and 2026-12-14, for
one piece. "Fee" marks an extended part: $3.07 per part type per order, however
many are used.

| Part | LCSC | Qty | Each | Fee | Use |
|---|---|---|---|---|---|
| STM32F072RBT6, LQFP-64 | C46046 | 1 | $5.736 | yes | Controller. STM32F072R8T6 (C87900, $3.35) is the same part with half the flash |
| DRV8870DDAR, TI, HSOP-8 | C86590 | 5 | $0.333 | yes | One per motor |
| TPS61085DGKR, TI, VSSOP-8 | C113659 | 1 | $0.603 | yes | Boost, 5 V to 12.5 V |
| VLS6045EX-100M, TDK, 10 µH | C360734 | 1 | $0.166 | yes | Boost inductor |
| USB-C socket, 16-pin | C2765186 | 1 | $0.075 | yes | Power and data |
| LDL1117S33R, ST, SOT-223 | C435835 | 1 | $0.640 | yes | 3.3 V |
| AO3400A, SOT-23 | C20917 | 7 | $0.078 | no | Button LEDs 5, switch driver, barrel override |
| AO3401A, SOT-23 | C15127 | 1 | $0.079 | no | Switch ahead of the boost |
| SS34, SMA | C8678 | 2 | $0.034 | no | Boost, barrel |
| H5VL10B, DFN1006 | C7420372 | 2 | $0.006 | no | Static protection, USB data |
| H15VL10B, DFN1006 | C20615791 | 5 | $0.021 | no | Static protection, touch pins; stands 12 V |
| SMF28CA, SOD-123FL | C19077517 | 5 | $0.032 | no | Static protection, switch inputs; stands 24 V |
| BAT54C, SOT-23 | C22466350 | 3 | $0.015 | no | Switch input clamps, two per package |
| SMF6.5CA, SOD-123FL | C19077501 | 1 | $0.030 | no | USB 5 V surge |
| BZT52C4V7, SOD-123 | C19077400 | 1 | $0.012 | no | 12V LED threshold |
| Ferrite bead 600 Ω, 0603 | C1002 | 1 | $0.011 | no | Analog supply |
| Green LED, 0805 | C2297 | 2 | $0.016 | no | USB, 12V |
| Yellow LED, 0805 | C2296 | 1 | $0.015 | no | LINK |
| Red LED, 0805 | C84256 | 1 | $0.013 | no | FAULT |
| Push button, 5.1 mm | C318884 | 2 | $0.020 | no | RESET, BOOT |
| 10 µF 50 V, 1206 | C13585 | 10 | $0.064 | no | Drivers 5, boost 4, USB 5 V 1 |
| 10 µF 10 V, 0603 | C19702 | 3 | $0.010 | no | 3.3 V: regulator output, controller, display supply |
| 1 µF 50 V, 0603 | C15849 | 3 | $0.009 | no | Boost IN pin, boost soft-start, analog supply |
| 0.1 µF 50 V, 0603 | C14663 | 21 | $0.005 | no | Driver supply 5, driver VREF 5, controller 7, barrel sense, CC sense, boost compensation, switch gate |
| 47 nF 50 V, 0603 | C1622 | 7 | $0.005 | no | Wipers 5, touch sampling 2 |
| 0.1 Ω 1 %, 1206 | C25334 | 5 | $0.007 | no | Motor current sense |
| 220 Ω, 0603 | C22962 | 2 | $0.002 | no | Precharge |
| 680 Ω, 0603 | C23228 | 10 | $0.002 | no | Display clock 5, display data 5 |
| 1 kΩ, 0603 | C21190 | 16 | $0.002 | no | Barrel sense 10, LEDs 3, enable, PA10 pull-down, boost feedback |
| 4.7 kΩ, 0603 | C23162 | 19 | $0.002 | no | Fader supply 5, wipers 5, touch 5, VREF 3, 12V LED |
| 5.1 kΩ, 0603 | C23186 | 2 | $0.002 | no | USB-C CC |
| 10 kΩ, 0603 | C25804 | 26 | $0.002 | no | LED gates 5, switch pull-ups 5, switch series 5, display pull-ups 6, USB switch gate, enable, BOOT, barrel sense, boost feedback |
| 27 kΩ, 0603 | C22967 | 2 | $0.002 | no | Boost compensation, 12V LED |
| 100 kΩ, 0603 | C25803 | 4 | $0.002 | no | Boost feedback, CC sense 2, USB switch gate |

174 placements, 34 part types, 6 with a fee, $11.09 a board.

## Soldered by the owner, all through-hole

Every part here is a catalogue part at DigiKey and Mouser. Prices are DigiKey's
for one piece, read 2026-12-14.

| Ref | Part | DigiKey | Mouser | Qty | Each |
|---|---|---|---|---|---|
| J2 | Barrel jack, Same Sky PJ-002AH, 2.0 mm pin, 24 V, 5 A | CP-002AH-ND | 490-PJ-002AH | 1 | $0.81 |
| F1 | Polyfuse, Bourns MF-R160, holds 1.6 A, trips at 3.2 A, 30 V | MF-R160-ND | 652-MFR160 | 1 | $0.55 |
| F2 | Polyfuse, Bourns MF-R050, holds 0.5 A, trips at 1.0 A, 60 V (button LED feed) | MF-R050-ND | 652-MFR050 | 1 | $0.47 |
| C14 | Electrolytic, Nichicon UHE1E471MPD, 470 µF 25 V, 8 × 20 mm, 69 mΩ | 493-1552-ND | 647-UHE1E471MPD | 1 | $0.90 |
| J3, J101 to J505 | Pin header strip, Sullins PRPC040SBAN-M71RC, 1×40, 2.54 mm, right-angle | S1111EC-40-ND | not listed | 3 | |

The enclosure is drawn for right-angle headers
([enclosure.md](enclosure.md#board-headers-and-plugs)). Straight ones use the
same holes.

- **Fit, checked against the makers' drawings and the board file:** the jack's
  pins are within 0.1 mm of the slots, with the same functions. At largest
  body size F1 clears the jack by 0.25 mm, C14 clears its nearest part by
  0.5 mm, F2 by 3.6 mm. Leads are 0.51 mm in 1.0 mm holes (fuses) and 0.6 mm in
  0.8 mm holes (C14).
- **F1 holds 1.6 A, not more,** because the 1.85 A part (MF-R185) is 12.0 mm
  wide and runs into the jack. It limits barrel power only: 1.6 A steady, with
  seconds to trip above that.
- **Heights above the board:** C14 20 mm, F1 16.8 mm, F2 13.7 mm, jack 11 mm. If
  the case needs C14 lower, Rubycon 25YXS470MEFC8X16 (Mouser
  232-25YXS470MEFC8X16) is 16 mm.
- **Headers, cut from the strips:** five each of 5, 4, 3, 2 and 2 pins, and
  one of 5 for the debugger: 85 pins. On each 3-pin button LED header the
  middle pin can be pulled out.
- **Fit the electrolytic before the first power-up.** The boost is stable
  without it by estimate, but that case has the least margin. A 1000 µF part
  is also within the compensation; it must be rated 25 V.
- **The supply needs a 5.5 × 2.1 mm plug.** The jack is for 2.1 mm; a
  5.5 × 2.5 mm plug is the wrong size for it.
- **The USB socket's four shell tabs** are soldered by hand too: the stencil
  puts no paste on them.

## Ordering more boards

The files are in `hardware/fab/`. The options, and the price on 2026-12-14:

| | |
|---|---|
| Boards | 5, two layers, 1.6 mm, 1 oz, black with white print, HASL with lead, covered vias, Remove Mark |
| Assembly | 2 of the 5, Economic, top side, Confirm Parts Placement on |
| Price | $59.18 before shipping, without the through-hole parts |

**Check JLCPCB's placement drawing part by part for pin 1 and polarity before
approving it:** the controller, the five drivers, the boost, every SOT-23, every
diode and LED, the USB socket. JLCPCB's model of D7, D8 and D9 is turned 90°,
which the files in `hardware/fab/` allow for: check those three first.

## Margins and fallbacks

What the board does about each thing that varies, and what is left to try if one
goes wrong.

| Matter | Covered by |
|---|---|
| Order of a fader's control wires | The cable. Any wrong order is harmless and is fixed by moving wires |
| Motor stall current and the current a full-speed move needs | Current limit adjustable 0.30 to 1.03 A in firmware. Full travel takes 0.16 s at 0.30 A on one fader (2026-12-21) |
| Motor voltage rating | Drive cap in firmware; 9 V assumed, any value from 5 to 12 V is a constant |
| Motor polarity, pot direction and span | Found by calibration and stored |
| Touch stays clean with a motor running | Touch is read with all driver inputs held still, so no bridge is switching during a reading. Direct contact with the lever changes the electrode's capacitance by tens of percent, against the few percent a touch key behind plastic gives (estimate) |
| The capacitance of the lever and its cable | 47 nF covers about 2 pF to several hundred pF (estimate); pads take a larger capacitor |
| Built-in touch fails | Touch header for an MPR121 board; hand detection from position error needs no hardware |
| Position stays clean with a motor running | Pot and analog input share one filtered supply; 4.7 kΩ and 47 nF at each input; sampling in step with the PWM; motor pair kept apart from the signal cable |
| What the USB port offers, and how it takes the boost starting | CC reading; soft-start holds start-up near 1 A; the chip's own limit; 3.3 V holds down to 3.7 V at the socket. If a port still refuses, the barrel path shares nothing with it |
| USB programming on this PC | Serial bootloader on PA14 and PA15; SWD header |
| Button LED current | Each switch is good for amps; 0.5 A polyfuse; the boost budget assumes 20 mA each and the firmware can dim |
| Button terminals; display pin order | Fixed order on the board, cable made to suit; a wrongly wired button cannot put more than 3.6 V on a controller pin |
| The displays' own pull-ups | 10 kΩ by a product photo ("[Display module](#display-module)"): 680 Ω leaves a 0.21 V low level. It leaves 0.42 V against 4.7 kΩ; below about 2.7 kΩ the series resistors would have to be smaller |
| Five displays on one clock; control loop load | Firmware only. Each display has its own data line, so the fallback is one display at a time. Estimated: a full redraw of all five takes 24 ms at the displays' 400 kHz limit. Measured: the control tick takes a third of the CPU ([firmware.md](firmware.md#on-the-board)) |
| Supply polarity, a 24 V supply, an unregulated 12 V supply | Series diode; 25 V and higher parts; the firmware measures to 16.5 V and scales the drive |

## Sources

Read 2026-12-14:

- STM32F072 datasheet, DocID025004 Rev 3: pinout, alternate functions, 25 to
  55 kΩ pull-ups, analog output limits, pin voltage and injection limits:
  <https://pcbparts.dev/mcp/datasheet/C46046>
- ST AN2606 Rev 71, system memory boot mode, Tables 42 and 43:
  <https://www.st.com/resource/en/application_note/an2606-stm32-microcontroller-system-memory-boot-mode-stmicroelectronics.pdf>
- ST AN4879 Rev 13, USB hardware guidelines: no external data-line resistors:
  <https://www.st.com/resource/en/application_note/an4879-introduction-to-usb-hardware-and-pcb-guidelines-using-stm32-mcus-stmicroelectronics.pdf>
- ST AN5105, touch sensing: sampling capacitor types, 1 to 10 kΩ series
  resistor (search extract only):
  <https://www.st.com/resource/en/application_note/an5105-getting-started-with-touch-sensing-control-on-stm32-mcus-stmicroelectronics.pdf>
- DRV8870 datasheet, SLVSCY8: supply range, VREF range, current-limit
  equation, sleep, input pull-downs, sense-pin limit, over-current levels and
  timing: <https://www.ti.com/lit/ds/symlink/drv8870.pdf>
- TPS61085 datasheet, SLVS859B: limits, soft-start, design procedure,
  compensation equations and table:
  <https://pcbparts.dev/mcp/datasheet/C113659>
- LDL1117 datasheet: 2.5 to 18 V in, 350 mV typical and 600 mV maximum dropout
  at 1.2 A, ceramic output capacitor:
  <https://pcbparts.dev/mcp/datasheet/C435835>
- H15VL10B (15 V working, 16.5 to 19.5 V breakdown), BAT54C (30 V, 2 µA) and
  BZT52C4V7 (4.47 to 4.94 V at 5 mA, 3 µA at 2 V) datasheets; AO3400A, AO3401A,
  SS34, H5VL10B and both polyfuse datasheets. All from the same site by LCSC
  number.
- JLCPCB assembly fees, page dated 2026-10-22:
  <https://jlcpcb.com/help/article/pcb-assembly-price>
- Motherboard USB-C ratings:
  <https://rog.asus.com/us/motherboards/rog-strix/rog-strix-z790-e-gaming-wifi-model/spec/>
- Motor table, Pelonis PTFF-050SB-09250, read as a search extract only; that it
  is the fader's motor is an inference from the part number in a forum post:
  <https://catalog.pelonistechnologies.com/viewitems/precious-metal-brushed-dc-micro-motors/ptff-050sb-precious-metal-brushed-dc-micro-motors>

Not read, taken from their catalogue listings: SMF28CA (28 V working, 34.4 V
breakdown) and the 0.1 Ω resistor.

Not re-derived by an independent check, as the other values were: the display
resistors at 680 Ω with 10 kΩ pull-ups, the 3.81 mm gap between headers and the
15 mm between zones.

Estimates, not sourced: boost efficiency, LED and logic current, the
loop crossover and phase margin, cable capacitance and length, and every
current marked "estimate" above.
