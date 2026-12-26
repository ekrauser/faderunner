/* The loader's logic on the PC (loader/fr_loader.c, src/fr_image.c):
 * `make -C firmware/stm32 test`. The loader runs here against pretend flash
 * that behaves as the chip's does: a page erases to 0xFF, a write only takes
 * on erased flash, either can report a fault, and power can go in the middle
 * of either. A pretend PC loads images through a line that drops, damages
 * and repeats what is sent.
 *
 * What is held to, whatever happens:
 *
 * - nothing outside the firmware's part of flash is erased or written: not
 *   the loader's own pages, not the settings page;
 * - flash that checks out as firmware is one image, whole: the one being
 *   loaded, or the one that was there before the load touched it;
 * - a load that was cut off can simply be run again.
 *
 * What this cannot check is the chip: the erase and write themselves, the
 * jump to the firmware, USB. Those are loader/chip.c. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "../loader/fr_loader.h"
#include "fr_boot.h"
#include "fr_image.h"
#include "fr_layout.h"

static long checks, failures;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            if (failures <= 40) { \
                printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); \
            } \
        } \
    } while (0)

/* ---- Random numbers that are the same every run ---------------------------------------- */

static uint32_t rng_state = 1;

static uint32_t rng(void)
{
    rng_state ^= rng_state << 13;
    rng_state ^= rng_state >> 17;
    rng_state ^= rng_state << 5;
    return rng_state;
}

static uint32_t below(uint32_t n)
{
    return rng() % n;
}

/* ---- Pretend flash --------------------------------------------------------------------- */

#define LOADER_FILL 0xA5u
#define STORE_FILL 0x3Cu

static struct {
    uint8_t mem[FR_FLASH_BYTES]; /* all of it: the loader, the firmware, the settings */
    long ops;                    /* erases and writes asked for so far */
    long die_at;                 /* power goes inside this one; 0 is never */
    bool dead;
    int fail_erases;             /* this many erases report a fault and erase nothing */
    int silent_bad_erases;       /* this many erases leave a byte as it was and report nothing */
    int fail_programs;           /* this many writes report a fault part of the way through */
    int silent_bad_programs;     /* this many writes leave one bit wrong and report nothing */
    long erases, programs;
    long out_of_bounds;
} chip;

static const fr_image_limits_t limits = {
    .base = FR_APP_BASE,
    .space = FR_APP_SPACE,
    .ram_lo = FR_RAM_BASE,
    .ram_hi = FR_KEPT_AT,
};

static uint8_t *app_flash(void)
{
    return chip.mem + FR_LOADER_BYTES;
}

static bool chip_erase(void *ctx, uint32_t offset)
{
    (void)ctx;
    if (offset % FR_PAGE_BYTES != 0 || offset >= FR_APP_SPACE) {
        chip.out_of_bounds++;
        return false;
    }
    if (chip.dead) {
        return false;
    }
    chip.ops++;
    chip.erases++;
    uint8_t *page = app_flash() + offset;
    if (chip.ops == chip.die_at) {
        /* Power went part of the way through: some of the page is erased,
         * and some bytes are neither what they were nor erased. */
        uint32_t done = below(FR_PAGE_BYTES + 1);
        memset(page, 0xFF, done);
        for (uint32_t i = done; i < FR_PAGE_BYTES && i < done + 64; i++) {
            page[i] |= (uint8_t)rng();
        }
        chip.dead = true;
        return false;
    }
    if (chip.fail_erases > 0) {
        chip.fail_erases--;
        return false;
    }
    uint32_t spared = below(FR_PAGE_BYTES);
    uint8_t was = page[spared];
    memset(page, 0xFF, FR_PAGE_BYTES);
    if (chip.silent_bad_erases > 0) {
        chip.silent_bad_erases--;
        page[spared] = was == 0xFF ? 0x7F : was;
    }
    return true;
}

static bool chip_program(void *ctx, uint32_t offset, const uint8_t *data, uint32_t len)
{
    (void)ctx;
    if ((offset & 1u) != 0 || (len & 1u) != 0 || offset >= FR_APP_SPACE || len > FR_APP_SPACE - offset) {
        chip.out_of_bounds++;
        return false;
    }
    if (chip.dead) {
        return false;
    }
    chip.ops++;
    chip.programs++;
    uint8_t *at = app_flash() + offset;
    uint32_t stop = len;
    bool dying = chip.ops == chip.die_at;
    bool failing = false;
    if (dying) {
        stop = below(len / 2 + 1) * 2;
    } else if (chip.fail_programs > 0) {
        chip.fail_programs--;
        failing = true;
        stop = below(len / 2) * 2;
    }
    for (uint32_t i = 0; i < stop; i += 2) {
        /* The chip writes a word only where flash is erased, or when the
         * word is all zeros (RM0091, "Main Flash memory programming"). */
        bool erased = at[i] == 0xFF && at[i + 1] == 0xFF;
        bool zeros = data[i] == 0 && data[i + 1] == 0;
        if (!erased && !zeros) {
            return false;
        }
        at[i] = data[i];
        at[i + 1] = data[i + 1];
    }
    if (dying) {
        if (stop < len) {
            at[stop] = (uint8_t)(data[stop] | (uint8_t)rng()); /* a word half written */
        }
        chip.dead = true;
        return false;
    }
    if (failing) {
        return false;
    }
    if (chip.silent_bad_programs > 0 && len > 0) {
        chip.silent_bad_programs--;
        at[below(len)] ^= (uint8_t)(1u << below(8));
    }
    return true;
}

static fr_loader_port_t port = {
    .page = FR_PAGE_BYTES,
    .erase = chip_erase,
    .program = chip_program,
};

static void chip_blank(void)
{
    memset(&chip, 0, sizeof chip);
    memset(chip.mem, LOADER_FILL, FR_LOADER_BYTES);
    memset(app_flash(), 0xFF, FR_APP_SPACE);
    memset(chip.mem + FR_LOADER_BYTES + FR_APP_SPACE, STORE_FILL, FR_PAGE_BYTES);
    port.limits = limits;
    port.flash = app_flash();
}

/* The loader's own pages and the settings page are as they were. */
static bool others_untouched(void)
{
    for (uint32_t i = 0; i < FR_LOADER_BYTES; i++) {
        if (chip.mem[i] != LOADER_FILL) {
            return false;
        }
    }
    for (uint32_t i = 0; i < FR_PAGE_BYTES; i++) {
        if (chip.mem[FR_LOADER_BYTES + FR_APP_SPACE + i] != STORE_FILL) {
            return false;
        }
    }
    return chip.out_of_bounds == 0;
}

/* ---- Images ---------------------------------------------------------------------------- */

static void put32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
    p[2] = (uint8_t)(v >> 16);
    p[3] = (uint8_t)(v >> 24);
}

static void seal(uint8_t *image, uint32_t length)
{
    put32(image + FR_IMAGE_HEADER_AT + 12, length);
    put32(image + length - 4, fr_crc32(0, image, length - 4));
}

