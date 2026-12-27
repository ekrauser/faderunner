#include "fr_device.h"

#include <string.h>

#define METER_FULL ((uint32_t)FR_MAX_METER * 256u) /* a full bar, in the units the bars are kept in */

static void send(fr_device_t *d, const fr_msg_t *msg)
{
    if (d->tx) {
        d->tx(msg, d->tx_ctx);
    }
}

static void clear_channels(fr_device_t *d)
{
    for (int i = 0; i < FR_CHANNELS; i++) {
        fr_channel_t *c = &d->ch[i];
        /* A finger on the fader or on the button is a fact, whatever the link does. */
        bool touched = c->touched;
        bool pressed = c->pressed;
        uint16_t position = c->position;
        memset(c, 0, sizeof *c);
        c->touched = touched;
        c->pressed = pressed;
        c->position = position;
        c->reported = position;
        c->led_mode = FR_LED_FOLLOW;
        c->led_brightness = FR_MAX_BRIGHTNESS;
        c->dirty = true;
    }
    d->meter_fed = false;
}

static bool meter_visible(const fr_channel_t *c)
{
    return c->meter_shown[0] || c->meter_shown[1] || c->meter_peak[0] || c->meter_peak[1];
}

void fr_device_init(fr_device_t *d, const char *firmware, fr_tx_cb_t tx, void *tx_ctx)
{
    memset(d, 0, sizeof *d);
    d->firmware = firmware;
    d->tx = tx;
    d->tx_ctx = tx_ctx;
    clear_channels(d);
}

void fr_device_on_message(fr_device_t *d, const fr_msg_t *msg, uint32_t now_ms)
{
    fr_msg_t reply = {0};

    switch (msg->type) {
    case FR_MSG_HELLO:
        /* A fresh start, whatever state we were in. Always answered, so a PC that
         * speaks another version can see ours. */
        clear_channels(d);
        d->linked = msg->version == FR_PROTOCOL_VERSION;
        d->last_ping_ms = now_ms;
        reply.type = FR_MSG_DEVICE_HELLO;
        reply.version = FR_PROTOCOL_VERSION;
        reply.channels = FR_CHANNELS;
        strncpy(reply.text, d->firmware ? d->firmware : "", sizeof reply.text - 1);
        send(d, &reply);
        break;

    case FR_MSG_PING:
        d->last_ping_ms = now_ms;
        reply.type = FR_MSG_PONG;
        send(d, &reply);
        break;

    case FR_MSG_SLOT:
        if (d->linked) {
            /* Everything about the channel: whatever the last program left on its
             * LED, second line and meter goes with it. */
            fr_channel_t *c = &d->ch[msg->channel];
            c->assigned = msg->flag;
            c->placed = true;
            c->kind = msg->flag && msg->kind <= FR_KIND_MAX ? msg->kind : FR_KIND_PROGRAM;
            c->muted = msg->flag && msg->muted;
            c->target = msg->flag ? msg->level : 0;
            strncpy(c->name, msg->flag ? msg->text : "", FR_MAX_NAME);
            c->name[FR_MAX_NAME] = '\0';
            c->text[0] = '\0';
            c->led_mode = FR_LED_FOLLOW;
            c->led_brightness = FR_MAX_BRIGHTNESS;
            memset(c->meter_target, 0, sizeof c->meter_target);
            memset(c->meter_shown, 0, sizeof c->meter_shown);
            memset(c->meter_peak, 0, sizeof c->meter_peak);
            c->changed_ms = now_ms;
            c->dirty = true;
        }
        break;

    case FR_MSG_LEVEL:
        /* Remembered even while touched; the motor stays off until release. */
        if (d->linked && d->ch[msg->channel].assigned) {
            d->ch[msg->channel].target = msg->level;
            d->ch[msg->channel].changed_ms = now_ms;
            d->ch[msg->channel].dirty = true;
        }
        break;

    case FR_MSG_MUTE:
        if (d->linked && d->ch[msg->channel].assigned) {
            d->ch[msg->channel].muted = msg->muted;
            d->ch[msg->channel].changed_ms = now_ms;
            d->ch[msg->channel].dirty = true;
        }
        break;

    case FR_MSG_LED:
        /* Taken for a channel with no program too: the LED is the PC's to use. */
        if (d->linked && msg->mode <= FR_LED_MODE_MAX) {
            d->ch[msg->channel].led_mode = msg->mode;
            d->ch[msg->channel].led_brightness =
                msg->brightness > FR_MAX_BRIGHTNESS ? FR_MAX_BRIGHTNESS : msg->brightness;
        }
        break;

    case FR_MSG_METER:
        if (d->linked) {
            /* Kept for every channel; a fader with no program draws none of it
             * (fr_device_meter_step). */
            for (int i = 0; i < FR_CHANNELS; i++) {
                for (int side = 0; side < 2; side++) {
                    uint8_t v = msg->meter[i * 2 + side];
                    d->ch[i].meter_target[side] = v > FR_MAX_METER ? FR_MAX_METER : v;
                }
            }
            d->meter_ms = now_ms;
            d->meter_fed = true;
        }
        break;

    case FR_MSG_TEXT:
        if (d->linked && d->ch[msg->channel].assigned) {
            fr_channel_t *c = &d->ch[msg->channel];
            strncpy(c->text, msg->text, FR_MAX_SECOND_LINE);
            c->text[FR_MAX_SECOND_LINE] = '\0';
            c->changed_ms = now_ms;
            c->dirty = true;
        }
        break;

    default:
        break; /* messages only a device sends: ignored if they come back. MIDI is the hardware layer's to carry */
    }
}

