/* What the device does with the protocol: its side of docs/protocol.md.
 * Plain C, no hardware. The hardware layer feeds it touches, positions, button
 * presses and received messages, and asks it what each motor, button LED and
 * display should do. */
#pragma once

#include "fr_protocol.h"

#define FR_LINK_TIMEOUT_MS 6000   /* no PING for this long: the PC is gone */
#define FR_POS_MIN_INTERVAL_MS 10 /* at most 100 position reports a second */

#define FR_METER_STALE_MS 250 /* no METER for this long: the bars fall to nothing */
#define FR_METER_FALL_MS 1200 /* a full bar takes this long to fall to nothing */
#define FR_METER_HOLD_MS 1000 /* the peak mark stays this long before it falls */

/* Display timing. Provisional: not yet judged on a display. */
#define FR_LABEL_MS 10000 /* name and level stay at full brightness this long after a change */

/* What a channel's display shows. A channel with something on it always
 * shows something (owner, 2026-12-21: "the displays should be showing
 * something at all times just so i know its connected"): its label, dimmed
 * once nothing has changed for a while, or its meter while sound is playing.
 * The hardware layer draws the two dimmed ones so that they move about the
 * panel: neither stands on the same pixels for hours. */
typedef enum {
    FR_VIEW_BLANK,     /* nothing from the PC to show: no link, or nothing on this channel */
    FR_VIEW_LABEL,     /* name, level, mute mark and the meter, at full brightness */
    FR_VIEW_LABEL_DIM, /* name, level and mute mark, dimmed: nothing has happened for a while */
    FR_VIEW_METER,     /* the meter and little else, dimmed. Never for a light or a controller, which have none */
} fr_view_t;

typedef void (*fr_tx_cb_t)(const fr_msg_t *msg, void *ctx);

typedef struct {
    bool assigned;
    bool placed;       /* a SLOT has arrived since the handshake: the fader has somewhere to be */
    bool muted;        /* for a light: off. For a controller: its button is on */
    uint8_t kind;      /* fr_kind_t: what is on the channel */
    bool touched;
    bool pressed;      /* the button is down: a fact, like touched */
    bool dirty;        /* the display needs redrawing; the hardware layer clears it */
    uint8_t led_mode;  /* fr_led_mode_t */
    uint8_t led_brightness;
    uint16_t target;   /* where the PC wants the fader */
    uint16_t position; /* where the fader is */
    uint16_t reported; /* the last position sent */
    uint32_t reported_ms;
    uint32_t changed_ms;        /* the last change to the label, or the last touch */
    uint8_t meter_target[2];    /* left, right: what the PC last sent */
    uint16_t meter_shown[2];    /* the bar as drawn, in 1/256 of a step */
    uint16_t meter_peak[2];     /* the peak mark, same units */
    uint32_t meter_peak_ms[2];
    char name[FR_MAX_NAME + 1];
    char text[FR_MAX_SECOND_LINE + 1];
} fr_channel_t;

typedef struct {
    fr_channel_t ch[FR_CHANNELS];
    bool linked;
    bool meter_fed;         /* a METER has arrived since the handshake */
    uint32_t last_ping_ms;
    uint32_t meter_ms;      /* when the last METER arrived */
    uint32_t meter_step_ms; /* when the bars were last advanced */
    const char *firmware;
    fr_tx_cb_t tx;
    void *tx_ctx;
} fr_device_t;

void fr_device_init(fr_device_t *d, const char *firmware, fr_tx_cb_t tx, void *tx_ctx);

/* A decoded message from the PC. */
void fr_device_on_message(fr_device_t *d, const fr_msg_t *msg, uint32_t now_ms);

/* A finger went on or came off a fader; position is where the fader is now.
 * On release that becomes the target of a fader with a program on it: it
 * stays where the hand left it until the PC answers with the level Windows
 * ended up with. */
void fr_device_on_touch(fr_device_t *d, uint8_t channel, bool touched, uint16_t position, uint32_t now_ms);

/* The measured position, every control cycle. Reported to the PC only while touched. */
void fr_device_on_position(fr_device_t *d, uint8_t channel, uint16_t position, uint32_t now_ms);

/* The debounced state of a button. Each change is reported; what a press means
 * is the PC's business. */
void fr_device_on_button(fr_device_t *d, uint8_t channel, bool pressed);

/* Call a few times a second: drops the link when the PC stops pinging. */
void fr_device_tick(fr_device_t *d, uint32_t now_ms);

/* The PC is gone: everything is blanked and the motors stop until it says
 * HELLO again. fr_device_tick does this when the PINGs stop; the hardware
 * layer calls it when it can see for itself that the PC has gone, as when
 * the serial port is closed. */
void fr_device_link_lost(fr_device_t *d);

/* True when the motor may drive the fader to its target: the PC has said
 * what is on this channel and no finger is on the fader. A channel with
 * nothing on it has a target of 0, so its fader parks at the bottom. */
bool fr_device_motor_enabled(const fr_device_t *d, uint8_t channel);

/* How bright a button LED is right now, 0 to 100. Left alone it is lit while
 * the channel is muted, for a light and a controller while it is on. Blink and pulse are worked
 * out from the clock, so every LED in the same mode moves together. Call it
 * often. The hardware layer still has the last word: on the assembled board
 * the LEDs are forced off around a boost enable (docs/pcb.md). */
uint8_t fr_device_led(const fr_device_t *d, uint8_t channel, uint32_t now_ms);

/* Moves the meter bars on: a bar rises at once and falls at a fixed rate, and
 * its peak mark holds before it falls. Call once per display frame, before the
 * two calls below. */
void fr_device_meter_step(fr_device_t *d, uint32_t now_ms);

/* The bar and its peak mark as drawn, 0 to 100. Side 0 is left, 1 is right. */
uint8_t fr_device_meter(const fr_device_t *d, uint8_t channel, int side);
uint8_t fr_device_meter_peak(const fr_device_t *d, uint8_t channel, int side);

/* What the channel's display shows right now. */
fr_view_t fr_device_view(const fr_device_t *d, uint8_t channel, uint32_t now_ms);
