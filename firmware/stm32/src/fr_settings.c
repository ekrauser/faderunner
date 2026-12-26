#include "fr_settings.h"

#include <stddef.h>
#include <string.h>

#include "fr_protocol.h" /* fr_crc16 */

/* ---- The tuned numbers, by name --------------------------------------------------- */

typedef enum { AS_FLOAT, AS_U16, AS_U8 } kind_t;

typedef struct {
    const char *name;
    uint16_t offset; /* in fr_tuning_t */
    uint8_t kind;
    int32_t per_one; /* a float is shown and set as the value times this */
    int32_t min, max; /* in the units shown */
} item_t;

#define MOTION(field) ((uint16_t)offsetof(fr_tuning_t, motion.field))
#define TOUCH(field) ((uint16_t)offsetof(fr_tuning_t, touch.field))
#define TOP(field) ((uint16_t)offsetof(fr_tuning_t, field))

/* Gains are in millionths, other fractions in thousandths, the deadband in
 * tenths of a level, and the rest in the unit their name in fr_motion.h says. */
static const item_t items[] = {
    {"kp", MOTION(pid.kp), AS_FLOAT, 1000000, 0, 100000},
    {"ki", MOTION(pid.ki), AS_FLOAT, 1000000, 0, 1000000},
    {"kd", MOTION(pid.kd), AS_FLOAT, 1000000, 0, 100000},
    {"maxduty", MOTION(pid.out_max), AS_FLOAT, 1000, 0, 1000},
    {"minduty", MOTION(pid.out_min), AS_FLOAT, 1000, 0, 500},
    {"deadband", MOTION(pid.deadband), AS_FLOAT, 10, 0, 500},
    {"imax", MOTION(pid.integ_max), AS_FLOAT, 1000, 0, 1000},
    {"slew", MOTION(pid.slew), AS_FLOAT, 1000, 0, 1000},
    {"alpha", MOTION(filter_alpha), AS_FLOAT, 1000, 10, 1000},
    {"startband", MOTION(start_band), AS_U16, 1, 1, 200},
    {"settle", MOTION(settle_ms), AS_U16, 1, 0, 2000},
    {"stallduty", MOTION(stall_duty), AS_FLOAT, 1000, 50, 1000},
    {"stallcounts", MOTION(stall_counts), AS_U16, 1, 1, 500},
    {"stallms", MOTION(stall_ms), AS_U16, 1, 20, 2000},
    {"movemax", MOTION(move_max_ms), AS_U16, 1, 100, 10000},
    {"blocked", MOTION(blocked_ms), AS_U16, 1, 100, 60000},
    {"tries", MOTION(tries), AS_U8, 1, 1, 10},
    {"calduty", MOTION(cal_duty), AS_FLOAT, 1000, 100, 1000},
    {"calstill", MOTION(cal_still_ms), AS_U16, 1, 50, 2000},
    {"calmax", MOTION(cal_max_ms), AS_U16, 1, 500, 20000},
    {"calspan", MOTION(cal_min_span), AS_U16, 1, 100, 4000},
    {"calmargin", MOTION(cal_margin), AS_U16, 1, 0, 200},
    {"touchon", TOUCH(on_ratio), AS_FLOAT, 1000, 500, 999},
    {"touchoff", TOUCH(off_ratio), AS_FLOAT, 1000, 500, 999},
    {"touchalpha", TOUCH(baseline_alpha), AS_FLOAT, 1000000, 0, 1000000},
    {"touchhold", TOUCH(release_hold), AS_U16, 1, 1, 100},
    {"ilim", TOP(ilim_ma), AS_U16, 1, 300, 1030},
    {"oled", TOP(oled), AS_U8, 1, 0, 1},
    {"ledgamma", TOP(led_gamma), AS_U8, 1, 0, 1},
};

#define ITEMS (sizeof items / sizeof items[0])

static const item_t *find(const char *name)
{
    for (size_t i = 0; i < ITEMS; i++) {
        if (strcmp(items[i].name, name) == 0) {
            return &items[i];
        }
    }
    return NULL;
}

static int32_t read_item(const fr_tuning_t *t, const item_t *it)
{
    const uint8_t *at = (const uint8_t *)t + it->offset;
    if (it->kind == AS_FLOAT) {
        float v;
        memcpy(&v, at, sizeof v);
        /* Anything that is not a number in range reads as the nearest end:
         * the comparisons are written so that a NaN fails both. */
        float shown = v * (float)it->per_one;
        if (!(shown >= (float)it->min)) {
            return it->min;
        }
        if (!(shown <= (float)it->max)) {
            return it->max;
        }
        return (int32_t)(shown + 0.5f);
    }
    if (it->kind == AS_U16) {
        uint16_t v;
        memcpy(&v, at, sizeof v);
        return v;
    }
    return *at;
}

