/* Tests for the firmware core that run on the PC: `make -C firmware/test/host`.
 * The protocol cases mirror the Windows app's tests, so both ends are held to
 * the same lines. */
#include <math.h>
#include <stdio.h>
#include <string.h>

#include "fr_control.h"
#include "fr_device.h"
#include "fr_protocol.h"

static int checks, failures;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); \
        } \
    } while (0)

/* ---- helpers ---------------------------------------------------------------------- */

static bool decode_text(const char *line, fr_msg_t *msg)
{
    return fr_decode(line, strlen(line), msg);
}

/* Appends the right CRC to a body, so a test can check content rules on their own. */
static bool decode_body(const char *body, fr_msg_t *msg)
{
    char line[200];
    snprintf(line, sizeof line, "%s*%04X", body, (unsigned)fr_crc16((const uint8_t *)body, strlen(body)));
    return decode_text(line, msg);
}

static bool round_trip(const fr_msg_t *in, fr_msg_t *out)
{
    char line[FR_MAX_LINE + 1];
    size_t n = fr_encode(in, line, sizeof line);
    return n > 0 && line[n - 1] == '\n' && fr_decode(line, n - 1, out);
}

#define MAX_SENT 16
static fr_msg_t sent[MAX_SENT];
static int sent_count;

static void capture(const fr_msg_t *msg, void *ctx)
{
    (void)ctx;
    if (sent_count < MAX_SENT) {
        sent[sent_count++] = *msg;
    }
}

static fr_msg_t pc(fr_msg_type_t type, uint8_t channel, uint16_t level)
{
    fr_msg_t m = {0};
    m.type = type;
    m.channel = channel;
    m.level = level;
    m.version = FR_PROTOCOL_VERSION;
    return m;
}

static void linked_device(fr_device_t *d)
{
    fr_device_init(d, "test", capture, NULL);
    fr_msg_t hello = pc(FR_MSG_HELLO, 0, 0);
    fr_device_on_message(d, &hello, 0);
    fr_msg_t slot = pc(FR_MSG_SLOT, 1, 800);
    slot.flag = true;
    strcpy(slot.text, "Firefox");
    fr_device_on_message(d, &slot, 0);
    sent_count = 0;
}

/* ---- protocol --------------------------------------------------------------------- */

