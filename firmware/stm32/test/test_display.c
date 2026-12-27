/* The display pictures (src/fr_display.c), on the PC. With -v it also prints
 * some of them, '#' for a lit pixel; `make preview` draws them all as PNGs.
 *
 * The layout is held here a second time: a test says what each screen should
 * have where, in words and rows, a plain drawing of that is made from the
 * font's tables pixel by pixel, and whole pictures are compared with it.
 * What the tables hold is looked at by eye, in the preview.
 *
 * Pages are drawn into 128 bytes on the heap and strings are passed in
 * blocks of their exact size, so the address sanitizer build stops on a
 * byte written past a page or read past the end of a string.
 *
 * What this cannot check is anything a display has to show: which controller
 * the modules carry, that its set-up bytes give a picture, which way up it
 * is, the SH1106's column offset, and what the two contrast values look
 * like. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "fr_art.h"
#include "fr_display.h"
#include "fr_font.h"

static int checks, failures;
static bool verbose;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); \
        } \
    } while (0)

#define COUNT(a) (sizeof(a) / sizeof(a)[0])
#define DOTS "\x7F" /* the ellipsis, in the model's strings */

enum { WIDTH = FR_DISPLAY_WIDTH, HEIGHT = 64, METER_TOP = 57 };

typedef struct {
    uint8_t page[FR_DISPLAY_PAGES][WIDTH];
} pic_t;

static void render(const fr_display_view_t *v, pic_t *p)
{
    uint8_t *out = malloc(WIDTH);
    if (out == NULL) {
        abort();
    }
    for (uint8_t n = 0; n < FR_DISPLAY_PAGES; n++) {
        memset(out, 0xA5, WIDTH); /* what was there before must not show through */
        fr_display_render_page(v, n, out);
        memcpy(p->page[n], out, WIDTH);
    }
    free(out);
}

static bool lit(const pic_t *p, int x, int y)
{
    return ((p->page[y / 8][x] >> (y % 8)) & 1) != 0;
}

/* Lit pixels in the rows top to bottom, both included. */
static int lit_in_rows(const pic_t *p, int top, int bottom)
{
    int n = 0;
    for (int y = top; y <= bottom; y++) {
        for (int x = 0; x < WIDTH; x++) {
            n += lit(p, x, y);
        }
    }
    return n;
}

/* Bit n set: page n is not the same in the two. */
static uint8_t pages_that_differ(const pic_t *a, const pic_t *b)
{
    uint8_t mask = 0;
    for (int n = 0; n < FR_DISPLAY_PAGES; n++) {
        if (memcmp(a->page[n], b->page[n], WIDTH) != 0) {
            mask |= (uint8_t)(1u << n);
        }
    }
    return mask;
}

/* A copy in a block of exactly its own size. */
static char *heap(const char *s)
{
    size_t size = strlen(s) + 1;
    char *copy = malloc(size);
    if (copy == NULL) {
        abort();
    }
    memcpy(copy, s, size);
    return copy;
}

static fr_display_view_t view(fr_view_t kind, const char *name, const char *text, uint16_t level)
{
    fr_display_view_t v = {.view = kind, .name = name, .text = text, .alert = "", .level = level};
    return v;
}

static fr_display_view_t notice(fr_notice_t kind, uint8_t drift)
{
    fr_display_view_t v = view(FR_VIEW_LABEL_DIM, "", "", 0);
    v.notice = kind;
    v.drift = drift;
    return v;
}

static void print_rows(const pic_t *p, int top, int bottom)
{
    for (int y = top; y <= bottom; y++) {
        char line[WIDTH + 1];
        for (int x = 0; x < WIDTH; x++) {
            line[x] = lit(p, x, y) ? '#' : '.';
        }
        line[WIDTH] = 0;
        printf("%s\n", line);
    }
}

static void show(const char *title, const fr_display_view_t *v)
{
    pic_t p;
    render(v, &p);
    printf("\n%s\n", title);
    print_rows(&p, 0, HEIGHT - 1);
}

/* ---- a plain drawing of what should be there ---- */

typedef struct {
    bool lit[HEIGHT][WIDTH];
} model_t;

static void flip(model_t *m, int x, int y)
{
    if (x >= 0 && x < WIDTH && y >= 0 && y < HEIGHT) {
        m->lit[y][x] = !m->lit[y][x];
    }
}

static void m_box(model_t *m, int left, int top, int right, int bottom)
{
    for (int y = top; y <= bottom; y++) {
        for (int x = left; x <= right; x++) {
            flip(m, x, y);
        }
    }
}

static void m_shape(model_t *m, const uint8_t *data, int columns, int depth, int x, int y)
{
    for (int i = 0; i < columns; i++) {
        for (int row = 0; row < 8 * depth; row++) {
            if ((data[i * depth + row / 8] >> (row % 8)) & 1) {
                flip(m, x + i, y + row);
            }
        }
    }
}

/* Plain ASCII, DOTS for the ellipsis; capitals start at row top. Returns the
 * next character's column. */
static int m_text(model_t *m, const fr_face_t *face, const char *s, int x, int top)
{
    for (; *s != 0; s++) {
        const fr_glyph_t *g = &face->glyph[*s - 0x20];
        m_shape(m, face->columns + g->at, g->columns, face->depth, x, top - face->above);
        x += g->advance;
    }
    return x;
}

/* Columns to the end of the last shape. */
static int text_width(const fr_face_t *face, const char *s)
{
    int x = 0, end = 0;
    for (; *s != 0; s++) {
        const fr_glyph_t *g = &face->glyph[*s - 0x20];
        end = g->columns > 0 ? x + g->columns : end;
        x += g->advance;
    }
    return end;
}

/* How many of a figure's columns are dark before it starts. */
static int indent(const fr_face_t *face, int glyph)
{
    const fr_glyph_t *g = &face->glyph[glyph];
    int n = 0;
    while (true) {
        for (int k = 0; k < face->depth; k++) {
            if (face->columns[g->at + n * face->depth + k] != 0) {
                return n;
            }
        }
        n++;
    }
}

/* The figures, then the percent sign a column further on and on the same
 * foot. 100 starts at its left edge, less one column. */
static void m_level(model_t *m, const fr_face_t *face, int zero, const fr_face_t *sign, int percent, int x, int top)
{
    char digits[8];
    snprintf(digits, sizeof digits, "%d", percent);
    if (percent == 100 && indent(face, zero + 1) > 1) {
        x -= indent(face, zero + 1) - 1;
    }
    for (const char *d = digits; *d != 0; d++) {
        const fr_glyph_t *g = &face->glyph[zero + *d - '0'];
        m_shape(m, face->columns + g->at, g->columns, face->depth, x, top - face->above);
        x += g->advance;
    }
    m_text(m, sign, "%", x + 1, top + face->cap - sign->cap);
}

static void m_meter(model_t *m, int left, int left_mark, int right, int right_mark, int top, bool ends)
{
    const int bar[2] = {left, right}, mark[2] = {left_mark, right_mark};
    for (int y = 0; y < 7; y++) {
        for (int x = 0; x < WIDTH; x++) {
            int side = y < 3 ? 0 : 1;
            bool on = y != 3 && ((x < bar[side] && x % 4 != 3) || (x < mark[side] && x >= mark[side] - 2));
            m->lit[top + y][x] = on || (ends && (x == 0 || x == WIDTH - 1));
        }
    }
}

/* The drawn fader: 54 rows, the cap 9 rows by 11 columns with three ridges. */
static void m_fader(model_t *m, int percent)
{
    int cap = 45 - percent * 45 / 100;
    for (int y = 0; y < 54; y++) {
        for (int x = 117; x < 128; x++) {
            bool on;
            if (y >= cap && y < cap + 9) {
                bool ridge = y == cap + 2 || y == cap + 4 || y == cap + 6;
                on = !ridge || x < 119 || x > 125;
            } else if (y > cap + 9) {
                on = x >= 121 && x <= 123;
            } else {
                on = y < cap - 1 && x == 122 && y % 2 == 0;
            }
            m->lit[y][x] = on;
        }
    }
}

static int wrong_pixels(const fr_display_view_t *v, const model_t *m)
{
    pic_t p;
    int wrong = 0;
    render(v, &p);
    for (int y = 0; y < HEIGHT; y++) {
        for (int x = 0; x < WIDTH; x++) {
            wrong += lit(&p, x, y) != m->lit[y][x];
        }
    }
    return wrong;
}

/* Rows top to bottom, both included, are the model's. */
static bool rows_match(const pic_t *p, const model_t *m, int top, int bottom)
{
    for (int y = top; y <= bottom; y++) {
        for (int x = 0; x < WIDTH; x++) {
            if (lit(p, x, y) != m->lit[y][x]) {
                return false;
            }
        }
    }
    return true;
}

/* A picture moved so that its lit part starts at the top left corner. */
static void to_corner(const pic_t *p, model_t *m, int *left, int *top)
{
    int x0 = WIDTH, y0 = HEIGHT;
    for (int y = 0; y < HEIGHT; y++) {
        for (int x = 0; x < WIDTH; x++) {
            if (lit(p, x, y)) {
                x0 = x < x0 ? x : x0;
                y0 = y < y0 ? y : y0;
            }
        }
    }
    memset(m, 0, sizeof *m);
    for (int y = y0; y < HEIGHT; y++) {
        for (int x = x0; x < WIDTH; x++) {
            m->lit[y - y0][x - x0] = lit(p, x, y);
        }
    }
    *left = x0;
    *top = y0;
}

/* The same, for a model. */
static void model_to_corner(const model_t *from, model_t *m)
{
    pic_t p;
    int x, y;
    memset(&p, 0, sizeof p);
    for (int row = 0; row < HEIGHT; row++) {
        for (int col = 0; col < WIDTH; col++) {
            if (from->lit[row][col]) {
                p.page[row / 8][col] |= (uint8_t)(1u << (row % 8));
            }
        }
    }
    to_corner(&p, m, &x, &y);
}

/* A picture that drifts is the same picture in every place, whole each time
 * (what is drawn at a corner is `want`), and the places differ. */
