#include "fr_motion.h"

#include <math.h>
#include <string.h>

#include "fr_touch_gate.h" /* how long after a drive no touch reading is taken */

#define STEP_S 0.001f /* fr_motion_step is called once a millisecond */
#define CAL_STILL_COUNTS 4 /* calibration: a reading that moves less than this is standing still */

/* The loop's numbers are the ones that moved the first fader well on
 * 2026-12-21 (docs/firmware.md, "On the board"): full travel in 0.16 s, no
 * hunting. The numbers the firmware was first written with did neither:
 * at a least drive of 0.12 the fader stopped short and was cut, at 0.25 it
 * hunted, and at full drive it crossed its travel in 0.08 s and hit the
 * stop. The rest are still starting points. */
const fr_motion_cfg_t fr_motion_defaults = {
    .pid = {
        .kp = 0.004f,
        .ki = 0.004f,
        .kd = 0.0001f,   /* what slows it as it arrives */
        .out_max = 0.5f, /* the rail's cap is the limit if this is set higher */
        .out_min = 0.18f,
        .deadband = 6.0f,
        .integ_max = 0.2f,
        .slew = 0.05f,
    },
    .filter_alpha = 0.4f,
    .start_band = 10,
    .settle_ms = 50,
    .stall_duty = 0.25f,
    .stall_counts = 12,
    .stall_ms = 150,
    .move_max_ms = 2000,
    .blocked_ms = 1000,
    .tries = 3,
    .cal_duty = 0.35f,
    .cal_still_ms = 200,
    .cal_max_ms = 4000,
    .cal_min_span = 1200,
    .cal_margin = 12,
};

/* The click's pulse as built: untried on a fader (docs/firmware.md, "Trying
 * a click"). 20 ms moves a free fader 20 to 35 levels at the 0.30 A limit. */
const fr_click_cfg_t fr_click_defaults = {
    .ms = 20,
    .duty = 0.5f,
    .along = false,
    .gap_ms = 80,
    .hyst = 10,
};

#define CLICK_LEAP 50   /* levels in a millisecond, 5 m/s: more is not a lever moving */
#define CLICK_SETTLE 30 /* ms after such a leap before the level is taken for the lever's again */

static uint16_t distance(uint16_t a, uint16_t b)
{
    return a > b ? (uint16_t)(a - b) : (uint16_t)(b - a);
}

/* By a move or a calibration. */
static bool driven(const fr_fader_t *f)
{
    return f->state == FR_MOVE_MOVING || f->state == FR_MOVE_CAL_UP || f->state == FR_MOVE_CAL_DOWN;
}

/* By anything: a click's pulse takes a place among the faders that may be
 * driven at once, as a move does. */
static bool takes_a_place(const fr_fader_t *f)
{
    return driven(f) || f->state == FR_MOVE_CLICK;
}

static void enter(fr_fader_t *f, fr_move_state_t state, uint32_t now_ms)
{
    f->state = state;
    f->since_ms = now_ms;
    f->mark_raw = f->raw;
    f->mark_ms = now_ms;
    f->inside = false;
    f->drive = 0.0f;
}

uint16_t fr_motion_level(const fr_fader_cal_t *cal, bool flip, uint16_t raw)
{
    if (cal->motor_sign == 0) {
        return 0;
    }
    const fr_cal_t ends = {cal->raw_lo, cal->raw_hi};
    uint16_t level = fr_cal_level(&ends, raw);
    return flip ? (uint16_t)(1000u - level) : level;
}

void fr_motion_compare(float drive, uint16_t top, uint16_t *in1, uint16_t *in2)
{
    float size = fabsf(drive);
    if (size <= 0.0f) {
        *in1 = 0;
        *in2 = 0;
        return;
    }
    if (size > 1.0f) {
        size = 1.0f;
    }
    /* The pulsed input is high, and the driver braking, for the rest of the period. */
    uint16_t rest = (uint16_t)((1.0f - size) * (float)top + 0.5f);
    if (drive > 0.0f) {
        *in1 = top;
        *in2 = rest;
    } else {
        *in1 = rest;
        *in2 = top;
    }
}

