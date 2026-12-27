/* The whole firmware (src/main.c with fr_core, fr_power, fr_motion,
 * fr_settings and fr_display) run on the PC against a pretend board:
 * `make -C firmware/stm32 test`. Everything in board.h and usb.h is replaced
 * here by a model: scripted voltages, five pretend faders with motors, five
 * pretend displays, a scripted app on one serial port and a scripted terminal
 * on the other, a flash page, and a clock that this file advances. The
 * program's own control tick, main loop and console text are the real ones.
 *
 * The board is started several times, each start in a process of its own so
 * that it begins as the chip does, with nothing left over. The settings one
 * start saves are what the next one finds in its flash page.
 *
 * Whatever the script is doing, every millisecond is held to the rows of
 * docs/pcb.md, "Firmware rules the hardware relies on" (see apply()), and to
 * the bound on the console's click (see hold_click()).
 *
 * What this cannot check is board.c and usb.c themselves, the registers, and
 * anything about a real motor, lever or display.
 *
 * `build/host/test_main -v` also prints what the console would show, and
 * `build/host/test_main -v faders` does so for one start. */
#define _POSIX_C_SOURCE 200809L
#include <math.h>
#include <setjmp.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

#include "board.h"
#include "fr_display.h"
#include "fr_motion.h"
#include "fr_power.h"
#include "fr_scale.h"
#include "fr_settings.h"
#include "fr_touch_gate.h"
#include "usb.h"

int faderunner_main(void); /* main() in src/main.c, renamed by the build */

static int checks, failures;

#define FAIL(...) \
    do { \
        failures++; \
        printf("FAIL at %u ms: ", (unsigned)sim.t_ms); \
        printf(__VA_ARGS__); \
        printf("\n"); \
    } while (0)

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  at %u ms  %s\n", __FILE__, __LINE__, (unsigned)sim.t_ms, #cond); \
        } \
    } while (0)

/* ---- The pretend board ------------------------------------------------------------ */

#define VREFINT_CAL 1520u /* this pretend chip's factory value */

/* A fader like the ones measured on 2026-12-21, on this board: a 9.98 k track
 * fed through the board's 4.7 k, with the wiper 22 ohms from one end at one
 * stop and 90 ohms from the other at the other. 5 mV to 2.22 V. */
#define STOP_LO 6.0f
#define STOP_HI 2759.0f
#define FULL_SPEED 10800.0f /* counts a second with 9 V on the motor */
#define CAL_MARGIN 12.0f    /* what calibration takes off each end */

typedef struct {
    float pos; /* counts */
    float vel;
    int wired; /* +1: forward raises the reading; -1: the motor's two wires are the other way round */
    bool held; /* a hand has it */
} plant_t;

typedef struct {
    bool on;
    uint8_t contrast;
    uint8_t page, col;
    uint8_t col_start; /* where the last page was started */
    uint8_t arg_for;   /* a command waiting for its second byte */
    uint8_t fb[8][132];
    uint8_t written;   /* pages sent whole since it was last started */
    unsigned inits;
    bool charge_pump;  /* the start-up commands were the SSD1306's */
    unsigned noise_lit_ms;
} oled_t;

static struct {
    uint32_t t_ms;    /* the world's clock */
    uint32_t chip_ms; /* the chip's: its tick stands still while flash is written */
    uint32_t pass;
    uint32_t last_feed_ms;
    uint32_t ticks, ticks_at_feed;
    bool control_on;
    int locked;
    uint8_t init_errors;

    /* What is on the pins. */
    uint16_t vdda_mv;
    uint16_t cc_pin_mv;
    uint16_t barrel_mv; /* at the jack */
    plant_t plant[BOARD_CHANNELS];
    bool flipped[BOARD_CHANNELS]; /* the script's own note of a fader counted from its other end */
    uint16_t touch_count[BOARD_CHANNELS];
    bool finger[BOARD_CHANNELS];
    uint32_t finger_off_ms[BOARD_CHANNELS];
    uint8_t buttons;
    bool crossed; /* the first and the last fader have their signal cables on each other's headers */
    bool adc_dead;
    bool tick_stopped;
    bool app_pings; /* the app sends PING every 2 s */

    /* What the program did. */
    bool boost;
    uint32_t boost_changed_ms;
    unsigned boost_rises;
    bool led_link, led_fault;
    unsigned link_changes;
    uint16_t ilim_code;
    uint8_t led_level[BOARD_CHANNELS];
    bool leds_enabled;
    uint32_t loads_ms; /* the last millisecond a driver input was not low or an LED was lit */
    bool any_input;
    bool ever_driven;
    uint32_t driven_chip_ms; /* the chip's time at the last tick that left an input not low */
    unsigned driven_count[BOARD_CHANNELS]; /* milliseconds each motor has been driven */
    unsigned driven_total;
    int most_movers;
    float duty_max;
    bool usb_started;

    /* Touch. */
    fr_touch_gate_t gate;
    bool touch_running;
    uint8_t touch_run;
    uint32_t touch_since;
    uint16_t touch_read[BOARD_CHANNELS];
    uint32_t touch_readings[BOARD_CHANNELS];
    int spy;           /* the channel read with a motor driven, plus 1; 0 for none */
    bool spy_running;
    uint32_t spy_readings;
    uint32_t touch_run_ms; /* how long one of the three runs takes; 0: 3 ms, six times as fast as the board */
    bool read_finger[BOARD_CHANNELS]; /* the last reading of each lever was taken with a finger on it */
    uint32_t readings_at_drive[BOARD_CHANNELS]; /* how many readings each lever had given when a motor was last driven */

    /* The click, as the pins show it (hold_click). */
    struct {
        bool on;            /* the motor was driven in the last tick */
        bool click;         /* and that drive began as a click's pulse */
        bool driven;        /* last_ms means something */
        uint32_t began;     /* the chip's time */
        uint32_t last_ms;   /* the last tick it was driven, by anything */
        uint32_t pulse_ms;  /* how long its last pulse lasted */
    } burst[BOARD_CHANNELS];
    struct {
        int fader;
        uint32_t lasted; /* 0 while it is under way */
        float level;     /* where the lever was when it began */
        float duty;      /* what the pins gave the motor */
        float push;      /* which way that pushed the lever, on the wiper: + raises the reading */
        float going;     /* which way the lever was going, in counts a millisecond */
    } pulse[512];
    int pulses;
    float pos_was[BOARD_CHANNELS]; /* where each lever was a millisecond ago */

    /* Displays. */
    uint8_t oled_present;
    oled_t oled[BOARD_CHANNELS];
    uint32_t i2c_us;

    /* The flash page. */
    uint8_t store[BOARD_STORE_BYTES];
    unsigned store_writes;

    /* How the run ended. */
    bool loader_entered;
    bool chip_loader_entered;
    int well_calls;
    uint32_t well_ms;
    bool boost_at_loader;
    uint32_t loader_ms;
    bool starved; /* the watchdog was not fed for 200 ms: the chip resets */
    unsigned stale_writes; /* text sent to a newly opened port before its buffer was emptied */

    /* The console's serial port. */
    bool port_open;
    bool console_stale; /* opened, and the last program's leftovers not yet thrown away */
    size_t queued;      /* bytes waiting for the PC */
    size_t queued_max;
    unsigned refused;   /* writes turned away for lack of room */
    char keys[256];
    char text[262144];
    size_t text_len;
    size_t mark; /* start of the text not yet looked at */

    /* The app's serial port. */
    bool app_open;
    bool app_stale;
    bool app_stalled;   /* the PC is not taking what the board sends */
    char app_in[4096];  /* what the app sent and the program has not read yet */
    size_t app_in_len;
    char app_out[65536]; /* everything the program sent to the app */
    size_t app_out_len;
    size_t app_mark;

    /* The MIDI port. */
    bool midi_unmounted;
    uint8_t midi_in[4096];  /* what a music program sent and the board has not read yet */
    size_t midi_in_len;
    uint8_t midi_out[8192]; /* what the program got */
    size_t midi_out_len;
    size_t midi_room;       /* what the port's buffer still takes; a program that reads makes it large */
    size_t app_room;        /* what is said of the room on the app's port; 0: plenty */
} sim;

static jmp_buf finished;
static bool verbose;
static uint32_t end_ms;
static void (*script)(uint32_t t);
static uint32_t noise_state = 12345u;

/* ---- What the tests look at ---- */

static bool said(const char *needle)
{
    return strstr(sim.text + sim.mark, needle) != NULL;
}

/* The fader whose signal cable is on this header. */
static int on_header(int h)
{
    return sim.crossed && (h == 0 || h == 4) ? 4 - h : h;
}

static void forget(void)
{
    sim.mark = sim.text_len;
}

/* The millivolts a wiper line would print for a reading. */
static int wiper_mv(int b)
{
    return (int)(sim.plant[b].pos * (float)sim.vdda_mv / 4095.0f + 0.5f);
}

/* True if the last wiper line printed shows the five faders where they are,
 * give or take 4 mV: the readings carry two counts of noise. */
static bool wipers_said(void)
{
    const char *found = NULL;
    for (const char *p = strstr(sim.text + sim.mark, "wiper V"); p; p = strstr(p + 1, "wiper V")) {
        found = p;
    }
    unsigned v[BOARD_CHANNELS], mv[BOARD_CHANNELS];
    if (!found || sscanf(found, "wiper V 1 %u.%u 2 %u.%u 3 %u.%u 4 %u.%u M %u.%u", &v[0], &mv[0], &v[1], &mv[1], &v[2],
                         &mv[2], &v[3], &mv[3], &v[4], &mv[4]) != 10) {
        return false;
    }
    for (int i = 0; i < BOARD_CHANNELS; i++) {
        int got = (int)(v[i] * 1000u + mv[i]);
        if (got < wiper_mv(i) - 4 || got > wiper_mv(i) + 4) {
            return false;
        }
    }
    return true;
}

/* What the console said calibration found for a fader. */
static bool cal_said(const char *name, unsigned *lo, unsigned *hi, bool *raises)
{
    char want[48];
    snprintf(want, sizeof want, "fader %s calibrated: stops at ", name);
    const char *found = strstr(sim.text + sim.mark, want);
    if (!found || sscanf(found + strlen(want), "%u and %u", lo, hi) != 2) {
        return false;
    }
    const char *end = strchr(found, '\r');
    const char *way = strstr(found, "forward raises the reading");
    *raises = way != NULL && end != NULL && way < end;
    return true;
}

/* A line of the console's "show": a setting and its value. */
static bool setting_said(const char *name, long value)
{
    char want[48];
    snprintf(want, sizeof want, "  %-12s %ld\r\n", name, value);
    return said(want);
}

/* And a fader's: true if its line ends with this. */
static bool fader_said(const char *name, const char *ending)
{
    char want[48];
    snprintf(want, sizeof want, "  fader %s      stops ", name);
    const char *found = strstr(sim.text + sim.mark, want);
    const char *end = found ? strstr(found, "\r\n") : NULL;
    size_t n = strlen(ending);
    return end != NULL && (size_t)(end - found) >= n && memcmp(end - n, ending, n) == 0;
}

/* Where a fader really is, as the level a perfect calibration would give it. */
static float level_of(int b)
{
    float lo = STOP_LO + CAL_MARGIN, hi = STOP_HI - CAL_MARGIN;
    float level = (sim.plant[b].pos - lo) / (hi - lo) * 1000.0f;
    level = level < 0.0f ? 0.0f : (level > 1000.0f ? 1000.0f : level);
    return sim.flipped[b] ? 1000.0f - level : level;
}

static bool at_level(int b, float want)
{
    return fabsf(level_of(b) - want) <= 8.0f;
}

static bool app_got(const char *needle)
{
    return strstr(sim.app_out + sim.app_mark, needle) != NULL;
}

static unsigned app_got_count(const char *needle)
{
    unsigned n = 0;
    for (const char *q = strstr(sim.app_out + sim.app_mark, needle); q; q = strstr(q + 1, needle)) {
        n++;
    }
    return n;
}

static void app_forget(void)
{
    sim.app_mark = sim.app_out_len;
}

/* The level in the last POS the board sent for a channel, or -1. */
static int last_pos(int channel)
{
    char want[16];
    snprintf(want, sizeof want, "POS,%d,", channel);
    int level = -1;
    for (const char *q = strstr(sim.app_out + sim.app_mark, want); q; q = strstr(q + 1, want)) {
        level = atoi(q + strlen(want));
    }
    return level;
}

/* The checksum of docs/protocol.md, worked out here and not by fr_core, which
 * is code under test. */
static unsigned crc_of(const char *body)
{
    unsigned crc = 0xFFFF;
    for (const char *q = body; *q; q++) {
        crc ^= (unsigned)(unsigned char)*q << 8;
        for (int bit = 0; bit < 8; bit++) {
            crc = (crc & 0x8000u) ? ((crc << 1) ^ 0x1021u) & 0xFFFFu : (crc << 1) & 0xFFFFu;
        }
    }
    return crc;
}

/* A message as it goes over the wire. */
static const char *framed(const char *body)
{
    static char line[200];
    snprintf(line, sizeof line, "%s*%04X\n", body, crc_of(body));
    return line;
}

/* The app sends these bytes as they are. */
static void app_raw(const char *bytes)
{
    size_t n = strlen(bytes);
    if (sim.app_in_len + n < sizeof sim.app_in) {
        memcpy(sim.app_in + sim.app_in_len, bytes, n);
        sim.app_in_len += n;
    }
}

static void app_says(const char *body)
{
    app_raw(framed(body));
}

static void app_level(int channel, int level)
{
    char body[32];
    snprintf(body, sizeof body, "LVL,%d,%d", channel, level);
    app_says(body);
}

static void type(const char *keys)
{
    size_t n = strlen(sim.keys);
    if (n + strlen(keys) < sizeof sim.keys) {
        strcpy(sim.keys + n, keys);
    }
}

/* A program opens a port. Whatever the program before it left unread is
 * still in the board's buffer until the firmware throws it away. */
static void console_opens(void)
{
    sim.port_open = true;
    sim.console_stale = true;
}

static void app_opens(void)
{
    sim.app_open = true;
    sim.app_stale = true;
}

/* The app as it starts: the handshake, then what is on each channel. */
static void app_connects(const char *const slots[5])
{
    app_opens();
    sim.app_pings = true;
    app_says("HELLO,4");
    for (int i = 0; i < 5; i++) {
        app_says(slots[i]);
    }
}

static void finger(int b, bool on)
{
    sim.finger[b] = on;
    sim.touch_count[b] = on ? 1700 : 2100;
    sim.plant[b].held = on;
    if (!on) {
        sim.finger_off_ms[b] = sim.t_ms;
    }
}

static void plug_display(int d)
{
    sim.oled_present |= (uint8_t)(1u << d);
    memset(&sim.oled[d], 0, sizeof sim.oled[d]);
    memset(sim.oled[d].fb, 0xAA, sizeof sim.oled[d].fb); /* a display's memory holds noise at power-on */
}

/* True if a display shows these pages of this picture. offset is where the
 * panel's 128 columns sit in the controller's memory. */
static bool picture_shown(int d, const fr_display_view_t *v, uint8_t pages, int offset)
{
    for (uint8_t page = 0; page < FR_DISPLAY_PAGES; page++) {
        uint8_t want[FR_DISPLAY_WIDTH];
        fr_display_render_page(v, page, want);
        if (((pages >> page) & 1u) && memcmp(sim.oled[d].fb[page] + offset, want, sizeof want) != 0) {
            return false;
        }
    }
    return true;
}

#define ALL_BUT_METER 0x7Fu

static fr_display_view_t label_of(const char *name, uint16_t level)
{
    fr_display_view_t v = {.view = FR_VIEW_LABEL, .name = name, .text = "", .alert = "", .level = level};
    return v;
}

/* True if a display is bright and shows a label with this name and level. */
static bool label_shown(int d, const char *name, uint16_t level, int offset)
{
    fr_display_view_t v = label_of(name, level);
    return sim.oled[d].on && sim.oled[d].contrast == FR_DISPLAY_CONTRAST_FULL &&
           picture_shown(d, &v, ALL_BUT_METER, offset);
}

/* True if a display is lit, dimmed, and shows this notice and nothing else:
 * what it shows when the app has nothing for it. The five are three places
 * apart in where a picture drifts to, and all move once a minute. */
