/* Tests for the assembled board's power rules that run on the PC:
 * `make -C firmware/stm32 test`. Each case is a row of docs/pcb.md, "Firmware
 * rules the hardware relies on". */
#include <stdio.h>

#include "fr_power.h"

static int checks, failures;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); \
        } \
    } while (0)

/* Readings as PC5 and the jack would give them. */
#define CC_500MA 210 /* half of 0.41 V */
#define CC_1A5 460   /* half of 0.92 V */
#define CC_3A 840    /* half of 1.68 V */

typedef struct {
    fr_power_t p;
    fr_power_in_t in;
    fr_power_out_t out;
    uint32_t now;
    uint32_t t0;
    /* Kept across steps, to check ordering. */
    uint32_t enabled_at;   /* the first step with the enable high since it was last low */
    uint32_t loads_off_ms; /* how long loads_off had been true, unbroken, at that step */
    uint32_t off_run;
    bool was_enabled;
} sim_t;

static void sim_start(sim_t *s, uint32_t t0, uint16_t cc_mv, uint16_t barrel_mv)
{
    *s = (sim_t){0};
    s->now = s->t0 = t0;
    s->in = (fr_power_in_t){.reading_ok = true, .want_boost = true, .cc_mv = cc_mv, .barrel_mv = barrel_mv};
    fr_power_init(&s->p, t0);
}

/* One millisecond. */
static void sim_step(sim_t *s)
{
    fr_power_step(&s->p, &s->in, s->now, &s->out);
    if (s->out.boost_en && !s->was_enabled) {
        s->enabled_at = s->now;
        s->loads_off_ms = s->off_run;
    }
    s->was_enabled = s->out.boost_en;
    s->off_run = s->out.loads_off ? s->off_run + 1 : 0;
    s->now++;
}

static void sim_run(sim_t *s, uint32_t ms)
{
    for (uint32_t i = 0; i < ms; i++) {
        sim_step(s);
    }
}

static void test_thresholds(void)
{
    CHECK(fr_power_offer(0) == FR_OFFER_500MA);
    CHECK(fr_power_offer(329) == FR_OFFER_500MA);
    CHECK(fr_power_offer(330) == FR_OFFER_1A5);
    CHECK(fr_power_offer(620) == FR_OFFER_1A5);
    CHECK(fr_power_offer(621) == FR_OFFER_3A);
    CHECK(fr_power_offer(3300) == FR_OFFER_3A);

    CHECK(fr_power_barrel(0) == FR_BARREL_NONE);
    CHECK(fr_power_barrel(2499) == FR_BARREL_NONE);
    CHECK(fr_power_barrel(2500) == FR_BARREL_BAND);
    CHECK(fr_power_barrel(7999) == FR_BARREL_BAND);
    CHECK(fr_power_barrel(8000) == FR_BARREL_GOOD);
    CHECK(fr_power_barrel(16000) == FR_BARREL_GOOD);
    CHECK(fr_power_barrel(16001) == FR_BARREL_HIGH);
}

/* Rule: wait 1 s after power-up; drivers low and LEDs off before the enable. */
static void test_startup(uint32_t t0)
{
    sim_t s;
    sim_start(&s, t0, CC_3A, 300);
    sim_run(&s, 1000); /* steps at 0 to 999 ms */
    CHECK(!s.out.boost_en);
    CHECK(s.out.loads_off);
    CHECK(s.out.why == FR_PWR_STARTUP);
    CHECK(s.out.offer == FR_OFFER_3A);
    CHECK(s.out.faults == 0);
    CHECK(s.enabled_at == 0 && !s.was_enabled);

    sim_run(&s, 50);
    CHECK(s.out.boost_en);
    CHECK(s.enabled_at - t0 >= FR_PWR_STARTUP_MS + 2);
    CHECK(s.enabled_at - t0 <= FR_PWR_STARTUP_MS + 5);
    CHECK(s.loads_off_ms >= 1000);
    CHECK(s.out.why == FR_PWR_BOOSTING);
    /* The rail is not motor power until the soft-start has run. */
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE && s.out.loads_off);
    CHECK(s.out.rail_mv == 0 && s.out.ilim_max_ma == 0 && s.out.movers_max == 0);

    sim_run(&s, 100);
    CHECK(s.out.boost_en);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_USB && !s.out.loads_off);
    CHECK(s.out.rail_mv == 12500);
    CHECK(s.out.ilim_max_ma == 500); /* rule: 0.50 A or less on a 3 A offer */
    CHECK(s.out.movers_max == 1);    /* rule: one fader at a time on USB */
    CHECK(s.out.faults == 0);
}

