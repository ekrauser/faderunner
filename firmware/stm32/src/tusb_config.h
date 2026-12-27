/* Settings for the TinyUSB stack: a full-speed device with two serial ports
 * and a MIDI port. */
#pragma once

#include "usb.h"

#define CFG_TUSB_MCU OPT_MCU_STM32F0
#define CFG_TUSB_OS OPT_OS_NONE
#define CFG_TUSB_DEBUG 0

#define CFG_TUD_ENABLED 1
#define CFG_TUD_MAX_SPEED OPT_MODE_FULL_SPEED
#define CFG_TUD_ENDPOINT0_SIZE 64

#define CFG_TUSB_MEM_SECTION
#define CFG_TUSB_MEM_ALIGN __attribute__((aligned(4)))

/* The number of serial ports: USB_PORT_COUNT in usb.h. It has to be a plain
 * number here because the stack tests it in #if; usb.c checks the two agree. */
#define CFG_TUD_CDC 2
#define CFG_TUD_MSC 0
#define CFG_TUD_HID 0
#define CFG_TUD_MIDI 1
#define CFG_TUD_VENDOR 0

/* Room for what the app sends in one go after the handshake: five SLOT lines
 * and their LED lines, about 300 bytes. A full buffer is not an error, the
 * PC is made to wait; this only saves it the waiting. */
#define CFG_TUD_CDC_RX_BUFSIZE 256
#define CFG_TUD_CDC_TX_BUFSIZE USB_SERIAL_BUFFER
#define CFG_TUD_CDC_EP_BUFSIZE 64

/* Two USB packets each way: 32 pieces of a message, 96 bytes at most. A full
 * buffer is not an error here either. */
#define CFG_TUD_MIDI_RX_BUFSIZE 128
#define CFG_TUD_MIDI_TX_BUFSIZE 128
#define CFG_TUD_MIDI_EP_BUFSIZE 64