static bool notice_shown(int d, fr_notice_t notice, const char *alert, uint32_t minute, int offset)
{
    fr_display_view_t v = {.view = FR_VIEW_LABEL_DIM, .notice = notice, .name = "", .text = "", .alert = alert};
    if (notice == FR_NOTICE_NO_APP || notice == FR_NOTICE_EMPTY) {
        /* The scene moves on every 80 ms, and may be half sent. Some step of
         * the last few is on every page. */
        uint8_t pages = 0;
        for (uint32_t back = 0; back < 3; back++) {
            v.step = (uint16_t)(sim.chip_ms / FR_DISPLAY_STEP_MS - back);
            v.place = (uint8_t)d;
            for (uint8_t page = 0; page < FR_DISPLAY_PAGES; page++) {
                pages |= picture_shown(d, &v, (uint8_t)(1u << page), offset) ? (uint8_t)(1u << page) : 0;
            }
        }
        return sim.oled[d].on && sim.oled[d].contrast == FR_DISPLAY_CONTRAST_DIM && pages == 0xFF;
    }
    v.drift = (uint8_t)((minute + 3u * (unsigned)d) % FR_DISPLAY_DRIFTS);
    return sim.oled[d].on && sim.oled[d].contrast == FR_DISPLAY_CONTRAST_DIM && picture_shown(d, &v, 0xFF, offset);
}

/* How many columns of a display's page have anything lit. */
static int columns_lit(int d, int page, int offset)
{
    int n = 0;
    for (int x = 0; x < FR_DISPLAY_WIDTH; x++) {
        n += sim.oled[d].fb[page][offset + x] != 0;
    }
    return n;
}

/* ---- The world, a millisecond at a time ---- */

static int noise(void)
{
    noise_state = noise_state * 1664525u + 1013904223u;
    return (int)((noise_state >> 16) % 5u) - 2; /* -2 to +2 counts */
}

static uint16_t to_raw(uint32_t pin_mv)
{
    uint32_t raw = (pin_mv * 4095u + sim.vdda_mv / 2u) / sim.vdda_mv;
    return (uint16_t)(raw > 4095u ? 4095u : raw);
}

/* What the 12 V rail really has on it. */
static uint16_t rail_mv(void)
{
    if (sim.barrel_mv >= 8000) {
        return (uint16_t)(sim.barrel_mv - 400);
    }
    if (sim.boost && sim.t_ms - sim.boost_changed_ms >= 40) {
        return 12500; /* soft-start is 38 to 71 ms */
    }
    return 0;
}

