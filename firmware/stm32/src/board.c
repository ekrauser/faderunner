/* The assembled board's hardware layer: docs/pcb.md, "Pin table". STM32F072RBT6.
 *
 * Register use follows ST's reference manual RM0091 and the datasheet. Every
 * wait on a status flag gives up after a bounded number of tries, so a part
 * that does not answer is reported and never hangs the loop that holds the
 * boost enable.
 *
 * Written without the board, and running on it since 2026-12-21
 * (docs/firmware.md, "On the board"). */
#include "board.h"

#include <string.h>

#include "board_pins.h"
#include "fr_boot.h"
#include "fr_layout.h"
#include "fr_touch_gate.h"
#include "fr_scale.h"
#include "stm32f0xx.h"

/* ---- Pins ------------------------------------------------------------------------- */

/* The outputs that have to be off when nothing drives them are listed in
 * board_pins.h, which the loader shares. The motor pins are plain outputs
 * held low until board_control_start hands them to the timers. */

/* Mute buttons, low is pressed. The board has the pull-ups. */
static const pin_t button_pins[BOARD_CHANNELS] = {
    {GPIOA, 15}, {GPIOC, 10}, {GPIOC, 11}, {GPIOC, 12}, {GPIOD, 2},
};

static void pin_alternate(pin_t p, uint32_t function, bool open_drain)
{
    volatile uint32_t *afr = &p.port->AFR[p.pin >> 3];
    uint32_t shift = (p.pin & 7u) * 4;
    *afr = (*afr & ~(0xFu << shift)) | (function << shift);
    if (open_drain) {
        p.port->OTYPER |= 1u << p.pin;
    } else {
        p.port->OTYPER &= ~(1u << p.pin);
    }
    pin_mode(p, MODE_ALTERNATE);
}

/* A try is about ten clock cycles. WAIT_TRIES is 4 ms at 48 MHz and 25 ms at
 * 8 MHz: far longer than any flag here takes, far shorter than the watchdog. */
#define WAIT_TRIES 20000u

static bool wait_for(volatile uint32_t *reg, uint32_t mask, uint32_t value, uint32_t tries)
{
    while (tries--) {
        if ((*reg & mask) == value) {
            return true;
        }
    }
    return false;
}

static void pins_safe(void)
{
    pins_outputs_off();

    /* Buttons stay as they are at reset: inputs, no pull. So do the display
     * pins (PB13, PB3 to PB7), which the board pulls up; nothing drives a
     * display yet. PA13 and PA14 stay the debug port. */

    /* Analog: the five wipers and the CC reading on PC0 to PC5, the current
     * limit output on PA4, the barrel reading on PA5, and the three spare pins. */
    for (uint8_t pin = 0; pin <= 5; pin++) {
        pin_mode((pin_t){GPIOC, pin}, MODE_ANALOG);
    }
    pin_mode((pin_t){GPIOA, 4}, MODE_ANALOG);
    pin_mode((pin_t){GPIOA, 5}, MODE_ANALOG);
    for (uint8_t pin = 13; pin <= 15; pin++) {
        pin_mode((pin_t){GPIOC, pin}, MODE_ANALOG);
    }
}

/* ---- Clock and tick --------------------------------------------------------------- */

uint32_t SystemCoreClock = 8000000u;

/* ---- The loader, and where the interrupt table is ----------------------------------- */

/* One word of RAM that survives a reset, at an address the loader knows
 * too: neither program's start-up code touches it. fr_boot.h says what it
 * holds. */
#define BOOT_WORD ((uint32_t *)FR_KEPT_AT)

/* The loader acts on the word in the chip's first instructions after the
 * reset, with every peripheral as a reset leaves it. The reset lets go of
 * every pin, so the boost goes off with it. */
void board_enter_loader(void)
{
    *BOOT_WORD = FR_BOOT_REQUEST_STAY;
    NVIC_SystemReset();
}

void board_enter_chip_loader(void)
{
    *BOOT_WORD = FR_BOOT_REQUEST_CHIP;
    NVIC_SystemReset();
}

void board_firmware_well(void)
{
    fr_boot_well((uint32_t *)FR_KEPT_STRIKES_AT);
}

extern const uint32_t g_pfnVectors[]; /* this program's interrupt table, in the start-up file */

/* Called by the start-up code before memory is set up, so it may touch
 * registers and the start of RAM, and nothing else.
 *
 * The firmware does not start at the beginning of flash: the loader is
 * there. This processor always reads its interrupt table from address 0 and
 * cannot be told otherwise (RM0091, 2.5), and at address 0 the chip shows
 * the beginning of flash, so an interrupt would run the loader's handler.
 * ST's way round it (AN4065 Rev 1, section 5) is taken here: copy the
 * firmware's own table to the start of RAM, which the linker script keeps
 * free, and have the chip show RAM at address 0. A reset undoes it, and the
 * loader, which runs first after every reset, is back on its own table. */
void SystemInit(void)
{
    uint32_t *table = (uint32_t *)FR_RAM_BASE;
    for (unsigned i = 0; i < FR_VECTORS_BYTES / 4u; i++) {
        table[i] = g_pfnVectors[i];
    }
    RCC->APB2ENR |= RCC_APB2ENR_SYSCFGCOMPEN;
    (void)RCC->APB2ENR;
    SYSCFG->CFGR1 |= SYSCFG_CFGR1_MEM_MODE; /* both bits: RAM at address 0 */
}