void fr_motion_init(fr_motion_t *m, const fr_motion_cfg_t *cfg, const fr_fader_cal_t cal[FR_FADERS],
                    const bool flip[FR_FADERS])
{
    memset(m, 0, sizeof *m); /* no fader clicks */
    m->cfg = *cfg;
    m->click = fr_click_defaults;
    for (int i = 0; i < FR_FADERS; i++) {
        m->cal[i] = cal[i];
        m->flip[i] = flip[i];
        fr_pid_reset(&m->f[i].pid);
    }
}

void fr_motion_calibrate(fr_motion_t *m, uint8_t channel)
{
    /* A click's pulse is not in the way: it ends in the next millisecond. */
    if (channel < FR_FADERS && !driven(&m->f[channel])) {
        m->f[channel].cal_result = FR_CAL_WAITING;
    }
}

/* ---- The click -------------------------------------------------------------------- */

void fr_click_clamp(fr_click_cfg_t *cfg)
{
    cfg->ms = cfg->ms < 1 ? 1 : (cfg->ms > FR_CLICK_MS_MAX ? FR_CLICK_MS_MAX : cfg->ms);
    /* Written so that something that is not a number becomes the least. */
    cfg->duty = !(cfg->duty >= 0.05f) ? 0.05f : (cfg->duty > 1.0f ? 1.0f : cfg->duty);
    cfg->gap_ms = cfg->gap_ms < FR_CLICK_GAP_MIN ? FR_CLICK_GAP_MIN : (cfg->gap_ms > 2000 ? 2000 : cfg->gap_ms);
    cfg->hyst = cfg->hyst < 2 ? 2 : (cfg->hyst > FR_CLICK_END ? FR_CLICK_END : cfg->hyst);
}

bool fr_click_at_ok(uint16_t level, uint16_t step)
{
    if (step == 0) {
        return level >= FR_CLICK_END && level <= 1000 - FR_CLICK_END;
    }
    return level == 0 && step >= FR_CLICK_STEP_MIN && step <= 500;
}

void fr_motion_click_at(fr_motion_t *m, uint8_t channel, uint16_t level, uint16_t step)
{
    if (channel >= FR_FADERS) {
        return;
    }
    bool ok = fr_click_at_ok(level, step);
    fr_fader_t *f = &m->f[channel];
    m->click_at[channel] = (fr_click_at_t){.level = ok ? level : 0, .step = ok ? step : 0};
    f->click_watched = false; /* where the lever is now is where it starts from */
    f->click_given = 0;
    f->click_passed = 0;
}

/* The evenly spaced points are the multiples of the step from FR_CLICK_END to
 * 1000 less that: these are the first and the last of them, as multiples. */
static uint16_t click_first(uint16_t step)
{
    return (uint16_t)((FR_CLICK_END + step - 1u) / step);
}

static uint16_t click_last(uint16_t step)
{
    return (uint16_t)((1000u - FR_CLICK_END) / step);
}

/* How many of a fader's click points are at or below a level. It changes
 * when, and only when, the lever crosses one. */
static uint16_t click_cell(const fr_click_at_t *at, uint16_t level)
{
    if (at->step == 0) {
        return level >= at->level ? 1 : 0;
    }
    uint16_t first = click_first(at->step), last = click_last(at->step);
    uint16_t k = (uint16_t)(level / at->step);
    k = k > last ? last : k;
    return k < first ? 0 : (uint16_t)(k - first + 1u);
}

/* The level of the nth of them, counted from 1 at the lowest. */
static uint16_t click_level(const fr_click_at_t *at, uint16_t nth)
{
    return at->step == 0 ? at->level : (uint16_t)((click_first(at->step) + nth - 1u) * at->step);
}

