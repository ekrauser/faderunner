/* The display pictures: fr_display.h says what is drawn where. Nothing here
 * divides (the Cortex-M0 has no divide instruction), allocates, or keeps
 * anything between calls. */
#include "fr_display.h"

#include "fr_art.h"
#include "fr_font.h"

/* Where things are. fr_display.h is these numbers in words; test_display.c
 * holds them a second time and checks the two agree. */
#define NAME_TOP 1          /* where the capitals start, as in every _TOP of text */
#define NAME_LINE2 13       /* from one small line of a name to the next */
#define LARGE_HEIGHT 19     /* a large line with its tails */
#define SMALL_HEIGHT 14     /* a small one */
#define LEVEL_TOP 32
#define LINE_TOP 24         /* the second line */
#define LINE_LEVEL_TOP 40   /* the level under it */
#define FOCUS_TOP 16
#define BAND_TOP 30
#define BAND_ROWS 24
#define BIG_LEVEL_TOP 22    /* the level where the name leaves it the room */
#define FADER_LEFT 117      /* the drawn fader: a cap of 11 columns on a track */
#define FADER_COLUMNS 11
#define FADER_ROWS 54
#define FADER_CAP 9         /* rows in the cap */
#define CONTENT 114         /* columns left of the drawn fader */
#define SYMBOL_LEFT (CONTENT - FR_SYMBOL)
#define SYMBOL_ROOM (FR_SYMBOL + 4) /* what a line beside a symbol gives up */
#define METER_PAGE 7
#define TALL_BAR 14         /* rows in a bar of the meter that has the display to itself */
#define SCROLL_GAP 24       /* columns between the end of a scrolling line and its start */
#define SCROLL_HOLD 25      /* steps it stands still at its start */
#define WORD_GAP 6          /* between a symbol and the word beside it */

/* The pages each part of a screen touches. */
#define FOCUS_NAME_PAGES 0x03u
#define FOCUS_LEVEL_PAGES 0x3Cu
#define NAME_PAGES 0x0Fu
#define NAME_AND_LINE_PAGES 0x1Fu
#define LEVEL_PAGES 0x70u
#define BIG_LEVEL_PAGES 0x7Cu
#define LINE_PAGES 0x1Cu
#define LINE_LEVEL_PAGES 0x60u
#define BAND_PAGES 0x78u
#define READING_PAGES 0x7Cu /* a track's value, wherever its screen has it */
#define TRACK_PAGES 0xC0u
#define ALL_PAGES 0xFFu

/* What is drawn for U+00C0 to U+00DE: the base letter, since an accent over a
 * capital would need rows that the line above has. */
static const char latin_capital[31] = {
    'A', 'A', 'A', 'A', 'A', 'A', 'A', 'C', 'E', 'E', 'E', 'E', 'I', 'I', 'I', 'I', /* U+00C0 */
    'D', 'N', 'O', 'O', 'O', 'O', 'O', 'x', 'O', 'U', 'U', 'U', 'U', 'Y', 'T',      /* U+00D0 */
};

/* A piece of a string, from s up to end. Both are where a character starts. */
typedef struct {
    const char *s, *end;
} span_t;

/* The page being drawn. Shapes are laid in by turning pixels over, so one
 * drawn on a lit band comes out dark. */
typedef struct {
    uint8_t *out;
    uint8_t page;
} canvas_t;

/* ---- numbers ---- */

/* x / 10, right for x up to 1028. */
static unsigned tenth(unsigned x)
{
    return (x * 205u) >> 11;
}

uint8_t fr_display_percent(uint16_t level)
{
    if (level > 1000) {
        level = 1000;
    }
    return (uint8_t)tenth(level + 5u);
}

uint8_t fr_display_bar_length(uint8_t value)
{
    if (value > 100) {
        value = 100;
    }
    /* value * 128 / 100, rounded down: 1311 / 1024 is just over 1.28, by too
     * little to carry any value from 0 to 100 past a whole number. */
    return (uint8_t)((value * 1311u) >> 10);
}

/* ---- text ---- */

static bool is_continuation(uint8_t byte)
{
    return (byte & 0xC0u) == 0x80u;
}

static unsigned ascii_glyph(char c)
{
    return (unsigned)((uint8_t)c - 0x20u);
}

/* Takes one character off the front of *s, which is not at the end of its
 * string, and returns which of a face's shapes is drawn for it. A byte is
 * only looked at after the one before it was seen not to be the end, so
 * nothing past the end is read. */
static unsigned next_glyph(const char **s)
{
    const uint8_t *p = (const uint8_t *)*s;
    uint8_t lead = *p++;
    unsigned glyph = ascii_glyph('?');

    if (lead < 0x80) {
        if (lead >= 0x20 && lead <= 0x7E) {
            glyph = ascii_glyph((char)lead);
        }
    } else {
        /* How many bytes follow this one in a well-formed character. None
         * for 0x80 to 0xBF, which only ever follow. */
        unsigned want = lead >= 0xF0 ? 3 : lead >= 0xE0 ? 2 : lead >= 0xC0 ? 1 : 0;
        unsigned got = 0;
        while (got < want && is_continuation(*p)) {
            p++;
            got++;
        }
        if (want == 0 || got < want || lead > 0xF4) {
            /* Not UTF-8: one question mark for the lot, and on to the next
             * byte that can start a character. */
            while (is_continuation(*p)) {
                p++;
            }
        } else if (lead == 0xC3) {
            unsigned low = p[-1] & 0x3Fu; /* U+00C0 and this */
            glyph = low < sizeof latin_capital ? ascii_glyph(latin_capital[low])
                                               : FR_GLYPH_LATIN + low - (unsigned)sizeof latin_capital;
        } else if (lead == 0xC2 && p[-1] == 0xA0) {
            glyph = ascii_glyph(' '); /* U+00A0, the space that does not break */
        } else if (lead == 0xE2 && p[-2] == 0x80) {
            uint8_t low = p[-1]; /* U+2000 and this, less 0x80 */
            if (low >= 0x90 && low <= 0x95) {
                glyph = ascii_glyph('-');
            } else if (low >= 0x98 && low <= 0x9B) {
                glyph = ascii_glyph('\'');
            } else if (low >= 0x9C && low <= 0x9F) {
                glyph = ascii_glyph('"');
            } else if (low == 0xA6) {
                glyph = FR_GLYPH_ELLIPSIS;
            }
        }
    }
    *s = (const char *)p;
    return glyph;
}

static span_t whole(const char *s)
{
    span_t t = {s, s};
    while (*t.end != 0) {
        t.end++;
    }
    return t;
}

static bool is_empty(span_t t)
{
    return t.s >= t.end;
}

/* Columns from the start of a piece of text to the end of its last shape. */
static unsigned width_of(const fr_face_t *face, span_t t)
{
    unsigned x = 0, end = 0;

    while (t.s < t.end) {
        const fr_glyph_t *g = &face->glyph[next_glyph(&t.s)];
        if (g->columns != 0) {
            end = x + g->columns;
        }
        x += g->advance;
    }
    return end;
}

/* ---- drawing ---- */

/* The part of a column of pixels that falls in a page. Bit 0 of the column
 * is row `top` of the display. */
static uint8_t in_page(uint32_t column, int top, uint8_t page)
{
    int shift = top - 8 * (int)page;

    if (shift >= 8 || shift <= -32) {
        return 0;
    }
    return (uint8_t)(shift >= 0 ? column << shift : column >> -shift);
}

/* True if any of these rows is on the page being drawn. Asked before the text
 * on them is measured, which is most of the work. */
static bool on_page(const canvas_t *c, int top, unsigned rows)
{
    int first = 8 * (int)c->page;

    return top < first + 8 && top + (int)rows > first;
}