static void check_drifts(fr_display_view_t v, const model_t *want, int places_min)
{
    model_t corner;
    int seen[FR_DISPLAY_DRIFTS][2], places = 0;
    model_to_corner(want, &corner);
    for (int d = 0; d < FR_DISPLAY_DRIFTS; d++) {
        pic_t p;
        model_t m;
        v.drift = (uint8_t)d;
        render(&v, &p);
        to_corner(&p, &m, &seen[d][0], &seen[d][1]);
        CHECK(memcmp(&m, &corner, sizeof m) == 0);
        bool fresh = true;
        for (int i = 0; i < d; i++) {
            fresh = fresh && (seen[i][0] != seen[d][0] || seen[i][1] != seen[d][1]);
        }
        places += fresh;
        /* Only the low four bits count. */
        pic_t q;
        v.drift = (uint8_t)(d + 32);
        render(&v, &q);
        CHECK(pages_that_differ(&p, &q) == 0);
    }
    CHECK(places >= places_min);
}

/* True if the bytes draw exactly what the plain text does, as a name and as
 * a second line. */
static bool draws_as(const char *bytes, const char *plain)
{
    char *a = heap(bytes), *b = heap(plain);
    fr_display_view_t va = view(FR_VIEW_LABEL, a, a, 500), vb = view(FR_VIEW_LABEL, b, b, 500);
    pic_t pa, pb;
    render(&va, &pa);
    render(&vb, &pb);
    free(a);
    free(b);
    return pages_that_differ(&pa, &pb) == 0;
}

/* ---- the tests ---- */

/* The tables hold together: every shape is inside them, inside its face's
 * rows and inside its own advance, and no two of a face are alike. */
static void test_font(void)
{
    static const struct {
        const fr_face_t *face;
        unsigned glyphs, bytes, cap;
        bool text;
    } faces[] = {
        {&fr_small, COUNT(fr_small_glyph), sizeof fr_small_columns, 11, true},
        {&fr_large, COUNT(fr_large_glyph), sizeof fr_large_columns, 15, true},
        {&fr_level, COUNT(fr_level_glyph), sizeof fr_level_columns, 20, false},
        {&fr_huge, COUNT(fr_huge_glyph), sizeof fr_huge_columns, 32, false},
    };
    for (unsigned f = 0; f < COUNT(faces); f++) {
        const fr_face_t *face = faces[f].face;
        CHECK(faces[f].glyphs == (faces[f].text ? FR_GLYPHS : 10));
        CHECK(face->cap == faces[f].cap);
        CHECK(face->rows <= 8 * face->depth && face->above + face->cap <= face->rows);
        for (unsigned g = 0; g < faces[f].glyphs; g++) {
            const fr_glyph_t *a = &face->glyph[g];
            unsigned n = (unsigned)a->columns * face->depth;
            CHECK(a->at + n <= faces[f].bytes);
            CHECK(a->advance >= a->columns);
            CHECK((a->columns == 0) == (faces[f].text && g == 0)); /* only the space is empty */
            for (unsigned i = 0; i < a->columns; i++) {
                uint32_t column = 0;
                for (unsigned k = 0; k < face->depth; k++) {
                    column |= (uint32_t)face->columns[a->at + i * face->depth + k] << (8 * k);
                }
                CHECK(((uint64_t)column >> face->rows) == 0);
            }
            for (unsigned h = 0; h < g; h++) {
                const fr_glyph_t *b = &face->glyph[h];
                if (g == 'l' - 0x20 && h == 'I' - 0x20) {
                    continue; /* the same stem in this design */
                }
                CHECK(a->columns != b->columns || memcmp(face->columns + a->at, face->columns + b->at, n) != 0);
            }
        }
        /* The figures share one advance, so a number does not jitter. */
        unsigned zero = faces[f].text ? '0' - 0x20 : 0;
        for (unsigned d = 1; d < 10; d++) {
            CHECK(face->glyph[zero + d].advance == face->glyph[zero].advance);
        }
    }
    /* Which way up and which way round: an L is a stem at the left and a foot
     * at the bottom. */
    const fr_glyph_t *l = &fr_large.glyph['L' - 0x20];
    const uint8_t *last = &fr_large_columns[l->at + (l->columns - 1) * 3];
    CHECK((last[0] | (last[1] << 8) | (last[2] << 16)) == (3 << (fr_large.above + fr_large.cap - 2)));
}

static void test_blank(void)
{
    fr_display_view_t v = view(FR_VIEW_BLANK, "Chrome", "a second line", 575);
    v.muted = true;
    v.focus = true;
    v.alert = "Fader stuck";
    v.meter[0] = 80;
    v.meter[1] = 100;
    v.peak[0] = 90;
    v.peak[1] = 100;
    pic_t p;
    for (int n = FR_NOTICE_NONE; n <= FR_NOTICE_CALIBRATING; n++) {
        v.notice = (fr_notice_t)n;
        render(&v, &p);
        CHECK(lit_in_rows(&p, 0, HEIGHT - 1) == 0);
    }
    /* A view that is none of the four draws nothing. So does a page that
     * does not exist, and it still clears the 128 bytes. */
    v.notice = FR_NOTICE_NONE;
    v.view = (fr_view_t)99;
    render(&v, &p);
    CHECK(lit_in_rows(&p, 0, HEIGHT - 1) == 0);
    v.view = FR_VIEW_LABEL;
    uint8_t out[WIDTH];
    memset(out, 0xFF, sizeof out);
    fr_display_render_page(&v, FR_DISPLAY_PAGES, out);
    int set = 0;
    for (int x = 0; x < WIDTH; x++) {
        set += out[x] != 0;
    }
    CHECK(set == 0);
}

static void test_label(void)
{
    /* A short name: large, the level under it, the meter at the foot. */
    fr_display_view_t v = view(FR_VIEW_LABEL, "Spotify", "", 575);
    v.meter[0] = 60;
    v.peak[0] = 90;
    v.meter[1] = 100;
    model_t m = {0};
    m_text(&m, &fr_large, "Spotify", 0, 1);
    m_level(&m, &fr_huge, 0, &fr_large, 58, 0, 22);
    m_fader(&m, 58);
    m_meter(&m, 76, 115, 128, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* A second line: the level gives way to it. */
    v = view(FR_VIEW_LABEL, "Spotify", "Now playing", 1000);
    model_t t = {0};
    m_text(&t, &fr_large, "Spotify", 0, 1);
    m_text(&t, &fr_small, "Now playing", 0, 24);
    m_level(&t, &fr_large, '0' - 0x20, &fr_large, 100, 0, 40);
    m_fader(&t, 100);
    m_meter(&t, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &t) == 0);

    /* An alert takes the line, with a mark before it. */
    v.alert = "Fader stuck";
    model_t a = {0};
    m_text(&a, &fr_large, "Spotify", 0, 1);
    m_box(&a, 0, 23, 7, 35);
    m_text(&a, &fr_small, "!", 2, 24);
    m_text(&a, &fr_small, "Fader stuck", 12, 24);
    m_level(&a, &fr_large, '0' - 0x20, &fr_large, 100, 0, 40);
    m_fader(&a, 100);
    m_meter(&a, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &a) == 0);
    v.text = "";
    CHECK(wrong_pixels(&v, &a) == 0);

    /* Nothing at all to say but the level. */
    v = view(FR_VIEW_LABEL, "", "", 0);
    model_t e = {0};
    m_level(&e, &fr_huge, 0, &fr_large, 0, 0, 22);
    m_fader(&e, 0);
    m_meter(&e, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &e) == 0);
}