static volatile uint32_t tick_ms;
static volatile uint32_t control_ticks;
static volatile uint32_t control_longest; /* clock counts */
static volatile bool control_on;

static void control_run(void); /* further down: the readings, the program's tick, the pins */

/* The 1 ms tick. It is the control interrupt as well: 48,000 clock counts to
 * the motor timers' 2,000, so it lands on the same point of a PWM period
 * unless one of the two interrupts above it is in the way: the button LEDs'
 * dimming, a few microseconds, and USB, tens. Nothing else delays the power
 * rules or a motor's cut. */
void SysTick_Handler(void)
{
    /* The tick's own counter, which counts down, read on the way in and on
     * the way out: how long the work took, without how long it was kept
     * waiting. A write to flash can keep it waiting for 40 ms. */
    uint32_t start = SysTick->VAL;

    tick_ms++;
    if (control_on) {
        control_run();
        uint32_t end = SysTick->VAL;
        uint32_t period = SysTick->LOAD + 1u;
        uint32_t spent = start >= end ? start - end : start + period - end;
        if (start >= end && (SCB->ICSR & SCB_ICSR_PENDSTSET_Msk)) {
            spent += period; /* the counter went all the way round: over a millisecond */
        }
        if (spent > control_longest) {
            control_longest = spent;
        }
    }
}

uint32_t board_control_longest_us(void)
{
    uint32_t key = board_lock();
    uint32_t counts = control_longest;
    control_longest = 0;
    board_unlock(key);
    return counts / (SystemCoreClock / 1000000u);
}

uint32_t board_millis(void)
{
    return tick_ms;
}

/* The watchdog is fed only as the tick moves, so a tick that has stopped
 * ends in a reset and not in a wait that never finishes. */
void board_delay_ms(uint32_t ms)
{
    uint32_t start = tick_ms;
    uint32_t seen = start;
    while (tick_ms - start < ms) {
        uint32_t now = tick_ms;
        if (now != seen) {
            seen = now;
            board_watchdog_feed();
        }
    }
}

/* 48 MHz from the chip's own oscillator, trimmed against the PC's USB frames,
 * which is what lets the board do without a crystal. */
static bool clock_init(void)
{
    FLASH->ACR = FLASH_ACR_PRFTBE | FLASH_ACR_LATENCY; /* one wait state above 24 MHz */

    RCC->CR2 |= RCC_CR2_HSI48ON;
    if (!wait_for(&RCC->CR2, RCC_CR2_HSI48RDY, RCC_CR2_HSI48RDY, WAIT_TRIES)) {
        return false;
    }
    RCC->CFGR = (RCC->CFGR & ~RCC_CFGR_SW) | RCC_CFGR_SW_HSI48;
    if (!wait_for(&RCC->CFGR, RCC_CFGR_SWS, RCC_CFGR_SWS_HSI48, WAIT_TRIES)) {
        return false;
    }
    SystemCoreClock = 48000000u;

    RCC->CFGR3 &= ~RCC_CFGR3_USBSW; /* USB runs from the same oscillator */
    RCC->APB1ENR |= RCC_APB1ENR_CRSEN | RCC_APB1ENR_USBEN;
    (void)RCC->APB1ENR;
    /* The trimmer's reset settings already select USB start-of-frame, 1 kHz. */
    CRS->CR |= CRS_CR_AUTOTRIMEN | CRS_CR_CEN;
    return true;
}

void board_usb_detach(void)
{
    USB->BCDR &= (uint16_t)~USB_BCDR_DPPU;
}

/* ---- Reset cause, serial number, watchdog ----------------------------------------- */

static uint8_t reset_cause;

static void reset_cause_read(void)
{
    uint32_t csr = RCC->CSR;
    RCC->CSR = csr | RCC_CSR_RMVF;
    fr_boot_left_t left = fr_boot_left(BOOT_WORD);
    if (left == FR_BOOT_LEFT_OURS) {
        reset_cause = BOARD_RESET_LOADER;
    } else if (left == FR_BOOT_LEFT_CHIPS) {
        /* Whatever reset ended the stay in the chip's loader. */
        reset_cause = BOARD_RESET_CHIP_LOADER;
    } else if (csr & (RCC_CSR_IWDGRSTF | RCC_CSR_WWDGRSTF)) {
        reset_cause = BOARD_RESET_WATCHDOG;
    } else if (csr & RCC_CSR_SFTRSTF) {
        reset_cause = BOARD_RESET_SOFTWARE;
    } else if (csr & RCC_CSR_PORRSTF) {
        reset_cause = BOARD_RESET_POWER_ON; /* the pin flag is set as well on power-up */
    } else if (csr & RCC_CSR_PINRSTF) {
        reset_cause = BOARD_RESET_PIN;
    } else {
        reset_cause = BOARD_RESET_OTHER;
    }
}

uint8_t board_reset_cause(void)
{
    return reset_cause;
}

void board_uid(uint32_t uid[3])
{
    const volatile uint32_t *p = (const volatile uint32_t *)UID_BASE;
    uid[0] = p[0];
    uid[1] = p[1];
    uid[2] = p[2];
}