/* A shape of `count` columns, `depth` bytes each, its top left corner at
 * column x and row top. Columns off the display are left out; an x below 0,
 * wrapped, is off its left edge. */
static void put_shape(const canvas_t *c, const uint8_t *from, unsigned count, unsigned depth, unsigned x, int top)
{
    if (!on_page(c, top, 8 * depth)) {
        return;
    }
    for (; count > 0; count--, x++) {
        if (x >= FR_DISPLAY_WIDTH) {
            from += depth;
            continue;
        }
        uint32_t column = 0;
        for (unsigned k = 0; k < depth; k++) {
            column |= (uint32_t)*from++ << (8 * k);
        }
        c->out[x] ^= in_page(column, top, c->page);
    }
}

static void put_symbol(const canvas_t *c, const uint8_t *symbol, unsigned x, int top)
{
    put_shape(c, symbol, FR_SYMBOL, 3, x, top);
}

static void put_box(const canvas_t *c, unsigned x, int top, unsigned columns, unsigned rows)
{
    uint8_t bits = in_page((1u << rows) - 1u, top, c->page);

    for (; columns > 0 && x < FR_DISPLAY_WIDTH; columns--, x++) {
        c->out[x] ^= bits;
    }
}

/* Draws one shape of a face, its capitals' top at row top, and returns the
 * column where the next one starts. */
static unsigned put_glyph(const canvas_t *c, const fr_face_t *face, unsigned glyph, unsigned x, int top)
{
    const fr_glyph_t *g = &face->glyph[glyph];

    put_shape(c, face->columns + g->at, g->columns, face->depth, x, top - face->above);
    return x + g->advance;
}

/* A piece of text in at most `room` columns; what does not fit gives way to
 * an ellipsis. `cut` says the text was already cut short where it came from,
 * so it gets one in any case. */
static void put_text(const canvas_t *c, const fr_face_t *face, span_t t, unsigned x, int top, unsigned room,
                     bool cut)
{
    if (!on_page(c, top - face->above, face->rows)) {
        return;
    }
    unsigned dots = face->glyph[FR_GLYPH_ELLIPSIS].columns;
    unsigned end = x + room;

    if (!cut && width_of(face, t) <= room) {
        while (t.s < t.end) {
            x = put_glyph(c, face, next_glyph(&t.s), x, top);
        }
        return;
    }
    while (t.s < t.end) {
        unsigned glyph = next_glyph(&t.s);
        if (x + face->glyph[glyph].advance + dots > end) {
            break;
        }
        if (glyph == ascii_glyph(' ')) {
            /* A space with nothing after it would hold the dots off the word. */
            span_t rest = t;
            if (is_empty(rest) || x + face->glyph[glyph].advance + face->glyph[next_glyph(&rest.s)].advance + dots > end) {
                break;
            }
        }
        x = put_glyph(c, face, glyph, x, top);
    }
    put_glyph(c, face, FR_GLYPH_ELLIPSIS, x, top);
}

static void put_word(const canvas_t *c, const fr_face_t *face, const char *word, unsigned x, int top)
{
    put_text(c, face, whole(word), x, top, FR_DISPLAY_WIDTH, false);
}

static unsigned smaller(unsigned a, unsigned b)
{
    return a < b ? a : b;
}

/* The dark columns a shape is stored with at its left. */
static unsigned leading_columns(const fr_face_t *face, unsigned glyph)
{
    const uint8_t *from = face->columns + face->glyph[glyph].at;
    unsigned n = 0;

    while (from[n] == 0) {
        n++;
    }
    unsigned columns = 0;
    for (; n >= face->depth; n -= face->depth) {
        columns++;
    }
    return columns;
}

/* A level: its figures in one face and the percent sign, on the same foot, in
 * another. */
static void put_level(const canvas_t *c, const fr_face_t *figures, unsigned zero, const fr_face_t *sign, uint16_t level,
                      unsigned x, int top)
{
    if (!on_page(c, top - figures->above, figures->rows)) {
        return;
    }
    unsigned percent = fr_display_percent(level);
    unsigned tens = tenth(percent);

    if (tens >= 10) {
        /* The 1 is centred in its figure's width, so 100 would start
         * indented: its dark columns but one are left out. */
        const fr_glyph_t *one = &figures->glyph[zero + 1];
        unsigned skip = leading_columns(figures, zero + 1);
        skip -= skip > 0 ? 1 : 0;
        put_shape(c, figures->columns + one->at + skip * figures->depth, one->columns - skip, figures->depth, x,
                  top - figures->above);
        x = put_glyph(c, figures, zero, x + one->advance - skip, top);
    } else if (tens > 0) {
        x = put_glyph(c, figures, zero + tens, x, top);
    }
    x = put_glyph(c, figures, zero + percent - tens * 10, x, top);
    put_glyph(c, sign, ascii_glyph('%'), x + 1, top + figures->cap - sign->cap);
}

/* The rows top to bottom, bottom not included, that fall in a page. */
static uint8_t rows_in_page(int top, int bottom, uint8_t page)
{
    int first = top - 8 * (int)page, last = bottom - 8 * (int)page;

    if (first >= 8 || last <= 0 || last <= first) {
        return 0;
    }
    first = first < 0 ? 0 : first;
    last = last > 8 ? 8 : last;
    return (uint8_t)((0xFFu << first) & (0xFFu >> (8 - last)));
}

/* The pages that rows top to bottom, bottom not included, touch. */
static uint8_t pages_of(int top, int bottom)
{
    uint8_t pages = 0;

    for (uint8_t page = 0; page < FR_DISPLAY_PAGES; page++) {
        pages |= rows_in_page(top, bottom, page) != 0 ? (uint8_t)(1u << page) : 0;
    }
    return pages;
}

/* ---- a line too long for its room ---- */

/* Columns from the start of a line to the start of its next round. */
static unsigned scroll_length(span_t t, bool cut)
{
    unsigned length = SCROLL_GAP + (cut ? fr_small.glyph[FR_GLYPH_ELLIPSIS].advance : 0u);

    while (t.s < t.end) {
        length += fr_small.glyph[next_glyph(&t.s)].advance;
    }
    return length;
}

/* How far to the left a line has run at this step: it stands still, runs once
 * round two columns a step, and stands still again. 0 if it fits. */
static unsigned scrolled(span_t t, bool cut, unsigned room, unsigned step)
{
    if (width_of(&fr_small, t) + (cut ? fr_small.glyph[FR_GLYPH_ELLIPSIS].columns : 0u) <= room) {
        return 0;
    }
    unsigned round = SCROLL_HOLD + ((scroll_length(t, cut) + 1) >> 1);
    while (step >= round) {
        step -= round;
    }
    return step < SCROLL_HOLD ? 0 : 2 * (step - SCROLL_HOLD);
}

/* A small line in the columns x to x + room. If it is too long it runs through
 * them. Clears its page outside them, so it is drawn before what is beside. */
static void put_scrolling(const canvas_t *c, span_t line, bool cut, unsigned x, int top, unsigned room, unsigned step)
{
    if (width_of(&fr_small, line) + (cut ? fr_small.glyph[FR_GLYPH_ELLIPSIS].columns : 0u) <= room) {
        put_text(c, &fr_small, line, x, top, room, cut);
        return;
    }
    if (!on_page(c, top - fr_small.above, fr_small.rows)) {
        return;
    }
    unsigned at = x - scrolled(line, cut, room, step), next = at + scroll_length(line, cut);
    for (unsigned n = 0; n < 2; n++, at = next) {
        for (span_t t = line; t.s < t.end;) {
            at = put_glyph(c, &fr_small, next_glyph(&t.s), at, top);
        }
        if (cut) {
            put_glyph(c, &fr_small, FR_GLYPH_ELLIPSIS, at, top);
        }
    }
    for (unsigned k = 0; k < FR_DISPLAY_WIDTH; k++) {
        if (k < x || k >= x + room) {
            c->out[k] = 0;
        }
    }
}

