/* Moving the faders (src/fr_motion.c) against five pretend faders:
 * `make -C firmware/stm32 test`. Each pretend fader has two end stops, a motor
 * that may be wired either way round, friction, a little lag, a noisy wiper,
 * and a hand that can hold it and take it somewhere, whose finger is read as
 * the board reads one: never while a motor is driven. What this cannot check
 * is the real motor, or what a pulse feels like: every gain and time here is a
 * starting point until tuned on the board. */
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "fr_motion.h"
#include "fr_touch_gate.h"

static int checks, failures;
static uint32_t now_ms;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  at %u ms  %s\n", __FILE__, __LINE__, (unsigned)now_ms, #cond); \
        } \
    } while (0)

/* ---- The pretend faders ----------------------------------------------------------- */

#define STOP_LO 40.0f
#define STOP_HI 2740.0f /* about 2.2 V of 3.3 V */
#define FULL_SPEED 10800.0f /* counts a second at full drive: end to end in a quarter of a second */

typedef struct {
    float pos;      /* counts */
    float vel;
    int wired;      /* +1: forward raises the reading; -1: the motor's two wires are the other way round */
    bool held;      /* a hand has it */
    bool no_motor;  /* the motor cable is not plugged in */
} plant_t;

static plant_t plant[FR_FADERS];
static fr_motion_t motion;
static fr_motion_in_t in;
static fr_motion_out_t out;
static uint32_t noise_state = 12345u;

/* What every step is held to, whatever the test. */
static float worst_drive;   /* the largest drive seen since it was last cleared */
static int most_movers;     /* the most faders driven in one millisecond */

/* A hand, and the touch readings. A reading of every lever arrives every
 * READ_MS, and none that a motor was driven during or in the 5 ms before
 * (fr_touch_gate.h): the test stands in for the board and the main loop here. */
#define READ_MS 15
static bool hand[FR_FADERS];  /* a finger is on the lever */
static bool readings_stopped; /* no reading arrives at all */
static uint32_t still_ms;     /* how long no motor has been driven */

/* Every pulse a click gave, since setup. */
#define PULSES 4096
static struct {
    int fader;
    uint32_t began;
    uint32_t lasted; /* 0 while it is under way */
    float level;     /* where the lever was when it began */
    float push;      /* which way it pushed the lever, in counts: + raises the reading */
    float going;     /* which way the lever was going then, in counts a millisecond */
    float drive;     /* the drive at its start */
} pulses[PULSES];
static int pulse_n;
static int pulse_open[FR_FADERS];        /* the pulse under way, or -1 */
static bool was_driven[FR_FADERS];       /* by anything, ever */
static uint32_t last_driven[FR_FADERS];  /* the last millisecond it was */
static uint32_t last_pulse[FR_FADERS];   /* how long the fader's last pulse lasted */
static uint32_t driven_ms[FR_FADERS];    /* milliseconds of drive, since setup */
static float was_at[FR_FADERS];          /* where each lever was a millisecond ago */

static int noise(void)
{
    noise_state = noise_state * 1664525u + 1013904223u;
    return (int)((noise_state >> 16) % 5u) - 2; /* -2 to +2 counts */
}

static void plant_step(plant_t *p, float drive)
{
    float want = 0.0f;
    if (!p->no_motor && fabsf(drive) >= 0.08f) { /* below this it hums and stays put */
        want = drive * (float)p->wired * FULL_SPEED;
    }
    /* It takes a moment to get going, and friction stops it quickly. */
    p->vel += (want - p->vel) * (want != 0.0f ? 0.001f / 0.015f : 0.001f / 0.004f);
    if (p->held) {
        p->vel = 0.0f;
    }
    p->pos += p->vel * 0.001f;
    if (p->pos < STOP_LO) {
        p->pos = STOP_LO;
        p->vel = 0.0f;
    }
    if (p->pos > STOP_HI) {
        p->pos = STOP_HI;
        p->vel = 0.0f;
    }
}

static float level_of(int i);

/* The click's rules, from what one fader was given this millisecond. Checked
 * every millisecond of every test, whatever the click has been set to. */
static void hold_click(int i)
{
    bool pulsing = motion.f[i].state == FR_MOVE_CLICK;
    int open = pulse_open[i];

    if (pulsing && open < 0) {
        /* A pulse begins. Only under a finger that a reading showed; only
         * with the motor off since its last drive for the least gap, and for
         * four times as long as its last pulse lasted. */
        uint32_t off = was_driven[i] ? now_ms - last_driven[i] - 1u : UINT32_MAX;
        uint32_t need = FR_CLICK_REST_TIMES * last_pulse[i];
        need = need < FR_CLICK_GAP_MIN ? FR_CLICK_GAP_MIN : need;
        checks++;
        if (!in.finger[i] || !hand[i] || off < need || out.drive[i] == 0.0f) {
            failures++;
            printf("FAIL at %u ms: fader %d given a pulse with finger %d, hand %d, %u ms after its last drive (%u needed)\n",
                   (unsigned)now_ms, i, (int)in.finger[i], (int)hand[i], (unsigned)off, (unsigned)need);
        }
        if (pulse_n < PULSES) {
            open = pulse_n++;
            pulses[open].fader = i;
            pulses[open].began = now_ms;
            pulses[open].lasted = 0;
            pulses[open].level = level_of(i);
            pulses[open].push = out.drive[i] * (float)plant[i].wired;
            pulses[open].going = plant[i].pos - was_at[i];
            pulses[open].drive = out.drive[i];
            pulse_open[i] = open;
        }
    }
    if (pulsing && open >= 0) {
        /* Never longer than the longest a pulse may be. */
        checks++;
        if (now_ms - pulses[open].began + 1u > FR_CLICK_MS_MAX) {
            failures++;
            printf("FAIL at %u ms: fader %d's pulse has lasted %u ms\n", (unsigned)now_ms, i,
                   (unsigned)(now_ms - pulses[open].began + 1u));
        }
    }
    if (!pulsing && open >= 0) {
        pulses[open].lasted = now_ms - pulses[open].began;
        last_pulse[i] = pulses[open].lasted;
        pulse_open[i] = -1;
    }
    if (out.drive[i] != 0.0f) {
        was_driven[i] = true;
        last_driven[i] = now_ms;
        driven_ms[i]++;
    }
    was_at[i] = plant[i].pos;
}

