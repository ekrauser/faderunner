/* The decision made in the first instructions after a reset (src/fr_boot.h):
 * `make -C firmware/stm32 test`. The loader makes it. Every way of arriving
 * at the start, the trip into the loader and back, and the trip into the
 * chip's own loader and out again by each of its three ways out. What this
 * cannot check is the jumps themselves: those are registers, in
 * loader/chip.c. */
#include <stdio.h>

#include "fr_boot.h"

static int checks, failures;

#define CHECK(cond) \
    do { \
        checks++; \
        if (!(cond)) { \
            failures++; \
            printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); \
        } \
    } while (0)

#define GARBAGE 0x5A17C0DEu /* what RAM might hold after power-up */

/* One start of the chip, as the loader sees it. */
typedef struct {
    bool software; /* a program asked for the reset */
    bool any;      /* some reset is on record */
    bool mapped;   /* the chip started in its own loader, BOOT held */
} start_t;

static const start_t POWER_UP = {false, true, false};
static const start_t RESET_BUTTON = {false, true, false};
static const start_t WATCHDOG = {false, true, false};
static const start_t SOFTWARE = {true, true, false};
static const start_t JUMPED_TO = {false, false, false};         /* no reset: the chip's loader jumped here, record empty */
static const start_t JUMPED_TO_BOOT_HELD = {false, true, true}; /* the same after a start with BOOT held */

static fr_boot_action_t start(uint32_t *word, start_t how)
{
    return fr_boot_decide(word, how.software, how.any, how.mapped);
}

static void test_ordinary_starts(void)
{
    uint32_t word = GARBAGE;
    CHECK(start(&word, POWER_UP) == FR_BOOT_RUN && word == GARBAGE);
    CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN && word == GARBAGE);
    CHECK(start(&word, WATCHDOG) == FR_BOOT_RUN && word == GARBAGE);
    /* A program's own reset with no request behind it. */
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == GARBAGE);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING && word == GARBAGE);

    word = 0;
    CHECK(start(&word, POWER_UP) == FR_BOOT_RUN && word == 0);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
    word = 0xFFFFFFFFu;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == 0xFFFFFFFFu);
}

static void test_into_the_loader_and_back(void)
{
    /* The firmware was told "loader": it wrote the word and reset the chip. */
    uint32_t word = FR_BOOT_REQUEST_STAY;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_STAY);
    CHECK(word == 0); /* taken: the next reset of any kind is an ordinary start */

    /* The loader has loaded firmware and been told to run it: it writes the
     * word and resets the chip. The loader, starting again, leaves the word
     * for the firmware to find. */
    word = FR_BOOT_LEFT_LOADER;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == FR_BOOT_LEFT_LOADER);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_OURS); /* the console says so */
    CHECK(word == 0);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING); /* once */

    /* The start after that is an ordinary one. */
    CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN && word == 0);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
}

static void test_out_of_the_loader_by_hand(void)
{
    /* In the loader, nothing loaded, and RESET is tapped: an ordinary
     * start, so firmware that checks out runs again. */
    uint32_t word = FR_BOOT_REQUEST_STAY;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_STAY);
    CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN && word == 0);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);

    /* USB unplugged in the loader: RAM is gone, and so is the word. */
    word = FR_BOOT_REQUEST_STAY;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_STAY);
    word = GARBAGE;
    CHECK(start(&word, POWER_UP) == FR_BOOT_RUN && fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
}

static void test_into_the_chips_loader_and_out_by_its_watchdog(void)
{
    uint32_t word = FR_BOOT_REQUEST_CHIP; /* "loader chip", or the loader's CHIP: the word, then a reset */
    CHECK(start(&word, SOFTWARE) == FR_BOOT_ENTER_CHIP);
    CHECK(word == FR_BOOT_IN_CHIP_LOADER);

    /* The watchdog that was started as a net for the jump resets the chip. */
    CHECK(start(&word, WATCHDOG) == FR_BOOT_RUN);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_CHIPS);
    CHECK(word == 0);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
    CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN && word == 0);
}

static void test_out_of_the_chips_loader_by_hand(void)
{
    uint32_t word = FR_BOOT_REQUEST_CHIP;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_ENTER_CHIP);
    CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_CHIPS && word == 0);

    /* Power taken away in the chip's loader. */
    word = FR_BOOT_REQUEST_CHIP;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_ENTER_CHIP);
    word = GARBAGE;
    CHECK(start(&word, POWER_UP) == FR_BOOT_RUN && fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
}

static void test_out_of_the_chips_loader_by_its_jump(void)
{
    uint32_t word = FR_BOOT_REQUEST_CHIP;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_ENTER_CHIP);

    /* The chip's loader jumps to the start of flash: no reset happened, the
     * chip is as that loader left it. One reset, and then it is a clean start. */
    CHECK(start(&word, JUMPED_TO) == FR_BOOT_RESET);
    CHECK(word == FR_BOOT_IN_CHIP_LOADER);
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_CHIPS && word == 0);
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == 0); /* and no loop */
}