/* Rule: enable the boost only on a 1.5 A or 3 A offer. */
static void test_offers(void)
{
    sim_t s;
    sim_start(&s, 0, CC_500MA, 0);
    sim_run(&s, 5000);
    CHECK(!s.out.boost_en && !s.was_enabled);
    CHECK(s.out.offer == FR_OFFER_500MA);
    CHECK(s.out.why == FR_PWR_PORT_TOO_SMALL);
    CHECK(s.out.faults == FR_PWR_FAULT_NO_POWER);
    CHECK(s.out.loads_off);

    sim_start(&s, 0, CC_1A5, 0);
    sim_run(&s, 1200);
    CHECK(s.out.boost_en);
    CHECK(s.out.offer == FR_OFFER_1A5);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_USB);
    CHECK(s.out.ilim_max_ma == 400); /* rule: 0.40 A or less on a 1.5 A offer */
    CHECK(s.out.faults == 0);

    /* No fault is shown for a small port while the first second runs. */
    sim_start(&s, 0, CC_500MA, 0);
    sim_run(&s, 500);
    CHECK(s.out.faults == 0);
}

/* Rule: re-read PC5 continuously. */
static void test_offer_changes(void)
{
    sim_t s;
    sim_start(&s, 0, CC_3A, 0);
    sim_run(&s, 1200);
    CHECK(s.out.boost_en && s.out.ilim_max_ma == 500);

    /* A 5 ms dip, as a burst of traffic on the CC line might give: ignored. */
    s.in.cc_mv = CC_500MA;
    sim_run(&s, 5);
    s.in.cc_mv = CC_3A;
    sim_run(&s, 50);
    CHECK(s.out.boost_en && s.out.offer == FR_OFFER_3A);

    /* The port drops to 1.5 A: the boost stays, the motor limit comes down. */
    s.in.cc_mv = CC_1A5;
    sim_run(&s, 14);
    CHECK(s.out.offer == FR_OFFER_3A);
    sim_run(&s, 2);
    CHECK(s.out.offer == FR_OFFER_1A5);
    CHECK(s.out.boost_en && s.out.motor_power == FR_MOTOR_POWER_USB && s.out.ilim_max_ma == 400);

    /* The port drops to 0.5 A: the boost goes off within the debounce. */
    s.in.cc_mv = CC_500MA;
    sim_run(&s, 16);
    CHECK(!s.out.boost_en);
    CHECK(s.out.loads_off && s.out.motor_power == FR_MOTOR_POWER_NONE);
    CHECK(s.out.faults == FR_PWR_FAULT_NO_POWER);

    /* Back to 3 A: enabled again, after the quiet time. */
    s.in.cc_mv = CC_3A;
    sim_run(&s, 30);
    CHECK(s.out.boost_en);
    CHECK(s.loads_off_ms >= 2);
    CHECK(s.out.faults == 0);
}

/* Rule: hold the boost off while the barrel reads 2.5 to 8 V. The one rule
 * whose failure can damage the board. */
