---
title: faderunner loader
type: architecture
status: draft
---

# faderunner loader

A small program of our own at the start of the chip's flash. It runs first
after every reset, starts the firmware if the firmware checks out, and
otherwise is a USB serial port that takes new firmware. It is there so that
`make -C firmware/stm32 flash` works on any USB port, the workstation's USB-C
port included, with no button, no cable moved and nothing handed to WSL, and
so that the control window can load firmware with one click. The chip's own
built-in loader cannot do that: it fails on that port
([firmware.md](firmware.md#why-behind-a-hub)).

How to load firmware with it is in [firmware.md](firmware.md#flash), and from
the control window under "[The PC's side](#the-pcs-side)" here. This page is
what it is, what it says and how it is tested.

It has been on the first board since 2026-12-22 and loads firmware there
("[On the board](#on-the-board)"). The second board has not had it.

Three things hold whatever else changes in `firmware/stm32/loader`:

- It never writes its own 16 KB or the settings page.
- It keeps the boost, the motor drivers and the button LEDs off for as long as
  it runs.
- It starts no firmware whose checksum fails.

## Where everything is

`firmware/stm32/src/fr_layout.h` holds these numbers; the linker script, both
programs, the tests and the tools read them from there.

| Address | Size | What |
|---|---|---|
| `0x08000000` | 16 KB, 8 pages | The loader. 14,776 bytes of it are used. A load never writes here |
| `0x08004000` | 110 KB, 55 pages | The firmware. 71,312 bytes at version 0.5.0 |
| `0x0801F800` | 2 KB, 1 page | The settings and calibrations. A load never writes here |
| `0x20000000` | 192 bytes | RAM: the firmware's copy of its interrupt table (below) |
| `0x20003FF0` | 16 bytes | RAM: two words that survive a reset, which both programs reach by their addresses. The first says what the next start is to do; the second counts the starts the firmware's watchdog ended |

The linker fails the build if the loader outgrows its 16 KB or the firmware
its 110 KB. Giving the loader more room means a `make recover` for every
board.

### The interrupt table

This processor reads its interrupt table from address 0 and cannot be told
to look elsewhere. After a reset the chip shows the start of flash at
address 0, which is the loader's table. Firmware that starts 16 KB in has to
get its own table used, and ST's way is taken (AN4065 Rev 1, section 5):

- the firmware's first instructions (`board.c`, `SystemInit`) copy its
  48-word table to the start of RAM, which the linker script keeps free;
- they then set both `MEM_MODE` bits of `SYSCFG_CFGR1`, which has the chip
  show RAM at address 0 (ST's `stm32f0xx_hal.h`,
  `__HAL_SYSCFG_REMAPMEMORY_SRAM`);
- a reset undoes it, so the loader is always on its own table.

The loader does not do this for the firmware. It jumps with the chip as the
reset left it, and the firmware sets itself up.

## What it does at a start

In its first instructions, before any pin or clock is touched
(`loader/main.c`, `src/fr_boot.h`):

| It finds | It does |
|---|---|
| Nothing special: power-up, RESET, a watchdog reset | Checks the firmware. If it checks out, jumps to it. If not, stays |
| The word the firmware leaves for `loader`, after a reset a program asked for | Stays |
| The word for the chip's own loader (`loader chip`, or the loader's `CHIP`), after such a reset | Starts a 4 s watchdog as a net and jumps to the chip's loader |
| Either word after any other kind of reset | Drops the word and checks the firmware: a request does not wait in RAM for a later reset |
| The chip's own loader has just jumped here, which is what dfu-util's "leave" has it do | Resets the chip once, so that everything is as a reset leaves it. This one is asked before the loader's own memory is set up: that loader's interrupts may still be on |
| The watchdog has ended three starts of the firmware in a row | Stays, and `INFO` says `HUNG`. See below |

**Firmware that hangs at its start.** Bytes that check out can still be
firmware that stops before its USB is up, where nobody can type `loader`.
Its watchdog resets the chip a quarter of a second later, and a loader that
only checked the bytes would start it again for ever. So the loader counts
the starts that end in a watchdog reset. After the third in a row it keeps
the chip, with everything off, and `make flash` can load other firmware.

- A reset of any other kind takes the count back to none.
- The firmware takes it back itself once its loop and its control tick have
  both run for 5 s, so watchdog resets a week apart never add up.
- Once the loader has kept the chip the count starts again: `RUN`, or a
  RESET, or unplugging, gives the same firmware three more starts.
- Firmware that hangs later than 5 s after each start is started again each
  time.

**The check.** The firmware image carries a header and ends in a CRC-32 of
every byte before it ([the image](#the-image)). The loader checks the
header's fields, that the stack and the start address are where they can
be, and the CRC-32 over the whole length, at every start. Nothing marks an
image as good except its own bytes: a flag written at the end of a load would
be one more thing a power cut could leave wrong. A load that was cut off
leaves a new header in front of bytes that are not all there, so the checksum
fails and the loader stays. The check has not been timed by itself: 13 clock
cycles a byte (*estimate*) puts it near 0.1 s for 64 KB at the 8 MHz the chip
starts at.

**The jump.** The loader decides first and touches nothing, so the firmware
starts on a chip as a reset left it and needs no code to undo a loader. With
the firmware checked, the loader has changed one thing since the reset: it
switched on the clock of the register that says what is at address 0, to read
it. It switches that off again, loads the firmware's stack and jumps. The
record of why the chip was reset is left for the firmware to read.

## While it stays

- **Off, before anything else:** the boost enable, all ten motor driver
  inputs and the five button LEDs are driven low, from the same list of pins
  the firmware uses (`src/board_pins.h`), and are not written again. No
  motor power, no motor, no LED, for as long as the loader runs. The 12 V
  rail still runs from a barrel supply if one is plugged in; nothing is
  driven from it.
- **LINK and FAULT take turns,** 0.4 s each, 0.1 s each while a load is
  under way. No state of the firmware lights them like that.
- **USB:** a device of its own, ID `1209:0002`, with one serial port. Windows
  gives it a COM number without a driver being installed. It is a test ID,
  like the firmware's ([firmware.md](firmware.md#usb-id)).
- **No watchdog, and no timeout back to the firmware.** A loader that hangs
  has everything off already: unplug the board and plug it in again. A loader
  that left by itself after a while would start firmware nobody asked for.
- **If the 48 MHz clock does not start** there is no USB: FAULT blinks five
  times a second and nothing else happens.

Ways out, all of them through a reset of the chip:

| Way | What follows |
|---|---|
| `RUN` from the PC, which `make flash` sends after a load | The firmware starts, if it checks out. Its console heading says "Last reset by the loader (normal after loading firmware)" |
| USB unplugged and plugged in, or RESET tapped | An ordinary start: the firmware if it checks out, the loader again if not |
| `CHIP` from the PC | The chip's own loader, as `0483:df11` |

## The image

`firmware/stm32/src/fr_image.h`. Every number is little-endian.

| Offset | Size | What |
|---|---|---|
| `0x00` | 192 | The interrupt table. Its first word is where the stack starts, its second where the firmware starts |
| `0xC0` | 4 | `FRFW` |
| `0xC4` | 4 | Which board: `0x00720001`, the controller board |
| `0xC8` | 4 | The address the image is built to run at: `0x08004000` |
| `0xCC` | 4 | The image's length in bytes, checksum included |
| `0xD0` | 16 | What the firmware calls itself, padded with zeros |
| `0xE0` | | The program |
| last 4 | 4 | CRC-32 of every byte before (the zlib and Ethernet one) |

The header is a structure in the firmware's own source (`src/fr_header.c`),
placed after the table by the linker script. The linker cannot know the
length, so `tools/fr_image.py seal` writes it in and adds the checksum:
`build/faderunner-raw.bin` is the image before that and
`build/faderunner.bin` after. Only the second is loaded.

Three places make the same checks: `tools/fr_image.py` when it seals, the
Windows app before it touches a board, and the loader before it erases and
again before it runs. The stack has to start at or below the two kept words
in RAM: an image whose stack started above them would write over them with
its first push.

## Protocol

On the loader's serial port. Version 1. Implemented in
`firmware/stm32/loader/fr_loader.c` and in
`app/Faderunner.Core/Loading/LoaderClient.cs`; change both together, bump
the version, which `INFO` carries, and run `make -C firmware/stm32 test-flash`.

It is not the app's protocol ([protocol.md](protocol.md)) and is never
spoken on the firmware's ports.

### Framing

The app protocol's: one message a line, `<body>*<crc>` and a newline, the
crc being CRC-16/CCITT-FALSE over the body as four hex digits. A `\r` before
the newline is ignored. Numbers are upper-case hex with no prefix.

- The PC sends one line and waits for one line back.
- The loader answers every line, a damaged one with `ERR,LINE`, so the PC
  need not wait out a timeout to learn its line did not arrive whole. An
  empty line gets no answer.
- The longest line is a `DATA` with 256 bytes, about 530 characters.
- The loader sends only while the PC holds the port's DTR line.

### Messages

| PC sends | Loader answers | Meaning |
|---|---|---|
| `INFO` | `INFO,<protocol>,<loader>,<base>,<space>,<block>,<why>,<image>,<version>` | See below |
| `BEGIN,<length>` | `OK,BEGIN` | A load of that many bytes starts, at offset 0. Nothing is erased yet |
| `DATA,<offset>,<bytes>` | `OK,DATA,<next>` | Up to 256 bytes, as hex, to that offset in the image. `<next>` is the first offset not written yet |
| `END` | `OK,END` | Every byte is in and the image in flash checks out |
| `RUN` | `OK,RUN` | The firmware checks out. The loader resets the chip, and the firmware starts |
| `CHIP` | `OK,CHIP` | The loader resets the chip into its own built-in loader |

`INFO`'s fields:

| Field | Example | What |
|---|---|---|
| protocol | `1` | This protocol's version |
| loader | `1.0` | The loader's own version |
| base | `8004000` | Where firmware starts in flash |
| space | `1B800` | How many bytes it may take |
| block | `100` | The most bytes in one `DATA` |
| why | `ASKED`, `NOFW` or `HUNG` | The firmware asked for the loader; nothing in flash checks out; or the firmware's watchdog ended three starts in a row |
| image | `OK`, or as under `ERR,FILE` | What the check says of the firmware in flash now |
| version | `0.3.2` | What that firmware calls itself, if it has a header |

Example: `INFO*01C6` is answered `INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8`
by a board with nothing after the loader. A test on each side holds that
pair, and nine more, to the code.

### When it cannot

| Answer | When | What the PC does |
|---|---|---|
| `ERR,LINE` | The line failed its checksum, was too long, or is no message | Sends it again |
| `ERR,SIZE` | `BEGIN` with a length that is too small, too large or not whole words | Gives up: wrong file |
| `ERR,SIZE,<next>` | `DATA` with no bytes, an odd number, an odd offset, or bytes past the image's end | Goes on from `<next>` |
| `ERR,NOLOAD` | `DATA` or `END` with no load begun: the loader restarted | Starts over with `BEGIN` |
| `ERR,FILE,<which>` | The first block is not the start of firmware for this board. Nothing was erased | Gives up: wrong file |
| `ERR,SEQ,<next>` | `DATA` at an offset that is not the loader's `<next>` | Goes on from `<next>` |
| `ERR,FLASH,<next>` | A page did not erase, or did not read back as written. `<next>` is that page's start | Goes on from `<next>`: the page is erased again |
| `ERR,SHORT,<next>` | `END` before every byte is in | Goes on from `<next>` |
| `ERR,IMAGE,<which>` | `END`, and the image in flash does not check out. The load is over | Starts over with `BEGIN` |
| `ERR,NOFW,<which>` | `RUN`, and nothing in flash checks out | Loads first |

`<which>` is the check that failed: `NONE` no header, `BOARD` another board,
`BASE` built for another address, `LENGTH`, `VECTORS` a stack or a start
address outside where it can be, `CRC` the checksum.

### Rules

- **A page is erased when the writing reaches its first byte,** and never
  otherwise. `BEGIN` erases nothing. So the first block of a wrong file is
  refused with the old firmware untouched, and `RUN` then starts it.
- **Blocks come in order.** The loader keeps the one offset it will take
  next. A block anywhere else is refused with that offset.
- **Every line can be sent twice.** A block that is already in flash, sent
  again because its answer was lost, is compared with flash and acknowledged
  without being written. `BEGIN` again starts over. `END` again gets the
  same answer.
- **Every answer about a block says where the loader stands,** and the PC
  goes on from there. An answer that does not fit the line just sent is one
  to an earlier line, and is passed over.
- **What is written is read back,** and an erased page is checked for being
  blank, before the block is acknowledged.
- **Nothing outside the firmware's part of flash is erased or written.**
  `fr_loader.c` never asks for it, and the two routines that touch flash
  (`loader/chip.c`) refuse it whatever they are asked.
- **The PC's patience** (`LoaderClient`): a line is sent again after 2 s
  without an answer, 8 times; a load is sent back to an earlier block 40
  times at most, and started over 3 times.

## The PC's side

Two things load firmware through the loader: `--flash` in a terminal, which is
what `make flash` runs, and "Update the board" on the control window's App
page. Both send the image through `LoaderClient`, and both make the image's
checks before a board is touched.

### In a terminal

`dotnet.exe Faderunner.dll --flash <file>`:

1. Reads the file and makes the image's checks. A file that fails is
   refused here: "Nothing was sent."
2. If the board is running firmware, types `loader` on its console and waits
   for the loader's port. If it is in the loader already, goes on.
3. `INFO`, `BEGIN`, the blocks, `END`.
4. `RUN`, and waits for the firmware's console port to be back.

| Exit | Means |
|---|---|
| 0 | The new firmware is on USB |
| 2 | The file is not firmware for this board, or cannot be read. The board was not touched |
| 3 | No board on USB, or its console port is held by another program |
| 4 | The board did not get into the loader. Firmware 0.1.0, from before the loader, goes into the chip's own loader instead, and the message says so |
| 5 | The load did not go through. If the firmware that was in flash still checks out, which it does when the load was refused before anything was erased, it is started again; if not, the board is in the loader and starts nothing that is not whole |
| 6 | Loaded, and the firmware did not come back on USB within 30 s |

Three more options touch no audio and no tray app:

- `--image <file>` says what a firmware file is, or why it is not one. It
  touches no board. It refuses `faderunner-raw.bin` (no length or checksum yet)
  and `faderunner-full.bin` (the file for `make recover`).
- `--carried` says what firmware the build carries for the control window
  ("[The firmware in the app](#the-firmware-in-the-app)"). It touches no board,
  and returns 0 only when the build carries firmware that speaks the app's
  protocol.
- `--chip-loader` restarts the board into the chip's own loader, whatever it
  is running: the faderunner loader (`CHIP`), the firmware (`loader chip`), or
  firmware 0.1.0 from before the loader (`loader`). `recover.py` uses it. The chip's own loader stays reachable without a button
  because it is the only way to replace this loader, and RESET is hard to reach
  in the case.

### The firmware in the app

The firmware is built in WSL and the app by the Windows SDK. `dotnet.exe build`
and `dotnet.exe publish` take the image `make` left in
`firmware/stm32/build/faderunner.bin` and build it into `Faderunner.dll`, so
the build folder and a published folder both carry it and no file has to be
copied. No built image is kept in git. The order is `make -C firmware/stm32`,
then build or publish the app.

The image's header says what the firmware calls itself and not which version of
the app's protocol it speaks ([the image](#the-image)). The build reads that
from `FR_PROTOCOL_VERSION` in `fr_protocol.h` and stores it beside the image
(`Faderunner.App.csproj`). For that number to be true of the image, the image
must not be older than `fr_protocol.h` or `fr_version.h`.

| The build finds | The app carries | The build says |
|---|---|---|
| An image that is not older than those two headers | The image, and the protocol it speaks | "Faderunner carries the firmware in ..., which speaks protocol 4" |
| An image older than one of them | None | "Faderunner carries NO firmware: ... is older than fr_protocol.h or fr_version.h" |
| No image | None | "Faderunner carries NO firmware: there is none at ..." |

- The image gets every check a firmware file gets when the app starts. One
  that fails is not offered, and the App page says why.
- A source file changed with neither header touched leaves an image that is
  carried under the same name as before: the version is all the app compares.
- `dotnet.exe Faderunner.dll --carried` says what a build or a published folder
  carries, and the app's log says it at every start.

### From the control window

![The App page offering an update](img/app/update.png)

*The App page on the pretend board (`--demo`).*

The App page shows what the board's firmware calls itself beside what the app
carries. It loads nothing by itself: a load starts with a click.

| The page finds | It offers |
|---|---|
| The board has the firmware the app carries | Nothing. "Load a file…" is there, as in every row where a board can be loaded |
| The app carries newer firmware | "Update the board" |
| The board has newer firmware, or the two names are not numbers that can be put in order | "Load 0.4.0 onto the board", as the plain button and not the filled one |
| The board speaks another version of the app's protocol, and the firmware the app carries speaks the app's | The page names both versions and offers "Update the board". The app cannot use such a board until then ([protocol.md](protocol.md#behaviour)) |
| The same, and the carried firmware does not speak the app's version either | No button: it says to build the firmware and the app again from one source |
| The board is in its loader | Why it is there (asked for, no firmware that is whole, or the watchdog ended three starts), and "Load 0.4.0 onto the board" |
| The app carries no firmware | It says so. "Load a file…" takes one instead |
| The board runs firmware from before 0.2.0, which has no loader under it | Nothing, and it names `make recover HUB=1`. It is not asked for its loader: to such firmware `loader` is the chip's own |

"Load a file…" takes any firmware file. One that is not firmware for this
board is refused when it is chosen, with the reason `--flash` gives and
"Nothing was sent"; a file that passes is named with its version and loaded on
a second click.

What a load does (`BoardUpdate` in `app/Faderunner.Core/Loading`):

1. The app lets go of its own ports to the board. Its link and the "Calibrate
   and tune" page open them through one gate (`PortGate`); the load shuts the
   gate, has the link close its port, and waits for both to be closed. A
   calibration that is running keeps the console port: the load then ends with
   "Nothing was sent" after 5 s.
2. As `--flash` from its step 2 on: `loader` on the console, the image through
   `LoaderClient`, `RUN`. The page shows the bytes sent and a bar.
3. It waits for the firmware to be on USB, opens the gate, and waits for the
   firmware to answer the app's `HELLO` with the version that was loaded and
   the app's protocol version. The link reconnects by itself, as after any
   unplugging.

The app looks for a board in its loader once a second while its window is
showing and no board answers. It asks such a loader what it holds (`INFO`) on
the second look, so that `make flash` in a terminal, which opens the loader's
port within a second of its appearing, does not find it taken; then it lets
the port go. It asks again every five seconds for as long as the board stays
there: what the loader holds can change without its leaving USB. The question
is given up after 5 s and a load after two minutes, whatever is on the other
end: the loader's USB ID is a test ID that another device may carry.

How a load can end, and what the page then says of the board:

| What went wrong | Where it leaves the board | The page says |
|---|---|---|
| The app's own ports did not close, no board on USB, the console port held by another program, or firmware that does not know `loader` | As it was. Nothing was sent | "Nothing was sent", why, and that the board runs as before |
| The loader's port could not be opened in 15 s | In its loader, with what was in its flash unchanged | "Nothing was sent", and to try again, or to wait for another program that is loading it |
| The board left USB and its loader did not appear in 30 s | Unknown to the PC; its firmware was not touched | To unplug it and plug it in again |
| The loader refused the image before erasing anything | The firmware it had, started again | That the board runs as before |
| The load failed part way with the board still there | In its loader, firmware not whole | That it starts nothing that is not whole, and to load again |
| The cable was pulled, or the board lost power | If the load had begun: in its loader at the next power-up. If not: its old firmware | To plug it in again; found in its loader, the page offers the load again |
| Every block was in, and the board went away or its loader stopped answering before it was told to run | The new firmware in its flash, not started | That every block is in, and to unplug it and plug it in again: it starts the new firmware if that is whole |
| The firmware was loaded and checked, and the loader is back on USB | In its loader: the watchdog ended three starts | To load other firmware |
| The firmware was loaded and is not on USB after 30 s | Not known | To unplug it and plug it in again |
| The firmware is on USB and has not answered the app in 15 s | Running the new firmware | That the app keeps trying, and to close another program that has its port |
| The firmware was on USB and left it again without answering | Not known, or in its loader if that is what came back | To unplug it and plug it in again, or to load other firmware |
| The firmware answers with another protocol version than the app's | Running, and of no use to this app | Both versions |

Leaving the app from its tray menu waits up to 20 s for a load that is under
way. A load takes the loader's port and the console's port, so `--console`,
`--flash` and `make flash` cannot run beside one.

`--flash` keeps its own copy of step 2 in `Program.cs`. The copy in
`BoardUpdate` has loaded the first board once
([On the board](#on-the-board)).

## Tests

None of these touches a board.

| Run | What it holds |
|---|---|
| `make -C firmware/stm32 test`: `test_boot` | The decision at a start (`fr_boot.h`): every way of arriving, both trips into a loader and back, a request that something else reset the chip ahead of, and the count of starts the watchdog ended |
| `make -C firmware/stm32 test`: `test_loader` | `fr_loader.c` and the image check against pretend flash that behaves as the chip's does, loaded by a pretend PC with the app's own rules through a line that drops, damages and repeats. Images of every size, wrong files, blocks out of turn, power lost inside each erase and each write of a load in turn, the PC gone after each line in turn. Flash checks out only if it is the old image untouched or the new one whole; the loader's own pages and the settings page are compared afterwards |
| `dotnet.exe test` in `app/` | `LoaderClient` against a pretend loader written from this page (`SimulatedLoader`): every line and every answer lost, damaged or sent twice, the board unplugged at each line, wrong files. The lines in `LoaderClientTests` are the ones `test_loader.c` holds the board's loader to |
| The same: `BoardUpdateTests`, `UpdateOfferTests`, `PortGateTests` | The load from the control window against a pretend board (`SimulatedBoard`: the firmware's console and app port, the pretend loader, and the board leaving USB as one and coming back as the other), with the app's real link behind the real gate. A whole load with the link coming back by itself; the board found in its loader after a cut load, after three watchdog resets and with nothing in flash; the load ended at every stage, and the cable pulled at each line the PC sends, each time with the result naming the board's state and the next load going through; a loader that goes deaf after the last block; something else on the loader's USB ID that never stops sending; a wrong file refused; and every row of the table of what the page offers |
| `dotnet.exe Faderunner.dll --demo`, and `--demo --shots FOLDER` | The whole of it in the control window on the pretend board: the offer, a load with its progress, a load cut by unplugging, the board then found in its loader, and a board that speaks another protocol version. `--shots` saves a picture of each |
| `make -C firmware/stm32 test-flash` | The two halves joined: the app's own client (`--flash <file> --stdio`) loads `build/faderunner.bin` into the loader's own logic, built for the PC with pretend flash (`test/loader_host.c`), once as it comes and once with every seventh answer not sent. Flash ends up as the file, byte for byte, with nothing written twice. It needs the app built |
| `make -C firmware/stm32 sim` | Both programs as ARM code in Renode ([firmware.md](firmware.md#run-in-the-emulator)): every start goes through the loader's check and jump, three hangs in a row, `loader` on the console, a file that is not firmware, a load cut off by a power cut, a whole load, and both trips into a stand-in for the chip's loader. The run depends on the RAM mapping: without it the firmware's interrupts run the loader's handlers and the watchdog resets the chip 0.7 s after the jump |

What all of them leave out is the chip: USB, real flash, and the jump on real
hardware. Those have only been seen on the board.

## On the board

The first board, on 2026-12-22, from the
tools' own output and the board's console (*observed*). Loader 1.0.

| What | Seen |
|---|---|
| `make recover HUB=1` on a USB-A port behind the motherboard's hub | Three times: 62,548 bytes in 12 s, the firmware on USB 0.8 to 0.9 s after, about 36 s in all with the 20 s wait. The settings page came through each: the calibration and the tuned settings were as before |
| Power-up on the USB-C port | The firmware starts through the loader's check and jump; heading "Last reset by power-up" |
| `make flash`, a 46 KB image | Twenty loads with no failure, eight on the USB-A port and twelve on the USB-C port: 3.5 to 3.6 s to load and check, the firmware on USB 0.4 to 0.6 s after, 4.1 to 5.0 s in all. No block was sent a second time, and the calibration and settings were unchanged. Windows made the loader's COM port by itself, 0.6 s after `loader` was typed |
| `--flash` with a file that is not firmware | "Nothing was sent." The firmware went on running |
| `loader` typed and nothing loaded | Windows listed `1209:0002`. `make flash` said "The board is in its loader already" and loaded it |
| A load cut off by killing the PC's program | The board stayed in the loader and reported a bad checksum; the next `make flash` loaded it |
| Firmware 0.3.0 and 0.3.1, 64 KB | Loaded on the USB-C port, and the board answered the app afterwards. Not timed |
| Firmware 0.3.2, 64 KB, over 0.3.1 | One load, on a port offering 3 A: 4.9 s to load and check, the firmware on USB 0.6 s after, 6.5 s in all. The console answered afterwards, with all five displays found |
| "Update the board" on the App page: firmware 0.4.1, 68 KB, over 0.3.2, with the app on protocol 3 and the board on 2 | One load, on a port offering 3 A: the loader on USB 1.2 s after the click, 5.2 s to load and check, and the firmware answering the app 7.3 s after the click, with the app not restarted. The calibration and settings were unchanged. The button was pressed through Windows' UI Automation |
| `make flash` with the tray app connected and its App page showing: 0.4.1 over 0.4.1 | One load: 5.2 s to load and check, 5.8 s in all, and the app had the board again 1.4 s after. The app did not get in the way: its page said it could not ask the loader what it holds, because the port was taken |

Not seen on the board:

| What | Tested how far |
|---|---|
| LINK and FAULT taking turns, the 12V LED going dark and no button LED lighting while the loader runs | In the emulator for the pins. Nobody was watching the board |
| The boost enable and the driver inputs on a meter while the loader runs | Read as low in the emulator |
| Power lost in the middle of a load, and the loader staying at the next power-up | On the PC, inside every erase and write. On the board only the PC's program was killed, which leaves the board powered |
| Three watchdog resets in a row leaving the board in the loader, and the firmware taking the count back after 5 s | In the emulator. Not provoked on a board |
| A load while a fader is moving | Not tried. In both loads with the tray app connected the fader was at rest |
| A load from the control window's App page cut off by a pulled cable, and the page then finding the board in its loader | On the PC against the pretend board |
| The second board | Has firmware from before the loader, or none |

[bench.md](bench.md#the-loader) has these as rows.

## What it does not do

- **Get in ahead of firmware that stops without its watchdog firing,** or
  that hangs more than 5 s after every start. Such firmware is started at
  every power-up, and the way in is then the chip's own loader: hold BOOT, tap
  RESET, `make recover HUB=1`. There is no way to ask for the loader by hand at
  power-up.
- **Rule out a page that reads right and is weakly erased.** If the very
  image that is in flash is loaded again and power goes during a page's
  erase, the page can still read as what it held, which is also what it is
  meant to hold, and the checksum passes. The check at every start is the net:
  if such a page later reads wrong, the firmware is not started and the loader
  is there. Loading a different image has no such gap.
- **Replace itself.** A new loader goes in through `make recover`.
- **Protect its pages against other code.** Nothing in the firmware writes any
  page but the settings page. The chip's write protection is not set, because
  the chip's own loader would then need it lifted for every `make recover`.
- **Check who is sending.** Any program on the PC that can open the port can
  load firmware, as any could through the chip's own loader.