static void test_started_with_boot_held(void)
{
    /* BOOT and RESET by hand, as on a board with nothing in flash. Nothing
     * set the word. If the chip's loader jumps here, the chip is reset once. */
    uint32_t word = GARBAGE;
    CHECK(start(&word, JUMPED_TO_BOOT_HELD) == FR_BOOT_RESET && word == GARBAGE);
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == GARBAGE);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);

    /* Whatever the word holds, a start in the chip's loader's memory is never run on. */
    const uint32_t values[] = {0,
                               GARBAGE,
                               FR_BOOT_REQUEST_CHIP,
                               FR_BOOT_REQUEST_STAY,
                               FR_BOOT_IN_CHIP_LOADER,
                               FR_BOOT_LEFT_CHIP_LOADER,
                               FR_BOOT_LEFT_LOADER};
    for (unsigned i = 0; i < sizeof values / sizeof values[0]; i++) {
        word = values[i];
        CHECK(start(&word, JUMPED_TO_BOOT_HELD) == FR_BOOT_RESET && word == values[i]);
    }
}

static void test_a_request_does_not_wait(void)
{
    /* A request was written and something else reset the chip first: RESET
     * tapped in that instant, or the watchdog. It is dropped, so no later
     * reset of a program's own finds it. */
    const uint32_t requests[] = {FR_BOOT_REQUEST_CHIP, FR_BOOT_REQUEST_STAY};
    for (unsigned i = 0; i < 2; i++) {
        uint32_t word = requests[i];
        CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN && word == 0);
        CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == 0);
        CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
    }
}

static void test_reset_before_the_cause_was_read(void)
{
    /* Out of a loader, and reset again before the firmware took the word, or
     * with no firmware to take it. The cause is still reported, once. */
    uint32_t word = FR_BOOT_IN_CHIP_LOADER;
    CHECK(start(&word, WATCHDOG) == FR_BOOT_RUN && word == FR_BOOT_LEFT_CHIP_LOADER);
    CHECK(start(&word, WATCHDOG) == FR_BOOT_RUN && word == FR_BOOT_LEFT_CHIP_LOADER);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_CHIPS && fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);

    word = FR_BOOT_LEFT_LOADER;
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN && word == FR_BOOT_LEFT_LOADER);
    CHECK(start(&word, RESET_BUTTON) == FR_BOOT_RUN && word == FR_BOOT_LEFT_LOADER);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_OURS && fr_boot_left(&word) == FR_BOOT_LEFT_NOTHING);
}

static void test_the_first_load_onto_a_board_without_the_loader(void)
{
    /* Firmware 0.1.0, from before the loader, used these two values for the
     * trip into the chip's loader. A board running it is given the loader
     * that way, so the loader has to pick the trip up where 0.1.0 left it. */
    CHECK(FR_BOOT_REQUEST_CHIP == 0xB007104Du);
    CHECK(FR_BOOT_IN_CHIP_LOADER == 0x10ADE41Bu);
    uint32_t word = 0x10ADE41Bu; /* 0.1.0 wrote it and jumped to the chip's loader */
    CHECK(start(&word, JUMPED_TO) == FR_BOOT_RESET);
    CHECK(start(&word, SOFTWARE) == FR_BOOT_RUN);
    CHECK(fr_boot_left(&word) == FR_BOOT_LEFT_CHIPS);
}

static void test_asked_before_memory_is_set_up(void)
{
    /* The loader asks one question in its very first instructions: has the
     * chip's own loader just jumped here? The answer has to be the same one
     * the whole decision gives, for every word and every kind of start, and
     * asking must change nothing. */
    const uint32_t values[] = {0,
                               GARBAGE,
                               0xFFFFFFFFu,
                               FR_BOOT_REQUEST_CHIP,
                               FR_BOOT_REQUEST_STAY,
                               FR_BOOT_IN_CHIP_LOADER,
                               FR_BOOT_LEFT_CHIP_LOADER,
                               FR_BOOT_LEFT_LOADER};
    for (unsigned i = 0; i < sizeof values / sizeof values[0]; i++) {
        for (unsigned bits = 0; bits < 8; bits++) {
            bool software = (bits & 1u) != 0, any = (bits & 2u) != 0, mapped = (bits & 4u) != 0;
            uint32_t word = values[i];
            bool early = fr_boot_jumped_from_chip_loader(word, any, mapped);
            CHECK(early == (fr_boot_decide(&word, software, any, mapped) == FR_BOOT_RESET));
            if (early) {
                CHECK(word == values[i]);
            }
        }
    }
    /* The two starts it is there for. */
    CHECK(fr_boot_jumped_from_chip_loader(FR_BOOT_IN_CHIP_LOADER, false, false));
    CHECK(fr_boot_jumped_from_chip_loader(GARBAGE, true, true));
    /* And the usual ones, which it leaves to the rest. */
    CHECK(!fr_boot_jumped_from_chip_loader(GARBAGE, true, false));
    CHECK(!fr_boot_jumped_from_chip_loader(FR_BOOT_IN_CHIP_LOADER, true, false));
    CHECK(!fr_boot_jumped_from_chip_loader(FR_BOOT_REQUEST_STAY, true, false));
}

