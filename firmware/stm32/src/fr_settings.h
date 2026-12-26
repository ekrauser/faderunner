/* What the board keeps when its power goes: each fader's calibration, and the
 * numbers that are tuned on the bench. Plain C with no hardware in it. The
 * board layer reads and writes the bytes; this says what they mean, checks
 * them, and lets the console read and set a number by name.
 *
 * Two records, so that a firmware that changes the list of tuned numbers does
 * not throw away the calibration: each has its own version and checksum, and
 * a record that does not check out is ignored and the defaults stand. */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "fr_control.h"
#include "fr_motion.h"

typedef struct {
    fr_fader_cal_t cal[FR_FADERS];
    bool flip[FR_FADERS]; /* level 1000 at the low-reading stop */
    /* Two faders whose signal cables are on each other's headers, as the
     * lower channel plus 1 and sixteen times the higher plus 1; 0 for none.
     * It is wiring, so it is kept with the calibration and "defaults" leaves
     * it. It takes the byte that was the struct's padding: a record written
     * before it existed has the same size, and 0 here. */
    uint8_t swapped;
} fr_calibration_t;

typedef struct {
    fr_motion_cfg_t motion;
    fr_touch_cfg_t touch;
    uint16_t ilim_ma;   /* the motor current limit asked for; the power rules may hold it lower */
    uint8_t oled;       /* 0 SH1106, 1 SSD1306 */
    uint8_t led_gamma;  /* 0: a button LED's on-time follows brightness directly; 1: squared, which looks even to the eye */
} fr_tuning_t;

typedef struct {
    fr_calibration_t calibration;
    fr_tuning_t tuning;
} fr_settings_t;

/* The size of the area the board has to keep: both records, with room to grow. */
#define FR_SETTINGS_BYTES 512
#define FR_SETTINGS_TUNING_AT 128 /* where the second record starts */

void fr_settings_defaults(fr_settings_t *s);

/* The signal header, 0 to 4, that a channel's wiper and lever are on: its
 * own, unless the two are swapped. */
uint8_t fr_settings_signal(const fr_calibration_t *c, uint8_t channel);

/* Swaps two channels' signal headers, or puts them back if those two are
 * swapped already. Any other pair is put back first: there is one. The faders
 * whose header changes lose their calibration, which was another fader's
 * travel. Returns those channels as bits; 0 if a and b are not two channels. */
uint8_t fr_settings_swap(fr_calibration_t *c, uint8_t a, uint8_t b);

/* Reads both records from the kept bytes. Whatever does not check out is left
 * at its default. The return value says which were found. */
#define FR_SETTINGS_HAS_CALIBRATION 0x01u
#define FR_SETTINGS_HAS_TUNING 0x02u
uint8_t fr_settings_load(fr_settings_t *s, const uint8_t bytes[FR_SETTINGS_BYTES]);

/* Fills the whole area: both records, the rest as erased flash (0xFF). */
void fr_settings_store(const fr_settings_t *s, uint8_t bytes[FR_SETTINGS_BYTES]);

/* The tuned numbers by name, for the console. Values are whole numbers, so
 * that nothing has to print or parse a fraction: the three gains are in
 * millionths (0.004 is 4000) and so is touchalpha, the other fractions in
 * thousandths (0.35 is 350), the deadband in tenths of a level, and times,
 * counts and milliamps as they are. Count and name walk the list; get and set
 * return false for a name that is not in it, and set clamps to the range that
 * number may take. */
size_t fr_settings_count(void);
const char *fr_settings_name(size_t index);
bool fr_settings_get(const fr_settings_t *s, const char *name, int32_t *value);
bool fr_settings_set(fr_settings_t *s, const char *name, int32_t value);