static void test_protocol(void)
{
    fr_msg_t m, out;
    char line[FR_MAX_LINE + 1];

    CHECK(fr_crc16((const uint8_t *)"123456789", 9) == 0x29B1);

    /* The example in docs/protocol.md. */
    m = pc(FR_MSG_LEVEL, 2, 575);
    CHECK(fr_encode(&m, line, sizeof line) == 15);
    CHECK(strcmp(line, "LVL,2,575*ECC8\n") == 0);

    m = pc(FR_MSG_HELLO, 0, 0);
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_HELLO && out.version == FR_PROTOCOL_VERSION);

    m = pc(FR_MSG_DEVICE_HELLO, 0, 0);
    m.channels = 5;
    strcpy(m.text, "0.1.0");
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_DEVICE_HELLO && out.channels == 5 && strcmp(out.text, "0.1.0") == 0);

    m = pc(FR_MSG_SLOT, 3, 425);
    m.flag = true;
    m.muted = true;
    strcpy(m.text, "Halo, Reach");
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_SLOT && out.channel == 3 && out.flag && out.muted
          && out.level == 425 && strcmp(out.text, "Halo, Reach") == 0);

    m = pc(FR_MSG_SLOT, 4, 0);
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_SLOT && !out.flag && out.text[0] == '\0');

    /* What a channel holds: every kind comes back, and there is no seventh. */
    for (unsigned kind = 0; kind <= FR_KIND_MAX; kind++) {
        m = pc(FR_MSG_SLOT, 2, 300);
        m.flag = true;
        m.kind = (uint8_t)kind;
        strcpy(m.text, "It");
        CHECK(round_trip(&m, &out) && out.type == FR_MSG_SLOT && out.kind == kind && out.level == 300
              && strcmp(out.text, "It") == 0);
    }
    m.kind = FR_KIND_MAX + 1;
    CHECK(fr_encode(&m, line, sizeof line) == 0);

    m = pc(FR_MSG_MUTE, 1, 0);
    m.muted = true;
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_MUTE && out.channel == 1 && out.muted);

    m = pc(FR_MSG_TOUCH, 4, 0);
    m.flag = true;
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_TOUCH && out.channel == 4 && out.flag);

    m = pc(FR_MSG_POSITION, 0, 1000);
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_POSITION && out.level == 1000);

    m = pc(FR_MSG_BUTTON, 3, 0);
    m.flag = true;
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_BUTTON && out.channel == 3 && out.flag);
    m.flag = false;
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_BUTTON && out.channel == 3 && !out.flag);

    m = pc(FR_MSG_LED, 2, 0);
    m.mode = FR_LED_BLINK_FAST;
    m.brightness = 40;
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_LED && out.channel == 2 && out.mode == FR_LED_BLINK_FAST
          && out.brightness == 40);
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strncmp(line, "LED,2,4,40*", 11) == 0);
    m.mode = FR_LED_MODE_MAX + 1; /* not a mode: nothing is written */
    CHECK(fr_encode(&m, line, sizeof line) == 0);

    m = pc(FR_MSG_METER, 0, 0);
    for (int i = 0; i < FR_METER_BARS; i++) {
        m.meter[i] = (uint8_t)(i * 11);
    }
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_METER && memcmp(out.meter, m.meter, sizeof m.meter) == 0);
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strncmp(line, "METER,0,11,22,33,44,55,66,77,88,99*", 35) == 0);
    memset(m.meter, 255, sizeof m.meter); /* over the top: sent as a full bar */
    CHECK(round_trip(&m, &out) && out.meter[0] == FR_MAX_METER && out.meter[FR_METER_BARS - 1] == FR_MAX_METER);

    m = pc(FR_MSG_TEXT, 4, 0);
    strcpy(m.text, "Artist, Title");
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_TEXT && out.channel == 4 && strcmp(out.text, "Artist, Title") == 0);
    m.text[0] = '\0';
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_TEXT && out.text[0] == '\0');
    /* A long second line is cut to 64 bytes, and that still fits a line. */
    memset(m.text, 'W', FR_MAX_TEXT);
    m.text[FR_MAX_TEXT] = '\0';
    CHECK(round_trip(&m, &out) && strlen(out.text) == FR_MAX_SECOND_LINE);

    m = pc(FR_MSG_PING, 0, 0);
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_PING);
    m = pc(FR_MSG_PONG, 0, 0);
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_PONG);

    m = pc(FR_MSG_LOG, 0, 0);
    strcpy(m.text, "touch baseline 412");
    CHECK(round_trip(&m, &out) && out.type == FR_MSG_LOG && strcmp(out.text, "touch baseline 412") == 0);

    /* The version 2 lines, whole, CRC included. The Windows app's tests hold
     * the same five lines, so the two encoders agree byte for byte. */
    m = pc(FR_MSG_BUTTON, 3, 0);
    m.flag = true;
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "BTN,3,1*6544\n") == 0);
    m = pc(FR_MSG_LED, 2, 0);
    m.mode = FR_LED_BLINK_FAST;
    m.brightness = 40;
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "LED,2,4,40*5486\n") == 0);
    m = pc(FR_MSG_METER, 0, 0);
    for (int i = 0; i < FR_METER_BARS; i++) {
        m.meter[i] = (uint8_t)(i * 11);
    }
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "METER,0,11,22,33,44,55,66,77,88,99*A81C\n") == 0);
    m = pc(FR_MSG_TEXT, 4, 0);
    strcpy(m.text, "Artist, Title");
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "TEXT,4,Artist, Title*0181\n") == 0);
    m = pc(FR_MSG_HELLO, 0, 0);
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "HELLO,4*29B3\n") == 0);
    m = pc(FR_MSG_SLOT, 0, 800);
    m.flag = true;
    m.kind = FR_KIND_OUTPUT;
    strcpy(m.text, "Speakers");
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "SLOT,0,1,800,0,1,Speakers*FB02\n") == 0);
    m = pc(FR_MSG_SLOT, 4, 502);
    m.flag = m.muted = true;
    m.kind = FR_KIND_LIGHT;
    strcpy(m.text, "Couch lamp");
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "SLOT,4,1,502,1,3,Couch lamp*ED88\n") == 0);

    m = pc(FR_MSG_SLOT, 1, 580);
    m.flag = true;
    m.kind = FR_KIND_TRACK;
    strcpy(m.text, "Drums");
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "SLOT,1,1,580,0,4,Drums*335C\n") == 0);
    m = pc(FR_MSG_SLOT, 0, 1000);
    m.flag = m.muted = true;
    m.kind = FR_KIND_CONTROLLER;
    strcpy(m.text, "Drive");
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "SLOT,0,1,1000,1,5,Drive*66DC\n") == 0);

    /* MIDI, both ways: the manual's own example of a fader at a position, and
     * the most that a line takes, of every value a byte can have. */
    m = pc(FR_MSG_MIDI, 0, 0);
    m.midi_len = 3;
    memcpy(m.midi, "\xE0\x40\x55", 3);
    CHECK(fr_encode(&m, line, sizeof line) > 0 && strcmp(line, "MIDI,E04055*26E8\n") == 0);
    for (int first = 0; first < 256; first += FR_MAX_MIDI) {
        m.midi_len = FR_MAX_MIDI;
        for (int i = 0; i < FR_MAX_MIDI; i++) {
            m.midi[i] = (uint8_t)(first + i);
        }
        CHECK(fr_encode(&m, line, sizeof line) == FR_MAX_LINE - 1);
        CHECK(round_trip(&m, &out) && out.type == FR_MSG_MIDI && out.midi_len == FR_MAX_MIDI
              && memcmp(out.midi, m.midi, FR_MAX_MIDI) == 0);
    }
    m.midi_len = 0;
    CHECK(fr_encode(&m, line, sizeof line) == 0);
    m.midi_len = FR_MAX_MIDI + 1;
    CHECK(fr_encode(&m, line, sizeof line) == 0);

    /* A name loses '*' and control characters. */
    m = pc(FR_MSG_SLOT, 1, 500);
    m.flag = true;
    strcpy(m.text, "a*b\tc\n");
    CHECK(round_trip(&m, &out) && strcmp(out.text, "abc") == 0);

    /* A long name is cut to 24 bytes without splitting a two-byte character. */
    memset(m.text, 'x', 23);
    strcpy(m.text + 23, "\xC3\xA9tail");
    CHECK(round_trip(&m, &out) && strlen(out.text) == 23);

    /* Nothing encodes to more than the maximum line. */
    m = pc(FR_MSG_LOG, 0, 0);
    memset(m.text, 'W', FR_MAX_TEXT);
    m.text[FR_MAX_TEXT] = '\0';
    CHECK(fr_encode(&m, line, sizeof line) == FR_MAX_LINE);

    /* A carriage return before the newline is ignored. */
    CHECK(decode_text("PING*6427\r", &out) == decode_text("PING*6427", &out));
    m = pc(FR_MSG_PING, 0, 0);
    size_t n = fr_encode(&m, line, sizeof line);
    line[n - 1] = '\r';
    CHECK(fr_decode(line, n, &out) && out.type == FR_MSG_PING);

    /* Damaged lines. */
    CHECK(!decode_text("LVL,2,575*0000", &out));
    CHECK(!decode_text("LVL,2,575", &out));
    CHECK(!decode_text("LVL,2,575*ECC", &out));
    CHECK(!decode_text("*ECC8", &out));
    CHECK(decode_text("LVL,2,575*ECC8", &out) && out.type == FR_MSG_LEVEL && out.channel == 2 && out.level == 575);

    /* Well-framed lines with bad content. */
    CHECK(!decode_body("NOPE,1", &out));
    CHECK(!decode_body("LVL,5,100", &out));
    CHECK(!decode_body("LVL,1,1001", &out));
    CHECK(!decode_body("LVL,1", &out));
    CHECK(!decode_body("LVL,1,2,3", &out));
    CHECK(!decode_body("MUTE,1,2", &out));
    CHECK(!decode_body("LVL,-1,5", &out));
    CHECK(!decode_body("PING,1", &out));
    CHECK(!decode_body("BTN", &out));
    CHECK(!decode_body("BTN,1", &out));     /* version 1's form: no pressed flag */
    CHECK(!decode_body("BTN,1,2", &out));
    CHECK(!decode_body("SLOT,1,1,500,0,Firefox", &out)); /* version 2's form: no kind */
    CHECK(!decode_body("SLOT,1,1,500,0,Halo, Reach", &out));
    CHECK(!decode_body("SLOT,1,1,500,0,6,Firefox", &out)); /* no such kind */
    CHECK(!decode_body("SLOT,1,1,500,0,,Firefox", &out));
    CHECK(!decode_body("SLOT,1,1,500,0,0", &out)); /* the name's field has to be there, even if empty */
    CHECK(decode_body("SLOT,1,0,0,0,0,", &out) && out.type == FR_MSG_SLOT && !out.flag && out.text[0] == '\0');
    CHECK(decode_body("SLOT,1,1,500,0,3,Lamp, left", &out) && out.kind == FR_KIND_LIGHT
          && strcmp(out.text, "Lamp, left") == 0);
    CHECK(!decode_body("LED,1,6,50", &out)); /* no such mode */
    CHECK(!decode_body("LED,1,2,101", &out));
    CHECK(!decode_body("LED,5,2,50", &out));
    CHECK(!decode_body("LED,1,2", &out));
    CHECK(!decode_body("LED,1,2,50,1", &out));
    CHECK(!decode_body("METER,1,2,3,4,5,6,7,8,9", &out));       /* nine bars */
    CHECK(!decode_body("METER,1,2,3,4,5,6,7,8,9,10,11", &out)); /* eleven */
    CHECK(!decode_body("METER,1,2,3,4,5,6,7,8,9,101", &out));
    CHECK(!decode_body("METER", &out));
    CHECK(!decode_body("TEXT,1", &out));
    CHECK(!decode_body("TEXT,5,abc", &out));
    CHECK(!decode_body("TEXT,1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", &out)); /* 65 bytes */
    CHECK(decode_body("TEXT,1,", &out) && out.type == FR_MSG_TEXT && out.text[0] == '\0');
    CHECK(!decode_body("MIDI", &out));
    CHECK(!decode_body("MIDI,", &out));
    CHECK(!decode_body("MIDI,E", &out)); /* half a byte */
    CHECK(!decode_body("MIDI,E0405", &out));
    CHECK(!decode_body("MIDI,E0 0", &out));
    CHECK(!decode_body("MIDI,E0,40", &out));
    CHECK(!decode_body("MIDI,GG", &out));
    CHECK(decode_body("MIDI,e04055", &out) && out.type == FR_MSG_MIDI && out.midi_len == 3 && out.midi[0] == 0xE0);
    CHECK(decode_body("LVL,1,2", &out));
}

