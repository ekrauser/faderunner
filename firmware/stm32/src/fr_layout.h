/* Where everything is in the chip's memory. The loader, the firmware, the
 * tests and both linker scripts take it from here: the scripts are run
 * through the C preprocessor first, so this file holds plain numbers and
 * nothing else that a linker script could not read.
 *
 *   0x08000000   the loader, 16 KB                       (firmware/stm32/loader)
 *   0x08004000   the firmware, 110 KB at most            (firmware/stm32/src)
 *   0x0801F800   the settings and calibrations, 2 KB     (board_store_write)
 *
 *   0x20000000   the firmware's copy of its interrupt table, 192 bytes
 *   0x200000C0   variables, then the stack
 *   0x20003FF0   16 bytes that survive a reset: two words of fr_boot.h
 *
 * docs/loader.md has the reasons. */
#ifndef FR_LAYOUT_H
#define FR_LAYOUT_H

/* STM32F072RB: 128 KB of flash in 2 KB pages, 16 KB of RAM. */
#define FR_FLASH_BASE 0x08000000
#define FR_FLASH_BYTES 0x20000
#define FR_PAGE_BYTES 0x800
#define FR_RAM_BASE 0x20000000
#define FR_RAM_BYTES 0x4000

/* The loader: the first eight pages. It is never written by a load. */
#define FR_LOADER_BYTES 0x4000

/* The firmware: from the loader's end to the settings page. */
#define FR_APP_BASE 0x08004000
#define FR_APP_SPACE 0x1B800

/* The last page: what the firmware keeps when the power goes. A load leaves
 * it alone. */
#define FR_STORE_AT 0x0801F800

/* This chip has 16 system vectors and 32 interrupts, and cannot be told
 * where its table is: it is always read from address 0. The firmware copies
 * its own table to the start of RAM and has RAM shown at address 0 (ST
 * AN4065 Rev 1, section 5: "reserve 48 word starting in RAM @ 0x20000000"). */
#define FR_VECTORS_BYTES 0xC0

/* The words that survive a reset, above the stack. The chip's own loader
 * uses the first 6 KB of RAM and leaves 0x20001800 and up alone (AN2606).
 * The first says what the next start is to do; the second counts the starts
 * that the firmware's watchdog ended (fr_boot.h). */
#define FR_KEPT_AT 0x20003FF0
#define FR_KEPT_STRIKES_AT 0x20003FF4
#define FR_KEPT_BYTES 0x10

#endif
