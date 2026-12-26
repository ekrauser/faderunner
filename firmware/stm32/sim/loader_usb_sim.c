/* Stands in for loader/usb.c in the emulator build (make sim). Renode has no
 * model of this chip's USB, so the loader's serial port goes out of a UART,
 * which it does model: USART3. Never for the board. This file leaves the
 * pins alone, so even this build would not drive them. */
#include "usb.h"

#include "stm32f0xx.h"

void usb_start(void)
{
    RCC->APB1ENR |= RCC_APB1ENR_USART3EN;
    (void)RCC->APB1ENR;
    USART3->BRR = 48000000u / 115200u;
    USART3->CR1 = USART_CR1_TE | USART_CR1_RE | USART_CR1_UE;
}

void usb_task(void)
{
}

/* Always open here: nothing in the emulator opens or closes it. */
bool usb_serial_open(void)
{
    return true;
}

/* The emulated port takes a byte at once, so this does not wait. */
bool usb_serial_write(const char *text, size_t len)
{
    for (size_t i = 0; i < len; i++) {
        USART3->TDR = (uint8_t)text[i];
    }
    return true;
}

bool usb_serial_sent(void)
{
    return true;
}

int usb_serial_read(void)
{
    return (USART3->ISR & USART_ISR_RXNE) ? (int)(USART3->RDR & 0xFFu) : -1;
}