static void plant_step(plant_t *p, float volts_of_nine)
{
    float want = 0.0f;
    if (fabsf(volts_of_nine) >= 0.08f) { /* below this it hums and stays put */
        want = volts_of_nine * (float)p->wired * FULL_SPEED;
    }
    /* It takes a moment to get going, and friction stops it quickly. */
    p->vel += (want - p->vel) * (want != 0.0f ? 0.001f / 0.015f : 0.001f / 0.004f);
    if (p->held) {
        p->vel = 0.0f;
        return;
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

/* A DRV8870's two inputs as a drive: + forward, - reverse, 0 off or braking.
 * False for anything but one input held high and the other pulsed, both low,
 * or both high: one low and one pulsed would let the motor coast between
 * pulses, which is not what the firmware means to do. */
static bool decode(uint16_t in1, uint16_t in2, float *duty)
{
    *duty = 0.0f;
    if (in1 == 0 && in2 == 0) {
        return true;
    }
    if (in1 == BOARD_PWM_TOP && in2 <= BOARD_PWM_TOP) {
        *duty = (float)(BOARD_PWM_TOP - in2) / (float)BOARD_PWM_TOP;
        return true;
    }
    if (in2 == BOARD_PWM_TOP && in1 <= BOARD_PWM_TOP) {
        *duty = -(float)(BOARD_PWM_TOP - in1) / (float)BOARD_PWM_TOP;
        return true;
    }
    return false;
}

static float level_of(int b);

/* The console's click, held to its bound from what is on the pins
 * (fr_motion.h). A drive that begins on a fader whose lever was last read
 * with a finger on it is a click's pulse: the firmware knows of that finger,
 * and gives such a fader nothing else. Every one of them, in every start:
 *   - lasts 50 ms at most;
 *   - begins with that motor off for 50 ms at least since anything drove it,
 *     and for four times as long as its last pulse lasted;
 *   - begins with a reading of that lever taken since any motor was driven:
 *     the finger is known to be there now, not from before the last pulse. */
static void hold_click(int i, float duty)
{
    bool on = duty != 0.0f;

    if (on && !sim.burst[i].on) {
        sim.burst[i].began = sim.chip_ms;
        sim.burst[i].click = sim.read_finger[i];
        if (sim.burst[i].click) {
            uint32_t off = sim.burst[i].driven ? sim.chip_ms - sim.burst[i].last_ms - 1u : UINT32_MAX;
            uint32_t need = FR_CLICK_REST_TIMES * sim.burst[i].pulse_ms;
            need = need < FR_CLICK_GAP_MIN ? FR_CLICK_GAP_MIN : need;
            checks++;
            if (off < need) {
                FAIL("fader %d given a pulse %u ms after its motor was last driven; %u needed", i + 1, (unsigned)off,
                     (unsigned)need);
            }
            checks++;
            if (sim.ever_driven && sim.touch_readings[i] == sim.readings_at_drive[i]) {
                FAIL("fader %d given a pulse with no reading of its lever since a motor was last driven", i + 1);
            }
            if (sim.pulses < (int)(sizeof sim.pulse / sizeof sim.pulse[0])) {
                sim.pulse[sim.pulses].fader = i;
                sim.pulse[sim.pulses].lasted = 0;
                sim.pulse[sim.pulses].level = level_of(i);
                sim.pulse[sim.pulses].duty = duty;
                sim.pulse[sim.pulses].push = duty * (float)sim.plant[i].wired;
                sim.pulse[sim.pulses].going = sim.plant[i].pos - sim.pos_was[i];
                sim.pulses++;
            }
        }
    }
    if (on && sim.burst[i].click) {
        checks++;
        if (sim.chip_ms - sim.burst[i].began + 1u > FR_CLICK_MS_MAX) {
            FAIL("fader %d's pulse has lasted %u ms", i + 1, (unsigned)(sim.chip_ms - sim.burst[i].began + 1u));
        }
    }
    if (!on && sim.burst[i].on && sim.burst[i].click) {
        sim.burst[i].pulse_ms = sim.chip_ms - sim.burst[i].began;
        for (int k = sim.pulses - 1; k >= 0; k--) {
            if (sim.pulse[k].fader == i) {
                sim.pulse[k].lasted = sim.burst[i].pulse_ms;
                break;
            }
        }
    }
    if (on) {
        sim.burst[i].driven = true;
        sim.burst[i].last_ms = sim.chip_ms;
    }
    sim.burst[i].on = on;
    sim.pos_was[i] = sim.plant[i].pos;
}

/* What the tick decided goes onto the pins, and is held to the board's rules. */
static void apply(const board_drive_t *d)
{
    uint16_t rail_before = rail_mv();

    /* The one thing that can damage the board: the boost enabled with the
     * jack in the band. And never on readings that did not arrive. */
    if (d->boost) {
        checks++;
        if (sim.adc_dead || fr_power_barrel(sim.barrel_mv) == FR_BARREL_BAND) {
            FAIL("boost enabled with the barrel at %u mV%s", (unsigned)sim.barrel_mv,
                 sim.adc_dead ? " and the converter dead" : "");
        }
    }
    if (d->boost != sim.boost) {
        if (d->boost) {
            sim.boost_rises++;
            /* Drivers low and LEDs off for 2 ms before an enable that starts
             * the boost. With a good barrel supply the enable changes nothing. */
            checks++;
            if (sim.barrel_mv < 8000 && sim.t_ms - sim.loads_ms < 2) {
                FAIL("boost enabled %u ms after a driver input or an LED was on", (unsigned)(sim.t_ms - sim.loads_ms));
            }
        }
        sim.boost = d->boost;
        sim.boost_changed_ms = sim.t_ms;
    }

    uint16_t rail = rail_mv() < rail_before ? rail_mv() : rail_before;
    int movers = 0;
    sim.any_input = false;
    for (int i = 0; i < BOARD_CHANNELS; i++) {
        float duty;
        checks++;
        if (!decode(d->in1[i], d->in2[i], &duty)) {
            FAIL("fader %d's driver inputs are %u and %u of %u", i + 1, (unsigned)d->in1[i], (unsigned)d->in2[i],
                 (unsigned)BOARD_PWM_TOP);
        }
        if (d->in1[i] != 0 || d->in2[i] != 0) {
            sim.any_input = true;
        }
        float volts = fabsf(duty) * (float)rail;
        if (duty != 0.0f) {
            movers++;
            sim.ever_driven = true;
            sim.driven_count[i]++;
            sim.driven_total++;
            if (fabsf(duty) > sim.duty_max) {
                sim.duty_max = fabsf(duty);
            }
            /* No drive without motor power, or on readings that did not
             * arrive, or from a supply over 16 V; and never over 9 V. */
            checks++;
            if (rail == 0 || sim.adc_dead || sim.barrel_mv > 16000) {
                FAIL("fader %d driven with the rail at %u mV, the barrel at %u mV%s", i + 1, (unsigned)rail,
                     (unsigned)sim.barrel_mv, sim.adc_dead ? ", the converter dead" : "");
            } else if (volts > 9040.0f) {
                FAIL("fader %d's motor given %.0f mV", i + 1, (double)volts);
            }
        }
        hold_click(i, duty);
        plant_step(&sim.plant[i], duty * (float)rail / 9000.0f);
    }
    /* One fader at a time on USB. */
    checks++;
    if (movers > (sim.barrel_mv >= 8000 ? 5 : 1)) {
        FAIL("%d faders driven at once with the barrel at %u mV", movers, (unsigned)sim.barrel_mv);
    }
    if (movers > sim.most_movers) {
        sim.most_movers = movers;
    }

    sim.leds_enabled = d->leds;
    bool lit = false;
    for (int i = 0; i < BOARD_CHANNELS; i++) {
        lit = lit || (d->leds && sim.led_level[i] != 0);
    }
    if (sim.any_input || lit) {
        sim.loads_ms = sim.t_ms;
    }
    if (sim.any_input) {
        sim.driven_chip_ms = sim.chip_ms;
        memcpy(sim.readings_at_drive, sim.touch_readings, sizeof sim.readings_at_drive);
    }
    fr_touch_gate_tick(&sim.gate, sim.any_input, sim.chip_ms);
}

/* The chip's tick interrupt. */
static void control(void)
{
    board_sample_t s;
    board_drive_t d;

    memset(&s, 0, sizeof s);
    memset(&d, 0, sizeof d);
    if (!sim.adc_dead) {
        s.ok = true;
        for (int i = 0; i < BOARD_CHANNELS; i++) {
            /* The pot is fed from the supply the converter measures against:
             * its reading does not move with that supply. */
            int reading = (int)(sim.plant[on_header(i)].pos + 0.5f) + noise();
            s.wiper[i] = (uint16_t)(reading < 0 ? 0 : (reading > 4095 ? 4095 : reading));
        }
        s.barrel = to_raw(sim.barrel_mv / 5u);
        s.cc = to_raw(sim.cc_pin_mv);
        if ((sim.ticks & 7u) == 0) {
            s.vrefint = (uint16_t)((VREFINT_CAL * 3300u + sim.vdda_mv / 2u) / sim.vdda_mv);
        }
    }
    sim.ticks++;
    board_control_tick(&s, &d);
    apply(&d);
}

/* The world moves on a millisecond. chip: the chip is running, so its tick
 * comes too; false while it is stopped writing its flash. */
static void advance(bool chip)
{
    checks++;
    if (sim.locked) {
        FAIL("a millisecond went by with the interrupts held off");
    }
    sim.t_ms++;
    script(sim.t_ms);
    if (sim.app_pings && sim.t_ms % 2000u == 777u) {
        app_says("PING");
    }
    if (chip && !sim.tick_stopped) {
        sim.chip_ms++;
        if (sim.control_on) {
            control();
        }
    } else {
        /* The timers go on with what they were last given. */
        for (int i = 0; i < BOARD_CHANNELS; i++) {
            plant_step(&sim.plant[i], 0.0f);
        }
    }
    for (int d = 0; d < BOARD_CHANNELS; d++) {
        if (((sim.oled_present >> d) & 1u) && sim.oled[d].on && sim.oled[d].written != 0xFF) {
            sim.oled[d].noise_lit_ms++;
        }
    }
    /* The watchdog bites at 200 ms at the earliest: the chip resets. */
    if (sim.t_ms - sim.last_feed_ms >= 200u) {
        sim.starved = true;
        longjmp(finished, 1);
    }
    if (sim.t_ms >= end_ms) {
        longjmp(finished, 1);
    }
}

/* One pass of the program's main loop. Time moves on a millisecond every
 * third pass, and now and then by three at once, as a slow pass would. The PC
 * takes one 64-byte packet of console text a pass. */
static void pass(void)
{
    sim.queued -= sim.queued < 64 ? sim.queued : 64;

    sim.pass++;
    uint32_t step = sim.pass % 3 == 0 ? (sim.pass % 1999 == 0 ? 3u : 1u) : 0u;
    for (uint32_t i = 0; i < step; i++) {
        advance(true);
    }
}

/* ---- board.h ---------------------------------------------------------------------- */

uint8_t board_init(void)
{
    script(0);
    return sim.init_errors;
}

/* The program asks the time once a pass, so this is what moves the model on. */
uint32_t board_millis(void)
{
    pass();
    return sim.chip_ms;
}

void board_delay_ms(uint32_t ms)
{
    for (uint32_t i = 0; i < ms; i++) {
        advance(true);
    }
}

void board_usb_detach(void)
{
}

uint8_t board_reset_cause(void)
{
    return BOARD_RESET_POWER_ON;
}

void board_uid(uint32_t uid[3])
{
    uid[0] = 0x01234567u;
    uid[1] = 0x89ABCDEFu;
    uid[2] = 0x00C0FFEEu;
}

void board_enter_loader(void)
{
    sim.loader_entered = true;
    sim.boost_at_loader = sim.boost;
    sim.loader_ms = sim.t_ms;
    longjmp(finished, 1); /* on the board this is a reset: the program is over */
}

void board_firmware_well(void)
{
    sim.well_calls++;
    sim.well_ms = sim.t_ms;
}

void board_enter_chip_loader(void)
{
    sim.chip_loader_entered = true;
    sim.boost_at_loader = sim.boost;
    sim.loader_ms = sim.t_ms;
    longjmp(finished, 1);
}

void board_watchdog_feed(void)
{
    /* Fed only by code that has seen the control tick run since the last time. */
    checks++;
    if (sim.ticks == sim.ticks_at_feed && sim.control_on) {
        FAIL("the watchdog was fed with no control tick since the last time");
    }
    sim.ticks_at_feed = sim.ticks;
    sim.last_feed_ms = sim.t_ms;
}

void board_led_link(bool on)
{
    if (on != sim.led_link) {
        sim.link_changes++;
    }
    sim.led_link = on;
}

void board_led_fault(bool on)
{
    sim.led_fault = on;
}

uint32_t board_lock(void)
{
    return (uint32_t)sim.locked++;
}

void board_unlock(uint32_t key)
{
    sim.locked = (int)key;
}

void board_control_start(void)
{
    sim.control_on = true;
}

uint32_t board_control_ticks(void)
{
    return sim.ticks;
}

uint32_t board_control_longest_us(void)
{
    return 123;
}

uint32_t board_lock_longest_us(void)
{
    return 4;
}

uint16_t board_vdda_mv(uint16_t vrefint_raw)
{
    return fr_vdda_mv(vrefint_raw, VREFINT_CAL);
}

uint16_t board_ilim_set(uint16_t ma, uint16_t vdda_mv)
{
    sim.ilim_code = fr_ilim_code(ma, vdda_mv);
    return fr_ilim_clamp(ma);
}

uint8_t board_buttons(void)
{
    return sim.buttons;
}

void board_button_led(uint8_t channel, uint8_t sixtyfourths)
{
    checks++;
    if (channel >= BOARD_CHANNELS || sixtyfourths > 64) {
        FAIL("button LED %u set to %u", (unsigned)channel, (unsigned)sixtyfourths);
        return;
    }
    sim.led_level[channel] = sixtyfourths;
}

/* The levers are read as board.c reads them: in three runs, each started only
 * when fr_touch_gate.h allows and thrown away if a motor started during it. */
void board_touch_spy(int8_t channel)
{
    sim.spy = channel + 1;
}

uint32_t board_touch_spied(uint16_t *count)
{
    *count = sim.spy ? sim.touch_count[on_header(sim.spy - 1)] : 0;
    return sim.spy_readings;
}

void board_touch_task(uint32_t now_ms)
{
    static const int8_t runs[3][2] = {{0, 3}, {1, 4}, {2, -1}};
    (void)now_ms;

    if (sim.spy_running) {
        if (sim.spy && sim.gate.busy && sim.chip_ms - sim.touch_since < 3) {
            return;
        }
        sim.spy_readings += sim.spy && sim.gate.busy ? 1u : 0u;
        sim.spy_running = false;
        sim.touch_since = sim.chip_ms;
        return;
    }
    if (!sim.touch_running && sim.spy && sim.gate.busy && sim.chip_ms - sim.touch_since >= 2) {
        sim.spy_running = true;
        sim.touch_since = sim.chip_ms;
        return;
    }

    if (!sim.touch_running) {
        if (sim.chip_ms - sim.touch_since < 2 || !fr_touch_gate_begin(&sim.gate, sim.chip_ms)) {
            return;
        }
        sim.touch_running = true;
        sim.touch_since = sim.chip_ms;
        return;
    }
    bool clean = fr_touch_gate_clean(&sim.gate);
    if (clean && sim.chip_ms - sim.touch_since < (sim.touch_run_ms ? sim.touch_run_ms : 3u)) {
        return; /* a run takes a few milliseconds */
    }
    if (clean) {
        /* The rule itself, from what the pins were given: nothing driven
         * during the run or in the 5 ms before it. */
        checks++;
        if (sim.ever_driven && (int32_t)(sim.touch_since - sim.driven_chip_ms) < 5) {
            FAIL("a touch reading was taken %d ms after a driver input was last on",
                 (int)(int32_t)(sim.touch_since - sim.driven_chip_ms));
        }
        for (int k = 0; k < 2; k++) {
            int ch = runs[sim.touch_run][k];
            if (ch >= 0) {
                sim.touch_read[ch] = sim.touch_count[on_header(ch)];
                sim.read_finger[on_header(ch)] = sim.finger[on_header(ch)];
                sim.touch_readings[ch]++;
            }
        }
        sim.touch_run = (uint8_t)((sim.touch_run + 1) % 3);
    }
    sim.touch_running = false;
    sim.touch_since = sim.chip_ms;
}

uint16_t board_touch_count(uint8_t channel)
{
    return channel < BOARD_CHANNELS ? sim.touch_read[channel] : 0;
}

uint32_t board_touch_readings(uint8_t channel)
{
    return channel < BOARD_CHANNELS ? sim.touch_readings[channel] : 0;
}

/* One command byte, as an SH1106 or an SSD1306 takes it. */
static void oled_command(oled_t *o, uint8_t byte)
{
    if (o->arg_for != 0) {
        if (o->arg_for == 0x81) {
            o->contrast = byte;
        } else if (o->arg_for == 0xA8) {
            /* Only the start-up commands set the row count. */
            o->inits++;
            o->written = 0;
            o->charge_pump = false;
        } else if (o->arg_for == 0x8D) {
            o->charge_pump = true;
        }
        o->arg_for = 0;
        return;
    }
    switch (byte) {
    case 0x81: case 0xA8: case 0xD3: case 0xD5: case 0xD9: case 0xDA: case 0xDB: case 0x8D: case 0x20: case 0xAD:
        o->arg_for = byte;
        break;
    case 0xAE:
        o->on = false;
        break;
    case 0xAF:
        o->on = true;
        break;
    default:
        if (byte >= 0xB0 && byte <= 0xB7) {
            o->page = (uint8_t)(byte & 7u);
        } else if (byte <= 0x0F) {
            o->col = (uint8_t)((o->col & 0xF0u) | byte);
            o->col_start = o->col;
        } else if (byte <= 0x1F) {
            o->col = (uint8_t)((o->col & 0x0Fu) | ((byte & 0x0Fu) << 4));
            o->col_start = o->col;
        }
        break; /* the rest change nothing that is looked at here */
    }
}

uint8_t board_oled_write(uint8_t address, uint8_t control, const uint8_t *const data[BOARD_CHANNELS], size_t n)
{
    checks++;
    if (address != 0x3C || (control != 0x00 && control != 0x40) || n == 0 || n > FR_DISPLAY_WIDTH) {
        FAIL("a display write to address %02X, control %02X, %u bytes", (unsigned)address, (unsigned)control,
             (unsigned)n);
        return 0;
    }
    for (int d = 0; d < BOARD_CHANNELS; d++) {
        checks++;
        if (data[d] == NULL) {
            FAIL("a display write with nothing for display %d", d + 1);
            return 0;
        }
        if (!((sim.oled_present >> d) & 1u)) {
            continue;
        }
        oled_t *o = &sim.oled[d];
        for (size_t i = 0; i < n; i++) {
            if (control == 0x00) {
                oled_command(o, data[d][i]);
            } else if (o->col < 132) {
                o->fb[o->page][o->col++] = data[d][i];
            }
        }
        if (control == 0x40 && n == FR_DISPLAY_WIDTH) {
            o->written |= (uint8_t)(1u << o->page);
        }
    }
    /* About 45 microseconds a byte, during which the tick goes on. */
    sim.i2c_us += (uint32_t)(n + 2u) * 45u;
    while (sim.i2c_us >= 1000u) {
        sim.i2c_us -= 1000u;
        advance(true);
    }
    return sim.oled_present;
}

void board_store_read(uint8_t bytes[BOARD_STORE_BYTES])
{
    memcpy(bytes, sim.store, BOARD_STORE_BYTES);
}

bool board_store_write(const uint8_t bytes[BOARD_STORE_BYTES])
{
    /* The chip stands still for the erase: no tick, and the timers go on
     * with whatever they were last given. That has to be nothing. */
    checks++;
    if (sim.any_input) {
        FAIL("the settings were written with a motor driven");
    }
    sim.last_feed_ms = sim.t_ms; /* board.c feeds the watchdog around the erase */
    for (int i = 0; i < 45; i++) {
        advance(false);
    }
    sim.last_feed_ms = sim.t_ms;
    memcpy(sim.store, bytes, BOARD_STORE_BYTES);
    sim.store_writes++;
    return true;
}

/* ---- usb.h ------------------------------------------------------------------------ */

void usb_start(void)
{
    sim.usb_started = true;
}

void usb_task(void)
{
}

bool usb_serial_open(usb_port_t port)
{
    return port == USB_PORT_APP ? sim.app_open : sim.port_open;
}

/* Board channel for a protocol channel: 0 is the master, which the board counts last. */
static int to_board(int protocol_channel)
{
    return (protocol_channel + 4) % 5;
}

bool usb_serial_write(usb_port_t port, const char *text, size_t len)
{
    if (port == USB_PORT_APP ? sim.app_open && sim.app_stale : sim.port_open && sim.console_stale) {
        sim.stale_writes++;
    }
    if (port == USB_PORT_APP) {
        if (!sim.app_open || sim.app_stalled || sim.app_out_len + len + 1 > sizeof sim.app_out) {
            return false;
        }
        /* The device owns touch: a position is sent only for a fader with a
         * finger on it, or one just let go (docs/protocol.md, POS). */
        int channel;
        char start[8] = {0};
        memcpy(start, text, len < sizeof start - 1 ? len : sizeof start - 1);
        if (sscanf(start, "POS,%d,", &channel) == 1 && channel >= 0 && channel < 5) {
            int b = to_board(channel);
            checks++;
            if (!sim.finger[b] && sim.t_ms - sim.finger_off_ms[b] > 150u) {
                FAIL("a position was sent for channel %d with no finger on its fader", channel);
            }
        }
        memcpy(sim.app_out + sim.app_out_len, text, len);
        sim.app_out_len += len;
        sim.app_out[sim.app_out_len] = '\0';
        return true;
    }
    if (!sim.port_open) {
        return false;
    }
    if (sim.queued + len > USB_SERIAL_BUFFER) {
        sim.refused++;
        return false;
    }
    sim.queued += len;
    if (sim.queued > sim.queued_max) {
        sim.queued_max = sim.queued;
    }
    if (sim.text_len + len + 1 < sizeof sim.text) {
        memcpy(sim.text + sim.text_len, text, len);
        sim.text_len += len;
        sim.text[sim.text_len] = '\0';
    }
    if (verbose) {
        fwrite(text, 1, len, stdout);
    }
    return true;
}

int usb_serial_read(usb_port_t port)
{
    if (port == USB_PORT_APP) {
        if (!sim.app_open || sim.app_in_len == 0) {
            return -1;
        }
        int byte = (unsigned char)sim.app_in[0];
        sim.app_in_len--;
        memmove(sim.app_in, sim.app_in + 1, sim.app_in_len);
        return byte;
    }
    if (!sim.port_open || sim.keys[0] == '\0') {
        return -1;
    }
    int key = sim.keys[0];
    memmove(sim.keys, sim.keys + 1, strlen(sim.keys));
    return key;
}

void usb_serial_discard(usb_port_t port)
{
    if (port == USB_PORT_APP) {
        sim.app_stale = false;
    } else {
        sim.console_stale = false;
        sim.queued = 0;
    }
}

size_t usb_serial_room(usb_port_t port)
{
    if (!usb_serial_open(port) || (port == USB_PORT_APP && sim.app_stalled)) {
        return 0;
    }
    return port == USB_PORT_APP && sim.app_room != 0 ? sim.app_room : USB_SERIAL_BUFFER;
}

bool usb_midi_ready(void)
{
    return !sim.midi_unmounted;
}

size_t usb_midi_write(const uint8_t *bytes, size_t len)
{
    size_t n = len < sim.midi_room ? len : sim.midi_room;
    CHECK(!sim.midi_unmounted && sim.midi_out_len + n <= sizeof sim.midi_out);
    memcpy(sim.midi_out + sim.midi_out_len, bytes, n);
    sim.midi_out_len += n;
    sim.midi_room -= n;
    return n;
}

size_t usb_midi_read(uint8_t *bytes, size_t max)
{
    size_t n = max < sim.midi_in_len ? max : sim.midi_in_len;
    memcpy(bytes, sim.midi_in, n);
    sim.midi_in_len -= n;
    memmove(sim.midi_in, sim.midi_in + n, sim.midi_in_len);
    return n;
}

/* A music program sends `count` bytes: `first`, then one more each time, all
 * of them data bytes. */
static void program_sends(uint8_t first, size_t count)
{
    for (size_t i = 0; i < count && sim.midi_in_len < sizeof sim.midi_in; i++) {
        sim.midi_in[sim.midi_in_len++] = (uint8_t)((first + i) & 0x7Fu);
    }
}

/* The bytes of every MIDI line the app got since app_forget, in order: true
 * if they are `count` bytes that program_sends(first, count) sent. */
static bool app_got_midi(uint8_t first, size_t count)
{
    size_t n = 0;
    for (const char *q = strstr(sim.app_out + sim.app_mark, "MIDI,"); q; q = strstr(q + 1, "MIDI,")) {
        unsigned byte;
        for (const char *h = q + 5; sscanf(h, "%2X", &byte) == 1 && *h != '*'; h += 2, n++) {
            if (byte != ((first + n) & 0x7Fu)) {
                return false;
            }
        }
    }
    return n == count;
}

/* ---- Start 1: power and the link, with no fader calibrated ------------------------- */

#define HELLO_ANSWER framed("HELLO,4,0.5.0,5")

static void faders_at(float a, float b, float c, float d, float e)
{
    const float at[BOARD_CHANNELS] = {a, b, c, d, e};
    for (int i = 0; i < BOARD_CHANNELS; i++) {
        sim.plant[i].pos = at[i];
        sim.plant[i].wired = (i == 1 || i == 4) ? -1 : 1; /* two of the five have their motor plug the other way round */
        sim.touch_count[i] = 2100;
    }
}

/* The script of the bring-up firmware's test, which this firmware has to pass
 * unchanged in what it does: every power rule, the two serial ports, the
 * link. Nothing has been calibrated, so through all of it no motor may move. */
static void script_power(uint32_t t)
{
    static const char *const slots[5] = {"SLOT,0,1,800,0,1,Speakers", "SLOT,1,1,500,0,0,Firefox", "SLOT,2,1,250,1,0,Discord",
                                         "SLOT,3,0,0,0,0,", "SLOT,4,0,0,0,0,"};
    switch (t) {
    case 0: /* a 3 A port, nothing in the barrel jack, five faders at five heights */
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(100, 683, 1365, 2048, 2730);
        sim.touch_count[0] = 2101;
        sim.touch_count[1] = 2102;
        sim.touch_count[2] = 2103;
        sim.touch_count[3] = 2104;
        sim.touch_count[4] = 0; /* the master's lever gives no reading */
        break;
    case 300:
        console_opens();
        break;
    case 320:
        CHECK(said("faderunner board, firmware 0.5.0. Last reset by power-up."));
        CHECK(said("Chip 0123456789ABCDEF00C0FFEE. Type a command and press Enter; ? lists them."));
        CHECK(said("This is the console. The Windows app uses the board's other serial port."));
        CHECK(said("boost off, for the first second"));
        sim.link_changes = 0;
        break;
    case 999:
        CHECK(!sim.boost && sim.boost_rises == 0); /* rule: wait 1 s */
        CHECK(!sim.led_fault);
        forget();
        break;
    case 1030:
        CHECK(sim.boost && sim.boost_rises == 1);
        CHECK(sim.boost_changed_ms >= 1002 && sim.boost_changed_ms <= 1025);
        CHECK(said("*    1.0"));
        CHECK(said("boost ON, 12 V pad should read 12.2 to 12.8 V"));
        break;
    case 2500:
        CHECK(said("port offers 3 A (PC5 0.840 V)  barrel 0.30 V, nothing plugged in"));
        CHECK(said("3.3 V analog 3.300 V   VREF pad should read 0.300 V (limit 0.30 A)"));
        CHECK(wipers_said());
        CHECK(said("fader    1 ----    0   2 ----    0   3 ----    0   4 ----    0   M ----    0"));
        CHECK(said("touch    1  2101   2  2102   3  2103   4  2104   M     0"));
        CHECK(said("buttons  1 up  2 up  3 up  4 up  M up   displays -----"));
        CHECK(said("app      not connected   lines taken 0, refused 0, answers not sent 0"));
        CHECK(said("control  123 of each 1000 us at most; interrupts held off 4 us at most"));
        CHECK(!said("FAULT"));
        CHECK(sim.ilim_code == 1117); /* 0.900 V on PA4 */
        CHECK(sim.link_changes >= 3); /* a terminal on the console is not the app: LINK blinks */
        CHECK(!sim.led_fault);
        CHECK(sim.touch_readings[0] > 20 && sim.touch_readings[4] > 20);
        break;

    case 3000: /* a 5 V adapter goes into the barrel jack */
        sim.barrel_mv = 5000;
        forget();
        break;
    case 3003:
        CHECK(!sim.boost); /* rule: off while the barrel reads 2.5 to 8 V */
        CHECK(sim.boost_changed_ms >= 3000 && sim.boost_changed_ms <= 3002);
        break;
    case 3400:
        CHECK(!sim.boost && sim.led_fault);
        CHECK(said("barrel 5.00 V, between 2.5 and 8 V"));
        CHECK(said("boost off, the barrel jack reads 2.5 to 8 V or just did"));
        CHECK(said("FAULT: wrong supply in the barrel jack, 2.5 to 8 V;"));
        break;
    case 5000: /* and comes out */
        CHECK(!sim.boost && sim.boost_rises == 1);
        sim.barrel_mv = 300;
        break;
    case 5095:
        CHECK(!sim.boost);
        break;
    case 5125:
        CHECK(sim.boost && sim.boost_rises == 2);
        CHECK(!sim.led_fault);
        break;

    case 7000: /* the 12 V supply goes in */
        sim.barrel_mv = 12100;
        forget();
        break;
    case 7200:
        CHECK(sim.boost); /* enabled, so the boost takes over if the supply dies */
        CHECK(said("barrel 12.10 V, good"));
        CHECK(said("boost ON but held off by the barrel supply, 12 V pad should read 0.4 V under it"));
        CHECK(!sim.led_fault);
        break;
    case 8000: /* and is pulled out, falling through the band */
        sim.barrel_mv = 6000;
        break;
    case 8001:
        sim.barrel_mv = 3000;
        break;
    case 8002:
        sim.barrel_mv = 300;
        break;
    case 8004:
        CHECK(!sim.boost);
        break;
    case 8095:
        CHECK(!sim.boost);
        break;
    case 8130:
        CHECK(sim.boost); /* bench.md: back within a second */
        break;

    case 9000: /* the 3.3 V supply sags; the readings must not move with it */
        sim.vdda_mv = 3200;
        forget();
        break;
    case 10100:
        forget();
        break;
    case 10900:
        CHECK(said("3.3 V analog 3.199 V") || said("3.3 V analog 3.200 V") || said("3.3 V analog 3.201 V"));
        CHECK(said("port offers 3 A (PC5 0.840 V)  barrel 0.30 V"));
        CHECK(wipers_said());
        CHECK(sim.ilim_code == 1152); /* still 0.900 V on PA4 */
        CHECK(sim.boost);
        sim.vdda_mv = 3300;
        break;

    case 11000: /* the port drops its offer to 0.5 A */
        sim.cc_pin_mv = 210;
        forget();
        break;
    case 11025:
        CHECK(!sim.boost); /* rule: only on a 1.5 A or 3 A offer, re-read all the time */
        break;
    case 11500:
        CHECK(sim.led_fault);
        CHECK(said("port offers 0.5 A (PC5 0.210 V)"));
        CHECK(said("boost off, this port offers under 1.5 A"));
        CHECK(said("FAULT: no power for the motors;"));
        break;
    case 12000: /* and comes back at 1.5 A */
        sim.cc_pin_mv = 460;
        forget();
        break;
    case 12030:
        CHECK(sim.boost);
        CHECK(said("port offers 1.5 A"));
        break;

    case 13000: /* b on the console; nothing happens until Enter */
        type("b");
        forget();
        break;
    case 13005:
        CHECK(sim.boost);
        type("\r");
        break;
    case 13015:
        CHECK(!sim.boost);
        CHECK(said("boost switched off from here"));
        break;
    case 13500:
        CHECK(!sim.led_fault); /* asked for, so not a fault */
        CHECK(said("boost off, switched off here (b turns it on)"));
        /* With no motor power there is nothing to calibrate with, and a
         * fader that is not calibrated is not moved by hand either. */
        forget();
        type("cal 1\r");
        type("mvoe\b\b\bove 1 500\x7F\x7F" "00\r"); /* typed with slips, and backspace */
        type("cal 2\x15");                       /* Ctrl+U: the line is forgotten */
        type("fly me to the moon\r");
        type("\r\n\r");                           /* Enter by itself is nothing */
        type("?\r");
        break;
    case 13900:
        CHECK(said("cal 1\r\nno motor power: nothing can be calibrated")); /* what is typed is sent back */
        CHECK(said("fader 1 is not calibrated: cal 1 first"));
        CHECK(said("cal 2 (dropped)\r\nfly me to the moon\r\nnot a command: fly. ? lists them\r\n?\r\n"));
        CHECK(said("cal N          calibrate a fader"));
        CHECK(said("loader         restart into the loader"));
        CHECK(said("loader chip    restart into the chip's own loader"));
        break;
    case 14000:
        type("b\r");
        break;
    case 14015:
        CHECK(sim.boost);
        break;

    case 15000: /* the converter stops answering */
        sim.adc_dead = true;
        forget();
        break;
    case 15003:
        CHECK(!sim.boost);
        break;
    case 15500:
        CHECK(sim.led_fault);
        CHECK(said("port and barrel not read"));
        CHECK(said("boost off, the analog inputs do not answer"));
        CHECK(said("FAULT: analog inputs do not answer;"));
        break;
    case 16000:
        sim.adc_dead = false;
        break;
    case 16095:
        CHECK(!sim.boost);
        break;
    case 16130:
        CHECK(sim.boost);
        CHECK(!sim.led_fault);
        break;

    case 16500: /* one fader's numbers are left printing in place of the report */
        type("log 1\r");
        break;
    case 16900:
        CHECK(said(" 0 0 0 ----\r\n"));
        break;
    case 17000: /* the terminal closes; two buttons are held; it opens again */
        sim.port_open = false;
        sim.link_changes = 0;
        sim.buttons = 0x05;
        forget();
        break;
    case 18500:
        CHECK(sim.link_changes >= 2); /* LINK blinks on, console or no console */
        CHECK(sim.text_len == sim.mark); /* and nothing is said to a closed port */
        console_opens();
        type("i\r");
        break;
    case 19900:
        CHECK(said("faderunner board, firmware 0.5.0."));
        CHECK(said("buttons  1 DOWN  2 up  3 DOWN  4 up  M up")); /* the report again, not the last terminal's log */
        CHECK(!said(" 0 0 0 ----\r\n"));
        CHECK(sim.boost);
        sim.buttons = 0;
        break;

    /* ---- The app's port ---- */

    case 20000: /* a program opens the app's port and says nothing */
        app_opens();
        sim.link_changes = 0;
        forget();
        break;
    case 21500:
        CHECK(said("app      port open, no HELLO yet   lines taken 0, refused 0, answers not sent 0"));
        CHECK(!said("app connected"));
        CHECK(sim.link_changes >= 2); /* an open port is not a link: still blinking */
        CHECK(sim.app_out_len == 0);  /* and the board speaks only when spoken to */
        for (int i = 0; i < BOARD_CHANNELS; i++) {
            CHECK(sim.led_level[i] == 0); /* all LEDs dark while no app is connected */
        }
        break;

    case 22000: /* the handshake */
        app_says("HELLO,4");
        forget();
        break;
    case 22010:
        CHECK(app_got(HELLO_ANSWER));
        CHECK(sim.app_out_len == strlen(HELLO_ANSWER));
        CHECK(sim.led_link);
        CHECK(said("*   22.0"));
        CHECK(said(" s  app connected"));
        sim.link_changes = 0;
        app_forget();
        break;

    case 22100: /* lines the board must drop: a wrong checksum, no checksum, an unknown type, one far too long */
        app_raw("PING*0000\n");
        app_raw("PING\n");
        app_says("WHAT,1");
        app_raw("LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,LVL,1,500,"
                "LVL,1,500,LVL,1,500,LVL,1,500*0000\n");
        break;
    case 22200:
        CHECK(sim.app_out_len == sim.app_mark); /* no answer to any of them */
        app_says("PING"); /* and the line after them is read as it should be */
        break;
    case 22210:
        CHECK(app_got_count("PONG*D687\n") == 1);
        break;

    case 22300: /* what the app sends after the handshake, in one go: more than one USB packet */
        for (int i = 0; i < 5; i++) {
            app_says(slots[i]);
        }
        app_says("LED,0,2,40");
        app_says("METER,10,20,30,40,0,0,0,0,0,0");
        break;
    case 22320:
        CHECK(sim.app_in_len == 0); /* all of it read by now */
        break;
    case 23500:
        /* HELLO, PING, five SLOT, LED and METER taken; three lines refused. The
         * overlong one never became a line. */
        CHECK(said("app      connected   lines taken 9, refused 3, answers not sent 0"));
        CHECK(sim.led_link && sim.link_changes == 0); /* on, not blinking */
        CHECK(sim.boost && !sim.led_fault);           /* and nothing about the power moved */
        /* The button LEDs: the master's on at 40 %, which the eye sees as
         * 40 % when the LED is lit for 16 % of the time; Discord's lit
         * because it is muted; Firefox's dark. */
        CHECK(sim.leds_enabled);
        CHECK(sim.led_level[4] == 10 && sim.led_level[1] == 64 && sim.led_level[0] == 0);
        break;

    case 23600: /* MIDI from the app reaches the program as it is, and is not sent back */
        app_forget();
        sim.midi_out_len = 0;
        sim.midi_room = 1000;
        app_says("MIDI,E04055");
        app_says("MIDI,90687F");
        break;
    case 23610:
        CHECK(sim.midi_out_len == 6 && memcmp(sim.midi_out, "\xE0\x40\x55\x90\x68\x7F", 6) == 0);
        CHECK(sim.app_out_len == sim.app_mark);
        /* No program reads the port, which takes ten more bytes: three lines
         * wait in the board, and the two after them are dropped whole. */
        sim.midi_out_len = 0;
        sim.midi_room = 10;
        for (int i = 0; i < 5; i++) {
            char body[100] = "MIDI,";
            for (int k = 0; k < 40; k++) {
                sprintf(body + strlen(body), "%02X", i * 16 + k % 16);
            }
            app_says(body);
        }
        break;
    case 23700:
        CHECK(sim.midi_out_len == 10);
        sim.midi_room = 25; /* a little at a time, across the end of what the board keeps */
        break;
    case 23710:
        CHECK(sim.midi_out_len == 35);
        sim.midi_room = 1000;
        break;
    case 23720:
        CHECK(sim.midi_out_len == 120);
        for (int i = 0; i < 120; i++) {
            CHECK(sim.midi_out[i] == i / 40 * 16 + i % 40 % 16);
        }
        app_says("MIDI,B02E07"); /* and the next is taken again */
        break;
    case 23730:
        CHECK(sim.midi_out_len == 123 && sim.midi_out[120] == 0xB0);
        /* A program sends: 130 bytes in lines of 42, every one of them. */
        program_sends(5, 130);
        break;
    case 23800:
        CHECK(app_got_midi(5, 130) && app_got_count("MIDI,") == 4);
        CHECK(app_got(framed("MIDI,03040506")));
        CHECK(sim.midi_out_len == 123); /* nothing a program sends goes back to it */
        /* The app's port is nearly full: the program waits, a PONG does not. */
        app_forget();
        sim.app_room = 3 * FR_MAX_LINE;
        program_sends(9, 50);
        break;
    case 23850:
        app_says("PING");
        break;
    case 23860:
        CHECK(app_got("PONG") && !app_got("MIDI") && sim.midi_in_len == 50);
        sim.app_room = 0;
        break;
    case 23870:
        CHECK(app_got_midi(9, 50) && sim.midi_in_len == 0);
        break;

    case 24000:
        app_says("PING");
        break;
    case 24500: /* a finger on a fader that is not calibrated: the app is told nothing */
        finger(0, true);
        break;
    case 25000:
        finger(0, false);
        break;
    case 25900:
        CHECK(said("midi     to the app 180 bytes, to a program 129 bytes, lines dropped 2"));
        break;
    case 26000: /* the PC stops taking what the board sends: the answer is dropped, not waited for */
        sim.app_stalled = true;
        app_forget();
        app_says("PING");
        forget();
        break;
    case 26010:
        CHECK(sim.app_out_len == sim.app_mark);
        sim.app_stalled = false;
        break;
    case 27500:
        CHECK(said("answers not sent 1"));
        CHECK(sim.led_link && sim.link_changes == 0);
        break;

    case 28000: /* the app closes its port, part way through a line: the link is gone at once */
        app_raw("PIN");
        forget();
        break;
    case 28005:
        sim.app_open = false;
        break;
    case 28010:
        CHECK(said("*   28.0"));
        CHECK(said(" s  app gone"));
        sim.link_changes = 0;
        break;
    case 29500:
        CHECK(said("app      not connected"));
        CHECK(sim.link_changes >= 2);
        CHECK(sim.led_level[4] == 0 && sim.led_level[1] == 0);
        break;

    case 29510: /* no app: what a program sends is read and thrown away, however much */
        program_sends(0, 4000);
        break;
    case 29590:
        CHECK(sim.midi_in_len == 0);
        break;

    case 29600: /* it opens the port again and starts over; the half line is not joined to this one */
        app_opens();
        app_forget();
        app_says("MIDI,E04055"); /* before HELLO there is no link, and nothing is passed on */
        app_says("HELLO,4");
        sim.midi_out_len = 0;
        forget();
        break;
    case 29610:
        CHECK(sim.midi_out_len == 0 && !app_got("MIDI"));
        CHECK(app_got_count(HELLO_ANSWER) == 1);
        CHECK(sim.led_link);
        CHECK(said(" s  app connected"));
        break;

    case 29700: /* the last PING. The app then stops without closing the port */
        app_says("PING");
        sim.link_changes = 0;
        forget();
        break;
    case 35650:
        CHECK(sim.led_link && sim.link_changes == 0); /* 5.95 s on: still linked */
        CHECK(!said("app gone"));
        break;
    case 35750: /* 6 s without a PING: the link is dropped (docs/protocol.md, "Link lost") */
        CHECK(said("*   35.70"));
        CHECK(said(" s  app gone"));
        break;

    /* ---- Into the loader ---- */

    case 36000: /* lines that are not the command: part of it, more than it, and far too long */
        type("load\r");
        type("loaderx\r");
        type("xloader\r");
        type("loader loader loader\r");
        type("loader now\r");
        type("loader chips\r");
        type("loader Chip\r");
        type("loader chip now\r");
        type("chip\r");
        type("loader\x15\r"); /* the word, then Ctrl+U, then Enter: nothing was asked */
        type("loader\x03\r");
        type("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxloader\r");
        type("LOADER\r");
        forget();
        break;
    case 36200:
        CHECK(!sim.loader_entered && !sim.chip_loader_entered);
        CHECK(sim.boost);
        CHECK(!said("Restarting"));
        break;
    case 36300: /* the command: the word, then Enter */
        type("loader");
        break;
    case 36400:
        CHECK(!sim.loader_entered); /* not before Enter */
        CHECK(sim.boost);
        type("\r");
        break;
    /* The run ends inside the program's call to board_enter_loader, about
     * 50 ms after the Enter. finish_power checks how it ended. */
    default:
        break;
    }
}

static void finish_power(void)
{
    /* The run ended in the loader, 50 ms after the Enter, with the boost
     * switched off first and the console told. The 50 ms are for the text to
     * reach the PC; they are not fed, and are far shorter than the watchdog's
     * 200 ms. */
    CHECK(sim.loader_entered && !sim.chip_loader_entered && !sim.starved);
    CHECK(sim.loader_ms >= 36448 && sim.loader_ms <= 36460);
    CHECK(!sim.boost_at_loader);
    CHECK(said("Restarting into the loader"));
    CHECK(!said("the chip's loader"));
    CHECK(sim.t_ms - sim.last_feed_ms < 100);
    CHECK(sim.boost_rises == 6);
    /* Nothing was calibrated: no motor was driven, the app was told of no
     * touch and no position, and nothing was written to flash. */
    CHECK(!sim.ever_driven);
    sim.app_mark = 0;
    CHECK(app_got_count("TOUCH") == 0 && app_got_count("POS") == 0 && app_got_count("BTN") == 0);
    CHECK(sim.store_writes == 0);
}

/* ---- Start 2: the faders, by the console and by the app ---------------------------- */

static unsigned mark_driven[BOARD_CHANNELS];
static unsigned mark_total;

static void mark_drive(void)
{
    memcpy(mark_driven, sim.driven_count, sizeof mark_driven);
    mark_total = sim.driven_total;
}

static void script_faders(uint32_t t)
{
    static const char *const slots[5] = {"SLOT,0,1,800,0,1,Speakers", "SLOT,1,1,500,0,0,Firefox", "SLOT,2,1,250,1,0,Discord",
                                         "SLOT,3,0,0,0,0,", "SLOT,4,0,0,0,0,"};
    static int released_at;
    unsigned lo, hi;
    bool raises;

    /* A hand takes fader 1 from where it is down to level 300 in half a second. */
    if (t > 23200 && t <= 23700) {
        float from = (STOP_LO + CAL_MARGIN) + 0.9f * (STOP_HI - STOP_LO - 2.0f * CAL_MARGIN);
        float to = (STOP_LO + CAL_MARGIN) + 0.3f * (STOP_HI - STOP_LO - 2.0f * CAL_MARGIN);
        sim.plant[0].pos = from + (to - from) * (float)(t - 23200) / 500.0f;
    }
    /* A button's contacts bounce for 5 ms each way. */
    if ((t >= 32000 && t < 32005) || (t >= 32300 && t < 32305)) {
        sim.buttons ^= 0x04;
    }

    switch (t) {
    case 0: /* a 3 A port; four displays plugged in, the master's not */
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(2000, 500, 2500, 1000, 2700);
        for (int d = 0; d < 4; d++) {
            plug_display(d);
        }
        break;
    case 300:
        console_opens();
        break;
    case 1500:
        CHECK(sim.boost);
        app_connects(slots);
        break;
    case 2400:
        /* The app has put levels on three faders. None is calibrated: none moves. */
        CHECK(app_got(HELLO_ANSWER));
        CHECK(!sim.ever_driven);
        CHECK(said("fader    1 ----    0"));
        /* The loop's own limit on the drive is lifted for this start and the
         * next, which finds it in flash: the cap for the rail is then the
         * one in force, and that cap is what the board relies on. */
        type("set maxduty 1000\r");
        forget();
        break;

    case 2500: /* one fader, from the console */
        type("cal 1\r");
        break;
    case 2520:
        CHECK(said("calibrating: keep hands off until it reports"));
        break;
    case 3000: { /* its display says so, bright, with the cap where the wiper is */
        fr_display_view_t running = {.view = FR_VIEW_LABEL, .notice = FR_NOTICE_CALIBRATING, .name = "", .text = "", .alert = ""};
        CHECK(sim.oled[0].on && sim.oled[0].contrast == FR_DISPLAY_CONTRAST_FULL &&
              picture_shown(0, &running, 0x3F, 2));
        break;
    }
    case 5600:
        CHECK(cal_said("1", &lo, &hi, &raises));
        CHECK(lo >= 14 && lo <= 22 && hi >= 2743 && hi <= 2751 && raises);
        CHECK(said("saved") && sim.store_writes == 1);
        /* And now that it can be, it is where the app wants it. */
        CHECK(at_level(0, 500));
        CHECK(sim.driven_count[1] + sim.driven_count[2] + sim.driven_count[3] + sim.driven_count[4] == 0);
        forget();
        break;

    case 6000: /* all five. On USB they take their turns */
        type("cal all\r");
        break;
    case 21000:
        CHECK(cal_said("1", &lo, &hi, &raises) && raises);
        CHECK(cal_said("2", &lo, &hi, &raises) && !raises); /* its motor plug is the other way round */
        CHECK(lo >= 14 && lo <= 22 && hi >= 2743 && hi <= 2751);
        CHECK(cal_said("3", &lo, &hi, &raises) && raises);
        CHECK(cal_said("4", &lo, &hi, &raises) && raises);
        CHECK(cal_said("M", &lo, &hi, &raises) && !raises);
        CHECK(said("saved") && sim.store_writes == 2); /* once, when the last was done */
        CHECK(sim.most_movers == 1);
        /* Each is where the app has it: Firefox, Discord, the master, and the
         * two with nothing on them parked at 0. */
        CHECK(at_level(0, 500) && at_level(1, 250) && at_level(4, 800));
        CHECK(at_level(2, 0) && at_level(3, 0));
        CHECK(said("fader    1 rest  5") || said("fader    1 rest  49"));
        CHECK(!sim.led_fault);
        app_forget();
        break;

    case 21500: /* the level changes in Windows */
        app_level(1, 900);
        forget();
        break;
    case 21540: /* and a save is asked for with the fader on its way: the motor is stopped for it */
        CHECK(sim.any_input);
        type("save\r");
        break;
    case 22500:
        CHECK(said("saved") && sim.store_writes == 3);
        CHECK(at_level(0, 900)); /* and the fader went on to where it was going */
        CHECK(app_got_count("POS") == 0 && app_got_count("TOUCH") == 0); /* and the app heard nothing of it */
        break;

    case 23000: /* a finger goes on fader 1 and moves it (above) */
        app_forget();
        mark_drive();
        finger(0, true);
        break;
    case 23150:
        CHECK(app_got(framed("TOUCH,1,1")));
        /* It has not moved yet: at most the one position that says where it is. */
        CHECK(app_got_count("POS,") <= 1 && (last_pos(1) == -1 || abs(last_pos(1) - 900) <= 6));
        break;
    case 23950: {
        unsigned positions = app_got_count("POS,1,");
        CHECK(positions >= 20 && positions <= 55); /* on change, at most 100 a second */
        CHECK(abs(last_pos(1) - 300) <= 4);
        CHECK(app_got_count("POS,0,") + app_got_count("POS,2,") + app_got_count("POS,3,") + app_got_count("POS,4,") == 0);
        CHECK(sim.driven_count[0] == mark_driven[0]); /* the motor leaves a held fader alone */
        /* Its display is all level, and the level is the hand's. */
        fr_display_view_t held = label_of("Firefox", (uint16_t)last_pos(1));
        held.focus = true;
        CHECK(picture_shown(0, &held, ALL_BUT_METER, 2));
        break;
    }
    case 24000: /* and lets go */
        finger(0, false);
        break;
    case 24150:
        CHECK(app_got(framed("TOUCH,1,0")));
        /* The motor did nothing in the moment before the app's answer: the
         * fader stays where the hand left it. Then the app answers. */
        CHECK(sim.driven_count[0] == mark_driven[0]);
        released_at = last_pos(1);
        app_level(1, released_at);
        break;
    case 24700: {
        CHECK(at_level(0, 300));
        CHECK(sim.driven_count[0] == mark_driven[0]);
        unsigned positions = app_got_count("POS,1,");
        CHECK(positions >= 21);
        app_forget();
        break;
    }
    case 25900:
        CHECK(label_shown(0, "Firefox", (uint16_t)released_at, 2)); /* back to the label */
        CHECK(app_got_count("POS,") == 0 && app_got_count("TOUCH") == 0); /* nothing more from a fader at rest */
        break;

    case 26000: /* something holds fader 2 that the lever does not feel, and the app wants it moved */
        sim.plant[1].held = true;
        mark_drive();
        app_level(2, 900);
        forget();
        break;
    case 26400:
        /* Cut within a quarter of a second of starting to push. */
        CHECK(sim.driven_count[1] - mark_driven[1] >= 100 && sim.driven_count[1] - mark_driven[1] <= 260);
        CHECK(sim.led_fault);
        break;
    case 28500: { /* the display says it too, and that the program is muted */
        fr_display_view_t stuck = label_of("Discord", 900);
        stuck.muted = true;
        CHECK(picture_shown(1, &stuck, ALL_BUT_METER, 2));
        break;
    }
    case 29900: /* unmuted, there is a line for it */
        app_says("MUTE,2,0");
        break;
    case 30100: {
        fr_display_view_t stuck = label_of("Discord", 900);
        stuck.alert = "Fader stuck";
        CHECK(picture_shown(1, &stuck, ALL_BUT_METER, 2));
        app_says("MUTE,2,1");
        break;
    }
    case 30500:
        /* Three tries a second apart, then it waits for a new level or a touch. */
        CHECK(sim.driven_count[1] - mark_driven[1] >= 300 && sim.driven_count[1] - mark_driven[1] <= 780);
        CHECK(said("FAULT: a fader's motor was cut;"));
        CHECK(said("2 CUT "));
        CHECK(sim.led_fault);
        mark_drive();
        break;
    case 31400:
        CHECK(sim.driven_count[1] == mark_driven[1]); /* it has given up */
        sim.plant[1].held = false;
        app_level(2, 100);
        break;
    case 31950:
        CHECK(at_level(1, 100));
        CHECK(!sim.led_fault);
        app_forget();
        break;

    /* 32000: button 3 goes down, bouncing; 32300: and comes up (above) */
    case 32200:
        CHECK(app_got_count(framed("BTN,3,1")) == 1 && app_got_count("BTN,") == 1);
        break;
    case 32450:
        CHECK(app_got_count(framed("BTN,3,0")) == 1 && app_got_count("BTN,") == 2);
        break;
    case 32500: /* 8 ms of something that is not a press */
        sim.buttons ^= 0x10;
        break;
    case 32508:
        sim.buttons ^= 0x10;
        break;
    case 32700:
        CHECK(app_got_count("BTN,") == 2);
        break;

    case 33000: /* the button LEDs are the app's */
        CHECK(sim.led_level[1] == 64 && sim.led_level[0] == 0); /* Discord is muted, Firefox is not */
        app_says("LED,1,2,100");
        app_says("MUTE,2,0");
        break;
    case 33050:
        CHECK(sim.led_level[0] == 64 && sim.led_level[1] == 0);
        app_says("LED,1,2,50");
        break;
    case 33100:
        CHECK(sim.led_level[0] == 16); /* lit a quarter of the time looks half as bright */
        type("set ledgamma 0\r");
        break;
    case 33150:
        CHECK(sim.led_level[0] == 32);
        app_says("LED,1,1,100");
        type("set ledgamma 1\r");
        break;
    case 33200:
        CHECK(sim.led_level[0] == 0);
        CHECK(sim.leds_enabled);
        break;

    case 33500: /* the displays */
        app_level(1, 310); /* a change, so the label is up and bright */
        app_says("METER,0,0,80,60,0,0,0,0,0,0");
        break;
    case 33600:
        for (int d = 0; d < 4; d++) {
            CHECK(sim.oled[d].inits == 1 && sim.oled[d].written == 0xFF && !sim.oled[d].charge_pump);
            CHECK(sim.oled[d].noise_lit_ms <= 2); /* never lit while it still held noise */
            CHECK(sim.oled[d].col_start == 2);    /* an SH1106's picture starts two columns in */
        }
        CHECK(sim.oled[4].inits == 0);
        CHECK(sim.oled[0].on && sim.oled[0].contrast == FR_DISPLAY_CONTRAST_FULL);
        /* A level that has just changed is all but the whole picture; the
         * others are labels. */
        fr_display_view_t changed = label_of("Firefox", 310);
        changed.focus = true;
        CHECK(picture_shown(0, &changed, ALL_BUT_METER, 2));
        /* Nothing on those two channels: each says so, dimmed. No display is ever dark. */
        CHECK(notice_shown(2, FR_NOTICE_EMPTY, "", 0, 2) && notice_shown(3, FR_NOTICE_EMPTY, "", 0, 2));
        /* The meter: 80 on the left bar and 60 on the right, of 128 columns
         * with every fourth dark, and the line at the far end. */
        CHECK(columns_lit(0, 7, 2) >= 76 && columns_lit(0, 7, 2) <= 80);
        CHECK(columns_lit(1, 7, 2) == 2); /* an empty meter is its two ends */
        break;
    case 34900: /* a second later the level is one part of the label again */
        CHECK(label_shown(0, "Firefox", 310, 2));
        break;
    case 35000: /* the master's display is plugged in */
        plug_display(4);
        break;
    case 36500:
        CHECK(sim.oled[4].inits == 1 && sim.oled[4].written == 0xFF && sim.oled[4].noise_lit_ms <= 2);
        /* Nothing has happened to it for half a minute: dimmed, its name and level. */
        fr_display_view_t resting = label_of("Speakers", 800);
        resting.view = FR_VIEW_LABEL_DIM;
        resting.kind = FR_KIND_OUTPUT;
        resting.drift = 12;
        CHECK(sim.oled[4].contrast == FR_DISPLAY_CONTRAST_DIM && picture_shown(4, &resting, 0xFF, 2));
        CHECK(sim.oled[0].inits == 1); /* and the others were left alone */
        /* No METER for a quarter of a second: the bars have fallen to nothing. */
        CHECK(columns_lit(0, 7, 2) == 2);
        break;
    case 37000: /* the other kind of display */
        type("set oled 1\r");
        forget();
        break;
    case 38600:
        CHECK(said("oled is 1; save keeps it"));
        for (int d = 0; d < 5; d++) {
            CHECK(sim.oled[d].inits == 2 && sim.oled[d].charge_pump && sim.oled[d].written == 0xFF);
        }
        CHECK(sim.oled[0].col_start == 0);
        break;

    case 39000: /* a number changed on the bench, and kept */
        type("set kp 5000\r");
        type("set nosuch 5\r");
        type("save\r");
        forget();
        break;
    case 39300:
        CHECK(said("kp is 5000; save keeps it"));
        CHECK(said("no setting called nosuch: show lists them"));
        CHECK(said("saved") && sim.store_writes == 4);
        type("show\r");
        forget();
        break;
    case 39700:
        CHECK(setting_said("kp", 5000));
        CHECK(setting_said("ilim", 300));
        CHECK(setting_said("ledgamma", 1));
        CHECK(fader_said("1", ", motor forward"));
        CHECK(fader_said("2", ", motor reversed"));
        CHECK(fader_said("M", ", motor reversed"));
        break;

    case 40000: /* a fader counted from its other end: its 0, where it parks, is now the far stop */
        CHECK(sim.plant[2].pos < 100.0f);
        type("flip 3\r");
        sim.flipped[2] = true;
        forget();
        break;
    case 41000:
        CHECK(said("fader 3 counts from its other end; save keeps it"));
        CHECK(sim.plant[2].pos > 2650.0f && at_level(2, 0));
        break;

    case 41500: /* the console takes a fader the app has nothing on, and gives it back */
        type("move 4 700\r");
        type("move 4 1001\r");
        type("move 9 5\r");
        forget();
        break;
    case 42500:
        CHECK(said("fader 4 to 700"));
        CHECK(said("not a command: move"));
        CHECK(at_level(3, 700));
        type("free\r");
        break;
    case 43500:
        CHECK(said("the faders are the app's again"));
        CHECK(at_level(3, 0));
        break;

    case 44000: /* one fader's numbers, 50 times a second, for tuning */
        type("log 1\r");
        app_level(1, 600);
        forget();
        break;
    case 44900: {
        unsigned ms, level, target;
        int drive;
        char state[8];
        const char *moving = strstr(sim.text + sim.mark, " move\r\n");
        CHECK(moving != NULL);
        /* The line after one that says it is moving: time, level, target, drive, state. */
        CHECK(moving != NULL && sscanf(moving + 7, "%u %u %u %d %7s", &ms, &level, &target, &drive, state) == 5);
        /* The time is the chip's, which stood still for each write to flash. */
        CHECK(moving != NULL && ms > 43700 && ms < 44900 && target == 600 && level <= 1000 && drive >= -720 &&
              drive <= 720);
        CHECK(!said("port offers")); /* the report waits */
        CHECK(at_level(0, 600));
        type("log\r");
        forget();
        break;
    }
    case 45000: /* a hand on a fader that is asked to calibrate */
        finger(3, true);
        break;
    case 45200:
        mark_drive();
        type("cal 4\r");
        break;
    case 45400:
        CHECK(said("a hand is on it: let go first"));
        CHECK(sim.driven_count[3] == mark_driven[3]);
        finger(3, false);
        break;
    case 46200:
        CHECK(said("port offers"));
        CHECK(sim.driven_count[3] == mark_driven[3] && at_level(3, 0));
        type("save\r");
        forget();
        break;
    case 46450:
        CHECK(said("saved") && sim.store_writes == 5);
        break;
    default:
        break;
    }
}

static void finish_faders(void)
{
    CHECK(!sim.loader_entered && !sim.chip_loader_entered && !sim.starved);
    CHECK(sim.most_movers == 1); /* never two at once on USB */
    CHECK(sim.duty_max > 0.5f && sim.duty_max <= 0.7201f); /* 9 V of 12.5 V */
}

/* ---- Start 3: what was kept, and every kind of supply with the motors running ------ */

static void levels(int a, int b, int c, int d, int m)
{
    app_level(1, a);
    app_level(2, b);
    app_level(3, c);
    app_level(4, d);
    app_level(0, m);
}

static bool all_at(float a, float b, float c, float d, float m)
{
    return at_level(0, a) && at_level(1, b) && at_level(2, c) && at_level(3, d) && at_level(4, m);
}

static void script_kept(uint32_t t)
{
    /* Fader 4 has a light on it, which is on. */
    static const char *const slots[5] = {"SLOT,0,1,200,0,1,Speakers", "SLOT,1,1,600,0,0,Firefox", "SLOT,2,1,700,0,0,Discord",
                                         "SLOT,3,1,800,0,0,Spotify", "SLOT,4,1,900,0,3,Couch lamp"};
    fr_display_view_t lamp = label_of("Couch lamp", 900);
    lamp.kind = FR_KIND_LIGHT;
    switch (t) {
    case 0: /* a 1.5 A port. The flash page is the one the last start left */
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 460;
        sim.barrel_mv = 300;
        faders_at(1000, 1000, 1000, 1000, 1000);
        sim.flipped[2] = true;
        for (int d = 0; d < 5; d++) {
            plug_display(d);
        }
        break;
    case 300:
        console_opens();
        type("show\r");
        break;
    case 1400:
        CHECK(setting_said("kp", 5000));
        CHECK(setting_said("oled", 1));
        CHECK(fader_said("3", ", motor forward, flipped"));
        CHECK(fader_said("2", ", motor reversed"));
        CHECK(said("fader    1 rest "));
        CHECK(!sim.ever_driven); /* calibrated, and nothing has told them to be anywhere */
        for (int d = 0; d < 5; d++) {
            CHECK(sim.oled[d].inits == 1 && sim.oled[d].charge_pump); /* started as the kind that was kept */
            /* Found a second after the start: the start-up picture is up. */
            fr_display_view_t splash = {.view = FR_VIEW_LABEL, .notice = FR_NOTICE_SPLASH, .name = "", .text = "", .alert = ""};
            CHECK(sim.oled[d].on && sim.oled[d].contrast == FR_DISPLAY_CONTRAST_FULL &&
                  picture_shown(d, &splash, 0xFF, 0));
        }
        break;
    case 1500: /* the app, with something on every fader. Nobody calibrates anything */
        app_connects(slots);
        break;
    case 5500:
        CHECK(all_at(600, 700, 800, 900, 200));
        CHECK(sim.most_movers == 1);
        CHECK(sim.duty_max >= 0.70f && sim.duty_max <= 0.7201f);
        CHECK(sim.store_writes == 0);
        CHECK(sim.ilim_code == fr_ilim_code(300, 3300));
        /* The light: its button is lit because it is on, where a program's
         * is dark until it is muted. Its display has the bulb, and under it
         * no meter, whatever the app sends for one. */
        CHECK(sim.led_level[3] == 64 && sim.led_level[0] == 0 && sim.led_level[4] == 0);
        CHECK(sim.oled[3].contrast == FR_DISPLAY_CONTRAST_FULL && picture_shown(3, &lamp, 0xFF, 0));
        CHECK(columns_lit(3, 7, 0) == 0 && columns_lit(2, 7, 0) == 2);
        app_says("METER,0,0,0,0,0,0,80,60,80,60");
        type("set ilim 500\r");
        break;
    case 5550:
        CHECK(columns_lit(3, 7, 0) == 0 && columns_lit(2, 7, 0) > 60);
        app_says("MUTE,4,1"); /* the light goes off */
        break;

    /* The motor current limit asked for is 0.5 A. The port decides what it gets. */
    case 5600:
        CHECK(sim.ilim_code == fr_ilim_code(400, 3300)); /* rule: 0.40 A or less on a 1.5 A offer */
        /* Off: the button is dark, and the display says "Off" in the lit band. */
        lamp.muted = true;
        CHECK(sim.led_level[3] == 0 && picture_shown(3, &lamp, 0xFF, 0));
        sim.cc_pin_mv = 840;
        break;
    case 5630:
        CHECK(sim.ilim_code == fr_ilim_code(500, 3300)); /* rule: 0.50 A or less on a 3 A offer */
        sim.cc_pin_mv = 460;
        break;
    case 5650:
        CHECK(sim.ilim_code == fr_ilim_code(400, 3300)); /* and back down at once */
        CHECK(sim.boost);
        break;
    case 5700: /* the light is turned on again */
        app_says("MUTE,4,0");
        break;
    case 5800:
        CHECK(sim.led_level[3] == 64 && picture_shown(3, &lamp, 0xFF, 0));
        break;

    case 6000: /* a 12 V supply in the barrel jack: all five may move at once */
        sim.barrel_mv = 12100;
        sim.most_movers = 0;
        sim.duty_max = 0.0f;
        break;
    case 6200:
        CHECK(sim.ilim_code == fr_ilim_code(500, 3300));
        levels(100, 200, 300, 400, 900);
        break;
    case 6260:
        CHECK(sim.most_movers == 5);
        break;
    case 7500:
        CHECK(all_at(100, 200, 300, 400, 900));
        CHECK(sim.duty_max >= 0.75f && sim.duty_max <= 0.7693f); /* 9 V of 11.7 V */
        break;

    case 8000: /* the 9 V supply from the first design: all of it goes to the motors */
        sim.barrel_mv = 9000;
        sim.duty_max = 0.0f;
        break;
    case 8200:
        levels(900, 800, 700, 600, 100);
        break;
    case 9500:
        CHECK(all_at(900, 800, 700, 600, 100));
        CHECK(sim.duty_max >= 0.99f && sim.duty_max <= 1.0f);
        break;

    case 10000: /* the supply is pulled out with all five on their way */
        sim.barrel_mv = 12100;
        sim.most_movers = 0;
        break;
    case 10200:
        levels(100, 200, 300, 400, 900);
        break;
    case 10240:
        CHECK(sim.most_movers == 5);
        sim.barrel_mv = 6000;
        break;
    case 10241:
        sim.barrel_mv = 3000;
        break;
    case 10242:
        sim.barrel_mv = 300;
        sim.most_movers = 0;
        break;
    case 10300:
        CHECK(!sim.boost && !sim.any_input);
        CHECK(!all_at(100, 200, 300, 400, 900)); /* they were stopped short */
        break;
    case 14500:
        /* The boost came back, and they finished one at a time. */
        CHECK(sim.boost && all_at(100, 200, 300, 400, 900));
        CHECK(sim.most_movers == 1);
        break;

    case 15000: /* a supply over 16 V: no motor is driven from it */
        sim.barrel_mv = 17000;
        forget();
        break;
    case 15100:
        mark_drive();
        levels(900, 800, 700, 600, 100);
        break;
    case 15600:
        CHECK(sim.driven_total == mark_total);
        CHECK(sim.led_fault && said("FAULT: barrel supply over 16 V;"));
        sim.barrel_mv = 300;
        break;
    case 19500:
        CHECK(all_at(900, 800, 700, 600, 100));
        CHECK(!sim.led_fault);
        break;

    case 20000: /* the port drops to 0.5 A */
        sim.cc_pin_mv = 210;
        break;
    case 20100:
        mark_drive();
        levels(100, 200, 300, 400, 900);
        break;
    case 20600:
        CHECK(!sim.boost && sim.driven_total == mark_total);
        CHECK(!sim.leds_enabled); /* and the button LEDs are dark with the rail off */
        sim.cc_pin_mv = 840;
        break;
    case 24500:
        CHECK(all_at(100, 200, 300, 400, 900));
        break;

    case 25000: /* the converter stops answering with a fader on its way */
        levels(900, 800, 700, 600, 100);
        break;
    case 25050:
        CHECK(sim.any_input);
        sim.adc_dead = true;
        break;
    case 25052:
        CHECK(!sim.boost && !sim.any_input);
        mark_drive();
        break;
    case 25500:
        CHECK(sim.driven_total == mark_total);
        sim.adc_dead = false;
        break;
    case 29500:
        CHECK(all_at(900, 800, 700, 600, 100));
        break;

    case 30000: /* a finger on a fader, and the app sends it a level: it waits */
        app_forget();
        finger(0, true);
        break;
    case 30150:
        CHECK(app_got(framed("TOUCH,1,1")));
        mark_drive();
        app_level(1, 50);
        break;
    case 30700:
        CHECK(sim.driven_count[0] == mark_driven[0] && at_level(0, 900));
        finger(0, false);
        break;
    case 30850:
        CHECK(app_got(framed("TOUCH,1,0")));
        CHECK(sim.driven_count[0] == mark_driven[0]); /* let go, it stays where it was left */
        app_level(1, 50); /* until the app says where Windows has it */
        break;
    case 31800:
        CHECK(at_level(0, 50));
        break;

    case 32000: /* the app stops without closing its port */
        sim.app_pings = false;
        app_says("PING");
        app_says("LED,3,2,100");
        forget();
        break;
    case 32100:
        CHECK(sim.led_level[2] == 64 && sim.oled[2].on);
        break;
    case 38200:
        /* 6 s without a PING: the motors stop, the LEDs go dark and the displays say there is no app. */
        CHECK(said(" s  app gone") && !sim.led_link);
        for (int i = 0; i < BOARD_CHANNELS; i++) {
            CHECK(sim.led_level[i] == 0);
        }
        mark_drive();
        levels(500, 500, 500, 500, 500); /* said to nobody */
        break;
    case 38600: /* the scene has come in from the left */
        for (int i = 0; i < 5; i++) {
            CHECK(notice_shown(i, FR_NOTICE_NO_APP, "", 0, 0));
        }
        break;
    case 39000:
        CHECK(sim.driven_total == mark_total);
        CHECK(all_at(50, 800, 700, 600, 100));
        break;

    case 39500: /* the control tick stops */
        sim.tick_stopped = true;
        break;
    /* The program must stop feeding the watchdog, which ends the run 200 ms
     * after the last feed: on the board that reset is what lets go of the
     * boost and the drivers. finish_kept checks how it ended. */
    default:
        break;
    }
}

static void finish_kept(void)
{
    CHECK(sim.starved && !sim.loader_entered && !sim.chip_loader_entered);
    CHECK(sim.t_ms >= 39690 && sim.t_ms <= 39710);
    CHECK(sim.store_writes == 0); /* nothing here was worth a flash erase */
}

/* ---- The console's touchtest --------------------------------------------------------- */

/* The last touchtest's summary: how many readings, and how many read as a touch. */
static bool trial_said(unsigned *n, unsigned *under)
{
    const char *over = strstr(sim.text + sim.mark, "touchtest over: ");
    const char *rest = over ? strstr(over, "  resting ") : NULL;
    return rest && sscanf(over, "touchtest over: %u readings", n) == 1 && sscanf(rest, "  resting %*u; %u of", under) == 1;
}

static void script_touchtest(uint32_t t)
{
    static const char *const slots[5] = {"SLOT,0,1,200,0,1,Speakers", "SLOT,1,1,600,0,0,Firefox", "SLOT,2,0,0,0,0,",
                                         "SLOT,3,0,0,0,0,", "SLOT,4,0,0,0,0,"};
    unsigned n, under;

    switch (t) {
    case 0: /* the flash page the earlier starts left: calibrated */
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(1000, 1000, 1000, 1000, 1000);
        sim.flipped[2] = true;
        break;
    case 300:
        console_opens();
        app_connects(slots);
        break;
    case 4000:
        CHECK(at_level(0, 600));
        forget();
        app_forget();
        mark_drive();
        type("touchtest 1\r");
        break;
    case 4700: /* at one end, then the other */
        CHECK(at_level(0, 0) || at_level(0, 1000));
        break;
    case 13500: /* nobody touched it: no reading is a touch, and the app has its fader back */
        CHECK(trial_said(&n, &under) && n >= 40 && under == 0);
        CHECK(sim.driven_count[0] - mark_driven[0] > 1000);
        CHECK(at_level(0, 600));
        CHECK(!app_got("TOUCH,") && !app_got("POS,"));
        break;

    case 15000:
        forget();
        type("touchtest 1\r");
        break;
    case 15880: /* grabbed on its way. The motor is still cut, and the app still hears nothing */
        CHECK(sim.any_input);
        finger(0, true);
        mark_drive();
        break;
    case 16500:
        CHECK(!sim.any_input && sim.driven_count[0] - mark_driven[0] <= 200);
        break;
    case 20000:
        finger(0, false);
        break;
    case 25500:
        CHECK(trial_said(&n, &under) && under >= 5 && under < n);
        CHECK(at_level(0, 600));
        CHECK(!app_got("TOUCH,") && !app_got("POS,"));
        break;

    case 26000: /* stopped half way */
        forget();
        type("touchtest 1\r");
        break;
    case 27000:
        type("free\r");
        break;
    case 27050:
        CHECK(said("touchtest over: ") && said("the faders are the app's again"));
        CHECK(sim.spy == 0);
        break;
    case 29000: /* and afterwards a hand is told to the app as before */
        CHECK(at_level(0, 600));
        finger(0, true);
        break;
    case 29500:
        CHECK(app_got("TOUCH,1,1"));
        finger(0, false);
        break;
    default:
        break;
    }
}

static void finish_touchtest(void)
{
    CHECK(!sim.loader_entered && !sim.starved);
    CHECK(sim.store_writes == 0);
}

/* ---- The console's click ------------------------------------------------------------- */

/* Where a level is on a fader's wiper, as a perfect calibration has it. */
static float pos_at(int b, float level)
{
    float lo = STOP_LO + CAL_MARGIN, hi = STOP_HI - CAL_MARGIN;
    level = sim.flipped[b] ? 1000.0f - level : level;
    return lo + level / 1000.0f * (hi - lo);
}

/* A hand takes a fader from one level to another between two times. */
static void hand_takes(uint32_t t, int b, uint32_t from_ms, uint32_t to_ms, float from, float to)
{
    if (t > from_ms && t <= to_ms) {
        sim.plant[b].pos = pos_at(b, from + (to - from) * (float)(t - from_ms) / (float)(to_ms - from_ms));
    }
}

/* Or shakes it about a level, so many levels each way, so many times a second. */
static void hand_shakes(uint32_t t, int b, uint32_t from_ms, uint32_t to_ms, float about, float by, float hz)
{
    if (t > from_ms && t <= to_ms) {
        sim.plant[b].pos = pos_at(b, about + by * sinf(6.2832f * hz * (float)(t - from_ms) / 1000.0f));
    }
}

/* The finger comes off, and the lever goes on to wherever the script takes it. */
static void finger_lifts(int b)
{
    sim.finger[b] = false;
    sim.touch_count[b] = 2100;
    sim.finger_off_ms[b] = sim.t_ms;
}

/* What the console's "click" last said of a fader: pulses given, and crossings passed over. */
static bool click_said(const char *name, unsigned *given, unsigned *passed)
{
    char want[24];
    snprintf(want, sizeof want, "  fader %s ", name);
    const char *found = NULL;
    for (const char *q = strstr(sim.text + sim.mark, want); q; q = strstr(q + 1, want)) {
        found = q;
    }
    const char *numbers = found ? strstr(found, ", ") : NULL;
    return numbers != NULL && sscanf(numbers, ", %u given, %u passed over", given, passed) == 2;
}

/* True if pulse k was on this fader, began with the lever within 6 levels of
 * this one, lasted this long, and pushed the lever back the way it came
 * (against) or on the way it was going. */
static bool pulse_was(int k, int b, float level, uint32_t lasted, bool against)
{
    if (k < 0 || k >= sim.pulses) {
        return false;
    }
    bool with = (sim.pulse[k].push > 0.0f) == (sim.pulse[k].going > 0.0f);
    return sim.pulse[k].fader == b && fabsf(sim.pulse[k].level - level) <= 6.0f && sim.pulse[k].lasted == lasted &&
           sim.pulse[k].going != 0.0f && with != against;
}

#define CLICK_PULSE_BUILT "click pulse: 20 ms at 500 thousandths, against the lever's motion; gap 80 ms, hyst 10 levels"

/* Calibrated faders from the flash page the earlier starts left, the app
 * connected, and a hand that moves levers across click points. Fader 2's motor
 * is plugged in the other way round and fader 3 is counted from its other
 * end. Every millisecond is held to the board's rules and to the click's
 * bound, as in every start. */
static void script_click(uint32_t t)
{
    static const char *const slots[5] = {"SLOT,0,1,200,0,1,Speakers", "SLOT,1,1,600,0,0,Firefox", "SLOT,2,1,700,0,0,Discord",
                                         "SLOT,3,1,800,0,0,Spotify", "SLOT,4,0,0,0,0,"};
    static int mark; /* pulses before the part of the script under way */
    static int sent, sent_at = -1; /* levels sent to the master in the middle of a pulse, and at which pulse the last was */
    static int coasting;
    static uint32_t coast_ms;
    unsigned given = 0, passed = 0;

    hand_takes(t, 0, 5200, 5700, 600, 400);  /* fader 1 down through its point */
    hand_takes(t, 0, 5900, 6400, 400, 600);  /* and back up */
    hand_takes(t, 0, 6800, 7300, 600, 400);  /* down again, with another pulse set */
    hand_takes(t, 0, 8000, 8200, 400, 500);  /* onto the point, to rest there */
    hand_shakes(t, 0, 11000, 13000, 500, 6, 7); /* and to tremble on it */
    hand_takes(t, 1, 15400, 18600, 700, 60); /* fader 2 down through six of its points */
    hand_takes(t, 2, 19900, 22900, 800, 200); /* fader 3 through its three */
    hand_takes(t, 0, 24000, 24200, 700, 500); /* fader 1 shaken across its point while the master moves */
    hand_shakes(t, 0, 24200, 26200, 500, 60, 3);
    hand_shakes(t, 0, 27200, 29200, 500, 60, 3); /* and again, while the settings are saved */
    hand_shakes(t, 0, 30300, 34300, 500, 150, 8); /* and as hard as a hand could, at the most the console allows */
    hand_shakes(t, 0, 34800, 36800, 500, 150, 8); /* and with the shortest pulses */
    hand_takes(t, 0, 37200, 37500, 500, 300); /* with the click taken off */
    hand_takes(t, 0, 37500, 37800, 300, 700);
    hand_takes(t, 1, 38200, 38700, 700, 300);
    hand_takes(t, 3, 40500, 41000, 0, 700);   /* fader 4, with no app */
    hand_takes(t, 0, 41700, 41900, 700, 520); /* fader 1 to just above its point, to be let go there */

    /* The app sends the master somewhere in the millisecond after a pulse
     * begins on fader 1: three times, while that fader is shaken. */
    if (t > 24200 && t <= 26200 && sent < 3 && sim.burst[0].on && sim.burst[0].click &&
        sim.burst[0].began == sim.chip_ms && sim.pulses != sent_at) {
        sent_at = sim.pulses;
        sent++;
        app_level(0, sent % 2 ? 900 : 300);
    }
    /* The finger has lifted and the first reading without it has come: the
     * lever goes on through the point, before the second reading that makes
     * it a release. */
    if (coasting == 1 && !sim.read_finger[0]) {
        coasting = 2;
        coast_ms = t;
    }
    if (coasting == 2) {
        hand_takes(t, 0, coast_ms, coast_ms + 8, 520, 480);
    }
    hand_takes(t, 0, 42600, 42608, 480, 520); /* and once more, lifted and gone in the same moment */

    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(1000, 1000, 1000, 1000, 1000);
        sim.flipped[2] = true;
        /* A lever is read as often as on the board, about 20 times a second:
         * how long a finger goes unread is what the click has to allow for. */
        sim.touch_run_ms = 15;
        break;
    case 300:
        console_opens();
        app_connects(slots);
        break;

    /* ---- The command ---- */

    case 4000:
        CHECK(at_level(0, 600) && at_level(1, 700) && at_level(2, 800) && at_level(3, 0) && at_level(4, 200));
        forget();
        type("click\r");
        break;
    case 4100: /* as built, and off */
        CHECK(said(CLICK_PULSE_BUILT "\r\n"));
        CHECK(said("  no fader clicks: click N LEVEL or click N every STEP\r\n"));
        forget();
        type("click 1 20\r");      /* too near a stop */
        type("click 1 every 10\r"); /* too close together */
        type("click 1 every\r");
        type("click 7 500\r");
        type("click 1\r");
        type("click 1 500 x\r");
        type("click sideways\r");
        type("click ms\r");
        break;
    case 4350: {
        unsigned refused = 0, not_one = 0;
        for (const char *q = strstr(sim.text + sim.mark, "not there: a level is 50 to 950, a step 20 to 500"); q;
             q = strstr(q + 1, "not there: ")) {
            refused++;
        }
        for (const char *q = strstr(sim.text + sim.mark, "not a click: ? lists what click takes\r\n"); q;
             q = strstr(q + 1, "not a click: ")) {
            not_one++;
        }
        CHECK(refused == 2 && not_one == 6);
        forget();
        type("click\r");
        break;
    }
    case 4450:
        CHECK(said("  no fader clicks")); /* none of them put one on */
        forget();
        type("click 1 500\r");
        break;
    case 4550:
        CHECK(said("fader 1 clicks at 500 under a finger; click 1 off ends it\r\n" CLICK_PULSE_BUILT "\r\n"));
        CHECK(!sim.any_input && sim.pulses == 0);
        break;

    /* ---- One point ---- */

    case 5000:
        app_forget();
        mark_drive();
        finger(0, true);
        break;
    case 5150:
        CHECK(app_got(framed("TOUCH,1,1")));
        CHECK(sim.driven_total == mark_total); /* nothing for taking hold */
        break;
    case 5800: /* down through 500: one pulse, as it crosses, against the hand */
        CHECK(sim.pulses == 1 && pulse_was(0, 0, 500, 20, true));
        CHECK(sim.pulses == 1 && fabsf(fabsf(sim.pulse[0].duty) - 0.5f) < 0.001f && sim.pulse[0].going < 0.0f);
        CHECK(sim.driven_count[0] - mark_driven[0] == 20 && sim.driven_total - mark_total == 20);
        break;
    case 6500: /* and up */
        CHECK(sim.pulses == 2 && pulse_was(1, 0, 500, 20, true) && sim.pulse[1].going > 0.0f);
        CHECK(sim.driven_total - mark_total == 40);
        /* The app heard of the hand once, and of where the lever went, as
         * with no click: a pulse is neither a release nor a touch. */
        CHECK(app_got_count("TOUCH,") == 1);
        CHECK(app_got_count("POS,1,") >= 40 && abs(last_pos(1) - 600) <= 6);
        CHECK(app_got_count("POS,") == app_got_count("POS,1,"));
        forget();
        break;

    case 6600: /* the pulse changed from the console, with the hand still on the lever */
        CHECK(said("             click    1 at 500, 2 given, 0 passed over\r\n") || sim.text_len == sim.mark);
        type("click ms 30\r");
        type("click duty 1000\r");
        type("click along\r");
        break;
    case 6700:
        CHECK(said("click pulse: 30 ms at 1000 thousandths, along the lever's motion; gap 80 ms, hyst 10 levels\r\n"));
        break;
    case 7400: /* longer, as hard as the 9 V cap lets it be, and the other way */
        CHECK(sim.pulses == 3 && pulse_was(2, 0, 500, 30, false));
        CHECK(sim.pulses == 3 && fabsf(fabsf(sim.pulse[2].duty) - 0.72f) < 0.001f);
        break;
    case 7600:
        CHECK(said("             click    1 at 500, 3 given, 0 passed over\r\n"));
        forget();
        type("click ms 500\r"); /* out of its range, each is brought to the nearest end */
        type("click gap 5\r");
        type("click hyst 0\r");
        type("click duty 0\r");
        break;
    case 7700:
        CHECK(said("click pulse: 50 ms at 50 thousandths, along the lever's motion; gap 50 ms, hyst 2 levels\r\n"));
        forget();
        type("click ms 20\r");
        type("click duty 500\r");
        type("click gap 80\r");
        type("click hyst 10\r");
        type("click against\r");
        break;
    case 7800:
        CHECK(said(CLICK_PULSE_BUILT "\r\n"));
        break;

    /* 8000: the hand brings the lever back onto the point, and from 11000 trembles on it */
    case 13000: /* one pulse at most for arriving, and none for staying */
        CHECK(sim.pulses <= 4);
        mark = sim.pulses;
        finger(0, false);
        break;
    case 13150:
        CHECK(app_got_count("TOUCH,") == 2 && app_got(framed("TOUCH,1,0")));
        app_level(1, 300); /* and the motor takes the fader through the point, twice */
        break;
    case 13800:
        CHECK(at_level(0, 300));
        app_level(1, 700);
        break;
    case 14500:
        CHECK(at_level(0, 700));
        forget();
        type("click\r");
        break;
    case 14600: /* no finger on it: no pulse, and nothing passed over */
        CHECK(sim.pulses == mark);
        CHECK(click_said("1", &given, &passed) && given == (unsigned)mark && passed == 0);
        break;

    /* ---- Evenly spaced, on a fader with its motor the other way round and on a flipped one ---- */

    case 15000:
        forget();
        type("click 2 every 100\r");
        type("click 3 every 250\r");
        break;
    case 15100:
        CHECK(said("fader 2 clicks every 100 levels under a finger; click 2 off ends it\r\n"));
        CHECK(said("fader 3 clicks every 250 levels under a finger; click 3 off ends it\r\n"));
        break;
    case 15200:
        app_forget();
        finger(1, true);
        break;
    case 18800: /* from 700, which is one of its points and so no crossing, down to 60 */
        CHECK(sim.pulses == mark + 6);
        for (int k = 0; k < 6; k++) {
            CHECK(pulse_was(mark + k, 1, (float)(600 - 100 * k), 20, true));
        }
        CHECK(app_got_count("TOUCH,") == 1 && app_got(framed("TOUCH,2,1")));
        finger(1, false);
        mark = sim.pulses;
        break;
    case 18950: /* the app has it at 700 after all: the motor takes it back through all six */
        CHECK(app_got(framed("TOUCH,2,0")));
        app_level(2, 700);
        break;
    case 19600: /* with no click */
        CHECK(at_level(1, 700) && sim.pulses == mark);
        break;
    case 19700:
        finger(2, true);
        break;
    case 23100: /* 800 to 200 as the fader is counted, which is up the wiper */
        CHECK(sim.pulses == mark + 3);
        CHECK(pulse_was(mark, 2, 750, 20, true) && pulse_was(mark + 1, 2, 500, 20, true) &&
              pulse_was(mark + 2, 2, 250, 20, true));
        CHECK(sim.pulses == mark + 3 && sim.pulse[mark].going > 0.0f);
        finger(2, false);
        break;
    case 23250:
        app_level(3, 800);
        break;

    /* ---- One fader at a time on USB ---- */

    case 23900:
        CHECK(at_level(2, 800));
        mark = sim.pulses;
        sim.most_movers = 0;
        finger(0, true);
        forget();
        break;
    /* 24200 to 26200: the master is sent to and fro, each time in the middle of a pulse (above) */
    case 26300:
        /* Each move waited for the pulse to end: apply() saw one motor at a time. */
        CHECK(sent == 3 && at_level(4, 900) && sim.most_movers == 1);
        CHECK(sim.pulses >= mark + 3); /* it clicked when the master was still */
        forget();
        type("click\r");
        break;
    case 26400: { /* and not while it moved: no lever is read then */
        int on_the_pins = 0;
        for (int k = 0; k < sim.pulses; k++) {
            on_the_pins += sim.pulse[k].fader == 0;
        }
        /* What the console counts is what the pins were given. */
        CHECK(click_said("1", &given, &passed) && given == (unsigned)on_the_pins && passed >= 2);
        finger(0, false);
        break;
    }

    /* ---- The settings saved while it clicks ---- */

    case 27000:
        finger(0, true);
        break;
    case 27700:
        forget();
        type("save\r");
        break;
    case 28300: /* the write waited for a moment with no pulse; apply() saw none during it */
        CHECK(said("saved") && sim.store_writes == 1);
        break;
    case 29300:
        finger(0, false);
        break;

    /* ---- The bound, at the most the console allows ---- */

    case 30000:
        forget();
        type("click ms 9999\r");
        type("click duty 9999\r");
        type("click gap 0\r");
        type("click hyst 0\r");
        break;
    case 30100:
        CHECK(said("click pulse: 50 ms at 1000 thousandths, against the lever's motion; gap 50 ms, hyst 2 levels\r\n"));
        mark = sim.pulses;
        mark_drive();
        finger(0, true);
        break;
    case 34400: {
        /* Four seconds of crossing the point sixteen times a second. The
         * motor was driven a fifth of that time at most, in pulses of 50 ms. */
        unsigned driven = sim.driven_count[0] - mark_driven[0];
        CHECK(driven <= 4300u / 5u + 50u && driven >= 400u);
        CHECK(sim.pulses - mark >= 8 && sim.pulses - mark <= 17);
        CHECK(sim.driven_total - mark_total == driven);
        CHECK(!sim.led_fault); /* and a held lever under a click is no fault */
        finger(0, false);
        break;
    }

    case 34500:
        /* Short pulses and points 2 mm apart: the lever crosses one every
         * few milliseconds. What keeps the pulses apart is the least gap,
         * 50 ms, and the reading of the lever that each one needs. */
        forget();
        type("click ms 5\r");
        type("click 1 every 20\r");
        break;
    case 34600:
        CHECK(said("click pulse: 5 ms at 1000 thousandths, against the lever's motion; gap 50 ms, hyst 2 levels\r\n"));
        CHECK(said("fader 1 clicks every 20 levels under a finger; click 1 off ends it\r\n"));
        mark = sim.pulses;
        mark_drive();
        finger(0, true);
        /* For the first second the levers are read six times as fast as the
         * board reads them, so that it is the gap that the pulses wait for. */
        sim.touch_run_ms = 0;
        break;
    case 35700:
        CHECK(sim.pulses - mark >= 12 && sim.pulses - mark <= 17); /* 0.9 s of 5 ms on, 50 ms off at least */
        sim.touch_run_ms = 15;
        break;
    case 35800: /* and then the master is moved about: the first crossing after each move finds no reading yet */
        app_level(0, 300);
        break;
    case 36100:
        app_level(0, 900);
        break;
    case 36400:
        app_level(0, 300);
        break;
    case 36900: {
        unsigned driven = sim.driven_count[0] - mark_driven[0];
        CHECK(sim.pulses - mark >= 20 && sim.pulses - mark <= 38 && driven == 5u * (unsigned)(sim.pulses - mark));
        CHECK(at_level(4, 300) && sim.most_movers == 1);
        forget();
        type("click\r");
        break;
    }
    case 37000: /* far more crossings than pulses */
        CHECK(click_said("1", &given, &passed) && given == (unsigned)(sim.pulses - mark) && passed > 10 * given);
        finger(0, false);
        break;

    /* ---- Taken off ---- */

    case 37050:
        forget();
        type("click 1 off\r");
        break;
    case 37100:
        CHECK(said("fader 1 does not click\r\n"));
        mark_drive();
        finger(0, true);
        break;
    case 37900:
        CHECK(sim.driven_total == mark_total);
        finger(0, false);
        forget();
        type("click\r");
        break;
    case 38000: /* the other two are as they were */
        CHECK(click_said("2", &given, &passed) && given == 6);
        CHECK(said("  fader 3 every 250, 3 given, 0 passed over\r\n") && !said("  fader 1 "));
        forget();
        type("click off\r");
        break;
    case 38100:
        CHECK(said("no fader clicks\r\n"));
        mark_drive();
        finger(1, true);
        break;
    case 38800:
        CHECK(sim.driven_total == mark_total);
        finger(1, false);
        break;
    case 39000:
        forget();
        break;
    case 40200: /* and the report has no line for it */
        CHECK(said("fader    1 rest") && !said("click"));
        /* ---- With no app: it is the console's, and works without one ---- */
        sim.app_open = false;
        sim.app_pings = false;
        forget();
        type("click 4 500\r");
        break;
    case 40400:
        CHECK(said("fader 4 clicks at 500 under a finger; click 4 off ends it\r\n"));
        mark = sim.pulses;
        finger(3, true);
        break;
    case 41100:
        CHECK(sim.pulses == mark + 1 && pulse_was(mark, 3, 500, 5, true));
        finger(3, false);
        break;

    /* ---- A lever that is let go ---- */

    case 41500:
        forget();
        type("click 1 500\r");
        type("click ms 20\r");
        type("click duty 500\r");
        type("click gap 80\r");
        type("click hyst 10\r");
        break;
    case 41600:
        CHECK(said(CLICK_PULSE_BUILT "\r\n"));
        finger(0, true);
        break;
    case 42000: /* at 520, under a finger that has been read. It lifts */
        CHECK(sim.read_finger[0] && said("fader 1 clicks at 500"));
        mark_drive();
        finger_lifts(0);
        coasting = 1;
        break;
    case 42300:
        /* The lever went through the point with the firmware still waiting
         * for a second reading before calling it a release. No pulse: the
         * latest reading showed no finger. */
        CHECK(coasting == 2 && coast_ms < 42100 && sim.driven_total == mark_total);
        coasting = 0;
        sim.plant[0].held = false;
        break;
    case 42400:
        finger(0, true);
        break;
    case 42600: /* lifted and through the point before any reading could say so: one pulse at most */
        CHECK(sim.read_finger[0]);
        mark = sim.pulses;
        mark_drive();
        finger_lifts(0);
        break;
    case 42900:
        CHECK(sim.pulses <= mark + 1 && sim.driven_total - mark_total <= 20);
        sim.plant[0].held = false;
        break;

    case 43200: /* left on, with a pulse that is not the built one, and saved: the next start has none of it */
        forget();
        type("click ms 35\r");
        type("save\r");
        break;
    case 43600:
        CHECK(said("click pulse: 35 ms at 500 thousandths, against the lever's motion; gap 80 ms, hyst 10 levels\r\n"));
        CHECK(said("saved") && sim.store_writes == 2);
        forget();
        type("click\r");
        break;
    case 43700:
        CHECK(said("  fader 1 at 500, "));
        break;
    default:
        break;
    }
}

static void finish_click(void)
{
    CHECK(!sim.loader_entered && !sim.chip_loader_entered && !sim.starved);
    CHECK(sim.most_movers == 1);
    CHECK(sim.duty_max >= 0.70f && sim.duty_max <= 0.7201f); /* 9 V of 12.5 V, clicks included */
    CHECK(sim.pulses >= 30);
    for (int k = 0; k < sim.pulses; k++) {
        CHECK(sim.pulse[k].lasted >= 1 && sim.pulse[k].lasted <= FR_CLICK_MS_MAX);
    }
}

/* The start after it, from the flash page it left: no fader clicks, the pulse
 * is the built one, and the calibrations and settings are all still there. */
static void script_after_click(uint32_t t)
{
    hand_takes(t, 0, 2200, 2700, 360, 700);
    hand_takes(t, 0, 2700, 3200, 700, 300);

    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(1000, 1000, 1000, 1000, 1000);
        sim.flipped[2] = true;
        break;
    case 300:
        console_opens();
        break;
    case 1500:
        forget();
        type("click\r");
        type("show\r");
        break;
    case 2000:
        CHECK(said(CLICK_PULSE_BUILT "\r\n"));
        CHECK(said("  no fader clicks"));
        CHECK(setting_said("kp", 5000) && setting_said("maxduty", 1000) && setting_said("oled", 1));
        CHECK(fader_said("1", ", motor forward") && fader_said("2", ", motor reversed"));
        CHECK(fader_said("3", ", motor forward, flipped"));
        CHECK(sim.boost);
        finger(0, true);
        break;
    case 3300: /* the lever went through 500 both ways under a finger */
        CHECK(said("fader    1 hand"));
        CHECK(!sim.ever_driven && sim.pulses == 0);
        finger(0, false);
        break;
    default:
        break;
    }
}