static void step(void)
{
    uint16_t raw[FR_FADERS];
    for (int i = 0; i < FR_FADERS; i++) {
        int reading = (int)(plant[i].pos + 0.5f) + noise();
        raw[i] = (uint16_t)(reading < 0 ? 0 : reading);
    }
    now_ms++;
    fr_motion_step(&motion, raw, &in, now_ms, &out);

    int movers = 0;
    bool any = false;
    for (int i = 0; i < FR_FADERS; i++) {
        float size = fabsf(out.drive[i]);
        if (size > worst_drive) {
            worst_drive = size;
        }
        if (size > 0.0f) {
            any = true;
        }
        if (motion.f[i].state == FR_MOVE_MOVING || motion.f[i].state == FR_MOVE_CAL_UP ||
            motion.f[i].state == FR_MOVE_CAL_DOWN || motion.f[i].state == FR_MOVE_CLICK) {
            movers++;
        }
        hold_click(i);
        /* Checked every millisecond of every test: never past the cap, and
         * never a drive on a fader that may not be driven. */
        checks++;
        if (size > in.out_max + 1e-6f) {
            failures++;
            printf("FAIL at %u ms: fader %d driven at %.3f with the cap at %.3f\n", (unsigned)now_ms, i, (double)size,
                   (double)in.out_max);
        }
        plant_step(&plant[i], out.drive[i]);
    }
    if (movers > most_movers) {
        most_movers = movers;
    }
    checks++;
    if (movers > in.movers_max || out.quiet == any) {
        failures++;
        printf("FAIL at %u ms: %d faders driven with %u allowed, quiet %d\n", (unsigned)now_ms, movers,
               (unsigned)in.movers_max, (int)out.quiet);
    }

    /* The touch readings, for the next step. One that ends now began READ_MS
     * ago, with the motors already still for the gate's rest. */
    still_ms = any ? 0 : still_ms + 1;
    if (!readings_stopped && still_ms >= FR_TOUCH_GATE_REST_MS + READ_MS &&
        (still_ms - FR_TOUCH_GATE_REST_MS) % READ_MS == 0) {
        for (int i = 0; i < FR_FADERS; i++) {
            in.finger[i] = hand[i];
            in.touch_reading[i]++;
        }
    }
}

static void run(uint32_t ms)
{
    for (uint32_t i = 0; i < ms; i++) {
        step();
    }
}

/* Where the fader really is, on the scale of the calibration in use (and not flipped). */
static float level_of(int i)
{
    float lo = (float)motion.cal[i].raw_lo;
    float hi = (float)motion.cal[i].raw_hi;
    return (plant[i].pos - lo) / (hi - lo) * 1000.0f;
}

/* Five faders at mid travel, wired the usual way, calibrated as a perfect
 * calibration would leave them, on a barrel supply that lets all five move. */
static void setup(void)
{
    fr_fader_cal_t cal[FR_FADERS];
    bool flip[FR_FADERS] = {false, false, false, false, false};
    for (int i = 0; i < FR_FADERS; i++) {
        plant[i] = (plant_t){.pos = (STOP_LO + STOP_HI) / 2.0f, .wired = 1};
        cal[i] = (fr_fader_cal_t){.raw_lo = (uint16_t)STOP_LO + 12, .raw_hi = (uint16_t)STOP_HI - 12, .motor_sign = 1};
        in.enabled[i] = true;
        in.target[i] = 500;
    }
    in.out_max = 0.72f; /* 9 V on the 12.5 V rail */
    in.movers_max = 5;
    for (int i = 0; i < FR_FADERS; i++) {
        hand[i] = false;
        in.finger[i] = false;
        pulse_open[i] = -1;
        was_driven[i] = false;
        last_pulse[i] = 0;
        driven_ms[i] = 0;
        was_at[i] = plant[i].pos;
    }
    readings_stopped = false;
    pulse_n = 0;
    fr_motion_init(&motion, &fr_motion_defaults, cal, flip);
    /* The loop's own limit on the drive is lifted, so that the cap for the
     * rail is the one in force: that cap is what these tests hold it to. */
    motion.cfg.pid.out_max = 1.0f;
    worst_drive = 0.0f;
    most_movers = 0;
    run(50); /* the filters settle */
}

/* ---- Tests ------------------------------------------------------------------------ */

static void test_a_move_arrives_and_goes_quiet(void)
{
    setup();
    in.target[0] = 900;
    run(600);
    CHECK(fabsf(level_of(0) - 900.0f) <= 6.0f);
    CHECK(motion.f[0].state == FR_MOVE_IDLE && out.drive[0] == 0.0f && out.quiet);
    CHECK(!motion.f[0].stalled);
    CHECK(worst_drive > 0.3f && worst_drive <= 0.72f + 1e-6f);

    in.target[0] = 30;
    run(600);
    CHECK(fabsf(level_of(0) - 30.0f) <= 6.0f && out.quiet);

    /* Small steps, each way. */
    for (int target = 100; target <= 900; target += 100) {
        in.target[0] = (uint16_t)target;
        run(300);
        CHECK(fabsf(level_of(0) - (float)target) <= 6.0f && out.quiet);
    }
    /* The other four never moved. */
    for (int i = 1; i < FR_FADERS; i++) {
        CHECK(fabsf(level_of(i) - 500.0f) <= 1.0f);
    }
}

static void test_noise_does_not_start_a_move(void)
{
    setup();
    in.target[2] = 505; /* five levels off: inside the starting band */
    worst_drive = 0.0f;
    run(3000);
    CHECK(worst_drive == 0.0f);
    in.target[2] = 520; /* far enough */
    run(300);
    CHECK(worst_drive > 0.0f && fabsf(level_of(2) - 520.0f) <= 6.0f);
}

static void test_either_motor_wiring_and_a_flipped_fader(void)
{
    /* The motor's wires the other way round, and calibration knows. */
    setup();
    plant[1].wired = -1;
    motion.cal[1].motor_sign = -1;
    in.target[1] = 800;
    run(600);
    CHECK(fabsf(level_of(1) - 800.0f) <= 6.0f && out.quiet);

    /* Level 1000 at the low-reading stop. */
    setup();
    motion.flip[3] = true;
    run(5);
    CHECK(motion.f[3].level >= 495 && motion.f[3].level <= 505);
    in.target[3] = 900;
    run(600);
    CHECK(fabsf(level_of(3) - 100.0f) <= 6.0f && out.quiet); /* 900 by the flipped scale is 100 by the reading */
    CHECK(motion.f[3].level >= 894 && motion.f[3].level <= 906);

    /* Wiring the calibration does not know about: the fader runs away, hits
     * the stop, and is cut. Nothing drives it past the cut. */
    setup();
    plant[4].wired = -1;
    in.target[4] = 800;
    run(400);
    CHECK(motion.f[4].state == FR_MOVE_BLOCKED && motion.f[4].stalled && out.drive[4] == 0.0f);
}

