/* The board's two USB serial ports. */
#pragma once

#include <stdbool.h>
#include <stddef.h>

/* The ID Windows and Linux see. 1209:0001 is the pid.codes test ID: for private
 * testing only, and never on a device that is given to anyone. The firmware
 * needs an ID of its own before then (docs/firmware.md, "Console"). The
 * Windows app looks for this ID: app/Faderunner.App/SerialDevice.cs holds the
 * same two numbers. */
#define USB_VENDOR_ID 0x1209
#define USB_PRODUCT_ID 0x0001

/* One USB device with two serial ports. Windows gives each a COM port of its
 * own and tells them apart by the number of the USB interface each starts at,
 * which is fixed by the order here: the app's port is interface 0 (MI_00), the
 * console is interface 2 (MI_02). */
typedef enum {
    USB_PORT_APP = 0, /* the protocol the Windows app speaks (docs/protocol.md) */
    USB_PORT_CONSOLE, /* text for a person, and the bench keys */
    USB_PORT_COUNT,
} usb_port_t;

/* How much text can wait for the PC on each port. One pass of the main loop
 * never queues more than this on the console; the worst is a power change and
 * the once-a-second report landing together, about 1000 bytes. */
#define USB_SERIAL_BUFFER 1280

/* Detaches from the PC for a moment, then starts the stack. */
void usb_start(void);

/* Call every pass of the main loop. */
void usb_task(void);

/* True while a program on the PC has the port open. */
bool usb_serial_open(usb_port_t port);

/* Queues bytes for the PC. Returns false, and sends none of them, if the port
 * is not open or the buffer has no room for all of them. */
bool usb_serial_write(usb_port_t port, const char *text, size_t len);

/* The next byte the PC sent, or -1. */
int usb_serial_read(usb_port_t port);

/* Throws away what is still queued for the PC. Called when a program opens
 * the port: what the last program did not take is not for the next one. */
void usb_serial_discard(usb_port_t port);
