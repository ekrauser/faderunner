# Builds and runs the firmware core's tests on the PC. Needs only a C compiler.
#   make -C firmware/test/host

CORE := ../../components/fr_core
CFLAGS := -std=c11 -Wall -Wextra -Werror -pedantic -O1 -g -I$(CORE)/include
SRC := test_main.c $(wildcard $(CORE)/src/*.c)
BUILD := build

.PHONY: test clean
test: $(BUILD)/test_core
	./$(BUILD)/test_core

$(BUILD)/test_core: $(SRC) $(wildcard $(CORE)/include/*.h)
	@mkdir -p $(BUILD)
	$(CC) $(CFLAGS) -o $@ $(SRC) -lm

clean:
	rm -rf $(BUILD)
