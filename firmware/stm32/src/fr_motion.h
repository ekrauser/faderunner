/* Moving the five faders: which may move, toward where, how hard, and when to
 * give up. Plain C with no hardware in it, so the PC tests run it against a
 * pretend fader. The board calls fr_motion_step once a millisecond, from its
 * control interrupt, with the five wiper readings, and drives the motors as
 * the answer says.
 *
 * It keeps these rows of docs/pcb.md, "Firmware rules the hardware relies on":
 * the drive never exceeds the cap it is given for the rail in use, no more
 * faders are driven at once than it is told may be, a motor that is driven
 * and not moving is cut, and a fader's motor and pot directions are found by
 * calibration and not assumed.
 *
 * A fader with a finger on it is not driven. The one exception is the click
 * (below), which the console turns on: a short pulse as the lever crosses a
 * point, held to bounds that are in force whatever it is set to.
 *
 * Every number in fr_motion_defaults is a starting point until a fader has
 * been tuned on the board (docs/bench.md). */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "fr_control.h"

#define FR_FADERS 5

/* What calibration finds for one fader. */
typedef struct {
    uint16_t raw_lo;   /* the lower of the two end-stop readings, in converter counts */
    uint16_t raw_hi;   /* the higher */
    int8_t motor_sign; /* +1: driving forward raises the reading; -1: lowers it; 0: not calibrated */
} fr_fader_cal_t;

typedef struct {
    fr_pid_cfg_t pid;      /* in levels and duty; out_max is replaced every step by the cap for the rail */
    float filter_alpha;    /* smoothing of the wiper reading: 1 is none */
    uint16_t start_band;   /* levels: a fader at rest starts moving when it is this far off its target */
    uint16_t settle_ms;    /* inside the deadband this long: arrived */
    float stall_duty;      /* driven at least this hard ... */
    uint16_t stall_counts; /* ... and moved less than this many counts ... */
    uint16_t stall_ms;     /* ... for this long: stalled, and cut */
    uint16_t move_max_ms;  /* a move that takes longer than this is given up */
    uint16_t blocked_ms;   /* a fader that was cut stays off this long before it tries again */
    uint8_t tries;         /* moves cut in a row before it waits for a new target or a touch */
    float cal_duty;        /* drive while calibration looks for a stop */
    uint16_t cal_still_ms; /* the reading unchanged this long: at the stop */
    uint16_t cal_max_ms;   /* longest that either search may take */
    uint16_t cal_min_span; /* counts between the two stops; less is a failed calibration */
    uint16_t cal_margin;   /* counts taken off each end, so that 0 and 1000 can be reached */
} fr_motion_cfg_t;

extern const fr_motion_cfg_t fr_motion_defaults;

/* ---- The click ---------------------------------------------------------------------
 *
 * An experiment, to feel whether a detent under the hand is worth building: a
 * fader's motor is pulsed for some milliseconds at the moment its lever, with
 * a finger on it, crosses a set level. It is not a spring: between pulses the
 * motor is off, as under any touch.
 *
 * A pulse is given only when all of these hold:
 *   - the lever's latest touch reading showed a finger, and that reading was
 *     taken since any motor was last driven. Touch is not read while a motor
 *     is driven (fr_touch_gate.h), so every pulse needs a new reading after
 *     the one before it, and a lever that was let go gets one more at most;
 *   - the fader is calibrated, there is motor power, and no more motors are
 *     driven than may be: on USB a click never overlaps another fader's drive;
 *   - the point is not the one last crossed, or the lever has been `hyst`
 *     levels away from it since, with the motor rested: a lever resting on a
 *     point does not chatter, and one that its own pulse threw off the point
 *     does not click for coming back;
 *   - that motor has been off for `gap_ms`, never less than FR_CLICK_GAP_MIN,
 *     and for FR_CLICK_REST_TIMES times as long as its last pulse lasted.
 * A crossing that finds one of them unmet gets no pulse then or later.
 *
 * The bound, in force whatever the numbers are set to: a pulse lasts
 * FR_CLICK_MS_MAX at most, and that motor is then off for at least four times
 * as long as it was on, and for FR_CLICK_GAP_MIN. So clicks drive a motor a
 * fifth of the time at most, however the lever is moved, and never for more
 * than a third of the 150 ms that the stall cut waits as built. The cap for
 * the rail and the stall cut apply to a pulse as to a move. */