#define WATCHDOG_RELOAD 2500u /* at 10 kHz: 250 ms nominal, 200 to 333 ms across parts */

/* False if the watchdog did not take its two settings, in which case its
 * period is not known. */
static bool watchdog_start(void)
{
    /* Stopped while a debugger has the core halted, so a breakpoint is not a reset. */
    RCC->APB2ENR |= RCC_APB2ENR_DBGMCUEN;
    (void)RCC->APB2ENR;
    DBGMCU->APB1FZ |= DBGMCU_APB1_FZ_DBG_IWDG_STOP;

    IWDG->KR = 0xCCCCu; /* start; this also starts its 40 kHz oscillator */
    IWDG->KR = 0x5555u; /* unlock the two settings */
    IWDG->PR = 0;       /* divide by 4: 10 kHz nominal */
    IWDG->RLR = WATCHDOG_RELOAD;
    /* The settings cross into the watchdog's own clock domain, which takes a
     * few of its cycles: well under 1 ms. They read back true only after that. */
    bool taken = wait_for(&IWDG->SR, IWDG_SR_PVU | IWDG_SR_RVU, 0, WAIT_TRIES);
    IWDG->KR = 0xAAAAu;
    return taken && IWDG->PR == 0 && IWDG->RLR == WATCHDOG_RELOAD;
}

void board_watchdog_feed(void)
{
    IWDG->KR = 0xAAAAu;
}

/* ---- Outputs ---------------------------------------------------------------------- */

static void boost_enable(bool on)
{
    pin_write(boost_en_pin, on);
}

/* How long interrupts have been held off at a stretch, by the tick's own
 * counter. The USB interrupt is one of those held off, and it cannot wait
 * long (board_init, where the interrupts are given their order). Only the
 * loop takes this lock. */
static uint32_t lock_started;
static uint32_t lock_longest; /* clock counts */

uint32_t board_lock(void)
{
    uint32_t key = __get_PRIMASK();
    __disable_irq();
    if (key == 0) {
        lock_started = SysTick->VAL;
    }
    return key;
}

void board_unlock(uint32_t key)
{
    if (key == 0) {
        uint32_t end = SysTick->VAL;
        uint32_t spent = lock_started >= end ? lock_started - end : lock_started + SysTick->LOAD + 1u - end;
        if (spent > lock_longest) {
            lock_longest = spent;
        }
    }
    __set_PRIMASK(key);
}

uint32_t board_lock_longest_us(void)
{
    uint32_t counts = lock_longest;
    lock_longest = 0;
    return (counts + SystemCoreClock / 2000000u) / (SystemCoreClock / 1000000u);
}

void board_led_link(bool on)
{
    pin_write(led_link_pin, on);
}

void board_led_fault(bool on)
{
    pin_write(led_fault_pin, on);
}

uint8_t board_buttons(void)
{
    uint8_t pressed = 0;
    for (unsigned i = 0; i < BOARD_CHANNELS; i++) {
        if (!(button_pins[i].port->IDR & (1u << button_pins[i].pin))) {
            pressed |= (uint8_t)(1u << i);
        }
    }
    return pressed;
}

/* ---- Analog inputs ---------------------------------------------------------------- */

/* The reference voltage as the factory measured it on this chip, at 3.3 V. */
#define VREFINT_CAL (*(const volatile uint16_t *)0x1FFFF7BAu)

static bool adc_init(void)
{
    RCC->APB2ENR |= RCC_APB2ENR_ADCEN;
    (void)RCC->APB2ENR;

    ADC1->CFGR2 = ADC_CFGR2_CKMODE_1; /* a quarter of the bus clock: 12 MHz, the limit is 14 */

    ADC1->CR = ADC_CR_ADCAL;
    if (!wait_for(&ADC1->CR, ADC_CR_ADCAL, 0, WAIT_TRIES)) {
        return false;
    }
    /* The enable bit is ignored for four converter clock cycles after
     * calibration, so it is written until the converter reports ready. */
    ADC1->ISR = ADC_ISR_ADRDY;
    bool ready = false;
    for (uint32_t tries = 0; tries < WAIT_TRIES && !ready; tries++) {
        if (!(ADC1->CR & ADC_CR_ADEN)) {
            ADC1->CR |= ADC_CR_ADEN;
        }
        ready = (ADC1->ISR & ADC_ISR_ADRDY) != 0;
    }
    if (!ready) {
        return false;
    }

    /* The longest sampling time, 239.5 cycles: the CC reading comes through
     * 50 kΩ and the reference needs 4 µs. One conversion takes 21 µs. */
    ADC1->SMPR = ADC_SMPR_SMP;
    ADC->CCR |= ADC_CCR_VREFEN;
    return true;
}

/* Analog inputs, by the chip's own channel numbers. */
#define ADC_BARREL 5   /* PA5 */
#define ADC_WIPER_1 10 /* PC0 to PC4: wipers 1 to 4, then the master's */
#define ADC_CC 15      /* PC5 */
#define ADC_VREFINT 17

/* The sampling time is one setting for every channel (RM0091 Rev 10, p. 241), so it
 * is changed between the two kinds of reading. A wiper has 47 nF at its pin
 * to draw from: 28.5 cycles, 2.4 µs, which DS9826 (Table 58) allows up to
 * 25 kΩ. The CC reading comes through 50 kΩ and the reference needs 4 µs:
 * the longest, 239.5 cycles, 20 µs. */
