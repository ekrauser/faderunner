/* What a channel's display shows, as the bytes its controller takes. Plain C
 * with no hardware in it and nothing kept between calls, so the same file
 * runs in the tests on the PC (test/test_display.c) and in the preview
 * (tools/preview.c). The hardware layer fills in one fr_display_view_t per
 * display, asks which pages differ from what it last sent, and clocks those
 * out.
 *
 * A display is 128 by 64, one bit a pixel, in eight pages of eight rows. A
 * page is drawn when it is about to be sent, into the caller's 128 bytes: no
 * whole picture is held anywhere. Five of them would take 5 KB of the chip's
 * 16.
 *
 * On a 1.3 inch panel a pixel is 0.23 mm. The four faces have capitals or
 * figures 11 (small), 15 (large), 20 (level) and 32 (huge) rows high: 2.5,
 * 3.4, 4.6 and 7.4 mm.
 *
 * The screens, by row from the top. Where a part starts is where its capitals
 * start; tails hang below and accents rise above.
 *
 *   LABEL      0 to 27   the name: large on one line if it fits, else small,
 *                        on two lines broken at a space
 *             22 to 53   the level, huge, if the name keeps to one line; else
 *                        in the level face at 32
 *              0 to 53   at the right, columns 117 to 127, a drawn fader: its
 *                        cap is where the level is
 *             57 to 63   the meter: left bar, right bar, and a line at each
 *                        end for nothing and full scale. Dark for a light
 *                        and a controller, here and on FOCUS and MUTED: they
 *                        have no meter
 *              With a second line in use the name keeps to one line, the line
 *              is small at 24 and the level large at 40. A line too long for
 *              its room runs through it, with `step`.
 *   FOCUS      1 to 14   the name, small, one line
 *             16 to 47   the level, huge. The drawn fader and the meter as on
 *                        LABEL. Only where LABEL has no huge level itself, or
 *                        while muted
 *   MUTED      0 to 27   the name, small if it is too long for one large line
 *             30 to 53   a lit band, and dark in it the crossed-out symbol,
 *                        "Muted" and the level. For a light that is off: the
 *                        bulb not lit, "Off" and the level
 *             57 to 63   the meter
 *   REST       the name, then the level, or the crossed-out symbol and
 *              "Muted", or the bulb not lit and "Off". The block moves about
 *              the screen with `drift`.
 *   METER      the meter alone in one half, two bars of 14 rows; in the other
 *              the name and the second line, small. The halves change places,
 *              and the words move about, with `drift`.
 *   EMPTY      a scene that moves with `step`: the city on a dry night, with
 *              towers far behind it and a car now and then. No words, and the
 *              top page stays dark
 *   NO APP     a scene that moves with `step`: a city at night in the rain,
 *              and cars that cross the five displays, one after the other.
 *              It has no words, so `alert` does not show
 *
 * A track of a music program has its second line, which is the value the
 * program writes for it, where the others have their level, large at 32, and
 * has no percentage anywhere. It does not go over to FOCUS under a hand
 * unless it is muted. A controller whose button is on is MUTED with the word
 * "On", no symbol, and at REST "On" beside its level.
 *
 * LABEL, FOCUS and MUTED are FR_VIEW_LABEL. REST is FR_VIEW_LABEL_DIM, METER
 * is FR_VIEW_METER. A notice replaces all of them. FR_VIEW_BLANK is dark.
 *
 * What the app says the channel holds (`kind`) picks a symbol at the top
 * right, columns 92 to 113: a speaker for the output, a microphone, a lit bulb
 * for a light, none for a program, a track or a controller. Windows names a sound device "Speakers
 * (Realtek Audio)": for the output and the microphone, what is in the
 * brackets goes on the second line when nothing else is there.
 *
 * Text is UTF-8. ASCII and U+00DF to U+00FF are drawn as they are, U+00C0 to
 * U+00DE as their base letter, typographic quotes and dashes as the plain
 * ones; every other character is a question mark, and so is each run of
 * bytes that is not UTF-8. What does not fit ends in an ellipsis.
 *
 * The command bytes below are sent as commands: on I2C, after the control
 * byte 0x00. Page bytes are data, after the control byte 0x40. That framing
 * is the hardware layer's. */
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "fr_device.h" /* fr_view_t */

#define FR_DISPLAY_WIDTH 128
#define FR_DISPLAY_PAGES 8 /* 64 rows, 8 to a page */

/* Contrast, as the byte after 0x81. Provisional: how dim
 * the lower one looks has not been judged on a display. On these panels the whole range from 0 to 255 is a modest
 * change in brightness (from memory of other modules, unverified), so the
 * dim value is near the bottom. */
