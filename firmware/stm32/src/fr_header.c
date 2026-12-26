/* The firmware image's header (fr_image.h). The linker script places it
 * straight after the interrupt table, which is where the loader and the
 * tools look for it. The length is not known until the program is linked:
 * tools/fr_image.py writes it in and puts the checksum on the end. */
#include "fr_image.h"
#include "fr_layout.h"
#include "fr_version.h"

_Static_assert(sizeof(fr_image_header_t) == FR_IMAGE_HEADER_BYTES, "the header is not the size the loader reads");
_Static_assert(sizeof FR_VERSION <= FR_IMAGE_VERSION_BYTES + 1, "the version does not fit the header");
_Static_assert(FR_IMAGE_HEADER_AT == FR_VECTORS_BYTES, "the header does not follow the interrupt table");

const fr_image_header_t fr_image_header __attribute__((section(".fr_header"), used)) = {
    .magic = FR_IMAGE_MAGIC,
    .board = FR_IMAGE_BOARD_ID,
    .base = FR_APP_BASE,
    .length = 0,
    .version = FR_VERSION,
};
