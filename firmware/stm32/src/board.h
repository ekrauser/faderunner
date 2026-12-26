/* The assembled board (docs/pcb.md): pins, clock, analog inputs, motor
 * drivers, touch, displays, button LEDs, the kept settings, watchdog.
 * Everything that touches a register is in board.c; nothing else includes
 * the chip's header. */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* Channels in the order of the board's silkscreen: faders 1 to 4, then the
 * master. docs/protocol.md numbers them differently (0 is the master); the
 * program maps one to the other. */
#define BOARD_CHANNELS 5

/* What went wrong in board_init. Any of them is reported on the console. */
#define BOARD_ERR_CLOCK 0x01u /* the 48 MHz oscillator did not start: no USB, and everything runs at 8 MHz */
#define BOARD_ERR_ADC 0x02u   /* the converter did not calibrate or did not come ready */
#define BOARD_ERR_WATCHDOG 0x04u /* the watchdog did not take its settings: its period is not known */

/* Reset causes, as board_reset_cause reports them. */
#define BOARD_RESET_POWER_ON 0x01u
#define BOARD_RESET_PIN 0x02u /* the RESET button, or a programmer */
#define BOARD_RESET_WATCHDOG 0x04u
#define BOARD_RESET_SOFTWARE 0x08u /* a program reset the chip, and not on the way out of a loader */
#define BOARD_RESET_OTHER 0x10u
#define BOARD_RESET_LOADER 0x20u /* the first start after the loader: new firmware, as a rule */
#define BOARD_RESET_CHIP_LOADER 0x40u /* the first start after a stay in the chip's own loader */

/* Puts every output in its safe state first (boost off, all ten driver inputs
 * low, button LEDs off), starts the watchdog, then the clock, the tick and
 * the peripherals. Returns BOARD_ERR_ bits. From here on board_watchdog_feed
 * has to be called at least every 200 ms. board_control_tick is not called
 * until board_control_start. */
uint8_t board_init(void);

/* Milliseconds since board_init. Wraps after 49 days. */
uint32_t board_millis(void);

/* Waits, feeding the watchdog as the tick advances. */
void board_delay_ms(uint32_t ms);

/* Lets go of the USB data line's pull-up, so the PC sees the board unplugged.
 * The USB stack pulls it up again when it starts. Not to be called if
 * board_init reported BOARD_ERR_CLOCK: the USB block has no clock then. */
void board_usb_detach(void);

uint8_t board_reset_cause(void);

/* Restarts the chip into the loader, the program at the start of flash that
 * takes new firmware over USB (docs/loader.md). Does not return. The reset
 * lets go of every pin, so the boost goes off with it. The loader keeps the
 * chip until the PC tells it to run the firmware, USB is unplugged, or RESET
 * is tapped. */
void board_enter_loader(void);

/* The same into the chip's own built-in loader, which can write all of
 * flash, the loader included (docs/firmware.md, "The chip's own loader").
 * The chip stays there until the PC tells that loader to leave, USB is
 * unplugged, or RESET is tapped. */
void board_enter_chip_loader(void);

/* Tells the loader the firmware is well. The loader counts the starts that
 * the watchdog ended, and after three in a row keeps the chip to itself
 * (fr_boot.h); this takes the count back. Call it once, when the loop and
 * the control tick have both run for a few seconds. */
void board_firmware_well(void);

/* The chip's 96-bit serial number. */
void board_uid(uint32_t uid[3]);

/* The watchdog resets the chip if it is not fed for about a quarter of a
 * second (200 to 333 ms), which lets go of the boost enable and of every
 * driver input. board_init starts it, and it cannot be stopped. Feed it only
 * from code that has just seen the control tick run: a loop that spins while
 * the power rules stand still must not keep it quiet. If the tick stops, the
 * reset that follows is also what takes the drive off the motors. */
void board_watchdog_feed(void);

void board_led_link(bool on);
void board_led_fault(bool on);

/* Holds off every interrupt, the control tick included, for the few
 * instructions it takes to copy something the tick also uses. board_unlock
 * takes what board_lock returned. */
uint32_t board_lock(void);
void board_unlock(uint32_t key);

/* The longest that lock has been held since this was last asked, in
 * microseconds. Call it from the loop. */
uint32_t board_lock_longest_us(void);

/* ---- The control tick ------------------------------------------------------------- */

/* One motor PWM period is this many counts of the 48 MHz clock: 24 kHz. A
 * compare value of 0 holds a driver input low, this much or more holds it
 * high, and anything between is the time it is high in each period. */
#define BOARD_PWM_TOP 2000u

/* What the 1 ms tick interrupt reads. The tick and the PWM run from the same
 * clock and a millisecond is exactly 24 PWM periods, so the readings are
 * taken at the same point of the PWM period every time. */
