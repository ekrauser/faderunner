/* Turning converter counts into millivolts and a current limit into a
 * converter code. Plain arithmetic, no hardware, so it is tested on the PC
 * (make test). The converters are 12-bit and referred to the 3.3 V analog
 * supply. */
#pragma once

#include <stdint.h>

/* The analog supply in millivolts, from a reading of the chip's internal
 * reference and the value the factory stored for that reference at 3.3 V.
 * The reference is 1.2 V nominal, about 1500 counts at 3.3 V. Returns 3300 if
 * either number is not believable. */
static inline uint16_t fr_vdda_mv(uint16_t vrefint_raw, uint16_t vrefint_cal)
{
    if (vrefint_cal < 1300 || vrefint_cal > 1700 || vrefint_raw < 1300 || vrefint_raw > 2600) {
        return 3300;
    }
    return (uint16_t)((3300u * vrefint_cal + vrefint_raw / 2u) / vrefint_raw);
}

/* A reading in millivolts at the pin. */
static inline uint16_t fr_adc_mv(uint16_t raw, uint16_t vdda_mv)
{
    if (raw > 4095u) {
        raw = 4095u;
    }
    return (uint16_t)(((uint32_t)raw * vdda_mv + 2047u) / 4095u);
}

/* The barrel jack's voltage from its reading at PA5: the divider is 4 kΩ over 1 kΩ. */
static inline uint16_t fr_barrel_mv(uint16_t pa5_mv)
{
    return (uint16_t)(5u * pa5_mv);
}

#define FR_ILIM_MIN_MA 300  /* the drivers want 0.3 V or more on VREF */
#define FR_ILIM_MAX_MA 1030 /* the output reaches 3.1 V */

static inline uint16_t fr_ilim_clamp(uint16_t ma)
{
    return ma < FR_ILIM_MIN_MA ? FR_ILIM_MIN_MA : ma > FR_ILIM_MAX_MA ? FR_ILIM_MAX_MA : ma;
}

/* The code for PA4 that sets a motor current limit. The drivers cut off at
 * VREF / (10 x 0.1 ohm), so VREF in millivolts is the limit in milliamps, and
 * the board divides PA4 by three to make VREF. */
static inline uint16_t fr_ilim_code(uint16_t ma, uint16_t vdda_mv)
{
    uint32_t pa4_mv = 3u * fr_ilim_clamp(ma);
    uint32_t code = (pa4_mv * 4095u + vdda_mv / 2u) / vdda_mv;
    return (uint16_t)(code > 4095u ? 4095u : code);
}