static void test_focus(void)
{
    fr_display_view_t v = view(FR_VIEW_LABEL, "Microsoft Edge WebView2", "not shown", 70);
    v.focus = true;
    v.alert = "not shown";
    v.meter[1] = 25;
    model_t m = {0};
    m_text(&m, &fr_small, "Microsoft Edge" DOTS, 0, 1);
    m_level(&m, &fr_huge, 0, &fr_large, 7, 0, 16);
    m_fader(&m, 7);
    m_meter(&m, 0, 0, 32, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* Muted: the figures stay, and the crossed-out symbol says why nothing
     * is heard. */
    v.muted = true;
    m_shape(&m, fr_symbol_speaker_off, FR_SYMBOL, 3, 92, 16);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* The number is clear of the symbol at 100. */
    v = view(FR_VIEW_LABEL, "Spotify", "a line", 1000);
    v.focus = true;
    pic_t p;
    render(&v, &p);
    for (int y = 16; y < 48; y++) {
        for (int x = 92; x < 117; x++) {
            CHECK(!lit(&p, x, y));
        }
    }

    /* A label whose level is huge already is the same picture under a hand:
     * nothing jumps when it is touched. */
    v = view(FR_VIEW_LABEL, "Spotify", "", 500);
    fr_display_view_t held = v;
    held.focus = true;
    pic_t q;
    render(&v, &p);
    render(&held, &q);
    CHECK(pages_that_differ(&p, &q) == 0 && fr_display_changed_pages(&v, &held) == 0);
}

static void test_muted(void)
{
    static const uint16_t levels[] = {40, 575, 1000};
    static const char *const words[] = {"4%", "58%", "100%"};
    for (unsigned i = 0; i < COUNT(levels); i++) {
        for (int mic = 0; mic < 2; mic++) {
            fr_display_view_t v = view(FR_VIEW_LABEL, "Microphone", "not shown", levels[i]);
            v.muted = true;
            v.kind = mic ? FR_KIND_MICROPHONE : FR_KIND_PROGRAM;
            v.meter[0] = 50;
            model_t m = {0};
            m_text(&m, &fr_large, "Microphone", 0, 1);
            m_box(&m, 0, 30, 127, 53);
            m_shape(&m, mic ? fr_symbol_microphone_off : fr_symbol_speaker_off, FR_SYMBOL, 3, 5, 31);
            m_text(&m, &fr_large, "Muted", 33, 34);
            /* The sign ends five columns from the edge. */
            int figures = (int)(strlen(words[i]) - 1) * fr_small.glyph['0' - 0x20].advance;
            int x = 123 - figures - 1 - fr_small.glyph['%' - 0x20].columns;
            m_level(&m, &fr_small, '0' - 0x20, &fr_small, (levels[i] + 5) / 10, x, 38);
            m_meter(&m, 64, 0, 0, 0, METER_TOP, true);
            CHECK(wrong_pixels(&v, &m) == 0);
            /* Across the desk: more than a quarter of the display is lit. */
            pic_t p;
            render(&v, &p);
            CHECK(lit_in_rows(&p, 30, 53) > WIDTH * HEIGHT / 4);
        }
    }
}

static void test_devices(void)
{
    /* What is in the brackets is the second line. */
    fr_display_view_t v = view(FR_VIEW_LABEL, "Microphone (Yeti X)", "", 800);
    v.kind = FR_KIND_MICROPHONE;
    model_t m = {0};
    m_text(&m, &fr_large, "Microphone", 0, 1);
    m_shape(&m, fr_symbol_microphone, FR_SYMBOL, 3, 92, 0);
    m_text(&m, &fr_small, "Yeti X", 0, 24);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 80, 0, 40);
    m_fader(&m, 80);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* Cut by the 24 bytes a name may have: an ellipsis, and brackets inside
     * the brackets do not end it. */
    v = view(FR_VIEW_LABEL, "Speakers (Realtek(R) Aud", "", 800);
    v.kind = FR_KIND_OUTPUT;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Speakers", 0, 1);
    m_shape(&m, fr_symbol_speaker, FR_SYMBOL, 3, 92, 0);
    m_text(&m, &fr_small, "Realtek(R) Aud" DOTS, 0, 24);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 80, 0, 40);
    m_fader(&m, 80);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* The symbol is the kind's, whatever the name says: the app knows which
     * of the two the fader is on, and a name does not always tell. A text
     * from the app comes before the brackets; a program keeps its brackets. */
    v = view(FR_VIEW_LABEL, "Headset (WH-1000XM4)", "", 800);
    v.kind = FR_KIND_MICROPHONE;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Headset", 0, 1);
    m_shape(&m, fr_symbol_microphone, FR_SYMBOL, 3, 92, 0);
    m_text(&m, &fr_small, "WH-1000XM4", 0, 24);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 80, 0, 40);
    m_fader(&m, 80);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);
    v = view(FR_VIEW_LABEL, "Line In (USB)", "Hello", 800);
    v.kind = FR_KIND_OUTPUT;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Line In", 0, 1);
    m_shape(&m, fr_symbol_speaker, FR_SYMBOL, 3, 92, 0);
    m_text(&m, &fr_small, "Hello", 0, 24);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 80, 0, 40);
    m_fader(&m, 80);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);
    v = view(FR_VIEW_LABEL, "Game (2)", "", 800);
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Game (2)", 0, 1);
    m_level(&m, &fr_huge, 0, &fr_large, 80, 0, 22);
    m_fader(&m, 80);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* Brackets with nothing in them, and names that are nothing but. */
    static const char *const odd[] = {"A (", "A ()", " (", "(", " (x)", "A (b", "A ((((", "A (b) c", "A )("};
    for (unsigned i = 0; i < COUNT(odd); i++) {
        char *s = heap(odd[i]);
        v = view(FR_VIEW_LABEL, s, "", 0);
        v.kind = FR_KIND_OUTPUT;
        pic_t p;
        render(&v, &p);
        CHECK(lit_in_rows(&p, 0, HEIGHT - 1) > 0);
        free(s);
    }
}

/* A light: a bulb, "Off" where the others say "Muted", and no meter. */
static void test_light(void)
{
    /* On: the bulb is lit at the top right, and the foot of the screen is
     * dark whatever the meter's numbers are. */
    fr_display_view_t v = view(FR_VIEW_LABEL, "Couch lamp", "", 590);
    v.kind = FR_KIND_LIGHT;
    v.meter[0] = v.peak[0] = 80;
    v.meter[1] = v.peak[1] = 40;
    model_t m = {0};
    m_text(&m, &fr_large, "Couch lamp", 0, 1);
    m_shape(&m, fr_symbol_bulb, FR_SYMBOL, 3, 92, 0);
    m_level(&m, &fr_huge, 0, &fr_large, 59, 0, 22);
    m_fader(&m, 59);
    CHECK(wrong_pixels(&v, &m) == 0);
    pic_t p;
    render(&v, &p);
    CHECK(lit_in_rows(&p, 54, HEIGHT - 1) == 0);

    /* The same thing as a program has the meter and no bulb. */
    fr_display_view_t program = v;
    program.kind = FR_KIND_PROGRAM;
    pic_t q;
    render(&program, &q);
    CHECK(lit_in_rows(&q, METER_TOP, HEIGHT - 1) > 0);
    CHECK((fr_display_changed_pages(&v, &program) & 0x80) != 0);

    /* Off: the band, with the bulb not lit and "Off". */
    static const uint16_t levels[] = {0, 590, 1000};
    static const char *const words[] = {"0%", "59%", "100%"};
    for (unsigned i = 0; i < COUNT(levels); i++) {
        v.level = levels[i];
        v.muted = true;
        memset(&m, 0, sizeof m);
        m_text(&m, &fr_large, "Couch lamp", 0, 1);
        m_box(&m, 0, 30, 127, 53);
        m_shape(&m, fr_symbol_bulb_off, FR_SYMBOL, 3, 5, 31);
        m_text(&m, &fr_large, "Off", 33, 34);
        int figures = (int)(strlen(words[i]) - 1) * fr_small.glyph['0' - 0x20].advance;
        int x = 123 - figures - 1 - fr_small.glyph['%' - 0x20].columns;
        m_level(&m, &fr_small, '0' - 0x20, &fr_small, (levels[i] + 5) / 10, x, 38);
        CHECK(wrong_pixels(&v, &m) == 0);
    }

    /* Off, under a hand: the level large, and the bulb not lit beside it. */
    v.level = 590;
    v.focus = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_small, "Couch lamp", 0, 1);
    m_level(&m, &fr_huge, 0, &fr_large, 59, 0, 16);
    m_shape(&m, fr_symbol_bulb_off, FR_SYMBOL, 3, 92, 16);
    m_fader(&m, 59);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* At rest: the level while it is on, the bulb not lit and "Off" while it is not. */
    v = view(FR_VIEW_LABEL_DIM, "Couch lamp", "", 590);
    v.kind = FR_KIND_LIGHT;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Couch lamp", 0, 1);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 59, 0, 23);
    check_drifts(v, &m, 12);
    v.muted = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Couch lamp", 0, 1);
    m_shape(&m, fr_symbol_bulb_off, FR_SYMBOL, 3, 0, 23);
    m_text(&m, &fr_large, "Off", 28, 27);
    check_drifts(v, &m, 12);

    /* Its name is Home Assistant's, and keeps its brackets. */
    v = view(FR_VIEW_LABEL, "Lamp (left)", "", 590);
    v.kind = FR_KIND_LIGHT;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Lamp (left)", 0, 1);
    m_shape(&m, fr_symbol_bulb, FR_SYMBOL, 3, 92, 0);
    m_level(&m, &fr_huge, 0, &fr_large, 59, 0, 22);
    m_fader(&m, 59);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* The two bulbs are not the same picture, and the lit one is the brighter. */
    int lit_on = 0, lit_off = 0;
    for (unsigned i = 0; i < FR_SYMBOL * 3; i++) {
        for (int bit = 0; bit < 8; bit++) {
            lit_on += (fr_symbol_bulb[i] >> bit) & 1;
            lit_off += (fr_symbol_bulb_off[i] >> bit) & 1;
        }
    }
    CHECK(lit_on > lit_off + 30);

    if (verbose) {
        v = view(FR_VIEW_LABEL, "Couch lamp", "", 590);
        v.kind = FR_KIND_LIGHT;
        show("A light, on", &v);
        v.muted = true;
        show("A light, off", &v);
    }
}

/* A track of a music program: the value the program writes where the others
 * have their percentage, and a percentage nowhere. */
static void test_track(void)
{
    fr_display_view_t v = view(FR_VIEW_LABEL, "Drums", "-6.0 dB", 580);
    v.kind = FR_KIND_TRACK;
    model_t m = {0};
    m_text(&m, &fr_large, "Drums", 0, 1);
    m_text(&m, &fr_large, "-6.0 dB", 0, 32);
    m_fader(&m, 58);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);
    v.focus = true; /* under a hand nothing moves */
    CHECK(wrong_pixels(&v, &m) == 0);

    /* What is wrong with the fader goes between the two. */
    v.focus = false;
    v.alert = "Fader stuck";
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Drums", 0, 1);
    m_box(&m, 0, 23, 7, 35);
    m_text(&m, &fr_small, "!", 2, 24);
    m_text(&m, &fr_small, "Fader stuck", 12, 24);
    m_text(&m, &fr_large, "-6.0 dB", 0, 40);
    m_fader(&m, 58);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);
    v.alert = "";

    /* Muted: the band says so, with no figure at its end. */
    v.muted = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Drums", 0, 1);
    m_box(&m, 0, 30, 127, 53);
    m_shape(&m, fr_symbol_speaker_off, FR_SYMBOL, 3, 5, 31);
    m_text(&m, &fr_large, "Muted", 33, 34);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);

    /* At rest: the name and the value. */
    v = view(FR_VIEW_LABEL_DIM, "Drums", "-6.0 dB", 580);
    v.kind = FR_KIND_TRACK;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Drums", 0, 1);
    m_text(&m, &fr_large, "-6.0 dB", 0, 23);
    check_drifts(v, &m, 12);

    /* No value from the program: none made up. */
    v = view(FR_VIEW_LABEL, "Drums", "", 580);
    v.kind = FR_KIND_TRACK;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Drums", 0, 1);
    m_fader(&m, 58);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);
}

