#include "fr_protocol.h"

#include <stdio.h>
#include <string.h>

uint16_t fr_crc16(const uint8_t *data, size_t len)
{
    uint16_t crc = 0xFFFF;
    for (size_t i = 0; i < len; i++) {
        crc ^= (uint16_t)(data[i] << 8);
        for (int bit = 0; bit < 8; bit++) {
            crc = (crc & 0x8000) ? (uint16_t)((crc << 1) ^ 0x1021) : (uint16_t)(crc << 1);
        }
    }
    return crc;
}

/* Copies text without '*', control characters and optionally commas, cut to a
 * byte budget without splitting a UTF-8 character. Trailing spaces are dropped. */
static void clean_text(const char *in, char *out, size_t max_bytes, bool strip_comma)
{
    size_t n = 0;
    const unsigned char *p = (const unsigned char *)in;
    while (*p == ' ') {
        p++;
    }
    while (*p) {
        size_t size = 1;
        if (*p >= 0xF0) {
            size = 4;
        } else if (*p >= 0xE0) {
            size = 3;
        } else if (*p >= 0xC0) {
            size = 2;
        } else if (*p >= 0x80) {
            p++; /* a stray continuation byte */
            continue;
        }
        if (size == 1 && (*p < 0x20 || *p == 0x7F || *p == '*' || (strip_comma && *p == ','))) {
            p++;
            continue;
        }
        if (n + size > max_bytes) {
            break;
        }
        size_t copied = 0;
        while (copied < size && p[copied]) {
            out[n + copied] = (char)p[copied];
            copied++;
        }
        if (copied < size) {
            break; /* truncated sequence at the end of the input */
        }
        n += size;
        p += size;
    }
    while (n > 0 && out[n - 1] == ' ') {
        n--;
    }
    out[n] = '\0';
}

static unsigned clamp_level(unsigned level)
{
    return level > FR_MAX_LEVEL ? FR_MAX_LEVEL : level;
}

static unsigned clamp_to(unsigned value, unsigned max)
{
    return value > max ? max : value;
}