static int framed;
static char framed_first[FR_MAX_LINE];

static void on_line(const char *line, size_t len, void *ctx)
{
    (void)ctx;
    if (framed++ == 0) {
        memcpy(framed_first, line, len);
        framed_first[len] = '\0';
    }
}

static void test_framer(void)
{
    fr_framer_t f;
    fr_framer_init(&f);
    framed = 0;

    /* Two lines fed three bytes at a time. */
    const char *stream = "LVL,1,10*AAAA\nMUTE,2,1*BBBB\n";
    for (size_t i = 0; i < strlen(stream); i += 3) {
        size_t chunk = strlen(stream) - i < 3 ? strlen(stream) - i : 3;
        fr_framer_feed(&f, (const uint8_t *)stream + i, chunk, on_line, NULL);
    }
    CHECK(framed == 2);
    CHECK(strcmp(framed_first, "LVL,1,10*AAAA") == 0);

    /* An overlong line is dropped whole and the next one still arrives. */
    char junk[301];
    memset(junk, 'z', 299);
    junk[299] = '\n';
    junk[300] = '\0';
    framed = 0;
    fr_framer_feed(&f, (const uint8_t *)junk, 300, on_line, NULL);
    fr_framer_feed(&f, (const uint8_t *)"PING*6427\n", 10, on_line, NULL);
    CHECK(framed == 1);
    CHECK(strcmp(framed_first, "PING*6427") == 0);
}

/* ---- device ----------------------------------------------------------------------- */