static void write_item(fr_tuning_t *t, const item_t *it, int32_t value)
{
    uint8_t *at = (uint8_t *)t + it->offset;
    if (value < it->min) {
        value = it->min;
    }
    if (value > it->max) {
        value = it->max;
    }
    if (it->kind == AS_FLOAT) {
        float v = (float)value / (float)it->per_one;
        memcpy(at, &v, sizeof v);
    } else if (it->kind == AS_U16) {
        uint16_t v = (uint16_t)value;
        memcpy(at, &v, sizeof v);
    } else {
        *at = (uint8_t)value;
    }
}

size_t fr_settings_count(void)
{
    return ITEMS;
}

const char *fr_settings_name(size_t index)
{
    return index < ITEMS ? items[index].name : NULL;
}

bool fr_settings_get(const fr_settings_t *s, const char *name, int32_t *value)
{
    const item_t *it = find(name);
    if (it == NULL) {
        return false;
    }
    *value = read_item(&s->tuning, it);
    return true;
}

/* A release threshold under the touch threshold would have a resting lever
 * flicker between the two: the release is never the lower. */
static void touch_in_order(fr_tuning_t *t)
{
    if (t->touch.off_ratio < t->touch.on_ratio) {
        t->touch.off_ratio = t->touch.on_ratio;
    }
}

bool fr_settings_set(fr_settings_t *s, const char *name, int32_t value)
{
    const item_t *it = find(name);
    if (it == NULL) {
        return false;
    }
    write_item(&s->tuning, it, value);
    touch_in_order(&s->tuning);
    return true;
}

/* ---- Defaults --------------------------------------------------------------------- */

void fr_settings_defaults(fr_settings_t *s)
{
    memset(s, 0, sizeof *s); /* no fader calibrated, none flipped */
    s->tuning.motion = fr_motion_defaults;
    /* A touch is a count that falls by a tenth; a release is one back within a
     * twentieth, twice running. One reading a lever arrives every 50 to 100 ms. */
    s->tuning.touch = (fr_touch_cfg_t){
        .on_ratio = 0.90f, .off_ratio = 0.95f, .baseline_alpha = 0.02f, .release_hold = 2};
    s->tuning.ilim_ma = 300; /* the lowest, until a move has been timed (docs/bench.md) */
    s->tuning.oled = 0;
    s->tuning.led_gamma = 1;
}

/* ---- Swapped signal cables -------------------------------------------------------- */

static uint8_t pair_of(uint8_t a, uint8_t b)
{
    return a < b ? (uint8_t)((a + 1u) | ((b + 1u) << 4)) : (uint8_t)((b + 1u) | ((a + 1u) << 4));
}

static bool pair_sound(uint8_t pair)
{
    uint8_t low = pair & 0x0Fu, high = pair >> 4;
    return pair == 0 || (low >= 1 && low < high && high <= FR_FADERS);
}

uint8_t fr_settings_signal(const fr_calibration_t *c, uint8_t channel)
{
    uint8_t low = c->swapped & 0x0Fu, high = c->swapped >> 4;
    if (c->swapped != 0 && channel + 1u == low) {
        return (uint8_t)(high - 1u);
    }
    if (c->swapped != 0 && channel + 1u == high) {
        return (uint8_t)(low - 1u);
    }
    return channel;
}

uint8_t fr_settings_swap(fr_calibration_t *c, uint8_t a, uint8_t b)
{
    uint8_t before[FR_FADERS], changed = 0;

    if (a >= FR_FADERS || b >= FR_FADERS || a == b) {
        return 0;
    }
    for (uint8_t i = 0; i < FR_FADERS; i++) {
        before[i] = fr_settings_signal(c, i);
    }
    c->swapped = c->swapped == pair_of(a, b) ? 0 : pair_of(a, b);
    for (uint8_t i = 0; i < FR_FADERS; i++) {
        if (fr_settings_signal(c, i) != before[i]) {
            c->cal[i] = (fr_fader_cal_t){0};
            changed |= (uint8_t)(1u << i);
        }
    }
    return changed;
}

/* ---- The kept bytes --------------------------------------------------------------- */