/* The level of the one nearest to a level. */
static uint16_t click_nearest(const fr_click_at_t *at, uint16_t level)
{
    if (at->step == 0) {
        return at->level;
    }
    uint16_t first = click_first(at->step), last = click_last(at->step);
    uint16_t k = (uint16_t)((level + at->step / 2u) / at->step);
    k = k < first ? first : (k > last ? last : k);
    return (uint16_t)(k * at->step);
}

/* A pulse is over: it ran its time, or something stopped it. */
static void click_end(fr_fader_t *f, uint32_t now_ms)
{
    uint32_t lasted = now_ms - f->since_ms;
    f->click_rest = (uint16_t)(FR_CLICK_REST_TIMES * (lasted > FR_CLICK_MS_MAX ? FR_CLICK_MS_MAX : lasted));
    f->state = FR_MOVE_IDLE;
    f->since_ms = now_ms;
    f->drive = 0.0f;
}

/* A fader in the middle of a pulse. Whatever takes the drive off a move takes
 * it off a pulse in the same millisecond, and so does anything that would
 * have kept the pulse from being given. */
static void step_click(fr_motion_t *m, int i, const fr_motion_in_t *in, bool power, uint32_t now_ms)
{
    const fr_motion_cfg_t *c = &m->cfg;
    fr_fader_t *f = &m->f[i];
    const fr_click_at_t *at = &m->click_at[i];

    bool wanted = (at->level != 0 || at->step != 0) && m->cal[i].motor_sign != 0 && in->finger[i] &&
                  f->cal_result != FR_CAL_WAITING;
    if (!power || !wanted || now_ms - f->since_ms >= f->click_ms) {
        click_end(f, now_ms);
        return;
    }
    /* The stall cut, as for a move: pushing hard, and the lever not moving.
     * A hand holding it is what a click expects, so this is no fault: the
     * pulse ends and nothing more is made of it. It matters only where
     * stall_ms has been set shorter than the pulse. */
    if (fabsf(f->drive) >= c->stall_duty) {
        if (distance(f->raw, f->mark_raw) >= c->stall_counts) {
            f->mark_raw = f->raw;
            f->mark_ms = now_ms;
        } else if (now_ms - f->mark_ms >= c->stall_ms) {
            click_end(f, now_ms);
            return;
        }
    } else {
        f->mark_raw = f->raw;
        f->mark_ms = now_ms;
    }
    f->drive = f->click_drive;
}

/* Looks at where a fader's lever is among its click points, and begins a
 * pulse if it has just crossed one and everything a pulse needs holds
 * (fr_motion.h). room: there is motor power, and a place among the faders
 * that may be driven. True if a pulse began. */