#define SMP_WIPER 3u
#define SMP_SLOW 7u

/* One conversion, with the sampling time ADC1->SMPR holds. False if the
 * converter did not answer within the tries. */
static bool convert(uint8_t channel, uint16_t *raw, uint32_t tries)
{
    ADC1->CHSELR = 1u << channel;
    ADC1->ISR = ADC_ISR_EOC | ADC_ISR_EOSEQ | ADC_ISR_OVR;
    ADC1->CR |= ADC_CR_ADSTART;
    if (!wait_for(&ADC1->ISR, ADC_ISR_EOC, ADC_ISR_EOC, tries)) {
        ADC1->CR |= ADC_CR_ADSTP;
        return false;
    }
    *raw = (uint16_t)ADC1->DR;
    return true;
}

/* Every reading the control tick needs: about 60 µs, 80 µs in the one
 * millisecond in eight that reads the reference as well. Only the tick uses
 * the converter. */
static void sample(board_sample_t *s)
{
    static uint8_t turn;

    memset(s, 0, sizeof *s);
    if (!(ADC1->CR & ADC_CR_ADEN)) {
        return;
    }
    bool ok = true;
    ADC1->SMPR = SMP_WIPER;
    for (uint8_t i = 0; i < BOARD_CHANNELS; i++) {
        ok = convert((uint8_t)(ADC_WIPER_1 + i), &s->wiper[i], 400) && ok;
    }
    ADC1->SMPR = SMP_SLOW;
    ok = convert(ADC_BARREL, &s->barrel, 4000) && ok;
    ok = convert(ADC_CC, &s->cc, 4000) && ok;
    if ((turn++ & 7u) == 0) {
        ok = convert(ADC_VREFINT, &s->vrefint, 4000) && ok;
    }
    s->ok = ok;
}

uint16_t board_vdda_mv(uint16_t vrefint_raw)
{
    return fr_vdda_mv(vrefint_raw, VREFINT_CAL);
}

/* ---- Motor current limit ---------------------------------------------------------- */

static void dac_init(void)
{
    RCC->APB1ENR |= RCC_APB1ENR_DACEN;
    (void)RCC->APB1ENR;
    DAC->DHR12R1 = 0;
    DAC->CR = DAC_CR_EN1; /* output buffer on: it has 7 kΩ to drive */
}

uint16_t board_ilim_set(uint16_t ma, uint16_t vdda_mv)
{
    DAC->DHR12R1 = fr_ilim_code(ma, vdda_mv);
    return fr_ilim_clamp(ma);
}

/* ---- Touch ------------------------------------------------------------------------ */

/* The chip's touch controller charges a lever through its 4.7 kΩ, then tips
 * that charge into a 47 nF capacitor, and counts how many times it takes to
 * fill the capacitor. A finger adds capacitance to the lever, so the count
 * falls. A group measures one lever at a time, so the five take three runs:
 *
 *   group 1: capacitor on PA0, levers 1, 2, 3 on PA1, PA2, PA3
 *   group 3: capacitor on PB2, levers 4 and the master on PB0, PB1
 *
 * Between runs the controller holds every one of these pins low, which
 * empties the capacitors and the levers. */
typedef struct {
    uint32_t channels; /* IOCCR */
    uint32_t groups;   /* IOGCSR enables */
    int8_t ch_group1;  /* which board channel group 1 measures; -1 for none */
    int8_t ch_group3;
} touch_run_t;

static const touch_run_t touch_runs[3] = {
    {TSC_IOCCR_G1_IO2 | TSC_IOCCR_G3_IO2, TSC_IOGCSR_G1E | TSC_IOGCSR_G3E, 0, 3},
    {TSC_IOCCR_G1_IO3 | TSC_IOCCR_G3_IO3, TSC_IOGCSR_G1E | TSC_IOGCSR_G3E, 1, 4},
    {TSC_IOCCR_G1_IO4, TSC_IOGCSR_G1E, 2, -1},
};

#define TOUCH_REST_MS 2     /* pins held low between runs */
#define TOUCH_GIVE_UP_MS 1000 /* a run at the count limit takes 350 ms */

static struct {
    bool running;
    uint8_t run;
    uint32_t since_ms;
    uint16_t count[BOARD_CHANNELS];
    uint32_t readings[BOARD_CHANNELS];
} touch;

/* What the control tick tells the readings about the motors (fr_touch_gate.h). */
static volatile fr_touch_gate_t touch_gate;

