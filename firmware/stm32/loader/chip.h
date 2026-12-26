/* The chip, as far as the loader needs it. Everything that touches a
 * register is in chip.c. */
#pragma once

#include <stdbool.h>
#include <stdint.h>

/* How the chip got to the loader's first instruction. */
typedef struct {
    bool software_reset;     /* a program asked for the reset */
    bool watchdog_reset;     /* the watchdog's reset is on record */
    bool any_reset;          /* a reset of any kind is on record */
    bool chip_loader_mapped; /* the chip started in its own loader, which jumped here */
} chip_start_t;

/* Reads that, and changes nothing a later program could notice. */
void chip_start_read(chip_start_t *start);

/* The two words that survive a reset (src/fr_boot.h): what the next start
 * is to do, and how many starts in a row the firmware's watchdog ended. */
uint32_t *chip_kept_word(void);
uint32_t *chip_kept_strikes(void);

/* Hands the chip to the firmware, as a reset left it. Only for the first
 * instructions after a reset, before chip_init. Does not return. */
void chip_start_firmware(uint32_t stack, uint32_t entry) __attribute__((noreturn));

/* Hands the chip to its own built-in loader. Only for the first
 * instructions after a reset, before chip_init. Does not return. */
void chip_start_chip_loader(void) __attribute__((noreturn));

void chip_reset(void) __attribute__((noreturn));

/* For a stay in the loader: boost off, every driver input low, every LED
 * dark, then the 48 MHz clock and a millisecond tick. False if the clock
 * did not start, and then there is no USB. */
bool chip_init(void);

uint32_t chip_millis(void);
void chip_led_link(bool on);
void chip_led_fault(bool on);
void chip_uid(uint32_t uid[3]);

/* Lets go of the USB data line's pull-up, so the PC sees the board unplugged. */
void chip_usb_detach(void);

/* The firmware's part of flash, as memory, and the two things done to it.
 * Offsets count from its first byte. Both refuse anything outside it. */
const uint8_t *chip_flash(void);
bool chip_flash_erase(void *ctx, uint32_t offset);
bool chip_flash_program(void *ctx, uint32_t offset, const uint8_t *data, uint32_t len);