/* A controller: a percentage, no meter, no symbol, and "On" for its button. */
static void test_controller(void)
{
    fr_display_view_t v = view(FR_VIEW_LABEL, "Drive", "", 590);
    v.kind = FR_KIND_CONTROLLER;
    v.meter[0] = v.peak[0] = 80;
    model_t m = {0};
    m_text(&m, &fr_large, "Drive", 0, 1);
    m_level(&m, &fr_huge, 0, &fr_large, 59, 0, 22);
    m_fader(&m, 59);
    CHECK(wrong_pixels(&v, &m) == 0);

    v.muted = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Drive", 0, 1);
    m_box(&m, 0, 30, 127, 53);
    m_text(&m, &fr_large, "On", 5, 34);
    int x = 123 - 2 * fr_small.glyph['0' - 0x20].advance - 1 - fr_small.glyph['%' - 0x20].columns;
    m_level(&m, &fr_small, '0' - 0x20, &fr_small, 59, x, 38);
    CHECK(wrong_pixels(&v, &m) == 0);

    v.focus = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_small, "Drive", 0, 1);
    m_level(&m, &fr_huge, 0, &fr_large, 59, 0, 16);
    m_text(&m, &fr_small, "On", 92, 16);
    m_fader(&m, 59);
    CHECK(wrong_pixels(&v, &m) == 0);

    v = view(FR_VIEW_LABEL_DIM, "Drive", "", 590);
    v.kind = FR_KIND_CONTROLLER;
    v.muted = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Drive", 0, 1);
    m_text(&m, &fr_large, "On", 0, 27);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 59, text_width(&fr_large, "On") + 6, 27);
    check_drifts(v, &m, 12);
}

/* The names as LABEL lays them out. */
static void check_name(const char *name, const fr_face_t *face, const char *one, const char *two)
{
    char *s = heap(name);
    fr_display_view_t v = view(FR_VIEW_LABEL, s, "", 0);
    model_t m = {0};
    m_text(&m, face, one, 0, 1);
    m_text(&m, face, two, 0, 14);
    CHECK(text_width(face, one) <= 114 && text_width(face, two) <= 114);
    if (two[0] != 0) {
        m_level(&m, &fr_level, 0, &fr_large, 0, 0, 32);
    } else {
        m_level(&m, &fr_huge, 0, &fr_large, 0, 0, 22);
    }
    m_fader(&m, 0);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&v, &m) == 0);
    if (verbose && wrong_pixels(&v, &m) != 0) {
        show(name, &v);
    }
    free(s);
}

static void test_names(void)
{
    check_name("Google Chrome", &fr_large, "Google Chrome", "");
    check_name("Microsoft Edge", &fr_large, "Microsoft Edge", "");
    /* Too wide for the large face: small on one line if that will do. */
    check_name("Visual Studio Co", &fr_small, "Visual Studio Co", "");
    check_name("Visual Studio Code", &fr_small, "Visual Studio", "Code");
    /* Two lines, broken at the last space that fits. */
    check_name("Microsoft Edge WebView2", &fr_small, "Microsoft Edge", "WebView2");
    check_name("Windows Media Player Leg", &fr_small, "Windows Media", "Player Leg");
    check_name("MMMMMM MMMM MMMMMMM", &fr_small, "MMMMMM MMMM", "MMMMMMM");
    /* No space: cut where the line is full, nothing lost. */
    check_name("abcdefghijklmnopqrstuvwx", &fr_small, "abcdefghijklmno", "pqrstuvwx");
    /* The widest name there can be does not fit two lines: it says so. */
    check_name("WWWWWWWWWWWWWWWWWWWWWWWW", &fr_small, "WWWWWWWW", "WWWWWWW" DOTS);
    /* A space so early that the rest would be cut short: broken inside the
     * word instead, which keeps all of it. */
    check_name("MMM MMMMMMMMMMMMMMMM", &fr_small, "MMM MMMMMMMM", "MMMMMMMM");
    check_name("A BCDEFGHIJKLMNOPQRSTUVW", &fr_small, "A BCDEFGHIJKLM", "NOPQRSTUVW");
    check_name("WWWWWWWWW WWWWWWW WWWWWW", &fr_small, "WWWWWWWW", "W WWWWWW" DOTS);

    /* Every length of the widest and the narrowest character, in every
     * screen: nothing wraps, and nothing crosses into the level's rows. */
    static const char *const wide[] = {"W", "i", "W ", "\xC3\xBF"};
    for (unsigned k = 0; k < COUNT(wide); k++) {
        for (size_t length = 0; length <= 64; length += strlen(wide[k])) {
            char bytes[65] = "";
            for (size_t i = 0; i < length && i + strlen(wide[k]) <= 64; i += strlen(wide[k])) {
                strcat(bytes, wide[k]);
            }
            char *s = heap(bytes);
            fr_display_view_t v = view(FR_VIEW_LABEL, s, "", 0);
            pic_t p;
            model_t big = {0}, small = {0};
            render(&v, &p);
            m_level(&big, &fr_huge, 0, &fr_large, 0, 0, 22);
            m_level(&small, &fr_level, 0, &fr_large, 0, 0, 32);
            m_fader(&big, 0);
            m_fader(&small, 0);
            m_meter(&big, 0, 0, 0, 0, METER_TOP, true);
            m_meter(&small, 0, 0, 0, 0, METER_TOP, true);
            CHECK(rows_match(&p, &big, 21, 63) || rows_match(&p, &small, 28, 63));
            free(s);
        }
    }
}

static void test_second_line(void)
{
    /* One that fits stands still, at any step. */
    fr_display_view_t v = view(FR_VIEW_LABEL, "Microsoft Edge WebView2", "Blue Monday", 300);
    model_t frame = {0};
    m_text(&frame, &fr_small, "Microsoft Edge" DOTS, 0, 1); /* a long name with a line under it keeps to one line */
    m_level(&frame, &fr_large, '0' - 0x20, &fr_large, 30, 0, 40);
    m_fader(&frame, 30);
    m_meter(&frame, 0, 0, 0, 0, METER_TOP, true);
    for (int step = 0; step < 300; step += 7) {
        model_t m = frame;
        m_text(&m, &fr_small, "Blue Monday", 0, 24);
        v.step = (uint16_t)step;
        CHECK(wrong_pixels(&v, &m) == 0);
    }

    /* One that does not runs through its room: 2 s at its start, then two
     * columns a step, its start following its end, and so on. */
    static const char *const texts[] = {"Never Gonna Give You Up",
                                        "The quick brown fox jumps over the lazy dog, and then once more.",
                                        "################################################################"};
    for (unsigned i = 0; i < COUNT(texts); i++) {
        char *s = heap(texts[i]);
        model_t blank = {0};
        int length = m_text(&blank, &fr_small, s, 0, 24) + 24, round = 25 + (length + 1) / 2;
        CHECK(text_width(&fr_small, s) > 114);
        for (int step = 0; step < 2 * round + 3; step++) {
            int in_round = step % round, off = in_round < 25 ? 0 : 2 * (in_round - 25);
            model_t line = {0}, m = frame;
            m_text(&line, &fr_small, s, -off, 24);
            m_text(&line, &fr_small, s, length - off, 24);
            for (int y = 21; y < 40; y++) {
                for (int x = 0; x < 114; x++) {
                    m.lit[y][x] ^= line.lit[y][x];
                }
            }
            v.text = s;
            v.step = (uint16_t)step;
            CHECK(wrong_pixels(&v, &m) == 0);
        }
        v.text = "";
        free(s);
    }
}

static void test_rest(void)
{
    /* No meter, no symbol, no lit band: a name and a level, moving. */
    fr_display_view_t v = view(FR_VIEW_LABEL_DIM, "Spotify", "not shown", 575);
    v.focus = true;
    v.meter[0] = 80;
    model_t m = {0};
    m_text(&m, &fr_large, "Spotify", 0, 1);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 58, 0, 23);
    check_drifts(v, &m, 12);

    v.name = "Microsoft Edge WebView2";
    v.muted = true;
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_small, "Microsoft Edge", 0, 1);
    m_text(&m, &fr_small, "WebView2", 0, 14);
    m_shape(&m, fr_symbol_speaker_off, FR_SYMBOL, 3, 0, 31);
    m_text(&m, &fr_large, "Muted", 28, 35);
    check_drifts(v, &m, 12);

    /* The tallest: an alert as well. */
    v.alert = "No motor power";
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_small, "Microsoft Edge W" DOTS, 0, 1);
    m_shape(&m, fr_symbol_speaker_off, FR_SYMBOL, 3, 0, 18);
    m_text(&m, &fr_large, "Muted", 28, 22);
    m_box(&m, 0, 42, 7, 54);
    m_text(&m, &fr_small, "!", 2, 43);
    m_text(&m, &fr_small, "No motor power", 12, 43);
    check_drifts(v, &m, 8);

    /* Large name, muted, alert: 60 rows of the 64. */
    v.name = "Spotify";
    memset(&m, 0, sizeof m);
    m_text(&m, &fr_large, "Spotify", 0, 1);
    m_shape(&m, fr_symbol_speaker_off, FR_SYMBOL, 3, 0, 23);
    m_text(&m, &fr_large, "Muted", 28, 27);
    m_box(&m, 0, 47, 7, 59);
    m_text(&m, &fr_small, "!", 2, 48);
    m_text(&m, &fr_small, "No motor power", 12, 48);
    check_drifts(v, &m, 4);
}

/* The meter that has the display to itself: two bars of 14 rows in one half,
 * the words in the other, wherever drift has them. */