/* ---- the drawn fader ---- */

/* The cap's top row: 45 at nothing, 0 at 100. */
static int fader_top(uint16_t level)
{
    return FADER_ROWS - FADER_CAP - (int)((fr_display_percent(level) * 461u) >> 10);
}

/* The fader as the hand sees it: the track lit up to the cap, dotted above. */
static void put_fader(const canvas_t *c, uint16_t level)
{
    int cap = fader_top(level);
    unsigned middle = FADER_LEFT + FADER_COLUMNS / 2;
    uint8_t body = rows_in_page(cap, cap + FADER_CAP, c->page);
    uint8_t grip = rows_in_page(cap + 2, cap + 3, c->page) | rows_in_page(cap + 4, cap + 5, c->page) |
                   rows_in_page(cap + 6, cap + 7, c->page);

    c->out[middle] |= rows_in_page(0, cap - 1, c->page) & 0x55u;
    for (unsigned x = middle - 1; x <= middle + 1; x++) {
        c->out[x] |= rows_in_page(cap + FADER_CAP + 1, FADER_ROWS, c->page);
    }
    for (unsigned k = 0; k < FADER_COLUMNS; k++) {
        c->out[FADER_LEFT + k] |= k > 1 && k < FADER_COLUMNS - 2 ? body & (uint8_t)~grip : body;
    }
}

/* The pages in which the fader differs between two levels. */
static uint8_t fader_pages(uint16_t before, uint16_t now)
{
    int a = fader_top(before), b = fader_top(now);

    return a == b ? 0 : pages_of((a < b ? a : b) - 1, (a > b ? a : b) + FADER_CAP + 1);
}

/* ---- what a view has to say ---- */

/* A name as it is laid out. */
typedef struct {
    const fr_face_t *face;
    span_t line[2];
    unsigned height; /* rows from the first line's capitals to the last one's tails */
    unsigned width;
} name_t;

static name_t lay_out_name(span_t name, unsigned room, bool two_lines)
{
    name_t n = {&fr_large, {name, {name.end, name.end}}, LARGE_HEIGHT, 0};

    n.width = width_of(&fr_large, name);
    if (n.width <= room) {
        return n;
    }
    n.face = &fr_small;
    n.height = SMALL_HEIGHT;
    n.width = width_of(&fr_small, name);
    if (n.width > room && two_lines) {
        /* The last space that leaves the first line inside the room; with
         * none, the last character that does. */
        span_t space = {name.s, name.s}, any = {name.s, name.s};
        const char *after_space = name.s, *s = name.s;
        unsigned x = 0, end = 0; /* the next shape's left, and where the line's shapes end */
        while (s < name.end && end <= room) {
            const char *at = s;
            unsigned glyph = next_glyph(&s);
            any.end = at;
            if (glyph == ascii_glyph(' ')) {
                space.end = at;
                after_space = s;
            } else {
                end = x + fr_small.glyph[glyph].columns;
            }
            x += fr_small.glyph[glyph].advance;
        }
        /* Not at a space so early that the rest is cut short, if a break
         * inside the word would keep all of it. */
        span_t after = {after_space, name.end}, uncut = {any.end, name.end};
        bool at_space = !is_empty(space) &&
                        (width_of(&fr_small, after) <= room || width_of(&fr_small, uncut) > room);
        n.line[0] = at_space ? space : any;
        n.line[1].s = at_space ? after_space : any.end;
        n.height = NAME_LINE2 + SMALL_HEIGHT;
        unsigned a = width_of(&fr_small, n.line[0]), b = width_of(&fr_small, n.line[1]);
        n.width = a > b ? a : b;
    }
    n.width = smaller(n.width, room);
    return n;
}

static void put_name(const canvas_t *c, const name_t *n, unsigned x, int top, unsigned room)
{
    put_text(c, n->face, n->line[0], x, top, room, false);
    if (!is_empty(n->line[1])) {
        put_text(c, n->face, n->line[1], x, top + NAME_LINE2, room, false);
    }
}

/* "Speakers (Realtek Audio)" in its two halves. `cut` is set if the closing
 * bracket did not survive the 24 bytes a name may have. False if the name is
 * not of that kind. */
static bool split_device(span_t name, span_t *head, span_t *tail, bool *cut)
{
    for (const char *p = name.s; p + 1 < name.end; p++) {
        if (p > name.s && p[0] == ' ' && p[1] == '(') {
            int depth = 1;
            const char *q = p + 2;
            while (q < name.end && depth > 0) {
                depth += *q == '(' ? 1 : *q == ')' ? -1 : 0;
                q++;
            }
            *head = (span_t){name.s, p};
            *tail = (span_t){p + 2, depth == 0 ? q - 1 : name.end};
            *cut = depth != 0;
            return !is_empty(*tail);
        }
    }
    return false;
}

/* The words of a view: its name and what goes on the second line. */
typedef struct {
    span_t name, line;
    bool cut, alert;
} words_t;

static words_t words_of(const fr_display_view_t *v)
{
    words_t w = {whole(v->name), whole(v->text), false, false};
    span_t head, tail;
    bool cut;

    if ((v->kind == FR_KIND_OUTPUT || v->kind == FR_KIND_MICROPHONE) && split_device(w.name, &head, &tail, &cut)) {
        w.name = head;
        if (is_empty(w.line)) {
            w.line = tail;
            w.cut = cut;
        }
    }
    if (v->alert[0] != 0) {
        w.line = whole(v->alert);
        w.cut = false;
        w.alert = true;
    }
    return w;
}

/* The symbol of what a channel holds. A program has none. */
static const uint8_t *kind_symbol(fr_kind_t kind)
{
    switch (kind) {
    case FR_KIND_OUTPUT:
        return fr_symbol_speaker;
    case FR_KIND_MICROPHONE:
        return fr_symbol_microphone;
    case FR_KIND_LIGHT:
        return fr_symbol_bulb;
    default:
        return NULL;
    }
}

/* The same while it is muted. A light is not muted but off: its bulb is not
 * crossed out, it is not lit. A controller has none: its button is on, and a
 * word says so. */
static const uint8_t *muted_symbol(fr_kind_t kind)
{
    return kind == FR_KIND_MICROPHONE   ? fr_symbol_microphone_off
           : kind == FR_KIND_LIGHT      ? fr_symbol_bulb_off
           : kind == FR_KIND_CONTROLLER ? NULL
                                        : fr_symbol_speaker_off;
}

static const char *muted_word(fr_kind_t kind)
{
    return kind == FR_KIND_LIGHT ? "Off" : kind == FR_KIND_CONTROLLER ? "On" : "Muted";
}

/* The columns the symbol takes in front of that word. */
static unsigned muted_symbol_room(fr_kind_t kind)
{
    return muted_symbol(kind) != NULL ? FR_SYMBOL + WORD_GAP : 0;
}

/* ---- the screens ---- */

typedef enum {
    SCREEN_DARK,
    SCREEN_SPLASH,
    SCREEN_NO_APP,
    SCREEN_EMPTY,
    SCREEN_CALIBRATING,
    SCREEN_LABEL,
    SCREEN_FOCUS,
    SCREEN_MUTED,
    SCREEN_REST,
    SCREEN_METER,
} screen_t;

/* The columns a label's name has. */
static unsigned label_room(const fr_display_view_t *v)
{
    return kind_symbol(v->kind) != NULL ? CONTENT - SYMBOL_ROOM : CONTENT;
}

