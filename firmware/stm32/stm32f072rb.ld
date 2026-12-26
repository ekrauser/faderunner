/* STM32F072RBT6: 128 KB of flash, 16 KB of RAM. One script for both
 * programs: the loader (built with -DFR_LINK_LOADER) and the firmware. The
 * Makefile runs it through the C preprocessor first, so the addresses are
 * the ones in src/fr_layout.h and are written nowhere else. The section and
 * symbol names are the ones ST's startup file (startup_stm32f072xb.s)
 * expects. */
#include "fr_layout.h"

ENTRY(Reset_Handler)

MEMORY
{
#ifdef FR_LINK_LOADER
    /* The first 16 KB of flash. */
    FLASH (rx)  : ORIGIN = FR_FLASH_BASE, LENGTH = FR_LOADER_BYTES
    RAM   (rwx) : ORIGIN = FR_RAM_BASE, LENGTH = FR_KEPT_AT - FR_RAM_BASE
#else
    /* From the loader's end to the settings page, less the four bytes of
     * checksum that tools/fr_image.py puts on the image's end. */
    FLASH (rx)  : ORIGIN = FR_APP_BASE, LENGTH = FR_APP_SPACE - 4
    /* The start of RAM is the firmware's copy of its interrupt table
     * (board.c, SystemInit): nothing else may be put there. */
    RAM   (rwx) : ORIGIN = FR_RAM_BASE + FR_VECTORS_BYTES, LENGTH = FR_KEPT_AT - FR_RAM_BASE - FR_VECTORS_BYTES
#endif
    /* The last 16 bytes of RAM, above the stack, are not in either region:
     * one word there survives a reset (src/fr_boot.h), and both programs
     * reach it by its address. The chip's own loader uses the first 6 KB of
     * RAM while it runs and leaves 0x20001800 and up alone (AN2606). */
}

/* The stack starts below the kept words at the top of RAM and grows down.
 * The link fails if less than this is left for it above the variables. */
_estack = ORIGIN(RAM) + LENGTH(RAM);
_min_stack = 0x800;

SECTIONS
{
    .isr_vector :
    {
        . = ALIGN(4);
        KEEP(*(.isr_vector))
        . = ALIGN(4);
    } > FLASH
    ASSERT(SIZEOF(.isr_vector) == FR_VECTORS_BYTES, "the interrupt table is not the size fr_layout.h says")

    /* The firmware's header (src/fr_header.c), straight after the table,
     * where the loader looks for it. The loader has none. */
    .fr_header :
    {
        KEEP(*(.fr_header))
    } > FLASH

    .text :
    {
        . = ALIGN(4);
        *(.text)
        *(.text*)
        *(.glue_7)
        *(.glue_7t)
        *(.eh_frame)
        KEEP(*(.init))
        KEEP(*(.fini))
        . = ALIGN(4);
    } > FLASH

    .rodata :
    {
        . = ALIGN(4);
        *(.rodata)
        *(.rodata*)
        . = ALIGN(4);
    } > FLASH

    .ARM.extab :
    {
        *(.ARM.extab* .gnu.linkonce.armextab.*)
    } > FLASH

    .ARM.exidx :
    {
        __exidx_start = .;
        *(.ARM.exidx*)
        __exidx_end = .;
    } > FLASH

    .preinit_array :
    {
        PROVIDE_HIDDEN(__preinit_array_start = .);
        KEEP(*(.preinit_array*))
        PROVIDE_HIDDEN(__preinit_array_end = .);
    } > FLASH

    .init_array :
    {
        PROVIDE_HIDDEN(__init_array_start = .);
        KEEP(*(SORT(.init_array.*)))
        KEEP(*(.init_array*))
        PROVIDE_HIDDEN(__init_array_end = .);
    } > FLASH

    .fini_array :
    {
        PROVIDE_HIDDEN(__fini_array_start = .);
        KEEP(*(SORT(.fini_array.*)))
        KEEP(*(.fini_array*))
        PROVIDE_HIDDEN(__fini_array_end = .);
    } > FLASH

    /* Initial values of the variables: stored in flash, copied to RAM at start. */
    _sidata = LOADADDR(.data);

    .data :
    {
        . = ALIGN(4);
        _sdata = .;
        *(.data)
        *(.data*)
        . = ALIGN(4);
        _edata = .;
    } > RAM AT > FLASH

    .bss (NOLOAD) :
    {
        . = ALIGN(4);
        _sbss = .;
        __bss_start__ = .;
        *(.bss)
        *(.bss*)
        *(COMMON)
        . = ALIGN(4);
        _ebss = .;
        __bss_end__ = .;
    } > RAM

    /* Reserves the stack's room, so running out of RAM is a link error. */
    .stack_room (NOLOAD) :
    {
        . = ALIGN(8);
        PROVIDE(end = .);
        PROVIDE(_end = .);
        . = . + _min_stack;
        . = ALIGN(8);
    } > RAM

    .ARM.attributes 0 : { *(.ARM.attributes) }
}