static void test_device(void)
{
    fr_device_t d;
    fr_msg_t m;

    /* Handshake. */
    fr_device_init(&d, "test", capture, NULL);
    sent_count = 0;
    CHECK(!d.linked);
    m = pc(FR_MSG_HELLO, 0, 0);
    fr_device_on_message(&d, &m, 100);
    CHECK(d.linked);
    CHECK(sent_count == 1 && sent[0].type == FR_MSG_DEVICE_HELLO && sent[0].version == FR_PROTOCOL_VERSION
          && sent[0].channels == 5);

    /* Another protocol version is answered but not accepted. */
    fr_device_init(&d, "test", capture, NULL);
    sent_count = 0;
    m = pc(FR_MSG_HELLO, 0, 0);
    m.version = 1;
    fr_device_on_message(&d, &m, 0);
    CHECK(!d.linked && sent_count == 1 && sent[0].type == FR_MSG_DEVICE_HELLO);

    /* Nothing is accepted or reported before the handshake. */
    fr_device_init(&d, "test", capture, NULL);
    sent_count = 0;
    m = pc(FR_MSG_SLOT, 1, 800);
    m.flag = true;
    fr_device_on_message(&d, &m, 0);
    fr_device_on_touch(&d, 1, true, 500, 0);
    fr_device_on_button(&d, 1, true);
    CHECK(!d.ch[1].assigned && sent_count == 0);

    /* A slot, then a level, then a mute. */
    linked_device(&d);
    CHECK(d.ch[1].assigned && d.ch[1].target == 800 && strcmp(d.ch[1].name, "Firefox") == 0);
    CHECK(fr_device_motor_enabled(&d, 1));
    /* A channel the PC has said nothing about yet is left where it is. Told
     * that nothing is on it, its fader parks at 0 (docs/protocol.md, SLOT). */
    CHECK(!fr_device_motor_enabled(&d, 2));
    m = pc(FR_MSG_SLOT, 2, 640);
    m.flag = false;
    fr_device_on_message(&d, &m, 0);
    CHECK(!d.ch[2].assigned && d.ch[2].target == 0 && fr_device_motor_enabled(&d, 2));
    fr_device_on_touch(&d, 2, true, 300, 0);
    CHECK(!fr_device_motor_enabled(&d, 2));
    fr_device_on_touch(&d, 2, false, 310, 0);
    CHECK(d.ch[2].target == 0 && fr_device_motor_enabled(&d, 2)); /* let go, it parks again */
    sent_count = 0;
    m = pc(FR_MSG_LEVEL, 1, 425);
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[1].target == 425);
    m = pc(FR_MSG_MUTE, 1, 0);
    m.muted = true;
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[1].muted);

    /* A level for a fader with no program is ignored. */
    m = pc(FR_MSG_LEVEL, 3, 900);
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[3].target == 0);

    /* Ping is answered. */
    sent_count = 0;
    m = pc(FR_MSG_PING, 0, 0);
    fr_device_on_message(&d, &m, 2000);
    CHECK(sent_count == 1 && sent[0].type == FR_MSG_PONG);

    /* Position is reported only while touched. */
    linked_device(&d);
    fr_device_on_position(&d, 1, 700, 10);
    CHECK(sent_count == 0);

    /* Touch: the motor lets go, positions flow at most every 10 ms, and release
     * sends one last position before the touch-off. */
    fr_device_on_touch(&d, 1, true, 700, 100);
    CHECK(sent_count == 1 && sent[0].type == FR_MSG_TOUCH && sent[0].flag && sent[0].channel == 1);
    CHECK(!fr_device_motor_enabled(&d, 1));
    fr_device_on_position(&d, 1, 650, 120);
    CHECK(sent_count == 2 && sent[1].type == FR_MSG_POSITION && sent[1].level == 650);
    fr_device_on_position(&d, 1, 640, 125); /* too soon */
    CHECK(sent_count == 2);
    fr_device_on_position(&d, 1, 640, 131);
    CHECK(sent_count == 3 && sent[2].level == 640);
    fr_device_on_position(&d, 1, 640, 200); /* unchanged */
    CHECK(sent_count == 3);

    /* A level that arrives while touched is remembered, not acted on. */
    m = pc(FR_MSG_LEVEL, 1, 100);
    fr_device_on_message(&d, &m, 210);
    CHECK(d.ch[1].target == 100 && !fr_device_motor_enabled(&d, 1));

    fr_device_on_touch(&d, 1, false, 630, 300);
    CHECK(sent_count == 5);
    CHECK(sent[3].type == FR_MSG_POSITION && sent[3].level == 630);
    CHECK(sent[4].type == FR_MSG_TOUCH && !sent[4].flag);
    /* The motor may drive again, and has nowhere to go: the fader stays
     * where the hand left it until the PC answers. */
    CHECK(fr_device_motor_enabled(&d, 1));
    CHECK(d.ch[1].target == 630);
    m = pc(FR_MSG_LEVEL, 1, 628);
    fr_device_on_message(&d, &m, 310);
    CHECK(d.ch[1].target == 628);

    /* A button's press and its release are each reported once; what they mean,
     * and the mute itself, come back from the PC. */
    sent_count = 0;
    fr_device_on_button(&d, 1, true);
    CHECK(sent_count == 1 && sent[0].type == FR_MSG_BUTTON && sent[0].channel == 1 && sent[0].flag);
    fr_device_on_button(&d, 1, true); /* still down */
    CHECK(sent_count == 1);
    fr_device_on_button(&d, 1, false);
    CHECK(sent_count == 2 && sent[1].type == FR_MSG_BUTTON && !sent[1].flag);
    fr_device_on_button(&d, 1, false);
    CHECK(sent_count == 2);

    /* No ping for more than six seconds: everything is blanked and the motors stop. */
    linked_device(&d);
    fr_device_tick(&d, 6000);
    CHECK(d.linked);
    fr_device_tick(&d, 6001);
    CHECK(!d.linked && !d.ch[1].assigned && d.ch[1].name[0] == '\0' && !fr_device_motor_enabled(&d, 1));
    /* The same at once when the hardware layer says the PC has gone, with a
     * finger on a fader staying the fact it is. */
    linked_device(&d);
    fr_device_on_touch(&d, 1, true, 400, 100);
    fr_device_link_lost(&d);
    CHECK(!d.linked && !d.ch[1].assigned && d.ch[1].touched && !fr_device_motor_enabled(&d, 1));
    CHECK(fr_device_led(&d, 1, 200) == 0 && fr_device_view(&d, 1, 200) == FR_VIEW_BLANK);
    sent_count = 0;
    fr_device_on_touch(&d, 1, false, 400, 300);
    fr_device_link_lost(&d); /* twice changes nothing */
    CHECK(sent_count == 0 && !d.linked);
    /* And the next handshake drives nothing until the PC has placed it again. */
    m = pc(FR_MSG_HELLO, 0, 0);
    fr_device_on_message(&d, &m, 7000);
    CHECK(d.linked && !d.ch[1].placed && !fr_device_motor_enabled(&d, 1));

    /* A new HELLO starts clean. */
    linked_device(&d);
    m = pc(FR_MSG_HELLO, 0, 0);
    fr_device_on_message(&d, &m, 50);
    CHECK(d.linked && !d.ch[1].assigned);
}

/* ---- button LEDs ------------------------------------------------------------------ */

static void set_led(fr_device_t *d, uint8_t channel, uint8_t mode, uint8_t brightness)
{
    fr_msg_t m = pc(FR_MSG_LED, channel, 0);
    m.mode = mode;
    m.brightness = brightness;
    fr_device_on_message(d, &m, 0);
}

static void set_mute(fr_device_t *d, uint8_t channel, bool muted, uint32_t now_ms)
{
    fr_msg_t m = pc(FR_MSG_MUTE, channel, 0);
    m.muted = muted;
    fr_device_on_message(d, &m, now_ms);
}

