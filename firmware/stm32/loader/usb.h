/* The loader's one USB serial port. */
#pragma once

#include <stdbool.h>
#include <stddef.h>

/* The ID the PC sees while the loader runs. 1209:0002 is a pid.codes test
 * ID like the firmware's 1209:0001 (src/usb.h): for private testing only,
 * and never on a device that is given to anyone (https://pid.codes/1209/0002/,
 * read 2026-12-21). It differs from the firmware's so that Windows keeps the
 * two apart: one device with two serial ports, the other with one. The
 * Windows app looks for this ID: app/Faderunner.App/SerialDevice.cs holds
 * the same two numbers. */
#define LOADER_USB_VENDOR_ID 0x1209
#define LOADER_USB_PRODUCT_ID 0x0002

/* Detaches from the PC for a moment, then starts the stack. */
void usb_start(void);

/* Call every pass of the main loop. */
void usb_task(void);

/* True while a program on the PC has the port open. */
bool usb_serial_open(void);

/* Queues bytes for the PC. False, and none of them sent, if the port is not
 * open or has no room for all of them. */
bool usb_serial_write(const char *text, size_t len);

/* True when everything queued has been handed to the PC. */
bool usb_serial_sent(void);

/* The next byte the PC sent, or -1. */
int usb_serial_read(void);
