/* faderunner firmware for the assembled board (docs/pcb.md).
 *
 * Two things run. The control tick, an interrupt once a millisecond, reads
 * the analog inputs, applies the board's power rules (fr_power), and moves
 * the faders (fr_motion); what it decides is on the pins before it returns.
 * The loop does everything that may take its time: the Windows app's link
 * (fr_core), touch, buttons and their LEDs, the displays, the console, and
 * keeping the settings.
 *
 * The board is two USB serial ports and a MIDI port (usb.h): the first serial
 * port speaks the app's protocol (docs/protocol.md), the second is the
 * console (docs/firmware.md). What goes through the MIDI port is carried
 * between a music program and the app, unread (docs/midi.md).
 *
 * A fader is not driven, and nothing about it is told to the app, until it
 * has been calibrated ("cal 1" on the console): until then nobody knows
 * which way its motor or its pot runs. */
#include <stdio.h>
#include <string.h>

#include "board.h"
#include "fr_device.h"
#include "fr_display.h"
#include "fr_motion.h"
#include "fr_power.h"
#include "fr_scale.h"
#include "fr_settings.h"
#include "fr_version.h"
#include "usb.h"

#define VERSION FR_VERSION

#define MOTOR_MV 9000u /* the most a motor is given, whatever the rail (docs/pcb.md) */
#define WELL_AFTER_MS 5000u /* the loop and the tick running this long: the loader is told the firmware is well */
#define ILIM_MIN_MA 300u

static uint8_t init_errors;
static bool usb_on;
static fr_settings_t settings;

/* The board counts its channels fader 1 to 4, then the master. The protocol
 * counts the master as 0 and the four programs as 1 to 4. */
static uint8_t to_protocol(uint8_t board_channel)
{
    return (uint8_t)((board_channel + 1u) % FR_CHANNELS);
}

static const char *const channel_name[BOARD_CHANNELS] = {"1", "2", "3", "4", "M"};

/* ---- The control tick -------------------------------------------------------------- */

/* Light smoothing for the supply reading: each sample moves the value a
 * quarter of the way. The sum is kept four times too large so that the value
 * settles on the input exactly. */
typedef struct {
    uint32_t sum;
    bool seen;
} smooth_t;

static uint16_t smooth(smooth_t *s, uint16_t sample)
{
    if (!s->seen) {
        s->seen = true;
        s->sum = 4u * sample;
    } else {
        s->sum = s->sum - s->sum / 4u + sample;
    }
    return (uint16_t)(s->sum / 4u);
}

/* The tick's own. The loop reads it only through a copy taken with the tick
 * held off (snapshot), and writes to it only what the comments allow. */
static struct {
    uint32_t ms;
    fr_power_t power;
    fr_motion_t motion;
    smooth_t vdda_smooth;

    /* What the tick found, for the loop to copy. */
    bool sense_ok;
    uint16_t vdda_mv;
    uint16_t cc_mv;
    uint16_t barrel_mv;
    uint16_t wiper_raw[BOARD_CHANNELS];
    fr_power_out_t pw;
    bool quiet;

    /* What the loop asks for. Each is one byte or one word, written whole. */
    bool want_boost;
    bool hold_motors; /* every motor off: the settings are being written */
    uint8_t signal[BOARD_CHANNELS]; /* the header each fader's wiper is on; changed with the tick held off */
    bool enabled[BOARD_CHANNELS];
    uint16_t target[BOARD_CHANNELS];
    bool finger[BOARD_CHANNELS];           /* the lever's latest touch reading itself showed a finger */
    uint8_t touch_reading[BOARD_CHANNELS]; /* one more with every reading of that lever */
} tick = {.vdda_mv = 3300, .want_boost = true};

void board_control_tick(const board_sample_t *s, board_drive_t *d)
{
    uint32_t now_ms = ++tick.ms;

    tick.sense_ok = s->ok;
    if (s->ok) {
        if (s->vrefint != 0) {
            tick.vdda_mv = smooth(&tick.vdda_smooth, board_vdda_mv(s->vrefint));
        }
        tick.cc_mv = fr_adc_mv(s->cc, tick.vdda_mv);
        tick.barrel_mv = fr_barrel_mv(fr_adc_mv(s->barrel, tick.vdda_mv));
        for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
            tick.wiper_raw[i] = s->wiper[tick.signal[i]];
        }
    }

    /* The power rules. With no watchdog to rely on, a hang could leave the
     * boost enable where it was: the boost stays off on such a board. */
    fr_power_in_t in = {
        .reading_ok = s->ok,
        .want_boost = tick.want_boost && !(init_errors & BOARD_ERR_WATCHDOG),
        .cc_mv = tick.cc_mv,
        .barrel_mv = tick.barrel_mv,
    };
    fr_power_out_t pw;
    fr_power_step(&tick.power, &in, now_ms, &pw);
    tick.pw = pw;
    d->boost = pw.boost_en;
    d->leds = !pw.loads_off;

    /* The faders. No motor power, no readings, or the loop holding them off:
     * the cap is 0 and nothing is driven. */
    fr_motion_in_t move;
    memcpy(move.enabled, tick.enabled, sizeof move.enabled);
    memcpy(move.target, tick.target, sizeof move.target);
    memcpy(move.finger, tick.finger, sizeof move.finger);
    memcpy(move.touch_reading, tick.touch_reading, sizeof move.touch_reading);
    move.movers_max = pw.movers_max;
    move.out_max = 0.0f;
    if (s->ok && !pw.loads_off && !tick.hold_motors && pw.rail_mv != 0) {
        /* 9 V at the motor at most. A rail under that, the 9 V supply in the
         * barrel jack, is given whole. */
        move.out_max = pw.rail_mv > MOTOR_MV ? (float)MOTOR_MV / (float)pw.rail_mv : 1.0f;
    }
    fr_motion_out_t out;
    fr_motion_step(&tick.motion, tick.wiper_raw, &move, now_ms, &out);
    for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
        fr_motion_compare(out.drive[i], BOARD_PWM_TOP, &d->in1[i], &d->in2[i]);
    }
    tick.quiet = out.quiet;
}

/* What the loop works from: the tick's findings, copied in one piece. */
static struct {
    bool sense_ok;
    uint16_t vdda_mv, cc_mv, barrel_mv;
    uint16_t wiper_raw[BOARD_CHANNELS];
    fr_power_out_t pw;
    bool quiet;
    struct {
        uint8_t state;      /* fr_move_state_t */
        uint8_t cal_result; /* fr_cal_result_t */
        bool stalled;
        bool calibrated;
        uint16_t level;
        int16_t drive;      /* thousandths, + forward */
        uint16_t click_given;  /* the click's pulses since it was set */
        uint16_t click_passed; /* and the crossings under a finger that got none */
    } fader[BOARD_CHANNELS];
} now;

/* Taken without holding the tick off. The copy is made, and made again if a
 * tick came in the middle of it: the tick counts itself, and the count is
 * read before and after. Interrupts stay on throughout, which is the point:
 * the USB interrupt is one of them, and a host that sends its requests back
 * to back does not wait for it (board.c, where the interrupts are given
 * their order). Measured on the board on 2026-12-21, a copy with the
 * interrupts off took 13 us, once a millisecond. */
static void snapshot(void)
{
    const volatile uint32_t *ticks = &tick.ms;
    float drive[BOARD_CHANNELS];
    uint32_t before;

    do {
        before = *ticks;
        /* What follows is to be read from memory on every turn of this
         * loop, not kept from the turn before. */
        __asm__ volatile("" ::: "memory");
        now.sense_ok = tick.sense_ok;
        now.vdda_mv = tick.vdda_mv;
        now.cc_mv = tick.cc_mv;
        now.barrel_mv = tick.barrel_mv;
        memcpy(now.wiper_raw, tick.wiper_raw, sizeof now.wiper_raw);
        now.pw = tick.pw;
        now.quiet = tick.quiet;
        for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
            const fr_fader_t *f = &tick.motion.f[i];
            now.fader[i].state = (uint8_t)f->state;
            now.fader[i].cal_result = f->cal_result;
            now.fader[i].stalled = f->stalled;
            now.fader[i].calibrated = tick.motion.cal[i].motor_sign != 0;
            now.fader[i].level = f->level;
            now.fader[i].click_given = f->click_given;
            now.fader[i].click_passed = f->click_passed;
            drive[i] = f->drive;
        }
        __asm__ volatile("" ::: "memory");
    } while (*ticks != before);

    for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
        now.fader[i].drive = (int16_t)(drive[i] * 1000.0f);
    }
}

/* The settings as the tick uses them, changed with the tick held off. */
static void apply_settings(bool calibration_too)
{
    uint32_t key = board_lock();
    tick.motion.cfg = settings.tuning.motion;
    for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
        tick.motion.flip[i] = settings.calibration.flip[i];
        tick.signal[i] = fr_settings_signal(&settings.calibration, i);
        if (calibration_too) {
            tick.motion.cal[i] = settings.calibration.cal[i];
        }
    }
    board_unlock(key);
}

/* ---- Console output --------------------------------------------------------------- */

static char line[160];

