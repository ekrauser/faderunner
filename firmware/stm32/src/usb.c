/* Two USB serial ports and a MIDI port on the TinyUSB stack: descriptors and
 * the few calls the rest of the firmware needs. */
#include "usb.h"

#include <string.h>

#include "board.h"
#include "tusb.h"

/* ---- What the stack needs from the board ------------------------------------------ */

void USB_IRQHandler(void)
{
    tud_int_handler(0);
}

uint32_t tusb_time_millis_api(void)
{
    return board_millis();
}

/* ---- Descriptors ------------------------------------------------------------------ */

static const tusb_desc_device_t desc_device = {
    .bLength = sizeof(tusb_desc_device_t),
    .bDescriptorType = TUSB_DESC_DEVICE,
    .bcdUSB = 0x0200,
    /* A serial port announces itself through an interface association. */
    .bDeviceClass = TUSB_CLASS_MISC,
    .bDeviceSubClass = MISC_SUBCLASS_COMMON,
    .bDeviceProtocol = MISC_PROTOCOL_IAD,
    .bMaxPacketSize0 = CFG_TUD_ENDPOINT0_SIZE,
    .idVendor = USB_VENDOR_ID,
    .idProduct = USB_PRODUCT_ID,
    /* 0x0001 was the bring-up firmware with one serial port. Raised with the
     * second port, and again with the MIDI port, so that a PC which remembers
     * the old layout looks again. */
    .bcdDevice = 0x0003,
    .iManufacturer = 1,
    .iProduct = 2,
    .iSerialNumber = 3,
    .bNumConfigurations = 1,
};

const uint8_t *tud_descriptor_device_cb(void)
{
    return (const uint8_t *)&desc_device;
}

_Static_assert(CFG_TUD_CDC == USB_PORT_COUNT, "tusb_config.h and usb.h disagree on the number of serial ports");

/* A serial port is two USB interfaces, and so is a MIDI port. The order here
 * is usb_port_t's order: the stack numbers its serial ports as it meets them
 * in this descriptor. MIDI goes last: the Windows app finds the app's port as
 * interface 0 and the console as interface 2. */
enum { ITF_APP = 0, ITF_APP_DATA, ITF_CONSOLE, ITF_CONSOLE_DATA, ITF_MIDI, ITF_MIDI_STREAM, ITF_COUNT };

#define EP_APP_NOTIFY 0x81
#define EP_APP_OUT 0x02
#define EP_APP_IN 0x82
#define EP_CONSOLE_NOTIFY 0x83
#define EP_CONSOLE_OUT 0x04
#define EP_CONSOLE_IN 0x84
#define EP_MIDI_OUT 0x05
#define EP_MIDI_IN 0x85

/* An interface association for the MIDI port. TinyUSB's MIDI descriptor has
 * none, and Windows needs one here: with any of them in a device, it no
 * longer groups audio interfaces by itself (Microsoft, "Overview of
 * enumeration of interface collections on USB composite devices"). The class,
 * subclass and protocol are those of the first interface, as Microsoft asks
 * ("USB interface association descriptor"). */
#define MIDI_IAD_LEN 8
#define MIDI_IAD(_itf, _stridx) \
    MIDI_IAD_LEN, TUSB_DESC_INTERFACE_ASSOCIATION, _itf, 2, TUSB_CLASS_AUDIO, AUDIO_SUBCLASS_CONTROL, \
        AUDIO_FUNC_PROTOCOL_CODE_UNDEF, _stridx

#define CONFIG_LEN (TUD_CONFIG_DESC_LEN + USB_PORT_COUNT * TUD_CDC_DESC_LEN + MIDI_IAD_LEN + TUD_MIDI_DESC_LEN)

/* What the endpoints take of the chip's 1024 bytes of packet memory, as
 * TinyUSB hands it out: the buffer table, two buffers for endpoint 0, 8 + 64
 * + 64 for a serial port and 64 + 64 for the MIDI port. ST gives a USB device
 * all 1024 only while CAN is not in use (RM0091), and it is not here. */
#define PACKET_MEMORY (64 + 2 * CFG_TUD_ENDPOINT0_SIZE + USB_PORT_COUNT * (8 + 64 + 64) + 2 * 64)
_Static_assert(PACKET_MEMORY <= 1024, "more endpoint buffers than the chip has packet memory");

/* Bus powered, 500 mA: the most a configuration can state. What the board may
 * really draw is what the port offers on the CC pins. */