static void finish_after_click(void)
{
    CHECK(!sim.loader_entered && !sim.chip_loader_entered && !sim.starved);
    CHECK(!sim.ever_driven && sim.pulses == 0 && sim.store_writes == 0);
}

/* ---- Starts 4 and 5: a board that did not come up whole ---------------------------- */

static void script_no_watchdog(uint32_t t)
{
    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(100, 683, 1365, 2048, 2730);
        sim.init_errors = BOARD_ERR_WATCHDOG;
        break;
    case 300:
        console_opens();
        break;
    case 1200: /* half a command is typed, and left for a while: the report waits for it */
        CHECK(said("FAULT: watchdog not set, boost kept off;"));
        type("sho");
        break;
    case 1250:
        forget();
        break;
    case 2700:
        CHECK(sim.text_len == sim.mark);
        type("w\r");
        break;
    case 2900:
        CHECK(setting_said("kp", 4000) && setting_said("ilim", 300));
        CHECK(said("  fader M      not calibrated\r\n"));
        CHECK(said("port offers 3 A")); /* and the report is back */
        /* With no watchdog to rely on, a hang could leave the boost enable
         * where it was: the boost stays off. */
        CHECK(!sim.boost && sim.boost_rises == 0);
        CHECK(sim.led_fault);
        CHECK(said("FAULT: watchdog not set, boost kept off;"));
        break;
    default:
        break;
    }
}