static void test_band(void)
{
    sim_t s;

    /* A 5 V adapter is in the jack from the start. */
    sim_start(&s, 0, CC_3A, 5000);
    sim_run(&s, 10000);
    CHECK(!s.was_enabled && s.enabled_at == 0);
    CHECK(s.out.why == FR_PWR_BARREL_BAND);
    CHECK(s.out.faults & FR_PWR_FAULT_BARREL_BAND);
    CHECK(s.out.loads_off);

    /* Every voltage in the band, at both edges, keeps it off; just outside does not. */
    static const uint16_t in_band[] = {2500, 2501, 3300, 5000, 7300, 7999};
    for (unsigned i = 0; i < sizeof in_band / sizeof in_band[0]; i++) {
        sim_start(&s, 0, CC_3A, in_band[i]);
        sim_run(&s, 3000);
        CHECK(!s.was_enabled && s.enabled_at == 0);
    }
    sim_start(&s, 0, CC_3A, 2499);
    sim_run(&s, 3000);
    CHECK(s.out.boost_en && s.out.why == FR_PWR_BOOSTING);

    /* The boost is running and a 5 V adapter is plugged in: off on that very step. */
    sim_start(&s, 0, CC_3A, 0);
    sim_run(&s, 1500);
    CHECK(s.out.boost_en && s.out.motor_power == FR_MOTOR_POWER_USB);
    s.in.barrel_mv = 5000;
    sim_step(&s);
    CHECK(!s.out.boost_en);
    CHECK(s.out.loads_off && s.out.motor_power == FR_MOTOR_POWER_NONE);
    CHECK(s.out.faults == 0); /* not yet: a plug going in passes through here too */
    sim_run(&s, 300);
    CHECK(!s.out.boost_en);
    CHECK(s.out.faults & FR_PWR_FAULT_BARREL_BAND);

    /* It is pulled out again: off for 100 ms more, then the quiet time, then on. */
    s.in.barrel_mv = 0;
    sim_run(&s, 99);
    CHECK(!s.out.boost_en && s.out.why == FR_PWR_BARREL_BAND);
    CHECK(!(s.out.faults & FR_PWR_FAULT_BARREL_BAND));
    sim_run(&s, 10);
    CHECK(s.out.boost_en);
    CHECK(s.loads_off_ms >= 100);

    /* One reading in the band is enough, and restarts the 100 ms. */
    s.in.barrel_mv = 2600;
    sim_step(&s);
    CHECK(!s.out.boost_en);
    s.in.barrel_mv = 0;
    sim_run(&s, 60);
    s.in.barrel_mv = 2600;
    sim_step(&s);
    s.in.barrel_mv = 0;
    sim_run(&s, 99);
    CHECK(!s.out.boost_en);
    sim_run(&s, 10);
    CHECK(s.out.boost_en);
}

/* A good 12 V supply is plugged in while the boost runs, then pulled out:
 * docs/bench.md, "Barrel supply". */
