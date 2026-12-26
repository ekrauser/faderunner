/* When a touch reading may be taken, and whether one that was taken can be
 * believed. docs/pcb.md, "Firmware rules the hardware relies on": touch is
 * read only while all ten driver inputs are held still, because a motor's
 * switching couples into the reading, in the cable as well as on the board.
 *
 * The control tick knows what the drivers are being given; the loop starts
 * and collects the readings. This is what passes between the two. Plain C
 * with no hardware in it, so the tests on the PC run it (test/test_main.c).
 *
 * The struct is shared with an interrupt: fr_touch_gate_begin is to be called
 * with that interrupt held off. */
#pragma once
#include <stdbool.h>
#include <stdint.h>

/* The drivers have to have been low this long before a reading is started:
 * a driver takes up to a millisecond to go to sleep after its inputs fall
 * (DRV8870 datasheet), and the motor's own voltage dies away after that. */
#define FR_TOUCH_GATE_REST_MS 5

typedef struct {
    bool busy;        /* the last control tick left a driver input high or switching */
    bool spoiled;     /* one did, since the reading under way was started */
    bool seen;        /* busy_ms means something */
    uint32_t busy_ms; /* the last tick that did */
} fr_touch_gate_t;

/* Every control tick, from the tick. any: one of the ten inputs is not held low. */
static inline void fr_touch_gate_tick(volatile fr_touch_gate_t *g, bool any, uint32_t now_ms)
{
    g->busy = any;
    if (any) {
        g->spoiled = true;
        g->seen = true;
        g->busy_ms = now_ms;
    }
}

/* Asks to start a reading. True if the drivers have been still long enough;
 * the reading then counts as clean until a tick says otherwise. */
static inline bool fr_touch_gate_begin(volatile fr_touch_gate_t *g, uint32_t now_ms)
{
    if (g->busy || (g->seen && now_ms - g->busy_ms < FR_TOUCH_GATE_REST_MS)) {
        return false;
    }
    g->spoiled = false;
    return true;
}

/* At the end of a reading: true if no driver input moved while it was taken. */
static inline bool fr_touch_gate_clean(const volatile fr_touch_gate_t *g)
{
    return !g->spoiled;
}
