# Firmware for the assembled board (STM32F072RBT6), and the loader that
# sits ahead of it in flash. docs/firmware.md has the toolchain and the
# flashing steps; docs/loader.md has the loader.
#
#   make            build the firmware (build/faderunner.bin), the loader
#                   (build/loader/loader.bin) and the two together
#                   (build/faderunner-full.bin)
#   make test       run the tests on the PC
#   make test-flash load the image with the Windows app's own client into
#                   the loader's own logic running on the PC; needs the app
#                   built, touches no board
#   make sim        run the loader and the firmware in the Renode emulator
#                   and check what they do
#   make preview    draw every screen of the displays as PNGs in build/preview,
#                   or in the folder OUT names (needs uv)
#   make flash      load the firmware through the loader, over the board's
#                   own USB serial port: any USB port, no button
#   make recover HUB=1
#                   load the loader and the firmware together through the
#                   chip's own loader (recover.py, usbipd, dfu-util): for a
#                   board that has no loader yet, a new loader, or a loader
#                   that does not answer. Behind a USB hub only, which is
#                   what HUB=1 says
#   make monitor    open the board's serial console, its second serial port;
#                   Ctrl-A Ctrl-X leaves
#   make clean

BUILD := build
TARGET := $(BUILD)/faderunner
LOADER := $(BUILD)/loader/loader
FULL := $(BUILD)/faderunner-full.bin
PORT ?= /dev/ttyACM1

CROSS := arm-none-eabi-
CC := $(CROSS)gcc
OBJCOPY := $(CROSS)objcopy
SIZE := $(CROSS)size

TP := third_party
TUSB := $(TP)/tinyusb/src

# The protocol and the device's side of it: plain C shared with the tests in
# firmware/test/host, built here with this project's own warnings.
CORE := ../components/fr_core
CORE_SRC := $(CORE)/src/fr_protocol.c $(CORE)/src/fr_device.c $(CORE)/src/fr_control.c

# The program, the two files that touch the chip, and the logic with no
# hardware in it.
LOGIC := src/fr_power.c src/fr_motion.c src/fr_settings.c src/fr_display.c
SRC := src/main.c src/board.c src/usb.c src/fr_header.c $(LOGIC)
SRC_TP := \
	$(TUSB)/tusb.c \
	$(TUSB)/common/tusb_fifo.c \
	$(TUSB)/device/usbd.c \
	$(TUSB)/class/cdc/cdc_device.c \
	$(TUSB)/portable/st/stm32_fsdev/dcd_stm32_fsdev.c \
	$(TUSB)/portable/st/stm32_fsdev/fsdev_common.c
# The firmware's alone: the loader has no MIDI port.
SRC_TP_MIDI := $(TUSB)/class/midi/midi_device.c
STARTUP := $(TP)/cmsis-device-f0/Source/Templates/gcc/startup_stm32f072xb.s
# One linker script for both programs, run through the C preprocessor so
# that its addresses are src/fr_layout.h's.
LDSCRIPT := $(BUILD)/faderunner.ld
LDSCRIPT_LOADER := $(BUILD)/loader/loader.ld

CPU := -mcpu=cortex-m0 -mthumb
INC_CHIP := -I$(TUSB) -I$(TP)/cmsis-device-f0/Include -I$(TP)/cmsis-core/Include
INC := -Isrc -I$(CORE)/include $(INC_CHIP)
CFLAGS_ALL := $(CPU) -std=gnu11 -Os -g -ffunction-sections -fdata-sections -fno-common \
	-DSTM32F072xB -MMD -MP
CFLAGS := $(CFLAGS_ALL) $(INC)
# This project's own files have to be clean; the outside code is built as it comes.
WARN := -Wall -Wextra -Werror -Wshadow -Wundef
LDFLAGS_ALL := $(CPU) --specs=nano.specs --specs=nosys.specs -Wl,--gc-sections
LDFLAGS := $(LDFLAGS_ALL) -T$(LDSCRIPT) -Wl,-Map=$(TARGET).map -lm

OBJ := $(SRC:%.c=$(BUILD)/%.o)
OBJ_CORE := $(CORE_SRC:$(CORE)/src/%.c=$(BUILD)/core/%.o)
OBJ_TP := $(SRC_TP:%.c=$(BUILD)/%.o) $(SRC_TP_MIDI:%.c=$(BUILD)/%.o)
OBJ_S := $(BUILD)/startup.o

.PHONY: all test test-flash preview sim flash recover monitor clean deps
all: $(TARGET).bin $(LOADER).bin $(FULL)
	@$(SIZE) $(LOADER).elf $(TARGET).elf

deps:
	./deps.sh

$(TP)/tinyusb/src/tusb.c $(STARTUP):
	./deps.sh