/* True if a label has a small line under the name. A track's second line is
 * its value, and takes the place of the level instead. */
static bool line_under_name(const fr_display_view_t *v, const words_t *w)
{
    return !is_empty(w->line) && (w->alert || v->kind != FR_KIND_TRACK);
}

/* True if a label's name is on one line with nothing under it, which leaves
 * the room for the huge figures. A track has no figures. */
static bool level_is_big(const fr_display_view_t *v)
{
    words_t w = words_of(v);

    return v->kind != FR_KIND_TRACK && is_empty(w.line) && width_of(&fr_small, w.name) <= label_room(v);
}

static screen_t screen_of(const fr_display_view_t *v)
{
    if (v->view != FR_VIEW_LABEL && v->view != FR_VIEW_LABEL_DIM && v->view != FR_VIEW_METER) {
        return SCREEN_DARK;
    }
    switch (v->notice) {
    case FR_NOTICE_SPLASH:
        return SCREEN_SPLASH;
    case FR_NOTICE_NO_APP:
        return SCREEN_NO_APP;
    case FR_NOTICE_EMPTY:
        return SCREEN_EMPTY;
    case FR_NOTICE_CALIBRATING:
        return SCREEN_CALIBRATING;
    default:
        break;
    }
    if (v->view == FR_VIEW_METER) {
        return SCREEN_METER;
    }
    if (v->view == FR_VIEW_LABEL_DIM) {
        return SCREEN_REST;
    }
    /* Under a hand the level is large. Where it is already, nothing moves. */
    if (v->focus && (v->muted || (v->kind != FR_KIND_TRACK && !level_is_big(v)))) {
        return SCREEN_FOCUS;
    }
    return v->muted ? SCREEN_MUTED : SCREEN_LABEL;
}

/* Where a block of this size is put on the screen by drift: 16 places, spread
 * over the room it leaves, that do not follow a line. The first row is left
 * for accents. */
static void place(uint8_t drift, unsigned columns, unsigned rows, unsigned screen_rows, unsigned *x, int *top)
{
    unsigned d = drift & (FR_DISPLAY_DRIFTS - 1u);
    unsigned across = columns < FR_DISPLAY_WIDTH ? FR_DISPLAY_WIDTH - columns : 0;
    unsigned down = rows + 1 < screen_rows ? screen_rows - rows - 1 : 0;

    *x = (across * ((d * 7u) & 15u) + 8u) >> 4;
    *top = 1 + (int)((down * ((d * 5u) & 15u) + 8u) >> 4);
}

/* The meter at the foot of a label: two bars of three rows with a dark row
 * between them, a page in all, and a line at each end for nothing and full
 * scale, so an empty meter reads as one. */
static void draw_meter(const fr_display_view_t *v, uint8_t *out)
{
    for (unsigned side = 0; side < 2; side++) {
        uint8_t rows = side == 0 ? 0x0Eu : 0xE0u;
        unsigned length = fr_display_bar_length(v->meter[side]);
        unsigned mark = fr_display_bar_length(v->peak[side]); /* the peak mark ends where a bar of that value would */

        for (unsigned x = 0; x < length; x++) {
            if ((x & 3u) != 3u) {
                out[x] |= rows;
            }
        }
        for (unsigned x = mark > 2 ? mark - 2 : 0; x < mark; x++) {
            out[x] |= rows;
        }
    }
    out[0] |= 0xFEu;
    out[FR_DISPLAY_WIDTH - 1] |= 0xFEu;
}

/* The meter that has the display to itself fills one half of it, and the
 * words are in the other. The halves change places with drift. */
static int tall_meter_top(const fr_display_view_t *v)
{
    return (v->drift & 1u) ? 0 : 32;
}

/* The first row of a bar of it. */
static int tall_bar_top(const fr_display_view_t *v, unsigned side)
{
    return tall_meter_top(v) + 1 + (int)((v->drift >> 1) & 1u) + 16 * (int)side;
}

static void draw_tall_meter(const canvas_t *c, const fr_display_view_t *v)
{
    unsigned phase = (v->drift >> 2) & 3u; /* where the dark columns are */

    for (unsigned side = 0; side < 2; side++) {
        int top = tall_bar_top(v, side);
        uint8_t rows = rows_in_page(top, top + TALL_BAR, c->page);
        unsigned length = fr_display_bar_length(v->meter[side]);
        unsigned mark = fr_display_bar_length(v->peak[side]);

        if (rows == 0) {
            continue;
        }
        for (unsigned x = 0; x < length; x++) {
            if (((x + phase) & 3u) != 3u) {
                c->out[x] |= rows;
            }
        }
        for (unsigned x = mark > 2 ? mark - 2 : 0; x < mark; x++) {
            c->out[x] |= rows;
        }
    }
}

/* The second line, or the alert that took its place: an exclamation mark dark
 * in a lit box, then the words. */
static void put_line(const canvas_t *c, const words_t *w, unsigned x, int top)
{
    unsigned room = FR_DISPLAY_WIDTH - x;

    if (!on_page(c, top - fr_small.above, fr_small.rows)) {
        return;
    }
    if (w->alert) {
        put_box(c, x, top - 1, 8, 13);
        put_glyph(c, &fr_small, ascii_glyph('!'), x + 2, top);
        x += 12;
        room -= 12;
    }
    put_text(c, &fr_small, w->line, x, top, room, w->cut);
}

static unsigned line_width(const words_t *w)
{
    if (is_empty(w->line)) {
        return 0;
    }
    return smaller(width_of(&fr_small, w->line) + (w->alert ? 12 : 0), FR_DISPLAY_WIDTH);
}

/* What a track's fader is at, in the program's own words. The board's level
 * is not on the program's scale, so no percentage is given for it. */
static void put_reading(const canvas_t *c, const fr_display_view_t *v, unsigned x, int top, unsigned room)
{
    put_text(c, &fr_large, whole(v->text), x, top, room, false);
}

static void draw_label(const canvas_t *c, const fr_display_view_t *v)
{
    words_t w = words_of(v);
    const uint8_t *symbol = kind_symbol(v->kind);
    unsigned room = label_room(v);
    bool line = line_under_name(v, &w);

    if (line) {
        if (w.alert) {
            put_line(c, &w, 0, LINE_TOP);
        } else {
            put_scrolling(c, w.line, w.cut, 0, LINE_TOP, CONTENT, v->step);
        }
    }
    if (v->kind == FR_KIND_TRACK) {
        put_reading(c, v, 0, line ? LINE_LEVEL_TOP : LEVEL_TOP, CONTENT);
    } else if (line) {
        put_level(c, &fr_large, ascii_glyph('0'), &fr_large, v->level, 0, LINE_LEVEL_TOP);
    } else if (level_is_big(v)) {
        put_level(c, &fr_huge, 0, &fr_large, v->level, 0, BIG_LEVEL_TOP);
    } else {
        put_level(c, &fr_level, 0, &fr_large, v->level, 0, LEVEL_TOP);
    }
    if ((NAME_PAGES >> c->page) & 1u) {
        name_t name = lay_out_name(w.name, room, !line);
        put_name(c, &name, 0, NAME_TOP, room);
    }
    if (symbol != NULL) {
        put_symbol(c, symbol, SYMBOL_LEFT, 0);
    }
    put_fader(c, v->level);
}

