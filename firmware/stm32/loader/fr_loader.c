/* What the loader says and does on its serial port: fr_loader.h. */
#include "fr_loader.h"

#include <string.h>

/* ---- Lines ---------------------------------------------------------------------------- */

/* CRC-16/CCITT-FALSE, the app protocol's checksum (docs/protocol.md). */
static uint16_t crc16(const char *data, size_t len)
{
    uint16_t crc = 0xFFFFu;
    for (size_t i = 0; i < len; i++) {
        crc ^= (uint16_t)((uint8_t)data[i] << 8);
        for (int bit = 0; bit < 8; bit++) {
            crc = (crc & 0x8000u) ? (uint16_t)((crc << 1) ^ 0x1021u) : (uint16_t)(crc << 1);
        }
    }
    return crc;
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

/* One to eight hex digits and nothing else. */
static bool hex_number(const char *text, uint32_t *value)
{
    uint32_t v = 0;
    size_t digits = 0;
    for (; text[digits] != '\0'; digits++) {
        int d = hex_digit(text[digits]);
        if (d < 0 || digits == 8) {
            return false;
        }
        v = (v << 4) | (uint32_t)d;
    }
    *value = v;
    return digits > 0;
}

/* Pairs of hex digits into bytes: at most FR_LOADER_BLOCK_MAX of them. */
static bool hex_bytes(const char *text, uint8_t *bytes, uint32_t *count)
{
    uint32_t n = 0;
    while (text[0] != '\0') {
        int hi = hex_digit(text[0]);
        int lo = text[1] != '\0' ? hex_digit(text[1]) : -1;
        if (hi < 0 || lo < 0 || n == FR_LOADER_BLOCK_MAX) {
            return false;
        }
        bytes[n++] = (uint8_t)((hi << 4) | lo);
        text += 2;
    }
    *count = n;
    return true;
}

/* An answer being put together. Every answer fits FR_LOADER_REPLY_MAX; one
 * that did not would be cut short and fail its checksum at the PC. */
typedef struct {
    char *text;
    size_t len;
} reply_t;

static void put(reply_t *r, const char *text)
{
    while (*text != '\0' && r->len < FR_LOADER_REPLY_MAX - 7u) {
        r->text[r->len++] = *text++;
    }
}

static void put_hex(reply_t *r, uint32_t value)
{
    static const char digits[] = "0123456789ABCDEF";
    char text[9];
    int at = 8;
    text[at] = '\0';
    do {
        text[--at] = digits[value & 0xFu];
        value >>= 4;
    } while (value != 0);
    put(r, &text[at]);
}

static size_t finish(reply_t *r)
{
    static const char digits[] = "0123456789ABCDEF";
    uint16_t crc = crc16(r->text, r->len);
    r->text[r->len++] = '*';
    for (int shift = 12; shift >= 0; shift -= 4) {
        r->text[r->len++] = digits[(crc >> shift) & 0xFu];
    }
    r->text[r->len++] = '\r';
    r->text[r->len++] = '\n';
    return r->len;
}

static size_t say(char *reply, const char *body)
{
    reply_t r = {reply, 0};
    put(&r, body);
    return finish(&r);
}

/* A body and a number: where the loader stands. */
static size_t say_at(char *reply, const char *body, uint32_t offset)
{
    reply_t r = {reply, 0};
    put(&r, body);
    put_hex(&r, offset);
    return finish(&r);
}

/* A body and a word: which check failed. */
static size_t say_why(char *reply, const char *body, fr_image_result_t result)
{
    reply_t r = {reply, 0};
    put(&r, body);
    put(&r, fr_image_result_name(result));
    return finish(&r);
}

/* ---- What each line does -------------------------------------------------------------- */

static size_t info(fr_loader_t *l, char *reply)
{
    const fr_loader_port_t *p = l->port;
    fr_image_info_t image;
    fr_image_result_t result = fr_image_check(p->flash, &p->limits, &image);

    reply_t r = {reply, 0};
    put(&r, "INFO,");
    put_hex(&r, FR_LOADER_PROTOCOL);
    put(&r, "," FR_LOADER_VERSION ",");
    put_hex(&r, p->limits.base);
    put(&r, ",");
    put_hex(&r, p->limits.space);
    put(&r, ",");
    put_hex(&r, FR_LOADER_BLOCK_MAX);
    put(&r, l->why == FR_LOADER_ASKED ? ",ASKED," : l->why == FR_LOADER_FIRMWARE_HUNG ? ",HUNG," : ",NOFW,");
    put(&r, fr_image_result_name(result));
    put(&r, ",");
    put(&r, image.version);
    return finish(&r);
}

static size_t begin(fr_loader_t *l, const char *length_text, char *reply)
{
    uint32_t length;
    if (!hex_number(length_text, &length)) {
        return 0;
    }
    if (length < FR_IMAGE_MIN_BYTES || length > l->port->limits.space || (length & 3u) != 0) {
        return say(reply, "ERR,SIZE");
    }
    l->state = FR_LOADER_LOADING;
    l->length = length;
    l->next = 0;
    return say(reply, "OK,BEGIN");
}

static bool blank(const uint8_t *flash, uint32_t len)
{
    for (uint32_t i = 0; i < len; i++) {
        if (flash[i] != 0xFFu) {
            return false;
        }
    }
    return true;
}

static size_t data(fr_loader_t *l, const char *offset_text, const char *hex, char *reply)
{
    const fr_loader_port_t *p = l->port;
    uint8_t block[FR_LOADER_BLOCK_MAX];
    uint32_t offset;
    uint32_t n;

    if (!hex_number(offset_text, &offset) || !hex_bytes(hex, block, &n)) {
        return 0;
    }
    if (l->state != FR_LOADER_LOADING) {
        return say(reply, "ERR,NOLOAD");
    }
    /* Flash is written two bytes at a time. */
    if (n == 0 || (n & 1u) != 0 || (offset & 1u) != 0 || offset > l->length || n > l->length - offset) {
        return say_at(reply, "ERR,SIZE,", l->next);
    }
    if (offset + n <= l->next) {
        /* Sent a second time, because the answer to the first was lost. If
         * it is what is there, that is all it needs. */
        if (memcmp(p->flash + offset, block, n) == 0) {
            return say_at(reply, "OK,DATA,", l->next);
        }
        return say_at(reply, "ERR,SEQ,", l->next);
    }
    if (offset != l->next) {
        return say_at(reply, "ERR,SEQ,", l->next);
    }
    if (offset == 0) {
        /* The first block carries the table and the header. A file that is
         * not firmware for this board is refused here, before anything of
         * the firmware that is in flash has been erased. */
        fr_image_info_t image;
        fr_image_result_t result = fr_image_check_header(block, n, &p->limits, &image);
        if (result == FR_IMAGE_OK && image.length != l->length) {
            result = FR_IMAGE_BAD_LENGTH;
        }
        if (result != FR_IMAGE_OK) {
            return say_why(reply, "ERR,FILE,", result);
        }
    }

    /* A page is erased when the writing reaches its first byte, and never
     * otherwise. What is written is read back. */
    uint32_t end = offset + n;
    for (uint32_t at = offset; at < end;) {
        uint32_t page = at - at % p->page;
        uint32_t part = page + p->page - at;
        if (part > end - at) {
            part = end - at;
        }
        const uint8_t *from = block + (at - offset);
        bool ok = at == page ? p->erase(p->ctx, page) && blank(p->flash + page, p->page) : blank(p->flash + at, part);
        ok = ok && p->program(p->ctx, at, from, part) && memcmp(p->flash + at, from, part) == 0;
        if (!ok) {
            /* Back to the start of the page: it has to be erased again. */
            l->next = page;
            return say_at(reply, "ERR,FLASH,", l->next);
        }
        at += part;
        l->next = at;
    }
    l->blocks_written++;
    return say_at(reply, "OK,DATA,", l->next);
}

static size_t end_load(fr_loader_t *l, char *reply)
{
    const fr_loader_port_t *p = l->port;
    if (l->state == FR_LOADER_DONE) {
        return say(reply, "OK,END"); /* asked again: the first answer was lost */
    }
    if (l->state != FR_LOADER_LOADING) {
        return say(reply, "ERR,NOLOAD");
    }
    if (l->next != l->length) {
        return say_at(reply, "ERR,SHORT,", l->next);
    }
    fr_image_result_t result = fr_image_check(p->flash, &p->limits, NULL);
    if (result != FR_IMAGE_OK) {
        l->state = FR_LOADER_IDLE;
        return say_why(reply, "ERR,IMAGE,", result);
    }
    l->state = FR_LOADER_DONE;
    return say(reply, "OK,END");
}

static size_t run(fr_loader_t *l, char *reply)
{
    const fr_loader_port_t *p = l->port;
    fr_image_result_t result = fr_image_check(p->flash, &p->limits, NULL);
    if (result != FR_IMAGE_OK) {
        return say_why(reply, "ERR,NOFW,", result);
    }
    l->action = FR_LOADER_START_FIRMWARE;
    return say(reply, "OK,RUN");
}

/* The line without its checksum, cut into at most three fields. 0 means the
 * line is not one of ours: wrong word, or the wrong number of fields. */
static size_t act(fr_loader_t *l, char *body, char *reply)
{
    char *field[3] = {body, NULL, NULL};
    int fields = 1;
    for (char *p = body; *p != '\0'; p++) {
        if (*p == ',') {
            if (fields == 3) {
                return 0;
            }
            *p = '\0';
            field[fields++] = p + 1;
        }
    }
    const char *verb = field[0];
    if (strcmp(verb, "INFO") == 0 && fields == 1) {
        return info(l, reply);
    }
    if (strcmp(verb, "BEGIN") == 0 && fields == 2) {
        return begin(l, field[1], reply);
    }
    if (strcmp(verb, "DATA") == 0 && fields == 3) {
        return data(l, field[1], field[2], reply);
    }
    if (strcmp(verb, "END") == 0 && fields == 1) {
        return end_load(l, reply);
    }
    if (strcmp(verb, "RUN") == 0 && fields == 1) {
        return run(l, reply);
    }
    if (strcmp(verb, "CHIP") == 0 && fields == 1) {
        l->action = FR_LOADER_START_CHIP_LOADER;
        return say(reply, "OK,CHIP");
    }
    return 0;
}

/* ---- In and out ----------------------------------------------------------------------- */

void fr_loader_init(fr_loader_t *loader, const fr_loader_port_t *port, fr_loader_why_t why)
{
    memset(loader, 0, sizeof *loader);
    loader->port = port;
    loader->why = why;
}

void fr_loader_line_reset(fr_loader_t *loader)
{
    loader->len = 0;
    loader->overflow = false;
}

size_t fr_loader_byte(fr_loader_t *loader, uint8_t byte, char *reply)
{
    if (byte != '\n') {
        if (loader->overflow) {
            return 0;
        }
        if (loader->len == FR_LOADER_LINE_MAX) {
            loader->overflow = true;
            return 0;
        }
        loader->line[loader->len++] = (char)byte;
        return 0;
    }

    size_t len = loader->len;
    bool whole = !loader->overflow;
    fr_loader_line_reset(loader);
    if (whole && len > 0 && loader->line[len - 1] == '\r') {
        len--;
    }
    if (whole && len == 0) {
        return 0; /* an empty line: Enter in a terminal */
    }

    /* The body, a star, four hex digits. */
    size_t out = 0;
    if (whole && len >= 6 && loader->line[len - 5] == '*') {
        uint32_t given = 0;
        loader->line[len] = '\0';
        if (hex_number(&loader->line[len - 4], &given) && given == crc16(loader->line, len - 5)) {
            loader->line[len - 5] = '\0';
            out = act(loader, loader->line, reply);
        }
    }
    if (out == 0) {
        /* Not silence: the PC would have to wait out a timeout to learn
         * that its line did not arrive whole. */
        loader->lines_refused++;
        return say(reply, "ERR,LINE");
    }
    loader->lines_taken++;
    return out;
}

fr_loader_action_t fr_loader_action(const fr_loader_t *loader)
{
    return loader->action;
}

bool fr_loader_loading(const fr_loader_t *loader)
{
    return loader->state == FR_LOADER_LOADING;
}