static void script_no_clock(uint32_t t)
{
    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(100, 683, 1365, 2048, 2730);
        sim.init_errors = BOARD_ERR_CLOCK;
        break;
    case 1500:
        sim.link_changes = 0;
        break;
    case 2500:
        /* No 48 MHz, no USB: LINK blinks fast and FAULT is lit, which is all
         * there is to say it with. The power rules go on. */
        CHECK(!sim.usb_started);
        CHECK(sim.link_changes >= 8);
        CHECK(sim.led_fault);
        CHECK(sim.boost);
        break;
    default:
        break;
    }
}

static void finish_plain(void)
{
    CHECK(!sim.loader_entered && !sim.chip_loader_entered && !sim.starved && !sim.ever_driven);
}

/* ---- Start 6: left alone for two minutes -------------------------------------------- */

/* A display that shows the same thing for hours would keep its mark: the
 * picture moves. */
static void script_idle(uint32_t t)
{
    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(100, 683, 1365, 2048, 2730);
        plug_display(0);
        plug_display(4);
        break;
    case 30000:
        /* Nothing is calibrated in this start, which is said too. */
        CHECK(notice_shown(0, FR_NOTICE_NO_APP, "Not calibrated", 0, 2));
        CHECK(notice_shown(4, FR_NOTICE_NO_APP, "Not calibrated", 0, 2));
        break;
    case 61000:
        CHECK(notice_shown(0, FR_NOTICE_NO_APP, "Not calibrated", 1, 2));
        CHECK(notice_shown(4, FR_NOTICE_NO_APP, "Not calibrated", 1, 2));
        break;
    case 121000:
        CHECK(notice_shown(0, FR_NOTICE_NO_APP, "Not calibrated", 2, 2));
        break;

    /* ---- Into the chip's own loader ---- */

    case 121100: /* a terminal opens the console, which nothing had open until now */
        console_opens();
        break;
    case 121200:
        CHECK(sim.boost);
        forget();
        type("loader chip");
        break;
    case 121300:
        CHECK(!sim.chip_loader_entered); /* not before Enter */
        type("\r");
        break;
    /* The run ends inside the program's call to board_enter_chip_loader. */
    default:
        break;
    }
}