static void say(int len)
{
    if (len > 0) {
        (void)usb_serial_write(USB_PORT_CONSOLE, line, (size_t)len < sizeof line ? (size_t)len : sizeof line - 1);
    }
}

#define SAY(...) say(snprintf(line, sizeof line, __VA_ARGS__))

/* ---- The Windows app's link -------------------------------------------------------- */

static fr_device_t device;
static fr_framer_t framer;
static uint32_t link_now_ms;

static struct {
    uint32_t taken;   /* lines from the app that were understood */
    uint32_t refused; /* lines with a bad checksum, an unknown type or the wrong fields */
    uint32_t unsent;  /* answers dropped because the PC was not taking them */
} link_count;

static void link_send(const fr_msg_t *msg, void *ctx)
{
    (void)ctx;
    char out[FR_MAX_LINE];
    size_t len = fr_encode(msg, out, sizeof out);
    /* An answer that cannot be queued is dropped. The app notices a missing
     * PONG by itself and starts the link again (docs/protocol.md). */
    if (len == 0 || !usb_serial_write(USB_PORT_APP, out, len)) {
        link_count.unsent++;
    }
}

/* ---- MIDI: carried between a music program and the app, and never read ------------- */

/* What the app has said for the program and the port has not yet taken: three
 * full lines. A line goes in whole or not at all, so that the program never
 * gets half a message. */
static struct {
    uint8_t bytes[3 * FR_MAX_MIDI];
    uint8_t at, used;
} midi_out;

static struct {
    uint32_t in;      /* bytes from a program, passed on to the app */
    uint32_t out;     /* bytes from the app, for a program */
    uint32_t dropped; /* lines from the app that found no room: no program is reading the port */
} midi_count;

/* Kept free on the app's serial port for what the board itself has to say:
 * three lines beside the one of MIDI. A program that sends without a pause
 * is made to wait, and a touch, a position or a PONG is not lost to it. */
#define MIDI_SPARE (4 * FR_MAX_LINE)

static void midi_from_app(const uint8_t *bytes, uint8_t len)
{
    if (!usb_midi_ready() || midi_out.used + len > sizeof midi_out.bytes) {
        midi_count.dropped++;
        return;
    }
    for (uint8_t i = 0; i < len; i++) {
        uint8_t to = (uint8_t)(midi_out.at + midi_out.used); /* 251 at most */
        midi_out.bytes[to < sizeof midi_out.bytes ? to : to - sizeof midi_out.bytes] = bytes[i];
        midi_out.used++;
    }
    midi_count.out += len;
}

static void link_line(const char *text, size_t len, void *ctx)
{
    (void)ctx;
    fr_msg_t msg = {0};
    if (fr_decode(text, len, &msg)) {
        link_count.taken++;
        if (msg.type == FR_MSG_MIDI) {
            if (device.linked) {
                midi_from_app(msg.midi, msg.midi_len);
            }
            return;
        }
        fr_device_on_message(&device, &msg, link_now_ms);
    } else {
        link_count.refused++;
    }
}

/* True while the app has the port open and has said HELLO, and its PINGs are
 * arriving. When the app goes without closing the port, fr_core notices after
 * 6 s; when it closes the port, link_task drops the link at once. */
static bool app_linked(void)
{
    return device.linked && usb_serial_open(USB_PORT_APP);
}

static void link_task(uint32_t now_ms)
{
    static bool was_open;

    link_now_ms = now_ms;
    bool open = usb_serial_open(USB_PORT_APP);
    if (!open) {
        fr_framer_init(&framer); /* half a line from the last program to have the port is not the next one's */
        /* The app has closed the port: the motors stop, the LEDs go dark
         * and the displays say so now, not when the PINGs have been missed for 6 s. */
        fr_device_link_lost(&device);
    } else if (!was_open) {
        usb_serial_discard(USB_PORT_APP);
    }
    was_open = open;
    /* One USB packet's worth a pass, so that a PC which sends without a pause
     * cannot keep the loop from its other work. */
    for (int taken = 0; taken < 64; taken++) {
        int c = usb_serial_read(USB_PORT_APP);
        if (c < 0) {
            break;
        }
        uint8_t byte = (uint8_t)c;
        fr_framer_feed(&framer, &byte, 1, link_line, NULL);
    }
    fr_device_tick(&device, now_ms);
}

/* After link_task, every pass. */
static void midi_task(void)
{
    if (!usb_midi_ready()) {
        midi_out.used = 0; /* half a message from before the PC went is not the start of the next */
        return;
    }
    while (midi_out.used != 0) {
        uint8_t end = sizeof midi_out.bytes - midi_out.at;
        uint8_t piece = midi_out.used < end ? midi_out.used : end;
        uint8_t taken = (uint8_t)usb_midi_write(midi_out.bytes + midi_out.at, piece);
        midi_out.at = (uint8_t)((midi_out.at + taken) % sizeof midi_out.bytes);
        midi_out.used -= taken;
        if (taken < piece) {
            break;
        }
    }

    /* Two lines a pass at most, so that a program cannot keep the loop from
     * its other work. With no app there is nobody to pass them to: they are
     * read and thrown away, and the program is never held up. */
    fr_msg_t msg = {.type = FR_MSG_MIDI};
    bool linked = app_linked();
    for (int lines = 0; lines < 2 && (!linked || usb_serial_room(USB_PORT_APP) >= MIDI_SPARE); lines++) {
        msg.midi_len = (uint8_t)usb_midi_read(msg.midi, sizeof msg.midi);
        if (msg.midi_len == 0) {
            break;
        }
        if (linked) {
            midi_count.in += msg.midi_len;
            link_send(&msg, NULL);
        }
    }
}

/* ---- Faders: what the app or the console wants of each ----------------------------- */

static struct {
    bool active;     /* the console has taken this fader: it goes where the console says, app or no app */
    uint16_t target;
} bench[BOARD_CHANNELS];

static bool touched[BOARD_CHANNELS];       /* a finger is on the lever */
static bool touch_told[BOARD_CHANNELS];    /* and the link has been told so */
static fr_touch_t touch_state[BOARD_CHANNELS];
static uint32_t touch_seen[BOARD_CHANNELS];
static uint16_t reported[BOARD_CHANNELS]; /* the level last passed on, so that a wiper's last digit does not chatter */
static bool save_wanted;

/* The console's touchtest: a fader runs from end to end while its lever is
 * read with the motor driven. The readings are printed and nothing acts on
 * them. The ordinary readings go on whenever the motors are still, and they
 * and the cut for a motor that is held do what they always do. The app is not
 * told of a hand on this fader, which would change a volume in Windows. */
#define TRIAL_MOVES 10
#define TRIAL_MOVE_MS 800u
#define TRIAL_HUSH_MS 1000u /* the app goes on not being told this long after, and until the hand is off */

static struct {
    bool running;
    bool hushed;
    uint8_t fader;
    uint8_t moves;     /* started so far */
    uint32_t since_ms; /* the last of them; when it is over, its end */
    uint32_t seen;     /* readings already printed */
    uint32_t n, sum, blank, under;
    uint16_t low, high;
} trial;

#define REPORT_STEP 3 /* levels: a held fader has to move this far before the app hears of it */

static void faders_step(uint32_t now_ms)
{
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        uint8_t p = to_protocol(b);
        bool calibrated = now.fader[b].calibrated;

        /* A fader that has not been calibrated is not there as far as the app
         * is concerned: its level means nothing yet, and a touch on it would
         * be read by the app as that program's volume going to 0. */
        if (calibrated) {
            uint16_t level = now.fader[b].level;
            uint16_t gap = level > reported[b] ? (uint16_t)(level - reported[b]) : (uint16_t)(reported[b] - level);
            if (gap >= REPORT_STEP || level == 0 || level == FR_MAX_LEVEL) {
                reported[b] = level;
            }
            fr_device_on_position(&device, p, reported[b], now_ms);
        }
        bool tell = touched[b] && calibrated && !(trial.hushed && trial.fader == b);
        if (tell != touch_told[b]) {
            touch_told[b] = tell;
            fr_device_on_touch(&device, p, tell, reported[b], now_ms);
        }

        /* The app's faders go where it says, and one with nothing on it
         * parks at 0 (fr_device_motor_enabled). A fader the console has
         * taken goes where the console says. Never under a finger. */
        bool wanted = bench[b].active || fr_device_motor_enabled(&device, p);
        tick.target[b] = bench[b].active ? bench[b].target : device.ch[p].target;
        tick.enabled[b] = wanted && calibrated && !touched[b];
    }
}

/* The count of the lever that is this channel's, whichever header it is on. */
static uint16_t lever_count(uint8_t b)
{
    return board_touch_count(fr_settings_signal(&settings.calibration, b));
}

static void touch_step(uint32_t now_ms)
{
    board_touch_task(now_ms);
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        uint32_t readings = board_touch_readings(fr_settings_signal(&settings.calibration, b));
        if (readings == touch_seen[b]) {
            continue;
        }
        touch_seen[b] = readings;
        uint16_t count = lever_count(b);
        touched[b] = fr_touch_step(&touch_state[b], &settings.tuning.touch, count);
        /* For the click (fr_motion.h): whether this reading itself showed a
         * finger, which one that is only being waited on to count as let go
         * does not, and that it is a new reading. A reading is taken only
         * with every motor still, so a click's pulse changes neither. */
        tick.finger[b] = touched[b] && count != 0 && touch_state[b].clear_count == 0;
        tick.touch_reading[b]++;
    }
}