static bool click_watch(fr_motion_t *m, int i, const fr_motion_in_t *in, bool room, uint32_t now_ms)
{
    fr_fader_t *f = &m->f[i];
    const fr_click_at_t *at = &m->click_at[i];

    /* Nothing to watch, or the motor has the fader: wherever it is left is
     * where the lever starts from. */
    if ((at->level == 0 && at->step == 0) || m->cal[i].motor_sign == 0 || driven(f)) {
        f->click_watched = false;
        return false;
    }
    uint16_t cell = click_cell(at, f->level);
    uint16_t hyst = m->click.hyst < 2 ? 2 : m->click.hyst;
    uint16_t was = f->click_was;
    f->click_was = f->level;
    if (f->click_watched && distance(f->level, was) > CLICK_LEAP) {
        /* The level has leapt as no lever moves: a reading that is not to be
         * believed. The smoothing spreads it over the milliseconds that
         * follow, so they are not believed either. */
        f->click_settle = CLICK_SETTLE;
    }
    if (!f->click_watched || m->flip[i] != f->click_flip || f->click_settle != 0) {
        /* The first look; or the fader is now counted from its other end;
         * or the level has just leapt. No crossing is made of it. A lever
         * that is on a point already is in its notch: it has to leave before
         * that point clicks. */
        f->click_watched = true;
        f->click_flip = m->flip[i];
        f->click_cell = cell;
        f->click_point = click_nearest(at, f->level);
        f->click_away = distance(f->level, f->click_point) >= hyst;
        if (f->click_settle != 0) {
            f->click_settle--;
        }
        return false;
    }

    uint32_t rest = m->click.gap_ms < FR_CLICK_GAP_MIN ? FR_CLICK_GAP_MIN : m->click.gap_ms;
    rest = rest < f->click_rest ? f->click_rest : rest;
    bool rested = f->state != FR_MOVE_CLICK && (!f->driven_seen || now_ms - f->driven_ms > rest);

    bool crossed = false;
    bool up = cell > f->click_cell;
    if (cell != f->click_cell) {
        uint16_t point = click_level(at, up ? cell : (uint16_t)(cell + 1u));
        /* The point it last crossed, and it has not been away since: a lever
         * resting there, or a hand trembling on it. Not a crossing. */
        crossed = point != f->click_point || f->click_away;
        f->click_cell = cell;
        f->click_point = point;
        f->click_away = false;
    }
    /* Away is where the hand has taken it, not where its own pulse threw it:
     * it counts once the motor has had its rest. Otherwise a lever resting on
     * a point, thrown off by a pulse and brought back by the finger, would
     * click again for coming back, and again for that. */
    if (rested && distance(f->level, f->click_point) >= hyst) {
        f->click_away = true;
    }
    /* With no finger known to be on it there is nothing to click under: the
     * motor moved the fader past the point, or the lever is settling. */
    if (!crossed || !in->finger[i]) {
        return false;
    }

    float size = !(m->click.duty > 0.0f) ? 0.0f : (m->click.duty > 1.0f ? 1.0f : m->click.duty);
    if (!room || !rested || !f->click_armed || f->state != FR_MOVE_IDLE || f->cal_result == FR_CAL_WAITING ||
        size == 0.0f) {
        /* Not now, and not later either: a click that comes late is worse than none. */
        if (f->click_passed < UINT16_MAX) {
            f->click_passed++;
        }
        return false;
    }

    float way = (float)m->cal[i].motor_sign * (m->flip[i] ? -1.0f : 1.0f);
    enter(f, FR_MOVE_CLICK, now_ms);
    f->click_drive = (up == m->click.along ? size : -size) * way; /* in levels, then as the motor has it */
    f->click_ms = m->click.ms > FR_CLICK_MS_MAX ? FR_CLICK_MS_MAX : m->click.ms;
    f->drive = f->click_drive;
    f->click_armed = false;
    if (f->click_given < UINT16_MAX) {
        f->click_given++;
    }
    return true;
}

/* A move is cut: the motor was pushing against something, or took too long. */
static void cut(fr_fader_t *f, uint16_t target, uint32_t now_ms)
{
    enter(f, FR_MOVE_BLOCKED, now_ms);
    f->stalled = true;
    f->cut_target = target;
    if (f->cut_count < 255) {
        f->cut_count++;
    }
}

static void step_moving(fr_motion_t *m, int i, uint16_t target, float cap, uint32_t now_ms)
{
    const fr_motion_cfg_t *c = &m->cfg;
    fr_fader_t *f = &m->f[i];

    fr_pid_cfg_t pid = c->pid;
    if (pid.out_max > cap) {
        pid.out_max = cap;
    }
    float duty = fr_pid_step(&f->pid, &pid, (float)target, (float)f->level, STEP_S);

    if (duty == 0.0f) {
        /* Inside the deadband. Arrived once it has stayed there. */
        if (!f->inside) {
            f->inside = true;
            f->inside_ms = now_ms;
        } else if (now_ms - f->inside_ms >= c->settle_ms) {
            enter(f, FR_MOVE_IDLE, now_ms);
            f->stalled = false;
            f->cut_count = 0;
            return;
        }
    } else {
        f->inside = false;
    }

    /* Pushing hard and not getting anywhere: a hand, or the end of the slot. */
    if (fabsf(duty) >= c->stall_duty) {
        if (distance(f->raw, f->mark_raw) >= c->stall_counts) {
            f->mark_raw = f->raw;
            f->mark_ms = now_ms;
        } else if (now_ms - f->mark_ms >= c->stall_ms) {
            cut(f, target, now_ms);
            return;
        }
    } else {
        f->mark_raw = f->raw;
        f->mark_ms = now_ms;
    }
    if (now_ms - f->since_ms >= c->move_max_ms) {
        cut(f, target, now_ms);
        return;
    }

    /* The loop works in levels; the motor is told which way that is for it. */
    float way = (float)m->cal[i].motor_sign * (m->flip[i] ? -1.0f : 1.0f);
    f->drive = duty * way;
}