void fr_device_on_touch(fr_device_t *d, uint8_t channel, bool touched, uint16_t position, uint32_t now_ms)
{
    fr_channel_t *c = &d->ch[channel];
    if (c->touched == touched) {
        return;
    }
    c->touched = touched;
    c->position = position;
    c->changed_ms = now_ms;
    if (!touched && c->assigned) {
        /* The level kept from before the touch, or sent during it, is not
         * where the hand left the fader. The motor would start for it in the
         * moment before the PC's answer arrives. */
        c->target = position;
    }
    if (!d->linked) {
        return;
    }

    fr_msg_t msg = {0};
    msg.channel = channel;
    if (!touched) {
        /* One last position, so the PC has the exact place the fader was left. */
        msg.type = FR_MSG_POSITION;
        msg.level = position;
        send(d, &msg);
        c->reported = position;
        c->reported_ms = now_ms;
    }
    msg.type = FR_MSG_TOUCH;
    msg.level = 0;
    msg.flag = touched;
    send(d, &msg);
}

void fr_device_on_position(fr_device_t *d, uint8_t channel, uint16_t position, uint32_t now_ms)
{
    fr_channel_t *c = &d->ch[channel];
    c->position = position;
    if (!d->linked || !c->touched || position == c->reported) {
        return;
    }
    if ((uint32_t)(now_ms - c->reported_ms) < FR_POS_MIN_INTERVAL_MS) {
        return;
    }
    fr_msg_t msg = {0};
    msg.type = FR_MSG_POSITION;
    msg.channel = channel;
    msg.level = position;
    send(d, &msg);
    c->reported = position;
    c->reported_ms = now_ms;
}

void fr_device_on_button(fr_device_t *d, uint8_t channel, bool pressed)
{
    fr_channel_t *c = &d->ch[channel];
    if (c->pressed == pressed) {
        return;
    }
    c->pressed = pressed;
    if (!d->linked) {
        return;
    }
    fr_msg_t msg = {0};
    msg.type = FR_MSG_BUTTON;
    msg.channel = channel;
    msg.flag = pressed;
    send(d, &msg);
}

void fr_device_link_lost(fr_device_t *d)
{
    if (d->linked) {
        d->linked = false;
        clear_channels(d);
    }
}

void fr_device_tick(fr_device_t *d, uint32_t now_ms)
{
    if (d->linked && (uint32_t)(now_ms - d->last_ping_ms) > FR_LINK_TIMEOUT_MS) {
        fr_device_link_lost(d);
    }
}

