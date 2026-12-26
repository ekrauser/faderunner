/* Settings for the TinyUSB stack in the loader: a full-speed device with
 * one serial port. */
#pragma once

#define CFG_TUSB_MCU OPT_MCU_STM32F0
#define CFG_TUSB_OS OPT_OS_NONE
#define CFG_TUSB_DEBUG 0

#define CFG_TUD_ENABLED 1
#define CFG_TUD_MAX_SPEED OPT_MODE_FULL_SPEED
#define CFG_TUD_ENDPOINT0_SIZE 64

#define CFG_TUSB_MEM_SECTION
#define CFG_TUSB_MEM_ALIGN __attribute__((aligned(4)))

#define CFG_TUD_CDC 1
#define CFG_TUD_MSC 0
#define CFG_TUD_HID 0
#define CFG_TUD_MIDI 0
#define CFG_TUD_VENDOR 0

/* One line from the PC is up to 540 bytes and is read as it comes, so this
 * only has to hold what arrives while a page is being erased. A full buffer
 * is not an error: the PC is made to wait. An answer is under 100 bytes. */
#define CFG_TUD_CDC_RX_BUFSIZE 256
#define CFG_TUD_CDC_TX_BUFSIZE 256
#define CFG_TUD_CDC_EP_BUFSIZE 64
