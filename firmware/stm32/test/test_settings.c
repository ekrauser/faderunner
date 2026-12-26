/* What the board keeps through a power cut (src/fr_settings.c):
 * `make -C firmware/stm32 test`. The bytes are made and read here as the
 * board's flash page would hold them. What this cannot check is the page
 * itself: board.c's erase and write. */
#include <math.h>
#include <stdio.h>
#include <string.h>

#include "fr_protocol.h"
#include "fr_settings.h"

static int checks, failures;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); \
        } \
    } while (0)

static uint8_t bytes[FR_SETTINGS_BYTES];

static int32_t get(const fr_settings_t *s, const char *name)
{
    int32_t value = -12345;
    CHECK(fr_settings_get(s, name, &value));
    return value;
}

/* Five faders as five calibrations would leave them, two wired the other way
 * round and one counted from its other end, and a few numbers off their
 * defaults. */
static void sample(fr_settings_t *s)
{
    fr_settings_defaults(s);
    for (int i = 0; i < FR_FADERS; i++) {
        s->calibration.cal[i].raw_lo = (uint16_t)(20 + i);
        s->calibration.cal[i].raw_hi = (uint16_t)(4000 + i);
        s->calibration.cal[i].motor_sign = i % 2 ? -1 : 1;
    }
    s->calibration.flip[3] = true;
    s->calibration.swapped = 0x51; /* the first and the last */
    CHECK(fr_settings_set(s, "kp", 6500));
    CHECK(fr_settings_set(s, "stallms", 222));
    CHECK(fr_settings_set(s, "tries", 5));
    CHECK(fr_settings_set(s, "ilim", 450));
    CHECK(fr_settings_set(s, "oled", 1));
}

static bool same_calibration(const fr_settings_t *a, const fr_settings_t *b)
{
    for (int i = 0; i < FR_FADERS; i++) {
        const fr_fader_cal_t *x = &a->calibration.cal[i], *y = &b->calibration.cal[i];
        if (x->raw_lo != y->raw_lo || x->raw_hi != y->raw_hi || x->motor_sign != y->motor_sign ||
            a->calibration.flip[i] != b->calibration.flip[i] ||
            a->calibration.swapped != b->calibration.swapped) {
            return false;
        }
    }
    return true;
}

static bool same_tuning(const fr_settings_t *a, const fr_settings_t *b)
{
    for (size_t i = 0; i < fr_settings_count(); i++) {
        int32_t x = 0, y = 1;
        if (!fr_settings_get(a, fr_settings_name(i), &x) || !fr_settings_get(b, fr_settings_name(i), &y) || x != y) {
            return false;
        }
    }
    return true;
}

static bool calibrated(const fr_settings_t *s)
{
    for (int i = 0; i < FR_FADERS; i++) {
        if (s->calibration.cal[i].motor_sign != 0) {
            return true;
        }
    }
    return false;
}

static void test_defaults(void)
{
    fr_settings_t s;
    fr_settings_defaults(&s);
    CHECK(!calibrated(&s));
    for (int i = 0; i < FR_FADERS; i++) {
        CHECK(!s.calibration.flip[i]);
    }
    /* The numbers the console shows for what fr_motion.c and the touch code start with. */
    CHECK(get(&s, "kp") == 4000);
    CHECK(get(&s, "ki") == 4000);
    CHECK(get(&s, "kd") == 100);
    CHECK(get(&s, "maxduty") == 500);
    CHECK(get(&s, "minduty") == 180);
    CHECK(get(&s, "deadband") == 60);
    CHECK(get(&s, "slew") == 50);
    CHECK(get(&s, "alpha") == 400);
    CHECK(get(&s, "startband") == 10);
    CHECK(get(&s, "stallduty") == 250);
    CHECK(get(&s, "stallms") == 150);
    CHECK(get(&s, "movemax") == 2000);
    CHECK(get(&s, "tries") == 3);
    CHECK(get(&s, "calduty") == 350);
    CHECK(get(&s, "calspan") == 1200);
    CHECK(get(&s, "touchon") == 900);
    CHECK(get(&s, "touchoff") == 950);
    CHECK(get(&s, "touchalpha") == 20000);
    CHECK(get(&s, "touchhold") == 2);
    CHECK(get(&s, "ilim") == 300); /* the lowest the board can set */
    CHECK(get(&s, "oled") == 0);
    CHECK(get(&s, "ledgamma") == 1);
    CHECK(s.tuning.motion.pid.kp == fr_motion_defaults.pid.kp);
    CHECK(s.tuning.motion.cal_max_ms == fr_motion_defaults.cal_max_ms);
}

