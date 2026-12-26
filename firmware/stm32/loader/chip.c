/* The loader's hardware layer. STM32F072RBT6; register use follows ST's
 * reference manual RM0091 and is the firmware's own (src/board.c), which
 * has run on the board since 2026-12-21: the clock, the flash sequence that
 * keeps the settings, and the jump into the chip's loader are copied from
 * there, not written again.
 *
 * Written without the board. What has been seen of it is in docs/loader.md. */
#include "chip.h"

#include "board_pins.h"
#include "fr_boot.h"
#include "fr_layout.h"
#include "stm32f0xx.h"

uint32_t SystemCoreClock = 8000000u;

/* Called by the start-up code before memory is set up, so it may touch
 * registers, its own stack and the kept word, and nothing else.
 *
 * One case cannot wait for main: the chip's own loader has jumped here
 * without a reset. Its interrupt table is then still the one in use and its
 * interrupts may still be on, and setting up this program's memory would
 * clear RAM that loader's handlers use. So the chip is reset here, in the
 * first instructions, as firmware 0.1.0 did it and as it was seen to work
 * on the board. Every other start is decided in main, with the chip still
 * as the reset left it. */
void SystemInit(void)
{
    chip_start_t start;
    chip_start_read(&start);
    if (fr_boot_jumped_from_chip_loader(*chip_kept_word(), start.any_reset, start.chip_loader_mapped)) {
        __disable_irq();
        NVIC_SystemReset();
    }
}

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

/* ---- The first instructions --------------------------------------------------------- */

#define RESET_FLAGS \
    (RCC_CSR_LPWRRSTF | RCC_CSR_WWDGRSTF | RCC_CSR_IWDGRSTF | RCC_CSR_SFTRSTF | RCC_CSR_PORRSTF | RCC_CSR_PINRSTF | \
     RCC_CSR_OBLRSTF)

void chip_start_read(chip_start_t *start)
{
    /* What is shown at address 0 is in a register that needs its clock.
     * The clock is switched off again before anything else is started. */
    RCC->APB2ENR |= RCC_APB2ENR_SYSCFGCOMPEN;
    (void)RCC->APB2ENR;
    uint32_t csr = RCC->CSR;
    start->software_reset = (csr & RCC_CSR_SFTRSTF) != 0;
    start->watchdog_reset = (csr & RCC_CSR_IWDGRSTF) != 0;
    start->any_reset = (csr & RESET_FLAGS) != 0;
    /* 01 is the chip's own loader's memory; x0 is flash, which is what a
     * start from flash has (ST's stm32f0xx_hal.h, "Memory Mapping Selection"). */
    start->chip_loader_mapped = (SYSCFG->CFGR1 & SYSCFG_CFGR1_MEM_MODE) == SYSCFG_CFGR1_MEM_MODE_0;
}

uint32_t *chip_kept_word(void)
{
    return (uint32_t *)FR_KEPT_AT;
}

uint32_t *chip_kept_strikes(void)
{
    return (uint32_t *)FR_KEPT_STRIKES_AT;
}

/* Sets the stack the other program expects and goes to its first
 * instruction. No frame of its own: the stack it was called on is gone
 * after the first line. */
__attribute__((naked, noreturn)) static void jump(__attribute__((unused)) uint32_t stack,
                                                  __attribute__((unused)) uint32_t entry)
{
    __asm volatile("msr msp, r0\n"
                   "bx r1\n");
}

void chip_start_firmware(uint32_t stack, uint32_t entry)
{
    /* The one thing the loader changed since the reset. The record of
     * resets is left as it is: the firmware reads it and clears it. */
    RCC->APB2ENR &= ~RCC_APB2ENR_SYSCFGCOMPEN;
    jump(stack, entry);
}

/* Where the chip's loader's own vector table is (AN2606, STM32F07x). */
#define CHIP_LOADER_BASE 0x1FFFC800u

/* A watchdog for the jump into the chip's loader: divided by 256, this is
 * 4 s nominal, 3.2 to 5.3 s across parts. If the jump goes wrong, the chip
 * resets and the loader is back. It is not a way out of the chip's loader:
 * that loader sets the prescaler to its largest and keeps the watchdog fed
 * (AN2606, Table 42), and on 2026-12-21 it went on doing so after it was
 * told to leave. */
#define CHIP_LOADER_WATCHDOG_RELOAD 625u

void chip_start_chip_loader(void)
{
    /* Empty the record of resets, so that the next start can tell a reset
     * from the chip's loader jumping to the start of flash. */
    RCC->CSR |= RCC_CSR_RMVF;

    /* Started before the jump, so that a jump that goes wrong ends in a reset. */
    IWDG->KR = 0xCCCCu;
    IWDG->KR = 0x5555u;
    IWDG->PR = 6; /* divide by 256 */
    IWDG->RLR = CHIP_LOADER_WATCHDOG_RELOAD;
    for (uint32_t tries = 0; tries < 20000u && (IWDG->SR & (IWDG_SR_PVU | IWDG_SR_RVU)); tries++) {
    }
    IWDG->KR = 0xAAAAu;

    /* Map that loader's memory at address 0, as a start with BOOT held
     * does: it runs its USB from interrupts (AN2606, Figure 27), and its
     * vector table is then the one the processor uses. A reset undoes it. */
    SYSCFG->CFGR1 = (SYSCFG->CFGR1 & ~SYSCFG_CFGR1_MEM_MODE) | SYSCFG_CFGR1_MEM_MODE_0;
    RCC->APB2ENR &= ~RCC_APB2ENR_SYSCFGCOMPEN;

    const volatile uint32_t *vectors = (const volatile uint32_t *)CHIP_LOADER_BASE;
    jump(vectors[0], vectors[1]);
}