static void draw_muted(const canvas_t *c, const fr_display_view_t *v)
{
    unsigned percent = fr_display_percent(v->level);

    if ((NAME_PAGES >> c->page) & 1u) {
        words_t w = words_of(v);
        name_t name = lay_out_name(w.name, FR_DISPLAY_WIDTH, true);
        put_name(c, &name, 0, NAME_TOP, FR_DISPLAY_WIDTH);
    }
    put_box(c, 0, BAND_TOP, FR_DISPLAY_WIDTH, BAND_ROWS);
    if (muted_symbol(v->kind) != NULL) {
        put_symbol(c, muted_symbol(v->kind), 5, BAND_TOP + 1);
    }
    put_word(c, &fr_large, muted_word(v->kind), 5 + muted_symbol_room(v->kind), BAND_TOP + 4);
    if (v->kind == FR_KIND_TRACK) {
        return;
    }
    /* The level ends at the band's right end. */
    unsigned figure = fr_small.glyph[ascii_glyph('0')].advance;
    unsigned width = figure * (percent >= 100 ? 3u : percent >= 10 ? 2u : 1u) + 1 + fr_small.glyph[ascii_glyph('%')].columns;
    put_level(c, &fr_small, ascii_glyph('0'), &fr_small, v->level, FR_DISPLAY_WIDTH - 5 - width, BAND_TOP + 8);
}

static void draw_focus(const canvas_t *c, const fr_display_view_t *v)
{
    words_t w = words_of(v);
    const uint8_t *symbol = v->muted ? muted_symbol(v->kind) : kind_symbol(v->kind);

    put_text(c, &fr_small, w.name, 0, NAME_TOP, CONTENT, false);
    if (v->kind == FR_KIND_TRACK) {
        put_reading(c, v, 0, FOCUS_TOP + 8, SYMBOL_LEFT - 4);
    } else {
        put_level(c, &fr_huge, 0, &fr_large, v->level, 0, FOCUS_TOP);
    }
    if (symbol != NULL) {
        put_symbol(c, symbol, SYMBOL_LEFT, FOCUS_TOP);
    } else if (v->muted) {
        put_word(c, &fr_small, muted_word(v->kind), SYMBOL_LEFT, FOCUS_TOP);
    }
    put_fader(c, v->level);
}

static void draw_rest(const canvas_t *c, const fr_display_view_t *v)
{
    words_t w = words_of(v);
    name_t name = lay_out_name(w.name, FR_DISPLAY_WIDTH, !w.alert);
    unsigned level = 4 * fr_large.glyph[ascii_glyph('0')].advance;
    unsigned word = width_of(&fr_large, whole(muted_word(v->kind)));
    unsigned columns = name.width, second = v->muted ? muted_symbol_room(v->kind) + word : level, rows;
    unsigned x;
    int top;

    if (v->kind == FR_KIND_CONTROLLER && v->muted) {
        second = word + WORD_GAP + level; /* it is on, and its level still counts */
    } else if (v->kind == FR_KIND_TRACK && !v->muted) {
        second = smaller(width_of(&fr_large, whole(v->text)), FR_DISPLAY_WIDTH);
    }
    rows = name.height + 3 + (v->muted ? FR_SYMBOL : fr_large.cap);
    columns = second > columns ? second : columns;
    if (w.alert) {
        columns = line_width(&w) > columns ? line_width(&w) : columns;
        rows += 3 + SMALL_HEIGHT;
    }
    place(v->drift, columns, rows, 8 * FR_DISPLAY_PAGES, &x, &top);
    put_name(c, &name, x, top, name.width);
    top += (int)name.height + 3;
    if (v->muted) {
        if (muted_symbol(v->kind) != NULL) {
            put_symbol(c, muted_symbol(v->kind), x, top);
        } else {
            put_level(c, &fr_large, ascii_glyph('0'), &fr_large, v->level, x + word + WORD_GAP, top + 4);
        }
        put_word(c, &fr_large, muted_word(v->kind), x + muted_symbol_room(v->kind), top + 4);
        top += FR_SYMBOL;
    } else if (v->kind == FR_KIND_TRACK) {
        put_reading(c, v, x, top, FR_DISPLAY_WIDTH - x);
        top += fr_large.cap;
    } else {
        put_level(c, &fr_large, ascii_glyph('0'), &fr_large, v->level, x, top);
        top += fr_large.cap;
    }
    if (w.alert) {
        put_line(c, &w, x, top + 3);
    }
}

/* The words beside a meter that has the display to itself: where they are. The
 * crossed-out symbol is before the name and the line. */
typedef struct {
    words_t w;
    unsigned x, left, room;
    int top, line_top, symbol_top;
} beside_t;

static bool crossed_out(const fr_display_view_t *v)
{
    return v->muted && muted_symbol(v->kind) != NULL;
}

static beside_t lay_out_beside(const fr_display_view_t *v)
{
    beside_t b = {.w = words_of(v), .left = crossed_out(v) ? FR_SYMBOL + 2 : 0};
    bool line = !is_empty(b.w.line);
    unsigned words = line ? 2 * SMALL_HEIGHT : SMALL_HEIGHT;
    unsigned rows = crossed_out(v) && words < FR_SYMBOL ? FR_SYMBOL : words;
    unsigned width = width_of(&fr_small, b.w.name), under = line_width(&b.w);

    b.room = FR_DISPLAY_WIDTH - b.left;
    width = smaller(under > width ? under : width, b.room);
    place((uint8_t)(((v->drift >> 2) & 3u) + 4u * v->drift), b.left + width, rows, 32, &b.x, &b.top);
    b.room = width;
    b.top += 32 - tall_meter_top(v);
    b.symbol_top = b.top + (int)((rows - FR_SYMBOL) >> 1);
    if (!line && crossed_out(v)) {
        b.top += 6;
    }
    b.line_top = b.top + SMALL_HEIGHT;
    return b;
}

static void draw_beside(const canvas_t *c, const fr_display_view_t *v)
{
    beside_t b = lay_out_beside(v);
    unsigned x = b.x + b.left;

    if (b.w.alert && crossed_out(v)) {
        /* No room for the exclamation mark as well as the symbol. */
        put_text(c, &fr_small, b.w.line, x, b.line_top, b.room, false);
    } else if (b.w.alert) {
        put_line(c, &b.w, x, b.line_top);
    } else if (!is_empty(b.w.line)) {
        put_scrolling(c, b.w.line, b.w.cut, x, b.line_top, b.room, v->step);
    }
    put_text(c, &fr_small, b.w.name, x, b.top, b.room, false);
    if (crossed_out(v)) {
        put_symbol(c, muted_symbol(v->kind), b.x, b.symbol_top);
    }
}

/* ---- the scene with no app ---- */

#define DISPLAY_APART 176  /* from one display to the next in the scene, the dark between them included */
#define STREET 64          /* the city stands on the bottom edge */
#define LAP 1023u          /* columns, less one, before a car comes round */

/* Fine rain. A drop has every fourth column, and falls at one of two speeds. */
static void draw_rain(const canvas_t *c, unsigned step)
{
    for (unsigned x = 0; x < FR_DISPLAY_WIDTH; x += 4) {
        unsigned at = x * 37u + (x >> 3) * 11u;
        int top = (int)((at + step * ((x & 4u) ? 5u : 3u)) & 63u);
        c->out[x + (at >> 5 & 1u)] |= rows_in_page(top, top + 3, c->page);
    }
}

static const uint8_t city_height[32] = {
    14, 20, 20, 9,  25, 12, 12, 17, 28, 28, 10, 15, 22, 8,  18, 18,
    11, 26, 14, 7,  19, 23, 23, 13, 9,  30, 16, 16, 21, 10, 24, 13,
};

/* The city: 32 buildings of eight columns that come round again. A wall and
 * a roof in outline, windows lit here and there. It hides what is behind. */