static void test_meter_view(void)
{
    static const char *const names[] = {"Spotify", "Microsoft Edge WebView2", ""};
    for (unsigned n = 0; n < COUNT(names); n++) {
        for (int flags = 0; flags < 8; flags++) {
            fr_display_view_t v = view(FR_VIEW_METER, names[n], flags & 4 ? "Never Gonna Give You Up" : "", 575);
            v.focus = true;
            v.muted = (flags & 1) != 0;
            v.alert = flags & 2 ? "No motor power" : "";
            v.meter[0] = 60;
            v.peak[0] = 90;
            v.meter[1] = 100;
            fr_display_view_t quiet = v;
            memset(quiet.meter, 0, sizeof quiet.meter);
            memset(quiet.peak, 0, sizeof quiet.peak);
            for (int d = 0; d < FR_DISPLAY_DRIFTS; d++) {
                int half = d % 2 ? 0 : 32, top = half + 1 + d / 2 % 2, phase = d / 4;
                pic_t p, q;
                model_t bars = {0};
                for (int y = 0; y < 14; y++) {
                    for (int x = 0; x < WIDTH; x++) {
                        bool gap = (x + phase) % 4 == 3;
                        bars.lit[top + y][x] = (x < 76 && !gap) || x == 113 || x == 114;
                        bars.lit[top + 16 + y][x] = !gap;
                    }
                }
                v.drift = quiet.drift = (uint8_t)d;
                render(&v, &p);
                render(&quiet, &q);
                CHECK(rows_match(&p, &bars, half, half + 31));
                CHECK(lit_in_rows(&q, half, half + 31) == 0); /* the words stay in their half */
                CHECK(lit_in_rows(&q, 0, 63) == lit_in_rows(&p, 32 - half, 63 - half));
                CHECK((lit_in_rows(&q, 0, 63) > 0) == (names[n][0] != 0 || flags != 0));
            }
        }
    }

    /* The name, the mute and the alert, as they are drawn. */
    fr_display_view_t v = view(FR_VIEW_METER, "Spotify", "", 0);
    model_t m = {0};
    m_text(&m, &fr_small, "Spotify", 0, 1);
    check_drifts(v, &m, 12);
    v.alert = "Fader stuck";
    m_box(&m, 0, 14, 7, 26);
    m_text(&m, &fr_small, "!", 2, 15);
    m_text(&m, &fr_small, "Fader stuck", 12, 15);
    check_drifts(v, &m, 8);
    v.muted = true;
    v.kind = FR_KIND_MICROPHONE;
    v.alert = "No motor power";
    memset(&m, 0, sizeof m);
    m_shape(&m, fr_symbol_microphone_off, FR_SYMBOL, 3, 0, 4);
    m_text(&m, &fr_small, "Spotify", 24, 1);
    m_text(&m, &fr_small, "No motor power", 24, 15);
    check_drifts(v, &m, 2);
}

/* A picture coming in: the left of it as it will be, a bar, and dark. */
static void test_wipe(void)
{
    fr_display_view_t views[3] = {view(FR_VIEW_LABEL, "Spotify", "", 580), notice(FR_NOTICE_EMPTY, 0),
                                  notice(FR_NOTICE_NO_APP, 0)};
    for (unsigned i = 0; i < COUNT(views); i++) {
        pic_t whole;
        render(&views[i], &whole);
        for (int wipe = 1; wipe < FR_DISPLAY_WIPES; wipe++) {
            fr_display_view_t v = views[i];
            pic_t p;
            v.wipe = (uint8_t)wipe;
            render(&v, &p);
            int wrong = 0;
            for (int y = 0; y < HEIGHT; y++) {
                for (int x = 0; x < WIDTH; x++) {
                    int edge = wipe * 16;
                    wrong += lit(&p, x, y) != (x < edge ? lit(&whole, x, y) : x < edge + 3);
                }
            }
            CHECK(wrong == 0);
        }
    }
}

static void test_bars(void)
{
    for (int value = 0; value <= 255; value++) {
        int percent = value > 100 ? 100 : value;
        CHECK(fr_display_bar_length((uint8_t)value) == percent * WIDTH / 100);
    }
    CHECK(fr_display_bar_length(1) == 1);
    /* Each bar and each mark, at every value, alone and together. */
    for (int value = 0; value <= 101; value++) {
        int length = fr_display_bar_length((uint8_t)value);
        for (int which = 0; which < 5; which++) {
            fr_display_view_t v = view(FR_VIEW_LABEL, "", "", 0);
            v.meter[0] = which == 0 || which == 4 ? (uint8_t)value : 0;
            v.meter[1] = which == 1 || which == 4 ? (uint8_t)(100 - value % 101) : 0;
            v.peak[0] = which == 2 || which == 4 ? (uint8_t)value : 0;
            v.peak[1] = which == 3 || which == 4 ? (uint8_t)value : 0;
            model_t m = {0};
            m_level(&m, &fr_huge, 0, &fr_large, 0, 0, 22);
            m_fader(&m, 0);
            m_meter(&m, v.meter[0] ? length : 0, v.peak[0] ? length : 0, fr_display_bar_length(v.meter[1]),
                    v.peak[1] ? length : 0, METER_TOP, true);
            CHECK(wrong_pixels(&v, &m) == 0);
        }
    }
}

static void test_level_text(void)
{
    static const struct {
        uint16_t level;
        int percent;
    } cases[] = {
        {0, 0},     {4, 0},     {5, 1},     {14, 1},    {15, 2},     {94, 9},     {95, 10},     {100, 10},
        {574, 57},  {575, 58},  {994, 99},  {995, 100}, {999, 100},  {1000, 100}, {1001, 100},  {65535, 100},
    };
    for (unsigned i = 0; i < COUNT(cases); i++) {
        CHECK(fr_display_percent(cases[i].level) == cases[i].percent);
    }
    /* Every level: to the nearest percent, a half going up, and the pictures
     * say the same number. */
    for (int level = 0; level <= 1000; level++) {
        int percent = (level + 5) / 10;
        CHECK(fr_display_percent((uint16_t)level) == percent);
        fr_display_view_t v = view(FR_VIEW_LABEL, "", "", (uint16_t)level);
        model_t m = {0}, f = {0};
        m_level(&m, &fr_huge, 0, &fr_large, percent, 0, 22);
        m_fader(&m, percent);
        m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
        CHECK(wrong_pixels(&v, &m) == 0);
        v.focus = v.muted = true;
        m_level(&f, &fr_huge, 0, &fr_large, percent, 0, 16);
        m_shape(&f, fr_symbol_speaker_off, FR_SYMBOL, 3, 92, 16);
        m_fader(&f, percent);
        m_meter(&f, 0, 0, 0, 0, METER_TOP, true);
        CHECK(wrong_pixels(&v, &f) == 0);
    }
}

static void test_notices(void)
{
    /* The start-up picture is the art, byte for byte. */
    CHECK(sizeof fr_art_splash == 1024);
    fr_display_view_t v = notice(FR_NOTICE_SPLASH, 5);
    pic_t p;
    render(&v, &p);
    CHECK(memcmp(p.page, fr_art_splash, sizeof fr_art_splash) == 0);

    model_t m;
    /* Calibrating: the cap is where the wiper is, end to end. */
    for (int percent = 0; percent <= 100; percent++) {
        v = view(FR_VIEW_LABEL, "not shown", "not shown", (uint16_t)(percent * 10));
        v.notice = FR_NOTICE_CALIBRATING;
        int cap = percent * 1168 / 1024; /* 114 columns of travel */
        memset(&m, 0, sizeof m);
        m_text(&m, &fr_large, "Calibrating", 0, 1);
        m_text(&m, &fr_small, "Hands off the fader", 0, 23);
        for (int n = 0; n <= 10; n++) {
            m_box(&m, 7 + n * 23 / 2, n % 5 == 0 ? 42 : 44, 7 + n * 23 / 2, 45);
        }
        m_box(&m, 4, 52, 123, 52);
        m_box(&m, 4, 60, 123, 60);
        m_box(&m, 3, 53, 3, 59);
        m_box(&m, 124, 53, 124, 59);
        m_box(&m, 5, 54, cap + 6, 58);
        for (int x = cap - 1; x <= cap + 14; x++) {
            for (int y = 48; y < 64; y++) {
                int k = x - cap;
                bool ridge = (k == 2 || k == 4 || k == 9 || k == 11) && y >= 50 && y < 62;
                if (x >= 0 && x < WIDTH) {
                    m.lit[y][x] = k >= 0 && k < 14 && k != 6 && k != 7 && !ridge;
                }
            }
        }
        CHECK(wrong_pixels(&v, &m) == 0);
    }
}

/* The moving scene. */
static void test_no_app(void)
{
    static int count[HEIGHT][WIDTH];
    int worst = 0, where_x = 0, where_y = 0;

    /* It has no words: what is wrong with a fader changes nothing in it. */
    for (int step = 0; step < 512; step += 7) {
        fr_display_view_t v = notice(FR_NOTICE_NO_APP, 0);
        pic_t p, q;
        v.step = (uint16_t)step;
        render(&v, &p);
        v.alert = "Not calibrated";
        render(&v, &q);
        CHECK(pages_that_differ(&p, &q) == 0);
    }

    /* Cars go over every display both ways: ten lit columns on row 5, the
     * rightmost display first, and on row 21, the leftmost first. Rain is one
     * column wide and far roofs are dots. */
    for (int right = 0; right < 2; right++) {
        int nose[5];
        for (int place = 0; place < 5; place++) {
            nose[place] = -1;
            /* From where the first car of the lane sets out. */
            int from = right ? (1024 - 200) / 2 : 0;
            for (int step = from; step < from + 512 && nose[place] < 0; step++) {
                fr_display_view_t v = notice(FR_NOTICE_NO_APP, 0);
                v.step = (uint16_t)step;
                v.place = (uint8_t)place;
                pic_t p;
                render(&v, &p);
                int run = 0;
                for (int x = 0; x < WIDTH; x++) {
                    run = lit(&p, x, right ? 21 : 5) ? run + 1 : 0;
                    if (run >= 10) {
                        nose[place] = step;
                    }
                }
            }
            CHECK(nose[place] >= 0);
        }
    }

    /* Over 11 minutes no pixel is lit for more than half of the time. */
    memset(count, 0, sizeof count);
    for (int step = 0; step < 8192; step++) {
        fr_display_view_t v = notice(FR_NOTICE_NO_APP, 0);
        v.step = (uint16_t)step;
        pic_t p;
        render(&v, &p);
        for (int y = 0; y < HEIGHT; y++) {
            for (int x = 0; x < WIDTH; x++) {
                count[y][x] += lit(&p, x, y);
                if (count[y][x] > worst) {
                    worst = count[y][x];
                    where_x = x;
                    where_y = y;
                }
            }
        }
        /* The scene comes round after 8192 steps, so it does not jump where
         * the step count starts over. */
        if (step < 600) {
            pic_t q;
            v.step = (uint16_t)(step + 57344);
            render(&v, &q);
            CHECK(pages_that_differ(&p, &q) == 0);
        }
    }
    if (verbose) {
        printf("wear, no app: the most used pixel, column %d row %d, is lit %d %% of the time\n", where_x, where_y,
               worst * 100 / 8192);
    }
    CHECK(worst <= 8192 * 1 / 2);
}