$(OBJ): $(BUILD)/%.o: %.c | $(STARTUP)
	@mkdir -p $(dir $@)
	$(CC) $(CFLAGS) $(WARN) -c $< -o $@

$(OBJ_CORE): $(BUILD)/core/%.o: $(CORE)/src/%.c
	@mkdir -p $(dir $@)
	$(CC) $(CFLAGS) $(WARN) -c $< -o $@

$(OBJ_TP): $(BUILD)/%.o: %.c
	@mkdir -p $(dir $@)
	$(CC) $(CFLAGS) -c $< -o $@

$(OBJ_S): $(STARTUP)
	@mkdir -p $(dir $@)
	$(CC) $(CPU) -c $< -o $@

$(LDSCRIPT): stm32f072rb.ld src/fr_layout.h
	@mkdir -p $(dir $@)
	$(CC) -E -P -x c -Isrc $< -o $@

$(LDSCRIPT_LOADER): stm32f072rb.ld src/fr_layout.h
	@mkdir -p $(dir $@)
	$(CC) -E -P -x c -Isrc -DFR_LINK_LOADER $< -o $@

$(TARGET).elf: $(OBJ) $(OBJ_CORE) $(OBJ_TP) $(OBJ_S) $(LDSCRIPT)
	$(CC) $(OBJ) $(OBJ_CORE) $(OBJ_TP) $(OBJ_S) $(LDFLAGS) -o $@

# The image as the linker left it has no length in its header and no
# checksum; tools/fr_image.py adds both. Only the finished one is loaded.
$(TARGET)-raw.bin: $(TARGET).elf
	$(OBJCOPY) -O binary $< $@

$(TARGET).bin: $(TARGET)-raw.bin tools/fr_image.py src/fr_layout.h
	python3 tools/fr_image.py seal $< $@

# The loader (docs/loader.md): its own program, in the first 16 KB of flash.
# It shares the firmware's USB stack, built here with the loader's settings
# (loader/tusb_config.h: one serial port), and the image check.
LOADER_DIR := $(BUILD)/loader
LOADER_SRC := loader/main.c loader/chip.c loader/usb.c loader/fr_loader.c src/fr_image.c
LOADER_OBJ := $(LOADER_SRC:%.c=$(LOADER_DIR)/%.o)
LOADER_OBJ_TP := $(SRC_TP:%.c=$(LOADER_DIR)/%.o)
LOADER_CFLAGS := $(CFLAGS_ALL) -Iloader -Isrc $(INC_CHIP)

$(LOADER_OBJ): $(LOADER_DIR)/%.o: %.c | $(STARTUP)
	@mkdir -p $(dir $@)
	$(CC) $(LOADER_CFLAGS) $(WARN) -c $< -o $@

$(LOADER_OBJ_TP): $(LOADER_DIR)/%.o: %.c
	@mkdir -p $(dir $@)
	$(CC) $(LOADER_CFLAGS) -c $< -o $@

$(LOADER).elf: $(LOADER_OBJ) $(LOADER_OBJ_TP) $(OBJ_S) $(LDSCRIPT_LOADER)
	$(CC) $(LOADER_OBJ) $(LOADER_OBJ_TP) $(OBJ_S) $(LDFLAGS_ALL) -T$(LDSCRIPT_LOADER) -Wl,-Map=$(LOADER).map -o $@

$(LOADER).bin: $(LOADER).elf
	$(OBJCOPY) -O binary $< $@

# All of flash from its first byte: the loader, padded to its 16 KB, then
# the firmware. For the chip's own loader (make recover).
$(FULL): $(LOADER).bin $(TARGET).bin tools/fr_image.py
	python3 tools/fr_image.py join $(LOADER).bin $(TARGET).bin $@

