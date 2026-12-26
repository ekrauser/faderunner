#!/bin/sh
# Fetches the three outside pieces the firmware builds on into third_party/,
# each at a fixed release, and checks that it is the commit expected.
#   TinyUSB           MIT          the USB stack
#   cmsis-device-f0   Apache-2.0   ST's register definitions and startup code
#   cmsis-core        Apache-2.0   Arm's Cortex-M0 definitions
set -eu
cd "$(dirname "$0")"
mkdir -p third_party

fetch() {
    name=$1 url=$2 tag=$3 commit=$4
    dir=third_party/$name
    if [ ! -d "$dir/.git" ]; then
        echo "fetching $name $tag"
        git clone --quiet --depth 1 --branch "$tag" -c advice.detachedHead=false "$url" "$dir"
    fi
    have=$(git -C "$dir" rev-parse HEAD)
    if [ "$have" != "$commit" ]; then
        echo "$dir is at $have, expected $commit ($tag). Delete it and run this again." >&2
        exit 1
    fi
}

fetch tinyusb https://github.com/hathach/tinyusb.git 0.21.0 dae3f9a366bfcddbf9dcf1b48d7500286a849539
fetch cmsis-device-f0 https://github.com/STMicroelectronics/cmsis-device-f0.git v2.3.8 f6fbbfcdc80797779a7a1eec87f1002516ef0483
fetch cmsis-core https://github.com/STMicroelectronics/cmsis-core.git v5.9.0_20250520 b7487de1303e2eb77c402432e368691e9dcfb5f0