static void test_leds(void)
{
    fr_device_t d;
    fr_msg_t m;

    /* With nothing said about it, the LED is the mute state at full brightness. */
    linked_device(&d);
    CHECK(fr_device_led(&d, 1, 0) == 0);
    set_mute(&d, 1, true, 0);
    CHECK(fr_device_led(&d, 1, 0) == 100);
    CHECK(fr_device_led(&d, 1, 123456) == 100);
    set_mute(&d, 1, false, 0);
    CHECK(fr_device_led(&d, 1, 0) == 0);

    /* Follow, dimmed. */
    set_led(&d, 1, FR_LED_FOLLOW, 30);
    set_mute(&d, 1, true, 0);
    CHECK(fr_device_led(&d, 1, 0) == 30);

    /* On and off ignore the mute, and work on a fader with no program. */
    set_led(&d, 1, FR_LED_OFF, 100);
    CHECK(fr_device_led(&d, 1, 0) == 0);
    set_led(&d, 3, FR_LED_ON, 60);
    CHECK(!d.ch[3].assigned && fr_device_led(&d, 3, 0) == 60);

    /* Slow blink: half a second on, half off. Fast: an eighth on, an eighth off. */
    set_led(&d, 2, FR_LED_BLINK_SLOW, 80);
    CHECK(fr_device_led(&d, 2, 0) == 80 && fr_device_led(&d, 2, 499) == 80);
    CHECK(fr_device_led(&d, 2, 500) == 0 && fr_device_led(&d, 2, 999) == 0);
    CHECK(fr_device_led(&d, 2, 1000) == 80);
    set_led(&d, 2, FR_LED_BLINK_FAST, 80);
    CHECK(fr_device_led(&d, 2, 124) == 80 && fr_device_led(&d, 2, 125) == 0 && fr_device_led(&d, 2, 250) == 80);

    /* Two LEDs in the same mode move together, whenever each was set. */
    set_led(&d, 4, FR_LED_BLINK_FAST, 80);
    for (uint32_t t = 0; t < 1000; t += 37) {
        CHECK(fr_device_led(&d, 2, t) == fr_device_led(&d, 4, t));
    }

    /* Pulse: dark, up to full after a second, dark again after two. */
    set_led(&d, 2, FR_LED_PULSE, 100);
    CHECK(fr_device_led(&d, 2, 0) == 0 && fr_device_led(&d, 2, 500) == 50 && fr_device_led(&d, 2, 1000) == 100);
    CHECK(fr_device_led(&d, 2, 1500) == 50 && fr_device_led(&d, 2, 2000) == 0);
    set_led(&d, 2, FR_LED_PULSE, 40);
    CHECK(fr_device_led(&d, 2, 1000) == 40);

    /* A new program on the fader puts its LED back to following the mute. */
    set_led(&d, 1, FR_LED_ON, 20);
    m = pc(FR_MSG_SLOT, 1, 500);
    m.flag = true;
    strcpy(m.text, "Game");
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[1].led_mode == FR_LED_FOLLOW && d.ch[1].led_brightness == 100 && fr_device_led(&d, 1, 0) == 0);

    /* Link lost: every LED is dark and back to its default. */
    set_led(&d, 1, FR_LED_ON, 100);
    CHECK(fr_device_led(&d, 1, 0) == 100);
    fr_device_tick(&d, 6001);
    CHECK(!d.linked && fr_device_led(&d, 1, 6001) == 0 && d.ch[1].led_mode == FR_LED_FOLLOW);

    /* Nothing is taken before the handshake. */
    fr_device_init(&d, "test", capture, NULL);
    set_led(&d, 1, FR_LED_ON, 100);
    CHECK(d.ch[1].led_mode == FR_LED_FOLLOW && fr_device_led(&d, 1, 0) == 0);

    /* With no PC every LED is dark, whatever state is lying about. */
    d.ch[1].led_mode = FR_LED_ON;
    CHECK(fr_device_led(&d, 1, 0) == 0);
}

/* ---- meters, second line, what the display shows ------------------------------------ */

static void feed_meter(fr_device_t *d, uint8_t channel, uint8_t left, uint8_t right, uint32_t now_ms)
{
    fr_msg_t m = pc(FR_MSG_METER, 0, 0);
    m.meter[channel * 2] = left;
    m.meter[channel * 2 + 1] = right;
    fr_device_on_message(d, &m, now_ms);
}

/* A light: its button is lit while it is on, and it has no meter. */
static void test_light(void)
{
    fr_device_t d;
    fr_msg_t m;

    linked_device(&d);
    CHECK(d.ch[1].kind == FR_KIND_PROGRAM);
    m = pc(FR_MSG_SLOT, 4, 590);
    m.flag = true;
    m.kind = FR_KIND_LIGHT;
    strcpy(m.text, "Couch lamp");
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[4].assigned && d.ch[4].kind == FR_KIND_LIGHT && d.ch[4].target == 590);

    /* Left alone, the LED says the light is on; a program's says it is muted. */
    CHECK(fr_device_led(&d, 4, 0) == 100 && fr_device_led(&d, 1, 0) == 0);
    set_mute(&d, 4, true, 0); /* off */
    set_mute(&d, 1, true, 0);
    CHECK(fr_device_led(&d, 4, 0) == 0 && fr_device_led(&d, 1, 0) == 100);
    set_led(&d, 4, FR_LED_FOLLOW, 30);
    set_mute(&d, 4, false, 0);
    CHECK(fr_device_led(&d, 4, 0) == 30);
    /* Told what to do, it does that, like any other. */
    set_led(&d, 4, FR_LED_OFF, 100);
    CHECK(fr_device_led(&d, 4, 0) == 0);
    set_led(&d, 4, FR_LED_ON, 60);
    set_mute(&d, 4, true, 0);
    CHECK(fr_device_led(&d, 4, 0) == 60);

    /* It makes no sound: a bar sent for it is not drawn, and its display never
     * goes over to the meter. */
    memset(&m, 0, sizeof m);
    m.type = FR_MSG_METER;
    m.meter[4 * 2] = m.meter[1 * 2] = 80;
    m.meter[4 * 2 + 1] = m.meter[1 * 2 + 1] = 40;
    fr_device_on_message(&d, &m, 10);
    fr_device_meter_step(&d, 10);
    CHECK(fr_device_meter(&d, 4, 0) == 0 && fr_device_meter(&d, 4, 1) == 0 && fr_device_meter_peak(&d, 4, 0) == 0);
    CHECK(fr_device_meter(&d, 1, 0) == 80 && fr_device_meter(&d, 1, 1) == 40);
    CHECK(fr_device_view(&d, 4, FR_LABEL_MS + 20) == FR_VIEW_LABEL_DIM);
    CHECK(fr_device_view(&d, 1, FR_LABEL_MS + 20) == FR_VIEW_METER);

    /* Off, with the lever where the light was last lit: the motor holds it there. */
    CHECK(d.ch[4].muted && d.ch[4].target == 590 && fr_device_motor_enabled(&d, 4));

    /* The channel given to a program is a program's again, and one with
     * nothing on it is no kind of thing. */
    m = pc(FR_MSG_SLOT, 4, 300);
    m.flag = true;
    strcpy(m.text, "Firefox");
    fr_device_on_message(&d, &m, 20);
    CHECK(d.ch[4].kind == FR_KIND_PROGRAM && fr_device_led(&d, 4, 0) == 0);
    feed_meter(&d, 4, 50, 50, 30);
    fr_device_meter_step(&d, 30);
    CHECK(fr_device_meter(&d, 4, 0) == 50);
    m = pc(FR_MSG_SLOT, 4, 0);
    m.kind = FR_KIND_LIGHT;
    fr_device_on_message(&d, &m, 40);
    CHECK(!d.ch[4].assigned && d.ch[4].kind == FR_KIND_PROGRAM && fr_device_led(&d, 4, 0) == 0);

    /* The link going takes the kind with it. */
    m = pc(FR_MSG_SLOT, 4, 590);
    m.flag = true;
    m.kind = FR_KIND_LIGHT;
    fr_device_on_message(&d, &m, 50);
    fr_device_link_lost(&d);
    CHECK(d.ch[4].kind == FR_KIND_PROGRAM && fr_device_led(&d, 4, 0) == 0);
}

