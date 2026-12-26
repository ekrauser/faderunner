/* The loader's serial port on the TinyUSB stack: descriptors and the few
 * calls main.c needs. The firmware's usb.c with one port in place of two. */
#include "usb.h"

#include <string.h>

#include "chip.h"
#include "tusb.h"

/* ---- What the stack needs from the chip ------------------------------------------- */

void USB_IRQHandler(void)
{
    tud_int_handler(0);
}

uint32_t tusb_time_millis_api(void)
{
    return chip_millis();
}

/* ---- Descriptors ------------------------------------------------------------------ */

static const tusb_desc_device_t desc_device = {
    .bLength = sizeof(tusb_desc_device_t),
    .bDescriptorType = TUSB_DESC_DEVICE,
    .bcdUSB = 0x0200,
    /* A serial port announces itself through an interface association, as
     * the firmware's two do. Windows then files the port under interface 0
     * of this ID, which is where the app looks. */
    .bDeviceClass = TUSB_CLASS_MISC,
    .bDeviceSubClass = MISC_SUBCLASS_COMMON,
    .bDeviceProtocol = MISC_PROTOCOL_IAD,
    .bMaxPacketSize0 = CFG_TUD_ENDPOINT0_SIZE,
    .idVendor = LOADER_USB_VENDOR_ID,
    .idProduct = LOADER_USB_PRODUCT_ID,
    .bcdDevice = 0x0100,
    .iManufacturer = 1,
    .iProduct = 2,
    .iSerialNumber = 3,
    .bNumConfigurations = 1,
};

const uint8_t *tud_descriptor_device_cb(void)
{
    return (const uint8_t *)&desc_device;
}

enum { ITF_SERIAL = 0, ITF_SERIAL_DATA, ITF_COUNT };

#define EP_NOTIFY 0x81
#define EP_OUT 0x02
#define EP_IN 0x82

#define CONFIG_LEN (TUD_CONFIG_DESC_LEN + TUD_CDC_DESC_LEN)

/* Bus powered. The loader drives nothing, so 100 mA is plenty. */
static const uint8_t desc_configuration[] = {
    TUD_CONFIG_DESCRIPTOR(1, ITF_COUNT, 0, CONFIG_LEN, 0x00, 100),
    TUD_CDC_DESCRIPTOR(ITF_SERIAL, 4, EP_NOTIFY, 8, EP_OUT, EP_IN, 64),
};

const uint8_t *tud_descriptor_configuration_cb(uint8_t index)
{
    (void)index;
    return desc_configuration;
}

static const char *const strings[] = {
    NULL,                /* 0: language, built below */
    "faderunner",        /* 1: maker */
    "faderunner loader", /* 2: product */
    NULL,                /* 3: serial number, from the chip */
    "faderunner loader", /* 4: the serial port */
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
        chip_uid(uid);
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
    /* The PC has to see the firmware's device go before this one comes. */
    chip_usb_detach();
    uint32_t start = chip_millis();
    while (chip_millis() - start < 20u) {
    }

    const tusb_rhport_init_t init = {.role = TUSB_ROLE_DEVICE, .speed = TUSB_SPEED_AUTO};
    tusb_init(0, &init);
}

void usb_task(void)
{
    tud_task();
}

bool usb_serial_open(void)
{
    return tud_cdc_n_connected(0);
}

bool usb_serial_write(const char *text, size_t len)
{
    if (!tud_cdc_n_connected(0) || tud_cdc_n_write_available(0) < len) {
        return false;
    }
    tud_cdc_n_write(0, text, (uint32_t)len);
    tud_cdc_n_write_flush(0);
    return true;
}

bool usb_serial_sent(void)
{
    return tud_cdc_n_write_available(0) == CFG_TUD_CDC_TX_BUFSIZE;
}

int usb_serial_read(void)
{
    return tud_cdc_n_available(0) ? (int)tud_cdc_n_read_char(0) : -1;
}
