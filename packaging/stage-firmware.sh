#!/usr/bin/env bash
# Puts a firmware binary where the setup page looks for it, with its manifest.
# For a development checkout: pio run in WallISetup/, then
#   packaging/stage-firmware.sh WallISetup/.pio/build/nodemcuv2/firmware.bin WallIServer/src/WallIServer/wwwroot/firmware
set -euo pipefail

if [[ $# -ne 2 ]]; then
  echo "Usage: $0 <firmware.bin> <destination folder>" >&2
  exit 2
fi
image=$1 dest=$2
file=walli-nodemcuv2.bin
ini="$(dirname "${BASH_SOURCE[0]}")/../WallISetup/platformio.ini"

version=$(sed -n 's/.*-D FW_VERSION=\\"\([^\\"]*\)\\".*/\1/p' "$ini")
if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "No FW_VERSION in $ini" >&2
  exit 1
fi

mkdir -p "$dest"
install -m 0644 "$image" "$dest/$file"
size=$(wc -c < "$dest/$file" | tr -d ' ')
sha256=$(shasum -a 256 "$dest/$file" | cut -d ' ' -f 1)
printf '{"version":"%s","chip":"ESP8266","file":"%s","size":%s,"sha256":"%s"}\n' \
  "$version" "$file" "$size" "$sha256" > "$dest/manifest.json"
echo "Firmware $version ($size bytes) in $dest"