bool fr_device_motor_enabled(const fr_device_t *d, uint8_t channel)
{
    const fr_channel_t *c = &d->ch[channel];
    return d->linked && c->placed && !c->touched;
}

uint8_t fr_device_led(const fr_device_t *d, uint8_t channel, uint32_t now_ms)
{
    const fr_channel_t *c = &d->ch[channel];
    if (!d->linked) {
        return 0; /* all dark while no PC is connected */
    }
    uint32_t full = c->led_brightness;
    switch ((fr_led_mode_t)c->led_mode) {
    case FR_LED_FOLLOW:
        /* A light's button says that it is on; any other says that it is
         * muted, which for a controller is that it is on. */
        return c->assigned && (c->kind == FR_KIND_LIGHT ? !c->muted : c->muted) ? (uint8_t)full : 0;
    case FR_LED_OFF:
        return 0;
    case FR_LED_ON:
        return (uint8_t)full;
    case FR_LED_BLINK_SLOW:
        return now_ms % 1000u < 500u ? (uint8_t)full : 0;
    case FR_LED_BLINK_FAST:
        return now_ms % 250u < 125u ? (uint8_t)full : 0;
    case FR_LED_PULSE: {
        uint32_t t = now_ms % 2000u;
        uint32_t ramp = t < 1000u ? t : 2000u - t; /* 0 up to 1000 and back */
        return (uint8_t)(full * ramp / 1000u);
    }
    }
    return 0;
}

void fr_device_meter_step(fr_device_t *d, uint32_t now_ms)
{
    uint32_t dt = now_ms - d->meter_step_ms;
    d->meter_step_ms = now_ms;
    if (dt > FR_METER_FALL_MS) {
        dt = FR_METER_FALL_MS;
    }
    uint32_t fall = dt * METER_FULL / FR_METER_FALL_MS;
    bool stale = !d->linked || !d->meter_fed || (uint32_t)(now_ms - d->meter_ms) > FR_METER_STALE_MS;

    for (int i = 0; i < FR_CHANNELS; i++) {
        fr_channel_t *c = &d->ch[i];
        for (int side = 0; side < 2; side++) {
            /* A light makes no sound: whatever is sent for it, it has no meter. */
            bool silent = stale || !c->assigned || !fr_kind_has_meter((fr_kind_t)c->kind);
            uint32_t target = silent ? 0 : (uint32_t)c->meter_target[side] * 256u;
            uint32_t shown = c->meter_shown[side];
            shown = shown > fall ? shown - fall : 0;
            if (target > shown) {
                shown = target;
            }
            c->meter_shown[side] = (uint16_t)shown;

            uint32_t peak = c->meter_peak[side];
            if (shown >= peak) {
                peak = shown;
                c->meter_peak_ms[side] = now_ms;
            } else if ((uint32_t)(now_ms - c->meter_peak_ms[side]) > FR_METER_HOLD_MS) {
                peak = peak > fall ? peak - fall : 0;
                if (peak < shown) {
                    peak = shown;
                }
            }
            c->meter_peak[side] = (uint16_t)peak;
        }
    }
}

static uint8_t meter_steps(uint16_t value)
{
    /* Rounded up, so a bar that has not finished falling still draws. */
    return (uint8_t)(((uint32_t)value + 255u) >> 8);
}

uint8_t fr_device_meter(const fr_device_t *d, uint8_t channel, int side)
{
    return meter_steps(d->ch[channel].meter_shown[side ? 1 : 0]);
}

uint8_t fr_device_meter_peak(const fr_device_t *d, uint8_t channel, int side)
{
    return meter_steps(d->ch[channel].meter_peak[side ? 1 : 0]);
}

fr_view_t fr_device_view(const fr_device_t *d, uint8_t channel, uint32_t now_ms)
{
    const fr_channel_t *c = &d->ch[channel];
    if (!d->linked || !c->assigned) {
        return FR_VIEW_BLANK;
    }
    uint32_t since = now_ms - c->changed_ms;
    if (c->touched || since < FR_LABEL_MS) {
        return FR_VIEW_LABEL;
    }
    if (meter_visible(c)) {
        return FR_VIEW_METER;
    }
    return FR_VIEW_LABEL_DIM;
}