/* The scene of an empty channel. */
static void test_empty(void)
{
    static int count[HEIGHT][WIDTH];
    int worst = 0, seen[5] = {0}, pages_sent = 0, far_cars = 0;

    memset(count, 0, sizeof count);
    for (int step = 0; step < 8192; step++) {
        fr_display_view_t v = notice(FR_NOTICE_EMPTY, 0), next;
        v.step = (uint16_t)step;
        next = v;
        next.step++;
        pic_t p, q;
        render(&v, &p);
        render(&next, &q);
        for (int y = 0; y < HEIGHT; y++) {
            for (int x = 0; x < WIDTH; x++) {
                count[y][x] += lit(&p, x, y);
                worst = count[y][x] > worst ? count[y][x] : worst;
            }
        }
        /* Every step sends what changed, and in most of them that is not all
         * of it. */
        uint8_t real = pages_that_differ(&p, &q), said = fr_display_changed_pages(&v, &next);
        CHECK((real & ~said) == 0);

        for (int page = 0; page < 8; page++) {
            pages_sent += said >> page & 1;
        }

        /* The skyline is there at every step, no word stands over it, and the
         * top of the sky is dark. */
        int roofs = 0, sky = 0, high = 0;
        for (int x = 0; x < WIDTH; x++) {
            for (int y = 0; y < 8; y++) {
                sky += lit(&p, x, y);
            }
            for (int y = 8; y < 12; y++) {
                high += lit(&p, x, y); /* above every roof: only the far car, 21 pixels */
            }
            bool house = false;
            for (int y = 34; y < HEIGHT; y++) {
                house = house || lit(&p, x, y);
            }
            roofs += house;
        }
        CHECK(sky == 0 && high <= 21 && roofs > WIDTH / 2);
        far_cars += high != 0;
    }
    /* Most of the time little is sent: under two pages of eight a step. */
    CHECK(pages_sent < 8192 * 2);
    CHECK(far_cars > 0);
    if (verbose) {
        printf("wear, empty: the most used pixel is lit %d %% of the time\n", worst * 100 / 8192);
    }
    CHECK(worst <= 8192 * 3 / 4);

    /* The low car is on each display in turn, the leftmost first, whole. */
    for (int place = 0; place < 5; place++) {
        for (int step = 0; step < 512 && seen[place] == 0; step++) {
            fr_display_view_t v = notice(FR_NOTICE_EMPTY, 0);
            v.step = (uint16_t)step;
            v.place = (uint8_t)place;
            pic_t p;
            render(&v, &p);
            int run = 0;
            for (int x = 0; x < WIDTH; x++) {
                run = lit(&p, x, 53) ? run + 1 : 0;
                seen[place] = run >= 10 && seen[place] == 0 ? step + 1 : seen[place];
            }
        }
        CHECK(seen[place] != 0 && (place == 0 || seen[place] > seen[place - 1]));
    }
}

/* How long each pixel is lit while a dim picture stands for hours, over the
 * 16 places it drifts through. Before the pictures drifted, every pixel of a
 * label at rest was lit all the time, and so was the root of a meter bar. */
static void test_wear(void)
{
    fr_display_view_t views[3];
    views[0] = view(FR_VIEW_LABEL_DIM, "Spotify", "", 580);
    views[1] = view(FR_VIEW_LABEL_DIM, "Microsoft Edge WebView2", "", 580);
    views[1].muted = true;
    views[2] = view(FR_VIEW_METER, "Spotify", "", 580);
    memset(views[2].meter, 60, sizeof views[2].meter);
    static const int most[] = {12, 13, 11}; /* sixteenths */
    for (unsigned i = 0; i < COUNT(views); i++) {
        static int count[HEIGHT][WIDTH];
        int worst = 0;
        memset(count, 0, sizeof count);
        for (int d = 0; d < FR_DISPLAY_DRIFTS; d++) {
            pic_t p;
            views[i].drift = (uint8_t)d;
            render(&views[i], &p);
            for (int y = 0; y < HEIGHT; y++) {
                for (int x = 0; x < WIDTH; x++) {
                    count[y][x] += lit(&p, x, y);
                    worst = count[y][x] > worst ? count[y][x] : worst;
                }
            }
        }
        if (verbose) {
            printf("wear, picture %u: the most used pixel is lit %d sixteenths of the time\n", i, worst);
        }
        CHECK(worst <= most[i]);
    }
}

static void test_utf8(void)
{
    /* The plain pictures these are compared with are not empty and not all
     * alike. */
    CHECK(!draws_as("?", ""));
    CHECK(!draws_as("?", "A"));
    CHECK(!draws_as("?A", "?"));
    CHECK(!draws_as("??", "?"));

    /* U+00DF to U+00FF are drawn as they are: no two alike, none of them as
     * a question mark or as a letter without its accent. */
    CHECK(!draws_as("Caf\xC3\xA9", "Cafe"));
    CHECK(!draws_as("\xC3\xBC", "u"));
    fr_display_view_t acute = view(FR_VIEW_LABEL, "", "\xC3\xA9", 0);
    pic_t drawn;
    render(&acute, &drawn);
    model_t m = {0};
    const fr_glyph_t *g = &fr_small.glyph[FR_GLYPH_LATIN + 0xE9 - 0xDF];
    m_shape(&m, fr_small.columns + g->at, g->columns, fr_small.depth, 0, 24 - fr_small.above);
    m_level(&m, &fr_large, '0' - 0x20, &fr_large, 0, 0, 40);
    m_fader(&m, 0);
    m_meter(&m, 0, 0, 0, 0, METER_TOP, true);
    CHECK(wrong_pixels(&acute, &m) == 0);
    for (int code = 0xDF; code <= 0xFF; code++) {
        char bytes[3] = {(char)0xC3, (char)(0x80 | (code & 0x3F)), 0};
        CHECK(!draws_as(bytes, "?"));
        for (int other = 0xDF; other < code; other++) {
            char against[3] = {(char)0xC3, (char)(0x80 | (other & 0x3F)), 0};
            CHECK(!draws_as(bytes, against));
        }
    }
    /* The capitals before them as their base letter. */
    CHECK(draws_as("\xC3\x9C" "ber", "Uber"));
    CHECK(draws_as("\xC3\x85\xC3\x98\xC3\x86", "AOA"));
    static const char folded[] = "AAAAAAACEEEEIIIIDNOOOOOxOUUUUYT";
    CHECK(sizeof folded == 0xDF - 0xC0 + 1);
    for (int code = 0xC0; code < 0xDF; code++) {
        char bytes[4] = {'<', (char)0xC3, (char)(0x80 | (code & 0x3F)), 0};
        char plain[3] = {'<', folded[code - 0xC0], 0};
        CHECK(draws_as(bytes, plain));
    }
    /* What song titles are full of. */
    CHECK(draws_as("Don\xE2\x80\x99t", "Don't"));
    CHECK(draws_as("\xE2\x80\x9CHi\xE2\x80\x9D", "\"Hi\""));
    CHECK(draws_as("a \xE2\x80\x93 b \xE2\x80\x94", "a - b -"));
    CHECK(!draws_as("a\xE2\x80\xA6", "a?") && !draws_as("a\xE2\x80\xA6", "a..."));
    CHECK(draws_as("a\xC2\xA0" "b", "a b"));       /* U+00A0 no-break space */
    CHECK(draws_as("\xE2\x80\xA2", "?"));          /* U+2022 bullet: same block, not one of them */

    /* Anything else that is well formed: one question mark. */
    CHECK(draws_as("\xC2\xA9", "?"));              /* U+00A9 copyright */
    CHECK(draws_as("\xC4\x8D", "?"));              /* U+010D c with caron */
    CHECK(draws_as("5\xE2\x82\xAC", "5?"));        /* U+20AC euro */
    CHECK(draws_as("\xE6\x97\xA5\xE6\x9C\xAC", "??")); /* two CJK characters */
    CHECK(draws_as("\xF0\x9F\x98\x80!", "?!"));    /* U+1F600 */
    CHECK(draws_as("\t", "?"));
    CHECK(draws_as("a\x01" "b\x7F" "c", "a?b?c"));

    /* Bytes that are not UTF-8: one question mark for each broken run, and
     * the character after it is kept. */
    CHECK(draws_as("\xC3", "?"));                  /* cut after the lead byte */
    CHECK(draws_as("A\xC3", "A?"));
    CHECK(draws_as("\xC3" "A", "?A"));
    CHECK(draws_as("\xC3\xC3\xA9", "?\xC3\xA9"));
    CHECK(draws_as("\xE2\x82", "?"));              /* cut one byte short */
    CHECK(draws_as("\xE2\x82" "A", "?A"));
    CHECK(draws_as("\xE2" "A", "?A"));
    CHECK(draws_as("\xF0\x9F\x98", "?"));
    CHECK(draws_as("\xF0\x9F\x98" "A", "?A"));
    CHECK(draws_as("\xF0", "?"));
    CHECK(draws_as("\x80", "?"));                  /* bytes that only ever follow */
    CHECK(draws_as("\x80\x80\x80" "A", "?A"));
    CHECK(draws_as("A\xBF" "B", "A?B"));
    CHECK(draws_as("\xFF", "?"));                  /* bytes UTF-8 never uses */
    CHECK(draws_as("\xFE\xFF" "A", "??A"));
    CHECK(draws_as("\xF8\x88\x80\x80\x80" "A", "?A"));
    CHECK(draws_as("\xC0\x80", "?"));              /* a zero written the long way */
    CHECK(draws_as("\xC1\x81", "?"));              /* an 'A' written the long way is not an A */
    CHECK(draws_as("\xE0\x80\xC1", "??"));

    /* Every single byte, alone in a block of two: one character drawn. */
    for (int byte = 1; byte <= 0xFF; byte++) {
        char s[2] = {(char)byte, 0};
        char plain[2] = {(char)(byte >= 0x20 && byte <= 0x7E ? byte : '?'), 0};
        CHECK(draws_as(s, plain));
    }

    /* Random bytes, in blocks of their exact size, as a name, as a second
     * line and as an alert, on every screen: nothing is read past the end
     * (the sanitizer build stops if it is) and words do not reach the meter. */
    uint32_t seed = 12345;
    for (int round = 0; round < 3000; round++) {
        char bytes[65];
        seed = seed * 1664525u + 1013904223u;
        unsigned length = (seed >> 8) % 65;
        for (unsigned i = 0; i < length; i++) {
            seed = seed * 1664525u + 1013904223u;
            unsigned byte = (seed >> 16) & 0xFF;
            /* Mostly the bytes that make and break characters. */
            bytes[i] = (char)(byte == 0 ? 0xC3 : (seed >> 30) != 0 ? (byte | 0x80) : byte);
        }
        bytes[length] = 0;
        char *s = heap(bytes);
        fr_display_view_t v = view(round % 3 == 0 ? FR_VIEW_LABEL : round % 3 == 1 ? FR_VIEW_LABEL_DIM : FR_VIEW_METER,
                                   s, s, 500);
        v.focus = (round & 4) != 0;
        v.muted = (round & 8) != 0;
        v.kind = (fr_kind_t)(round % 7 % (FR_KIND_MAX + 1));
        v.alert = (round & 64) ? s : "";
        v.drift = (uint8_t)(round >> 7);
        pic_t p;
        render(&v, &p);
        if (v.view == FR_VIEW_LABEL) {
            /* The empty meter's two ends; a light and a controller have no meter there at all. */
            CHECK(lit_in_rows(&p, METER_TOP - 1, HEIGHT - 1) == (v.kind == FR_KIND_LIGHT || v.kind == FR_KIND_CONTROLLER ? 0 : 14));
        }
        fr_display_view_t empty = view(v.view, "", "", 500);
        CHECK(fr_display_changed_pages(&v, &empty) == fr_display_changed_pages(&empty, &v));
        free(s);
    }
}