/* ---- Buttons and their LEDs -------------------------------------------------------- */

#define DEBOUNCE_MS 15

static void buttons_step(uint32_t now_ms)
{
    static uint8_t steady;                  /* bit n: channel n's button is down */
    static uint32_t agreed_ms[BOARD_CHANNELS]; /* when the pin last agreed with that */

    uint8_t pins = board_buttons();
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        uint8_t bit = (uint8_t)(1u << b);
        if ((pins & bit) == (steady & bit)) {
            agreed_ms[b] = now_ms;
        } else if (now_ms - agreed_ms[b] >= DEBOUNCE_MS) {
            agreed_ms[b] = now_ms;
            steady ^= bit;
            fr_device_on_button(&device, to_protocol(b), (steady & bit) != 0);
        }
    }

    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        uint32_t bright = fr_device_led(&device, to_protocol(b), now_ms); /* 0 to 100 */
        uint32_t level = settings.tuning.led_gamma ? (bright * bright * 64u + 5000u) / 10000u : (bright * 64u + 50u) / 100u;
        if (bright != 0 && level == 0) {
            level = 1;
        }
        board_button_led(b, (uint8_t)level);
    }
}

/* ---- Displays ---------------------------------------------------------------------- */

#define OLED_ADDRESS 0x3Cu
#define OLED_COMMANDS 0x00u
#define OLED_PIXELS 0x40u
#define OLED_NOP 0xE3u /* a command that does nothing, on both kinds of display */
#define FRAME_MS 33    /* about 30 pictures a second */
#define SPLASH_MS 1500 /* the start-up picture, unless the app is there first */
#define WIPE_MS 50     /* an eighth of the wipe when the app comes or goes */
#define FOCUS_MS 1200  /* the level stays large this long after it changed or the hand left */
#define DRIFT_MS 60000u /* a dimmed picture moves this often */

/* A picture, with the text it points at. The alert is one of the program's own
 * strings. */
typedef struct {
    fr_display_view_t view;
    char name[FR_MAX_NAME + 1];
    char text[FR_MAX_SECOND_LINE + 1];
} picture_t;

static struct {
    uint8_t present; /* bit n: display n answered the last time it was asked */
    uint8_t started; /* bit n: it has had its start-up commands since it appeared */
    uint8_t whole;   /* bit n: it has just started and holds noise: every page is sent */
    uint8_t relight; /* bit n: its brightness, or on and off, is to be sent once its pages are out */
    uint8_t dirty[BOARD_CHANNELS]; /* pages still to send of the picture being sent */
    bool sending;
    uint32_t frame_ms;
    uint32_t step; /* of the city scenes, when the last picture was begun */
    uint32_t probe_ms;
    uint32_t started_ms[BOARD_CHANNELS];
    uint32_t wipe_ms[BOARD_CHANNELS];  /* when the picture now coming in began to */
    uint8_t wiping;                    /* bit n: one is */
    uint32_t words_ms[BOARD_CHANNELS]; /* when the name or the second line last changed */
    uint32_t focus_ms[BOARD_CHANNELS]; /* when the level last mattered */
    uint8_t focus;                     /* bit n: that was not long ago */
    picture_t sent[BOARD_CHANNELS]; /* what each display shows */
    picture_t next[BOARD_CHANNELS]; /* what it is being given */
    uint8_t page[BOARD_CHANNELS][FR_DISPLAY_WIDTH];
} oled;

static fr_oled_t oled_type(void)
{
    return settings.tuning.oled ? FR_OLED_SSD1306 : FR_OLED_SH1106;
}

static void picture_copy(picture_t *to, const picture_t *from)
{
    *to = *from;
    to->view.name = to->name;
    to->view.text = to->text;
}

static void picture_blank(picture_t *p)
{
    memset(p, 0, sizeof *p);
    p->view.view = FR_VIEW_BLANK;
    p->view.name = p->name;
    p->view.text = p->text;
    p->view.alert = "";
}

/* The same commands to every display in the mask, and do-nothing bytes to the
 * rest: they all hear the clock, so each has to be sent something. */
static uint8_t oled_commands(uint8_t mask, const uint8_t *commands, size_t n)
{
    static uint8_t nops[32];
    const uint8_t *data[BOARD_CHANNELS];

    if (n == 0 || n > sizeof nops) {
        return 0;
    }
    memset(nops, OLED_NOP, sizeof nops);
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        data[b] = (mask >> b) & 1u ? commands : nops;
    }
    return board_oled_write(OLED_ADDRESS, OLED_COMMANDS, data, n);
}

/* Brightness, or off, for every display that is waiting for it. */
static void oled_relight(void)
{
    uint8_t commands[4];

    for (int view = FR_VIEW_BLANK; view <= FR_VIEW_METER; view++) {
        uint8_t mask = 0;
        for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
            if (((oled.relight >> b) & 1u) && oled.sent[b].view.view == (fr_view_t)view) {
                mask |= (uint8_t)(1u << b);
            }
        }
        if (mask != 0) {
            oled_commands(mask, commands, fr_display_view_commands((fr_view_t)view, commands));
        }
    }
    oled.relight = 0;
}

/* What keeps this fader from being moved, in words that fit a display's second
 * line, or "". The console says more (say_power). */
static const char *alert_of(uint8_t b)
{
    if (init_errors != 0 || (now.pw.faults & FR_PWR_FAULT_READING)) {
        return "Board fault";
    }
    if (now.pw.faults & (FR_PWR_FAULT_BARREL_BAND | FR_PWR_FAULT_BARREL_HIGH)) {
        return "Wrong supply";
    }
    if (now.pw.faults & FR_PWR_FAULT_NO_POWER) {
        return "No motor power";
    }
    if (!now.fader[b].calibrated) {
        return "Not calibrated";
    }
    return now.fader[b].stalled ? "Fader stuck" : "";
}

/* True while the level is what matters: a hand is on the fader, or the level
 * changed or the hand left a moment ago. A level that came with another name,
 * or a mute, is not that: there the name or the mute is the news. */
static bool in_focus(uint8_t b, const fr_channel_t *c, const picture_t *next, uint32_t now_ms)
{
    const fr_display_view_t *was = &oled.sent[b].view;
    uint8_t bit = (uint8_t)(1u << b);
    bool same = was->view != FR_VIEW_BLANK && was->notice == FR_NOTICE_NONE && strcmp(was->name, next->name) == 0;

    if (c->touched || (same && fr_display_percent(was->level) != fr_display_percent(next->view.level))) {
        oled.focus_ms[b] = now_ms;
        oled.focus |= bit;
    } else if (!same || was->muted != next->view.muted || now_ms - oled.focus_ms[b] >= FOCUS_MS) {
        oled.focus &= (uint8_t)~bit;
    }
    return (oled.focus & bit) != 0;
}

static void picture_of(uint8_t b, uint32_t now_ms, picture_t *out)
{
    uint8_t p = to_protocol(b);
    const fr_channel_t *c = &device.ch[p];
    fr_display_view_t *v = &out->view;

    picture_blank(out);
    v->view = fr_device_view(&device, p, now_ms);
    v->drift = (uint8_t)((now_ms / DRIFT_MS + 3u * b) % FR_DISPLAY_DRIFTS); /* the five not in step */

    if (now.fader[b].cal_result == FR_CAL_WAITING || now.fader[b].cal_result == FR_CAL_RUNNING) {
        /* The motor runs the fader from stop to stop: said on its own
         * display, whatever else is on it. The cap on the picture is the
         * wiper's reading. */
        v->view = FR_VIEW_LABEL;
        v->notice = FR_NOTICE_CALIBRATING;
        v->level = (uint16_t)((now.wiper_raw[b] * 250u) >> 10);
        return;
    }
    if (v->view == FR_VIEW_BLANK) {
        /* Nothing from the app to show. The display still says that it is
         * there and what it is waiting for (owner, 2026-12-21: "the displays
         * should be showing something at all times just so i know its
         * connected"), dimmed, and moving now and then so that it does not
         * burn in. */
        v->view = FR_VIEW_LABEL_DIM;
        if (device.linked) {
            v->notice = FR_NOTICE_EMPTY;
            v->step = (uint16_t)(now_ms / FR_DISPLAY_STEP_MS);
            v->place = b;
        } else if (now_ms - oled.started_ms[b] < SPLASH_MS) {
            v->view = FR_VIEW_LABEL;
            v->notice = FR_NOTICE_SPLASH;
        } else {
            v->notice = FR_NOTICE_NO_APP;
            v->step = (uint16_t)(now_ms / FR_DISPLAY_STEP_MS);
            v->place = b; /* the master is the rightmost, and the last */
            v->alert = alert_of(b);
        }
        return;
    }
    memcpy(out->name, c->name, sizeof out->name - 1);
    memcpy(out->text, c->text, sizeof out->text - 1);
    v->kind = (fr_kind_t)c->kind;
    v->alert = alert_of(b);
    /* While a hand is on the fader the level shown is where the hand has it. */
    v->level = c->touched ? c->position : c->target;
    v->muted = c->muted;
    const picture_t *was = &oled.sent[b];
    if (was->view.notice != FR_NOTICE_NONE || was->view.view == FR_VIEW_BLANK || strcmp(was->name, out->name) != 0 ||
        strcmp(was->text, out->text) != 0) {
        oled.words_ms[b] = now_ms;
    }
    v->step = (uint16_t)((now_ms - oled.words_ms[b]) / FR_DISPLAY_STEP_MS);
    if (v->view == FR_VIEW_METER) {
        /* In step on every display: the tall meters are then on the same
         * pages, which go out to all five together. */
        v->drift = (uint8_t)((now_ms / DRIFT_MS) % FR_DISPLAY_DRIFTS);
    }
    v->focus = in_focus(b, c, out, now_ms);
    for (int side = 0; side < 2; side++) {
        v->meter[side] = fr_device_meter(&device, p, side);
        v->peak[side] = fr_device_meter_peak(&device, p, side);
    }
}

