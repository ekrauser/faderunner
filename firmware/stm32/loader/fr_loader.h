/* What the loader says and does on its serial port: docs/loader.md,
 * "Protocol". Plain C with no hardware in it. The chip's side of it is three
 * calls (erase a page, write some bytes, read what is there), so the tests
 * on the PC run this file against pretend flash that can fail and lose power.
 *
 * A PC sends one line and waits for one line back. Every line is
 * `<body>*<crc>` and a newline, the crc being the app protocol's
 * (CRC-16/CCITT-FALSE over the body, four hex digits). Numbers are
 * upper-case hex with no prefix.
 *
 *   INFO                     INFO,<protocol>,<loader>,<base>,<space>,<block>,<why>,<image>,<version>
 *                            (why: ASKED, NOFW or HUNG)
 *   BEGIN,<length>           OK,BEGIN
 *   DATA,<offset>,<bytes>    OK,DATA,<next>
 *   END                      OK,END
 *   RUN                      OK,RUN, then the chip restarts into the firmware
 *   CHIP                     OK,CHIP, then the chip restarts into its own loader
 *
 * and ERR,<what>[,<detail>] when it cannot. Nothing is written outside the
 * firmware's part of flash, whatever is asked. */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "fr_image.h"

#define FR_LOADER_PROTOCOL 1
#define FR_LOADER_VERSION "1.0"

/* The most bytes in one DATA line. One line is then about 540 characters. */
#define FR_LOADER_BLOCK_MAX 256u

/* The longest line taken, without its newline: DATA, an offset of five
 * digits, 512 hex digits, the checksum, and a carriage return. */
#define FR_LOADER_LINE_MAX 536u

/* Room for the longest line sent, which is the answer to INFO. */
#define FR_LOADER_REPLY_MAX 96u

/* The chip, as far as this file needs it. Offsets count from the first byte
 * of the firmware's part of flash. */
typedef struct {
    fr_image_limits_t limits;
    uint32_t page; /* bytes in a flash page */

    /* The firmware's part of flash, readable as memory: limits.space bytes. */
    const uint8_t *flash;

    void *ctx;
    /* Erases the page that starts at offset. False if the chip reported a fault. */
    bool (*erase)(void *ctx, uint32_t offset);
    /* Writes len bytes, an even number at an even offset, to erased flash. */
    bool (*program)(void *ctx, uint32_t offset, const uint8_t *data, uint32_t len);
} fr_loader_port_t;

/* Why the loader is running and has not started the firmware. */
typedef enum {
    FR_LOADER_ASKED,         /* the firmware was told "loader" */
    FR_LOADER_NO_FIRMWARE,   /* nothing in flash that checks out */
    FR_LOADER_FIRMWARE_HUNG, /* the firmware's watchdog ended three starts in a row */
} fr_loader_why_t;

/* What the program around this file has to do once the answer has gone out. */
typedef enum {
    FR_LOADER_GO_ON,
    FR_LOADER_START_FIRMWARE, /* reset the chip; the firmware checked out a moment ago */
    FR_LOADER_START_CHIP_LOADER, /* reset the chip into its built-in loader */
} fr_loader_action_t;

typedef struct {
    const fr_loader_port_t *port;
    fr_loader_why_t why;

    char line[FR_LOADER_LINE_MAX + 1];
    uint16_t len;
    bool overflow;

    enum { FR_LOADER_IDLE, FR_LOADER_LOADING, FR_LOADER_DONE } state;
    uint32_t length; /* of the image being loaded, from BEGIN */
    uint32_t next;   /* the first offset not written yet */

    fr_loader_action_t action;

    /* For the LEDs and the tests. */
    uint32_t lines_taken;
    uint32_t lines_refused;
    uint32_t blocks_written;
} fr_loader_t;

void fr_loader_init(fr_loader_t *loader, const fr_loader_port_t *port, fr_loader_why_t why);

/* Forgets half a line. Call it when a program opens or closes the port. */
void fr_loader_line_reset(fr_loader_t *loader);

/* Takes one byte from the PC. When it ends a line, the line is acted on and
 * the answer, newline included, is put in reply: the return value is its
 * length, 0 when there is nothing to send. reply has to hold
 * FR_LOADER_REPLY_MAX bytes. Erasing and writing happen inside this call:
 * it can take as long as a page erase, 40 ms. */
size_t fr_loader_byte(fr_loader_t *loader, uint8_t byte, char *reply);

/* What the last line asked for beyond its answer. Send the answer first. */
fr_loader_action_t fr_loader_action(const fr_loader_t *loader);

/* True between a BEGIN and the END that closes it. */
bool fr_loader_loading(const fr_loader_t *loader);
