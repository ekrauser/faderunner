#!/bin/sh
# Fetches the Renode emulator (MIT licence, github.com/renode/renode) into
# third_party/renode, at a fixed release, and checks the download against the
# checksum of the copy this was first run with (2026-12-20). About 200 MB
# unpacked; it carries its own runtime and installs nothing outside this folder.
set -eu
cd "$(dirname "$0")/.."

version=1.17.1
sha256=ac94177678f0ad8f76f0a95bb1b8ad666b448d9a71545b1a06c80b3a847f8d9c
dir=third_party/renode
archive=third_party/renode-$version.tar.gz

if [ -x "$dir/renode" ]; then
    exit 0
fi
if [ -e "$dir" ]; then
    echo "$dir is there but has no renode in it. Delete it and run this again." >&2
    exit 1
fi
mkdir -p third_party
echo "fetching Renode $version"
curl -fsSL -o "$archive" "https://github.com/renode/renode/releases/download/v$version/renode-$version.linux-portable.tar.gz"
if ! echo "$sha256  $archive" | sha256sum -c - >/dev/null; then
    echo "$archive does not match the expected checksum; not unpacking it." >&2
    exit 1
fi
mkdir "$dir"
tar xzf "$archive" -C "$dir" --strip-components=1
rm -f "$archive"
