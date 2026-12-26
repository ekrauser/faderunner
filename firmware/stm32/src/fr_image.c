/* The check that says whether a firmware image is whole: fr_image.h. */
#include "fr_image.h"

#include <stdbool.h>
#include <string.h>

/* One table entry per byte value, worked out the first time it is needed:
 * 1 KB of RAM, which the loader has to spare, in place of 1 KB of its 16 KB
 * of flash. With it the loader checks 110 KB in about 0.2 s at the 8 MHz the
 * chip starts at (estimate: 13 clock cycles a byte, not measured). */
static uint32_t crc_table[256];
static bool crc_table_built;

static void crc_table_build(void)
{
    for (uint32_t i = 0; i < 256; i++) {
        uint32_t c = i;
        for (int bit = 0; bit < 8; bit++) {
            c = (c & 1u) ? (c >> 1) ^ 0xEDB88320u : c >> 1;
        }
        crc_table[i] = c;
    }
    crc_table_built = true;
}

/* Start with crc 0; give the result back in to go on with more bytes. */
uint32_t fr_crc32(uint32_t crc, const uint8_t *data, size_t len)
{
    if (!crc_table_built) {
        crc_table_build();
    }
    crc = ~crc;
    for (size_t i = 0; i < len; i++) {
        crc = crc_table[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
    }
    return ~crc;
}

static uint32_t le32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

const char *fr_image_result_name(fr_image_result_t result)
{
    switch (result) {
    case FR_IMAGE_OK:
        return "OK";
    case FR_IMAGE_NONE:
        return "NONE";
    case FR_IMAGE_WRONG_BOARD:
        return "BOARD";
    case FR_IMAGE_WRONG_BASE:
        return "BASE";
    case FR_IMAGE_BAD_LENGTH:
        return "LENGTH";
    case FR_IMAGE_BAD_VECTORS:
        return "VECTORS";
    default:
        return "CRC";
    }
}

fr_image_result_t fr_image_check_header(const uint8_t *image, size_t have, const fr_image_limits_t *limits,
                                        fr_image_info_t *info)
{
    const uint8_t *header = image + FR_IMAGE_HEADER_AT;

    if (info != NULL) {
        memset(info, 0, sizeof *info);
    }
    if (have < FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES || le32(header) != FR_IMAGE_MAGIC) {
        return FR_IMAGE_NONE;
    }
    uint32_t length = le32(header + 12);
    uint32_t stack = le32(image);
    uint32_t entry = le32(image + 4);
    if (info != NULL) {
        info->length = length;
        info->stack = stack;
        info->entry = entry;
        /* The text ends at its first zero or at anything that is not
         * printable: it is shown to a person and sent on a text line. */
        for (size_t i = 0; i < FR_IMAGE_VERSION_BYTES; i++) {
            char c = (char)header[16 + i];
            if (c < 0x21 || c > 0x7E || c == ',' || c == '*') {
                break;
            }
            info->version[i] = c;
        }
    }
    if (le32(header + 4) != FR_IMAGE_BOARD_ID) {
        return FR_IMAGE_WRONG_BOARD;
    }
    if (le32(header + 8) != limits->base) {
        return FR_IMAGE_WRONG_BASE;
    }
    if (length < FR_IMAGE_MIN_BYTES || length > limits->space || (length & 3u) != 0) {
        return FR_IMAGE_BAD_LENGTH;
    }
    /* The stack starts inside RAM, on a word. The firmware starts at an odd
     * address, which is how this processor marks its kind of code, inside
     * the image and past the header. */
    uint32_t first = limits->base + FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES;
    uint32_t last = limits->base + length - 4u;
    if (stack <= limits->ram_lo || stack > limits->ram_hi || (stack & 3u) != 0) {
        return FR_IMAGE_BAD_VECTORS;
    }
    if ((entry & 1u) == 0 || entry < first || entry >= last) {
        return FR_IMAGE_BAD_VECTORS;
    }
    return FR_IMAGE_OK;
}

fr_image_result_t fr_image_check(const uint8_t *image, const fr_image_limits_t *limits, fr_image_info_t *info)
{
    fr_image_info_t mine;
    if (info == NULL) {
        info = &mine;
    }
    fr_image_result_t result = fr_image_check_header(image, limits->space, limits, info);
    if (result != FR_IMAGE_OK) {
        return result;
    }
    uint32_t body = info->length - 4u;
    return fr_crc32(0, image, body) == le32(image + body) ? FR_IMAGE_OK : FR_IMAGE_BAD_CRC;
}