/* A whole image of that length: a table, a header, noise, a checksum. */
static uint8_t *make_image(uint32_t length, uint32_t seed, const char *version)
{
    uint8_t *image = malloc(length);
    uint32_t keep = rng_state;
    rng_state = seed * 2654435761u + 1u;
    for (uint32_t i = 0; i < length; i++) {
        image[i] = (uint8_t)rng();
    }
    rng_state = keep;
    put32(image, FR_KEPT_AT);                                                  /* the stack's start */
    put32(image + 4, (FR_APP_BASE + FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES) | 1u); /* where it starts */
    uint8_t *header = image + FR_IMAGE_HEADER_AT;
    put32(header, FR_IMAGE_MAGIC);
    put32(header + 4, FR_IMAGE_BOARD_ID);
    put32(header + 8, FR_APP_BASE);
    memset(header + 16, 0, FR_IMAGE_VERSION_BYTES);
    memcpy(header + 16, version, strlen(version));
    seal(image, length);
    return image;
}

static bool flash_holds(const uint8_t *image, uint32_t length)
{
    return memcmp(app_flash(), image, length) == 0;
}

static fr_image_result_t flash_check(void)
{
    return fr_image_check(app_flash(), &limits, NULL);
}

/* ---- The line between the PC and the loader ------------------------------------------- */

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

/* How often each thing goes wrong, in parts of 1000 a line. */
typedef struct {
    int drop_request;
    int damage_request;
    int repeat_request;
    int lose_newline; /* the line runs into the next one */
    int noise;        /* stray bytes ahead of a line */
    int drop_reply;
    int damage_reply;
} faults_t;

static const faults_t NO_FAULTS = {0};

#define REPLIES 64
#define LINE_BYTES 700

static struct {
    fr_loader_t loader;
    faults_t faults;
    char replies[REPLIES][FR_LOADER_REPLY_MAX + 1]; /* what has reached the PC and not been read */
    int reply_head, reply_count;
    long lines_sent;
    long stop_after; /* the PC goes away after this many lines; 0 is never */
    bool pc_gone;
} wire;

static bool chance(int per_thousand)
{
    return per_thousand > 0 && (int)below(1000) < per_thousand;
}

static void wire_reset(fr_loader_why_t why)
{
    memset(&wire, 0, sizeof wire);
    fr_loader_init(&wire.loader, &port, why);
}

/* Bytes into the loader, and its answers on towards the PC. */
static void deliver(const char *bytes, size_t len)
{
    char reply[FR_LOADER_REPLY_MAX + 1];
    for (size_t i = 0; i < len && !chip.dead; i++) {
        size_t n = fr_loader_byte(&wire.loader, (uint8_t)bytes[i], reply);
        if (n == 0) {
            continue;
        }
        CHECK(n <= FR_LOADER_REPLY_MAX);
        CHECK(n >= 2 && reply[n - 2] == '\r' && reply[n - 1] == '\n');
        if (chip.dead) {
            break; /* power went during the line: no answer leaves the board */
        }
        if (chance(wire.faults.drop_reply)) {
            continue;
        }
        reply[n - 2] = '\0';
        if (chance(wire.faults.damage_reply)) {
            reply[below((uint32_t)(n - 2))] ^= (char)(1u << below(7));
        }
        if (wire.reply_count < REPLIES) {
            strcpy(wire.replies[(wire.reply_head + wire.reply_count) % REPLIES], reply);
            wire.reply_count++;
        }
    }
}

/* The PC sends one line. */
static void send(const char *body)
{
    char line[LINE_BYTES];
    int len = snprintf(line, sizeof line, "%s*%04X\n", body, crc16(body, strlen(body)));

    if (wire.pc_gone) {
        return;
    }
    wire.lines_sent++;
    if (wire.stop_after != 0 && wire.lines_sent > wire.stop_after) {
        wire.pc_gone = true;
        return;
    }
    if (chance(wire.faults.noise)) {
        char noise[8];
        uint32_t n = 1 + below(sizeof noise);
        for (uint32_t i = 0; i < n; i++) {
            noise[i] = (char)rng();
        }
        deliver(noise, n);
    }
    if (chance(wire.faults.drop_request)) {
        return;
    }
    if (chance(wire.faults.damage_request)) {
        line[below((uint32_t)len - 1)] ^= (char)(1u << below(7));
    }
    if (chance(wire.faults.lose_newline)) {
        len--;
    }
    deliver(line, (size_t)len);
    if (chance(wire.faults.repeat_request)) {
        deliver(line, (size_t)len);
    }
}

/* The next whole line that reached the PC, cut into fields; false when none
 * is waiting, which to a PC is a timeout. A line that fails its checksum is
 * thrown away as noise. */
static bool receive(char *fields[4], int *count, char *store)
{
    while (wire.reply_count > 0) {
        strcpy(store, wire.replies[wire.reply_head]);
        wire.reply_head = (wire.reply_head + 1) % REPLIES;
        wire.reply_count--;
        size_t len = strlen(store);
        unsigned given = 0;
        if (len < 6 || store[len - 5] != '*' || sscanf(&store[len - 4], "%4X", &given) != 1 ||
            given != crc16(store, len - 5)) {
            continue;
        }
        store[len - 5] = '\0';
        *count = 0;
        for (char *p = store; *count < 4;) {
            fields[(*count)++] = p;
            p = strchr(p, ',');
            if (p == NULL) {
                break;
            }
            *p++ = '\0';
        }
        return true;
    }
    return false;
}

/* ---- A pretend PC ---------------------------------------------------------------------- */

/* The same rules as the Windows app's (Faderunner.Core/Loading/LoaderClient.cs):
 * send, wait for an answer that fits what was sent, send again when none
 * comes or the loader says the line was damaged, and go where the loader
 * says it stands. */
#define ATTEMPTS 8
#define SETBACKS 40
#define RESTARTS 3

typedef enum { LOAD_OK, LOAD_REFUSED, LOAD_GAVE_UP } load_result_t;

typedef struct {
    char *fields[4];
    int count;
    char store[FR_LOADER_REPLY_MAX + 1];
} answer_t;

static bool is(const answer_t *a, int index, const char *text)
{
    return a->count > index && strcmp(a->fields[index], text) == 0;
}

/* Sends body until an answer comes that `fits` accepts. */
static bool request(const char *body, bool (*fits)(const answer_t *, uint32_t), uint32_t want, answer_t *a)
{
    for (int attempt = 0; attempt < ATTEMPTS && !chip.dead && !wire.pc_gone; attempt++) {
        send(body);
        while (receive(a->fields, &a->count, a->store)) {
            if (is(a, 0, "ERR") && is(a, 1, "LINE")) {
                break; /* send it again */
            }
            if (fits(a, want)) {
                return true;
            }
        }
    }
    return false;
}

static bool fits_begin(const answer_t *a, uint32_t want)
{
    (void)want;
    return (is(a, 0, "OK") && is(a, 1, "BEGIN")) || (is(a, 0, "ERR") && is(a, 1, "SIZE") && a->count == 2);
}