/* The app coming or going brings its picture in from the left. */
static bool of_the_app(const fr_display_view_t *v)
{
    return v->notice == FR_NOTICE_NONE || v->notice == FR_NOTICE_EMPTY;
}

static void wipe_in(uint8_t b, uint32_t now_ms)
{
    const fr_display_view_t *was = &oled.sent[b].view;
    fr_display_view_t *v = &oled.next[b].view;
    uint8_t bit = (uint8_t)(1u << b);

    if (v->notice == FR_NOTICE_CALIBRATING || was->notice == FR_NOTICE_CALIBRATING || was->view == FR_VIEW_BLANK) {
        oled.wiping &= (uint8_t)~bit;
    } else if (of_the_app(was) != of_the_app(v)) {
        oled.wiping |= bit;
        oled.wipe_ms[b] = now_ms;
    }
    if (oled.wiping & bit) {
        uint32_t eighths = 1 + (now_ms - oled.wipe_ms[b]) / WIPE_MS;
        if (eighths < FR_DISPLAY_WIPES) {
            v->wipe = (uint8_t)eighths;
        } else {
            oled.wiping &= (uint8_t)~bit;
        }
    }
}

/* A little at a time: a page to all five displays takes about 6 ms, a whole
 * picture eight of those, and the rest of the loop must not wait that long.
 * One page, or one set of commands, a pass. The control tick interrupts it
 * freely: the displays wait for the clock. */
static void displays_step(uint32_t now_ms)
{
    uint8_t commands[32];

    /* Is anything plugged in? Asked once a second. */
    if (!oled.sending && now_ms - oled.probe_ms >= 1000u) {
        oled.probe_ms = now_ms;
        uint8_t nop = OLED_NOP;
        uint8_t present = oled_commands(0x1Fu, &nop, 1);
        oled.started &= present; /* one that went away starts again when it comes back */
        oled.present = present;
        uint8_t fresh = (uint8_t)(present & ~oled.started);
        if (fresh != 0) {
            /* Its start-up commands light it, and its memory holds noise: it
             * is put out again at once, and lit when its picture is whole. */
            oled_commands(fresh, commands, fr_display_init_commands(oled_type(), commands, sizeof commands));
            oled_commands(fresh, commands, fr_display_view_commands(FR_VIEW_BLANK, commands));
            oled.started |= fresh;
            oled.whole |= fresh;
            for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
                if ((fresh >> b) & 1u) {
                    picture_blank(&oled.sent[b]);
                    oled.started_ms[b] = now_ms;
                }
            }
        }
        return;
    }
    if (oled.present == 0) {
        return;
    }

    if (!oled.sending) {
        /* The two city scenes keep an even beat of their own; waiting for the
         * next frame would make them stutter. */
        uint32_t step = now_ms / FR_DISPLAY_STEP_MS;
        bool beat = false;
        for (uint8_t b = 0; b < BOARD_CHANNELS && step != oled.step; b++) {
            fr_notice_t notice = oled.sent[b].view.notice;
            beat = beat || notice == FR_NOTICE_NO_APP || notice == FR_NOTICE_EMPTY;
        }
        if (now_ms - oled.frame_ms < FRAME_MS && !beat) {
            return;
        }
        oled.step = step;
        oled.frame_ms = now_ms;
        fr_device_meter_step(&device, now_ms);
        bool any = false;
        for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
            uint8_t bit = (uint8_t)(1u << b);
            oled.dirty[b] = 0;
            if (!(oled.present & bit)) {
                continue;
            }
            picture_of(b, now_ms, &oled.next[b]);
            wipe_in(b, now_ms);
            oled.dirty[b] = (oled.whole & bit) ? 0xFFu
                                               : fr_display_changed_pages(&oled.sent[b].view, &oled.next[b].view);
            if ((oled.whole & bit) || oled.next[b].view.view != oled.sent[b].view.view) {
                oled.relight |= bit;
            }
            any = any || oled.dirty[b] != 0;
        }
        oled.whole = 0;
        oled.sending = any;
        if (!any && oled.relight != 0) {
            /* Only the brightness changed. */
            for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
                if ((oled.relight >> b) & 1u) {
                    picture_copy(&oled.sent[b], &oled.next[b]);
                }
            }
            oled_relight();
        }
        return;
    }

    /* The lowest page that any display still needs, to all five at once. */
    uint8_t wanted = 0;
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        wanted |= oled.dirty[b];
    }
    uint8_t page = 0;
    while (page < FR_DISPLAY_PAGES && !((wanted >> page) & 1u)) {
        page++;
    }
    if (page < FR_DISPLAY_PAGES) {
        const uint8_t *data[BOARD_CHANNELS];
        const uint8_t *any_page = NULL;
        for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
            data[b] = NULL;
            if (!((oled.present >> b) & 1u)) {
                continue; /* nobody there: it is sent another display's page, below */
            }
            /* A display with nothing new on this page is sent what it shows. */
            const picture_t *from = (oled.dirty[b] >> page) & 1u ? &oled.next[b] : &oled.sent[b];
            fr_display_render_page(&from->view, page, oled.page[b]);
            data[b] = oled.page[b];
            any_page = oled.page[b];
            oled.dirty[b] &= (uint8_t)~(1u << page);
        }
        for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
            if (data[b] == NULL) {
                data[b] = any_page;
            }
        }
        oled_commands(0x1Fu, commands, fr_display_page_commands(oled_type(), page, commands));
        board_oled_write(OLED_ADDRESS, OLED_PIXELS, data, FR_DISPLAY_WIDTH);
        return;
    }

    /* Every page is out: what was being sent is what is shown, and the
     * displays that were waiting for it are lit. */
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        if ((oled.present >> b) & 1u) {
            picture_copy(&oled.sent[b], &oled.next[b]);
        }
    }
    oled_relight();
    oled.sending = false;
}

/* ---- Keeping the settings ---------------------------------------------------------- */

/* Writing flash stops the chip for up to 60 ms, the control tick with it. So
 * the motors are told to stop first, and the write waits until they have. */
static void save_step(void)
{
    static uint8_t bytes[BOARD_STORE_BYTES];
    static uint8_t held_ms;

    if (!save_wanted) {
        return;
    }
    /* Not in the middle of a calibration: holding the motors off would end it. */
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        if (now.fader[b].cal_result == FR_CAL_WAITING || now.fader[b].cal_result == FR_CAL_RUNNING) {
            return;
        }
    }
    tick.hold_motors = true;
    if (!now.quiet || ++held_ms < 3) {
        return;
    }
    held_ms = 0;
    save_wanted = false;
    fr_settings_store(&settings, bytes);
    bool ok = board_store_write(bytes);
    tick.hold_motors = false;
    SAY("%s\r\n", ok ? "saved" : "NOT SAVED: the flash page did not read back as written");
}

/* A calibration that has finished: say how it went, and keep what it found. */
static void calibration_step(void)
{
    static uint8_t shown[BOARD_CHANNELS];

    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        uint8_t result = now.fader[b].cal_result;
        if (result == shown[b]) {
            continue;
        }
        shown[b] = result;
        switch ((fr_cal_result_t)result) {
        case FR_CAL_DONE: {
            uint32_t key = board_lock();
            settings.calibration.cal[b] = tick.motion.cal[b];
            board_unlock(key);
            const fr_fader_cal_t *c = &settings.calibration.cal[b];
            SAY("fader %s calibrated: stops at %u and %u, motor %s. Saving.\r\n", channel_name[b], (unsigned)c->raw_lo,
                (unsigned)c->raw_hi, c->motor_sign > 0 ? "forward raises the reading" : "forward lowers the reading");
            save_wanted = true;
            break;
        }
        case FR_CAL_NO_TRAVEL:
            SAY("fader %s NOT calibrated: the reading hardly moved. Is the motor cable on, and the fader free?\r\n",
                channel_name[b]);
            break;
        case FR_CAL_TIMEOUT:
            SAY("fader %s NOT calibrated: it never came to rest\r\n", channel_name[b]);
            break;
        case FR_CAL_NO_POWER:
            SAY("fader %s NOT calibrated: motor power went away\r\n", channel_name[b]);
            break;
        default:
            break;
        }
    }
}