static void touch_init(void)
{
    RCC->AHBENR |= RCC_AHBENR_TSCEN;
    (void)RCC->AHBENR;

    pin_alternate((pin_t){GPIOA, 0}, 3, true); /* sampling capacitors: open drain */
    pin_alternate((pin_t){GPIOB, 2}, 3, true);
    pin_alternate((pin_t){GPIOA, 1}, 3, false);
    pin_alternate((pin_t){GPIOA, 2}, 3, false);
    pin_alternate((pin_t){GPIOA, 3}, 3, false);
    pin_alternate((pin_t){GPIOB, 0}, 3, false);
    pin_alternate((pin_t){GPIOB, 1}, 3, false);

    /* Charge and transfer pulses of 16 periods of 48 MHz / 32: 10.7 µs each,
     * the "about 10 µs" pcb.md asks for through 4.7 kΩ. Count limit 16383.
     * Pins idle low (IODEF clear). No spread spectrum. */
    TSC->CR = (15u << TSC_CR_CTPH_Pos) | (15u << TSC_CR_CTPL_Pos) | (5u << TSC_CR_PGPSC_Pos) |
              (6u << TSC_CR_MCV_Pos) | TSC_CR_TSCE;

    uint32_t sampling = TSC_IOSCR_G1_IO1 | TSC_IOSCR_G3_IO4;
    uint32_t levers = TSC_IOCCR_G1_IO2 | TSC_IOCCR_G1_IO3 | TSC_IOCCR_G1_IO4 | TSC_IOCCR_G3_IO2 | TSC_IOCCR_G3_IO3;
    TSC->IOHCR = ~(sampling | levers); /* no Schmitt-trigger hysteresis on the pins in use */
    TSC->IOSCR = sampling;
    TSC->IOCCR = 0;
    TSC->IOGCSR = 0;
}

/* The readings touchtest asks for, taken while a motor is driven (board.h). */
static struct {
    int8_t channel; /* -1: none */
    bool running;   /* the run under way is one of these */
    uint16_t count;
    uint32_t readings;
} spy = {.channel = -1};

void board_touch_spy(int8_t channel)
{
    spy.channel = channel >= 0 && channel < BOARD_CHANNELS ? channel : -1;
}

uint32_t board_touch_spied(uint16_t *count)
{
    *count = spy.count;
    return spy.readings;
}

static void touch_start(uint32_t channels, uint32_t groups, uint32_t now_ms)
{
    TSC->IOCCR = channels;
    TSC->IOGCSR = groups;
    TSC->ICR = TSC_ICR_EOAIC | TSC_ICR_MCEIC;
    TSC->CR |= TSC_CR_START;
    touch.running = true;
    touch.since_ms = now_ms;
}

static void touch_end(bool done, uint32_t now_ms)
{
    if (!done) {
        TSC->CR &= ~TSC_CR_START;
    }
    TSC->ICR = TSC_ICR_EOAIC | TSC_ICR_MCEIC;
    touch.running = false;
    touch.since_ms = now_ms;
}

/* The run that reads a channel's lever. */
static const touch_run_t *touch_run_of(int8_t channel)
{
    const touch_run_t *r = touch_runs;
    while (r->ch_group1 != channel && r->ch_group3 != channel) {
        r++;
    }
    return r;
}

/* A run with a motor driven. It ends when it is done, or when the motors
 * stop: then it is worth nothing here, and the ordinary readings are due. */
static void touch_spy_step(uint32_t now_ms)
{
    bool done = (TSC->ISR & TSC_ISR_EOAF) != 0;
    bool driven = touch_gate.busy;
    if (driven && !done && now_ms - touch.since_ms < TOUCH_GIVE_UP_MS) {
        return;
    }
    if (driven) {
        bool group1 = touch_run_of(spy.channel)->ch_group1 == spy.channel;
        uint32_t finished = done ? TSC->IOGCSR & (group1 ? TSC_IOGCSR_G1S : TSC_IOGCSR_G3S) : 0;
        spy.count = finished ? (uint16_t)(TSC->IOGXCR[group1 ? 0 : 2] & 0x3FFFu) : 0;
        spy.readings++;
    }
    spy.running = false;
    touch_end(done, now_ms);
}

void board_touch_task(uint32_t now_ms)
{
    const touch_run_t *r = &touch_runs[touch.run];

    if (touch.running && spy.running) {
        if (spy.channel >= 0) {
            touch_spy_step(now_ms);
        } else {
            spy.running = false;
            touch_end(false, now_ms);
        }
        return;
    }

    if (!touch.running) {
        if (now_ms - touch.since_ms < TOUCH_REST_MS) {
            return;
        }
        /* Not while a motor is driven, nor just after. Asked with the tick
         * held off, so that a motor cannot start between the answer and
         * the reading's start without spoiling the reading. */
        uint32_t key = board_lock();
        bool clear = fr_touch_gate_begin(&touch_gate, tick_ms);
        board_unlock(key);
        if (clear) {
            touch_start(r->channels, r->groups, now_ms);
        } else if (spy.channel >= 0 && touch_gate.busy) {
            r = touch_run_of(spy.channel);
            spy.running = true;
            touch_start(r->channels, r->groups, now_ms);
        }
        return;
    }

    bool done = (TSC->ISR & TSC_ISR_EOAF) != 0;
    bool clean = fr_touch_gate_clean(&touch_gate);
    if (clean && !done && now_ms - touch.since_ms < TOUCH_GIVE_UP_MS) {
        return;
    }
    if (clean) {
        /* A group that finished has its status bit set. One that ran to the
         * count limit, or a run that never ended, has not: no reading. */
        uint32_t status = done ? TSC->IOGCSR : 0;
        if (r->ch_group1 >= 0) {
            touch.count[r->ch_group1] = (status & TSC_IOGCSR_G1S) ? (uint16_t)(TSC->IOGXCR[0] & 0x3FFFu) : 0;
            touch.readings[r->ch_group1]++;
        }
        if (r->ch_group3 >= 0) {
            touch.count[r->ch_group3] = (status & TSC_IOGCSR_G3S) ? (uint16_t)(TSC->IOGXCR[2] & 0x3FFFu) : 0;
            touch.readings[r->ch_group3]++;
        }
        touch.run++;
        if (touch.run >= sizeof touch_runs / sizeof touch_runs[0]) {
            touch.run = 0;
        }
    }
    /* A motor started while it was being taken: thrown away, and the same
     * levers are read again once the motors are still. */
    touch_end(done, now_ms);
}

