/* The loader's logic as a program on the PC that takes lines on its standard
 * input and answers on its standard output: `make -C firmware/stm32
 * test-flash` joins it to the Windows app's --flash, so that the app's real
 * client loads a real image into the loader's real logic. Only flash is
 * pretend, and here it never fails: test_loader.c is where it does.
 *
 *     loader_host OUT [DROP]
 *
 * When the PC says RUN, what is in the pretend flash is written to OUT and
 * the program ends. With DROP, every DROP-th answer is not sent, which the
 * app has to ride out by asking again. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "../loader/fr_loader.h"
#include "fr_layout.h"

static uint8_t flash[FR_APP_SPACE];
static long erases, programs;

static bool erase(void *ctx, uint32_t offset)
{
    (void)ctx;
    if (offset % FR_PAGE_BYTES != 0 || offset >= FR_APP_SPACE) {
        return false;
    }
    memset(flash + offset, 0xFF, FR_PAGE_BYTES);
    erases++;
    return true;
}

static bool program(void *ctx, uint32_t offset, const uint8_t *data, uint32_t len)
{
    (void)ctx;
    if ((offset & 1u) != 0 || (len & 1u) != 0 || offset >= FR_APP_SPACE || len > FR_APP_SPACE - offset) {
        return false;
    }
    memcpy(flash + offset, data, len);
    programs++;
    return true;
}

int main(int argc, char **argv)
{
    if (argc < 2) {
        fprintf(stderr, "usage: loader_host OUT [DROP]\n");
        return 2;
    }
    long drop = argc > 2 ? atol(argv[2]) : 0;
    const fr_loader_port_t port = {
        .limits = {FR_APP_BASE, FR_APP_SPACE, FR_RAM_BASE, FR_RAM_BASE + FR_RAM_BYTES},
        .page = FR_PAGE_BYTES,
        .flash = flash,
        .erase = erase,
        .program = program,
    };
    static fr_loader_t loader;
    char reply[FR_LOADER_REPLY_MAX];
    long answers = 0, dropped = 0;

    memset(flash, 0xFF, sizeof flash);
    fr_loader_init(&loader, &port, FR_LOADER_NO_FIRMWARE);
    for (int byte = getchar(); byte != EOF; byte = getchar()) {
        size_t len = fr_loader_byte(&loader, (uint8_t)byte, reply);
        if (len == 0) {
            continue;
        }
        answers++;
        if (drop > 0 && answers % drop == 0) {
            dropped++;
            continue;
        }
        fwrite(reply, 1, len, stdout);
        fflush(stdout);
        if (fr_loader_action(&loader) == FR_LOADER_START_FIRMWARE) {
            fr_image_info_t image;
            if (fr_image_check(flash, &port.limits, &image) != FR_IMAGE_OK) {
                fprintf(stderr, "loader_host: told to run firmware that does not check out\n");
                return 1;
            }
            FILE *out = fopen(argv[1], "wb");
            if (out == NULL || fwrite(flash, 1, image.length, out) != image.length || fclose(out) != 0) {
                fprintf(stderr, "loader_host: cannot write %s\n", argv[1]);
                return 1;
            }
            fprintf(stderr,
                    "loader_host: firmware %s, %u bytes, %ld lines taken, %ld refused, %ld answers not sent, "
                    "%ld pages erased, %ld writes\n",
                    image.version, (unsigned)image.length, (long)loader.lines_taken, (long)loader.lines_refused,
                    dropped, erases, programs);
            return 0;
        }
    }
    fprintf(stderr, "loader_host: the PC went away before it said RUN\n");
    return 1;
}
