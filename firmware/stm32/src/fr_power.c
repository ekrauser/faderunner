#include "fr_power.h"

#include <string.h>

enum { ST_OFF, ST_QUIESCE, ST_ON };

fr_offer_t fr_power_offer(uint16_t cc_mv)
{
    if (cc_mv < FR_PWR_CC_1A5_MV) {
        return FR_OFFER_500MA;
    }
    if (cc_mv <= FR_PWR_CC_3A_MV) {
        return FR_OFFER_1A5;
    }
    return FR_OFFER_3A;
}

fr_barrel_t fr_power_barrel(uint16_t barrel_mv)
{
    if (barrel_mv < FR_PWR_BAND_LO_MV) {
        return FR_BARREL_NONE;
    }
    if (barrel_mv < FR_PWR_BAND_HI_MV) {
        return FR_BARREL_BAND;
    }
    if (barrel_mv <= FR_PWR_BARREL_MAX_MV) {
        return FR_BARREL_GOOD;
    }
    return FR_BARREL_HIGH;
}

void fr_power_init(fr_power_t *p, uint32_t now_ms)
{
    memset(p, 0, sizeof *p);
    p->start_ms = now_ms;
    p->offer = FR_OFFER_UNKNOWN;
    p->offer_cand = FR_OFFER_UNKNOWN;
    p->offer_cand_ms = now_ms;
    p->state = ST_OFF;
    p->state_ms = now_ms;
}

void fr_power_step(fr_power_t *p, const fr_power_in_t *in, uint32_t now_ms, fr_power_out_t *out)
{
    memset(out, 0, sizeof *out);

    if (!p->started && now_ms - p->start_ms >= FR_PWR_STARTUP_MS) {
        p->started = true;
    }

    /* A failed reading is treated as the worst case for both inputs: no offer,
     * and a supply in the band. */
    fr_offer_t cand = in->reading_ok ? fr_power_offer(in->cc_mv) : FR_OFFER_UNKNOWN;
    fr_barrel_t barrel = in->reading_ok ? fr_power_barrel(in->barrel_mv) : FR_BARREL_BAND;

    /* The port's offer, debounced both ways. */
    if (cand != p->offer_cand) {
        p->offer_cand = cand;
        p->offer_cand_ms = now_ms;
    }
    if (p->offer != cand && (cand == FR_OFFER_UNKNOWN || now_ms - p->offer_cand_ms >= FR_PWR_OFFER_DEBOUNCE_MS)) {
        p->offer = cand;
    }

    /* The band: one reading inside it turns the boost off at once, and the
     * boost stays off until the jack has been out of it for a while. Passing
     * through as a plug goes in or comes out lands here too, and is harmless. */
    if (barrel == FR_BARREL_BAND) {
        if (!p->in_band) {
            p->band_enter_ms = now_ms;
        }
        p->in_band = true;
        p->band_hold = true;
        p->band_last_ms = now_ms;
    } else {
        p->in_band = false;
        if (p->band_hold && now_ms - p->band_last_ms >= FR_PWR_BAND_CLEAR_MS) {
            p->band_hold = false;
        }
    }

    bool port_ok = p->offer == FR_OFFER_1A5 || p->offer == FR_OFFER_3A;
    bool permit = p->started && in->reading_ok && in->want_boost && port_ok && !p->band_hold;

    switch (p->state) {
    case ST_OFF:
        if (permit) {
            /* With a good barrel supply the board holds the boost off itself,
             * so the enable changes nothing and needs no quiet rail. It is
             * raised so that the boost takes over if that supply goes away. */
            p->state = barrel == FR_BARREL_GOOD || barrel == FR_BARREL_HIGH ? ST_ON : ST_QUIESCE;
            p->state_ms = now_ms;
        }
        break;
    case ST_QUIESCE:
        if (!permit) {
            p->state = ST_OFF;
            p->state_ms = now_ms;
        } else if (now_ms - p->state_ms >= FR_PWR_QUIESCE_MS) {
            p->state = ST_ON;
            p->state_ms = now_ms;
        }
        break;
    default:
        if (!permit) {
            p->state = ST_OFF;
            p->state_ms = now_ms;
        }
        break;
    }

    out->boost_en = p->state == ST_ON;
    out->offer = p->offer;
    out->barrel = barrel;

    /* The boost runs when it is enabled and nothing on the jack holds it off.
     * That can begin without the enable changing: a barrel supply unplugged
     * between two readings. The ramp is timed from whichever came last. */
    bool boosting = p->state == ST_ON && barrel == FR_BARREL_NONE;
    if (boosting && !p->boosting) {
        p->boost_ms = now_ms;
    }
    p->boosting = boosting;

    if (barrel == FR_BARREL_GOOD) {
        out->motor_power = FR_MOTOR_POWER_BARREL;
        out->rail_mv = (uint16_t)(in->barrel_mv - FR_PWR_BARREL_DROP_MV);
        out->ilim_max_ma = FR_PWR_ILIM_BARREL_MA;
        out->movers_max = 5;
    } else if (boosting && now_ms - p->boost_ms >= FR_PWR_BOOST_RAMP_MS) {
        out->motor_power = FR_MOTOR_POWER_USB;
        out->rail_mv = FR_PWR_BOOST_RAIL_MV;
        out->ilim_max_ma = p->offer == FR_OFFER_3A ? FR_PWR_ILIM_3A_MA : FR_PWR_ILIM_1A5_MA;
        out->movers_max = 1;
    }
    /* No motor power means nothing may load the rail: the precharge that
     * makes the next enable gentle only holds an unloaded rail. */
    out->loads_off = out->motor_power == FR_MOTOR_POWER_NONE;

    if (p->state == ST_ON) {
        out->why = barrel == FR_BARREL_NONE ? FR_PWR_BOOSTING : FR_PWR_ARMED;
    } else if (p->state == ST_QUIESCE) {
        out->why = FR_PWR_QUIESCING;
    } else if (!p->started) {
        out->why = FR_PWR_STARTUP;
    } else if (!in->reading_ok) {
        out->why = FR_PWR_NO_READING;
    } else if (p->band_hold) {
        out->why = FR_PWR_BARREL_BAND;
    } else if (!in->want_boost) {
        out->why = FR_PWR_SWITCHED_OFF;
    } else {
        out->why = FR_PWR_PORT_TOO_SMALL;
    }

    if (!in->reading_ok) {
        out->faults |= FR_PWR_FAULT_READING;
    } else {
        if (p->in_band && now_ms - p->band_enter_ms >= FR_PWR_BAND_FAULT_MS) {
            out->faults |= FR_PWR_FAULT_BARREL_BAND;
        }
        if (barrel == FR_BARREL_HIGH) {
            out->faults |= FR_PWR_FAULT_BARREL_HIGH;
        }
        if (p->started && !port_ok && barrel != FR_BARREL_GOOD) {
            out->faults |= FR_PWR_FAULT_NO_POWER;
        }
    }
}