static void finish_idle(void)
{
    /* As with "loader": 50 ms after the Enter, the boost switched off
     * first, the console told, and it is the other loader that is asked for. */
    CHECK(sim.chip_loader_entered && !sim.loader_entered && !sim.starved);
    CHECK(sim.loader_ms >= 121348 && sim.loader_ms <= 121360);
    CHECK(!sim.boost_at_loader);
    CHECK(said("Restarting into the chip's loader"));
    CHECK(!said("Restarting into the loader"));
    CHECK(sim.t_ms - sim.last_feed_ms < 100);
    CHECK(!sim.ever_driven);
}

/* ---- fr_scale.h ------------------------------------------------------------------- */

static void test_scale(void)
{
    CHECK(fr_vdda_mv(1520, 1520) == 3300);
    CHECK(fr_vdda_mv(1568, 1520) == 3199); /* the supply is low, so the reference reads high */
    CHECK(fr_vdda_mv(1475, 1520) == 3401);
    CHECK(fr_vdda_mv(0, 1520) == 3300);    /* nonsense in, nominal out */
    CHECK(fr_vdda_mv(4095, 1520) == 3300);
    CHECK(fr_vdda_mv(1520, 0xFFFF) == 3300); /* an unprogrammed calibration word */
    CHECK(fr_vdda_mv(1520, 0) == 3300);

    CHECK(fr_adc_mv(0, 3300) == 0);
    CHECK(fr_adc_mv(4095, 3300) == 3300);
    CHECK(fr_adc_mv(2048, 3300) == 1650);
    CHECK(fr_adc_mv(4095, 3200) == 3200);
    CHECK(fr_adc_mv(60000, 3300) == 3300);

    /* pcb.md: 2.4 V at PA5 with 12 V in, 1.8 V with 9 V, and it reads to 16.5 V. */
    CHECK(fr_barrel_mv(2400) == 12000);
    CHECK(fr_barrel_mv(1800) == 9000);
    CHECK(fr_barrel_mv(fr_adc_mv(4095, 3300)) == 16500);

    /* pcb.md: range 0.30 to 1.03 A, VREF a third of PA4. */
    CHECK(fr_ilim_code(300, 3300) == 1117);  /* 0.900 V */
    CHECK(fr_ilim_code(400, 3300) == 1489);  /* 1.200 V */
    CHECK(fr_ilim_code(500, 3300) == 1861);  /* 1.500 V */
    CHECK(fr_ilim_code(1030, 3300) == 3834); /* 3.090 V */
    CHECK(fr_ilim_code(100, 3300) == 1117);  /* clamped up */
    CHECK(fr_ilim_code(2000, 3300) == 3834); /* clamped down */
    CHECK(fr_ilim_code(1030, 3000) == 4095); /* cannot ask for more than the supply */
    CHECK(fr_ilim_clamp(299) == 300 && fr_ilim_clamp(300) == 300 && fr_ilim_clamp(1031) == 1030);
}