/* ---- Console: what it prints -------------------------------------------------------- */

static const char *offer_text(fr_offer_t offer)
{
    switch (offer) {
    case FR_OFFER_500MA:
        return "0.5 A";
    case FR_OFFER_1A5:
        return "1.5 A";
    case FR_OFFER_3A:
        return "3 A";
    default:
        return "not read";
    }
}

static const char *barrel_text(fr_barrel_t barrel)
{
    switch (barrel) {
    case FR_BARREL_NONE:
        return "nothing plugged in";
    case FR_BARREL_BAND:
        return "between 2.5 and 8 V";
    case FR_BARREL_GOOD:
        return "good";
    default:
        return "over 16 V";
    }
}

static const char *why_text(fr_pwr_why_t why)
{
    switch (why) {
    case FR_PWR_STARTUP:
        return "off, for the first second";
    case FR_PWR_NO_READING:
        return "off, the analog inputs do not answer";
    case FR_PWR_SWITCHED_OFF:
        return "off, switched off here (b turns it on)";
    case FR_PWR_PORT_TOO_SMALL:
        return "off, this port offers under 1.5 A";
    case FR_PWR_BARREL_BAND:
        return "off, the barrel jack reads 2.5 to 8 V or just did";
    case FR_PWR_QUIESCING:
        return "off, about to start";
    case FR_PWR_BOOSTING:
        return "ON, 12 V pad should read 12.2 to 12.8 V";
    default:
        return "ON but held off by the barrel supply, 12 V pad should read 0.4 V under it";
    }
}

static uint16_t ilim_ma(void)
{
    uint16_t most = now.pw.ilim_max_ma;
    uint16_t want = settings.tuning.ilim_ma;
    if (most == 0) {
        return ILIM_MIN_MA; /* no motor power: the lowest, for whenever it comes */
    }
    return want < most ? want : most;
}

static void say_power(uint32_t now_ms, char mark)
{
    if (now.sense_ok) {
        SAY("%c%5u.%03u s  port offers %s (PC5 %u.%03u V)  barrel %u.%02u V, %s\r\n", mark, (unsigned)(now_ms / 1000u),
            (unsigned)(now_ms % 1000u), offer_text(now.pw.offer), (unsigned)(now.cc_mv / 1000u),
            (unsigned)(now.cc_mv % 1000u), (unsigned)(now.barrel_mv / 1000u), (unsigned)(now.barrel_mv % 1000u / 10u),
            barrel_text(now.pw.barrel));
    } else {
        SAY("%c%5u.%03u s  port and barrel not read\r\n", mark, (unsigned)(now_ms / 1000u), (unsigned)(now_ms % 1000u));
    }
    SAY("             boost %s\r\n", why_text(now.pw.why));
    bool stalled = false;
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        stalled = stalled || now.fader[b].stalled;
    }
    if (now.pw.faults != 0 || init_errors != 0 || stalled) {
        SAY("             FAULT:%s%s%s%s%s%s%s%s\r\n",
            (init_errors & BOARD_ERR_CLOCK) ? " 48 MHz clock did not start;" : "",
            (init_errors & BOARD_ERR_ADC) ? " analog converter did not start;" : "",
            (init_errors & BOARD_ERR_WATCHDOG) ? " watchdog not set, boost kept off;" : "",
            (now.pw.faults & FR_PWR_FAULT_READING) ? " analog inputs do not answer;" : "",
            (now.pw.faults & FR_PWR_FAULT_BARREL_BAND) ? " wrong supply in the barrel jack, 2.5 to 8 V;" : "",
            (now.pw.faults & FR_PWR_FAULT_BARREL_HIGH) ? " barrel supply over 16 V;" : "",
            (now.pw.faults & FR_PWR_FAULT_NO_POWER) ? " no power for the motors;" : "",
            stalled ? " a fader's motor was cut;" : "");
    }
}

static const char *fader_text(uint8_t b)
{
    if (now.fader[b].cal_result == FR_CAL_RUNNING || now.fader[b].cal_result == FR_CAL_WAITING) {
        return "cal ";
    }
    if (!now.fader[b].calibrated) {
        return "----";
    }
    switch ((fr_move_state_t)now.fader[b].state) {
    case FR_MOVE_MOVING:
        return "move";
    case FR_MOVE_BLOCKED:
        return "CUT ";
    default:
        return touched[b] ? "hand" : "rest";
    }
}

static void say_inputs(void)
{
    uint8_t buttons = board_buttons();
    uint16_t mv[BOARD_CHANNELS];
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        mv[b] = fr_adc_mv(now.wiper_raw[b], now.vdda_mv);
    }
    uint16_t limit = ilim_ma();
    SAY("             3.3 V analog %u.%03u V   VREF pad should read 0.%03u V (limit 0.%02u A)\r\n",
        (unsigned)(now.vdda_mv / 1000u), (unsigned)(now.vdda_mv % 1000u), (unsigned)limit, (unsigned)(limit / 10u));
    SAY("             wiper V  1 %u.%03u   2 %u.%03u   3 %u.%03u   4 %u.%03u   M %u.%03u\r\n", (unsigned)(mv[0] / 1000u),
        (unsigned)(mv[0] % 1000u), (unsigned)(mv[1] / 1000u), (unsigned)(mv[1] % 1000u), (unsigned)(mv[2] / 1000u),
        (unsigned)(mv[2] % 1000u), (unsigned)(mv[3] / 1000u), (unsigned)(mv[3] % 1000u), (unsigned)(mv[4] / 1000u),
        (unsigned)(mv[4] % 1000u));
    SAY("             fader    1 %s %4u   2 %s %4u   3 %s %4u   4 %s %4u   M %s %4u\r\n", fader_text(0),
        (unsigned)now.fader[0].level, fader_text(1), (unsigned)now.fader[1].level, fader_text(2),
        (unsigned)now.fader[2].level, fader_text(3), (unsigned)now.fader[3].level, fader_text(4),
        (unsigned)now.fader[4].level);
    SAY("             touch    1 %5u   2 %5u   3 %5u   4 %5u   M %5u   (0 = no reading)\r\n",
        (unsigned)lever_count(0), (unsigned)lever_count(1), (unsigned)lever_count(2), (unsigned)lever_count(3),
        (unsigned)lever_count(4));
    SAY("             buttons  1 %s  2 %s  3 %s  4 %s  M %s   displays %c%c%c%c%c\r\n", (buttons & 1u) ? "DOWN" : "up",
        (buttons & 2u) ? "DOWN" : "up", (buttons & 4u) ? "DOWN" : "up", (buttons & 8u) ? "DOWN" : "up",
        (buttons & 16u) ? "DOWN" : "up", (oled.present & 1u) ? '1' : '-', (oled.present & 2u) ? '2' : '-',
        (oled.present & 4u) ? '3' : '-', (oled.present & 8u) ? '4' : '-', (oled.present & 16u) ? 'M' : '-');
    const char *app = !usb_serial_open(USB_PORT_APP) ? "not connected"
                      : device.linked                ? "connected"
                                                     : "port open, no HELLO yet";
    SAY("             app      %s   lines taken %u, refused %u, answers not sent %u\r\n", app,
        (unsigned)link_count.taken, (unsigned)link_count.refused, (unsigned)link_count.unsent);
    SAY("             midi     to the app %u bytes, to a program %u bytes, lines dropped %u\r\n",
        (unsigned)midi_count.in, (unsigned)midi_count.out, (unsigned)midi_count.dropped);
    SAY("             control  %u of each 1000 us at most; interrupts held off %u us at most\r\n",
        (unsigned)board_control_longest_us(), (unsigned)board_lock_longest_us());
}

static const char *reset_text(uint8_t cause)
{
    switch (cause) {
    case BOARD_RESET_POWER_ON:
        return "power-up";
    case BOARD_RESET_PIN:
        return "the RESET button";
    case BOARD_RESET_WATCHDOG:
        return "the WATCHDOG: the firmware stopped running";
    case BOARD_RESET_SOFTWARE:
        return "software";
    case BOARD_RESET_LOADER:
        return "the loader (normal after loading firmware)";
    case BOARD_RESET_CHIP_LOADER:
        return "the chip's own loader (normal after a load through it)";
    default:
        return "an unknown cause";
    }
}

static void say_heading(void)
{
    uint32_t uid[3];
    board_uid(uid);
    SAY("\r\nfaderunner board, firmware %s. Last reset by %s.\r\n", VERSION, reset_text(board_reset_cause()));
    SAY("Chip %08X%08X%08X. Type a command and press Enter; ? lists them.\r\n", (unsigned)uid[0], (unsigned)uid[1],
        (unsigned)uid[2]);
    SAY("This is the console. The Windows app uses the board's other serial port.\r\n");
}

/* ---- Console: touchtest ------------------------------------------------------------- */