uint16_t board_touch_count(uint8_t channel)
{
    return channel < BOARD_CHANNELS ? touch.count[channel] : 0;
}

uint32_t board_touch_readings(uint8_t channel)
{
    return channel < BOARD_CHANNELS ? touch.readings[channel] : 0;
}

/* ---- Motors ----------------------------------------------------------------------- */

/* Each DRV8870 input is a timer channel in PWM mode 1: high while the count
 * is under the compare value, so 0 is held low and BOARD_PWM_TOP, one more
 * than the reload value, is held high (RM0091, "PWM mode"). Compare values
 * are preloaded and change at the start of a period, never in the middle of
 * one. The pins (DS9826, Tables 15 to 17):
 *
 *   fader 1   PC6, PC7     TIM3 channels 1, 2    AF0
 *   fader 2   PC8, PC9     TIM3 channels 3, 4    AF0
 *   fader 3   PA8, PA10    TIM1 channels 1, 3    AF2
 *   fader 4   PB14, PB15   TIM15 channels 1, 2   AF1
 *   master    PB8, PB9     TIM16 and TIM17, channel 1 each   AF2 */
static const uint8_t motor_af[10] = {0, 0, 0, 0, 2, 2, 1, 1, 2, 2};

#define PWM1 (TIM_CCMR1_OC1M_1 | TIM_CCMR1_OC1M_2 | TIM_CCMR1_OC1PE)
#define PWM2 (TIM_CCMR1_OC2M_1 | TIM_CCMR1_OC2M_2 | TIM_CCMR1_OC2PE)
#define PWM3 (TIM_CCMR2_OC3M_1 | TIM_CCMR2_OC3M_2 | TIM_CCMR2_OC3PE)
#define PWM4 (TIM_CCMR2_OC4M_1 | TIM_CCMR2_OC4M_2 | TIM_CCMR2_OC4PE)

static void motors_write(const board_drive_t *d)
{
    TIM3->CCR1 = d->in1[0];
    TIM3->CCR2 = d->in2[0];
    TIM3->CCR3 = d->in1[1];
    TIM3->CCR4 = d->in2[1];
    TIM1->CCR1 = d->in1[2];
    TIM1->CCR3 = d->in2[2];
    TIM15->CCR1 = d->in1[3];
    TIM15->CCR2 = d->in2[3];
    TIM16->CCR1 = d->in1[4];
    TIM17->CCR1 = d->in2[4];
}

static void motors_init(void)
{
    RCC->APB1ENR |= RCC_APB1ENR_TIM3EN;
    RCC->APB2ENR |= RCC_APB2ENR_TIM1EN | RCC_APB2ENR_TIM15EN | RCC_APB2ENR_TIM16EN | RCC_APB2ENR_TIM17EN;
    (void)RCC->APB2ENR;

    TIM_TypeDef *const timers[] = {TIM1, TIM3, TIM15, TIM16, TIM17};
    for (unsigned i = 0; i < sizeof timers / sizeof timers[0]; i++) {
        TIM_TypeDef *t = timers[i];
        t->CR1 = TIM_CR1_ARPE;
        t->PSC = 0;
        t->ARR = BOARD_PWM_TOP - 1u;
    }
    motors_write(&(board_drive_t){0}); /* every compare value 0: every input low */
    TIM3->CCMR1 = PWM1 | PWM2;
    TIM3->CCMR2 = PWM3 | PWM4;
    TIM3->CCER = TIM_CCER_CC1E | TIM_CCER_CC2E | TIM_CCER_CC3E | TIM_CCER_CC4E;
    TIM1->CCMR1 = PWM1;
    TIM1->CCMR2 = PWM3;
    TIM1->CCER = TIM_CCER_CC1E | TIM_CCER_CC3E;
    TIM15->CCMR1 = PWM1 | PWM2;
    TIM15->CCER = TIM_CCER_CC1E | TIM_CCER_CC2E;
    TIM16->CCMR1 = PWM1;
    TIM16->CCER = TIM_CCER_CC1E;
    TIM17->CCMR1 = PWM1;
    TIM17->CCER = TIM_CCER_CC1E;
    /* These four drive nothing until their main output enable is set; TIM3 has none. */
    TIM1->BDTR = TIM_BDTR_MOE;
    TIM15->BDTR = TIM_BDTR_MOE;
    TIM16->BDTR = TIM_BDTR_MOE;
    TIM17->BDTR = TIM_BDTR_MOE;
    for (unsigned i = 0; i < sizeof timers / sizeof timers[0]; i++) {
        timers[i]->EGR = TIM_EGR_UG; /* load the reload and compare values before the count starts */
    }
}

/* ---- Button LEDs ------------------------------------------------------------------ */