size_t fr_encode(const fr_msg_t *msg, char *out, size_t out_size)
{
    char body[FR_MAX_LINE];
    char text[FR_MAX_TEXT + 1];
    int n = -1;

    switch (msg->type) {
    case FR_MSG_HELLO:
        n = snprintf(body, sizeof body, "HELLO,%u", (unsigned)msg->version);
        break;
    case FR_MSG_DEVICE_HELLO:
        clean_text(msg->text, text, 16, true);
        n = snprintf(body, sizeof body, "HELLO,%u,%s,%u", (unsigned)msg->version, text, (unsigned)msg->channels);
        break;
    case FR_MSG_SLOT:
        clean_text(msg->text, text, FR_MAX_NAME, false);
        if (msg->kind <= FR_KIND_MAX) {
            n = snprintf(body, sizeof body, "SLOT,%u,%u,%u,%u,%u,%s", (unsigned)msg->channel, msg->flag ? 1u : 0u,
                         clamp_level(msg->level), msg->muted ? 1u : 0u, (unsigned)msg->kind, text);
        }
        break;
    case FR_MSG_LEVEL:
        n = snprintf(body, sizeof body, "LVL,%u,%u", (unsigned)msg->channel, clamp_level(msg->level));
        break;
    case FR_MSG_MUTE:
        n = snprintf(body, sizeof body, "MUTE,%u,%u", (unsigned)msg->channel, msg->muted ? 1u : 0u);
        break;
    case FR_MSG_LED:
        if (msg->mode <= FR_LED_MODE_MAX) {
            n = snprintf(body, sizeof body, "LED,%u,%u,%u", (unsigned)msg->channel, (unsigned)msg->mode,
                         clamp_to(msg->brightness, FR_MAX_BRIGHTNESS));
        }
        break;
    case FR_MSG_METER: {
        int used = snprintf(body, sizeof body, "METER");
        for (int i = 0; i < FR_METER_BARS && used > 0 && (size_t)used < sizeof body; i++) {
            used += snprintf(body + used, sizeof body - (size_t)used, ",%u", clamp_to(msg->meter[i], FR_MAX_METER));
        }
        n = used;
        break;
    }
    case FR_MSG_TEXT:
        clean_text(msg->text, text, FR_MAX_SECOND_LINE, false);
        n = snprintf(body, sizeof body, "TEXT,%u,%s", (unsigned)msg->channel, text);
        break;
    case FR_MSG_PING:
        n = snprintf(body, sizeof body, "PING");
        break;
    case FR_MSG_PONG:
        n = snprintf(body, sizeof body, "PONG");
        break;
    case FR_MSG_TOUCH:
        n = snprintf(body, sizeof body, "TOUCH,%u,%u", (unsigned)msg->channel, msg->flag ? 1u : 0u);
        break;
    case FR_MSG_POSITION:
        n = snprintf(body, sizeof body, "POS,%u,%u", (unsigned)msg->channel, clamp_level(msg->level));
        break;
    case FR_MSG_BUTTON:
        n = snprintf(body, sizeof body, "BTN,%u,%u", (unsigned)msg->channel, msg->flag ? 1u : 0u);
        break;
    case FR_MSG_LOG:
        clean_text(msg->text, text, FR_MAX_TEXT, false);
        n = snprintf(body, sizeof body, "LOG,%s", text);
        break;
    case FR_MSG_MIDI:
        if (msg->midi_len >= 1 && msg->midi_len <= FR_MAX_MIDI) {
            static const char hex[] = "0123456789ABCDEF";
            memcpy(body, "MIDI,", 5);
            n = 5;
            for (size_t i = 0; i < msg->midi_len; i++) {
                body[n++] = hex[msg->midi[i] >> 4];
                body[n++] = hex[msg->midi[i] & 0xFu];
            }
            body[n] = '\0';
        }
        break;
    }
    if (n < 0 || (size_t)n + 6 > FR_MAX_LINE || (size_t)n + 7 > out_size) {
        return 0;
    }
    uint16_t crc = fr_crc16((const uint8_t *)body, (size_t)n);
    int total = snprintf(out, out_size, "%s*%04X\n", body, (unsigned)crc);
    return total > 0 ? (size_t)total : 0;
}

/* Digits only, no sign, no spaces. */
static bool parse_uint(const char *s, size_t n, unsigned max, unsigned *value)
{
    if (n == 0 || n > 5) {
        return false;
    }
    unsigned v = 0;
    for (size_t i = 0; i < n; i++) {
        if (s[i] < '0' || s[i] > '9') {
            return false;
        }
        v = v * 10 + (unsigned)(s[i] - '0');
    }
    *value = v;
    return v <= max;
}

static bool parse_flag(const char *s, size_t n, bool *value)
{
    if (n != 1 || (s[0] != '0' && s[0] != '1')) {
        return false;
    }
    *value = s[0] == '1';
    return true;
}

static int hex_digit(char c)
{
    if (c >= '0' && c <= '9') {
        return c - '0';
    }
    if (c >= 'A' && c <= 'F') {
        return c - 'A' + 10;
    }
    if (c >= 'a' && c <= 'f') {
        return c - 'a' + 10;
    }
    return -1;
}

/* Splits "a,b,c" into at most max fields; the last field takes the rest. Returns the count. */
static size_t split(const char *s, size_t len, const char *field[], size_t field_len[], size_t max)
{
    size_t count = 0;
    size_t start = 0;
    for (size_t i = 0; i <= len && count < max; i++) {
        bool last = count == max - 1;
        if (i == len || (s[i] == ',' && !last)) {
            field[count] = s + start;
            field_len[count] = i - start;
            count++;
            start = i + 1;
        }
    }
    if (count == max) {
        field_len[max - 1] = len - (size_t)(field[max - 1] - s);
    }
    return count;
}

static bool two_fields(const char *rest, size_t rest_len, bool has_fields, const char *f[], size_t fl[])
{
    /* Exactly two: a third comma-separated field makes the second one non-numeric. */
    return has_fields && split(rest, rest_len, f, fl, 2) == 2 && memchr(f[1], ',', fl[1]) == NULL;
}

