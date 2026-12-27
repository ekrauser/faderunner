/* Every screen the displays can show, drawn by the firmware's own renderer
 * and written to standard output for preview.py: for each picture a line
 * "id|title|brightness" and then its 1024 bytes, page by page. Built and run
 * by `make preview`. With a number: that many steps of the no-app scene, the
 * five displays of each in turn (tools/film.py). */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "fr_display.h"

static fr_display_view_t view(fr_view_t kind, const char *name, uint16_t level)
{
    fr_display_view_t v = {.view = kind, .name = name, .text = "", .alert = "", .level = level};
    return v;
}

static fr_display_view_t playing(fr_view_t kind, const char *name, uint16_t level)
{
    fr_display_view_t v = view(kind, name, level);
    v.meter[0] = 62;
    v.peak[0] = 78;
    v.meter[1] = 55;
    v.peak[1] = 71;
    return v;
}

static void put(const char *id, const char *title, const fr_display_view_t *v)
{
    uint8_t page[FR_DISPLAY_WIDTH];

    printf("%s|%s|%s\n", id, title,
           v->view == FR_VIEW_LABEL ? "full" : v->view == FR_VIEW_BLANK ? "off" : "dim");
    for (uint8_t n = 0; n < FR_DISPLAY_PAGES; n++) {
        fr_display_render_page(v, n, page);
        fwrite(page, 1, sizeof page, stdout);
    }
}

/* The no-app scene on all five displays, `steps` pictures of it, for a film. */
static int film(int steps, fr_notice_t notice)
{
    for (int step = 0; step < steps; step++) {
        for (uint8_t place = 0; place < 5; place++) {
            fr_display_view_t v = view(FR_VIEW_LABEL_DIM, "", 0);
            v.notice = notice;
            v.step = (uint16_t)(step + 1000);
            v.place = place;
            put("film", "", &v);
        }
    }
    return 0;
}

