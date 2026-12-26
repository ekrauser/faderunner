#include "fr_control.h"

#include <math.h>

static float clampf(float v, float lo, float hi)
{
    return v < lo ? lo : (v > hi ? hi : v);
}

void fr_pid_reset(fr_pid_t *s)
{
    s->integ = 0.0f;
    s->prev_err = 0.0f;
    s->out = 0.0f;
    s->primed = false;
}

float fr_pid_step(fr_pid_t *s, const fr_pid_cfg_t *c, float target, float position, float dt)
{
    float err = target - position;

    if (fabsf(err) <= c->deadband) {
        /* Close enough: stop driving, so a fader at rest is silent and draws nothing. */
        s->integ = 0.0f;
        s->prev_err = err;
        s->out = 0.0f;
        s->primed = true;
        return 0.0f;
    }

    float deriv = (s->primed && dt > 0.0f) ? (err - s->prev_err) / dt : 0.0f;
    s->integ = clampf(s->integ + c->ki * err * dt, -c->integ_max, c->integ_max);
    float out = c->kp * err + s->integ + c->kd * deriv;

    /* Below a certain duty the motor hums without moving; never ask for less than that. */
    if (fabsf(out) < c->out_min) {
        out = err > 0.0f ? c->out_min : -c->out_min;
    }
    out = clampf(out, -c->out_max, c->out_max);
    if (c->slew > 0.0f) {
        out = clampf(out, s->out - c->slew, s->out + c->slew);
    }

    s->prev_err = err;
    s->out = out;
    s->primed = true;
    return out;
}

uint16_t fr_cal_level(const fr_cal_t *c, uint16_t raw)
{
    if (c->raw_max <= c->raw_min) {
        return 0;
    }
    if (raw <= c->raw_min) {
        return 0;
    }
    if (raw >= c->raw_max) {
        return 1000;
    }
    uint32_t span = (uint32_t)(c->raw_max - c->raw_min);
    return (uint16_t)(((uint32_t)(raw - c->raw_min) * 1000u + span / 2u) / span);
}

float fr_ema(fr_ema_t *f, float sample, float alpha)
{
    if (!f->primed) {
        f->value = sample;
        f->primed = true;
    } else {
        f->value += alpha * (sample - f->value);
    }
    return f->value;
}

bool fr_touch_step(fr_touch_t *t, const fr_touch_cfg_t *c, uint32_t raw)
{
    /* No reading. Read as a count it would be the deepest touch there is, so it
     * must not reach the comparison or the baseline. */
    if (raw == 0) {
        return t->touched;
    }

    float reading = (float)raw;
    if (!t->primed) {
        t->baseline = reading;
        t->primed = true;
        return false;
    }

    if (!t->touched) {
        if (reading < t->baseline * c->on_ratio) {
            t->touched = true;
            t->clear_count = 0;
        } else {
            /* Only an untouched reading may move the baseline. */
            t->baseline += c->baseline_alpha * (reading - t->baseline);
        }
    } else if (reading > t->baseline * c->off_ratio) {
        if (++t->clear_count >= c->release_hold) {
            t->touched = false;
        }
    } else {
        t->clear_count = 0;
    }
    return t->touched;
}