/* The gate between the control tick and the touch readings, by itself. */
static void test_touch_gate(void)
{
    fr_touch_gate_t g = {0};
    CHECK(fr_touch_gate_begin(&g, 0)); /* nothing has ever been driven */
    CHECK(fr_touch_gate_clean(&g));
    fr_touch_gate_tick(&g, false, 1);
    CHECK(fr_touch_gate_clean(&g));
    fr_touch_gate_tick(&g, true, 2); /* a motor starts during the reading */
    CHECK(!fr_touch_gate_clean(&g));
    CHECK(!fr_touch_gate_begin(&g, 2)); /* and none is started while it runs */
    fr_touch_gate_tick(&g, true, 3);
    fr_touch_gate_tick(&g, false, 4); /* it stops: last driven at 3 */
    CHECK(!fr_touch_gate_begin(&g, 4));
    CHECK(!fr_touch_gate_begin(&g, 3 + FR_TOUCH_GATE_REST_MS - 1));
    CHECK(!fr_touch_gate_clean(&g));
    CHECK(fr_touch_gate_begin(&g, 3 + FR_TOUCH_GATE_REST_MS));
    CHECK(fr_touch_gate_clean(&g));
    fr_touch_gate_tick(&g, false, 9);
    CHECK(fr_touch_gate_clean(&g));
    fr_touch_gate_tick(&g, true, 10); /* one tick of drive is enough to spoil it */
    fr_touch_gate_tick(&g, false, 11);
    CHECK(!fr_touch_gate_clean(&g));
    /* The clock wrapping round changes nothing. */
    fr_touch_gate_tick(&g, true, 0xFFFFFFFEu);
    fr_touch_gate_tick(&g, false, 0xFFFFFFFFu);
    CHECK(!fr_touch_gate_begin(&g, 2));
    CHECK(fr_touch_gate_begin(&g, 3));
}