/* The LED pins are plain outputs, so dimming is done by hand: a timer
 * interrupt 8,000 times a second counts 0 to 63, and an LED is on while the
 * count is under its level. That is 125 Hz, above what the eye follows. */
static volatile uint8_t led_level[BOARD_CHANNELS];
static volatile bool leds_enabled;

void TIM14_IRQHandler(void)
{
    static uint8_t phase;

    TIM14->SR = 0;
    phase = (uint8_t)((phase + 1u) & 63u);
    bool enabled = leds_enabled;
    for (unsigned i = 0; i < BOARD_CHANNELS; i++) {
        pin_write(button_led_pins[i], enabled && phase < led_level[i]);
    }
}

void board_button_led(uint8_t channel, uint8_t sixtyfourths)
{
    if (channel < BOARD_CHANNELS) {
        led_level[channel] = sixtyfourths > 64 ? 64 : sixtyfourths;
    }
}

static void leds_init(void)
{
    RCC->APB1ENR |= RCC_APB1ENR_TIM14EN;
    (void)RCC->APB1ENR;
    TIM14->PSC = 0;
    TIM14->ARR = SystemCoreClock / 8000u - 1u;
    TIM14->EGR = TIM_EGR_UG;
    TIM14->SR = 0;
    TIM14->DIER = TIM_DIER_UIE;
    TIM14->CR1 = TIM_CR1_CEN;
}

/* ---- The control tick ------------------------------------------------------------- */

static void control_run(void)
{
    board_sample_t s;
    board_drive_t d;

    sample(&s);
    memset(&d, 0, sizeof d);
    board_control_tick(&s, &d);

    boost_enable(d.boost);
    motors_write(&d);
    leds_enabled = d.leds;

    bool any = false;
    for (unsigned i = 0; i < BOARD_CHANNELS; i++) {
        any = any || d.in1[i] != 0 || d.in2[i] != 0;
    }
    fr_touch_gate_tick(&touch_gate, any, tick_ms);
    control_ticks++;
}

void board_control_start(void)
{
    TIM_TypeDef *const timers[] = {TIM1, TIM3, TIM15, TIM16, TIM17};
    for (unsigned i = 0; i < sizeof timers / sizeof timers[0]; i++) {
        timers[i]->CR1 |= TIM_CR1_CEN;
    }
    /* The pins go over to the timers only now, with every compare value 0:
     * they stay low through the change. */
    for (unsigned i = 0; i < 10; i++) {
        pin_alternate(motor_pins[i], motor_af[i], false);
    }
    NVIC_EnableIRQ(TIM14_IRQn);
    control_on = true;
}

uint32_t board_control_ticks(void)
{
    return control_ticks;
}

/* ---- Displays --------------------------------------------------------------------- */

/* Five I2C buses that share one clock pin (PB13) and have a data pin each
 * (PB3 to PB7, displays 1 to 4 then the master's). All six are open-drain,
 * which is one of the rules the board relies on (docs/pcb.md): with a plug
 * turned round, a pin driven high would feed a display's supply. The board
 * pulls them up. */
#define OLED_SCL (1u << 13)
#define OLED_DATA_SHIFT 3
#define OLED_DATA (0x1Fu << OLED_DATA_SHIFT)
#define OLED_WAIT 6 /* loop turns for a little over a microsecond: about 300 kHz with the rest of a bit's work */

static bool oled_pins_ready;

static void oled_wait(void)
{
    for (volatile uint32_t i = 0; i < OLED_WAIT; i++) {
    }
}

static void oled_clock(bool high)
{
    GPIOB->BSRR = high ? OLED_SCL : (OLED_SCL << 16);
}

/* Bit n of the argument is display n's data line: 1 lets it go high. */
static void oled_data(uint32_t lines)
{
    uint32_t high = (lines << OLED_DATA_SHIFT) & OLED_DATA;
    GPIOB->BSRR = high | ((~high & OLED_DATA) << 16);
}

/* One byte to each display, most significant bit first, and the bit after it
 * in which a display that took the byte pulls its line low. */
static uint8_t oled_byte(const uint8_t five[BOARD_CHANNELS])
{
    for (int bit = 7; bit >= 0; bit--) {
        uint32_t lines = 0;
        for (unsigned d = 0; d < BOARD_CHANNELS; d++) {
            lines |= ((uint32_t)(five[d] >> bit) & 1u) << d;
        }
        oled_data(lines);
        oled_wait();
        oled_clock(true);
        oled_wait();
        oled_clock(false);
    }
    oled_data(0x1Fu);
    oled_wait();
    oled_clock(true);
    oled_wait();
    uint8_t taken = (uint8_t)((~GPIOB->IDR >> OLED_DATA_SHIFT) & 0x1Fu);
    oled_clock(false);
    return taken;
}