#define FR_DISPLAY_CONTRAST_FULL 0xCFu
#define FR_DISPLAY_CONTRAST_DIM 0x10u

/* The two controllers these modules come with. This unit's show a right
 * picture as SH1106; the SSD1306 is untried. */
typedef enum { FR_OLED_SH1106, FR_OLED_SSD1306 } fr_oled_t;

/* A screen that is not about a program. */
typedef enum {
    FR_NOTICE_NONE,
    FR_NOTICE_SPLASH,      /* starting */
    FR_NOTICE_NO_APP,      /* no app connected: the moving scene */
    FR_NOTICE_EMPTY,       /* nothing on this channel. Moves with step */
    FR_NOTICE_CALIBRATING, /* the fader is being run to its stops; level is where its wiper is */
} fr_notice_t;

#define FR_DISPLAY_STEP_MS 80u /* a picture to all five displays takes about 50 ms, by estimate */
#define FR_DISPLAY_WIPES 8
#define FR_DISPLAY_DRIFTS 16 /* how many places a drifting picture has */

/* What one display shows. Filled in by the caller every frame. */
typedef struct {
    fr_view_t view;     /* what kind of picture, and how bright */
    fr_notice_t notice; /* if not NONE, this instead of the program's picture */
    fr_kind_t kind;     /* what the channel holds, as the app said in SLOT */
    const char *name;   /* UTF-8, at most 24 bytes, never NULL; may be empty */
    const char *text;   /* a second line, UTF-8, at most 64 bytes, never NULL; may be empty */
    const char *alert;  /* what is wrong with this fader, never NULL; takes the second line's place */
    uint16_t level;     /* 0 to 1000: tenths of a percent */
    bool muted;         /* for a light: off. For a controller: its button is on */
    bool focus;         /* the level is what matters now: a hand is on the fader, or it has just changed */
    uint8_t drift;      /* 0 to 15: where a dim picture is. Changed now and then so nothing burns in */
    uint16_t step;      /* which picture of one that moves. One more every FR_DISPLAY_STEP_MS: of the clock in
                           the two city scenes, since the words last changed for a long second line */
    uint8_t wipe;       /* 1 to 7: how many eighths of the picture have come in from the left. 0: all of it */
    uint8_t place;      /* the two city scenes: which display this is from the left, 0 to 4 */
    uint8_t meter[2];   /* left and right bar, 0 to 100 */
    uint8_t peak[2];    /* left and right peak mark, 0 to 100 */
} fr_display_view_t;

/* One page of the picture: 128 bytes, column 0 first; in each byte bit 0 is
 * the top row of the page (the controllers' page format). */
void fr_display_render_page(const fr_display_view_t *v, uint8_t page, uint8_t out[FR_DISPLAY_WIDTH]);

/* Bit n set: page n differs between the two pictures and has to be sent.
 * Never misses a page that differs. It can name one that does not. It answers
 * for the pixels only: the contrast that goes with a view is sent apart
 * (fr_display_view_commands). */
uint8_t fr_display_changed_pages(const fr_display_view_t *before, const fr_display_view_t *now);

/* The command bytes that bring a display up from power-on, display on at the
 * end. Returns the length, 0 if it does not fit; 32 bytes are enough for
 * either controller. The display's memory holds noise at power-on and the
 * last command lights it: send all eight pages straight after, or
 * fr_display_view_commands(FR_VIEW_BLANK) first. */
size_t fr_display_init_commands(fr_oled_t type, uint8_t *out, size_t size);

/* The command bytes that point the display at the start of a page, before
 * that page's 128 bytes. Returns the length, which is 3. */
size_t fr_display_page_commands(fr_oled_t type, uint8_t page, uint8_t out[4]);

/* The command bytes for a view's brightness: display off for FR_VIEW_BLANK;
 * for the others the contrast (full for FR_VIEW_LABEL, dim for LABEL_DIM and
 * METER) and display on. The same on both controllers. Returns the length,
 * 1 or 3. Send it after the view's changed pages, so a display coming back
 * from blank lights with its picture already whole. */
size_t fr_display_view_commands(fr_view_t view, uint8_t out[4]);

/* The number drawn for a level: 0 to 100, to the nearest percent, a half
 * going up (995 is 100), as the app rounds. A level over 1000 is 100. */
uint8_t fr_display_percent(uint16_t level);

/* How many columns a bar of this value reaches: 0 for 0, 128 for 100, never 0
 * for anything above 0. Every fourth column of a bar is dark. The peak mark is the last two columns of a bar of
 * the peak's value. A value over 100 is 100. */
uint8_t fr_display_bar_length(uint8_t value);