static void test_a_held_fader_is_cut(void)
{
    setup();
    plant[0].held = true;
    in.target[0] = 900;
    uint32_t began = now_ms;
    uint32_t cut_at = 0;
    for (int i = 0; i < 1000 && cut_at == 0; i++) {
        step();
        if (motion.f[0].state == FR_MOVE_BLOCKED) {
            cut_at = now_ms;
        }
    }
    CHECK(cut_at != 0 && cut_at - began <= 250); /* 150 ms of pushing, plus the ramp up */
    CHECK(motion.f[0].stalled && out.drive[0] == 0.0f && out.quiet);

    /* It tries again after a second, three times in all, then waits. */
    int cuts = 1;
    fr_move_state_t last = FR_MOVE_BLOCKED;
    for (int i = 0; i < 8000; i++) {
        step();
        if (motion.f[0].state == FR_MOVE_BLOCKED && last != FR_MOVE_BLOCKED) {
            cuts++;
        }
        last = motion.f[0].state;
    }
    CHECK(cuts == 3);
    CHECK(motion.f[0].state == FR_MOVE_BLOCKED && out.quiet);

    /* A new target sets it going again, and with the hand gone it arrives. */
    plant[0].held = false;
    in.target[0] = 200;
    run(700);
    CHECK(fabsf(level_of(0) - 200.0f) <= 6.0f && !motion.f[0].stalled && motion.f[0].state == FR_MOVE_IDLE);

    /* Held again; this time a touch is seen, which stops the trying at once. */
    plant[0].held = true;
    in.target[0] = 800;
    run(300);
    CHECK(motion.f[0].state == FR_MOVE_BLOCKED);
    in.enabled[0] = false;
    run(2);
    CHECK(motion.f[0].state == FR_MOVE_IDLE);
    worst_drive = 0.0f;
    run(3000);
    CHECK(worst_drive == 0.0f); /* not driven while touched, however far off its target */
    plant[0].held = false;
    in.enabled[0] = true;
    run(700);
    CHECK(fabsf(level_of(0) - 800.0f) <= 6.0f);
}

static void test_a_touch_stops_a_move_at_once(void)
{
    setup();
    in.target[0] = 950;
    run(40);
    CHECK(out.drive[0] != 0.0f);
    in.enabled[0] = false;
    step();
    CHECK(out.drive[0] == 0.0f && motion.f[0].state == FR_MOVE_IDLE);
}

static void test_one_at_a_time_on_usb(void)
{
    setup();
    in.movers_max = 1;
    for (int i = 0; i < FR_FADERS; i++) {
        in.target[i] = (uint16_t)(100 + 180 * i);
    }
    most_movers = 0;
    run(4000);
    CHECK(most_movers == 1);
    for (int i = 0; i < FR_FADERS; i++) {
        CHECK(fabsf(level_of(i) - (float)(100 + 180 * i)) <= 6.0f);
    }
    CHECK(out.quiet);

    /* With one fader held, the others still get their turn. */
    setup();
    in.movers_max = 1;
    plant[0].held = true;
    for (int i = 0; i < FR_FADERS; i++) {
        in.target[i] = 850;
    }
    run(6000);
    for (int i = 1; i < FR_FADERS; i++) {
        CHECK(fabsf(level_of(i) - 850.0f) <= 6.0f);
    }

    /* On the barrel supply all five go together. */
    setup();
    for (int i = 0; i < FR_FADERS; i++) {
        in.target[i] = 100;
    }
    most_movers = 0;
    run(700);
    CHECK(most_movers == 5);
    for (int i = 0; i < FR_FADERS; i++) {
        CHECK(fabsf(level_of(i) - 100.0f) <= 6.0f);
    }
}

static void test_no_power_no_drive(void)
{
    setup();
    in.out_max = 0.0f;
    in.target[0] = 900;
    worst_drive = 0.0f;
    run(500);
    CHECK(worst_drive == 0.0f);
    in.out_max = 0.72f;
    in.movers_max = 0;
    run(500);
    CHECK(worst_drive == 0.0f);

    /* Power comes, the move starts; power goes part way, the drive is off in that millisecond. */
    in.movers_max = 1;
    run(40);
    CHECK(out.drive[0] != 0.0f);
    in.out_max = 0.0f;
    step();
    CHECK(out.drive[0] == 0.0f && out.quiet);

    /* The cap falls part way through a move: the rail went from the boost to a 16 V supply. */
    setup();
    in.target[0] = 950;
    run(60);
    CHECK(fabsf(out.drive[0]) > 0.6f);
    in.out_max = 0.5f;
    worst_drive = 0.0f;
    run(500);
    CHECK(worst_drive <= 0.5f + 1e-6f && fabsf(level_of(0) - 950.0f) <= 6.0f);
}

static void test_uncalibrated_faders_do_not_move(void)
{
    setup();
    motion.cal[0].motor_sign = 0;
    in.target[0] = 900;
    worst_drive = 0.0f;
    run(1000);
    CHECK(worst_drive == 0.0f && motion.f[0].level == 0);
}

static void calibrate_and_check(int i, int wired, float start)
{
    setup();
    plant[i].wired = wired;
    plant[i].pos = start;
    motion.cal[i] = (fr_fader_cal_t){0};
    in.enabled[i] = false; /* calibration does not need a program on the fader */
    run(50);
    fr_motion_calibrate(&motion, (uint8_t)i);
    CHECK(motion.f[i].cal_result == FR_CAL_WAITING);
    run(2500);
    CHECK(motion.f[i].cal_result == FR_CAL_DONE);
    CHECK(motion.cal[i].motor_sign == wired);
    CHECK(abs((int)motion.cal[i].raw_lo - ((int)STOP_LO + 12)) <= 4);
    CHECK(abs((int)motion.cal[i].raw_hi - ((int)STOP_HI - 12)) <= 4);
    CHECK(out.quiet && motion.f[i].state == FR_MOVE_IDLE);
    /* And it is in use at once. */
    in.enabled[i] = true;
    in.target[i] = 700;
    run(700);
    CHECK(fabsf(level_of(i) - 700.0f) <= 8.0f);
}