static const uint8_t desc_configuration[] = {
    TUD_CONFIG_DESCRIPTOR(1, ITF_COUNT, 0, CONFIG_LEN, 0x00, 500),
    TUD_CDC_DESCRIPTOR(ITF_APP, 4, EP_APP_NOTIFY, 8, EP_APP_OUT, EP_APP_IN, 64),
    TUD_CDC_DESCRIPTOR(ITF_CONSOLE, 5, EP_CONSOLE_NOTIFY, 8, EP_CONSOLE_OUT, EP_CONSOLE_IN, 64),
    MIDI_IAD(ITF_MIDI, 2),
    TUD_MIDI_DESCRIPTOR(ITF_MIDI, 2, EP_MIDI_OUT, EP_MIDI_IN, 64),
};
_Static_assert(sizeof desc_configuration == CONFIG_LEN, "the configuration's length is not what it says");

const uint8_t *tud_descriptor_configuration_cb(uint8_t index)
{
    (void)index;
    return desc_configuration;
}

static const char *const strings[] = {
    NULL,                        /* 0: language, built below */
    "faderunner",                /* 1: maker */
    "faderunner",                /* 2: product, and the MIDI port */
    NULL,                        /* 3: serial number, from the chip */
    "faderunner app link",       /* 4: the app's serial port */
    "faderunner console",        /* 5: the console's */
};

static uint16_t desc_string[32 + 1];

const uint16_t *tud_descriptor_string_cb(uint8_t index, uint16_t langid)
{
    (void)langid;
    size_t count = 0;
    const size_t max = sizeof desc_string / sizeof desc_string[0] - 1;

    if (index == 0) {
        desc_string[1] = 0x0409; /* English */
        count = 1;
    } else if (index == 3) {
        static const char hex[] = "0123456789ABCDEF";
        uint32_t uid[3];
        board_uid(uid);
        for (unsigned word = 0; word < 3; word++) {
            for (int shift = 28; shift >= 0; shift -= 4) {
                desc_string[1 + count++] = (uint16_t)hex[(uid[word] >> shift) & 0xFu];
            }
        }
    } else if (index < sizeof strings / sizeof strings[0]) {
        const char *text = strings[index];
        count = strlen(text);
        if (count > max) {
            count = max;
        }
        for (size_t i = 0; i < count; i++) {
            desc_string[1 + i] = (uint16_t)(unsigned char)text[i];
        }
    } else {
        return NULL;
    }

    desc_string[0] = (uint16_t)((TUSB_DESC_STRING << 8) | (2 * count + 2));
    return desc_string;
}

/* ---- The serial port -------------------------------------------------------------- */

void usb_start(void)
{
    /* After a reset with the cable in, the PC may still think the device it
     * knew is there. Let go of the line long enough for it to notice. */
    board_usb_detach();
    board_delay_ms(20);

    const tusb_rhport_init_t init = {.role = TUSB_ROLE_DEVICE, .speed = TUSB_SPEED_AUTO};
    tusb_init(0, &init);
}

void usb_task(void)
{
    tud_task();
}

bool usb_serial_open(usb_port_t port)
{
    return tud_cdc_n_connected((uint8_t)port);
}

bool usb_serial_write(usb_port_t port, const char *text, size_t len)
{
    uint8_t itf = (uint8_t)port;
    if (!tud_cdc_n_connected(itf) || tud_cdc_n_write_available(itf) < len) {
        return false;
    }
    tud_cdc_n_write(itf, text, (uint32_t)len);
    tud_cdc_n_write_flush(itf);
    return true;
}

int usb_serial_read(usb_port_t port)
{
    uint8_t itf = (uint8_t)port;
    return tud_cdc_n_available(itf) ? (int)tud_cdc_n_read_char(itf) : -1;
}

void usb_serial_discard(usb_port_t port)
{
    tud_cdc_n_write_clear((uint8_t)port);
}

size_t usb_serial_room(usb_port_t port)
{
    return usb_serial_open(port) ? tud_cdc_n_write_available((uint8_t)port) : 0;
}

/* ---- The MIDI port ---------------------------------------------------------------- */

bool usb_midi_ready(void)
{
    return tud_midi_mounted();
}

size_t usb_midi_write(const uint8_t *bytes, size_t len)
{
    return tud_midi_mounted() ? tud_midi_stream_write(0, bytes, (uint32_t)len) : 0;
}

size_t usb_midi_read(uint8_t *bytes, size_t max)
{
    /* The stack's plain read stops at a packet of a reserved kind and says
     * that it read nothing, losing what it had. This one steps over it. */
    uint8_t cable;
    return max != 0 ? tud_midi_demux_stream_read(&cable, bytes, (uint32_t)max) : 0;
}