/* A count under this is a touch, by the settings in use. 0: no resting value yet. */
static uint16_t touch_limit(uint8_t b)
{
    return touch_state[b].primed ? (uint16_t)(touch_state[b].baseline * settings.tuning.touch.on_ratio) : 0;
}

static void trial_start(uint8_t b)
{
    uint16_t count;

    memset(&trial, 0, sizeof trial);
    trial.running = true;
    trial.hushed = true;
    trial.fader = b;
    trial.since_ms = board_millis() - TRIAL_MOVE_MS; /* the first move starts at once */
    trial.seen = board_touch_spied(&count);
    trial.low = UINT16_MAX;
    bench[b].active = true;
    bench[b].target = now.fader[b].level < FR_MAX_LEVEL / 2 ? 0 : FR_MAX_LEVEL;
    board_touch_spy((int8_t)fr_settings_signal(&settings.calibration, b));
    SAY("touchtest: fader %s, %u moves. Resting count %u, a touch is under %u\r\n", channel_name[b],
        (unsigned)TRIAL_MOVES, (unsigned)touch_state[b].baseline, (unsigned)touch_limit(b));
    SAY("ms, level, drive, count with the motor driven:\r\n");
}

static void trial_stop(void)
{
    if (!trial.running) {
        return;
    }
    trial.running = false;
    trial.since_ms = board_millis();
    board_touch_spy(-1);
    bench[trial.fader].active = false;
    if (trial.n == 0) {
        SAY("touchtest over: no reading finished with the motor driven (%u did not finish)\r\n", (unsigned)trial.blank);
        return;
    }
    SAY("touchtest over: %u readings with the motor driven: lowest %u, average %u, highest %u\r\n", (unsigned)trial.n,
        (unsigned)trial.low, (unsigned)(trial.sum / trial.n), (unsigned)trial.high);
    SAY("  resting %u; %u of them under %u, which is a touch; %u more did not finish\r\n",
        (unsigned)touch_state[trial.fader].baseline, (unsigned)trial.under, (unsigned)touch_limit(trial.fader),
        (unsigned)trial.blank);
}

/* Once a millisecond. */
static void trial_step(uint32_t now_ms)
{
    uint8_t b = trial.fader;
    uint16_t count;

    if (!trial.running) {
        if (trial.hushed && !touched[b] && now_ms - trial.since_ms >= TRIAL_HUSH_MS) {
            trial.hushed = false;
        }
        return;
    }
    uint32_t readings = board_touch_spied(&count);
    if (readings != trial.seen) {
        trial.seen = readings;
        if (count == 0) {
            trial.blank++;
        } else {
            trial.n++;
            trial.sum += count;
            trial.low = count < trial.low ? count : trial.low;
            trial.high = count > trial.high ? count : trial.high;
            trial.under += count < touch_limit(b) ? 1u : 0u;
        }
        SAY("%u %u %d %u\r\n", (unsigned)now_ms, (unsigned)now.fader[b].level, (int)now.fader[b].drive, (unsigned)count);
    }
    if (now_ms - trial.since_ms >= TRIAL_MOVE_MS) {
        if (trial.moves == TRIAL_MOVES) {
            trial_stop();
            return;
        }
        trial.moves++;
        trial.since_ms = now_ms;
        bench[b].target = bench[b].target ? 0 : FR_MAX_LEVEL;
    }
}

/* ---- Console: what it takes ---------------------------------------------------------- */

static const char *const help[] = {
    "i              the heading again, with the cause of the last reset\r\n",
    "b              the boost off, or on again\r\n",
    "cal N          calibrate a fader: N is 1 to 4, m for the master, or all. It runs to both stops\r\n",
    "move N LEVEL   send a fader to a level, 0 to 1000, app or no app\r\n",
    "free           give the faders back to the app\r\n",
    "flip N         count a fader's level from its other end\r\n",
    "swap N N       two faders whose signal cables are on each other's headers; again puts them back. Then cal both\r\n",
    "log N          print a fader's level, target and drive 50 times a second; log alone stops it\r\n",
    "touchtest N    run a fader end to end and print its touch readings with the motor driven\r\n",
    "click N LEVEL  a click under the hand as a fader's lever crosses a level; click N every STEP; click N off\r\n",
    "click ms VALUE the click's pulse: how long; also click duty, click gap, click hyst, click against, click along\r\n",
    "click          what is set and the pulses given; click off takes every click off\r\n",
    "displays       start the displays again, as if they had just been plugged in\r\n",
    "show           every setting and calibration\r\n",
    "set NAME VALUE change a setting; it is used at once and kept only after save\r\n",
    "save           keep the settings and calibrations through a power cut\r\n",
    "defaults       every setting back to what the firmware was built with; calibrations stay\r\n",
    "loader         restart into the loader, to load new firmware (make flash does it)\r\n",
    "loader chip    restart into the chip's own loader, which can replace the loader too\r\n",
};

static struct {
    char typed[48];
    uint8_t len;
    bool too_long;
    uint32_t typed_ms; /* when the last key came */
    uint8_t listing;  /* 0 nothing; else what is being listed: 1 help, 2 settings */
    uint8_t list_at;
    int8_t log;       /* the fader being logged, or -1 */
    uint32_t log_ms;
} console = {.log = -1};

/* The boost goes off, the console says what is happening, and the chip
 * restarts into the loader, or into the chip's own. Does not return. */
static void enter_loader(bool chips)
{
    tick.want_boost = false;
    tick.hold_motors = true;
    if (chips) {
        SAY("Restarting into the chip's loader: the board leaves USB and comes back as the chip's loader.\r\n");
        SAY("With nothing loaded it stays there. Unplug USB or tap RESET to come back.\r\n");
    } else {
        SAY("Restarting into the loader: the board leaves USB and comes back as the faderunner loader.\r\n");
        SAY("It stays there until firmware is loaded. Unplug USB or tap RESET to come back.\r\n");
    }
    /* The reset cuts USB off, so the text gets a moment to reach the PC first.
     * Short enough that the watchdog, which is not fed here, stays quiet. */
    uint32_t start = board_millis();
    while (board_millis() - start < 50u) {
        usb_task();
    }
    if (chips) {
        board_enter_chip_loader();
    } else {
        board_enter_loader();
    }
}

/* "1" to "4" and "m": a fader as the board counts them, or -1. */
static int fader_of(const char *word)
{
    if (word[0] >= '1' && word[0] <= '4' && word[1] == '\0') {
        return word[0] - '1';
    }
    if ((word[0] == 'm' || word[0] == 'M') && word[1] == '\0') {
        return 4;
    }
    return -1;
}

static bool number_of(const char *word, int32_t *value)
{
    bool negative = word[0] == '-';
    const char *p = word + (negative ? 1 : 0);
    if (*p == '\0') {
        return false;
    }
    int32_t v = 0;
    for (; *p; p++) {
        if (*p < '0' || *p > '9' || v > 100000000) {
            return false;
        }
        v = v * 10 + (*p - '0');
    }
    *value = negative ? -v : v;
    return true;
}

/* ---- Console: click ----------------------------------------------------------------- */

/* The click as the console has set it (fr_motion.h). None of it is a setting:
 * show does not list it, save does not keep it, and after a reset no fader
 * clicks and the pulse is fr_click_defaults again. */
static struct {
    fr_click_cfg_t pulse;
    fr_click_at_t at[BOARD_CHANNELS];
} click;

static bool clicks(uint8_t b)
{
    return click.at[b].level != 0 || click.at[b].step != 0;
}

/* The pulse, to the tick. */
static void click_pulse_apply(void)
{
    fr_click_clamp(&click.pulse);
    uint32_t key = board_lock();
    tick.motion.click = click.pulse;
    board_unlock(key);
}

/* Where a fader clicks, to the tick. */
static void click_at_apply(uint8_t b, uint16_t level, uint16_t step)
{
    click.at[b] = (fr_click_at_t){.level = level, .step = step};
    uint32_t key = board_lock();
    fr_motion_click_at(&tick.motion, b, level, step);
    board_unlock(key);
}

static void say_click_pulse(void)
{
    SAY("click pulse: %u ms at %u thousandths, %s the lever's motion; gap %u ms, hyst %u levels\r\n",
        (unsigned)click.pulse.ms, (unsigned)(click.pulse.duty * 1000.0f + 0.5f), click.pulse.along ? "along" : "against",
        (unsigned)click.pulse.gap_ms, (unsigned)click.pulse.hyst);
}

/* One fader's click and what has come of it, as part of a line. */
static void say_click_at(uint8_t b)
{
    if (click.at[b].step != 0) {
        SAY("%s every %u, ", channel_name[b], (unsigned)click.at[b].step);
    } else {
        SAY("%s at %u, ", channel_name[b], (unsigned)click.at[b].level);
    }
    SAY("%u given, %u passed over", (unsigned)now.fader[b].click_given, (unsigned)now.fader[b].click_passed);
}

/* The report's line on the clicks. Nothing while no fader has one. */
static void say_clicks(void)
{
    bool any = false;
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        if (clicks(b)) {
            SAY(any ? "   " : "             click    ");
            say_click_at(b);
            any = true;
        }
    }
    if (any) {
        SAY("\r\n");
    }
}