int main(int argc, char **argv)
{
    if (argc > 1) {
        bool empty = argc > 2 && strcmp(argv[2], "empty") == 0;
        return film(atoi(argv[1]), empty ? FR_NOTICE_EMPTY : FR_NOTICE_NO_APP);
    }
    static const char speakers[] = "Speakers (Realtek(R) Aud", microphone[] = "Microphone (Yeti X)";
    fr_display_view_t v;

    v = playing(FR_VIEW_LABEL, "Spotify", 580);
    put("label", "Normal", &v);
    v = view(FR_VIEW_LABEL, "Discord", 1000);
    put("label-quiet", "Normal, silent, 100 %", &v);
    v = playing(FR_VIEW_LABEL, "Google Chrome", 40);
    put("label-two-words", "Two-word name", &v);
    v = playing(FR_VIEW_LABEL, "Microsoft Edge WebView2", 340);
    put("label-long", "Long name", &v);
    v = playing(FR_VIEW_LABEL, "Caf\xC3\xA9 M\xC3\xBCller", 340);
    put("label-accents", "Accents", &v);
    v = playing(FR_VIEW_LABEL, "Spotify", 580);
    v.text = "Never Gonna Give You Up";
    put("label-text", "Second line in use", &v);
    v.step = 60;
    put("label-scroll", "The same, 5 s later", &v);
    v.step = 0;
    v = playing(FR_VIEW_LABEL, "Microsoft Edge WebView2", 340);
    v.text = "Blue Monday";
    put("label-long-text", "Long name and second line", &v);

    v = playing(FR_VIEW_LABEL, "Spotify", 580);
    v.focus = true;
    put("focus", "Hand on the fader", &v);
    v = playing(FR_VIEW_LABEL, "Microsoft Edge WebView2", 1000);
    v.focus = true;
    put("focus-100", "Hand on, long name, 100 %", &v);
    v = playing(FR_VIEW_LABEL, "Discord", 70);
    v.focus = v.muted = true;
    put("focus-muted", "Hand on while muted", &v);

    v = playing(FR_VIEW_LABEL, "Spotify", 580);
    v.muted = true;
    put("muted", "Muted", &v);
    v = view(FR_VIEW_LABEL, "Microsoft Edge WebView2", 1000);
    v.muted = true;
    put("muted-long", "Muted, long name", &v);

    v = playing(FR_VIEW_LABEL, speakers, 450);
    v.kind = FR_KIND_OUTPUT;
    put("master", "Master on the output", &v);
    v = playing(FR_VIEW_LABEL, microphone, 800);
    v.kind = FR_KIND_MICROPHONE;
    put("microphone", "Master on the microphone", &v);
    v.focus = true;
    put("microphone-focus", "Microphone, hand on", &v);
    v.focus = false;
    v.muted = true;
    put("microphone-muted", "Microphone muted", &v);

    v = view(FR_VIEW_LABEL, "Couch lamp", 590);
    v.kind = FR_KIND_LIGHT;
    put("light", "A light, on", &v);
    v.muted = true;
    put("light-off", "A light, off", &v);
    v.focus = true;
    put("light-off-focus", "A light that is off, hand on", &v);
    v = view(FR_VIEW_LABEL, "Kitchen counter strip", 1000);
    v.kind = FR_KIND_LIGHT;
    put("light-long", "A light, long name, 100 %", &v);
    v = playing(FR_VIEW_LABEL, "Drums", 580);
    v.kind = FR_KIND_TRACK;
    v.text = "-6.0 dB";
    put("track", "A track of a music program", &v);
    v.muted = true;
    put("track-muted", "The same, muted", &v);
    v.focus = true;
    put("track-muted-focus", "Muted, hand on", &v);
    v = view(FR_VIEW_LABEL_DIM, "Drums", 580);
    v.kind = FR_KIND_TRACK;
    v.text = "-6.0 dB";
    v.drift = 6;
    put("track-rest", "A track at rest, dimmed", &v);
    v = playing(FR_VIEW_METER, "Drums", 580);
    v.kind = FR_KIND_TRACK;
    v.text = "-6.0 dB";
    put("track-meter", "A track that is playing, dimmed", &v);
    v = view(FR_VIEW_LABEL, "Drive", 590);
    v.kind = FR_KIND_CONTROLLER;
    put("controller", "A MIDI controller", &v);
    v.muted = true;
    put("controller-on", "The same, its button on", &v);
    v.focus = true;
    put("controller-on-focus", "Its button on, hand on", &v);
    v.focus = false;
    v.view = FR_VIEW_LABEL_DIM;
    v.drift = 6;
    put("controller-on-rest", "On, at rest, dimmed", &v);

    v = view(FR_VIEW_LABEL_DIM, "Couch lamp", 590);
    v.kind = FR_KIND_LIGHT;
    v.drift = 6;
    put("light-rest", "A light at rest, dimmed", &v);
    v.muted = true;
    v.drift = 11;
    put("light-rest-off", "A light at rest, off", &v);

    v = view(FR_VIEW_LABEL_DIM, "Spotify", 580);
    v.drift = 3;
    put("rest", "At rest, dimmed", &v);
    v.drift = 9;
    put("rest-later", "At rest, minutes later", &v);
    v = view(FR_VIEW_LABEL_DIM, "Microsoft Edge WebView2", 580);
    v.muted = true;
    v.drift = 5;
    put("rest-muted", "At rest, muted", &v);
    v = view(FR_VIEW_LABEL_DIM, "Spotify", 580);
    v.alert = "Fader stuck";
    v.drift = 1;
    put("rest-alert", "At rest, fader stuck", &v);

    v = playing(FR_VIEW_METER, "Spotify", 580);
    put("meter", "Meter only, dimmed", &v);
    v.drift = 5;
    put("meter-later", "Meter only, minutes later", &v);
    v.text = "Never Gonna Give You Up";
    put("meter-text", "Meter only, a song", &v);
    v.text = "";
    v.muted = true;
    v.drift = 10;
    put("meter-muted", "Meter only, muted", &v);
    v.alert = "No motor power";
    v.drift = 7;
    put("meter-muted-alert", "Meter only, muted, alert", &v);

    v = playing(FR_VIEW_LABEL, "Spotify", 580);
    v.alert = "No motor power";
    put("alert", "Alert", &v);

    v = view(FR_VIEW_LABEL, "", 0);
    v.notice = FR_NOTICE_SPLASH;
    put("splash", "Starting", &v);
    v = view(FR_VIEW_LABEL_DIM, "", 0);
    v.notice = FR_NOTICE_NO_APP;
    v.step = 1110;
    v.place = 2;
    put("no-app", "No app connected (moves)", &v);
    v.notice = FR_NOTICE_EMPTY;
    v.step = 220;
    put("empty", "Nothing on this channel (moves)", &v);
    v = view(FR_VIEW_LABEL, "", 380);
    v.notice = FR_NOTICE_CALIBRATING;
    put("calibrating", "Calibrating", &v);
    v = playing(FR_VIEW_LABEL, "Spotify", 580);
    v.wipe = 5;
    put("wipe", "The app connects (0.4 s)", &v);
    return 0;
}