static void cal_end(fr_fader_t *f, fr_cal_result_t result, uint32_t now_ms)
{
    enter(f, FR_MOVE_IDLE, now_ms);
    f->cal_result = (uint8_t)result;
}

static void step_cal(fr_motion_t *m, int i, float cap, uint32_t now_ms)
{
    const fr_motion_cfg_t *c = &m->cfg;
    fr_fader_t *f = &m->f[i];

    if (now_ms - f->since_ms >= c->cal_max_ms) {
        cal_end(f, FR_CAL_TIMEOUT, now_ms);
        return;
    }
    float size = c->cal_duty < cap ? c->cal_duty : cap;
    f->drive = f->state == FR_MOVE_CAL_UP ? size : -size;

    if (distance(f->raw, f->mark_raw) >= CAL_STILL_COUNTS) {
        f->mark_raw = f->raw;
        f->mark_ms = now_ms;
        return;
    }
    if (now_ms - f->mark_ms < c->cal_still_ms) {
        return;
    }

    /* At a stop. */
    if (f->state == FR_MOVE_CAL_UP) {
        f->cal_first = f->raw;
        enter(f, FR_MOVE_CAL_DOWN, now_ms);
        return;
    }
    uint16_t lo = f->cal_first < f->raw ? f->cal_first : f->raw;
    uint16_t hi = f->cal_first < f->raw ? f->raw : f->cal_first;
    uint16_t span = (uint16_t)(hi - lo);
    if (span < c->cal_min_span || span <= 2u * c->cal_margin) {
        cal_end(f, FR_CAL_NO_TRAVEL, now_ms);
        return;
    }
    f->cal_found.raw_lo = (uint16_t)(lo + c->cal_margin);
    f->cal_found.raw_hi = (uint16_t)(hi - c->cal_margin);
    f->cal_found.motor_sign = f->cal_first > f->raw ? 1 : -1; /* forward ended at the higher reading */
    m->cal[i] = f->cal_found;
    f->stalled = false;
    f->cut_count = 0;
    cal_end(f, FR_CAL_DONE, now_ms);
}

