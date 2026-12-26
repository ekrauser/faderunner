/* A firmware image, as a file and as it lies in flash, and the check that
 * says whether one is whole. Plain C with no hardware in it: the loader runs
 * it on the chip, the tests run it on the PC, and tools/fr_image.py and the
 * Windows app (Faderunner.Core/Loading) hold the same layout.
 *
 *   offset 0x00   the interrupt table: 48 words. The first is the stack's
 *                 start and the second is where the firmware begins.
 *   offset 0xC0   the header below, 32 bytes.
 *   ...           the program.
 *   last 4 bytes  CRC-32 of every byte before them.
 *
 * The CRC-32 is the common one (zlib, Ethernet): polynomial 0x04C11DB7
 * reflected, initial value and final inversion 0xFFFFFFFF. Every number in
 * the file is little-endian, as the chip stores them. */
#pragma once

#include <stddef.h>
#include <stdint.h>

#define FR_IMAGE_MAGIC 0x57465246u /* the bytes "FRFW" */

/* Which board an image is for: the assembled controller board, STM32F072
 * (docs/pcb.md). An image for anything else is refused. */
#define FR_IMAGE_BOARD_ID 0x00720001u

#define FR_IMAGE_HEADER_AT 0xC0u
#define FR_IMAGE_HEADER_BYTES 32u
#define FR_IMAGE_VERSION_BYTES 16u

/* The least an image can be: the table, the header, one instruction, the checksum. */
#define FR_IMAGE_MIN_BYTES (FR_IMAGE_HEADER_AT + FR_IMAGE_HEADER_BYTES + 4u + 4u)

/* The header as the firmware's own source places it (fr_header.c). The
 * linker cannot know the length, so the build leaves it 0 and
 * tools/fr_image.py writes it in before it adds the checksum. */
typedef struct {
    uint32_t magic;
    uint32_t board;
    uint32_t base;   /* the address the image is built to run at */
    uint32_t length; /* bytes in the whole image, the checksum at its end included */
    char version[FR_IMAGE_VERSION_BYTES]; /* what the firmware calls itself, zero-padded */
} fr_image_header_t;

/* What an image has to fit. */
typedef struct {
    uint32_t base;   /* where the firmware starts in flash */
    uint32_t space;  /* how many bytes it may take */
    uint32_t ram_lo; /* the stack's start has to lie in (ram_lo, ram_hi] */
    uint32_t ram_hi;
} fr_image_limits_t;

typedef enum {
    FR_IMAGE_OK = 0,
    FR_IMAGE_NONE,         /* no header: erased flash, or not a faderunner image */
    FR_IMAGE_WRONG_BOARD,  /* an image for another board */
    FR_IMAGE_WRONG_BASE,   /* built to run at another address */
    FR_IMAGE_BAD_LENGTH,   /* a length that cannot be right */
    FR_IMAGE_BAD_VECTORS,  /* a stack or a start address outside where they can be */
    FR_IMAGE_BAD_CRC,      /* the checksum does not match: an image that is not whole */
} fr_image_result_t;

typedef struct {
    uint32_t length;
    uint32_t stack; /* the first two words of the table */
    uint32_t entry;
    char version[FR_IMAGE_VERSION_BYTES + 1];
} fr_image_info_t;

/* A short word for each result, as the loader's protocol sends it. */
const char *fr_image_result_name(fr_image_result_t result);

uint32_t fr_crc32(uint32_t crc, const uint8_t *data, size_t len);

/* Checks the table and the header from the first `have` bytes of an image,
 * which have to reach the header's end. Nothing past the header is read.
 * info, if given, is filled in when the header has its magic. */
fr_image_result_t fr_image_check_header(const uint8_t *image, size_t have, const fr_image_limits_t *limits,
                                        fr_image_info_t *info);

/* The whole check: the header, then the checksum over the length the header
 * gives. image has to be readable for limits->space bytes. */
fr_image_result_t fr_image_check(const uint8_t *image, const fr_image_limits_t *limits, fr_image_info_t *info);