static void test_barrel_switchover(void)
{
    sim_t s;
    sim_start(&s, 0, CC_3A, 0);
    sim_run(&s, 1500);
    CHECK(s.out.boost_en && s.out.motor_power == FR_MOTOR_POWER_USB);

    /* Rising through the band for 3 ms. */
    s.in.barrel_mv = 3000;
    sim_step(&s);
    CHECK(!s.out.boost_en);
    s.in.barrel_mv = 6000;
    sim_step(&s);
    s.in.barrel_mv = 7900;
    sim_step(&s);
    CHECK(!s.out.boost_en);

    /* At 12.1 V the barrel is motor power at once: the board has switched over by itself. */
    s.in.barrel_mv = 12100;
    sim_step(&s);
    CHECK(s.out.barrel == FR_BARREL_GOOD);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_BARREL && !s.out.loads_off);
    CHECK(s.out.rail_mv == 11700); /* rule: the PA5 reading less 0.4 V */
    CHECK(s.out.ilim_max_ma == 1030);
    CHECK(s.out.movers_max == 5);
    CHECK(s.out.faults == 0);

    /* The enable goes back up once the band has been clear for 100 ms, so the
     * boost can take over if the supply dies. It needs no quiet rail: the
     * board is holding the boost off. */
    sim_run(&s, 98);
    CHECK(!s.out.boost_en);
    sim_run(&s, 3);
    CHECK(s.out.boost_en && s.out.why == FR_PWR_ARMED);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_BARREL && !s.out.loads_off);
    sim_run(&s, 1000);

    /* Pulled out, falling through the band for 2 ms. */
    s.in.barrel_mv = 6000;
    sim_step(&s);
    CHECK(!s.out.boost_en);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE && s.out.loads_off);
    s.in.barrel_mv = 3000;
    sim_step(&s);
    s.in.barrel_mv = 300;
    sim_run(&s, 99);
    CHECK(!s.out.boost_en);
    sim_run(&s, 10);
    CHECK(s.out.boost_en && s.out.why == FR_PWR_BOOSTING);
    CHECK(s.loads_off_ms >= 100);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE); /* still ramping */
    sim_run(&s, 100);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_USB && s.out.rail_mv == 12500);
    /* bench.md: the rail is back within a second of the unplug. */
    CHECK(s.out.faults == 0);

    /* Pulled out so fast that no reading lands in the band. The enable was
     * high throughout, so the board restarts the boost by itself; the rail is
     * still not motor power until the ramp has run. */
    s.in.barrel_mv = 12100;
    sim_run(&s, 500);
    CHECK(s.out.boost_en && s.out.motor_power == FR_MOTOR_POWER_BARREL);
    s.in.barrel_mv = 100;
    sim_step(&s);
    CHECK(s.out.boost_en);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE && s.out.loads_off);
    sim_run(&s, 98);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE);
    sim_run(&s, 2);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_USB);
}

/* Barrel power with a port too small for the boost: the faders still run. */
static void test_barrel_on_small_port(void)
{
    sim_t s;
    sim_start(&s, 0, CC_500MA, 12000);
    sim_run(&s, 2000);
    CHECK(!s.out.boost_en && s.out.why == FR_PWR_PORT_TOO_SMALL);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_BARREL);
    CHECK(s.out.rail_mv == 11600);
    CHECK(s.out.faults == 0);

    /* The 9 V supply works too. */
    s.in.barrel_mv = 9100;
    sim_run(&s, 10);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_BARREL && s.out.rail_mv == 8700);
}

/* Rule: no motor drive when the barrel reads above 16 V or below 8 V. */
static void test_barrel_range(void)
{
    sim_t s;
    sim_start(&s, 0, CC_3A, 16000);
    sim_run(&s, 2000);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_BARREL && s.out.faults == 0);

    s.in.barrel_mv = 16500; /* as far as PA5 reads */
    sim_run(&s, 10);
    CHECK(s.out.barrel == FR_BARREL_HIGH);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE && s.out.loads_off);
    CHECK(s.out.rail_mv == 0 && s.out.ilim_max_ma == 0 && s.out.movers_max == 0);
    CHECK(s.out.faults == FR_PWR_FAULT_BARREL_HIGH);

    s.in.barrel_mv = 7999;
    sim_run(&s, 10);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE);
}

