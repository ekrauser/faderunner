/* What the firmware calls itself: sent to the app in the handshake, where it
 * may be 16 bytes at most, printed on the console, and written into the
 * image's header, which is where the loader and `make flash` read it. */
#pragma once

#define FR_VERSION "0.4.3"
