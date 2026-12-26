/* The faderunner loader (docs/loader.md): the first 16 KB of flash, and the
 * first thing to run after every reset.
 *
 * In its first instructions it decides (src/fr_boot.h) and, as a rule,
 * starts the firmware: it checks the firmware's checksum, touches nothing,
 * and jumps. It stays only when the firmware asked it to ("loader" on the
 * console), when what is in flash does not check out, which is what a load
 * that was cut off leaves behind, or when the firmware's watchdog has ended
 * three starts in a row.
 *
 * When it stays it is a USB serial port that takes new firmware
 * (fr_loader.c). The boost enable, the motor driver inputs and the button
 * LEDs are driven low before anything else and are not written again. It
 * never writes its own pages or the settings page. The way out is a reset
 * of the chip, so the firmware always starts on a chip as a reset leaves it. */
#include <stdbool.h>
#include <stdint.h>

#include "chip.h"
#include "fr_boot.h"
#include "fr_image.h"
#include "fr_layout.h"
#include "fr_loader.h"
#include "usb.h"

static const fr_loader_port_t port = {
    .limits = {
        .base = FR_APP_BASE,
        .space = FR_APP_SPACE,
        .ram_lo = FR_RAM_BASE,
        .ram_hi = FR_KEPT_AT, /* a stack that started above this would write over the kept words */
    },
    .page = FR_PAGE_BYTES,
    .flash = (const uint8_t *)FR_APP_BASE,
    .erase = chip_flash_erase,
    .program = chip_flash_program,
};

static fr_loader_t loader;

static void wait_ms(uint32_t ms)
{
    uint32_t start = chip_millis();
    while (chip_millis() - start < ms) {
        usb_task();
    }
}

/* The two status LEDs take turns: that is the loader. Faster while a load
 * is under way. No firmware state lights them like this. */
static void leds(void)
{
    uint32_t period = fr_loader_loading(&loader) ? 100u : 400u;
    bool phase = (chip_millis() / period) % 2u != 0;
    chip_led_link(phase);
    chip_led_fault(!phase);
}

/* An answer goes out whole or not at all. The PC asks again when none comes. */
static void answer(const char *text, size_t len)
{
    uint32_t start = chip_millis();
    while (!usb_serial_write(text, len)) {
        if (!usb_serial_open() || chip_millis() - start > 250u) {
            return;
        }
        usb_task();
    }
}

/* Out of the loader: the word says what the next start is to do. The
 * answer gets a moment to reach the PC first, because the reset cuts USB off. */
static void leave(uint32_t word) __attribute__((noreturn));
static void leave(uint32_t word)
{
    uint32_t start = chip_millis();
    while (chip_millis() - start < 200u && !usb_serial_sent()) {
        usb_task();
    }
    wait_ms(20);
    chip_usb_detach();
    wait_ms(10);
    *chip_kept_word() = word;
    chip_reset();
}

static void stay(fr_loader_why_t why) __attribute__((noreturn));
static void stay(fr_loader_why_t why)
{
    if (!chip_init()) {
        /* No 48 MHz clock, so no USB: nothing can be loaded. FAULT blinks
         * fast. Unplug and plug in again; if that does not help, the chip's
         * own loader (BOOT held through a RESET) is the way in. */
        for (;;) {
            chip_led_fault((chip_millis() / 100u) % 2u != 0);
        }
    }
    fr_loader_init(&loader, &port, why);
    usb_start();

    bool open = false;
    for (;;) {
        usb_task();
        leds();

        bool now_open = usb_serial_open();
        if (now_open != open) {
            open = now_open;
            fr_loader_line_reset(&loader); /* half a line from the last program is not for the next */
        }

        /* A few bytes a pass, so that USB is looked after between them. A
         * byte that ends a DATA line takes as long as its erase and write. */
        for (int taken = 0; taken < 64; taken++) {
            int byte = usb_serial_read();
            if (byte < 0) {
                break;
            }
            char reply[FR_LOADER_REPLY_MAX];
            size_t len = fr_loader_byte(&loader, (uint8_t)byte, reply);
            if (len != 0) {
                answer(reply, len);
            }
            switch (fr_loader_action(&loader)) {
            case FR_LOADER_START_FIRMWARE:
                leave(FR_BOOT_LEFT_LOADER);
            case FR_LOADER_START_CHIP_LOADER:
                leave(FR_BOOT_REQUEST_CHIP);
            default:
                break;
            }
        }
    }
}

int main(void)
{
    chip_start_t start;
    chip_start_read(&start);

    switch (fr_boot_decide(chip_kept_word(), start.software_reset, start.any_reset, start.chip_loader_mapped)) {
    case FR_BOOT_ENTER_CHIP:
        chip_start_chip_loader();
    case FR_BOOT_RESET:
        chip_reset();
    case FR_BOOT_STAY:
        stay(FR_LOADER_ASKED);
    default:
        break;
    }

    /* Firmware that hangs at its start is reset by its own watchdog and
     * would be started again for ever. After the third such start in a row
     * the loader keeps the chip, so that there is a way to load another. */
    if (fr_boot_struck_out(chip_kept_strikes(), start.watchdog_reset)) {
        stay(FR_LOADER_FIRMWARE_HUNG);
    }

    /* The usual start. The checksum covers every byte of the firmware, so
     * one that was half loaded, or half erased, is not started. */
    fr_image_info_t image;
    if (fr_image_check(port.flash, &port.limits, &image) == FR_IMAGE_OK) {
        chip_start_firmware(image.stack, image.entry);
    }
    stay(FR_LOADER_NO_FIRMWARE);
}