static void draw_city(const canvas_t *c, unsigned from)
{
    for (unsigned x = 0; x < FR_DISPLAY_WIDTH; x++) {
        unsigned at = from + x, building = (at >> 3) & 31u, column = at & 7u;
        unsigned tall = city_height[building];
        int roof = STREET - (int)tall;
        uint8_t body = rows_in_page(roof, STREET, c->page);
        uint8_t lines = rows_in_page(roof, roof + 1, c->page);
        unsigned before = city_height[(building - 1u) & 31u];

        if (column == 0 && before != tall) {
            /* The wall between two buildings stands on the taller one. */
            int top = before > tall ? STREET - (int)before : roof;
            int foot = before > tall ? roof : STREET - (int)before;
            body |= rows_in_page(top, foot, c->page);
            lines |= rows_in_page(top, foot, c->page);
        } else if (column == 2 || column == 3 || column == 5 || column == 6) {
            unsigned lights = building * 73u + (column >> 2) * 29u;
            for (int row = roof + 3; row + 2 < STREET; row += 4, lights = (lights >> 1) ^ ((lights & 1u) ? 0xB8u : 0)) {
                if ((lights & 3u) == 1u) {
                    lines |= rows_in_page(row, row + 2, c->page);
                }
            }
        }
        c->out[x] = (uint8_t)((c->out[x] & ~body) | lines);
    }
}

/* Towers far behind it, 16 columns wide, in dots. */
static void draw_far_city(const canvas_t *c, unsigned from)
{
    for (unsigned x = 0; x < FR_DISPLAY_WIDTH; x++) {
        unsigned at = from + x, tower = (at >> 4) & 15u;
        int roof = STREET - 22 - (int)city_height[(tower * 5u + 4u) & 31u];

        if ((at & 15u) == 0) {
            int next_door = STREET - 22 - (int)city_height[((tower - 1u) * 5u + 4u) & 31u];
            int top = roof < next_door ? roof : next_door;
            c->out[x] |= rows_in_page(top, STREET, c->page) & 0x55u;
        } else if ((at & 1u) == 0) {
            c->out[x] |= rows_in_page(roof, roof + 1, c->page);
        }
    }
}

/* A flying car, its light ahead of it. It takes one page. x is its left end
 * and wraps below 0. */
#define CAR_COLUMNS 20
#define CAR_LIGHT 12       /* columns lit ahead of the nose */

static void draw_car(const canvas_t *c, unsigned x, uint8_t page, bool to_right, unsigned step)
{
    static const uint8_t car[CAR_COLUMNS] = { /* nose to the left */
        0x10, 0x18, 0x1C, 0x3C, 0x3E, 0x3A, 0x39, 0x39, 0x3D, 0x3F,
        0x3F, 0x3F, 0x3E, 0x3E, 0x3C, 0x3C, 0x1C, 0x1E, 0x1F, 0x07,
    };

    if (c->page != page) {
        return;
    }
    /* k counts from the nose back; below 0 is the light, in dots, and one
     * past the tail is the tail light, which blinks. */
    for (int k = -CAR_LIGHT - 1; k <= CAR_COLUMNS + 1; k++) {
        unsigned at = x + (unsigned)(to_right ? CAR_COLUMNS - 1 - k : k);
        if (at >= FR_DISPLAY_WIDTH) {
            continue;
        }
        if (k >= 0 && k < CAR_COLUMNS) {
            c->out[at] = (uint8_t)(car[k] << 1);
        } else if (k < 0) {
            c->out[at] = (k & 1) ? 0 : k > -8 ? 0x20 : 0x50;
        } else {
            c->out[at] = k > CAR_COLUMNS && (step & 4u) ? 0x04 : 0;
        }
    }
}

/* A car far off: ten columns, one page. */
static void draw_far_car(const canvas_t *c, unsigned x, uint8_t page, bool to_right)
{
    static const uint8_t car[10] = {0x08, 0x0C, 0x0E, 0x0E, 0x0E, 0x0E, 0x0C, 0x0C, 0x04, 0x04};

    for (unsigned k = 0; k < sizeof car && c->page == page; k++) {
        if (x + k < FR_DISPLAY_WIDTH) {
            c->out[x + k] = car[to_right ? sizeof car - 1 - k : k];
        }
    }
}

/* Where a car is on this display after so many columns: they pass the five
 * displays one after the other. */
static unsigned car_left(const fr_display_view_t *v, unsigned gone, bool to_right)
{
    unsigned over = v->place * (unsigned)DISPLAY_APART;

    gone &= LAP;
    return to_right ? gone - over - 34u : FR_DISPLAY_WIDTH + 4 * DISPLAY_APART + 14u - over - gone;
}

/* A city at night, in the rain, with cars flying by, and not a word (owner,
 * 2026-12-22): what is on the displays with the app connected looks nothing
 * like it. Everything in it moves, so no pixel stays lit for long. Every part
 * comes round after a power of two of steps, so nothing jumps when the step
 * count starts over. */
static void draw_no_app(const canvas_t *c, const fr_display_view_t *v)
{
    unsigned step = v->step, over = v->place * (unsigned)DISPLAY_APART;

    draw_far_city(c, (step >> 3) + over);
    draw_far_car(c, car_left(v, step + 300u, true), 1, true);
    draw_far_car(c, car_left(v, step + 780u, true), 1, true);
    draw_far_car(c, car_left(v, step + 100u, false), 3, false);
    draw_far_car(c, car_left(v, step + 640u, false), 3, false);
    draw_rain(c, step);
    draw_city(c, (step >> 1) + over);
    draw_car(c, car_left(v, 3 * step, false), 0, false, step);
    draw_car(c, car_left(v, 3 * step + 420u, false), 0, false, step);
    draw_car(c, car_left(v, 2 * step + 200u, true), 2, true, step);
    draw_car(c, car_left(v, 2 * step + 760u, true), 2, true, step);
}

/* ---- an empty channel ---- */

#define FAR_CAR_PAGE 1
#define CAR_PAGE 3
#define LOW_CAR_PAGE 6     /* a car in front of the houses */

/* True if a shape at x, `before` columns ahead of it included, shows. */
static bool in_sight(unsigned x, unsigned before, unsigned columns)
{
    /* Counted from where it first shows at the left, wrapping. */
    return x + columns < FR_DISPLAY_WIDTH + columns + before;
}

/* The cars of an empty channel: one far off in the sky, one between the two
 * rows of roofs, and one low, in front of the houses. */
static unsigned far_car(const fr_display_view_t *v)
{
    return car_left(v, v->step + 300u, true);
}

static unsigned high_car(const fr_display_view_t *v)
{
    return car_left(v, 2u * v->step + 512u, false);
}

static unsigned low_car(const fr_display_view_t *v)
{
    return car_left(v, 2u * v->step, true);
}

/* How far the houses have crept, and the towers behind them, which move half
 * as fast and never in the same step: the pages to send are spread out. */
static unsigned houses_at(const fr_display_view_t *v)
{
    return v->step >> 5;
}

static unsigned towers_at(const fr_display_view_t *v)
{
    return (v->step + 16u) >> 6;
}

/* A channel with nothing on it is the city on a quiet night: the skyline, no
 * word on it (owner, 2026-12-26), and cars flying by. There is no rain, which
 * tells it from the scene without the app, and little is sent at a time: the
 * other displays' meters wait meanwhile. */
static void draw_empty(const canvas_t *c, const fr_display_view_t *v)
{
    unsigned over = v->place * (unsigned)DISPLAY_APART;

    draw_far_city(c, towers_at(v) + over);
    draw_far_car(c, far_car(v), FAR_CAR_PAGE, true);
    draw_city(c, houses_at(v) + over);
    draw_car(c, high_car(v), CAR_PAGE, false, v->step);
    draw_car(c, low_car(v), LOW_CAR_PAGE, true, v->step);
}