static void test_calibration(void)
{
    calibrate_and_check(0, 1, (STOP_LO + STOP_HI) / 2.0f);
    calibrate_and_check(1, -1, (STOP_LO + STOP_HI) / 2.0f);
    calibrate_and_check(4, 1, STOP_HI); /* already at the stop it looks for first */
    calibrate_and_check(2, -1, STOP_LO);

    /* No motor on the header: nothing moves, and it says so in under a second. */
    setup();
    plant[0].no_motor = true;
    fr_fader_cal_t before = motion.cal[0];
    fr_motion_calibrate(&motion, 0);
    run(900);
    CHECK(motion.f[0].cal_result == FR_CAL_NO_TRAVEL && out.quiet);
    CHECK(memcmp(&before, &motion.cal[0], sizeof before) == 0); /* the old calibration is kept */

    /* A fader that never comes to rest (a hand moving it): given up. */
    setup();
    in.enabled[0] = false;
    fr_motion_calibrate(&motion, 0);
    for (int i = 0; i < 5000; i++) {
        plant[0].pos = (STOP_LO + STOP_HI) / 2.0f + 600.0f * sinf((float)i * 0.02f);
        step();
    }
    CHECK(motion.f[0].cal_result == FR_CAL_TIMEOUT && out.quiet);

    /* Motor power goes away part way through. */
    setup();
    fr_motion_calibrate(&motion, 0);
    run(100);
    CHECK(motion.f[0].cal_result == FR_CAL_RUNNING && out.drive[0] != 0.0f);
    in.out_max = 0.0f;
    step();
    CHECK(motion.f[0].cal_result == FR_CAL_NO_POWER && out.quiet);

    /* On USB a calibration waits its turn like any move, and takes the one place. */
    setup();
    in.movers_max = 1;
    in.target[1] = 900;
    run(20);
    fr_motion_calibrate(&motion, 0);
    most_movers = 0;
    run(3500);
    CHECK(most_movers == 1 && motion.f[0].cal_result == FR_CAL_DONE);
    CHECK(fabsf(level_of(1) - 900.0f) <= 6.0f);

    /* A fader that was cut can still be calibrated. */
    setup();
    plant[0].held = true;
    in.target[0] = 900;
    run(400);
    CHECK(motion.f[0].state == FR_MOVE_BLOCKED);
    plant[0].held = false;
    fr_motion_calibrate(&motion, 0);
    run(2500);
    CHECK(motion.f[0].cal_result == FR_CAL_DONE);
}

/* ---- The click -------------------------------------------------------------------- */

/* Where a level is on a fader's wiper, by the calibration in use (and not flipped). */
static float pos_of(int i, float level)
{
    float lo = (float)motion.cal[i].raw_lo;
    float hi = (float)motion.cal[i].raw_hi;
    return lo + level / 1000.0f * (hi - lo);
}

/* A hand takes hold: the motor cannot move the lever, and as in main.c a
 * fader with a finger on it is no longer the motor's to move. Its finger is
 * read within a few readings. */
static void hand_on(int i)
{
    hand[i] = true;
    plant[i].held = true;
    in.enabled[i] = false;
    run(3 * READ_MS);
}

static void hand_off(int i)
{
    hand[i] = false;
    plant[i].held = false;
    run(3 * READ_MS);
}

/* And takes the lever to a level in so many milliseconds. */
static void hand_to(int i, float level, uint32_t ms)
{
    float from = plant[i].pos;
    float to = pos_of(i, level);
    for (uint32_t k = 1; k <= ms; k++) {
        plant[i].pos = from + (to - from) * (float)k / (float)ms;
        step();
    }
}

/* A fader put somewhere with no hand and no motor, before a test begins. */
static void lever_at(int i, float level)
{
    bool enabled = in.enabled[i];
    in.enabled[i] = false;
    plant[i].pos = pos_of(i, level);
    in.target[i] = (uint16_t)level;
    run(50);
    in.enabled[i] = enabled;
}

static void test_click_at_a_level(void)
{
    setup();
    lever_at(0, 300);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    CHECK(pulse_n == 0); /* nothing for taking hold */

    /* Up through 500: one pulse, as the lever crosses, as long and as hard
     * as the click is set, and against the way the lever is going. */
    hand_to(0, 700, 400);
    CHECK(pulse_n == 1 && pulses[0].fader == 0);
    CHECK(fabsf(pulses[0].level - 500.0f) <= 4.0f);
    CHECK(pulses[0].lasted == 20);
    CHECK(fabsf(fabsf(pulses[0].drive) - 0.5f) < 1e-6f);
    CHECK(pulses[0].going > 0.0f && pulses[0].push < 0.0f);
    CHECK(motion.f[0].state == FR_MOVE_IDLE && out.quiet && !motion.f[0].stalled);
    run(300);
    CHECK(pulse_n == 1); /* and nothing after it, with the lever held where it is */

    /* Back down: one more, the other way. */
    hand_to(0, 300, 400);
    CHECK(pulse_n == 2 && fabsf(pulses[1].level - 500.0f) <= 4.0f);
    CHECK(pulses[1].going < 0.0f && pulses[1].push > 0.0f);

    /* Along the motion instead, longer and harder: the next pulse is that. */
    motion.click.along = true;
    motion.click.ms = 35;
    motion.click.duty = 0.6f;
    hand_to(0, 700, 400);
    CHECK(pulse_n == 3 && pulses[2].going > 0.0f && pulses[2].push > 0.0f);
    CHECK(pulses[2].lasted == 35 && fabsf(fabsf(pulses[2].drive) - 0.6f) < 1e-6f);
    hand_to(0, 300, 400);
    CHECK(pulse_n == 4 && pulses[3].going < 0.0f && pulses[3].push < 0.0f);
    CHECK(motion.f[0].click_given == 4 && motion.f[0].click_passed == 0);

    /* The other four were given nothing, and with the hand gone and the app's
     * level where the lever is, neither is this one. */
    hand_off(0);
    in.target[0] = 300;
    in.enabled[0] = true;
    run(500);
    CHECK(pulse_n == 4);
    for (int i = 1; i < FR_FADERS; i++) {
        CHECK(driven_ms[i] == 0);
    }

    /* Taken off: the lever crosses the level and nothing happens. */
    fr_motion_click_at(&motion, 0, 0, 0);
    uint32_t driven = driven_ms[0];
    hand_on(0);
    hand_to(0, 700, 400);
    CHECK(pulse_n == 4 && driven_ms[0] == driven);
}

/* Against is against whichever way round the motor is wired and the fader is
 * counted: the pulse pushes the lever back the way it came, on the wiper. */
static void test_click_direction_by_wiring(void)
{
    for (int wired = -1; wired <= 1; wired += 2) {
        for (int flipped = 0; flipped <= 1; flipped++) {
            for (int along = 0; along <= 1; along++) {
                setup();
                plant[1].wired = wired;
                motion.cal[1].motor_sign = (int8_t)wired;
                motion.flip[1] = flipped != 0;
                motion.click.along = along != 0;
                lever_at(1, 300);
                fr_motion_click_at(&motion, 1, 500, 0);
                hand_on(1);
                hand_to(1, 700, 300); /* the wiper's reading rises, whatever the level does */
                hand_to(1, 300, 300);
                CHECK(pulse_n == 2);
                for (int k = 0; k < pulse_n; k++) {
                    bool with = (pulses[k].push > 0.0f) == (pulses[k].going > 0.0f);
                    CHECK(with == (along != 0));
                }
            }
        }
    }
}

