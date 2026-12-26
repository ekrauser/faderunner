/* What happens in the first instructions after a reset: start the firmware,
 * stay in the loader, go into the chip's built-in loader, or reset the chip
 * once more. Plain C with no hardware in it, so the PC tests run it.
 *
 * The loader (firmware/stm32/loader) is what runs first, and it makes the
 * decision. The firmware only leaves it a word to find: one word of RAM that
 * neither program's start-up code copies or clears. That word survives a
 * reset of the chip and is lost, to anything at all, when power is.
 *
 * Two loaders are spoken of here (docs/loader.md):
 *
 * - The loader: ours, at the start of flash. It takes new firmware over a
 *   USB serial port. The firmware's "loader" command asks for it.
 * - The chip's loader: ST's, in the chip's own memory. It can write all of
 *   flash, our loader included, and is the way back when ours is damaged
 *   or has to be replaced. "loader chip" asks for it, or BOOT held through
 *   a RESET. Told to leave, it jumps to the start of flash (AN3156, 5.5)
 *   without a reset, which is the third case below. */
#pragma once

#include <stdbool.h>
#include <stdint.h>

/* The values the kept word takes. Anything else means nothing. */
#define FR_BOOT_REQUEST_CHIP 0xB007104Du     /* the chip's loader is wanted, and the chip was reset to get there clean */
#define FR_BOOT_REQUEST_STAY 0x57A710ADu     /* the loader is wanted: stay in it and do not start the firmware */
#define FR_BOOT_IN_CHIP_LOADER 0x10ADE41Bu   /* the chip's loader was started from here; no reset has been seen since */
#define FR_BOOT_LEFT_CHIP_LOADER 0x1EF710ADu /* this start is the first after the chip's loader; taken by fr_boot_left */
#define FR_BOOT_LEFT_LOADER 0x1EF70AD2u      /* this start is the first after the loader; taken by fr_boot_left */

typedef enum {
    FR_BOOT_RUN,        /* start the firmware, if it checks out; stay in the loader if it does not */
    FR_BOOT_STAY,       /* stay in the loader: it was asked for */
    FR_BOOT_ENTER_CHIP, /* jump to the chip's loader */
    FR_BOOT_RESET,      /* reset the chip: the chip's loader jumped here and left the chip as it had set it up */
} fr_boot_action_t;

/* True when the chip's own loader has just jumped to the start of flash,
 * with no reset: its memory is still what the chip shows at address 0, or
 * the word says it was started from here and no reset is on record since.
 * The chip is then as that loader set it up, its interrupts perhaps still
 * on. The loader asks this before its own memory is set up, which is when
 * firmware 0.1.0 asked it and what was seen working on the board, and
 * resets the chip at once if it is so. */
static inline bool fr_boot_jumped_from_chip_loader(uint32_t word, bool any_reset, bool chip_loader_mapped)
{
    return chip_loader_mapped || (word == FR_BOOT_IN_CHIP_LOADER && !any_reset);
}

/* software_reset: the reset that led here was one a program asked for.
 * any_reset: a reset of any kind is on record since the record was last cleared.
 * chip_loader_mapped: the chip started in its own loader (BOOT held), which then jumped here. */
static inline fr_boot_action_t fr_boot_decide(uint32_t *word, bool software_reset, bool any_reset,
                                              bool chip_loader_mapped)
{
    if (fr_boot_jumped_from_chip_loader(*word, any_reset, chip_loader_mapped)) {
        /* A reset brings the chip up from flash with everything as a reset
         * leaves it. The word is left alone: after the reset it is what
         * says the chip's loader has been left. */
        return FR_BOOT_RESET;
    }
    if (*word == FR_BOOT_REQUEST_CHIP || *word == FR_BOOT_REQUEST_STAY) {
        bool chip = *word == FR_BOOT_REQUEST_CHIP;
        if (!software_reset) {
            /* Asked for, but something else reset the chip first. Not acted
             * on: a request must not wait in RAM for a later reset to find. */
            *word = 0;
            return FR_BOOT_RUN;
        }
        *word = chip ? FR_BOOT_IN_CHIP_LOADER : 0;
        return chip ? FR_BOOT_ENTER_CHIP : FR_BOOT_STAY;
    }
    if (*word == FR_BOOT_IN_CHIP_LOADER) {
        /* A reset is on record, or the first lines would have answered. */
        *word = FR_BOOT_LEFT_CHIP_LOADER;
        return FR_BOOT_RUN;
    }
    return FR_BOOT_RUN;
}

/* The second kept word: how many starts in a row the firmware's watchdog
 * has ended. Firmware whose bytes are whole can still hang at its start,
 * before its USB is up and before anyone can type "loader"; its watchdog
 * then resets the chip, the loader starts it again, and so on for ever.
 * So the loader counts, and after the third such start in a row it keeps
 * the chip, where new firmware can be loaded. The firmware takes the count
 * back once it has run for a few seconds (fr_boot_well), so three watchdog
 * resets a week apart are three ones, not a three. */
#define FR_BOOT_STRIKES_TAG 0x57A1E500u /* the top 24 bits of a count; anything else is no count */
#define FR_BOOT_STRIKES_OUT 3u

/* Asked by the loader on its way to starting the firmware. watchdog_reset:
 * the reset that led here was the watchdog's. True when the firmware has
 * had its three starts; the count then starts again, so that being told to
 * run it, or a reset by hand, gives it three more. */
static inline bool fr_boot_struck_out(uint32_t *strikes, bool watchdog_reset)
{
    uint32_t count = (*strikes & 0xFFFFFF00u) == FR_BOOT_STRIKES_TAG ? (*strikes & 0xFFu) : 0;
    count = watchdog_reset ? count + 1u : 0;
    if (count >= FR_BOOT_STRIKES_OUT) {
        *strikes = 0;
        return true;
    }
    *strikes = FR_BOOT_STRIKES_TAG | count;
    return false;
}

/* For the firmware, once it has run a while: the count is taken back. */
static inline void fr_boot_well(uint32_t *strikes)
{
    *strikes = 0;
}

typedef enum {
    FR_BOOT_LEFT_NOTHING, /* an ordinary start */
    FR_BOOT_LEFT_OURS,    /* the first start after the loader loaded firmware, or was told to run it */
    FR_BOOT_LEFT_CHIPS,   /* the first start after a stay in the chip's loader */
} fr_boot_left_t;

/* For the firmware: which loader this start follows. Says so once. */
static inline fr_boot_left_t fr_boot_left(uint32_t *word)
{
    fr_boot_left_t left = *word == FR_BOOT_LEFT_LOADER         ? FR_BOOT_LEFT_OURS
                          : *word == FR_BOOT_LEFT_CHIP_LOADER ? FR_BOOT_LEFT_CHIPS
                                                               : FR_BOOT_LEFT_NOTHING;
    if (left != FR_BOOT_LEFT_NOTHING) {
        *word = 0;
    }
    return left;
}