typedef struct {
    bool ok;                        /* every conversion answered */
    uint16_t wiper[BOARD_CHANNELS]; /* counts, 0 to 4095 */
    uint16_t barrel;                /* counts at PA5: a fifth of the barrel jack's voltage */
    uint16_t cc;                    /* counts at PC5: half the live USB-C CC voltage */
    uint16_t vrefint;               /* the chip's own reference, for working out the 3.3 V supply; 0 when not read this time */
} board_sample_t;

/* What it does with them. It starts as all zero: boost off, every driver
 * input low, LEDs dark. */
typedef struct {
    bool boost;                   /* PB11. The board's own pull-down holds it off whenever this pin is not driven */
    bool leds;                    /* false: all five button LEDs dark, whatever board_button_led was told */
    uint16_t in1[BOARD_CHANNELS]; /* compare values for the ten driver inputs */
    uint16_t in2[BOARD_CHANNELS];
} board_drive_t;

/* Written by the program, not by board.c: called from the tick interrupt with
 * the readings, and what it puts in drive is on the pins before the interrupt
 * ends. It must not wait for anything. */
void board_control_tick(const board_sample_t *sample, board_drive_t *drive);

/* Starts the motor timers, with every input low, and the calls to
 * board_control_tick. The program calls it once its own state is ready. */
void board_control_start(void);

/* How many times board_control_tick has been called. The loop watches it move. */
uint32_t board_control_ticks(void);

/* The longest the tick interrupt has taken since this was last asked, in
 * microseconds: readings, board_control_tick and the pins, and any button
 * LED interrupt that came in the middle. It has 1000. */
uint32_t board_control_longest_us(void);

/* The 3.3 V analog supply in millivolts, from a vrefint reading and the
 * chip's factory calibration. 3300 if either is not believable. Readings are
 * turned into millivolts with fr_scale.h. */
uint16_t board_vdda_mv(uint16_t vrefint_raw);

/* The motor current limit, 300 to 1030 mA; values outside are clamped. Sets
 * PA4 to three times the VREF the drivers need. Returns the limit set. */
uint16_t board_ilim_set(uint16_t ma, uint16_t vdda_mv);

/* ---- Buttons and their LEDs ------------------------------------------------------- */

/* Mute buttons: bit n set means channel n's button is pressed. Not debounced. */
uint8_t board_buttons(void);

/* How bright a button LED is: 0 is dark, 64 is fully on. The LED is switched
 * 125 times a second, so anything between looks dimmed. */
void board_button_led(uint8_t channel, uint8_t sixtyfourths);

/* ---- Touch ------------------------------------------------------------------------ */

/* Call often. It reads the five levers in turn, but only while every driver
 * input is held low and has been for 5 ms: a reading is not started while a
 * motor is driven, and one that a motor starts during is thrown away,
 * because the motors' switching gets into the reading (docs/pcb.md). The
 * count falls when a finger is on the lever. 0 means no reading: the count
 * ran to its limit, which is what an electrode of under about 2 pF gives. */
void board_touch_task(uint32_t now_ms);
uint16_t board_touch_count(uint8_t channel);

/* How many readings this lever has given since the start. The program
 * compares it with the number it last saw to know there is a new one. */
uint32_t board_touch_readings(uint8_t channel);

/* For the console's touchtest: how much of the motors' switching really gets
 * into a reading. While a channel is given, its lever is also read with a
 * motor driven. Those readings are kept apart from the ones above, so nothing
 * acts on them. -1 stops it. */
void board_touch_spy(int8_t channel);

/* How many such readings there have been, each taken with a motor driven at
 * its start and at its end. count is the last one; 0 means it did not finish. */
uint32_t board_touch_spied(uint16_t *count);

/* ---- Displays --------------------------------------------------------------------- */

/* One I2C write to all five displays at the same time: start, the address,
 * the control byte, then n bytes for each display from its own buffer, stop.
 * The five share the clock pin and each has its own data pin, so one pass
 * over the clock sends five different bytes. Returns bit n set if display n
 * acknowledged every byte: a display that is not plugged in does not. Takes
 * about 45 µs a byte (estimate: not measured on the board). */
uint8_t board_oled_write(uint8_t address, uint8_t control, const uint8_t *const data[BOARD_CHANNELS], size_t n);

/* ---- What is kept when the power goes --------------------------------------------- */

#define BOARD_STORE_BYTES 512

/* The last 2 KB page of flash holds the settings. Reading it is a copy. */
void board_store_read(uint8_t bytes[BOARD_STORE_BYTES]);

/* Erases the page and writes it again: up to 60 ms, during which the chip
 * can run nothing at all, the control tick included. Call it only with every
 * motor off. False if the page does not read back as written. */
bool board_store_write(const uint8_t bytes[BOARD_STORE_BYTES]);