void fr_motion_step(fr_motion_t *m, const uint16_t raw[FR_FADERS], const fr_motion_in_t *in, uint32_t now_ms,
                    fr_motion_out_t *out)
{
    const fr_motion_cfg_t *c = &m->cfg;
    float cap = in->out_max < 0.0f ? 0.0f : (in->out_max > 1.0f ? 1.0f : in->out_max);
    bool power = cap > 0.0f && in->movers_max > 0;

    /* The readings first: every fader, driven or not. */
    for (int i = 0; i < FR_FADERS; i++) {
        fr_fader_t *f = &m->f[i];
        f->raw = (uint16_t)(fr_ema(&f->filter, (float)raw[i], c->filter_alpha) + 0.5f);
        f->level = fr_motion_level(&m->cal[i], m->flip[i], f->raw);
    }

    /* What is known of a finger on each lever, for the click. No reading is
     * taken while a motor is driven or in the rest after (fr_touch_gate.h): one
     * that turns up then was taken before the drive, and says nothing of now. */
    bool still = !m->busy_seen || now_ms - m->busy_ms >= FR_TOUCH_GATE_REST_MS;
    for (int i = 0; i < FR_FADERS; i++) {
        fr_fader_t *f = &m->f[i];
        if (in->touch_reading[i] != f->touch_reading) {
            f->touch_reading = in->touch_reading[i];
            f->click_armed = still && in->finger[i];
        }
        if (!in->finger[i]) {
            f->click_armed = false;
        }
    }

    /* The faders that are being driven carry on, arrive, or are cut. */
    for (int i = 0; i < FR_FADERS; i++) {
        fr_fader_t *f = &m->f[i];
        uint16_t target = in->target[i] > 1000 ? 1000 : in->target[i];
        switch (f->state) {
        case FR_MOVE_MOVING:
            if (!power || !in->enabled[i] || m->cal[i].motor_sign == 0) {
                enter(f, FR_MOVE_IDLE, now_ms); /* off in this same millisecond */
            } else {
                step_moving(m, i, target, cap, now_ms);
            }
            break;
        case FR_MOVE_CAL_UP:
        case FR_MOVE_CAL_DOWN:
            if (!power) {
                cal_end(f, FR_CAL_NO_POWER, now_ms);
            } else {
                step_cal(m, i, cap, now_ms);
            }
            break;
        case FR_MOVE_BLOCKED:
            if (f->cal_result == FR_CAL_WAITING || !in->enabled[i] ||
                distance(target, f->cut_target) >= c->start_band) {
                /* A hand on it, or somewhere new to go: start afresh. */
                enter(f, FR_MOVE_IDLE, now_ms);
                f->cut_count = 0;
            } else if (f->cut_count < c->tries && now_ms - f->since_ms >= c->blocked_ms) {
                enter(f, FR_MOVE_IDLE, now_ms);
            }
            break;
        case FR_MOVE_CLICK:
            step_click(m, i, in, power, now_ms);
            break;
        default:
            f->drive = 0.0f;
            break;
        }
    }

    uint8_t movers = 0;
    for (int i = 0; i < FR_FADERS; i++) {
        movers = (uint8_t)(movers + (takes_a_place(&m->f[i]) ? 1 : 0));
    }

    /* A click is given in the millisecond its lever crosses the point, or not
     * at all, so it is looked for before the moves that can wait their turn. */
    for (int i = 0; i < FR_FADERS; i++) {
        if (click_watch(m, i, in, power && movers < in->movers_max, now_ms)) {
            movers++;
        }
    }

    /* Then those waiting to start, in turn, while there is room. */
    for (int k = 0; k < FR_FADERS && power && movers < in->movers_max; k++) {
        int i = (m->next + k) % FR_FADERS;
        fr_fader_t *f = &m->f[i];
        if (f->state != FR_MOVE_IDLE) {
            continue;
        }
        uint16_t target = in->target[i] > 1000 ? 1000 : in->target[i];
        if (f->cal_result == FR_CAL_WAITING) {
            enter(f, FR_MOVE_CAL_UP, now_ms);
            f->cal_result = FR_CAL_RUNNING;
        } else if (in->enabled[i] && m->cal[i].motor_sign != 0 && distance(target, f->level) >= c->start_band) {
            enter(f, FR_MOVE_MOVING, now_ms);
            fr_pid_reset(&f->pid);
        } else {
            continue;
        }
        movers++;
        m->next = (uint8_t)((i + 1) % FR_FADERS);
    }

    out->quiet = true;
    for (int i = 0; i < FR_FADERS; i++) {
        float drive = m->f[i].drive;
        /* The last word on the cap, whatever happened above. */
        if (drive > cap) {
            drive = cap;
        } else if (drive < -cap) {
            drive = -cap;
        }
        m->f[i].drive = drive;
        out->drive[i] = drive;
        if (drive != 0.0f) {
            out->quiet = false;
            m->f[i].driven_seen = true;
            m->f[i].driven_ms = now_ms;
        }
    }
    if (!out->quiet) {
        /* Whatever was known of a finger on any lever is from before this. */
        m->busy_seen = true;
        m->busy_ms = now_ms;
        for (int i = 0; i < FR_FADERS; i++) {
            m->f[i].click_armed = false;
        }
    }
}