/* ---- Two signal cables on each other's headers ------------------------------------- */

/* As the first board was found on 2026-12-24: fader 1's motor moves the lever
 * that is read as M, and the other way round. Neither calibrates until the
 * two are swapped; then each is driven, read and felt as itself. */
static void script_crossed(uint32_t t)
{
    unsigned lo, hi;
    bool raises;

    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(2000, 500, 2500, 1000, 2700);
        sim.crossed = true;
        break;
    case 300:
        console_opens();
        break;
    case 1500:
        type("cal 1\r");
        break;
    case 5500:
        CHECK(said("fader 1 NOT calibrated: the reading hardly moved"));
        forget();
        type("cal 1\r");
        break;
    case 5600:
        type("swap 1 m\r");
        break;
    case 5700:
        CHECK(said("not while a fader is being calibrated"));
        break;
    case 9500:
        finger(4, true);
        break;
    case 10000:
        forget();
        type("swap 1 m\r");
        break;
    case 10100:
        CHECK(said("let go first") && !said("swapped"));
        finger(4, false);
        break;
    case 11000:
        forget();
        type("swap 1 1\r");
        type("swap 1\r");
        type("swap m 1\r");
        break;
    case 11200:
        CHECK(said("not a command: swap"));
        CHECK(said("signals of M and 1 swapped; cal both, which saves it"));
        CHECK(sim.store_writes == 0);
        forget();
        type("cal 1\r");
        type("cal m\r");
        break;
    case 17500:
        CHECK(cal_said("1", &lo, &hi, &raises) && raises);
        CHECK(cal_said("M", &lo, &hi, &raises) && !raises);
        type("move 1 300\r");
        type("move m 800\r");
        break;
    case 19500:
        CHECK(at_level(0, 300));
        CHECK(at_level(4, 800));
        finger(0, true);
        break;
    case 20000:
        forget();
        break;
    case 21100:
        CHECK(said("fader    1 hand"));
        CHECK(!said("M hand"));
        finger(0, false);
        type("defaults\r");
        break;
    case 22000:
        forget();
        type("show\r");
        break;
    case 22400:
        CHECK(said("  signals of 1 and M swapped"));
        break;
    default:
        break;
    }
}

/* And the next start knows it. */
static void script_crossed_kept(uint32_t t)
{
    switch (t) {
    case 0:
        sim.vdda_mv = 3300;
        sim.cc_pin_mv = 840;
        sim.barrel_mv = 300;
        faders_at(2000, 500, 2500, 1000, 2700);
        sim.crossed = true;
        break;
    case 300:
        console_opens();
        break;
    case 1500:
        type("move 1 200\r");
        break;
    case 3500:
        CHECK(at_level(0, 200));
        CHECK(sim.driven_count[4] == 0);
        break;
    default:
        break;
    }
}

static void finish_crossed(void)
{
    CHECK(!sim.loader_entered && !sim.chip_loader_entered && !sim.starved);
    CHECK(sim.ever_driven);
}

/* ---- The starts -------------------------------------------------------------------- */

typedef struct {
    const char *name;
    void (*script)(uint32_t t);
    void (*finish)(void);
    uint32_t end_ms;
    bool keeps_page; /* starts with the flash page the start before it left */
} start_t;

static const start_t starts[] = {
    {"power", script_power, finish_power, 40000, false},
    {"faders", script_faders, finish_faders, 46500, false},
    {"kept", script_kept, finish_kept, 60000, true},
    {"touchtest", script_touchtest, finish_touchtest, 30000, true},
    {"click", script_click, finish_click, 44000, true},
    {"after-click", script_after_click, finish_after_click, 4000, true},
    {"crossed", script_crossed, finish_crossed, 27000, false},
    {"crossed-kept", script_crossed_kept, finish_crossed, 5000, true},
    {"no-watchdog", script_no_watchdog, finish_plain, 3000, false},
    {"no-clock", script_no_clock, finish_plain, 3000, false},
    {"idle", script_idle, finish_idle, 122000, false},
};

typedef struct {
    int checks, failures;
    uint8_t store[BOARD_STORE_BYTES];
} result_t;

/* One start, in this process, from a chip with nothing in its memory. */
static void run_start(const start_t *s, const uint8_t page[BOARD_STORE_BYTES], result_t *result)
{
    memcpy(sim.store, page, BOARD_STORE_BYTES);
    script = s->script;
    end_ms = s->end_ms;
    if (setjmp(finished) == 0) {
        faderunner_main();
    }
    s->finish();
    /* The loader is told the firmware is well once, five seconds in, and
     * not by a start that did not last that long. A write to flash can hold
     * the loop up for some tens of milliseconds just then: in "faders" it
     * is said at 5045 ms. */
    CHECK(sim.well_calls == (s->end_ms > 6000 ? 1 : 0));
    CHECK(sim.well_calls == 0 || (sim.well_ms >= 5000 && sim.well_ms <= 5100));
    CHECK(sim.refused == 0);      /* no console line was lost for lack of room */
    CHECK(sim.stale_writes == 0); /* and none was sent to a port before the last program's leftovers were dropped */
    CHECK(sim.locked == 0);
    if (verbose) {
        printf("\n[%s: most console text waiting at once %u of %u bytes; %u ms of motor drive]\n", s->name,
               (unsigned)sim.queued_max, (unsigned)USB_SERIAL_BUFFER, sim.driven_total);
    }
    result->checks = checks;
    result->failures = failures;
    memcpy(result->store, sim.store, BOARD_STORE_BYTES);
}

int main(int argc, char **argv)
{
    verbose = argc > 1 && strcmp(argv[1], "-v") == 0;
    const char *only = argc > 2 ? argv[2] : NULL;

    test_scale();
    test_touch_gate();

    uint8_t page[BOARD_STORE_BYTES];
    memset(page, 0xFF, sizeof page); /* flash that has never been written */

    for (size_t i = 0; i < sizeof starts / sizeof starts[0]; i++) {
        const start_t *s = &starts[i];
        int fd[2];
        if (!s->keeps_page) {
            memset(page, 0xFF, sizeof page);
        }
        fflush(stdout);
        if (pipe(fd) != 0) {
            perror("pipe");
            return 2;
        }
        pid_t child = fork();
        if (child < 0) {
            perror("fork");
            return 2;
        }
        if (child == 0) {
            close(fd[0]);
            bool quiet = only != NULL && strcmp(only, s->name) != 0;
            verbose = verbose && !quiet;
            checks = 0;
            failures = 0;
            result_t result;
            memset(&result, 0, sizeof result);
            run_start(s, page, &result);
            fflush(stdout);
            ssize_t sent = write(fd[1], &result, sizeof result);
            _exit(sent == (ssize_t)sizeof result ? 0 : 3);
        }
        close(fd[1]);
        result_t result;
        ssize_t got = read(fd[0], &result, sizeof result);
        close(fd[0]);
        int status = 0;
        waitpid(child, &status, 0);
        checks++;
        if (got != (ssize_t)sizeof result || !WIFEXITED(status) || WEXITSTATUS(status) != 0) {
            failures++;
            printf("FAIL: the start called %s did not run to its end (status %d)\n", s->name, status);
            continue;
        }
        checks += result.checks;
        failures += result.failures;
        if (verbose || result.failures) {
            printf("%s: %d checks, %d failed\n", s->name, result.checks, result.failures);
        }
        memcpy(page, result.store, sizeof page);
        if (strcmp(s->name, "faders") == 0) {
            /* What that start left in its flash page, read as the next one will read it. */
            fr_settings_t kept;
            int32_t kp = 0;
            CHECK(fr_settings_load(&kept, page) == (FR_SETTINGS_HAS_CALIBRATION | FR_SETTINGS_HAS_TUNING));
            CHECK(fr_settings_get(&kept, "kp", &kp) && kp == 5000);
            CHECK(kept.tuning.oled == 1);
            CHECK(kept.calibration.cal[0].motor_sign == 1 && kept.calibration.cal[1].motor_sign == -1);
            CHECK(kept.calibration.flip[2] && !kept.calibration.flip[0]);
        }
        if (strcmp(s->name, "click") == 0) {
            /* That start saved with a click on: the page is the same two
             * records, with the same in them. */
            fr_settings_t kept;
            int32_t kp = 0;
            CHECK(fr_settings_load(&kept, page) == (FR_SETTINGS_HAS_CALIBRATION | FR_SETTINGS_HAS_TUNING));
            CHECK(fr_settings_get(&kept, "kp", &kp) && kp == 5000);
            CHECK(kept.calibration.cal[0].motor_sign == 1 && kept.calibration.cal[1].motor_sign == -1);
            CHECK(kept.calibration.flip[2] && !kept.calibration.flip[0]);
        }
    }

    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