static void test_firmware_that_hangs_at_its_start(void)
{
    uint32_t strikes = GARBAGE; /* power-up: whatever RAM holds is no count */

    /* An ordinary start, and a hundred more. */
    CHECK(!fr_boot_struck_out(&strikes, false));
    for (int i = 0; i < 100; i++) {
        CHECK(!fr_boot_struck_out(&strikes, false));
    }

    /* The watchdog ends a start, and the next, and the next: the third
     * time the loader keeps the chip. */
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(fr_boot_struck_out(&strikes, true));
    /* The count starts again there: told to run the firmware, or reset by
     * hand, the loader gives it three more starts. */
    CHECK(strikes == 0);
    CHECK(!fr_boot_struck_out(&strikes, false));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(fr_boot_struck_out(&strikes, true));

    /* Two, and then a reset of another kind: back to none. */
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, false));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(fr_boot_struck_out(&strikes, true));

    /* Two, and then the firmware runs long enough to say it is well: a
     * watchdog reset a week later is a first one. */
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, true));
    fr_boot_well(&strikes);
    CHECK(strikes == 0);
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(!fr_boot_struck_out(&strikes, true));
    CHECK(fr_boot_struck_out(&strikes, true));

    /* Power-up straight into a watchdog reset is not a thing that happens,
     * but whatever RAM held counts for nothing: it is a first one. */
    const uint32_t junk[] = {GARBAGE, 0xFFFFFFFFu, 0x00000002u, 0x57A1E4FFu, FR_BOOT_LEFT_LOADER, FR_BOOT_REQUEST_STAY};
    for (unsigned i = 0; i < sizeof junk / sizeof junk[0]; i++) {
        strikes = junk[i];
        CHECK(!fr_boot_struck_out(&strikes, true));
        CHECK(!fr_boot_struck_out(&strikes, true));
        CHECK(fr_boot_struck_out(&strikes, true));
    }
    /* A count that RAM could not hold by counting is taken as it reads, and
     * ends the same way: at the next watchdog reset, not never. */
    strikes = FR_BOOT_STRIKES_TAG | 0xFFu;
    CHECK(fr_boot_struck_out(&strikes, true));

    /* The count is not one of the words the first kept word takes. */
    const uint32_t words[] = {FR_BOOT_REQUEST_CHIP, FR_BOOT_REQUEST_STAY, FR_BOOT_IN_CHIP_LOADER,
                              FR_BOOT_LEFT_CHIP_LOADER, FR_BOOT_LEFT_LOADER};
    for (unsigned i = 0; i < sizeof words / sizeof words[0]; i++) {
        CHECK((words[i] & 0xFFFFFF00u) != FR_BOOT_STRIKES_TAG);
    }
}

static void test_the_values(void)
{
    const uint32_t values[] = {FR_BOOT_REQUEST_CHIP, FR_BOOT_REQUEST_STAY, FR_BOOT_IN_CHIP_LOADER,
                               FR_BOOT_LEFT_CHIP_LOADER, FR_BOOT_LEFT_LOADER};
    const unsigned count = sizeof values / sizeof values[0];
    for (unsigned i = 0; i < count; i++) {
        CHECK(values[i] != 0 && values[i] != 0xFFFFFFFFu); /* not what cleared or erased memory holds */
        for (unsigned j = i + 1; j < count; j++) {
            CHECK(values[i] != values[j]);
            /* No two are one bit apart: a single flipped bit in RAM does not
             * turn one into another. */
            uint32_t diff = values[i] ^ values[j];
            CHECK((diff & (diff - 1)) != 0);
        }
    }
}

int main(void)
{
    test_ordinary_starts();
    test_into_the_loader_and_back();
    test_out_of_the_loader_by_hand();
    test_into_the_chips_loader_and_out_by_its_watchdog();
    test_out_of_the_chips_loader_by_hand();
    test_out_of_the_chips_loader_by_its_jump();
    test_started_with_boot_held();
    test_a_request_does_not_wait();
    test_reset_before_the_cause_was_read();
    test_the_first_load_onto_a_board_without_the_loader();
    test_asked_before_memory_is_set_up();
    test_firmware_that_hangs_at_its_start();
    test_the_values();
    printf("%d checks, %d failed\n", checks, failures);
    return failures ? 1 : 0;
}