#define MAGIC_CALIBRATION 0x4C435246u /* "FRCL" */
#define MAGIC_TUNING 0x4E545246u      /* "FRTN" */
#define VERSION_CALIBRATION 1u
#define VERSION_TUNING 1u
#define HEADER 8u /* magic, version, length */

static void put16(uint8_t *at, uint16_t v)
{
    at[0] = (uint8_t)v;
    at[1] = (uint8_t)(v >> 8);
}

static uint16_t get16(const uint8_t *at)
{
    return (uint16_t)(at[0] | (at[1] << 8));
}

static void put_record(uint8_t *at, uint32_t magic, uint16_t version, const void *payload, uint16_t length)
{
    put16(at, (uint16_t)magic);
    put16(at + 2, (uint16_t)(magic >> 16));
    put16(at + 4, version);
    put16(at + 6, length);
    memcpy(at + HEADER, payload, length);
    put16(at + HEADER + length, fr_crc16(at, HEADER + length));
}

static bool get_record(const uint8_t *at, size_t room, uint32_t magic, uint16_t version, void *payload, uint16_t length)
{
    if (room < HEADER + (size_t)length + 2u) {
        return false;
    }
    uint32_t found = (uint32_t)get16(at) | ((uint32_t)get16(at + 2) << 16);
    if (found != magic || get16(at + 4) != version || get16(at + 6) != length) {
        return false;
    }
    if (get16(at + HEADER + length) != fr_crc16(at, HEADER + length)) {
        return false;
    }
    memcpy(payload, at + HEADER, length);
    return true;
}

_Static_assert(sizeof(bool) == 1, "a kept flip is one byte");
_Static_assert(sizeof(fr_calibration_t) == 36, "another size throws away every board's kept calibration");
_Static_assert(HEADER + sizeof(fr_calibration_t) + 2u <= FR_SETTINGS_TUNING_AT, "the calibration record overruns the tuning record");
_Static_assert(FR_SETTINGS_TUNING_AT + HEADER + sizeof(fr_tuning_t) + 2u <= FR_SETTINGS_BYTES, "the tuning record does not fit");

uint8_t fr_settings_load(fr_settings_t *s, const uint8_t bytes[FR_SETTINGS_BYTES])
{
    uint8_t found = 0;
    fr_settings_defaults(s);

    fr_calibration_t calibration;
    if (get_record(bytes, FR_SETTINGS_TUNING_AT, MAGIC_CALIBRATION, VERSION_CALIBRATION, &calibration,
                   (uint16_t)sizeof calibration)) {
        found |= FR_SETTINGS_HAS_CALIBRATION;
        for (int i = 0; i < FR_FADERS; i++) {
            fr_fader_cal_t *c = &calibration.cal[i];
            /* A checksum says the bytes are the ones written, not that they make sense. */
            bool sound = (c->motor_sign == 1 || c->motor_sign == -1) && c->raw_lo < c->raw_hi && c->raw_hi <= 4095;
            if (!sound) {
                *c = (fr_fader_cal_t){0};
            }
            /* The kept byte is looked at as a byte: only 0 and 1 may be read as a bool. */
            uint8_t flip;
            memcpy(&flip, &calibration.flip[i], sizeof flip);
            flip = flip != 0;
            memcpy(&calibration.flip[i], &flip, sizeof flip);
        }
        if (!pair_sound(calibration.swapped)) {
            calibration.swapped = 0;
        }
        s->calibration = calibration;
    }

    fr_tuning_t tuning;
    if (get_record(bytes + FR_SETTINGS_TUNING_AT, FR_SETTINGS_BYTES - FR_SETTINGS_TUNING_AT, MAGIC_TUNING,
                   VERSION_TUNING, &tuning, (uint16_t)sizeof tuning)) {
        found |= FR_SETTINGS_HAS_TUNING;
        /* Every number through its own range, whatever was kept. */
        for (size_t i = 0; i < ITEMS; i++) {
            write_item(&tuning, &items[i], read_item(&tuning, &items[i]));
        }
        touch_in_order(&tuning);
        s->tuning = tuning;
    }
    return found;
}

void fr_settings_store(const fr_settings_t *s, uint8_t bytes[FR_SETTINGS_BYTES])
{
    memset(bytes, 0xFF, FR_SETTINGS_BYTES);
    put_record(bytes, MAGIC_CALIBRATION, VERSION_CALIBRATION, &s->calibration, (uint16_t)sizeof s->calibration);
    put_record(bytes + FR_SETTINGS_TUNING_AT, MAGIC_TUNING, VERSION_TUNING, &s->tuning, (uint16_t)sizeof s->tuning);
}