bool fr_decode(const char *line, size_t len, fr_msg_t *msg)
{
    if (len > 0 && line[len - 1] == '\r') {
        len--;
    }
    if (len < 6 || len >= FR_MAX_LINE) {
        return false;
    }
    size_t star = len;
    for (size_t i = len; i > 0; i--) {
        if (line[i - 1] == '*') {
            star = i - 1;
            break;
        }
    }
    if (star == len || star == 0 || len - star - 1 != 4) {
        return false;
    }
    unsigned crc = 0;
    for (size_t i = star + 1; i < len; i++) {
        int digit = hex_digit(line[i]);
        if (digit < 0) {
            return false;
        }
        crc = (crc << 4) | (unsigned)digit;
    }
    if (fr_crc16((const uint8_t *)line, star) != crc) {
        return false;
    }

    const char *comma = memchr(line, ',', star);
    size_t type_len = comma ? (size_t)(comma - line) : star;
    bool has_fields = comma != NULL;
    const char *rest = has_fields ? comma + 1 : line + star;
    size_t rest_len = has_fields ? star - type_len - 1 : 0;
    const char *f[FR_METER_BARS];
    size_t fl[FR_METER_BARS];
    unsigned a = 0, b = 0, c = 0;

    memset(msg, 0, sizeof *msg);
#define IS(name) (type_len == sizeof(name) - 1 && memcmp(line, name, type_len) == 0)

    if (IS("HELLO")) {
        if (!has_fields) {
            return false;
        }
        if (memchr(rest, ',', rest_len) == NULL) {
            if (!parse_uint(rest, rest_len, 999, &a)) {
                return false;
            }
            msg->type = FR_MSG_HELLO;
            msg->version = (uint16_t)a;
            return true;
        }
        if (split(rest, rest_len, f, fl, 3) != 3 || memchr(f[2], ',', fl[2]) != NULL
            || !parse_uint(f[0], fl[0], 999, &a) || !parse_uint(f[2], fl[2], 64, &b) || b < 1
            || fl[1] > FR_MAX_TEXT) {
            return false;
        }
        msg->type = FR_MSG_DEVICE_HELLO;
        msg->version = (uint16_t)a;
        msg->channels = (uint8_t)b;
        memcpy(msg->text, f[1], fl[1]);
        return true;
    }
    if (IS("SLOT")) {
        /* The name is the last field and may contain commas. */
        bool assigned, muted;
        if (!has_fields || split(rest, rest_len, f, fl, 6) != 6
            || !parse_uint(f[0], fl[0], FR_CHANNELS - 1, &a) || !parse_flag(f[1], fl[1], &assigned)
            || !parse_uint(f[2], fl[2], FR_MAX_LEVEL, &b) || !parse_flag(f[3], fl[3], &muted)
            || !parse_uint(f[4], fl[4], FR_KIND_MAX, &c) || fl[5] > FR_MAX_TEXT) {
            return false;
        }
        msg->type = FR_MSG_SLOT;
        msg->channel = (uint8_t)a;
        msg->flag = assigned;
        msg->level = (uint16_t)b;
        msg->muted = muted;
        msg->kind = (uint8_t)c;
        memcpy(msg->text, f[5], fl[5]);
        return true;
    }
    if (IS("LVL") || IS("POS")) {
        if (!two_fields(rest, rest_len, has_fields, f, fl)
            || !parse_uint(f[0], fl[0], FR_CHANNELS - 1, &a) || !parse_uint(f[1], fl[1], FR_MAX_LEVEL, &b)) {
            return false;
        }
        msg->type = IS("LVL") ? FR_MSG_LEVEL : FR_MSG_POSITION;
        msg->channel = (uint8_t)a;
        msg->level = (uint16_t)b;
        return true;
    }
    if (IS("MUTE") || IS("TOUCH") || IS("BTN")) {
        bool flag;
        if (!two_fields(rest, rest_len, has_fields, f, fl)
            || !parse_uint(f[0], fl[0], FR_CHANNELS - 1, &a) || !parse_flag(f[1], fl[1], &flag)) {
            return false;
        }
        msg->channel = (uint8_t)a;
        if (IS("MUTE")) {
            msg->type = FR_MSG_MUTE;
            msg->muted = flag;
        } else {
            msg->type = IS("TOUCH") ? FR_MSG_TOUCH : FR_MSG_BUTTON;
            msg->flag = flag;
        }
        return true;
    }
    if (IS("LED")) {
        if (!has_fields || split(rest, rest_len, f, fl, 3) != 3 || memchr(f[2], ',', fl[2]) != NULL
            || !parse_uint(f[0], fl[0], FR_CHANNELS - 1, &a) || !parse_uint(f[1], fl[1], FR_LED_MODE_MAX, &b)
            || !parse_uint(f[2], fl[2], FR_MAX_BRIGHTNESS, &c)) {
            return false;
        }
        msg->type = FR_MSG_LED;
        msg->channel = (uint8_t)a;
        msg->mode = (uint8_t)b;
        msg->brightness = (uint8_t)c;
        return true;
    }
    if (IS("METER")) {
        /* Exactly one left and one right bar for every channel. */
        if (!has_fields || split(rest, rest_len, f, fl, FR_METER_BARS) != FR_METER_BARS
            || memchr(f[FR_METER_BARS - 1], ',', fl[FR_METER_BARS - 1]) != NULL) {
            return false;
        }
        for (int i = 0; i < FR_METER_BARS; i++) {
            if (!parse_uint(f[i], fl[i], FR_MAX_METER, &a)) {
                return false;
            }
            msg->meter[i] = (uint8_t)a;
        }
        msg->type = FR_MSG_METER;
        return true;
    }
    if (IS("TEXT")) {
        /* The text is the last field and may contain commas; empty clears the line. */
        if (!has_fields || split(rest, rest_len, f, fl, 2) != 2
            || !parse_uint(f[0], fl[0], FR_CHANNELS - 1, &a) || fl[1] > FR_MAX_SECOND_LINE) {
            return false;
        }
        msg->type = FR_MSG_TEXT;
        msg->channel = (uint8_t)a;
        memcpy(msg->text, f[1], fl[1]);
        return true;
    }
    if (IS("PING") || IS("PONG")) {
        if (has_fields) {
            return false;
        }
        msg->type = IS("PING") ? FR_MSG_PING : FR_MSG_PONG;
        return true;
    }
    if (IS("LOG")) {
        if (rest_len > FR_MAX_TEXT) {
            return false;
        }
        msg->type = FR_MSG_LOG;
        memcpy(msg->text, rest, rest_len);
        return true;
    }
    if (IS("MIDI")) {
        /* Two hex digits a byte, and at least one byte. What the bytes mean
         * is the business of the two programs they travel between. */
        if (rest_len == 0 || rest_len % 2 != 0 || rest_len > 2 * FR_MAX_MIDI) {
            return false;
        }
        for (size_t i = 0; i < rest_len / 2; i++) {
            int high = hex_digit(rest[2 * i]), low = hex_digit(rest[2 * i + 1]);
            if (high < 0 || low < 0) {
                return false;
            }
            msg->midi[i] = (uint8_t)((high << 4) | low);
        }
        msg->type = FR_MSG_MIDI;
        msg->midi_len = (uint8_t)(rest_len / 2);
        return true;
    }
#undef IS
    return false;
}

void fr_framer_init(fr_framer_t *f)
{
    f->len = 0;
    f->overflow = false;
}

void fr_framer_feed(fr_framer_t *f, const uint8_t *data, size_t n, fr_line_cb_t cb, void *ctx)
{
    for (size_t i = 0; i < n; i++) {
        char c = (char)data[i];
        if (c == '\n') {
            if (!f->overflow && f->len > 0) {
                cb(f->buf, f->len, ctx);
            }
            f->len = 0;
            f->overflow = false;
        } else if (f->overflow) {
            /* discard until the next newline */
        } else if (f->len == FR_MAX_LINE - 1) {
            f->overflow = true;
        } else {
            f->buf[f->len++] = c;
        }
    }
}