static void test_changed_pages_cases(void)
{
    enum { LABEL_NAME = 0x0F, LABEL_LEVEL = 0x7C, METER = 0x80, ALL = 0xFF };
    fr_display_view_t a = view(FR_VIEW_LABEL, "Chrome", "", 574), b;
    a.meter[0] = 40;
    a.peak[0] = 60;
    a.meter[1] = 30;
    a.peak[1] = 50;
    b = a;
    CHECK(fr_display_changed_pages(&a, &b) == 0);

    /* What moves thirty times a second is one page on every screen that has
     * a meter. */
    for (int screen = 0; screen < 3; screen++) {
        fr_display_view_t c = a;
        c.muted = screen == 1;
        c.focus = screen == 2;
        for (int which = 0; which < 4; which++) {
            b = c;
            if (which < 2) {
                b.meter[which] = 99;
            } else {
                b.peak[which - 2] = 99;
            }
            CHECK(fr_display_changed_pages(&c, &b) == METER);
        }
    }

    /* The tall meter: two pages a bar. */
    a.view = FR_VIEW_METER;
    b = a;
    b.meter[0] = 99;
    CHECK(fr_display_changed_pages(&a, &b) == 0x30);
    b = a;
    b.peak[1] = 99;
    CHECK(fr_display_changed_pages(&a, &b) == 0xC0);
    a.view = FR_VIEW_LABEL;

    /* The level, when the number drawn changes. */
    b = a;
    b.level = 570;
    CHECK(fr_display_changed_pages(&a, &b) == 0);
    b.level = 575;
    CHECK(fr_display_changed_pages(&a, &b) == LABEL_LEVEL);
    a.focus = b.focus = true;
    CHECK(fr_display_changed_pages(&a, &b) == LABEL_LEVEL); /* under a hand the same */
    a.focus = b.focus = false;
    a.text = b.text = "a second line";
    CHECK(fr_display_changed_pages(&a, &b) == (0x60 | 0x0C)); /* the figures, and the cap from row 20 up to 19 */
    b = a;
    b.text = "a second lime";
    CHECK(fr_display_changed_pages(&a, &b) == 0x1F);
    a.text = b.text = "";
    b.name = "Chromf";
    CHECK(fr_display_changed_pages(&a, &b) == LABEL_NAME);
    /* The same text at another address is the same text. */
    char *copy = heap(a.name);
    b = a;
    b.name = copy;
    CHECK(fr_display_changed_pages(&a, &b) == 0);
    free(copy);
    /* Where a picture will drift to does not matter until it is dim. */
    b = a;
    b.drift = 7;
    CHECK(fr_display_changed_pages(&a, &b) == 0);

    /* From one screen to another: all of it. */
    b = a;
    b.muted = true;
    CHECK(fr_display_changed_pages(&a, &b) == ALL);
    a.name = "Microsoft Edge WebView2";
    b = a;
    b.focus = true;
    CHECK(fr_display_changed_pages(&a, &b) == ALL);
    a.name = "Chrome";
    b = a;
    b.wipe = 3;
    CHECK(fr_display_changed_pages(&a, &b) == ALL);
    b = a;
    b.view = FR_VIEW_LABEL_DIM;
    CHECK(fr_display_changed_pages(&a, &b) == ALL);
    b.view = FR_VIEW_METER;
    CHECK(fr_display_changed_pages(&a, &b) == ALL);
    b.view = FR_VIEW_BLANK;
    CHECK(fr_display_changed_pages(&a, &b) == ALL);

    /* Behind a notice, a rest or a dark display, what is not drawn sends
     * nothing. */
    fr_display_view_t quiet[4] = {a, a, a, a};
    quiet[0].view = FR_VIEW_BLANK;
    quiet[1].notice = FR_NOTICE_SPLASH;
    quiet[2].notice = FR_NOTICE_EMPTY;
    quiet[3].view = FR_VIEW_LABEL_DIM;
    for (int i = 0; i < 4; i++) {
        b = quiet[i];
        b.meter[0] = 3;
        b.peak[1] = 99;
        b.text = "Other";
        b.focus = true;
        if (i < 3) {
            b.name = "Other";
            b.level = 0;
            b.muted = true;
        }
        CHECK(fr_display_changed_pages(&quiet[i], &b) == 0);
        b.drift = 1;
        CHECK(fr_display_changed_pages(&quiet[i], &b) == (i < 3 ? 0 : ALL));
    }
    a = b = notice(FR_NOTICE_CALIBRATING, 0);
    b.level = 500;
    CHECK(fr_display_changed_pages(&a, &b) == 0xC0);
}

static uint32_t sweep_seed = 2026;

static unsigned pick(unsigned count)
{
    sweep_seed = sweep_seed * 1664525u + 1013904223u;
    return (sweep_seed >> 16) % count;
}

static fr_display_view_t random_view(void)
{
    static const fr_view_t kinds[] = {FR_VIEW_BLANK, FR_VIEW_LABEL, FR_VIEW_LABEL, FR_VIEW_LABEL, FR_VIEW_LABEL_DIM,
                                      FR_VIEW_METER};
    static const char *const names[] = {"", "Chrome", "Chromf", "Caf\xC3\xA9", "Cafe", "Spotify Premium",
                                        "Spotify  Premium", "Microsoft Edge WebView2", "Microsoft Edge WebView3",
                                        "ABCDEFGHIJKLMNOPQRSTUVWX", "Speakers (Realtek(R) Aud", "Speakers (USB)",
                                        "Speakers", "Microphone (Yeti X)", "\xC3"};
    static const char *const texts[] = {"", "", "a", "b", "Never Gonna Give You Up - Rick Astley",
                                        "Never Gonna Give You Up - Someone Else", "USB", "\xE2\x82", "-6.0 dB", "-6.1 dB"};
    static const char *const alerts[] = {"", "", "", "Fader stuck", "No motor power"};
    static const uint16_t levels[] = {0, 4, 5, 14, 570, 574, 575, 994, 995, 1000};
    static const uint8_t bars[] = {0, 0, 1, 2, 3, 49, 50, 51, 99, 100};
    fr_display_view_t v = view(kinds[pick(COUNT(kinds))], names[pick(COUNT(names))], texts[pick(COUNT(texts))],
                               levels[pick(COUNT(levels))]);
    v.alert = alerts[pick(COUNT(alerts))];
    v.muted = pick(3) == 0;
    v.focus = pick(3) == 0;
    v.notice = pick(4) == 0 ? (fr_notice_t)pick(5) : FR_NOTICE_NONE;
    v.kind = (fr_kind_t)pick(FR_KIND_MAX + 1);
    v.drift = (uint8_t)pick(20);
    v.step = (uint16_t)(pick(4) == 0 ? 65533u + pick(3) : pick(1100));
    v.place = (uint8_t)pick(5);
    v.wipe = (uint8_t)(pick(4) == 0 ? pick(9) : 0);
    for (int side = 0; side < 2; side++) {
        v.meter[side] = bars[pick(COUNT(bars))];
        v.peak[side] = bars[pick(COUNT(bars))];
    }
    return v;
}

/* One or two fields of a view changed: the pairs the firmware meets from one
 * frame to the next. */
static fr_display_view_t nudge(fr_display_view_t v)
{
    fr_display_view_t other = random_view();
    for (int n = 1 + (int)pick(2); n > 0; n--) {
        switch (pick(15)) {
        case 0: v.view = other.view; break;
        case 1: v.name = other.name; break;
        case 2: v.text = other.text; break;
        case 3: v.level = other.level; break;
        case 4: v.muted = !v.muted; break;
        case 5: v.focus = !v.focus; break;
        case 6: v.meter[pick(2)] = other.meter[0]; break;
        case 7: v.alert = other.alert; break;
        case 8: v.kind = other.kind; break;
        case 9: v.drift = other.drift; break;
        case 10: v.notice = other.notice; break;
        case 11: v.step = other.step; break;
        case 13: v.wipe = other.wipe; break;
        case 12: v.place = other.place; break;
        default: v.peak[pick(2)] = other.peak[0]; break;
        }
    }
    return v;
}