static void test_a_lever_resting_on_a_point_does_not_chatter(void)
{
    /* Brought to the point and held there: the one pulse for arriving. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    hand_to(0, 500, 200);
    run(5000);
    CHECK(pulse_n <= 1);
    int arrived = pulse_n;

    /* A hand that trembles on it, by less than the hysteresis: nothing more. */
    for (int k = 0; k < 5000; k++) {
        plant[0].pos = pos_of(0, 500.0f + 7.0f * sinf((float)k * 0.044f));
        step();
    }
    CHECK(pulse_n == arrived);
    CHECK(motion.f[0].click_passed == 0); /* and they were not crossings that went without */

    /* Away by more than that, and back: it clicks again. */
    hand_to(0, 470, 150);
    CHECK(pulse_n == arrived);
    hand_to(0, 530, 150);
    CHECK(pulse_n == arrived + 1);

    /* A click put on a fader whose lever already rests on the point, under a
     * hand: none, however long it stays, and none until it has left. */
    setup();
    lever_at(0, 500);
    hand_on(0);
    fr_motion_click_at(&motion, 0, 500, 0);
    run(5000);
    hand_to(0, 506, 100);
    hand_to(0, 494, 100);
    CHECK(pulse_n == 0);
    hand_to(0, 470, 100);
    hand_to(0, 530, 200);
    CHECK(pulse_n == 1);

    /* The motor parks a fader on its point, and then a hand takes it: the
     * same. Getting there under the motor was no crossing. */
    setup();
    lever_at(0, 300);
    fr_motion_click_at(&motion, 0, 500, 0);
    in.target[0] = 500;
    run(600);
    CHECK(fabsf(level_of(0) - 500.0f) <= 6.0f && pulse_n == 0);
    hand_on(0);
    hand_to(0, 507, 100);
    hand_to(0, 493, 100);
    run(2000);
    CHECK(pulse_n == 0);
    hand_to(0, 460, 200);
    CHECK(pulse_n == 0);
    hand_to(0, 540, 300);
    CHECK(pulse_n == 1);

    /* The fader counted from its other end while a hand is on it: where the
     * lever is called changes, the lever has not crossed anything. */
    setup();
    lever_at(0, 450);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    motion.flip[0] = true; /* 450 is 550 now */
    run(500);
    CHECK(pulse_n == 0 && motion.f[0].level >= 545 && motion.f[0].level <= 555);
    hand_to(0, 540, 300); /* by the wiper: 460 as the fader is counted now */
    CHECK(pulse_n == 1);

    /* A reading that is not the lever: one sample far off, as a bad contact
     * gives, which the smoothing turns into a leap and a slide back across
     * the point. No pulse. Nor for a reading that leaps and stays. */
    setup();
    lever_at(0, 480);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    CHECK(motion.f[0].click_away); /* 20 levels under the point: the next crossing would click */
    float held_at = plant[0].pos;
    plant[0].pos = held_at + 1000.0f;
    step();
    plant[0].pos = held_at;
    run(500);
    CHECK(pulse_n == 0 && motion.f[0].level >= 477 && motion.f[0].level <= 483);
    plant[0].pos = pos_of(0, 800);
    run(500);
    CHECK(pulse_n == 0 && motion.f[0].click_passed == 0);
    hand_to(0, 480, 600); /* and the lever itself, afterwards, clicks as it should */
    CHECK(pulse_n == 1);

    /* The same near the middle, where what the lever is called hardly changes. */
    setup();
    lever_at(0, 494);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    hand_to(0, 470, 100);
    hand_to(0, 494, 100); /* out of the notch and back to just under the point */
    CHECK(pulse_n == 0 && motion.f[0].click_away);
    motion.flip[0] = true; /* 494 is 506 */
    run(500);
    CHECK(pulse_n == 0 && motion.f[0].level >= 503 && motion.f[0].level <= 509);
}

static void test_click_evenly_spaced(void)
{
    /* Every 100: at 100 to 900, and not at the stops. */
    setup();
    lever_at(2, 20);
    fr_motion_click_at(&motion, 2, 0, 100);
    hand_on(2);
    hand_to(2, 980, 4800);
    CHECK(pulse_n == 9);
    for (int k = 0; k < pulse_n && k < 9; k++) {
        CHECK(fabsf(pulses[k].level - (float)(100 * (k + 1))) <= 4.0f && pulses[k].lasted == 20);
    }
    hand_to(2, 20, 4800);
    CHECK(pulse_n == 18);
    for (int k = 9; k < pulse_n && k < 18; k++) {
        CHECK(fabsf(pulses[k].level - (float)(100 * (18 - k))) <= 4.0f);
    }
    CHECK(motion.f[2].click_given == 18 && motion.f[2].click_passed == 0);

    /* Swept faster than the pulses may follow one another: fewer of them, the
     * rest passed over, and none made up for afterwards. */
    hand_to(2, 980, 300);
    int fast = pulse_n - 18;
    CHECK(fast >= 2 && fast <= 4);
    CHECK(motion.f[2].click_passed == (uint16_t)(9 - fast));
    run(1000);
    CHECK(pulse_n == 18 + fast);

    /* The finest spacing, 20 levels: 60 to 940, which is 45 of them. */
    setup();
    lever_at(2, 20);
    fr_motion_click_at(&motion, 2, 0, 20);
    hand_on(2);
    hand_to(2, 980, 12000);
    CHECK(pulse_n == 45);
    CHECK(pulse_n > 0 && fabsf(pulses[0].level - 60.0f) <= 4.0f);
    CHECK(pulse_n == 45 && fabsf(pulses[44].level - 940.0f) <= 4.0f);

    /* A spacing that does not go into 1000: 300, 600 and 900. */
    setup();
    lever_at(2, 20);
    fr_motion_click_at(&motion, 2, 0, 300);
    hand_on(2);
    hand_to(2, 980, 3000);
    CHECK(pulse_n == 3 && fabsf(pulses[2].level - 900.0f) <= 4.0f);

    /* Where a click may be put. */
    CHECK(fr_click_at_ok(500, 0) && fr_click_at_ok(50, 0) && fr_click_at_ok(950, 0));
    CHECK(!fr_click_at_ok(49, 0) && !fr_click_at_ok(951, 0) && !fr_click_at_ok(0, 0) && !fr_click_at_ok(1000, 0));
    CHECK(fr_click_at_ok(0, 20) && fr_click_at_ok(0, 500) && !fr_click_at_ok(0, 19) && !fr_click_at_ok(0, 501));
    CHECK(!fr_click_at_ok(500, 100)); /* one or the other */
    fr_motion_click_at(&motion, 2, 1000, 0); /* a place that is refused takes the click off */
    CHECK(motion.click_at[2].level == 0 && motion.click_at[2].step == 0);
    fr_motion_click_at(&motion, 9, 500, 0); /* and a fader there is not, nothing */
}