static bool fits_data(const answer_t *a, uint32_t want)
{
    if (is(a, 0, "OK") && is(a, 1, "DATA") && a->count == 3) {
        return strtoul(a->fields[2], NULL, 16) == want; /* anything else answers an earlier block */
    }
    return is(a, 0, "ERR") && (is(a, 1, "SEQ") || is(a, 1, "FLASH") || is(a, 1, "FILE") || is(a, 1, "NOLOAD") ||
                               (is(a, 1, "SIZE") && a->count == 3));
}

static bool fits_end(const answer_t *a, uint32_t want)
{
    (void)want;
    return (is(a, 0, "OK") && is(a, 1, "END")) ||
           (is(a, 0, "ERR") && (is(a, 1, "SHORT") || is(a, 1, "IMAGE") || is(a, 1, "NOLOAD")));
}

static bool fits_run(const answer_t *a, uint32_t want)
{
    (void)want;
    return (is(a, 0, "OK") && is(a, 1, "RUN")) || (is(a, 0, "ERR") && is(a, 1, "NOFW"));
}

static bool fits_info(const answer_t *a, uint32_t want)
{
    (void)want;
    return is(a, 0, "INFO") && a->count >= 4;
}

static uint32_t pc_block = FR_LOADER_BLOCK_MAX;
static char pc_refusal[32]; /* the loader's word when it refused the file */

static load_result_t pc_load(const uint8_t *image, uint32_t length)
{
    static const char digits[] = "0123456789ABCDEF";
    char body[LINE_BYTES];
    answer_t a;

    pc_refusal[0] = '\0';
    /* Who is there, and whether it speaks the same protocol. */
    if (!request("INFO", fits_info, 0, &a) || !is(&a, 1, "1")) {
        return LOAD_GAVE_UP;
    }
    for (int restart = 0; restart < RESTARTS; restart++) {
        snprintf(body, sizeof body, "BEGIN,%X", (unsigned)length);
        if (!request(body, fits_begin, 0, &a)) {
            return LOAD_GAVE_UP;
        }
        if (is(&a, 0, "ERR")) {
            strcpy(pc_refusal, "SIZE");
            return LOAD_REFUSED;
        }
        uint32_t at = 0;
        int setbacks = 0;
        bool again = false;
        while (!again) {
            if (at == length) {
                if (!request("END", fits_end, 0, &a)) {
                    return LOAD_GAVE_UP;
                }
                if (is(&a, 0, "OK")) {
                    return LOAD_OK;
                }
                if (is(&a, 1, "SHORT") && a.count == 3 && ++setbacks <= SETBACKS) {
                    at = (uint32_t)strtoul(a.fields[2], NULL, 16);
                    if (at > length) {
                        return LOAD_GAVE_UP;
                    }
                    continue;
                }
                again = true; /* the image did not check out, or the loader lost the load */
                continue;
            }
            uint32_t n = length - at < pc_block ? length - at : pc_block;
            int len = snprintf(body, sizeof body, "DATA,%X,", (unsigned)at);
            for (uint32_t i = 0; i < n; i++) {
                body[len++] = digits[image[at + i] >> 4];
                body[len++] = digits[image[at + i] & 0xFu];
            }
            body[len] = '\0';
            if (!request(body, fits_data, at + n, &a)) {
                return LOAD_GAVE_UP;
            }
            if (is(&a, 0, "OK")) {
                at += n;
            } else if (is(&a, 1, "FILE")) {
                snprintf(pc_refusal, sizeof pc_refusal, "%s", a.count > 2 ? a.fields[2] : "");
                return LOAD_REFUSED;
            } else if (is(&a, 1, "NOLOAD")) {
                again = true;
            } else if (a.count == 3 && ++setbacks <= SETBACKS) {
                at = (uint32_t)strtoul(a.fields[2], NULL, 16); /* SEQ, FLASH, SIZE: where the loader stands */
                if (at > length) {
                    return LOAD_GAVE_UP;
                }
            } else {
                return LOAD_GAVE_UP;
            }
        }
    }
    return LOAD_GAVE_UP;
}

/* One line and its answer, exactly, with nothing going wrong on the way. */
static bool says(const char *line, const char *expected)
{
    char reply[FR_LOADER_REPLY_MAX + 1];
    size_t n = 0;
    for (const char *p = line; *p != '\0'; p++) {
        size_t got = fr_loader_byte(&wire.loader, (uint8_t)*p, reply);
        if (got != 0) {
            n = got;
        }
    }
    size_t got = fr_loader_byte(&wire.loader, '\n', reply);
    if (got != 0) {
        n = got;
    }
    reply[n] = '\0';
    char want[FR_LOADER_REPLY_MAX + 1];
    snprintf(want, sizeof want, "%s%s", expected, expected[0] != '\0' ? "\r\n" : "");
    if (strcmp(reply, want) != 0) {
        printf("     sent %.60s, got %s", line, n ? reply : "nothing\n");
    }
    return strcmp(reply, want) == 0;
}

/* A line whose answer is not looked at. */
static void tell(const char *body)
{
    char line[LINE_BYTES];
    char reply[FR_LOADER_REPLY_MAX + 1];
    int len = snprintf(line, sizeof line, "%s*%04X\n", body, crc16(body, strlen(body)));
    for (int i = 0; i < len; i++) {
        (void)fr_loader_byte(&wire.loader, (uint8_t)line[i], reply);
    }
}

/* The same with the checksum worked out here. */
static bool answers(const char *body, const char *expected_body)
{
    char line[LINE_BYTES];
    char expected[FR_LOADER_REPLY_MAX + 1];
    snprintf(line, sizeof line, "%s*%04X", body, crc16(body, strlen(body)));
    snprintf(expected, sizeof expected, "%s*%04X", expected_body, crc16(expected_body, strlen(expected_body)));
    return says(line, expected);
}

/* ---- The image check ------------------------------------------------------------------- */

static void test_crc32(void)
{
    /* The check value every CRC-32 table gives for this text. */
    CHECK(fr_crc32(0, (const uint8_t *)"123456789", 9) == 0xCBF43926u);
    CHECK(fr_crc32(0, (const uint8_t *)"", 0) == 0);
    /* In pieces. */
    uint32_t crc = fr_crc32(0, (const uint8_t *)"1234", 4);
    CHECK(fr_crc32(crc, (const uint8_t *)"56789", 5) == 0xCBF43926u);
}