#define FR_CLICK_MS_MAX 50    /* the longest a pulse may last */
#define FR_CLICK_GAP_MIN 50   /* ms: the least a motor is off after a pulse */
#define FR_CLICK_REST_TIMES 4 /* and at least this many times as long as the pulse lasted */
#define FR_CLICK_END 50       /* levels: no click point is nearer to a stop than this */
#define FR_CLICK_STEP_MIN 20  /* levels: evenly spaced points are at least this far apart */

typedef struct {
    uint16_t ms;     /* how long a pulse lasts, 1 to FR_CLICK_MS_MAX */
    float duty;      /* its drive, 0.05 to 1; the cap for the rail applies */
    bool along;      /* the pulse pushes the way the lever is going; false: against it */
    uint16_t gap_ms; /* the least time between one pulse's end and the next one's start */
    uint16_t hyst;   /* levels the lever has to leave a point by before that point clicks again */
} fr_click_cfg_t;

/* Where one fader clicks. Both 0: nowhere. */
typedef struct {
    uint16_t level; /* as the lever crosses this level */
    uint16_t step;  /* or every this many levels, FR_CLICK_END from each stop at the nearest */
} fr_click_at_t;

extern const fr_click_cfg_t fr_click_defaults;

/* Brings every number of a pulse into its range. */
void fr_click_clamp(fr_click_cfg_t *cfg);

/* True if a click may be put there: one level, FR_CLICK_END to 1000 less
 * that, or a step, FR_CLICK_STEP_MIN to 500. */
bool fr_click_at_ok(uint16_t level, uint16_t step);

typedef enum {
    FR_MOVE_IDLE,     /* not driven */
    FR_MOVE_MOVING,   /* driven toward its target */
    FR_MOVE_BLOCKED,  /* cut: stalled or too slow. Not driven */
    FR_MOVE_CAL_UP,   /* calibration: driven forward to a stop */
    FR_MOVE_CAL_DOWN, /* calibration: driven back to the other */
    FR_MOVE_CLICK,    /* a click's pulse, under a finger */
} fr_move_state_t;

typedef enum {
    FR_CAL_NONE,
    FR_CAL_WAITING,    /* asked for; starts when a fader may move */
    FR_CAL_RUNNING,
    FR_CAL_DONE,       /* found; cal_found holds it and it is already in use */
    FR_CAL_NO_TRAVEL,  /* the reading hardly changed: no motor, no fader, or a jammed one */
    FR_CAL_TIMEOUT,    /* never came to rest */
    FR_CAL_NO_POWER,   /* motor power went away part way through */
} fr_cal_result_t;

typedef struct {
    fr_move_state_t state;
    fr_pid_t pid;
    fr_ema_t filter;
    uint16_t raw;       /* the smoothed reading, counts */
    uint16_t level;     /* 0 to 1000; 0 until calibrated */
    float drive;        /* what the motor is given: + is forward, 0 is off */
    bool stalled;       /* the last move was cut. Cleared by the next move that arrives */
    uint8_t cut_count;  /* moves cut in a row */
    uint16_t cut_target;
    uint32_t since_ms;  /* when the state began */
    uint32_t inside_ms; /* moving: since when inside the deadband */
    bool inside;
    uint16_t mark_raw;  /* stall and stillness: the reading and the time it last moved */
    uint32_t mark_ms;
    uint16_t cal_first; /* calibration: the reading at the first stop */
    uint8_t cal_result; /* fr_cal_result_t */
    fr_fader_cal_t cal_found;

    /* The click. */
    bool click_watched;    /* click_cell is this click's: false until the first look after it was set */
    uint16_t click_cell;   /* how many click points were at or below the lever at the last look */
    uint16_t click_was;    /* the lever's level then */
    bool click_flip;       /* and which end the fader was counted from */
    uint8_t click_settle;  /* ms still to wait after the level leapt as no lever moves */
    uint16_t click_point;  /* the level of the point last crossed, or the nearest one at the first look */
    bool click_away;       /* the lever has been hyst levels from that point since, with the motor rested */
    uint8_t touch_reading; /* the last touch reading looked at (fr_motion_in_t) */
    bool click_armed;      /* that reading showed a finger, and no motor has been driven since it was taken */
    float click_drive;     /* the pulse under way: what the motor is given */
    uint16_t click_ms;     /* and how long it lasts */
    uint16_t click_rest;   /* ms: FR_CLICK_REST_TIMES times how long the last pulse lasted */
    bool driven_seen;      /* driven_ms means something */
    uint32_t driven_ms;    /* the last millisecond the motor was given any drive, by anything */
    uint16_t click_given;  /* pulses given since the click was set */
    uint16_t click_passed; /* crossings under a finger that got none */
} fr_fader_t;