static void test_no_click_without_a_finger(void)
{
    /* The motor takes the fader through every point: no pulse, and nothing
     * counted as passed over. */
    setup();
    lever_at(0, 60);
    fr_motion_click_at(&motion, 0, 0, 100);
    in.target[0] = 940;
    run(800);
    CHECK(fabsf(level_of(0) - 940.0f) <= 6.0f);
    CHECK(pulse_n == 0 && motion.f[0].click_given == 0 && motion.f[0].click_passed == 0);

    /* Something moves the lever that no reading shows as a finger. */
    in.enabled[0] = false;
    plant[0].held = true;
    hand_to(0, 60, 2000);
    CHECK(pulse_n == 0 && driven_ms[0] > 0);
    uint32_t driven = driven_ms[0];
    hand_to(0, 940, 2000);
    CHECK(driven_ms[0] == driven);
    CHECK(motion.f[0].click_passed == 0); /* crossings with no finger are not clicks that went without */

    /* A hand that lets go, and the lever goes on past a point before the
     * next reading says so: one pulse at most, because every pulse needs a
     * reading of its own, taken since the motors were last still. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    readings_stopped = true;
    for (int k = 0; k < 4000; k++) {
        plant[0].pos = pos_of(0, 500.0f + 40.0f * sinf((float)k * 0.02f));
        step();
    }
    CHECK(pulse_n == 1);
    CHECK(motion.f[0].click_passed >= 20);

    /* The readings come back and show no finger: still nothing. */
    hand[0] = false;
    readings_stopped = false;
    for (int k = 0; k < 2000; k++) {
        plant[0].pos = pos_of(0, 500.0f + 40.0f * sinf((float)k * 0.02f));
        step();
    }
    CHECK(pulse_n == 1);

    /* A reading that turns up while the pulse is on, or in the 5 ms after,
     * was taken before it: it is not believed. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    readings_stopped = true;
    hand_to(0, 600, 100);
    CHECK(pulse_n == 1 && pulses[0].lasted == 20);
    /* 71 ms have gone by since the pulse began: 51 since it ended. */
    hand_to(0, 400, 200);
    CHECK(pulse_n == 1); /* no reading since: no pulse */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    readings_stopped = true;
    bool told = false;
    for (int k = 1; k <= 100; k++) {
        plant[0].pos = pos_of(0, 400.0f + 2.0f * (float)k);
        step();
        if (pulse_n == 1 && !told && now_ms - pulses[0].began == 22) {
            told = true; /* two milliseconds after the pulse ended */
            in.touch_reading[0]++;
        }
    }
    CHECK(pulse_n == 1 && told);
    hand_to(0, 400, 200);
    CHECK(pulse_n == 1);
    in.touch_reading[0]++; /* and one that turns up later is */
    hand_to(0, 600, 200);
    CHECK(pulse_n == 2);

    /* A fader that is not calibrated does not click. */
    setup();
    lever_at(0, 400);
    motion.cal[0].motor_sign = 0;
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    hand_to(0, 600, 300);
    CHECK(pulse_n == 0 && driven_ms[0] == 0);
}