static int sweep_pairs, nudge_pairs, nudge_said, nudge_real;

static void check_pair(const fr_display_view_t *a, const pic_t *pa, const fr_display_view_t *b, const pic_t *pb)
{
    uint8_t real = pages_that_differ(pa, pb);
    uint8_t said = fr_display_changed_pages(a, b);
    CHECK((real & ~said) == 0); /* never misses a page that differs */
    CHECK(said == fr_display_changed_pages(b, a));
    sweep_pairs++;
}

static int bits(uint8_t mask)
{
    int n = 0;
    for (; mask != 0; mask >>= 1) {
        n += mask & 1;
    }
    return n;
}

static void test_changed_pages_never_misses(void)
{
    enum { VIEWS = 240, NUDGES = 40000 };
    static fr_display_view_t views[VIEWS];
    static pic_t pics[VIEWS];

    for (int i = 0; i < VIEWS; i++) {
        views[i] = random_view();
        render(&views[i], &pics[i]);
    }
    for (int i = 0; i < VIEWS; i++) {
        for (int j = 0; j < VIEWS; j++) {
            check_pair(&views[i], &pics[i], &views[j], &pics[j]);
        }
    }
    for (int i = 0; i < NUDGES; i++) {
        fr_display_view_t a = random_view(), b = nudge(a);
        pic_t pa, pb;
        render(&a, &pa);
        render(&b, &pb);
        check_pair(&a, &pa, &b, &pb);
        nudge_pairs++;
        nudge_said += bits(fr_display_changed_pages(&a, &b));
        nudge_real += bits(pages_that_differ(&pa, &pb));
    }
    /* It is allowed to name a page that did not change (a name that is
     * shorter now and leaves the second line's page as it was), and it
     * should not make a habit of it. -v prints the count. */
    CHECK(nudge_real * 2 >= nudge_said);
}

static bool has_byte(const uint8_t *list, size_t length, uint8_t byte)
{
    for (size_t i = 0; i < length; i++) {
        if (list[i] == byte) {
            return true;
        }
    }
    return false;
}

static bool has_pair(const uint8_t *list, size_t length, uint8_t first, uint8_t second)
{
    for (size_t i = 0; i + 1 < length; i++) {
        if (list[i] == first && list[i + 1] == second) {
            return true;
        }
    }
    return false;
}

static void test_init_commands(void)
{
    uint8_t sh[64], ssd[64];
    size_t sh_length = fr_display_init_commands(FR_OLED_SH1106, sh, sizeof sh);
    size_t ssd_length = fr_display_init_commands(FR_OLED_SSD1306, ssd, sizeof ssd);
    const struct {
        const uint8_t *list;
        size_t length;
    } both[] = {{sh, sh_length}, {ssd, ssd_length}};

    for (unsigned i = 0; i < 2; i++) {
        const uint8_t *list = both[i].list;
        size_t length = both[i].length;
        CHECK(length > 0 && length <= 32); /* fr_display.h says 32 bytes are enough */
        if (length == 0) {
            continue;
        }
        CHECK(list[0] == 0xAE);          /* off while it is set up */
        CHECK(list[length - 1] == 0xAF); /* on at the end */
        CHECK(!has_byte(list, length - 1, 0xAF)); /* and not before */
        CHECK(has_pair(list, length, 0xD5, 0x80));
        CHECK(has_pair(list, length, 0xA8, 0x3F));
        CHECK(has_pair(list, length, 0xD3, 0x00));
        CHECK(has_pair(list, length, 0xDA, 0x12));
        CHECK(has_pair(list, length, 0x81, FR_DISPLAY_CONTRAST_FULL));
        CHECK(has_byte(list, length, 0x40));
        CHECK(has_byte(list, length, 0xA0)); /* the picture for a module with its pins towards the faders: */
        CHECK(has_byte(list, length, 0xC0)); /* both, or it is mirrored */
        CHECK(!has_byte(list, length, 0xA1)); /* the other way up */
        CHECK(!has_byte(list, length, 0xC8));
        CHECK(has_byte(list, length, 0xD9));
        CHECK(has_byte(list, length, 0xDB));
        CHECK(has_byte(list, length, 0xA4));
        CHECK(has_byte(list, length, 0xA6));
        CHECK(!has_byte(list, length, 0xA5)); /* every pixel lit */
        CHECK(!has_byte(list, length, 0xA7)); /* inverted */
    }

    /* Each controller gets its own way of making the panel voltage, and only
     * the SSD1306 is told an addressing mode. */
    CHECK(has_pair(ssd, ssd_length, 0x8D, 0x14));
    CHECK(has_pair(ssd, ssd_length, 0x20, 0x02));
    CHECK(!has_byte(ssd, ssd_length, 0xAD));
    CHECK(has_pair(sh, sh_length, 0xAD, 0x8B));
    CHECK(!has_byte(sh, sh_length, 0x8D));
    CHECK(!has_byte(sh, sh_length, 0x20));
    CHECK(sh_length != ssd_length || memcmp(sh, ssd, sh_length) != 0);

    /* A buffer of the exact size takes it; one byte less takes nothing. */
    const fr_oled_t types[] = {FR_OLED_SH1106, FR_OLED_SSD1306};
    for (unsigned i = 0; i < 2; i++) {
        size_t length = both[i].length;
        uint8_t *exact = malloc(length);
        uint8_t *tight = malloc(length - 1);
        if (exact == NULL || tight == NULL) {
            abort();
        }
        memset(tight, 0x5A, length - 1);
        CHECK(fr_display_init_commands(types[i], exact, length) == length);
        CHECK(memcmp(exact, both[i].list, length) == 0);
        CHECK(fr_display_init_commands(types[i], tight, length - 1) == 0);
        int touched = 0;
        for (size_t k = 0; k + 1 < length; k++) {
            touched += tight[k] != 0x5A;
        }
        CHECK(touched == 0);
        CHECK(fr_display_init_commands(types[i], NULL, 0) == 0);
        free(exact);
        free(tight);
    }
}

static void test_page_commands(void)
{
    for (uint8_t page = 0; page < FR_DISPLAY_PAGES; page++) {
        uint8_t sh[4] = {0x5A, 0x5A, 0x5A, 0x5A}, ssd[4] = {0x5A, 0x5A, 0x5A, 0x5A};
        size_t sh_length = fr_display_page_commands(FR_OLED_SH1106, page, sh);
        size_t ssd_length = fr_display_page_commands(FR_OLED_SSD1306, page, ssd);
        CHECK(sh_length == 3 && ssd_length == 3);
        CHECK(sh[0] == (0xB0 | page) && ssd[0] == (0xB0 | page));
        /* Column 2 on the SH1106, column 0 on the SSD1306: low four bits,
         * then high four. */
        CHECK(sh[1] == 0x02 && sh[2] == 0x10);
        CHECK(ssd[1] == 0x00 && ssd[2] == 0x10);
        CHECK(sh[3] == 0x5A && ssd[3] == 0x5A);
    }
    /* A page that does not exist is still a page command. */
    uint8_t out[4];
    CHECK(fr_display_page_commands(FR_OLED_SH1106, 8, out) == 3);
    CHECK(out[0] >= 0xB0 && out[0] <= 0xB7);
}

static void test_view_commands(void)
{
    uint8_t out[4] = {0x5A, 0x5A, 0x5A, 0x5A};
    CHECK(fr_display_view_commands(FR_VIEW_BLANK, out) == 1);
    CHECK(out[0] == 0xAE && out[1] == 0x5A);

    CHECK(fr_display_view_commands(FR_VIEW_LABEL, out) == 3);
    CHECK(out[0] == 0x81 && out[1] == FR_DISPLAY_CONTRAST_FULL && out[2] == 0xAF && out[3] == 0x5A);

    CHECK(fr_display_view_commands(FR_VIEW_LABEL_DIM, out) == 3);
    CHECK(out[0] == 0x81 && out[1] == FR_DISPLAY_CONTRAST_DIM && out[2] == 0xAF && out[3] == 0x5A);

    CHECK(fr_display_view_commands(FR_VIEW_METER, out) == 3);
    CHECK(out[0] == 0x81 && out[1] == FR_DISPLAY_CONTRAST_DIM && out[2] == 0xAF && out[3] == 0x5A);

    CHECK(FR_DISPLAY_CONTRAST_DIM < FR_DISPLAY_CONTRAST_FULL);
}

/* ---- the pictures, for the eye ---- */

static void show_pictures(void)
{
    fr_display_view_t v = view(FR_VIEW_LABEL, "Spotify", "", 575);
    v.meter[0] = 62;
    v.peak[0] = 80;
    v.meter[1] = 48;
    v.peak[1] = 71;
    show("LABEL", &v);
    v.focus = true;
    show("FOCUS", &v);
    v.focus = false;
    v.muted = true;
    show("MUTED", &v);
    v.view = FR_VIEW_METER;
    show("METER, muted", &v);
    printf("\n");
}

int main(int argc, char **argv)
{
    verbose = argc > 1 && strcmp(argv[1], "-v") == 0;

    if (verbose) {
        show_pictures();
    }
    test_font();
    test_blank();
    test_label();
    test_focus();
    test_muted();
    test_devices();
    test_light();
    test_track();
    test_controller();
    test_names();
    test_second_line();
    test_rest();
    test_meter_view();
    test_wipe();
    test_bars();
    test_level_text();
    test_notices();
    test_no_app();
    test_empty();
    test_wear();
    test_utf8();
    test_changed_pages_cases();
    test_changed_pages_never_misses();
    test_init_commands();
    test_page_commands();
    test_view_commands();
    if (verbose) {
        printf("changed pages: %d pairs of pictures; from one frame to the next, %d pages named and %d different\n",
               sweep_pairs, nudge_said, nudge_real);
    }
    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
