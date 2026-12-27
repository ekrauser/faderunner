/* The serial protocol, as docs/protocol.md defines it. Plain C, no hardware. */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define FR_PROTOCOL_VERSION 4
#define FR_CHANNELS 5
#define FR_MASTER_CHANNEL 0
#define FR_MAX_LEVEL 1000
#define FR_MAX_NAME 24       /* bytes */
#define FR_MAX_SECOND_LINE 64 /* bytes: a channel's second line of text */
#define FR_MAX_LINE 96       /* bytes, including CRC and newline */
#define FR_MAX_TEXT 86       /* bytes: the longest LOG text that fits a line */
#define FR_MAX_MIDI 42       /* bytes of MIDI in one line: 84 hex digits */
#define FR_MAX_METER 100     /* a full meter bar */
#define FR_MAX_BRIGHTNESS 100
#define FR_METER_BARS (FR_CHANNELS * 2) /* left and right for every channel */

/* What a channel holds. The numbers are the ones on the wire. A light is off
 * where the others are muted, lights its button while it is on, and has no
 * level meter. A track is a music program's channel strip: its fader has a
 * scale of its own, so it is shown without a percentage. A controller is a
 * plain MIDI controller: it has no level meter, and what the others call
 * muted is its button switched on. */
typedef enum {
    FR_KIND_PROGRAM = 0,
    FR_KIND_OUTPUT = 1,
    FR_KIND_MICROPHONE = 2,
    FR_KIND_LIGHT = 3,
    FR_KIND_TRACK = 4,
    FR_KIND_CONTROLLER = 5,
} fr_kind_t;

#define FR_KIND_MAX FR_KIND_CONTROLLER

/* False for what makes no sound: a light and a controller. */
static inline bool fr_kind_has_meter(fr_kind_t kind)
{
    return kind != FR_KIND_LIGHT && kind != FR_KIND_CONTROLLER;
}

/* What a button LED does. The numbers are the ones on the wire. */
typedef enum {
    FR_LED_FOLLOW = 0,     /* lit while the channel is muted, for a light and a controller while it is on: the
                              state after HELLO and after SLOT */
    FR_LED_OFF = 1,
    FR_LED_ON = 2,
    FR_LED_BLINK_SLOW = 3, /* 1 Hz */
    FR_LED_BLINK_FAST = 4, /* 4 Hz */
    FR_LED_PULSE = 5,      /* fades up and down over 2 s */
} fr_led_mode_t;

#define FR_LED_MODE_MAX FR_LED_PULSE

typedef enum {
    FR_MSG_HELLO,        /* PC to device: version */
    FR_MSG_DEVICE_HELLO, /* device to PC: version, text = firmware, channels */
    FR_MSG_SLOT,         /* channel, flag = assigned, level, muted, kind, text = name */
    FR_MSG_LEVEL,        /* channel, level */
    FR_MSG_MUTE,         /* channel, muted */
    FR_MSG_LED,          /* channel, mode, brightness */
    FR_MSG_METER,        /* meter: left and right bar for channels 0 to 4 */
    FR_MSG_TEXT,         /* channel, text = second line */
    FR_MSG_PING,
    FR_MSG_PONG,
    FR_MSG_TOUCH,        /* channel, flag = touched */
    FR_MSG_POSITION,     /* channel, level */
    FR_MSG_BUTTON,       /* channel, flag = pressed */
    FR_MSG_LOG,          /* text */
    FR_MSG_MIDI,         /* both ways: midi, midi_len */
} fr_msg_type_t;

typedef struct {
    fr_msg_type_t type;
    uint16_t version;
    uint8_t channels;
    uint8_t channel;
    bool flag;
    bool muted;
    uint16_t level;
    uint8_t kind;       /* fr_kind_t */
    uint8_t mode;       /* fr_led_mode_t */
    uint8_t brightness; /* 0 to 100 */
    uint8_t meter[FR_METER_BARS];
    char text[FR_MAX_TEXT + 1];
    uint8_t midi_len;   /* 1 to FR_MAX_MIDI */
    uint8_t midi[FR_MAX_MIDI];
} fr_msg_t;

/* CRC-16/CCITT-FALSE: polynomial 0x1021, initial value 0xFFFF, no reflection. */
uint16_t fr_crc16(const uint8_t *data, size_t len);

/* Writes the whole line, newline included. Returns its length, or 0 if it does not fit. */
size_t fr_encode(const fr_msg_t *msg, char *out, size_t out_size);

/* Decodes one line, without its newline. False for anything malformed. */
bool fr_decode(const char *line, size_t len, fr_msg_t *msg);

/* Cuts a byte stream into lines. An overlong line is dropped whole. */
typedef struct {
    char buf[FR_MAX_LINE];
    size_t len;
    bool overflow;
} fr_framer_t;

typedef void (*fr_line_cb_t)(const char *line, size_t len, void *ctx);

void fr_framer_init(fr_framer_t *f);
void fr_framer_feed(fr_framer_t *f, const uint8_t *data, size_t n, fr_line_cb_t cb, void *ctx);