static void test_click_one_at_a_time_on_usb(void)
{
    /* Two levers cross a point in the same millisecond, on USB: one pulse.
     * The other is passed over. */
    setup();
    in.movers_max = 1;
    lever_at(0, 400);
    lever_at(1, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    fr_motion_click_at(&motion, 1, 500, 0);
    hand_on(0);
    hand_on(1);
    most_movers = 0;
    hand_to(0, 480, 100);
    hand_to(1, 480, 100);
    plant[0].pos = pos_of(0, 520); /* both at once, and far enough that the wipers' noise cannot part them */
    plant[1].pos = pos_of(1, 520);
    run(4);
    CHECK(pulse_n == 1 && most_movers == 1 && pulses[0].began == now_ms - 2);
    run(300);
    CHECK(pulse_n == 1 && most_movers == 1);
    CHECK(motion.f[0].click_given + motion.f[1].click_given == 1);
    CHECK(motion.f[0].click_passed + motion.f[1].click_passed == 1);

    /* On the barrel supply both get theirs. */
    setup();
    lever_at(0, 400);
    lever_at(1, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    fr_motion_click_at(&motion, 1, 500, 0);
    hand_on(0);
    hand_on(1);
    hand_to(0, 480, 100);
    hand_to(1, 480, 100);
    plant[0].pos = pos_of(0, 520);
    plant[1].pos = pos_of(1, 520);
    run(300);
    CHECK(pulse_n == 2 && pulses[0].began == pulses[1].began);

    /* A millisecond apart, there too, the second gets none: the first one's
     * pulse is a motor driven, and no finger is known through that. */
    hand_to(0, 400, 300);
    hand_to(1, 400, 300);
    CHECK(pulse_n == 4);
    run(200);
    hand_to(0, 480, 100);
    hand_to(1, 480, 100);
    plant[0].pos = pos_of(0, 520);
    run(3);
    plant[1].pos = pos_of(1, 520);
    run(300);
    CHECK(pulse_n == 5 && pulses[4].fader == 0 && motion.f[1].click_passed == 1);

    /* A move that is asked for in the middle of a pulse waits for its end. */
    setup();
    in.movers_max = 1;
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    most_movers = 0;
    bool asked = false;
    for (int k = 1; k <= 400; k++) {
        plant[0].pos = pos_of(0, 400.0f + (float)k * 0.5f);
        step();
        if (pulse_n == 1 && !asked) {
            asked = true;
            in.target[3] = 900;
            CHECK(motion.f[0].state == FR_MOVE_CLICK);
        }
        if (asked && now_ms - pulses[0].began < 20) {
            CHECK(motion.f[3].state == FR_MOVE_IDLE && out.drive[3] == 0.0f);
        }
    }
    run(600);
    CHECK(asked && most_movers == 1 && pulses[0].lasted == 20);
    CHECK(fabsf(level_of(3) - 900.0f) <= 6.0f);

    /* While another fader is being moved there is no click: no lever is read
     * then, so no finger is known to be on this one. */
    setup();
    in.movers_max = 1;
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    plant[4].held = true; /* something the lever does not feel holds the master: its move runs until it is cut */
    in.target[4] = 900;
    step();
    step();
    CHECK(out.drive[4] != 0.0f);
    hand_to(0, 600, 100);
    CHECK(pulse_n == 0 && out.drive[4] != 0.0f && most_movers == 1);
}

static void test_click_power_and_the_cap(void)
{
    /* No motor power: no pulse. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    in.out_max = 0.0f;
    hand_to(0, 600, 200);
    CHECK(pulse_n == 0 && motion.f[0].click_passed == 1);
    in.out_max = 0.72f;
    in.movers_max = 0;
    hand_to(0, 400, 200);
    CHECK(pulse_n == 0);

    /* Power goes in the middle of one: the drive is off in that millisecond. */
    in.movers_max = 1;
    bool cut = false;
    for (int k = 1; k <= 200 && !cut; k++) {
        plant[0].pos = pos_of(0, 400.0f + (float)k);
        step();
        if (pulse_n == 1 && now_ms - pulses[0].began == 7) {
            CHECK(out.drive[0] != 0.0f);
            in.out_max = 0.0f;
            step();
            CHECK(out.drive[0] == 0.0f && out.quiet && motion.f[0].state == FR_MOVE_IDLE);
            cut = true;
        }
    }
    CHECK(cut && pulses[0].lasted == 8);

    /* Asked for all of the rail: it gets the cap, and less when the cap falls. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    motion.click.duty = 1.0f;
    motion.click.ms = 40;
    hand_on(0);
    worst_drive = 0.0f;
    bool fell = false;
    for (int k = 1; k <= 300; k++) {
        plant[0].pos = pos_of(0, 400.0f + (float)k * 0.667f);
        step();
        if (pulse_n == 1 && !fell && now_ms - pulses[0].began == 10) {
            CHECK(fabsf(fabsf(out.drive[0]) - 0.72f) < 1e-6f);
            in.out_max = 0.5f;
            fell = true;
        } else if (fell && motion.f[0].state == FR_MOVE_CLICK) {
            CHECK(fabsf(fabsf(out.drive[0]) - 0.5f) < 1e-6f);
        }
    }
    CHECK(fell && pulse_n == 1 && pulses[0].lasted == 40 && worst_drive <= 0.72f + 1e-6f);
}

static void test_click_and_the_stall_cut(void)
{
    /* The stall cut set shorter than the pulse, and the lever stopped dead
     * just past the point: the pulse ends when the cut would. No fault. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    motion.click.ms = 45;
    motion.cfg.stall_ms = 20;
    hand_on(0);
    hand_to(0, 502, 150);
    run(200);
    CHECK(pulse_n == 1 && pulses[0].lasted >= 20 && pulses[0].lasted <= 24);
    CHECK(!motion.f[0].stalled && motion.f[0].state == FR_MOVE_IDLE && motion.f[0].cut_count == 0);

    /* The lever going on moving: the pulse runs its time. */
    hand_to(0, 560, 200);
    hand_to(0, 400, 480);
    CHECK(pulse_n == 2 && pulses[1].lasted == 45);

    /* A pulse too light to count as pushing is not cut either. */
    motion.click.duty = 0.2f;
    hand_to(0, 502, 150);
    run(200);
    CHECK(pulse_n == 3 && pulses[2].lasted == 45);
}

/* The bound: 50 ms at most, then off for four times as long and for 50 ms at
 * least, whatever the click is set to and however the lever is moved. Every
 * millisecond of every test in this file is held to it (hold_click); this one
 * goes looking for the worst. */
static void test_click_bound(void)
{
    static const fr_click_cfg_t silly[] = {
        {.ms = 5000, .duty = 5.0f, .along = false, .gap_ms = 0, .hyst = 0},
        {.ms = 50, .duty = 1.0f, .along = true, .gap_ms = 0, .hyst = 0},
        {.ms = 1, .duty = 1.0f, .along = false, .gap_ms = 1, .hyst = 1},
        {.ms = 12, .duty = 0.7f, .along = true, .gap_ms = 50, .hyst = 2},
        {.ms = 0, .duty = -1.0f, .along = false, .gap_ms = 50, .hyst = 2},
    };
    for (size_t n = 0; n < sizeof silly / sizeof silly[0]; n++) {
        for (int step_levels = 0; step_levels <= 20; step_levels += 20) {
            setup();
            in.movers_max = 1;
            lever_at(0, 500);
            fr_motion_click_at(&motion, 0, step_levels ? 0 : 500, (uint16_t)step_levels);
            motion.click = silly[n]; /* written as they are, past the clamp */
            hand_on(0);
            /* Shaken across the points as fast as a hand could, and then some: 12 times a second, 6 cm each way. */
            uint32_t began = now_ms;
            for (int k = 0; k < 10000; k++) {
                plant[0].pos = pos_of(0, 500.0f + 300.0f * sinf((float)k * 0.0754f));
                step();
            }
            uint32_t ran = now_ms - began;
            CHECK(driven_ms[0] <= ran / 5u + FR_CLICK_MS_MAX);
            for (int k = 0; k < pulse_n; k++) {
                CHECK(pulses[k].lasted <= FR_CLICK_MS_MAX);
            }
            if (silly[n].duty > 0.0f) {
                CHECK(pulse_n >= 20); /* and it was clicking: the bound is not held by doing nothing */
            } else {
                CHECK(driven_ms[0] == 0); /* no drive asked for: none given */
            }
            CHECK(worst_drive <= 0.72f + 1e-6f && !motion.f[0].stalled);
        }
    }

    /* The numbers as the console may set them. */
    fr_click_cfg_t c = {.ms = 5000, .duty = 5.0f, .along = true, .gap_ms = 0, .hyst = 0};
    fr_click_clamp(&c);
    CHECK(c.ms == FR_CLICK_MS_MAX && c.duty == 1.0f && c.along && c.gap_ms == FR_CLICK_GAP_MIN && c.hyst == 2);
    c = (fr_click_cfg_t){.ms = 0, .duty = 0.0f, .along = false, .gap_ms = 60000, .hyst = 600};
    fr_click_clamp(&c);
    CHECK(c.ms == 1 && fabsf(c.duty - 0.05f) < 1e-6f && c.gap_ms == 2000 && c.hyst == FR_CLICK_END);
    c = fr_click_defaults;
    fr_click_clamp(&c);
    CHECK(c.ms == 20 && c.duty == 0.5f && !c.along && c.gap_ms == 80 && c.hyst == 10); /* as built, in range */
    CHECK(FR_CLICK_REST_TIMES * c.ms <= c.gap_ms);
}

/* A hand that gives: the pulse moves the lever under it, and the hand brings
 * it back in a few tens of milliseconds. A guess at a finger, to see that the
 * lever being thrown about by its own pulses makes nothing worse than the
 * bound allows. What a real finger does is for the bench. */
static float loose_to; /* where the hand is, counts */

static void loose_step(void)
{
    step(); /* the motor moves the lever: the hand does not hold it still */
    plant[0].pos += (loose_to - plant[0].pos) * 0.05f;
}

static void loose_hand_to(float level, uint32_t ms)
{
    float from = loose_to;
    float to = pos_of(0, level);
    for (uint32_t k = 1; k <= ms; k++) {
        loose_to = from + (to - from) * (float)k / (float)ms;
        loose_step();
    }
}

static void test_click_under_a_hand_that_gives(void)
{
    /* Against the motion, the pulse throws the lever back over the point it
     * has just crossed, by more than the hysteresis, and the hand pushes it
     * through again while the motor rests: one pulse for the one crossing.
     * Being thrown off a point is not leaving it. */
    for (int hyst = 2; hyst <= 40; hyst += 19) {
        setup();
        lever_at(0, 400);
        fr_motion_click_at(&motion, 0, 500, 0);
        motion.click.hyst = (uint16_t)hyst;
        hand_on(0);
        plant[0].held = false;
        loose_to = plant[0].pos;
        loose_hand_to(600, 1000);
        CHECK(pulse_n == 1);
        CHECK(fabsf(level_of(0) - 600.0f) <= 12.0f); /* the hand got it there */
        loose_hand_to(400, 1000);
        CHECK(pulse_n == 2);
    }

    /* The hand brings the lever onto a point and stops there, as hard a
     * pulse as there is throwing it off each time: the one for arriving, and
     * no more however long it rests, whichever way the pulse pushes. */
    for (int along = 0; along <= 1; along++) {
        setup();
        lever_at(0, 400);
        fr_motion_click_at(&motion, 0, 500, 0);
        motion.click.along = along != 0;
        motion.click.duty = 1.0f;
        motion.click.ms = 50;
        motion.click.hyst = 2;
        hand_on(0);
        plant[0].held = false;
        loose_to = plant[0].pos;
        loose_hand_to(500, 300);
        for (int k = 0; k < 10000; k++) {
            loose_step();
        }
        CHECK(pulse_n <= 1 && out.quiet && fabsf(level_of(0) - 500.0f) <= 3.0f);
    }

    /* Along the motion, on points 2 mm apart: each pulse pushes the lever on
     * towards the next point. That starts nothing: when the hand stops, so
     * do the pulses. */
    setup();
    lever_at(0, 300);
    fr_motion_click_at(&motion, 0, 0, 20);
    motion.click.along = true;
    hand_on(0);
    plant[0].held = false;
    loose_to = plant[0].pos;
    loose_hand_to(700, 3000);
    CHECK(pulse_n >= 10);
    for (int k = 0; k < 300; k++) {
        loose_step();
    }
    int stopped = pulse_n;
    for (int k = 0; k < 3000; k++) {
        loose_step();
    }
    CHECK(pulse_n == stopped && out.quiet);
    CHECK(driven_ms[0] <= 6300u / 5u + FR_CLICK_MS_MAX);
}

static void test_click_beside_moves_and_calibration(void)
{
    /* After a hand has clicked a fader about, the motor takes it where the
     * app wants it as before. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 0, 100);
    hand_on(0);
    hand_to(0, 760, 1000);
    CHECK(pulse_n == 3);
    hand_off(0);
    in.target[0] = 200;
    in.enabled[0] = true;
    run(700);
    CHECK(fabsf(level_of(0) - 200.0f) <= 6.0f && pulse_n == 3 && motion.f[0].state == FR_MOVE_IDLE);

    /* A fader whose move was cut, then taken in hand: it clicks. */
    plant[0].held = true;
    in.target[0] = 900;
    run(400);
    CHECK(motion.f[0].state == FR_MOVE_BLOCKED);
    hand_on(0);
    CHECK(motion.f[0].state == FR_MOVE_IDLE);
    hand_to(0, 350, 600);
    CHECK(pulse_n == 4);

    /* The click moved to another place, with the lever between the old place
     * and the new: no pulse for that, and the count starts again. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    hand_to(0, 600, 300);
    CHECK(pulse_n == 1 && motion.f[0].click_given == 1);
    fr_motion_click_at(&motion, 0, 700, 0);
    run(300);
    CHECK(pulse_n == 1 && motion.f[0].click_given == 0);
    fr_motion_click_at(&motion, 0, 0, 100);
    run(300);
    CHECK(pulse_n == 1);
    hand_to(0, 760, 300);
    CHECK(pulse_n == 2 && fabsf(pulses[1].level - 700.0f) <= 4.0f);

    /* A calibration asked for in the middle of a pulse: the pulse ends, and
     * the calibration runs when the hand is gone. */
    setup();
    lever_at(0, 400);
    fr_motion_click_at(&motion, 0, 500, 0);
    hand_on(0);
    bool asked = false;
    for (int k = 1; k <= 300 && !asked; k++) {
        plant[0].pos = pos_of(0, 400.0f + (float)k);
        step();
        if (pulse_n == 1 && now_ms - pulses[0].began == 5) {
            fr_motion_calibrate(&motion, 0);
            CHECK(motion.f[0].cal_result == FR_CAL_WAITING);
            step();
            CHECK(motion.f[0].state != FR_MOVE_CLICK);
            asked = true;
        }
    }
    CHECK(asked && pulses[0].lasted == 6);
    hand[0] = false;
    plant[0].held = false;
    run(2500);
    CHECK(motion.f[0].cal_result == FR_CAL_DONE && pulse_n == 1);
}

static void test_compare(void)
{
    uint16_t a, b;
    fr_motion_compare(0.0f, 2000, &a, &b);
    CHECK(a == 0 && b == 0); /* off: both low, the driver sleeps */
    fr_motion_compare(0.72f, 2000, &a, &b);
    CHECK(a == 2000 && b == 560); /* forward: IN1 held, IN2 high for the other 28 % */
    fr_motion_compare(-0.72f, 2000, &a, &b);
    CHECK(a == 560 && b == 2000);
    fr_motion_compare(1.0f, 2000, &a, &b);
    CHECK(a == 2000 && b == 0);
    fr_motion_compare(5.0f, 2000, &a, &b);
    CHECK(a == 2000 && b == 0); /* never more than all of it */
    fr_motion_compare(-0.25f, 2000, &a, &b);
    CHECK(a == 1500 && b == 2000);
}

static void test_levels(void)
{
    const fr_fader_cal_t cal = {.raw_lo = 100, .raw_hi = 2100, .motor_sign = 1};
    const fr_fader_cal_t none = {.raw_lo = 100, .raw_hi = 2100, .motor_sign = 0};
    CHECK(fr_motion_level(&cal, false, 100) == 0 && fr_motion_level(&cal, false, 2100) == 1000);
    CHECK(fr_motion_level(&cal, false, 1100) == 500 && fr_motion_level(&cal, false, 0) == 0);
    CHECK(fr_motion_level(&cal, false, 4095) == 1000);
    CHECK(fr_motion_level(&cal, true, 100) == 1000 && fr_motion_level(&cal, true, 2100) == 0);
    CHECK(fr_motion_level(&none, false, 1100) == 0);
}

int main(void)
{
    test_a_move_arrives_and_goes_quiet();
    test_noise_does_not_start_a_move();
    test_either_motor_wiring_and_a_flipped_fader();
    test_a_held_fader_is_cut();
    test_a_touch_stops_a_move_at_once();
    test_one_at_a_time_on_usb();
    test_no_power_no_drive();
    test_uncalibrated_faders_do_not_move();
    test_calibration();
    test_click_at_a_level();
    test_click_direction_by_wiring();
    test_a_lever_resting_on_a_point_does_not_chatter();
    test_click_evenly_spaced();
    test_no_click_without_a_finger();
    test_click_one_at_a_time_on_usb();
    test_click_power_and_the_cap();
    test_click_and_the_stall_cut();
    test_click_bound();
    test_click_under_a_hand_that_gives();
    test_click_beside_moves_and_calibration();
    test_compare();
    test_levels();
    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