/* Two faders' wiper and lever, read from each other's headers. What is known
 * of the two is dropped: their calibration was made on the other's travel,
 * and the resting touch count is the other lever's. */
static void swap_command(uint8_t a, uint8_t b)
{
    for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
        uint8_t cal = now.fader[i].cal_result;
        if (cal == FR_CAL_RUNNING || cal == FR_CAL_WAITING) {
            SAY("not while a fader is being calibrated\r\n");
            return;
        }
        if (touched[i]) {
            SAY("a hand is on fader %s: let go first\r\n", channel_name[i]);
            return;
        }
    }
    trial_stop();
    uint8_t changed = fr_settings_swap(&settings.calibration, a, b);
    apply_settings(true);
    for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
        if ((changed >> i) & 1u) {
            memset(&touch_state[i], 0, sizeof touch_state[i]);
            bench[i].active = false;
        }
    }
    SAY("signals of %s and %s %s; cal both, which saves it\r\n", channel_name[a], channel_name[b],
        settings.calibration.swapped ? "swapped" : "on their own headers again");
}

static void click_command(int words, char *const word[])
{
    int fader = fader_of(word[1]);
    int32_t value = 0;

    if (words == 1) {
        say_click_pulse();
        bool any = false;
        for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
            if (clicks(b)) {
                SAY("  fader ");
                say_click_at(b);
                SAY("\r\n");
                any = true;
            }
        }
        if (!any) {
            SAY("  no fader clicks: click N LEVEL or click N every STEP\r\n");
        }
    } else if (words == 2 && strcmp(word[1], "off") == 0) {
        for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
            click_at_apply(b, 0, 0);
        }
        SAY("no fader clicks\r\n");
    } else if (fader >= 0 && words == 3 && strcmp(word[2], "off") == 0) {
        click_at_apply((uint8_t)fader, 0, 0);
        SAY("fader %s does not click\r\n", channel_name[fader]);
    } else if (fader >= 0 && (words == 3 || (words == 4 && strcmp(word[2], "every") == 0)) &&
               number_of(word[words - 1], &value)) {
        uint16_t level = words == 3 && value > 0 && value <= 1000 ? (uint16_t)value : 0;
        uint16_t step = words == 4 && value > 0 && value <= 1000 ? (uint16_t)value : 0;
        if (!now.fader[fader].calibrated) {
            SAY("fader %s is not calibrated: cal %s first\r\n", channel_name[fader], word[1]);
        } else if (!fr_click_at_ok(level, step)) {
            SAY("not there: a level is %u to %u, a step %u to 500\r\n", (unsigned)FR_CLICK_END,
                (unsigned)(FR_MAX_LEVEL - FR_CLICK_END), (unsigned)FR_CLICK_STEP_MIN);
        } else {
            click_pulse_apply();
            click_at_apply((uint8_t)fader, level, step);
            if (step != 0) {
                SAY("fader %s clicks every %u levels under a finger; click %s off ends it\r\n", channel_name[fader],
                    (unsigned)step, word[1]);
            } else {
                SAY("fader %s clicks at %u under a finger; click %s off ends it\r\n", channel_name[fader],
                    (unsigned)level, word[1]);
            }
            say_click_pulse();
        }
    } else if (words == 2 && (strcmp(word[1], "against") == 0 || strcmp(word[1], "along") == 0)) {
        click.pulse.along = word[1][1] == 'l';
        click_pulse_apply();
        say_click_pulse();
    } else if (words == 3 && number_of(word[2], &value) && value >= 0 && value <= 60000 &&
               (strcmp(word[1], "ms") == 0 || strcmp(word[1], "duty") == 0 || strcmp(word[1], "gap") == 0 ||
                strcmp(word[1], "hyst") == 0)) {
        /* Out of its range, a number is brought to the nearest end, as set does it. */
        if (word[1][0] == 'm') {
            click.pulse.ms = (uint16_t)value;
        } else if (word[1][0] == 'd') {
            click.pulse.duty = (float)value / 1000.0f;
        } else if (word[1][0] == 'g') {
            click.pulse.gap_ms = (uint16_t)value;
        } else {
            click.pulse.hyst = (uint16_t)value;
        }
        click_pulse_apply();
        say_click_pulse();
    } else {
        SAY("not a click: ? lists what click takes\r\n");
    }
}

static void command(char *text)
{
    char *word[4] = {"", "", "", ""};
    int words = 0;
    for (char *p = text; *p && words < 4;) {
        while (*p == ' ') {
            p++;
        }
        if (*p == '\0') {
            break;
        }
        word[words++] = p;
        while (*p && *p != ' ') {
            p++;
        }
        if (*p) {
            *p++ = '\0';
        }
    }
    if (words == 0) {
        return;
    }
    const char *verb = word[0];
    int fader = fader_of(word[1]);
    int32_t value = 0;

    if (strcmp(verb, "i") == 0) {
        say_heading();
    } else if (strcmp(verb, "?") == 0 || strcmp(verb, "help") == 0) {
        console.listing = 1;
        console.list_at = 0;
    } else if (strcmp(verb, "b") == 0) {
        tick.want_boost = !tick.want_boost;
        SAY("boost switched %s from here\r\n", tick.want_boost ? "on" : "off");
    } else if (strcmp(verb, "loader") == 0 && words == 1) {
        enter_loader(false);
    } else if (strcmp(verb, "loader") == 0 && words == 2 && strcmp(word[1], "chip") == 0) {
        enter_loader(true);
    } else if (strcmp(verb, "cal") == 0 && (fader >= 0 || strcmp(word[1], "all") == 0)) {
        bool hand = false;
        for (int b = 0; b < BOARD_CHANNELS; b++) {
            hand = hand || ((fader < 0 || fader == b) && touched[b]);
        }
        if (now.pw.movers_max == 0) {
            SAY("no motor power: nothing can be calibrated (see the boost line)\r\n");
        } else if (hand) {
            SAY("a hand is on it: let go first\r\n");
        } else {
            trial_stop();
            uint32_t key = board_lock();
            for (int b = 0; b < BOARD_CHANNELS; b++) {
                if (fader < 0 || fader == b) {
                    fr_motion_calibrate(&tick.motion, (uint8_t)b);
                }
            }
            board_unlock(key);
            SAY("calibrating: keep hands off until it reports\r\n");
        }
    } else if (strcmp(verb, "move") == 0 && fader >= 0 && number_of(word[2], &value) && value >= 0 && value <= 1000) {
        if (!now.fader[fader].calibrated) {
            SAY("fader %s is not calibrated: cal %s first\r\n", channel_name[fader], word[1]);
        } else {
            trial_stop();
            bench[fader].active = true;
            bench[fader].target = (uint16_t)value;
            SAY("fader %s to %u\r\n", channel_name[fader], (unsigned)value);
        }
    } else if (strcmp(verb, "free") == 0) {
        trial_stop();
        memset(bench, 0, sizeof bench);
        SAY("the faders are the app's again\r\n");
    } else if (strcmp(verb, "flip") == 0 && fader >= 0) {
        settings.calibration.flip[fader] = !settings.calibration.flip[fader];
        apply_settings(false);
        SAY("fader %s counts from its %s end; save keeps it\r\n", channel_name[fader],
            settings.calibration.flip[fader] ? "other" : "usual");
    } else if (strcmp(verb, "swap") == 0 && fader >= 0 && fader_of(word[2]) >= 0 && fader_of(word[2]) != fader) {
        swap_command((uint8_t)fader, (uint8_t)fader_of(word[2]));
    } else if (strcmp(verb, "log") == 0) {
        console.log = (int8_t)fader;
    } else if (strcmp(verb, "touchtest") == 0 && fader >= 0) {
        uint8_t cal = now.fader[fader].cal_result;
        if (!now.fader[fader].calibrated || cal == FR_CAL_RUNNING || cal == FR_CAL_WAITING) {
            SAY("fader %s is not calibrated: cal %s first\r\n", channel_name[fader], word[1]);
        } else if (now.pw.movers_max == 0) {
            SAY("no motor power: nothing can be moved (see the boost line)\r\n");
        } else if (touched[fader]) {
            SAY("a hand is on it: let go first\r\n");
        } else {
            trial_stop();
            console.log = -1;
            trial_start((uint8_t)fader);
        }
    } else if (strcmp(verb, "click") == 0) {
        click_command(words, word);
    } else if (strcmp(verb, "displays") == 0) {
        oled.started = 0;
        SAY("displays start again within a second\r\n");
    } else if (strcmp(verb, "show") == 0) {
        console.listing = 2;
        console.list_at = 0;
    } else if (strcmp(verb, "set") == 0 && words >= 3 && number_of(word[2], &value)) {
        if (fr_settings_set(&settings, word[1], value)) {
            (void)fr_settings_get(&settings, word[1], &value);
            apply_settings(false);
            if (strcmp(word[1], "oled") == 0) {
                oled.started = 0; /* the other kind of display starts differently */
            }
            SAY("%s is %ld; save keeps it\r\n", word[1], (long)value);
        } else {
            SAY("no setting called %s: show lists them\r\n", word[1]);
        }
    } else if (strcmp(verb, "save") == 0) {
        save_wanted = true;
    } else if (strcmp(verb, "defaults") == 0) {
        fr_calibration_t keep = settings.calibration;
        fr_settings_defaults(&settings);
        settings.calibration = keep;
        apply_settings(false);
        SAY("settings back to the built-in ones; save keeps that\r\n");
    } else {
        SAY("not a command: %s. ? lists them\r\n", verb);
    }
}