/* The two kinds that MIDI brings. */
static void test_midi_kinds(void)
{
    fr_device_t d;
    fr_msg_t m;

    linked_device(&d);
    m = pc(FR_MSG_SLOT, 2, 590);
    m.flag = true;
    m.kind = FR_KIND_TRACK;
    strcpy(m.text, "Drums");
    fr_device_on_message(&d, &m, 0);
    m.channel = 3;
    m.kind = FR_KIND_CONTROLLER;
    strcpy(m.text, "Drive");
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[2].kind == FR_KIND_TRACK && d.ch[3].kind == FR_KIND_CONTROLLER);

    /* A track is lit while muted, a controller while its button is on, which
     * is the same flag. */
    CHECK(fr_device_led(&d, 2, 0) == 0 && fr_device_led(&d, 3, 0) == 0);
    set_mute(&d, 2, true, 0);
    set_mute(&d, 3, true, 0);
    CHECK(fr_device_led(&d, 2, 0) == 100 && fr_device_led(&d, 3, 0) == 100);

    /* A track has a meter and a controller has none. */
    memset(&m, 0, sizeof m);
    m.type = FR_MSG_METER;
    m.meter[2 * 2] = m.meter[3 * 2] = 80;
    fr_device_on_message(&d, &m, 10);
    fr_device_meter_step(&d, 10);
    CHECK(fr_device_meter(&d, 2, 0) == 80 && fr_device_meter(&d, 3, 0) == 0);

    /* MIDI is the hardware layer's to carry: nothing here answers it. */
    sent_count = 0;
    m = pc(FR_MSG_MIDI, 0, 0);
    m.midi_len = 1;
    fr_device_on_message(&d, &m, 20);
    CHECK(sent_count == 0);
}