static void test_switch_and_readings(void)
{
    sim_t s;

    /* Switched off by the console: off, and no fault. */
    sim_start(&s, 0, CC_3A, 0);
    s.in.want_boost = false;
    sim_run(&s, 3000);
    CHECK(!s.was_enabled && s.out.why == FR_PWR_SWITCHED_OFF);
    CHECK(s.out.faults == 0);
    s.in.want_boost = true;
    sim_run(&s, 10);
    CHECK(s.out.boost_en);
    CHECK(s.loads_off_ms >= 2);
    s.in.want_boost = false;
    sim_step(&s);
    CHECK(!s.out.boost_en && s.out.loads_off);

    /* The analog inputs stop working: off at once, and a fault. */
    sim_start(&s, 0, CC_3A, 0);
    sim_run(&s, 1500);
    CHECK(s.out.boost_en);
    s.in.reading_ok = false;
    sim_step(&s);
    CHECK(!s.out.boost_en && s.out.loads_off);
    CHECK(s.out.why == FR_PWR_NO_READING);
    CHECK(s.out.faults == FR_PWR_FAULT_READING);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE);
    /* They come back: treated like a supply leaving the band. */
    s.in.reading_ok = true;
    sim_run(&s, 99);
    CHECK(!s.out.boost_en);
    sim_run(&s, 30);
    CHECK(s.out.boost_en && s.out.faults == 0);

    /* Never working: never enabled, even with a good barrel reading sitting in the input. */
    sim_start(&s, 0, CC_3A, 12000);
    s.in.reading_ok = false;
    sim_run(&s, 5000);
    CHECK(!s.was_enabled);
    CHECK(s.out.motor_power == FR_MOTOR_POWER_NONE && s.out.loads_off);
}

/* The enable never rises with the rail loaded, whatever the inputs do. */
static void test_never_enabled_loaded(void)
{
    static const uint16_t cc[] = {0, CC_500MA, 329, 330, CC_1A5, 620, 621, CC_3A};
    static const uint16_t barrel[] = {0, 2499, 2500, 5000, 7999, 8000, 12000, 16000, 16001};
    uint32_t seed = 12345;
    sim_t s;
    sim_start(&s, 4000000000u, CC_3A, 0);
    bool prev_en = false;
    bool prev_loads_off = true;
    fr_barrel_t prev_barrel = FR_BARREL_NONE;
    for (int i = 0; i < 400000; i++) {
        seed = seed * 1664525u + 1013904223u;
        uint32_t r = seed >> 8;
        if (r % 97 == 0) {
            s.in.cc_mv = cc[(r >> 8) % (sizeof cc / sizeof cc[0])];
        }
        if (r % 131 == 0) {
            s.in.barrel_mv = barrel[(r >> 12) % (sizeof barrel / sizeof barrel[0])];
        }
        if (r % 1009 == 0) {
            s.in.want_boost = !s.in.want_boost;
        }
        if (r % 4999 == 0) {
            s.in.reading_ok = !s.in.reading_ok;
        }
        sim_step(&s);
        bool in_band = !s.in.reading_ok || fr_power_barrel(s.in.barrel_mv) == FR_BARREL_BAND;
        if (in_band && s.out.boost_en) {
            failures++;
            printf("FAIL enabled with the barrel in the band at step %d\n", i);
            break;
        }
        if (s.out.boost_en && !prev_en) {
            /* A rising enable: either the rail was unloaded on the step before,
             * or the barrel was carrying it and the enable does nothing. */
            bool barrel_live = prev_barrel == FR_BARREL_GOOD || prev_barrel == FR_BARREL_HIGH;
            if (!prev_loads_off && !barrel_live) {
                failures++;
                printf("FAIL enabled onto a loaded rail at step %d\n", i);
                break;
            }
        }
        if (s.out.boost_en && s.out.offer != FR_OFFER_1A5 && s.out.offer != FR_OFFER_3A) {
            failures++;
            printf("FAIL enabled on a small port at step %d\n", i);
            break;
        }
        prev_en = s.out.boost_en;
        prev_loads_off = s.out.loads_off;
        prev_barrel = s.out.barrel;
    }
    checks++;
}

int main(void)
{
    test_thresholds();
    test_startup(0);
    test_startup(0xFFFFFE00u); /* the millisecond counter wraps during the first second */
    test_offers();
    test_offer_changes();
    test_band();
    test_barrel_switchover();
    test_barrel_on_small_port();
    test_barrel_range();
    test_switch_and_readings();
    test_never_enabled_loaded();
    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
