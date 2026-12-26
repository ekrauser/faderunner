/* The arithmetic of moving a fader and sensing a finger. Plain C, no hardware.
 * Every number here is a starting point; docs/bench.md tunes them on the board. */
#pragma once

#include <stdbool.h>
#include <stdint.h>

/* ---- Position loop ---------------------------------------------------------------- */

typedef struct {
    float kp;        /* duty per level unit of error */
    float ki;        /* duty per level unit per second */
    float kd;        /* duty per level unit per second of change */
    float out_max;   /* duty cap, 0 to 1: sets the effective motor voltage */
    float out_min;   /* smallest duty that still moves the fader; beats friction */
    float deadband;  /* level units: inside this the motor is off and silent */
    float integ_max; /* cap on the integral term, as duty */
    float slew;      /* largest change in duty per step; 0 for no limit */
} fr_pid_cfg_t;

typedef struct {
    float integ;
    float prev_err;
    float out;
    bool primed;
} fr_pid_t;

void fr_pid_reset(fr_pid_t *s);

/* One control step. Target and position are levels, 0 to 1000. Returns the duty,
 * -out_max to +out_max; exactly 0 inside the deadband. */
float fr_pid_step(fr_pid_t *s, const fr_pid_cfg_t *c, float target, float position, float dt);

/* ---- Reading the fader ------------------------------------------------------------ */

typedef struct {
    uint16_t raw_min; /* reading at the bottom stop */
    uint16_t raw_max; /* reading at the top stop */
} fr_cal_t;

/* Raw analog reading to a level, 0 to 1000, clamped at the stops. */
uint16_t fr_cal_level(const fr_cal_t *c, uint16_t raw);

typedef struct {
    float value;
    bool primed;
} fr_ema_t;

/* Smoothing: alpha 1 follows the input exactly, smaller is smoother. */
float fr_ema(fr_ema_t *f, float sample, float alpha);

/* ---- Touch ------------------------------------------------------------------------ */

typedef struct {
    float on_ratio;        /* touched when the count falls below baseline times this */
    float off_ratio;       /* released when it is back above baseline times this */
    float baseline_alpha;  /* how fast the untouched baseline follows drift */
    uint16_t release_hold; /* steps the count must stay back up before release */
} fr_touch_cfg_t;

typedef struct {
    float baseline;
    uint16_t clear_count;
    bool touched;
    bool primed;
} fr_touch_t;

/* One touch sample: the count from the STM32's touch controller for one lever.
 * The count falls when a finger is on the lever, because a larger capacitance
 * fills the sampling capacitor in fewer cycles. A count of 0 means no reading
 * (the count ran to its limit) and changes nothing. */
bool fr_touch_step(fr_touch_t *t, const fr_touch_cfg_t *c, uint32_t raw);