typedef struct {
    fr_motion_cfg_t cfg;
    fr_fader_cal_t cal[FR_FADERS];
    bool flip[FR_FADERS]; /* level 1000 is at the low-reading stop, not the high one */
    fr_fader_t f[FR_FADERS];
    uint8_t next;         /* where the search for the next fader to start begins: none is starved */
    fr_click_cfg_t click;             /* the click's pulse, the same for every fader */
    fr_click_at_t click_at[FR_FADERS]; /* where each clicks; set with fr_motion_click_at */
    bool busy_seen;       /* busy_ms means something */
    uint32_t busy_ms;     /* the last millisecond any motor was given any drive */
} fr_motion_t;

typedef struct {
    bool enabled[FR_FADERS];    /* the motor may drive this fader: linked, assigned, not touched */
    uint16_t target[FR_FADERS]; /* level, 0 to 1000 */
    float out_max;              /* duty cap for the rail in use; 0 with no motor power */
    uint8_t movers_max;         /* how many faders may be driven at once */
    /* For the click only. Left at 0, no click is ever given. */
    bool finger[FR_FADERS];          /* the lever's latest touch reading itself showed a finger */
    uint8_t touch_reading[FR_FADERS]; /* changes with every touch reading of that lever */
} fr_motion_in_t;

typedef struct {
    float drive[FR_FADERS]; /* + forward, - reverse, 0 off; never beyond out_max */
    bool quiet;             /* nothing is driven: the touch pins may be read */
} fr_motion_out_t;

void fr_motion_init(fr_motion_t *m, const fr_motion_cfg_t *cfg, const fr_fader_cal_t cal[FR_FADERS],
                    const bool flip[FR_FADERS]);

/* One millisecond. */
void fr_motion_step(fr_motion_t *m, const uint16_t raw[FR_FADERS], const fr_motion_in_t *in, uint32_t now_ms,
                    fr_motion_out_t *out);

/* Asks for a fader to be calibrated. It starts when a fader may move, and
 * f[channel].cal_result says how it went. */
void fr_motion_calibrate(fr_motion_t *m, uint8_t channel);

/* Puts a click on a fader: at one level (step 0), or every step levels
 * (level 0). Both 0, or a place fr_click_at_ok refuses, takes it off. The
 * count of pulses starts again. The pulse itself is m->click, which the
 * caller may write whole; fr_motion_init sets it to fr_click_defaults. */
void fr_motion_click_at(fr_motion_t *m, uint8_t channel, uint16_t level, uint16_t step);

/* A reading as a level, by a calibration. 0 if there is none. */
uint16_t fr_motion_level(const fr_fader_cal_t *cal, bool flip, uint16_t raw);

/* What the two inputs of a DRV8870 are given for a drive, as timer compare
 * values against a period of top counts. One input is held high and the
 * other is high for the rest of the period: while both are high the driver
 * brakes, so the motor sees the drive as an average voltage. Off is both low,
 * which lets the driver sleep. */
void fr_motion_compare(float drive, uint16_t top, uint16_t *in1, uint16_t *in2);