void chip_reset(void)
{
    NVIC_SystemReset();
}

/* ---- A stay in the loader ----------------------------------------------------------- */

static volatile uint32_t tick_ms;

void SysTick_Handler(void)
{
    tick_ms++;
}

uint32_t chip_millis(void)
{
    return tick_ms;
}

/* 48 MHz from the chip's own oscillator, trimmed against the PC's USB
 * frames: the firmware's clock_init. */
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

bool chip_init(void)
{
    /* First, and before the clock: the boost enable, the ten driver inputs
     * and the button LEDs are driven low and stay low for as long as the
     * loader runs. Nothing in the loader writes any of them again. */
    pins_outputs_off();

    /* The record of resets has been read. Cleared, so that the firmware,
     * when it next starts, reads only what happened since. */
    RCC->CSR |= RCC_CSR_RMVF;

    bool clock = clock_init();
    SysTick_Config(SystemCoreClock / 1000u);
    return clock;
}

void chip_led_link(bool on)
{
    pin_write(led_link_pin, on);
}

void chip_led_fault(bool on)
{
    pin_write(led_fault_pin, on);
}

void chip_uid(uint32_t uid[3])
{
    const volatile uint32_t *p = (const volatile uint32_t *)UID_BASE;
    uid[0] = p[0];
    uid[1] = p[1];
    uid[2] = p[2];
}

void chip_usb_detach(void)
{
    USB->BCDR &= (uint16_t)~USB_BCDR_DPPU;
}

/* ---- Flash -------------------------------------------------------------------------- */

const uint8_t *chip_flash(void)
{
    return (const uint8_t *)FR_APP_BASE;
}

/* Waits out an erase or a write. A page erase takes up to 40 ms (DS9826,
 * Table 46), and the processor cannot fetch code from flash while it lasts
 * (RM0091 Rev 10, pp. 59-60), so this loop mostly does not run until it is
 * over, and neither does the USB interrupt. */
static bool flash_done(void)
{
    bool finished = wait_for(&FLASH->SR, FLASH_SR_BSY, 0, 2000000u);
    bool failed = (FLASH->SR & (FLASH_SR_PGERR | FLASH_SR_WRPRTERR)) != 0;
    FLASH->SR = FLASH_SR_EOP | FLASH_SR_PGERR | FLASH_SR_WRPRTERR;
    return finished && !failed;
}

static void flash_unlock(void)
{
    if (FLASH->CR & FLASH_CR_LOCK) {
        FLASH->KEYR = 0x45670123u;
        FLASH->KEYR = 0xCDEF89ABu;
    }
}

/* fr_loader.c never asks for anything outside the firmware's part of
 * flash. These two refuse it all the same: the loader's own pages and the
 * settings page are out of reach of whatever is asked. */
bool chip_flash_erase(void *ctx, uint32_t offset)
{
    (void)ctx;
    if (offset % FR_PAGE_BYTES != 0 || offset >= FR_APP_SPACE) {
        return false;
    }
    flash_unlock();
    bool ok = flash_done();
    FLASH->CR |= FLASH_CR_PER;
    FLASH->AR = FR_APP_BASE + offset;
    FLASH->CR |= FLASH_CR_STRT;
    __NOP(); /* BSY is not up until a cycle after the start bit */
    ok = flash_done() && ok;
    FLASH->CR &= ~FLASH_CR_PER;
    FLASH->CR |= FLASH_CR_LOCK;
    return ok;
}

bool chip_flash_program(void *ctx, uint32_t offset, const uint8_t *data, uint32_t len)
{
    (void)ctx;
    if ((offset & 1u) != 0 || (len & 1u) != 0 || offset >= FR_APP_SPACE || len > FR_APP_SPACE - offset) {
        return false;
    }
    flash_unlock();
    bool ok = flash_done();
    FLASH->CR |= FLASH_CR_PG;
    for (uint32_t i = 0; i < len && ok; i += 2) {
        uint16_t word = (uint16_t)(data[i] | (data[i + 1] << 8));
        if (word != 0xFFFFu) { /* erased flash already reads as this */
            *(volatile uint16_t *)(FR_APP_BASE + offset + i) = word;
            ok = flash_done();
        }
    }
    FLASH->CR &= ~FLASH_CR_PG;
    FLASH->CR |= FLASH_CR_LOCK;
    return ok;
}

/* ---- No heap ------------------------------------------------------------------------ */

void *_sbrk(int increment)
{
    (void)increment;
    return (void *)-1;
}
