/* The assembled board's power rules: docs/pcb.md, "Firmware rules the hardware
 * relies on". Plain C, no hardware, so the same file runs in the tests on the PC
 * (make test). The board layer feeds it the two readings once a millisecond and
 * does what the result says with the boost enable, the drivers and the LEDs. */
#pragma once

#include <stdbool.h>
#include <stdint.h>

/* Every number is pcb.md's. Voltages are millivolts. */
#define FR_PWR_STARTUP_MS 1000       /* after power-up, before the first enable */
#define FR_PWR_QUIESCE_MS 3          /* drivers low and LEDs off before an enable: the 2 ms rule plus one tick */
#define FR_PWR_CC_1A5_MV 330         /* at PC5, which reads half the live CC voltage: below is a 0.5 A port */
#define FR_PWR_CC_3A_MV 620          /* above is a 3 A port */
#define FR_PWR_OFFER_DEBOUNCE_MS 15  /* a new offer has to hold this long (USB-C tRpValueChange is 10 to 15 ms) */
#define FR_PWR_BAND_LO_MV 2500       /* the boost stays off while the barrel jack reads from here ... */
#define FR_PWR_BAND_HI_MV 8000       /* ... up to here */
#define FR_PWR_BAND_CLEAR_MS 100     /* and for this long after it last did (see the note below) */
#define FR_PWR_BAND_FAULT_MS 250     /* in the band this long is a wrong supply, not a plug going in */
#define FR_PWR_BARREL_MAX_MV 16000   /* no motor drive above this */
#define FR_PWR_BARREL_DROP_MV 400    /* the barrel diode */
#define FR_PWR_BOOST_RAIL_MV 12500
#define FR_PWR_BOOST_RAMP_MS 100     /* soft-start is 38 to 71 ms */
#define FR_PWR_ILIM_1A5_MA 400       /* motor current limit on a 1.5 A port (pcb.md marks this an estimate) */
#define FR_PWR_ILIM_3A_MA 500
#define FR_PWR_ILIM_BARREL_MA 1030   /* all the current-limit circuit can set */

/* A barrel supply pulled out while faders are moving can leave the rail
 * near empty. The 100 ms above plus the
 * quiet time lets the 440 ohm precharge bring it back to about 1.7 V of its
 * 4.5 V (time constant 0.22 s), so the enable that follows closes the USB
 * switch across about 3 V: the pulse pcb.md estimates and calls not
 * destructive. Waiting a full second there would avoid it, at the cost of
 * bench.md's "back within a second". It arises only when the supply is pulled
 * out while a motor is driven, and has not been looked at on the board. */

typedef enum {
    FR_OFFER_UNKNOWN, /* not read yet */
    FR_OFFER_500MA,
    FR_OFFER_1A5,
    FR_OFFER_3A,
} fr_offer_t;

typedef enum {
    FR_BARREL_NONE, /* below the band: nothing plugged in, or a dead supply */
    FR_BARREL_BAND, /* 2.5 to 8 V: the override transistor may be half on */
    FR_BARREL_GOOD, /* 8 to 16 V: the rail runs from the jack */
    FR_BARREL_HIGH, /* above 16 V */
} fr_barrel_t;

/* Why the boost enable is where it is. */
typedef enum {
    FR_PWR_STARTUP,        /* off: the first second */
    FR_PWR_NO_READING,     /* off: the analog inputs are not working */
    FR_PWR_SWITCHED_OFF,   /* off: asked to be */
    FR_PWR_PORT_TOO_SMALL, /* off: the USB port offers under 1.5 A */
    FR_PWR_BARREL_BAND,    /* off: the barrel jack reads 2.5 to 8 V, or did in the last 100 ms */
    FR_PWR_QUIESCING,      /* off: holding the drivers and LEDs off before the enable */
    FR_PWR_BOOSTING,       /* on: the boost feeds the rail */
    FR_PWR_ARMED,          /* on, and held off by the board: the barrel feeds the rail */
} fr_pwr_why_t;

typedef enum {
    FR_MOTOR_POWER_NONE,
    FR_MOTOR_POWER_USB,
    FR_MOTOR_POWER_BARREL,
} fr_motor_power_t;

#define FR_PWR_FAULT_READING 0x01u     /* analog inputs not working */
#define FR_PWR_FAULT_BARREL_BAND 0x02u /* a supply parked at 2.5 to 8 V */
#define FR_PWR_FAULT_BARREL_HIGH 0x04u /* a supply above 16 V */
#define FR_PWR_FAULT_NO_POWER 0x08u    /* a port under 1.5 A and no usable barrel supply: the faders cannot move */

typedef struct {
    bool reading_ok;    /* false if either conversion failed */
    bool want_boost;    /* false keeps the boost off whatever the port offers */
    uint16_t cc_mv;     /* at PC5 */
    uint16_t barrel_mv; /* at the jack: PA5 times five */
} fr_power_in_t;

typedef struct {
    bool boost_en;      /* PB11 */
    bool loads_off;     /* hold all ten driver inputs low and all five button LEDs off */
    uint8_t faults;     /* FR_PWR_FAULT_ bits; any of them lights FAULT */
    fr_offer_t offer;
    fr_barrel_t barrel;
    fr_pwr_why_t why;
    fr_motor_power_t motor_power;
    uint16_t rail_mv;     /* what the motor drive is scaled to; 0 with no motor power */
    uint16_t ilim_max_ma; /* the most the motor current limit may be set to; 0 with no motor power */
    uint8_t movers_max;   /* how many faders may move at once */
} fr_power_out_t;

typedef struct {
    uint32_t start_ms;
    bool started;
    fr_offer_t offer;
    fr_offer_t offer_cand;
    uint32_t offer_cand_ms;
    bool band_hold;
    uint32_t band_last_ms;  /* the last reading inside the band */
    uint32_t band_enter_ms; /* the first of the current run of them */
    bool in_band;
    uint8_t state;
    uint32_t state_ms;
    bool boosting;     /* enabled with nothing on the barrel jack: the boost is running */
    uint32_t boost_ms; /* since when */
} fr_power_t;

fr_offer_t fr_power_offer(uint16_t cc_mv);
fr_barrel_t fr_power_barrel(uint16_t barrel_mv);

/* now_ms is the time at power-up or reset. */
void fr_power_init(fr_power_t *p, uint32_t now_ms);

/* Call once a millisecond with fresh readings. Fills in every field of out. */
void fr_power_step(fr_power_t *p, const fr_power_in_t *in, uint32_t now_ms, fr_power_out_t *out);