/* The pages in which it differs between two steps. */
static uint8_t empty_pages(const fr_display_view_t *before, const fr_display_view_t *now)
{
    uint8_t changed = 0;

    if (before->step == now->step) {
        return 0;
    }
    /* Each car, with its light ahead and its tail light behind. */
    if (in_sight(far_car(before), 0, 10) || in_sight(far_car(now), 0, 10)) {
        changed |= 1u << FAR_CAR_PAGE;
    }
    if (in_sight(high_car(before), 13, 22) || in_sight(high_car(now), 13, 22)) {
        changed |= 1u << CAR_PAGE;
    }
    if (in_sight(low_car(before), 2, 33) || in_sight(low_car(now), 2, 33)) {
        changed |= 1u << LOW_CAR_PAGE;
    }
    if (houses_at(before) != houses_at(now)) {
        changed |= 0xF0u;
    }
    if (towers_at(before) != towers_at(now)) {
        changed |= 0xFEu; /* no roof reaches the top page */
    }
    return changed;
}

/* Where the cap is on its track: 0 to 114. */
static unsigned track_place(uint16_t level)
{
    return (fr_display_percent(level) * 1168u) >> 10;
}

static void draw_calibrating(const canvas_t *c, const fr_display_view_t *v)
{
    enum { CAP = 14 };
    unsigned cap = track_place(v->level);

    put_word(c, &fr_large, "Calibrating", 0, NAME_TOP);
    put_word(c, &fr_small, "Hands off the fader", 0, 23);
    if (c->page < 5) {
        return;
    }
    for (unsigned x = 0; x < FR_DISPLAY_WIDTH; x++) {
        /* A groove, filled as far as the cap, and a scale over it. */
        uint8_t groove = x < 3 || x > 124 ? 0 : x == 3 || x == 124 ? rows_in_page(53, 60, c->page)
                                              : rows_in_page(52, 53, c->page) | rows_in_page(60, 61, c->page);
        if (x > 4 && x < cap + CAP / 2) {
            groove |= rows_in_page(54, 59, c->page);
        }
        if (x + 1 >= cap && x <= cap + CAP) {
            /* The cap, with its ridges, and a dark column on each side. */
            unsigned k = x - cap;
            groove = k >= CAP ? 0 : rows_in_page(48, 64, c->page);
            if (k < CAP && (k == 6 || k == 7)) {
                groove &= (uint8_t)~rows_in_page(48, 64, c->page);
            } else if (k == 2 || k == 4 || k == 9 || k == 11) {
                groove &= (uint8_t)~rows_in_page(50, 62, c->page);
            }
        }
        c->out[x] |= groove;
    }
    for (unsigned n = 0, x = 7; n < 11; n++, x += (n & 1u) ? 11 : 12) {
        c->out[x] |= rows_in_page(n == 0 || n == 5 || n == 10 ? 42 : 44, 46, c->page);
    }
}

/* A picture coming in from the left behind a bright bar. */
static void wipe(const fr_display_view_t *v, uint8_t *out)
{
    if (v->wipe == 0 || v->wipe >= FR_DISPLAY_WIPES || screen_of(v) == SCREEN_DARK) {
        return;
    }
    unsigned edge = v->wipe * (FR_DISPLAY_WIDTH / FR_DISPLAY_WIPES);
    for (unsigned x = edge; x < FR_DISPLAY_WIDTH; x++) {
        out[x] = x < edge + 3 ? 0xFF : 0;
    }
}

void fr_display_render_page(const fr_display_view_t *v, uint8_t page, uint8_t out[FR_DISPLAY_WIDTH])
{
    canvas_t c = {out, page};
    screen_t screen = screen_of(v);

    for (unsigned x = 0; x < FR_DISPLAY_WIDTH; x++) {
        out[x] = 0;
    }
    if (page >= FR_DISPLAY_PAGES) {
        return;
    }
    if (screen >= SCREEN_LABEL && screen <= SCREEN_MUTED && page == METER_PAGE) {
        /* Nothing else is on its page. A light makes no sound: an empty meter
         * under it would say that it could. */
        if (fr_kind_has_meter(v->kind)) {
            draw_meter(v, out);
        }
        wipe(v, out);
        return;
    }
    switch (screen) {
    case SCREEN_DARK:
        break;
    case SCREEN_SPLASH:
        put_shape(&c, fr_art_splash + FR_DISPLAY_WIDTH * page, FR_DISPLAY_WIDTH, 1, 0, 8 * (int)page);
        break;
    case SCREEN_NO_APP:
        draw_no_app(&c, v);
        break;
    case SCREEN_EMPTY:
        draw_empty(&c, v);
        break;
    case SCREEN_CALIBRATING:
        draw_calibrating(&c, v);
        break;
    case SCREEN_LABEL:
        draw_label(&c, v);
        break;
    case SCREEN_FOCUS:
        draw_focus(&c, v);
        break;
    case SCREEN_MUTED:
        draw_muted(&c, v);
        break;
    case SCREEN_REST:
        draw_rest(&c, v);
        break;
    case SCREEN_METER:
        draw_beside(&c, v);
        draw_tall_meter(&c, v);
        break;
    }
    wipe(v, out);
}

/* ---- what changed ---- */

static bool same_string(const char *a, const char *b)
{
    while (*a == *b) {
        if (*a == 0) {
            return true;
        }
        a++;
        b++;
    }
    return false;
}

/* How far a view's second line has run. */
static unsigned line_scrolled(const words_t *w, unsigned room, unsigned step)
{
    return w->alert ? 0 : scrolled(w->line, w->cut, room, step);
}

uint8_t fr_display_changed_pages(const fr_display_view_t *before, const fr_display_view_t *now)
{
    screen_t screen = screen_of(now);

    if (screen_of(before) != screen) {
        return ALL_PAGES; /* nothing on one screen is where another has it */
    }
    if (screen == SCREEN_DARK) {
        return 0;
    }
    if (before->wipe != now->wipe) {
        return ALL_PAGES;
    }
    if (screen == SCREEN_SPLASH) {
        return 0;
    }

    bool drift = ((before->drift ^ now->drift) & (FR_DISPLAY_DRIFTS - 1u)) != 0;
    bool alert = !same_string(before->alert, now->alert);
    bool moved = before->step != now->step || before->place != now->place;
    if (screen == SCREEN_EMPTY) {
        return before->place != now->place ? ALL_PAGES : empty_pages(before, now);
    }
    if (screen == SCREEN_NO_APP) {
        return moved || alert ? ALL_PAGES : 0;
    }
    if (screen == SCREEN_CALIBRATING) {
        return track_place(before->level) != track_place(now->level) ? TRACK_PAGES : 0;
    }

    /* The words are worked out from the name, the text, the alert and the
     * kind together, so each is asked about wherever it can count. */
    bool kind = before->kind != now->kind;
    bool name = kind || !same_string(before->name, now->name);
    bool text = alert || !same_string(before->text, now->text);
    bool reading = text && (before->kind == FR_KIND_TRACK || now->kind == FR_KIND_TRACK);
    bool level = fr_display_percent(before->level) != fr_display_percent(now->level);
    bool muted = before->muted != now->muted;
    uint8_t changed = 0;

    if (screen == SCREEN_REST) {
        return drift || name || alert || level || muted || reading ? ALL_PAGES : 0;
    }
    if (screen == SCREEN_METER && (drift || name || text || muted)) {
        return ALL_PAGES;
    }
    if (kind && screen != SCREEN_METER) {
        changed |= (uint8_t)(1u << METER_PAGE); /* some have a meter there and some have not */
    }
    for (unsigned side = 0; side < 2; side++) {
        if (fr_display_bar_length(before->meter[side]) != fr_display_bar_length(now->meter[side]) ||
            fr_display_bar_length(before->peak[side]) != fr_display_bar_length(now->peak[side])) {
            changed |= screen == SCREEN_METER ? pages_of(tall_bar_top(now, side), tall_bar_top(now, side) + TALL_BAR)
                                              : (uint8_t)(1u << METER_PAGE);
        }
    }
    if (screen == SCREEN_METER) {
        beside_t b = lay_out_beside(now);
        if (line_scrolled(&b.w, b.room, before->step) != line_scrolled(&b.w, b.room, now->step)) {
            changed |= pages_of(b.line_top - fr_small.above, b.line_top - fr_small.above + fr_small.rows);
        }
    } else if (screen == SCREEN_FOCUS) {
        changed |= name ? FOCUS_NAME_PAGES : 0;
        changed |= level || muted || kind || reading ? FOCUS_LEVEL_PAGES : 0;
        changed |= fader_pages(before->level, now->level);
    } else if (screen == SCREEN_MUTED) {
        changed |= name ? NAME_PAGES : 0;
        changed |= level || kind ? BAND_PAGES : 0; /* the symbol and the word are the kind's */
    } else if (screen == SCREEN_LABEL) {
        words_t was = words_of(before), is = words_of(now);
        bool line = line_under_name(now, &is), big = level_is_big(now);
        uint8_t level_pages = line ? LINE_LEVEL_PAGES : big ? BIG_LEVEL_PAGES : LEVEL_PAGES;
        if (line != line_under_name(before, &was) || big != level_is_big(before)) {
            changed |= NAME_AND_LINE_PAGES | BIG_LEVEL_PAGES;
        } else if (name || text) {
            changed |= line ? NAME_AND_LINE_PAGES : NAME_PAGES;
        } else if (line && line_scrolled(&is, CONTENT, before->step) != line_scrolled(&is, CONTENT, now->step)) {
            changed |= LINE_PAGES;
        }
        changed |= level ? level_pages : 0;
        changed |= reading || kind ? READING_PAGES : 0;
        changed |= fader_pages(before->level, now->level);
    }
    return changed;
}