static void test_image_check(void)
{
    const uint32_t length = 0x1234;
    uint8_t *good = make_image(length, 7, "0.2.0");
    uint8_t *image = malloc(FR_APP_SPACE);
    fr_image_info_t info;

    memset(image, 0xFF, FR_APP_SPACE);
    CHECK(fr_image_check(image, &limits, &info) == FR_IMAGE_NONE); /* erased flash */
    CHECK(info.version[0] == '\0');
    memset(image, 0, FR_APP_SPACE);
    CHECK(fr_image_check(image, &limits, NULL) == FR_IMAGE_NONE);

    memcpy(image, good, length);
    CHECK(fr_image_check(image, &limits, &info) == FR_IMAGE_OK);
    CHECK(info.length == length && strcmp(info.version, "0.2.0") == 0);
    CHECK(info.stack == FR_KEPT_AT && (info.entry & 1u) == 1u);
    CHECK(fr_image_check_header(image, FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES, &limits, NULL) == FR_IMAGE_OK);
    CHECK(fr_image_check_header(image, FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES - 1, &limits, NULL) == FR_IMAGE_NONE);

    /* Every single bit of it, flipped in turn: never taken for whole. */
    for (uint32_t bit = 0; bit < length * 8; bit++) {
        image[bit / 8] ^= (uint8_t)(1u << (bit % 8));
        CHECK(fr_image_check(image, &limits, NULL) != FR_IMAGE_OK);
        image[bit / 8] ^= (uint8_t)(1u << (bit % 8));
    }
    /* Cut short at every length: the rest reads as erased flash. */
    for (uint32_t have = 0; have < length; have += 3) {
        memset(image, 0xFF, FR_APP_SPACE);
        memcpy(image, good, have);
        CHECK(fr_image_check(image, &limits, NULL) != FR_IMAGE_OK);
    }

    /* Each field, wrong, with the checksum made right again: the checksum
     * alone must not be what refuses it. */
    struct {
        uint32_t at;
        uint32_t value;
        fr_image_result_t result;
    } wrong[] = {
        {FR_IMAGE_HEADER_AT, 0x12345678u, FR_IMAGE_NONE},
        {FR_IMAGE_HEADER_AT + 4, FR_IMAGE_BOARD_ID + 1, FR_IMAGE_WRONG_BOARD},
        {FR_IMAGE_HEADER_AT + 8, FR_FLASH_BASE, FR_IMAGE_WRONG_BASE}, /* built for a chip with no loader */
        {0, FR_RAM_BASE, FR_IMAGE_BAD_VECTORS},                        /* a stack with no room */
        {0, FR_RAM_BASE + FR_RAM_BYTES + 4, FR_IMAGE_BAD_VECTORS},
        {0, FR_KEPT_AT + 4, FR_IMAGE_BAD_VECTORS},               /* its first push would land on the kept word */
        {0, FR_RAM_BASE + FR_RAM_BYTES, FR_IMAGE_BAD_VECTORS},   /* the top of RAM, above both kept words */
        {0, FR_KEPT_AT + 2, FR_IMAGE_BAD_VECTORS},
        {0, 0xFFFFFFFFu, FR_IMAGE_BAD_VECTORS},
        {4, FR_APP_BASE + 0x100, FR_IMAGE_BAD_VECTORS},        /* an even address */
        {4, (FR_FLASH_BASE + 0x100) | 1u, FR_IMAGE_BAD_VECTORS}, /* inside the loader */
        {4, (FR_APP_BASE + 0x10) | 1u, FR_IMAGE_BAD_VECTORS},    /* inside the table */
        {4, (FR_APP_BASE + length) | 1u, FR_IMAGE_BAD_VECTORS},  /* past the end */
        {4, 0xFFFFFFFFu, FR_IMAGE_BAD_VECTORS},
    };
    for (unsigned i = 0; i < sizeof wrong / sizeof wrong[0]; i++) {
        memcpy(image, good, length);
        put32(image + wrong[i].at, wrong[i].value);
        seal(image, length);
        CHECK(fr_image_check(image, &limits, NULL) == wrong[i].result);
    }
    /* Lengths that cannot be. */
    const uint32_t lengths[] = {0, 4, FR_IMAGE_MIN_BYTES - 4, length + 2, FR_APP_SPACE + 4, 0xFFFFFFFCu};
    for (unsigned i = 0; i < sizeof lengths / sizeof lengths[0]; i++) {
        memcpy(image, good, length);
        put32(image + FR_IMAGE_HEADER_AT + 12, lengths[i]);
        CHECK(fr_image_check(image, &limits, NULL) == FR_IMAGE_BAD_LENGTH);
    }
    /* The right fields and a length that does not match the checksum's place. */
    memcpy(image, good, length);
    put32(image + FR_IMAGE_HEADER_AT + 12, length + 4);
    CHECK(fr_image_check(image, &limits, NULL) == FR_IMAGE_BAD_CRC);

    /* The largest and the smallest image there can be. */
    uint8_t *full = make_image(FR_APP_SPACE, 9, "full");
    CHECK(fr_image_check(full, &limits, NULL) == FR_IMAGE_OK);
    free(full);
    memset(image, 0xFF, FR_APP_SPACE);
    uint8_t *least = make_image(FR_IMAGE_MIN_BYTES, 10, "least");
    memcpy(image, least, FR_IMAGE_MIN_BYTES);
    CHECK(fr_image_check(image, &limits, NULL) == FR_IMAGE_OK);
    free(least);

    /* A version that would break a line of text is cut at the first such byte. */
    memcpy(image, good, length);
    memcpy(image + FR_IMAGE_HEADER_AT + 16, "1.0,x*y\n", 8);
    seal(image, length);
    CHECK(fr_image_check(image, &limits, &info) == FR_IMAGE_OK && strcmp(info.version, "1.0") == 0);
    memset(image + FR_IMAGE_HEADER_AT + 16, 'v', FR_IMAGE_VERSION_BYTES); /* no zero at its end */
    seal(image, length);
    CHECK(fr_image_check(image, &limits, &info) == FR_IMAGE_OK && strlen(info.version) == FR_IMAGE_VERSION_BYTES);

    free(image);
    free(good);
}

/* ---- The lines, word for word ---------------------------------------------------------- */