static void test_names(void)
{
    fr_settings_t s;
    fr_settings_defaults(&s);
    size_t count = fr_settings_count();
    CHECK(count == 29);
    CHECK(fr_settings_name(count) == NULL);
    for (size_t i = 0; i < count; i++) {
        const char *name = fr_settings_name(i);
        CHECK(name != NULL && strlen(name) >= 2 && strlen(name) <= 12); /* the console's column is 12 wide */
        for (size_t k = 0; k < i; k++) {
            CHECK(strcmp(name, fr_settings_name(k)) != 0);
        }
        /* Far below and far above: held to a range, lower end first, and
         * what is set between the two is what is read back. */
        CHECK(fr_settings_set(&s, name, -2000000000));
        int32_t low = get(&s, name);
        CHECK(fr_settings_set(&s, name, 2000000000));
        int32_t high = get(&s, name);
        CHECK(low >= 0 && high > low);
        for (int32_t v = low; v <= high; v += (high - low) / 7 + 1) {
            CHECK(fr_settings_set(&s, name, v));
            if (strcmp(name, "touchoff") != 0 && strcmp(name, "touchon") != 0) {
                CHECK(get(&s, name) == v);
            }
        }
        fr_settings_defaults(&s);
    }
    int32_t value = 77;
    CHECK(!fr_settings_get(&s, "nosuch", &value) && value == 77);
    CHECK(!fr_settings_set(&s, "nosuch", 1));
    CHECK(!fr_settings_set(&s, "", 1));
    CHECK(!fr_settings_set(&s, "KP", 1)); /* names are as listed */
    fr_settings_t fresh;
    fr_settings_defaults(&fresh);
    CHECK(same_tuning(&s, &fresh)); /* and a name that is not there changes nothing */

    /* The release threshold is never under the touch threshold. */
    CHECK(fr_settings_set(&s, "touchon", 930));
    CHECK(fr_settings_set(&s, "touchoff", 800));
    CHECK(get(&s, "touchon") == 930 && get(&s, "touchoff") == 930);
    CHECK(fr_settings_set(&s, "touchoff", 960));
    CHECK(get(&s, "touchoff") == 960);
    CHECK(fr_settings_set(&s, "touchon", 980));
    CHECK(get(&s, "touchon") == 980 && get(&s, "touchoff") == 980);
}

static void test_swap(void)
{
    fr_settings_t s, back;
    fr_settings_defaults(&s);
    for (uint8_t i = 0; i < FR_FADERS; i++) {
        CHECK(fr_settings_signal(&s.calibration, i) == i);
    }
    sample(&s);
    s.calibration.swapped = 0;

    /* The same pair in either order, and the two it concerns lose their calibration. */
    CHECK(fr_settings_swap(&s.calibration, 4, 0) == 0x11);
    CHECK(s.calibration.swapped == 0x51);
    CHECK(fr_settings_signal(&s.calibration, 0) == 4 && fr_settings_signal(&s.calibration, 4) == 0);
    CHECK(fr_settings_signal(&s.calibration, 1) == 1 && fr_settings_signal(&s.calibration, 3) == 3);
    CHECK(s.calibration.cal[0].motor_sign == 0 && s.calibration.cal[4].motor_sign == 0);
    CHECK(s.calibration.cal[1].motor_sign == -1 && s.calibration.cal[2].motor_sign == 1);
    CHECK(s.calibration.flip[3]);

    /* Another pair puts the first one back; the same again puts that back. */
    CHECK(fr_settings_swap(&s.calibration, 0, 1) == 0x13);
    CHECK(fr_settings_signal(&s.calibration, 0) == 1 && fr_settings_signal(&s.calibration, 1) == 0 &&
          fr_settings_signal(&s.calibration, 4) == 4);
    CHECK(fr_settings_swap(&s.calibration, 0, 1) == 0x03 && s.calibration.swapped == 0);
    CHECK(fr_settings_swap(&s.calibration, 2, 2) == 0 && fr_settings_swap(&s.calibration, 0, 5) == 0);
    CHECK(s.calibration.swapped == 0);

    /* A kept pair that is no pair is none. */
    static const uint8_t bad[] = {0x01, 0x10, 0x11, 0x15, 0x61, 0xFF};
    for (size_t i = 0; i < sizeof bad; i++) {
        sample(&s);
        s.calibration.swapped = bad[i];
        fr_settings_store(&s, bytes);
        CHECK(fr_settings_load(&back, bytes) & FR_SETTINGS_HAS_CALIBRATION);
        CHECK(back.calibration.swapped == 0 && back.calibration.cal[2].motor_sign == 1);
    }
}

