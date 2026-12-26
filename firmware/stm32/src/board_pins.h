/* The board's output pins that have to be off whenever nothing is in charge
 * of them: the boost enable, the ten motor driver inputs, the five button
 * LEDs, and the two status LEDs (docs/pcb.md, "Pin table"). The firmware
 * (board.c) and the loader (loader/chip.c) both start by driving them low,
 * from this one list. Only those two files include this. */
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "stm32f0xx.h"

typedef struct {
    GPIO_TypeDef *port;
    uint8_t pin;
} pin_t;

/* DRV8870 inputs, IN1 then IN2, faders 1 to 4 then the master. Low on both
 * for 1 ms puts a driver to sleep. */
static const pin_t motor_pins[10] = {
    {GPIOC, 6}, {GPIOC, 7},  /* fader 1 */
    {GPIOC, 8}, {GPIOC, 9},  /* fader 2 */
    {GPIOA, 8}, {GPIOA, 10}, /* fader 3 */
    {GPIOB, 14}, {GPIOB, 15}, /* fader 4 */
    {GPIOB, 8}, {GPIOB, 9},  /* master */
};

/* Button LED switches, high is lit. */
static const pin_t button_led_pins[5] = {
    {GPIOB, 12}, {GPIOA, 6}, {GPIOA, 7}, {GPIOB, 10}, {GPIOA, 9},
};

static const pin_t boost_en_pin = {GPIOB, 11};
static const pin_t led_link_pin = {GPIOF, 0};
static const pin_t led_fault_pin = {GPIOF, 1};

enum { MODE_INPUT = 0, MODE_OUTPUT = 1, MODE_ALTERNATE = 2, MODE_ANALOG = 3 };

static inline void pin_mode(pin_t p, uint32_t mode)
{
    p.port->MODER = (p.port->MODER & ~(3u << (p.pin * 2))) | (mode << (p.pin * 2));
}

static inline void pin_write(pin_t p, bool high)
{
    p.port->BSRR = high ? (1u << p.pin) : (1u << (p.pin + 16));
}

/* Push-pull output, starting low. The level is set before the pin is driven. */
static inline void pin_output_low(pin_t p)
{
    pin_write(p, false);
    p.port->OTYPER &= ~(1u << p.pin);
    pin_mode(p, MODE_OUTPUT);
}

/* Boost off, every driver input low, every LED dark. */
static inline void pins_outputs_off(void)
{
    RCC->AHBENR |= RCC_AHBENR_GPIOAEN | RCC_AHBENR_GPIOBEN | RCC_AHBENR_GPIOCEN | RCC_AHBENR_GPIODEN |
                   RCC_AHBENR_GPIOFEN;
    (void)RCC->AHBENR; /* the clock needs two cycles before the ports answer */

    pin_output_low(boost_en_pin);
    for (unsigned i = 0; i < 10; i++) {
        pin_output_low(motor_pins[i]);
    }
    for (unsigned i = 0; i < 5; i++) {
        pin_output_low(button_led_pins[i]);
    }
    pin_output_low(led_link_pin);
    pin_output_low(led_fault_pin);
}