/* Long lists go out a little a pass, so that they never crowd out the
 * report or overrun what the PC has taken: three of the settings' short
 * lines, or one of the help's long ones. */
static void listing_step(void)
{
    int most = console.listing == 1 ? 1 : 3;
    for (int lines = 0; lines < most && console.listing != 0; lines++) {
        if (console.listing == 1) {
            if (console.list_at >= sizeof help / sizeof help[0]) {
                console.listing = 0;
                break;
            }
            SAY("%s", help[console.list_at]);
        } else {
            size_t count = fr_settings_count();
            if (console.list_at < count) {
                const char *name = fr_settings_name(console.list_at);
                int32_t value = 0;
                (void)fr_settings_get(&settings, name, &value);
                SAY("  %-12s %ld\r\n", name, (long)value);
            } else if (console.list_at < count + BOARD_CHANNELS) {
                uint8_t b = (uint8_t)(console.list_at - count);
                const fr_fader_cal_t *c = &settings.calibration.cal[b];
                if (c->motor_sign == 0) {
                    SAY("  fader %s      not calibrated\r\n", channel_name[b]);
                } else {
                    SAY("  fader %s      stops %u and %u, motor %s%s\r\n", channel_name[b], (unsigned)c->raw_lo,
                        (unsigned)c->raw_hi, c->motor_sign > 0 ? "forward" : "reversed",
                        settings.calibration.flip[b] ? ", flipped" : "");
                }
            } else if (console.list_at == count + BOARD_CHANNELS && settings.calibration.swapped != 0) {
                uint8_t pair = settings.calibration.swapped;
                SAY("  signals of %s and %s swapped\r\n", channel_name[(pair & 0x0Fu) - 1u], channel_name[(pair >> 4) - 1u]);
            } else {
                console.listing = 0;
                break;
            }
        }
        console.list_at++;
    }
}

static void console_task(uint32_t now_ms)
{
    static bool was_open;
    static uint32_t last_report_ms;
    static fr_power_out_t shown;
    static bool shown_linked;

    bool open = usb_serial_open(USB_PORT_CONSOLE);
    if (!open) {
        was_open = false;
        return;
    }
    if (!was_open) {
        was_open = true;
        usb_serial_discard(USB_PORT_CONSOLE);
        console.len = 0;
        console.too_long = false;
        console.listing = 0;
        console.log = -1; /* a terminal that opens the port gets the report, whatever the last one left running */
        say_heading();
        say_power(now_ms, ' ');
        shown = now.pw;
        shown_linked = app_linked();
        last_report_ms = now_ms;
    }

    /* What is typed is sent back, so that it shows in any terminal. Backspace
     * takes a character off; Ctrl+U or Ctrl+C forgets the line. */
    for (int c = usb_serial_read(USB_PORT_CONSOLE); c >= 0; c = usb_serial_read(USB_PORT_CONSOLE)) {
        console.typed_ms = now_ms;
        if (c == '\r' || c == '\n') {
            console.typed[console.len] = '\0';
            if (console.len != 0) {
                SAY("\r\n");
            }
            if (!console.too_long && console.len != 0) {
                command(console.typed);
            }
            console.len = 0;
            console.too_long = false;
        } else if (c == 0x08 || c == 0x7F) {
            if (console.len != 0) {
                console.len--;
                SAY("\b \b");
            }
        } else if (c == 0x15 || c == 0x03) {
            if (console.len != 0) {
                SAY(" (dropped)\r\n");
            }
            console.len = 0;
            console.too_long = false;
        } else if (c < 0x20 || c > 0x7E) {
            /* not something a command is made of */
        } else if (console.len + 1u < sizeof console.typed) {
            console.typed[console.len++] = (char)c;
            SAY("%c", c);
        } else {
            console.too_long = true; /* no command is this long: the whole line is dropped */
        }
    }
    /* The once-a-second report waits while a line is being typed, for a
     * quarter of a minute at most. */
    bool typing = console.len != 0 && now_ms - console.typed_ms < 15000u;

    listing_step();

    /* Anything about the power changing is said at once, marked with a star,
     * so the moment of a switchover shows in the log. */
    if (now.pw.why != shown.why || now.pw.offer != shown.offer || now.pw.barrel != shown.barrel ||
        now.pw.faults != shown.faults) {
        shown = now.pw;
        say_power(now_ms, '*');
    }
    /* So is the app coming and going. */
    if (app_linked() != shown_linked) {
        shown_linked = !shown_linked;
        SAY("*%5u.%03u s  app %s\r\n", (unsigned)(now_ms / 1000u), (unsigned)(now_ms % 1000u),
            shown_linked ? "connected" : "gone");
    }

    if (console.log >= 0) {
        /* One fader, for tuning: time, level, target, drive in thousandths, state. */
        if (now_ms - console.log_ms >= 20u) {
            console.log_ms = now_ms;
            uint8_t b = (uint8_t)console.log;
            SAY("%u %u %u %d %s\r\n", (unsigned)now_ms, (unsigned)now.fader[b].level, (unsigned)tick.target[b],
                (int)now.fader[b].drive, fader_text(b));
        }
    } else if (now_ms - last_report_ms >= 1000u && console.listing == 0 && !typing && !trial.running) {
        last_report_ms = now_ms;
        say_power(now_ms, ' ');
        say_inputs();
        say_clicks();
    }
}

/* ---- Status LEDs ------------------------------------------------------------------- */

static void leds_step(uint32_t now_ms)
{
    bool stalled = false;
    for (uint8_t b = 0; b < BOARD_CHANNELS; b++) {
        stalled = stalled || now.fader[b].stalled;
    }
    board_led_fault(now.pw.faults != 0 || init_errors != 0 || stalled);
    if (!usb_on) {
        board_led_link((now_ms / 100u) & 1u); /* fast blink: running, and USB cannot start */
    } else if (app_linked()) {
        board_led_link(true);
    } else {
        board_led_link((now_ms / 500u) & 1u); /* slow blink: running, no app */
    }
}

/* ---- Main ------------------------------------------------------------------------- */

int main(void)
{
    static uint8_t bytes[BOARD_STORE_BYTES];

    init_errors = board_init();

    board_store_read(bytes);
    (void)fr_settings_load(&settings, bytes);
    fr_power_init(&tick.power, 0);
    fr_motion_init(&tick.motion, &settings.tuning.motion, settings.calibration.cal, settings.calibration.flip);
    apply_settings(false); /* which header each fader's signals are on */
    click.pulse = tick.motion.click; /* as built, and no fader clicks: nothing of the click is kept */
    fr_device_init(&device, VERSION, link_send, NULL);
    fr_framer_init(&framer);
    board_ilim_set(ILIM_MIN_MA, 3300);
    board_control_start();

    usb_on = !(init_errors & BOARD_ERR_CLOCK);
    if (usb_on) {
        usb_start();
    }

    uint32_t last_ms = board_millis();
    uint32_t last_ilim_ms = last_ms;
    uint16_t ilim_set = ILIM_MIN_MA;
    uint32_t ticks_seen = board_control_ticks();
    bool well = false;
    for (;;) {
        if (usb_on) {
            usb_task();
        }

        uint32_t now_ms = board_millis();
        if (now_ms != last_ms) {
            last_ms = now_ms;
            snapshot();

            /* The watchdog is fed here and nowhere else in the loop, and only
             * when the control tick has run since the last time: it stays
             * quiet only while the power rules are being applied and the
             * motors minded. If the tick stops, the reset that follows
             * within a third of a second lets go of the boost and of every
             * driver input. */
            uint32_t ticks = board_control_ticks();
            if (ticks != ticks_seen) {
                ticks_seen = ticks;
                board_watchdog_feed();
                /* The loader counts the starts that the watchdog ended and
                 * stops starting the firmware after three in a row
                 * (docs/loader.md). Five seconds of this is a start that
                 * was not one of those. */
                if (!well && now_ms >= WELL_AFTER_MS) {
                    well = true;
                    board_firmware_well();
                }
            }

            faders_step(now_ms);
            buttons_step(now_ms);
            calibration_step();
            trial_step(now_ms);
            save_step();
            leds_step(now_ms);
        }
        touch_step(now_ms);

        /* The motor current limit follows the port's offer at once, and the
         * measured 3.3 V supply four times a second. */
        if (ilim_ma() != ilim_set || now_ms - last_ilim_ms >= 250u) {
            last_ilim_ms = now_ms;
            ilim_set = ilim_ma();
            board_ilim_set(ilim_set, now.vdda_mv);
        }
        if (usb_on) {
            link_task(now_ms);
            midi_task();
            console_task(now_ms);
        }
        displays_step(now_ms);
    }
}