/* ---- commands ---- */

/* Power-on set-up. The two lists differ in three places: how the panel's
 * drive voltage is made (the SSD1306's charge pump against the SH1106's
 * DC-DC converter), the addressing mode, which only the SSD1306 has (the
 * SH1106 addresses by page and nothing else), and the pre-charge and VCOM
 * values, whose bytes mean different things on the two.
 *
 * Which way up: the bezel holds every module with its pins towards the
 * faders, the header along the picture's bottom edge (docs/enclosure.md).
 * 0xA0 with 0xC0 is the picture for a module held so: with them the five
 * in the bezel show the no-app scene as it should be. 0xA1 with 0xC8 is the
 * other way up, the header along the top edge: with those it was upside
 * down (both the owner, 2026-12-22, stated). The SH1106's picture starts at
 * column 2 either way: its panel's 128 columns are the middle of the
 * controller's 132.
 *
 * Unverified, all from memory of the datasheets and to be checked against
 * them and a display in hand:
 *  - 0xDA 0x12 is the row wiring 128 by 64 panels usually have (0x02 is the
 *    128 by 32 one); a wrong value shows as rows interleaved or doubled.
 *  - the clock, pre-charge and VCOM values, each noted below. */
static const uint8_t init_sh1106[] = {
    0xAE,                           /* display off while it is set up; the DC-DC command needs it off */
    0xD5, 0x80,                     /* clock: not divided, the oscillator three steps above its power-on
                                     * setting of 0x50, about 15 % faster; the value common drivers send
                                     * (unverified) */
    0xA8, 0x3F,                     /* 64 rows */
    0xD3, 0x00,                     /* no row offset */
    0x40,                           /* memory row 0 is the top row */
    0xAD, 0x8B,                     /* DC-DC converter on */
    0xA0,                           /* column 0 at the left, the pins towards the faders */
    0xC0,                           /* row 0 at the top, the same */
    0xDA, 0x12,                     /* the panel's row wiring */
    0x81, FR_DISPLAY_CONTRAST_FULL, /* fr_display_view_commands sets it again with each view */
    0xD9, 0x22,                     /* pre-charge 2 clocks, discharge 2: the power-on value (unverified) */
    0xDB, 0x35,                     /* VCOM deselect level 0.77: the power-on value (unverified) */
    0xA4,                           /* show the memory, not every pixel lit */
    0xA6,                           /* a 1 is a lit pixel */
    0xAF,                           /* display on */
};

static const uint8_t init_ssd1306[] = {
    0xAE,                           /* display off while it is set up */
    0xD5, 0x80,                     /* clock: not divided, the oscillator at its power-on setting */
    0xA8, 0x3F,                     /* 64 rows */
    0xD3, 0x00,                     /* no row offset */
    0x40,                           /* memory row 0 is the top row */
    0x8D, 0x14,                     /* charge pump on */
    0x20, 0x02,                     /* page addressing: a page is written with the address commands, as on the SH1106 */
    0xA0,                           /* column 0 at the left, the pins towards the faders */
    0xC0,                           /* row 0 at the top, the same */
    0xDA, 0x12,                     /* the panel's row wiring */
    0x81, FR_DISPLAY_CONTRAST_FULL, /* fr_display_view_commands sets it again with each view */
    0xD9, 0xF1,                     /* pre-charge: phase 1 one clock, phase 2 fifteen, the usual value with the
                                     * charge pump (unverified; the power-on value is 0x22) */
    0xDB, 0x20,                     /* VCOM deselect level 0.77 of the supply: the power-on value (unverified).
                                     * 0x40, which common drivers send, is not in the datasheet's table. */
    0xA4,                           /* show the memory, not every pixel lit */
    0xA6,                           /* a 1 is a lit pixel */
    0xAF,                           /* display on */
};

size_t fr_display_init_commands(fr_oled_t type, uint8_t *out, size_t size)
{
    const uint8_t *list = type == FR_OLED_SSD1306 ? init_ssd1306 : init_sh1106;
    size_t length = type == FR_OLED_SSD1306 ? sizeof init_ssd1306 : sizeof init_sh1106;

    if (length > size) {
        return 0;
    }
    for (size_t i = 0; i < length; i++) {
        out[i] = list[i];
    }
    return length;
}

size_t fr_display_page_commands(fr_oled_t type, uint8_t page, uint8_t out[4])
{
    /* The SH1106 has memory for 132 columns and these 128-column panels sit
     * in the middle of it, so the picture starts at column 2 (true of the
     * common 1.3 inch modules; unverified on these: a wrong offset shows as
     * the picture shifted two columns with a stripe of noise at one edge).
     * The SSD1306 has 128 columns and starts at 0. */
    uint8_t column = type == FR_OLED_SH1106 ? 2 : 0;

    out[0] = (uint8_t)(0xB0u | (page & 7u));      /* the page */
    out[1] = (uint8_t)(0x00u | (column & 0x0Fu)); /* the column's low four bits */
    out[2] = (uint8_t)(0x10u | (column >> 4));    /* and its high four */
    return 3;
}

size_t fr_display_view_commands(fr_view_t view, uint8_t out[4])
{
    if (view != FR_VIEW_LABEL && view != FR_VIEW_LABEL_DIM && view != FR_VIEW_METER) {
        out[0] = 0xAE; /* display off: the picture is all dark anyway, and off draws less */
        return 1;
    }
    out[0] = 0x81;
    out[1] = view == FR_VIEW_LABEL ? FR_DISPLAY_CONTRAST_FULL : FR_DISPLAY_CONTRAST_DIM;
    out[2] = 0xAF; /* display on, after a blank */
    return 3;
}