# On the PC, with the same strictness as firmware/test/host: each piece of
# logic by itself (the power rules, the start-up decision, the loader,
# moving a fader, the kept settings, the displays' pictures), then the whole
# program against a pretend board.
HOST_CC := cc -std=c11 -Wall -Wextra -Werror -pedantic -Wshadow -O1 -g -Isrc -I$(CORE)/include
HOST_H := $(wildcard src/*.h $(CORE)/include/*.h)

$(BUILD)/host/test_power: test/test_power.c src/fr_power.c $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/test_power.c src/fr_power.c

$(BUILD)/host/test_boot: test/test_boot.c $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/test_boot.c

$(BUILD)/host/test_loader: test/test_loader.c loader/fr_loader.c loader/fr_loader.h src/fr_image.c $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/test_loader.c loader/fr_loader.c src/fr_image.c

$(BUILD)/host/test_motion: test/test_motion.c src/fr_motion.c $(CORE)/src/fr_control.c $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/test_motion.c src/fr_motion.c $(CORE)/src/fr_control.c -lm

$(BUILD)/host/test_settings: test/test_settings.c src/fr_settings.c src/fr_motion.c $(CORE_SRC) $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/test_settings.c src/fr_settings.c src/fr_motion.c $(CORE_SRC) -lm

$(BUILD)/host/test_display: test/test_display.c src/fr_display.c $(CORE_SRC) $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/test_display.c src/fr_display.c $(CORE_SRC) -lm

$(BUILD)/host/test_main: test/test_main.c src/main.c $(LOGIC) $(CORE_SRC) $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -Dmain=faderunner_main -c src/main.c -o $(BUILD)/host/main.o
	$(HOST_CC) -o $@ test/test_main.c $(BUILD)/host/main.o $(LOGIC) $(CORE_SRC) -lm

HOST_TESTS := test_power test_boot test_loader test_motion test_settings test_display test_main

test: $(HOST_TESTS:%=$(BUILD)/host/%)
	@for t in $(HOST_TESTS); do echo $$t; ./$(BUILD)/host/$$t || exit 1; done

# The displays' screens, by the firmware's own renderer (tools/preview.c).
OUT ?= $(BUILD)/preview

$(BUILD)/host/preview: tools/preview.c src/fr_display.c $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ tools/preview.c src/fr_display.c

preview: $(BUILD)/host/preview
	./$< > $(BUILD)/host/preview.bin
	uv run -q tools/preview.py $(BUILD)/host/preview.bin $(OUT) $(if $(BEFORE),--before $(BEFORE))

# The same two programs for the Renode emulator: everything but usb.c and
# the USB stack, with each serial port on a UART (sim/usb_sim.c for the
# firmware's two and its MIDI port, sim/loader_usb_sim.c for the loader's one). The firmware
# is linked where the board's is and finished the same way, so the loader
# there checks it and starts it as it would on the chip.
SIM := $(BUILD)/sim
SIM_SRC := src/main.c src/board.c src/fr_header.c $(LOGIC) sim/usb_sim.c
SIM_OBJ := $(SIM_SRC:%.c=$(SIM)/%.o)
SIM_LOADER_SRC := loader/main.c loader/chip.c loader/fr_loader.c src/fr_image.c sim/loader_usb_sim.c
SIM_LOADER_OBJ := $(SIM_LOADER_SRC:%.c=$(SIM)/loader/%.o)

$(SIM_OBJ): $(SIM)/%.o: %.c | $(STARTUP)
	@mkdir -p $(dir $@)
	$(CC) $(CFLAGS) $(WARN) -c $< -o $@

$(SIM_LOADER_OBJ): $(SIM)/loader/%.o: %.c | $(STARTUP)
	@mkdir -p $(dir $@)
	$(CC) $(LOADER_CFLAGS) $(WARN) -c $< -o $@

$(SIM)/faderunner-sim.elf: $(SIM_OBJ) $(OBJ_CORE) $(OBJ_S) $(LDSCRIPT)
	$(CC) $(SIM_OBJ) $(OBJ_CORE) $(OBJ_S) $(LDFLAGS:$(TARGET).map=$(SIM)/faderunner-sim.map) -o $@

$(SIM)/faderunner-sim.bin: $(SIM)/faderunner-sim.elf tools/fr_image.py
	$(OBJCOPY) -O binary $< $(SIM)/faderunner-sim-raw.bin
	python3 tools/fr_image.py seal $(SIM)/faderunner-sim-raw.bin $@

$(SIM)/loader-sim.elf: $(SIM_LOADER_OBJ) $(OBJ_S) $(LDSCRIPT_LOADER)
	$(CC) $(SIM_LOADER_OBJ) $(OBJ_S) $(LDFLAGS_ALL) -T$(LDSCRIPT_LOADER) -Wl,-Map=$(SIM)/loader-sim.map -o $@

$(SIM)/chip-loader-stub.bin: sim/chip_loader_stub.s
	@mkdir -p $(dir $@)
	$(CC) $(CPU) -c $< -o $(SIM)/chip-loader-stub.o
	$(CROSS)ld -Ttext=0x1FFFC800 $(SIM)/chip-loader-stub.o -o $(SIM)/chip-loader-stub.elf
	$(OBJCOPY) -O binary $(SIM)/chip-loader-stub.elf $@

# What a PC sends to load that image, as steps of the scenario.
$(SIM)/whole.resc: $(SIM)/faderunner-sim.bin sim/make_load.py
	python3 sim/make_load.py $< $@ $(SIM)/cut.resc

# Runs them there through sim/scenario.resc and checks the result. The first
# run fetches Renode into third_party/ (sim/get-renode.sh).
RENODE ?= $(TP)/renode/renode

$(TP)/renode/renode:
	./sim/get-renode.sh

# Two runs. The first is the two programs built for the emulator, through
# the whole scenario. The second is the two images built for the board, as
# far as they go without USB: the loader's jump into the firmware, and the
# loader staying when there is none (sim/board_builds.resc).
sim: $(SIM)/loader-sim.elf $(SIM)/faderunner-sim.bin $(SIM)/chip-loader-stub.bin $(SIM)/whole.resc $(LOADER).elf $(TARGET).bin | $(RENODE)
	$(RENODE) --disable-gui --console --plain -e '$$loader_elf=@$(abspath $(SIM)/loader-sim.elf); $$image=@$(abspath $(SIM)/faderunner-sim.bin); $$stub=@$(abspath $(SIM)/chip-loader-stub.bin); $$whole=@$(abspath $(SIM)/whole.resc); $$cut=@$(abspath $(SIM)/cut.resc); $$uart=@$(abspath $(SIM)/uart.log); $$app=@$(abspath $(SIM)/app.log); $$loader=@$(abspath $(SIM)/loader.log); $$midi=@$(abspath $(SIM)/midi.log); $$hang=0x'$$($(CROSS)nm $(SIM)/faderunner-sim.elf | awk '$$3=="Default_Handler"{print $$1}')'; include @$(abspath sim/scenario.resc)' > $(SIM)/renode.log 2>&1
	python3 sim/check.py $(SIM)/renode.log $(SIM)/uart.log $(SIM)/app.log $(SIM)/loader.log $(SIM)/faderunner-sim.bin $(SIM)/midi.log
	$(RENODE) --disable-gui --console --plain -e '$$loader_elf=@$(abspath $(LOADER).elf); $$image=@$(abspath $(TARGET).bin); $$first=0x'$$($(CROSS)nm $(TARGET).elf | awk '$$3=="Reset_Handler"{print $$1}')'; $$main=0x'$$($(CROSS)nm $(TARGET).elf | awk '$$3=="main"{print $$1}')'; include @$(abspath sim/board_builds.resc)' > $(SIM)/renode-builds.log 2>&1
	python3 sim/check_builds.py $(SIM)/renode-builds.log

# Through the loader, with the Windows app's --flash: it asks the firmware
# to restart into the loader, sends the image, checks every block, and waits
# for the new firmware. No usbipd, and any USB port.
APP := ../../app/Faderunner.App/bin/Debug/net10.0-windows

flash: $(TARGET).bin
	@test -f $(APP)/Faderunner.dll || { echo "the Windows app is not built: dotnet.exe build, in app/"; exit 1; }
	cd $(APP) && dotnet.exe Faderunner.dll --flash "$$(wslpath -w $(abspath $(TARGET).bin))"

# The Windows app's own client against the loader's own logic, running on
# the PC with pretend flash: the image is loaded through the two joined by
# their standard input and output, once as it comes and once with every
# seventh answer lost, and what lands in flash is compared with the file.
# Needs the app built; touches no board.
$(BUILD)/host/loader_host: test/loader_host.c loader/fr_loader.c loader/fr_loader.h src/fr_image.c $(HOST_H)
	@mkdir -p $(dir $@)
	$(HOST_CC) -o $@ test/loader_host.c loader/fr_loader.c src/fr_image.c

test-flash: $(BUILD)/host/loader_host $(TARGET).bin
	@test -f $(APP)/Faderunner.dll || { echo "the Windows app is not built: dotnet.exe build, in app/"; exit 1; }
	python3 test/flash_pipe.py $(abspath $(BUILD)/host/loader_host) $(APP) $(abspath $(TARGET).bin) $(abspath $(BUILD)/host/flashed.bin)
	python3 test/flash_pipe.py $(abspath $(BUILD)/host/loader_host) $(APP) $(abspath $(TARGET).bin) $(abspath $(BUILD)/host/flashed-lossy.bin) 7

# Through the chip's own loader (0483:df11): recover.py does the whole
# trip, over to WSL with usbipd, dfu-util, and out again. It writes the
# loader as well as the firmware. With the board behind a USB hub, never on
# the workstation's USB-C port (docs/firmware.md): recover.py does nothing
# until HUB=1 says the board is on such a port.
recover: $(FULL)
	python3 recover.py $(if $(HUB),--behind-a-hub) $(FULL)

monitor:
	picocom --quiet --baud 115200 $(PORT)

clean:
	rm -rf $(BUILD)

-include $(OBJ:.o=.d) $(OBJ_CORE:.o=.d) $(OBJ_TP:.o=.d) $(SIM_OBJ:.o=.d) $(SIM_LOADER_OBJ:.o=.d) $(LOADER_OBJ:.o=.d) $(LOADER_OBJ_TP:.o=.d)
