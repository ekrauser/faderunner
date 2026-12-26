/* Stands in for the chip's own loader in the emulator (make sim): Renode
 * has no copy of ST's. It is put where the real one's table is, 0x1FFFC800,
 * and does the two things that matter to the faderunner loader:
 *
 * - it counts that it was started, in a word the scenario reads;
 * - it then either stays, without feeding the watchdog the faderunner
 *   loader started as a net, or leaves the way the real one does when
 *   dfu-util tells it to: a jump to the start of flash with no reset
 *   (AN3156, 5.5). A word the scenario sets says which.
 *
 * The real loader feeds the watchdog while it stays (AN2606, Table 42);
 * this one not doing so is what a jump that went wrong looks like. */
    .syntax unified
    .cpu cortex-m0
    .thumb

    .section .text
    .word 0x20001000
    .word entry + 1
entry:
    ldr r0, =0x1FFFF00C     /* how many times this was started */
    ldr r1, [r0]
    adds r1, #1
    str r1, [r0]
    ldr r0, =0x1FFFF010     /* 0: stay. Anything else: leave */
    ldr r1, [r0]
    cmp r1, #0
    beq stay
    ldr r0, =0x08000000
    ldr r1, [r0]
    mov sp, r1
    ldr r1, [r0, #4]
    bx r1
stay:
    b stay
    .pool