/* The same lines are in the Windows app's tests (LoaderClientTests.cs). */
static void test_lines(void)
{
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    CHECK(says("INFO*01C6", "INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8"));
    CHECK(says("INFO*01C6\r", "INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8")); /* a line ending from Windows */
    CHECK(says("info*01C6", "ERR,LINE*E95F"));
    CHECK(says("INFO*01C7", "ERR,LINE*E95F")); /* a wrong checksum */
    CHECK(says("INFO*01c6", "INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8")); /* small letters in the checksum */
    CHECK(says("INFO", "ERR,LINE*E95F"));      /* none */
    CHECK(says("", ""));                        /* Enter in a terminal: nothing */
    CHECK(says("\r", ""));
    CHECK(says("*", "ERR,LINE*E95F"));
    CHECK(says("*FFFF", "ERR,LINE*E95F")); /* an empty body with its right checksum is still no message */
    CHECK(says("RUN*A472", "ERR,NOFW,NONE*3E07"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_GO_ON);
    CHECK(says("END*1C42", "ERR,NOLOAD*5BE1"));
    CHECK(says("DATA,0,0102*A07F", "ERR,NOLOAD*5BE1"));
    CHECK(says("BEGIN,2800*553B", "OK,BEGIN*B755"));
    CHECK(fr_loader_loading(&wire.loader));
    CHECK(says("CHIP*282D", "OK,CHIP*200B"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_START_CHIP_LOADER);
    CHECK(wire.loader.lines_taken == 8 && wire.loader.lines_refused == 5);

    /* Words that are close, and the wrong number of fields. */
    wire_reset(FR_LOADER_NO_FIRMWARE);
    const char *const not_ours[] = {
        "INFO,1", "BEGIN", "BEGIN,", "BEGIN,2800,1", "BEGIN,28G0", "BEGIN,123456789", "BEGIN,-4", "BEGIN, 2800",
        "DATA", "DATA,0", "DATA,0,010", "DATA,0,01,02", "DATA,,0102", "DATA,x,0102", "DATA,0,01zz",
        "END,1", "RUN,NOW", "CHIP,1", "HELLO,2", "PING", "loader", "?", "INFOX", " INFO", "INFO ", "",
    };
    for (unsigned i = 0; i < sizeof not_ours / sizeof not_ours[0]; i++) {
        CHECK(answers(not_ours[i], "ERR,LINE"));
    }
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_GO_ON && !fr_loader_loading(&wire.loader));
    CHECK(chip.ops == 0);

    /* A line too long to be one, with a right checksum on its end, and that
     * the one after it is read. */
    char longer[FR_LOADER_LINE_MAX + 40];
    memset(longer, '0', sizeof longer);
    memcpy(longer, "DATA,0,", 7);
    longer[FR_LOADER_LINE_MAX + 20] = '\0';
    CHECK(answers(longer, "ERR,LINE"));
    CHECK(says("INFO*01C6", "INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8"));

    /* Half a line left by a program that went away is forgotten when the next opens the port. */
    char reply[FR_LOADER_REPLY_MAX + 1];
    for (const char *p = "DATA,0,01"; *p != '\0'; p++) {
        CHECK(fr_loader_byte(&wire.loader, (uint8_t)*p, reply) == 0);
    }
    fr_loader_line_reset(&wire.loader);
    CHECK(says("INFO*01C6", "INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8"));

    /* Sizes BEGIN refuses. */
    CHECK(answers("BEGIN,0", "ERR,SIZE"));
    CHECK(answers("BEGIN,E4", "ERR,SIZE")); /* four bytes under the least */
    CHECK(answers("BEGIN,E8", "OK,BEGIN"));
    CHECK(answers("BEGIN,2802", "ERR,SIZE")); /* not whole words */
    CHECK(answers("BEGIN,1B804", "ERR,SIZE")); /* four bytes over what there is room for */
    CHECK(answers("BEGIN,1B800", "OK,BEGIN"));
    CHECK(answers("BEGIN,FFFFFFFC", "ERR,SIZE"));
    CHECK(chip.ops == 0 && others_untouched());

    /* With firmware in flash, asked for by the firmware. */
    uint8_t *image = make_image(0x2800, 3, "0.2.0");
    memcpy(app_flash(), image, 0x2800);
    wire_reset(FR_LOADER_ASKED);
    CHECK(says("INFO*01C6", "INFO,1,1.0,8004000,1B800,100,ASKED,OK,0.2.0*3E82"));
    CHECK(says("RUN*A472", "OK,RUN*4C06"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_START_FIRMWARE);
    /* Kept by the loader because the firmware's watchdog ended three starts. */
    wire_reset(FR_LOADER_FIRMWARE_HUNG);
    CHECK(answers("INFO", "INFO,1,1.0,8004000,1B800,100,HUNG,OK,0.2.0"));
    CHECK(answers("RUN", "OK,RUN"));
    free(image);
}

/* ---- Loads ----------------------------------------------------------------------------- */

static void test_plain_load(void)
{
    const uint32_t sizes[] = {
        FR_IMAGE_MIN_BYTES, 0x100, 0x104, 0x7FC, 0x800, 0x804, 0x1000, 0x2800, 0xB2F4, FR_APP_SPACE - 4, FR_APP_SPACE,
    };
    const uint32_t blocks[] = {FR_LOADER_BLOCK_MAX, 250, 232, 2};
    answer_t a;

    for (unsigned s = 0; s < sizeof sizes / sizeof sizes[0]; s++) {
        for (unsigned b = 0; b < sizeof blocks / sizeof blocks[0]; b++) {
            if (blocks[b] == 2 && sizes[s] > 0x2800) {
                continue; /* two bytes a line is a long way to go */
            }
            uint8_t *image = make_image(sizes[s], 100 + s, "0.2.0");
            chip_blank();
            wire_reset(FR_LOADER_NO_FIRMWARE);
            pc_block = blocks[b];
            if (blocks[b] < FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES) {
                /* The first block has to carry the header whole. */
                pc_block = FR_LOADER_BLOCK_MAX;
                CHECK(answers("BEGIN,2800", "OK,BEGIN"));
                CHECK(answers("DATA,0,0102", "ERR,FILE,NONE"));
            }
            CHECK(pc_load(image, sizes[s]) == LOAD_OK);
            CHECK(flash_holds(image, sizes[s]) && flash_check() == FR_IMAGE_OK);
            CHECK(others_untouched());
            /* A page is erased once, and only the pages the image reaches. */
            CHECK(chip.erases == (long)((sizes[s] + FR_PAGE_BYTES - 1) / FR_PAGE_BYTES));
            for (uint32_t i = sizes[s] + (FR_PAGE_BYTES - sizes[s] % FR_PAGE_BYTES) % FR_PAGE_BYTES; i < FR_APP_SPACE; i++) {
                if (app_flash()[i] != 0xFF) {
                    CHECK(false);
                    break;
                }
            }
            CHECK(!fr_loader_loading(&wire.loader));
            CHECK(request("END", fits_end, 0, &a) && is(&a, 0, "OK")); /* asked twice: the same answer */
            CHECK(request("RUN", fits_run, 0, &a) && is(&a, 0, "OK"));
            CHECK(fr_loader_action(&wire.loader) == FR_LOADER_START_FIRMWARE);
            free(image);
        }
    }
    pc_block = FR_LOADER_BLOCK_MAX;

    /* A block may end anywhere, a page boundary included or not. */
    for (uint32_t block = 224; block <= 256; block += 2) {
        uint8_t *image = make_image(0x1C00, block, "0.2.0");
        chip_blank();
        wire_reset(FR_LOADER_NO_FIRMWARE);
        pc_block = block;
        CHECK(pc_load(image, 0x1C00) == LOAD_OK && flash_holds(image, 0x1C00) && flash_check() == FR_IMAGE_OK);
        CHECK(chip.erases == 4 && others_untouched());
        free(image);
    }
    pc_block = FR_LOADER_BLOCK_MAX;
}

/* A new image over an old one: longer, shorter, the same. */
static void test_load_over_firmware(void)
{
    uint8_t *old = make_image(0x5000, 1, "0.1.9");
    const uint32_t sizes[] = {0x5000, 0x2804, 0x7FFC};
    for (unsigned s = 0; s < 3; s++) {
        uint8_t *image = make_image(sizes[s], 2 + s, "0.2.0");
        chip_blank();
        memcpy(app_flash(), old, 0x5000);
        wire_reset(FR_LOADER_ASKED);
        CHECK(flash_check() == FR_IMAGE_OK);
        CHECK(pc_load(image, sizes[s]) == LOAD_OK);
        CHECK(flash_holds(image, sizes[s]) && flash_check() == FR_IMAGE_OK && others_untouched());
        free(image);
    }
    /* The very same image again. */
    chip_blank();
    memcpy(app_flash(), old, 0x5000);
    wire_reset(FR_LOADER_ASKED);
    CHECK(pc_load(old, 0x5000) == LOAD_OK && flash_holds(old, 0x5000) && flash_check() == FR_IMAGE_OK);
    free(old);
}

/* ---- The wrong file -------------------------------------------------------------------- */

static void test_wrong_file(void)
{
    const uint32_t length = 0x3000;
    uint8_t *old = make_image(0x4800, 1, "0.1.9");
    uint8_t *good = make_image(length, 2, "0.2.0");
    uint8_t *file = malloc(FR_APP_SPACE);

    struct {
        const char *what;
        uint32_t at;
        uint32_t value;
        const char *refusal;
    } wrong[] = {
        {"not firmware at all", FR_IMAGE_HEADER_AT, 0x464C457Fu, "NONE"},
        {"firmware for another board", FR_IMAGE_HEADER_AT + 4, 0x00010001u, "BOARD"},
        {"firmware built to start at the beginning of flash", FR_IMAGE_HEADER_AT + 8, FR_FLASH_BASE, "BASE"},
        {"a length that is not the file's", FR_IMAGE_HEADER_AT + 12, length - 4, "LENGTH"},
        {"a stack outside RAM", 0, 0x08001000u, "VECTORS"},
        {"a start inside the loader", 4, (FR_FLASH_BASE + 0xC1u), "VECTORS"},
    };
    for (unsigned i = 0; i < sizeof wrong / sizeof wrong[0]; i++) {
        memcpy(file, good, length);
        put32(file + wrong[i].at, wrong[i].value);
        /* Its checksum is right: the checksum is not what refuses it. */
        put32(file + length - 4, fr_crc32(0, file, length - 4));

        chip_blank();
        memcpy(app_flash(), old, 0x4800);
        wire_reset(FR_LOADER_ASKED);
        CHECK(pc_load(file, length) == LOAD_REFUSED);
        CHECK(strcmp(pc_refusal, wrong[i].refusal) == 0);
        /* Nothing was erased: the firmware that was there still is, and runs. */
        CHECK(chip.ops == 0 && flash_holds(old, 0x4800) && flash_check() == FR_IMAGE_OK && others_untouched());
        answer_t a;
        CHECK(request("RUN", fits_run, 0, &a) && is(&a, 0, "OK"));
    }

    /* The firmware as it was built before the loader: it starts at the
     * beginning of flash and has no header where one is looked for. */
    for (uint32_t i = 0; i < length; i++) {
        file[i] = (uint8_t)(i * 7u);
    }
    put32(file, FR_KEPT_AT);
    put32(file + 4, (FR_FLASH_BASE + 0x1234u) | 1u);
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    CHECK(pc_load(file, length) == LOAD_REFUSED && chip.ops == 0);

    /* A file too big for the chip, and one of no length. */
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    CHECK(pc_load(good, FR_APP_SPACE + 4) == LOAD_REFUSED && strcmp(pc_refusal, "SIZE") == 0 && chip.ops == 0);
    CHECK(pc_load(good, 0) == LOAD_REFUSED && chip.ops == 0);

    /* A good file whose later bytes were damaged on the PC's disk: it is
     * written, fails its checksum at the end, and is never started. */
    memcpy(file, good, length);
    file[length / 2] ^= 0x10;
    chip_blank();
    memcpy(app_flash(), old, 0x4800);
    wire_reset(FR_LOADER_ASKED);
    CHECK(pc_load(file, length) == LOAD_GAVE_UP);
    CHECK(flash_check() == FR_IMAGE_BAD_CRC && others_untouched());
    CHECK(answers("RUN", "ERR,NOFW,CRC"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_GO_ON);
    /* And the right file after it loads. */
    CHECK(pc_load(good, length) == LOAD_OK && flash_holds(good, length) && flash_check() == FR_IMAGE_OK);

    free(file);
    free(good);
    free(old);
}

/* ---- Blocks out of turn ---------------------------------------------------------------- */

static void data_line(char *body, const uint8_t *image, uint32_t at, uint32_t n)
{
    int len = sprintf(body, "DATA,%X,", (unsigned)at);
    for (uint32_t i = 0; i < n; i++) {
        len += sprintf(body + len, "%02X", image[at + i]);
    }
}

static void test_out_of_turn(void)
{
    const uint32_t length = 0x1400;
    uint8_t *image = make_image(length, 5, "0.2.0");
    uint8_t *other = make_image(length, 6, "0.2.0");
    char body[LINE_BYTES];

    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    CHECK(answers("BEGIN,1400", "OK,BEGIN"));
    data_line(body, image, 0x100, 0x100);
    CHECK(answers(body, "ERR,SEQ,0")); /* ahead of its turn */
    CHECK(chip.ops == 0);
    data_line(body, image, 0, 0x100);
    CHECK(answers(body, "OK,DATA,100"));
    CHECK(answers(body, "OK,DATA,100")); /* the same again: taken, not written twice */
    CHECK(chip.erases == 1 && chip.programs == 1);
    data_line(body, image, 0x200, 0x100);
    CHECK(answers(body, "ERR,SEQ,100")); /* one skipped */
    data_line(body, image, 0x100, 0x100);
    CHECK(answers(body, "OK,DATA,200"));
    data_line(body, image, 0, 0x100);
    CHECK(answers(body, "OK,DATA,200")); /* an old one again: the answer is where the loader stands */
    data_line(body, other, 0, 0x100);
    CHECK(answers(body, "ERR,SEQ,200")); /* an old offset with other bytes: not taken for a repeat */
    data_line(body, image, 0x180, 0x100);
    CHECK(answers(body, "ERR,SEQ,200")); /* half old, half new */
    CHECK(chip.erases == 1 && chip.programs == 2);

    /* Sizes DATA refuses: none, odd, an odd offset, past the image's end. */
    CHECK(answers("DATA,200,", "ERR,SIZE,200"));
    CHECK(answers("DATA,200,01", "ERR,SIZE,200"));
    CHECK(answers("DATA,201,0102", "ERR,SIZE,200"));
    CHECK(answers("DATA,1400,0102", "ERR,SIZE,200"));
    CHECK(answers("DATA,13FF,0102", "ERR,SIZE,200"));
    CHECK(answers("DATA,FFFFFFFE,0102", "ERR,SIZE,200"));
    /* More bytes than a line may carry. */
    memset(body, 0, sizeof body);
    strcpy(body, "DATA,200,");
    memset(body + 9, '0', 2 * (FR_LOADER_BLOCK_MAX + 2));
    CHECK(answers(body, "ERR,LINE"));
    CHECK(chip.erases == 1 && chip.programs == 2);

    /* END before the end says where to go on, and the load does go on. */
    CHECK(answers("END", "ERR,SHORT,200"));
    CHECK(fr_loader_loading(&wire.loader));
    for (uint32_t at = 0x200; at < length; at += 0x100) {
        data_line(body, image, at, 0x100);
        char expected[32];
        sprintf(expected, "OK,DATA,%X", (unsigned)(at + 0x100));
        CHECK(answers(body, expected));
    }
    /* A block past the last. */
    CHECK(answers("DATA,1400,0102", "ERR,SIZE,1400"));
    CHECK(answers("END", "OK,END"));
    CHECK(answers("END", "OK,END"));
    CHECK(flash_holds(image, length) && flash_check() == FR_IMAGE_OK);
    /* After the end, a block is no longer part of a load. */
    data_line(body, image, 0, 0x100);
    CHECK(answers(body, "ERR,NOLOAD"));
    CHECK(flash_holds(image, length) && others_untouched());

    /* BEGIN in the middle of a load starts it over from the first page. */
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    CHECK(answers("BEGIN,1400", "OK,BEGIN"));
    for (uint32_t at = 0; at < 0xA00; at += 0x100) {
        char expected[32];
        data_line(body, other, at, 0x100);
        sprintf(expected, "OK,DATA,%X", (unsigned)(at + 0x100));
        CHECK(answers(body, expected));
    }
    CHECK(answers("BEGIN,1400", "OK,BEGIN"));
    CHECK(pc_load(image, length) == LOAD_OK && flash_holds(image, length) && flash_check() == FR_IMAGE_OK);

    free(other);
    free(image);
}

/* ---- A line that drops, damages and repeats -------------------------------------------- */

static void test_bad_line(void)
{
    const faults_t kinds[] = {
        {.drop_request = 150},
        {.damage_request = 150},
        {.repeat_request = 300},
        {.lose_newline = 100},
        {.noise = 200},
        {.drop_reply = 150},
        {.damage_reply = 150},
        {30, 30, 30, 20, 30, 30, 30},        /* all of it at once */
        {200, 200, 200, 100, 200, 200, 200}, /* a line nothing gets through for long */
    };
    const unsigned hopeless = sizeof kinds / sizeof kinds[0] - 1;
    long loads = 0, done = 0, hopeless_done = 0;

    for (unsigned k = 0; k < sizeof kinds / sizeof kinds[0]; k++) {
        for (uint32_t seed = 1; seed <= 60; seed++) {
            uint32_t length = (FR_IMAGE_MIN_BYTES + below(0x3000)) & ~3u;
            uint8_t *old = make_image(0x3000, seed, "0.1.9");
            uint8_t *image = make_image(length, 1000 + seed, "0.2.0");
            chip_blank();
            memcpy(app_flash(), old, 0x3000);
            wire_reset(FR_LOADER_ASKED);
            wire.faults = kinds[k];
            rng_state = seed * 7919u + k;
            pc_block = seed % 3 == 0 ? 250 : FR_LOADER_BLOCK_MAX;

            load_result_t result = pc_load(image, length);
            CHECK(result != LOAD_REFUSED);
            if (k == hopeless) {
                hopeless_done += result == LOAD_OK;
            } else {
                loads++;
                done += result == LOAD_OK;
            }
            if (result == LOAD_OK) {
                CHECK(flash_holds(image, length) && flash_check() == FR_IMAGE_OK);
            } else if (flash_check() == FR_IMAGE_OK) {
                /* The PC gave up, and what is in flash checks out: then it
                 * is one of the two images, whole. */
                CHECK(flash_holds(image, length) || flash_holds(old, 0x3000));
            }
            CHECK(others_untouched());

            /* Whatever happened, the next try over a good line works. */
            wire.faults = NO_FAULTS;
            wire.reply_count = 0;
            fr_loader_line_reset(&wire.loader);
            pc_block = FR_LOADER_BLOCK_MAX;
            CHECK(pc_load(image, length) == LOAD_OK);
            CHECK(flash_holds(image, length) && flash_check() == FR_IMAGE_OK && others_untouched());
            free(image);
            free(old);
        }
    }
    /* The PC's patience is finite. At every rate but the last it is enough
     * every time; on the last line most loads are given up, and what was
     * held to above is that giving up leaves nothing that runs half loaded. */
    CHECK(done == loads);
    CHECK(hopeless_done < 60);
}

/* ---- Flash that does not do as it is told ---------------------------------------------- */

static void test_flash_faults(void)
{
    const uint32_t length = 0x2C00;
    uint8_t *image = make_image(length, 11, "0.2.0");
    char body[LINE_BYTES];

    /* One erase that reports a fault: the block is refused, the loader
     * stands at the start of that page, and the load goes on from there. */
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    CHECK(answers("BEGIN,2C00", "OK,BEGIN"));
    for (uint32_t at = 0; at < 0x800; at += 0x100) {
        data_line(body, image, at, 0x100);
        tell(body);
    }
    chip.fail_erases = 1;
    data_line(body, image, 0x800, 0x100);
    CHECK(answers(body, "ERR,FLASH,800"));
    CHECK(answers(body, "OK,DATA,900"));

    /* A write that faults part of the way through a page: back to the
     * page's start, which is erased again. */
    data_line(body, image, 0x900, 0x100);
    chip.fail_programs = 1;
    CHECK(answers(body, "ERR,FLASH,800"));
    long erases = chip.erases;
    CHECK(answers(body, "ERR,SEQ,800")); /* the PC has to go back too */
    data_line(body, image, 0x800, 0x100);
    CHECK(answers(body, "OK,DATA,900"));
    CHECK(chip.erases == erases + 1);

    /* A write that reports nothing and left a bit wrong: found by reading back. */
    data_line(body, image, 0x900, 0x100);
    chip.silent_bad_programs = 1;
    CHECK(answers(body, "ERR,FLASH,800"));

    /* An erase that reports nothing and left a byte standing: found before
     * anything is written to the page, or by the write, or by reading back. */
    data_line(body, image, 0x800, 0x100);
    chip.silent_bad_erases = 1;
    CHECK(answers(body, "ERR,FLASH,800"));
    CHECK(answers(body, "OK,DATA,900"));
    free(image);

    /* The same through the pretend PC, at random: a few faults in a load are ridden out. */
    for (uint32_t seed = 1; seed <= 200; seed++) {
        image = make_image(length, seed, "0.2.0");
        chip_blank();
        wire_reset(FR_LOADER_NO_FIRMWARE);
        rng_state = seed;
        pc_block = seed % 2 ? 250 : FR_LOADER_BLOCK_MAX;
        /* Lines until a random point, then a few faults of each kind. */
        wire.stop_after = 0;
        chip.fail_erases = 0;
        CHECK(answers("BEGIN,2C00", "OK,BEGIN"));
        uint32_t upto = below(length / 0x100) * 0x100;
        for (uint32_t at = 0; at < upto; at += 0x100) {
            data_line(body, image, at, 0x100);
            tell(body);
        }
        chip.fail_erases = (int)below(3);
        chip.silent_bad_erases = (int)below(3);
        chip.fail_programs = (int)below(3);
        chip.silent_bad_programs = (int)below(3);
        CHECK(pc_load(image, length) == LOAD_OK);
        CHECK(flash_holds(image, length) && flash_check() == FR_IMAGE_OK && others_untouched());
        free(image);
    }
    pc_block = FR_LOADER_BLOCK_MAX;

    /* Flash that never erases: the PC gives up, and nothing is started. */
    image = make_image(length, 12, "0.2.0");
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);
    chip.fail_erases = 1000000;
    CHECK(pc_load(image, length) == LOAD_GAVE_UP);
    CHECK(flash_check() != FR_IMAGE_OK && others_untouched());
    CHECK(answers("RUN", "ERR,NOFW,NONE"));
    free(image);
}

/* ---- A load cut off -------------------------------------------------------------------- */

/* After a cut: what is in flash, and that the load can be run again. */
static void after_a_cut(const uint8_t *old, uint32_t old_length, const uint8_t *image, uint32_t length, bool power_lost)
{
    fr_image_result_t result = flash_check();
    if (result == FR_IMAGE_OK) {
        /* Whole, so it is one of the two, and it may be started. */
        CHECK(flash_holds(image, length) || flash_holds(old, old_length));
    }
    CHECK(others_untouched());

    /* What the loader does at the next power-up follows from that check
     * alone: it starts what checks out and stays when nothing does. */
    uint32_t word = 0x5A17C0DEu;
    CHECK(fr_boot_decide(&word, false, true, false) == FR_BOOT_RUN);

    /* Try again. After a power cut it is a new start of the loader; after
     * the PC went away it is the same loader, still mid-load. */
    chip.dead = false;
    chip.die_at = 0;
    if (power_lost) {
        wire_reset(result == FR_IMAGE_OK ? FR_LOADER_ASKED : FR_LOADER_NO_FIRMWARE);
    } else {
        wire.pc_gone = false;
        wire.stop_after = 0;
        wire.reply_count = 0;
        fr_loader_line_reset(&wire.loader);
    }
    CHECK(pc_load(image, length) == LOAD_OK);
    CHECK(flash_holds(image, length) && flash_check() == FR_IMAGE_OK && others_untouched());
}

static void test_cut_off(void)
{
    const uint32_t old_length = 0x2404;
    const uint32_t length = 0x1F0C;
    uint8_t *old = make_image(old_length, 21, "0.1.9");
    uint8_t *image = make_image(length, 22, "0.2.0");
    long whole_old = 0;

    /* How many erases and writes a clean load is, and how many lines. */
    chip_blank();
    memcpy(app_flash(), old, old_length);
    wire_reset(FR_LOADER_ASKED);
    CHECK(pc_load(image, length) == LOAD_OK);
    long ops = chip.ops;
    long lines = wire.lines_sent;
    CHECK(ops > 30 && lines > 30);

    /* Power lost inside each erase and each write in turn, eight different
     * ways each: how far it had got, and what the bytes it was on were left as. */
    for (long op = 1; op <= ops; op++) {
        for (uint32_t way = 1; way <= 8; way++) {
            chip_blank();
            memcpy(app_flash(), old, old_length);
            wire_reset(FR_LOADER_ASKED);
            rng_state = (uint32_t)op * 131u + way;
            chip.die_at = op;
            CHECK(pc_load(image, length) == LOAD_GAVE_UP);
            CHECK(chip.dead && chip.ops == op);
            if (flash_check() == FR_IMAGE_OK) {
                if (op == 1) {
                    /* The first erase, cut before it erased anything. */
                    CHECK(flash_holds(old, old_length));
                    whole_old++;
                } else {
                    /* The last write, cut as it finished. Nothing between
                     * those two leaves anything that checks out. */
                    CHECK(op == ops && flash_holds(image, length));
                }
            }
            after_a_cut(old, old_length, image, length, true);
        }
    }
    CHECK(whole_old <= 8);

    /* The PC going away after each line in turn. Once with the board losing
     * power as well, between two lines, which is the clean way to lose it;
     * and once with the board staying powered, which leaves the loader
     * mid-load for the next PC to start over. */
    for (long sent = 1; sent <= lines; sent++) {
        for (int power_lost = 0; power_lost <= 1; power_lost++) {
            chip_blank();
            memcpy(app_flash(), old, old_length);
            wire_reset(FR_LOADER_ASKED);
            wire.stop_after = sent;
            load_result_t result = pc_load(image, length);
            CHECK(result == (sent < lines ? LOAD_GAVE_UP : LOAD_OK));
            if (sent <= 2) {
                CHECK(chip.ops == 0); /* INFO and BEGIN touch nothing */
            }
            if (chip.ops == 0) {
                CHECK(flash_holds(old, old_length) && flash_check() == FR_IMAGE_OK);
            } else if (chip.ops < ops) {
                CHECK(flash_check() != FR_IMAGE_OK);
            } else {
                /* All the data in, with or without the END: whole. */
                CHECK(flash_holds(image, length) && flash_check() == FR_IMAGE_OK);
            }
            after_a_cut(old, old_length, image, length, power_lost != 0);
        }
    }

    /* The same image loaded over itself and cut: the part already rewritten
     * and the part not yet reached are both the image's own, so only the
     * page being worked on can be wrong. Never taken for whole unless it is. */
    for (long op = 1; op <= ops; op++) {
        chip_blank();
        memcpy(app_flash(), image, length);
        wire_reset(FR_LOADER_ASKED);
        rng_state = (uint32_t)op * 977u;
        chip.die_at = op;
        CHECK(pc_load(image, length) == LOAD_GAVE_UP);
        if (flash_check() == FR_IMAGE_OK) {
            CHECK(flash_holds(image, length));
        }
        after_a_cut(image, length, image, length, true);
    }

    free(image);
    free(old);
}

/* ---- The start decision with a loader in it -------------------------------------------- */

static void test_run_and_chip(void)
{
    uint8_t *image = make_image(0x2000, 31, "0.2.0");
    chip_blank();
    wire_reset(FR_LOADER_NO_FIRMWARE);

    /* Nothing to run: RUN is refused and the loader goes on. */
    CHECK(answers("RUN", "ERR,NOFW,NONE"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_GO_ON);
    /* Half an image: refused the same way, by its checksum. */
    memcpy(app_flash(), image, 0x1000);
    CHECK(answers("RUN", "ERR,NOFW,CRC"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_GO_ON);
    /* RUN in the middle of a load. */
    CHECK(answers("BEGIN,2000", "OK,BEGIN"));
    CHECK(answers("RUN", "ERR,NOFW,CRC"));
    /* The chip's own loader can always be asked for: it is the way out when
     * nothing here works. */
    CHECK(answers("CHIP", "OK,CHIP"));
    CHECK(fr_loader_action(&wire.loader) == FR_LOADER_START_CHIP_LOADER);
    CHECK(chip.ops == 0 && others_untouched());
    free(image);
}

int main(void)
{
    test_crc32();
    test_image_check();
    test_lines();
    test_plain_load();
    test_load_over_firmware();
    test_wrong_file();
    test_out_of_turn();
    test_bad_line();
    test_flash_faults();
    test_cut_off();
    test_run_and_chip();
    printf("%ld checks, %ld failed\n", checks, failures);
    return failures ? 1 : 0;
}