static void test_meters(void)
{
    fr_device_t d;
    fr_msg_t m;

    /* A bar rises at once, left and right on their own. */
    linked_device(&d);
    fr_device_meter_step(&d, 0);
    CHECK(fr_device_meter(&d, 1, 0) == 0 && fr_device_meter_peak(&d, 1, 0) == 0);
    feed_meter(&d, 1, 80, 40, 10);
    fr_device_meter_step(&d, 10);
    CHECK(fr_device_meter(&d, 1, 0) == 80 && fr_device_meter(&d, 1, 1) == 40);
    CHECK(fr_device_meter_peak(&d, 1, 0) == 80 && fr_device_meter_peak(&d, 1, 1) == 40);

    /* A lower value does not pull it down: it falls at its own rate, a full bar
     * in 1.2 s, so 80 is at about 30 after 600 ms. Stepping every 10 ms, as a
     * display would, lands in the same place. */
    for (uint32_t t = 20; t <= 610; t += 10) {
        feed_meter(&d, 1, 0, 0, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_meter(&d, 1, 0) >= 29 && fr_device_meter(&d, 1, 0) <= 32);
    CHECK(fr_device_meter(&d, 1, 1) == 0);

    /* The peak mark holds for a second, then falls too. */
    CHECK(fr_device_meter_peak(&d, 1, 0) == 80);
    for (uint32_t t = 620; t <= 1010; t += 10) {
        feed_meter(&d, 1, 0, 0, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_meter(&d, 1, 0) == 0 && fr_device_meter_peak(&d, 1, 0) == 80);
    for (uint32_t t = 1020; t <= 1310; t += 10) {
        feed_meter(&d, 1, 0, 0, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_meter_peak(&d, 1, 0) > 40 && fr_device_meter_peak(&d, 1, 0) < 70);
    for (uint32_t t = 1320; t <= 2500; t += 10) {
        feed_meter(&d, 1, 0, 0, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_meter_peak(&d, 1, 0) == 0);

    /* A louder moment takes the bar and the peak straight up again. */
    feed_meter(&d, 1, 50, 50, 2510);
    fr_device_meter_step(&d, 2510);
    feed_meter(&d, 1, 90, 50, 2520);
    fr_device_meter_step(&d, 2520);
    CHECK(fr_device_meter(&d, 1, 0) == 90 && fr_device_meter_peak(&d, 1, 0) == 90);

    /* The PC stops sending: after a quarter of a second the bar falls by itself. */
    fr_device_meter_step(&d, 2520 + 251);
    CHECK(fr_device_meter(&d, 1, 0) >= 69 && fr_device_meter(&d, 1, 0) <= 70); /* 90 less 251 ms of falling */
    feed_meter(&d, 1, 90, 90, 3000);
    fr_device_meter_step(&d, 3000);
    CHECK(fr_device_meter(&d, 1, 0) == 90);
    fr_device_meter_step(&d, 3250); /* the last METER is exactly at the limit: still good */
    CHECK(fr_device_meter(&d, 1, 0) == 90);
    fr_device_meter_step(&d, 3251);
    fr_device_meter_step(&d, 3251 + 1200);
    CHECK(fr_device_meter(&d, 1, 0) == 0);

    /* A fader with no program shows no meter, whatever is sent for it. */
    feed_meter(&d, 3, 100, 100, 5000);
    fr_device_meter_step(&d, 5000);
    CHECK(fr_device_meter(&d, 3, 0) == 0 && fr_device_meter_peak(&d, 3, 0) == 0);

    /* A new program on the fader starts with an empty meter. */
    feed_meter(&d, 1, 70, 70, 5010);
    fr_device_meter_step(&d, 5010);
    CHECK(fr_device_meter(&d, 1, 0) == 70);
    m = pc(FR_MSG_SLOT, 1, 500);
    m.flag = true;
    strcpy(m.text, "Game");
    fr_device_on_message(&d, &m, 5020);
    fr_device_meter_step(&d, 5020);
    CHECK(fr_device_meter(&d, 1, 0) == 0 && fr_device_meter_peak(&d, 1, 0) == 0);

    /* Link lost: the bars are gone at once. */
    linked_device(&d);
    feed_meter(&d, 1, 70, 70, 10);
    fr_device_meter_step(&d, 10);
    fr_device_tick(&d, 6001);
    CHECK(fr_device_meter(&d, 1, 0) == 0);
    fr_device_meter_step(&d, 6002);
    CHECK(fr_device_meter(&d, 1, 0) == 0);

    /* A long gap between steps cannot wrap the arithmetic. */
    linked_device(&d);
    feed_meter(&d, 1, 100, 100, 0);
    fr_device_meter_step(&d, 0);
    feed_meter(&d, 1, 100, 100, 4000000000u);
    fr_device_meter_step(&d, 4000000000u);
    CHECK(fr_device_meter(&d, 1, 0) == 100);
}

static void test_text_and_view(void)
{
    fr_device_t d;
    fr_msg_t m;

    /* The second line is kept, a new program clears it, and a fader with no
     * program takes none. */
    linked_device(&d);
    m = pc(FR_MSG_TEXT, 1, 0);
    strcpy(m.text, "Artist, Title");
    fr_device_on_message(&d, &m, 0);
    CHECK(strcmp(d.ch[1].text, "Artist, Title") == 0 && d.ch[1].dirty);
    m.channel = 3;
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[3].text[0] == '\0');
    m = pc(FR_MSG_SLOT, 1, 500);
    m.flag = true;
    strcpy(m.text, "Game");
    fr_device_on_message(&d, &m, 0);
    CHECK(d.ch[1].text[0] == '\0');

    /* A fader with no program has nothing from the PC to show. One with a
     * program shows its label for ten seconds after a change, then dimmed,
     * for as long as nothing changes: it never goes dark. */
    linked_device(&d); /* channel 1 given a program at time 0 */
    CHECK(fr_device_view(&d, 3, 0) == FR_VIEW_BLANK);
    CHECK(fr_device_view(&d, 1, 0) == FR_VIEW_LABEL);
    CHECK(fr_device_view(&d, 1, 9999) == FR_VIEW_LABEL);
    CHECK(fr_device_view(&d, 1, 10000) == FR_VIEW_LABEL_DIM);
    CHECK(fr_device_view(&d, 1, 60000) == FR_VIEW_LABEL_DIM);
    CHECK(fr_device_view(&d, 1, 86400000u) == FR_VIEW_LABEL_DIM); /* a day on */

    /* A level, a mute or a second line counts as a change. */
    m = pc(FR_MSG_LEVEL, 1, 300);
    fr_device_on_message(&d, &m, 70000);
    CHECK(fr_device_view(&d, 1, 70001) == FR_VIEW_LABEL && fr_device_view(&d, 1, 80000) == FR_VIEW_LABEL_DIM);
    set_mute(&d, 1, true, 90000);
    CHECK(fr_device_view(&d, 1, 95000) == FR_VIEW_LABEL);
    m = pc(FR_MSG_TEXT, 1, 0);
    strcpy(m.text, "next track");
    fr_device_on_message(&d, &m, 200000);
    CHECK(fr_device_view(&d, 1, 205000) == FR_VIEW_LABEL);

    /* A finger on the fader keeps the label up however long it stays, and for
     * ten seconds after it lifts. */
    fr_device_on_touch(&d, 1, true, 500, 300000);
    CHECK(fr_device_view(&d, 1, 400000) == FR_VIEW_LABEL);
    fr_device_on_touch(&d, 1, false, 500, 400000);
    CHECK(fr_device_view(&d, 1, 409999) == FR_VIEW_LABEL && fr_device_view(&d, 1, 410000) == FR_VIEW_LABEL_DIM);

    /* While sound is playing and nothing else changes, the label gives way to
     * the meter alone: a label left up for hours burns in. */
    linked_device(&d);
    for (uint32_t t = 0; t <= 12000; t += 100) {
        feed_meter(&d, 1, 60, 60, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_view(&d, 1, 9900) == FR_VIEW_LABEL);
    CHECK(fr_device_view(&d, 1, 12000) == FR_VIEW_METER);
    /* A change brings the label back, with the meter still running. */
    m = pc(FR_MSG_LEVEL, 1, 300);
    fr_device_on_message(&d, &m, 12050);
    CHECK(fr_device_view(&d, 1, 12100) == FR_VIEW_LABEL);

    /* Sound starting after a long silence: the dimmed label gives way to the
     * meter, and comes back when the sound stops. */
    linked_device(&d);
    fr_device_meter_step(&d, 100000);
    CHECK(fr_device_view(&d, 1, 100000) == FR_VIEW_LABEL_DIM);
    for (uint32_t t = 100100; t <= 111000; t += 100) {
        feed_meter(&d, 1, 60, 60, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_view(&d, 1, 111000) == FR_VIEW_METER);
    for (uint32_t t = 111100; t <= 116000; t += 100) {
        feed_meter(&d, 1, 0, 0, t);
        fr_device_meter_step(&d, t);
    }
    CHECK(fr_device_view(&d, 1, 116000) == FR_VIEW_LABEL_DIM);

    /* Sound starting while the dimmed label is still up does not relight it. */
    linked_device(&d);
    fr_device_meter_step(&d, 30000);
    CHECK(fr_device_view(&d, 1, 30000) == FR_VIEW_LABEL_DIM);
    feed_meter(&d, 1, 60, 60, 30010);
    fr_device_meter_step(&d, 30010);
    CHECK(fr_device_view(&d, 1, 30010) == FR_VIEW_METER);

    /* No PC, no display. */
    fr_device_tick(&d, 40000);
    CHECK(!d.linked && fr_device_view(&d, 1, 40000) == FR_VIEW_BLANK);
}

/* ---- control ---------------------------------------------------------------------- */

/* A crude fader: speed follows duty, and it does not move at all below a
 * friction threshold. Good enough to show the loop arrives and goes quiet. */
static float simulate(const fr_pid_cfg_t *cfg, float start, float target, float seconds, float *final_out, float *peak)
{
    fr_pid_t pid;
    fr_pid_reset(&pid);
    float position = start;
    float out = 0.0f;
    const float dt = 0.001f;
    *peak = 0.0f;
    for (int i = 0; i < (int)(seconds / dt); i++) {
        out = fr_pid_step(&pid, cfg, target, position, dt);
        if (fabsf(out) > *peak) {
            *peak = fabsf(out);
        }
        if (fabsf(out) >= 0.08f) {
            position += out * 4000.0f * dt; /* full duty crosses the fader in 0.25 s */
        }
        if (position < 0.0f) {
            position = 0.0f;
        }
        if (position > 1000.0f) {
            position = 1000.0f;
        }
    }
    *final_out = out;
    return position;
}

static void test_control(void)
{
    const fr_pid_cfg_t cfg = {
        .kp = 0.004f, .ki = 0.0f, .kd = 0.0f,
        .out_max = 0.8f, .out_min = 0.12f, .deadband = 3.0f, .integ_max = 0.3f, .slew = 0.05f,
    };
    float out, peak;

    float end = simulate(&cfg, 0.0f, 800.0f, 1.0f, &out, &peak);
    CHECK(fabsf(end - 800.0f) <= 3.0f); /* arrives inside the deadband */
    CHECK(out == 0.0f);                 /* and stops driving */
    CHECK(peak <= 0.8f + 1e-6f);        /* never exceeds the duty cap */

    end = simulate(&cfg, 1000.0f, 50.0f, 1.0f, &out, &peak);
    CHECK(fabsf(end - 50.0f) <= 3.0f && out == 0.0f);

    /* A small step still gets there: the minimum duty beats friction. */
    end = simulate(&cfg, 500.0f, 510.0f, 0.5f, &out, &peak);
    CHECK(fabsf(end - 510.0f) <= 3.0f && out == 0.0f);

    /* Inside the deadband nothing happens at all. */
    fr_pid_t pid;
    fr_pid_reset(&pid);
    CHECK(fr_pid_step(&pid, &cfg, 500.0f, 502.0f, 0.001f) == 0.0f);

    /* The first step is limited by the slew rate. */
    fr_pid_reset(&pid);
    CHECK(fabsf(fr_pid_step(&pid, &cfg, 1000.0f, 0.0f, 0.001f)) <= 0.05f + 1e-6f);

    /* Calibration: raw readings to levels, clamped at the stops. */
    const fr_cal_t cal = {.raw_min = 200, .raw_max = 3700};
    CHECK(fr_cal_level(&cal, 0) == 0);
    CHECK(fr_cal_level(&cal, 200) == 0);
    CHECK(fr_cal_level(&cal, 1950) == 500);
    CHECK(fr_cal_level(&cal, 3700) == 1000);
    CHECK(fr_cal_level(&cal, 4095) == 1000);
    const fr_cal_t bad = {.raw_min = 100, .raw_max = 100};
    CHECK(fr_cal_level(&bad, 100) == 0);

    /* Smoothing settles on a steady input. */
    fr_ema_t ema = {0};
    float v = 0.0f;
    for (int i = 0; i < 200; i++) {
        v = fr_ema(&ema, 100.0f, 0.1f);
    }
    CHECK(fabsf(v - 100.0f) < 0.01f);

    /* Touch: the count falls below the baseline to touch, must stay back up a
     * while to release, and slow drift alone never looks like a finger. */
    const fr_touch_cfg_t tc = {.on_ratio = 0.90f, .off_ratio = 0.95f, .baseline_alpha = 0.01f, .release_hold = 5};
    fr_touch_t t = {0};
    bool touched = false;
    for (int i = 0; i < 100; i++) {
        touched = fr_touch_step(&t, &tc, 20000);
    }
    CHECK(!touched);
    CHECK(!fr_touch_step(&t, &tc, 23000));       /* a count that rises is not a finger */
    CHECK(!fr_touch_step(&t, &tc, 0));           /* 0 is no reading, not a touch */
    CHECK(fr_touch_step(&t, &tc, 17000));
    for (int i = 0; i < 4; i++) {
        touched = fr_touch_step(&t, &tc, 20000);
    }
    CHECK(touched);                              /* not released yet */
    CHECK(fr_touch_step(&t, &tc, 17000));        /* a dip back down restarts the count */
    CHECK(fr_touch_step(&t, &tc, 0));            /* no reading: the touch holds */
    for (int i = 0; i < 4; i++) {
        touched = fr_touch_step(&t, &tc, 20000);
    }
    CHECK(touched);                              /* and it did not count towards release */
    CHECK(!fr_touch_step(&t, &tc, 20000));
    for (int i = 0; i < 3000; i++) {
        touched = fr_touch_step(&t, &tc, 20000 - (uint32_t)i); /* -15 % over three seconds */
    }
    CHECK(!touched);
}

int main(void)
{
    test_protocol();
    test_framer();
    test_device();
    test_leds();
    test_light();
    test_midi_kinds();
    test_meters();
    test_text_and_view();
    test_control();
    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