static void test_kept(void)
{
    fr_settings_t s, back;
    sample(&s);
    fr_settings_store(&s, bytes);
    CHECK(fr_settings_load(&back, bytes) == (FR_SETTINGS_HAS_CALIBRATION | FR_SETTINGS_HAS_TUNING));
    CHECK(same_calibration(&s, &back));
    CHECK(same_tuning(&s, &back));
    CHECK(get(&back, "kp") == 6500 && get(&back, "tries") == 5 && get(&back, "oled") == 1);
    CHECK(back.calibration.cal[1].motor_sign == -1 && back.calibration.flip[3] && !back.calibration.flip[2]);

    /* Bytes that neither record uses are left as erased flash, which the
     * board then does not have to write. */
    int erased = 0;
    for (size_t i = 0; i < FR_SETTINGS_BYTES; i++) {
        erased += bytes[i] == 0xFF;
    }
    CHECK(erased > 250);
    CHECK(bytes[FR_SETTINGS_TUNING_AT - 1] == 0xFF && bytes[FR_SETTINGS_BYTES - 1] == 0xFF);

    /* A page never written, and one of zeros: nothing found, defaults. */
    fr_settings_t fresh;
    fr_settings_defaults(&fresh);
    memset(bytes, 0xFF, sizeof bytes);
    CHECK(fr_settings_load(&back, bytes) == 0);
    CHECK(!calibrated(&back) && same_tuning(&back, &fresh));
    memset(bytes, 0, sizeof bytes);
    CHECK(fr_settings_load(&back, bytes) == 0);
    CHECK(!calibrated(&back) && same_tuning(&back, &fresh));
}

/* Any one bit wrong anywhere in a record loses that record and only that
 * record; a bit wrong outside both loses nothing. */
static void test_damage(void)
{
    fr_settings_t s, back, fresh;
    sample(&s);
    fr_settings_defaults(&fresh);
    fr_settings_store(&s, bytes);

    size_t cal_end = 8 + sizeof(fr_calibration_t) + 2;
    size_t tune_end = FR_SETTINGS_TUNING_AT + 8 + sizeof(fr_tuning_t) + 2;
    CHECK(cal_end <= FR_SETTINGS_TUNING_AT && tune_end <= FR_SETTINGS_BYTES);

    for (size_t at = 0; at < FR_SETTINGS_BYTES; at++) {
        for (int bit = 0; bit < 8; bit++) {
            bytes[at] ^= (uint8_t)(1u << bit);
            uint8_t found = fr_settings_load(&back, bytes);
            bytes[at] ^= (uint8_t)(1u << bit);
            uint8_t want = FR_SETTINGS_HAS_CALIBRATION | FR_SETTINGS_HAS_TUNING;
            if (at < cal_end) {
                want = FR_SETTINGS_HAS_TUNING;
            } else if (at >= FR_SETTINGS_TUNING_AT && at < tune_end) {
                want = FR_SETTINGS_HAS_CALIBRATION;
            }
            checks++;
            bool ok = found == want;
            ok = ok && ((found & FR_SETTINGS_HAS_CALIBRATION) ? same_calibration(&back, &s) : !calibrated(&back));
            ok = ok && ((found & FR_SETTINGS_HAS_TUNING) ? same_tuning(&back, &s) : same_tuning(&back, &fresh));
            if (!ok) {
                failures++;
                printf("FAIL: bit %d of byte %u flipped: found %u, wanted %u\n", bit, (unsigned)at, (unsigned)found,
                       (unsigned)want);
            }
        }
    }

    /* A record from a firmware with another version of it, checksum and all: not read. */
    fr_settings_store(&s, bytes);
    bytes[4] = 2;
    uint16_t crc = fr_crc16(bytes, 8 + sizeof(fr_calibration_t));
    bytes[8 + sizeof(fr_calibration_t)] = (uint8_t)crc;
    bytes[8 + sizeof(fr_calibration_t) + 1] = (uint8_t)(crc >> 8);
    CHECK(fr_settings_load(&back, bytes) == FR_SETTINGS_HAS_TUNING);
    CHECK(!calibrated(&back) && same_tuning(&back, &s));
}