uint8_t board_oled_write(uint8_t address, uint8_t control, const uint8_t *const data[BOARD_CHANNELS], size_t n)
{
    uint8_t five[BOARD_CHANNELS];

    if (!oled_pins_ready) {
        GPIOB->BSRR = OLED_SCL | OLED_DATA; /* released, before the pins are outputs */
        GPIOB->OTYPER |= OLED_SCL | OLED_DATA;
        pin_mode((pin_t){GPIOB, 13}, MODE_OUTPUT);
        for (uint8_t pin = 3; pin <= 7; pin++) {
            pin_mode((pin_t){GPIOB, pin}, MODE_OUTPUT);
        }
        oled_pins_ready = true;
        oled_wait();
    }

    /* Start: the data lines fall while the clock is high. */
    oled_data(0x1Fu);
    oled_clock(true);
    oled_wait();
    oled_data(0);
    oled_wait();
    oled_clock(false);

    memset(five, (uint8_t)(address << 1), sizeof five);
    uint8_t taken = oled_byte(five);
    memset(five, control, sizeof five);
    taken &= oled_byte(five);
    for (size_t i = 0; i < n; i++) {
        for (unsigned d = 0; d < BOARD_CHANNELS; d++) {
            five[d] = data[d][i];
        }
        taken &= oled_byte(five);
    }

    /* Stop: the data lines rise while the clock is high. */
    oled_data(0);
    oled_wait();
    oled_clock(true);
    oled_wait();
    oled_data(0x1Fu);
    oled_wait();
    return taken;
}

/* ---- What is kept when the power goes --------------------------------------------- */

/* The last 2 KB page of the 128 KB of flash (RM0091, Table 5). The linker
 * script keeps the program out of it, and the loader never writes it. */
#define STORE_AT ((uint32_t)FR_STORE_AT)

void board_store_read(uint8_t bytes[BOARD_STORE_BYTES])
{
    memcpy(bytes, (const void *)STORE_AT, BOARD_STORE_BYTES);
}

/* Waits out an erase or a write. A page erase takes up to 40 ms (DS9826,
 * Table 46), and the processor cannot fetch code from flash while it lasts
 * (RM0091 Rev 10, pp. 59-60), so this loop mostly does not run until it is over. */
static bool flash_done(void)
{
    bool finished = wait_for(&FLASH->SR, FLASH_SR_BSY, 0, 2000000u);
    bool failed = (FLASH->SR & (FLASH_SR_PGERR | FLASH_SR_WRPRTERR)) != 0;
    FLASH->SR = FLASH_SR_EOP | FLASH_SR_PGERR | FLASH_SR_WRPRTERR;
    return finished && !failed;
}

bool board_store_write(const uint8_t bytes[BOARD_STORE_BYTES])
{
    board_watchdog_feed();
    if (FLASH->CR & FLASH_CR_LOCK) {
        FLASH->KEYR = 0x45670123u;
        FLASH->KEYR = 0xCDEF89ABu;
    }
    bool ok = flash_done();

    FLASH->CR |= FLASH_CR_PER;
    FLASH->AR = STORE_AT;
    FLASH->CR |= FLASH_CR_STRT;
    __NOP(); /* BSY is not up until a cycle after the start bit */
    ok = flash_done() && ok;
    FLASH->CR &= ~FLASH_CR_PER;
    board_watchdog_feed();

    FLASH->CR |= FLASH_CR_PG;
    for (uint32_t i = 0; i < BOARD_STORE_BYTES && ok; i += 2) {
        uint16_t word = (uint16_t)(bytes[i] | (bytes[i + 1] << 8));
        if (word != 0xFFFFu) { /* erased flash already reads as this */
            *(volatile uint16_t *)(STORE_AT + i) = word;
            ok = flash_done();
        }
    }
    FLASH->CR &= ~FLASH_CR_PG;
    FLASH->CR |= FLASH_CR_LOCK;
    board_watchdog_feed();
    return ok && memcmp((const void *)STORE_AT, bytes, BOARD_STORE_BYTES) == 0;
}

/* ---- No heap ---------------------------------------------------------------------- */

/* The C library asks this for heap memory. There is none: nothing here
 * allocates, and a library call that tried to would get a refusal, not a
 * piece of the stack. */
void *_sbrk(int increment)
{
    (void)increment;
    return (void *)-1;
}

/* ---- Start ------------------------------------------------------------------------ */

uint8_t board_init(void)
{
    uint8_t errors = 0;

    pins_safe();
    reset_cause_read();
    if (!watchdog_start()) {
        errors |= BOARD_ERR_WATCHDOG;
    }

    if (!clock_init()) {
        errors |= BOARD_ERR_CLOCK;
    }
    board_watchdog_feed();
    SysTick_Config(SystemCoreClock / 1000u);
    /* The LED dimming first: it takes a few microseconds, and an LED whose
     * turn was held up for the length of a control tick would flicker.
     *
     * Then USB, before the control tick. A packet on the control endpoint
     * has to be dealt with before the host sends the next: with one still
     * waiting, the chip discards a SETUP that follows it and answers nothing
     * (RM0091 Rev 10, p. 877), and a host that sends its requests back to
     * back gives up after three of those. Behind the tick, which takes a
     * third of every millisecond, that happened: on 2026-12-21 the PC's
     * USB-C port failed to open the board's serial ports about one time in
     * three ("A device attached to the system is not functioning"). The USB
     * interrupt is tens of microseconds, and the tick can spare them. */
    NVIC_SetPriority(TIM14_IRQn, 0);
    NVIC_SetPriority(USB_IRQn, 1);
    NVIC_SetPriority(SysTick_IRQn, 2);
    if (!adc_init()) {
        errors |= BOARD_ERR_ADC;
    }
    board_watchdog_feed();
    dac_init();
    touch_init();
    motors_init();
    leds_init();
    return errors;
}
