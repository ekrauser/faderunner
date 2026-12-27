/* Stands in for usb.c in the emulator build (make sim). Renode has no model
 * of this chip's USB, so each of the two serial ports goes out of a UART,
 * which it does model: the console on USART1 and the app's port on USART2.
 * The MIDI port's bytes go through USART4 (USART3 is the loader's port).
 * Never for the board: those UARTs' pins there are the master's button LED, a
 * motor driver input, two touch pins and two buttons. This file leaves the pins alone, so
 * even this build would not drive them. */
#include "usb.h"

#include "stm32f0xx.h"

static USART_TypeDef *uart_of(usb_port_t port)
{
    return port == USB_PORT_APP ? USART2 : USART1;
}

void usb_start(void)
{
    RCC->APB2ENR |= RCC_APB2ENR_USART1EN;
    RCC->APB1ENR |= RCC_APB1ENR_USART2EN | RCC_APB1ENR_USART4EN;
    (void)RCC->APB1ENR;
    for (int port = 0; port < USB_PORT_COUNT; port++) {
        USART_TypeDef *uart = uart_of((usb_port_t)port);
        uart->BRR = 48000000u / 115200u;
        uart->CR1 = USART_CR1_TE | USART_CR1_RE | USART_CR1_UE;
    }
    USART4->BRR = 48000000u / 115200u;
    USART4->CR1 = USART_CR1_TE | USART_CR1_RE | USART_CR1_UE;
}

void usb_task(void)
{
}

/* Both are always open here: nothing in the emulator opens or closes them. */
bool usb_serial_open(usb_port_t port)
{
    (void)port;
    return true;
}

/* The emulated port takes a byte at once, so this does not wait. */
bool usb_serial_write(usb_port_t port, const char *text, size_t len)
{
    USART_TypeDef *uart = uart_of(port);
    for (size_t i = 0; i < len; i++) {
        uart->TDR = (uint8_t)text[i];
    }
    return true;
}

int usb_serial_read(usb_port_t port)
{
    USART_TypeDef *uart = uart_of(port);
    return (uart->ISR & USART_ISR_RXNE) ? (int)(uart->RDR & 0xFFu) : -1;
}

/* Nothing waits here: a byte written has gone. */
void usb_serial_discard(usb_port_t port)
{
    (void)port;
}

size_t usb_serial_room(usb_port_t port)
{
    (void)port;
    return USB_SERIAL_BUFFER;
}

bool usb_midi_ready(void)
{
    return true;
}

size_t usb_midi_write(const uint8_t *bytes, size_t len)
{
    for (size_t i = 0; i < len; i++) {
        USART4->TDR = bytes[i];
    }
    return len;
}

size_t usb_midi_read(uint8_t *bytes, size_t max)
{
    size_t n = 0;
    while (n < max && (USART4->ISR & USART_ISR_RXNE)) {
        bytes[n++] = (uint8_t)USART4->RDR;
    }
    return n;
}