/* A checksum says the bytes are the ones that were written, not that they
 * make sense. Each of these is stored whole and correctly. */
static void test_nonsense(void)
{
    fr_settings_t s, back;

    sample(&s);
    s.calibration.cal[0].motor_sign = 2;
    s.calibration.cal[1].raw_lo = 3000;
    s.calibration.cal[1].raw_hi = 3000;
    s.calibration.cal[2].raw_hi = 4096;
    s.calibration.cal[3].raw_lo = 3500;
    s.calibration.cal[3].raw_hi = 200;
    fr_settings_store(&s, bytes);
    CHECK(fr_settings_load(&back, bytes) == (FR_SETTINGS_HAS_CALIBRATION | FR_SETTINGS_HAS_TUNING));
    for (int i = 0; i < 4; i++) {
        CHECK(back.calibration.cal[i].motor_sign == 0); /* not calibrated: it will not be driven */
    }
    CHECK(back.calibration.cal[4].motor_sign == 1 && back.calibration.cal[4].raw_hi == 4004);

    /* A flip kept as some other byte than 0 or 1 reads as flipped. */
    sample(&s);
    fr_settings_store(&s, bytes);
    size_t flip_at = 8 + offsetof(fr_calibration_t, flip) + 1;
    CHECK(bytes[flip_at] == 0);
    bytes[flip_at] = 0x40;
    uint16_t crc = fr_crc16(bytes, 8 + sizeof(fr_calibration_t));
    bytes[8 + sizeof(fr_calibration_t)] = (uint8_t)crc;
    bytes[8 + sizeof(fr_calibration_t) + 1] = (uint8_t)(crc >> 8);
    CHECK(fr_settings_load(&back, bytes) & FR_SETTINGS_HAS_CALIBRATION);
    uint8_t as_byte;
    memcpy(&as_byte, &back.calibration.flip[1], 1);
    CHECK(as_byte == 1);

    /* Numbers far outside their range, and ones that are not numbers. */
    sample(&s);
    s.tuning.motion.pid.kp = 1.0e9f;
    s.tuning.motion.pid.out_min = -3.0f;
    s.tuning.motion.pid.slew = NAN;
    s.tuning.motion.filter_alpha = INFINITY;
    s.tuning.motion.stall_duty = 0.0f;
    s.tuning.motion.cal_duty = 5.0f;
    s.tuning.motion.stall_ms = 0;
    s.tuning.motion.move_max_ms = 65535;
    s.tuning.motion.tries = 0;
    s.tuning.touch.on_ratio = 0.0f;
    s.tuning.touch.off_ratio = 7.0f;
    s.tuning.ilim_ma = 5000;
    s.tuning.oled = 9;
    fr_settings_store(&s, bytes);
    CHECK(fr_settings_load(&back, bytes) == (FR_SETTINGS_HAS_CALIBRATION | FR_SETTINGS_HAS_TUNING));
    CHECK(get(&back, "kp") == 100000);
    CHECK(get(&back, "minduty") == 0);
    CHECK(get(&back, "slew") == 0);
    CHECK(get(&back, "alpha") == 1000);
    CHECK(get(&back, "stallduty") == 50);
    CHECK(get(&back, "calduty") == 1000);
    CHECK(get(&back, "stallms") == 20);
    CHECK(get(&back, "movemax") == 10000);
    CHECK(get(&back, "tries") == 1);
    CHECK(get(&back, "touchon") == 500);
    CHECK(get(&back, "touchoff") == 999);
    CHECK(get(&back, "ilim") == 1030);
    CHECK(get(&back, "oled") == 1);
    CHECK(back.tuning.motion.pid.slew == 0.0f);       /* what the firmware works with is a number again */
    CHECK(back.tuning.motion.filter_alpha == 1.0f);
    CHECK(back.tuning.motion.cal_duty <= 1.0f);
}

int main(void)
{
    test_defaults();
    test_names();
    test_swap();
    test_kept();
    test_damage();
    test_nonsense();
    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
