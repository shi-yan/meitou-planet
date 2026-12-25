#!/usr/bin/env bash
# A fresh capture profile keeps the player's settings and saves separate.
set -euo pipefail
if [[ $# != 1 ]]; then
    echo "Usage: $0 <new control directory>" >&2
    exit 2
fi
mkdir -p "$(dirname "$1")"
mkdir "$1"
control=$(realpath "$1")
cd "$(dirname "$0")/.."
cache="${MEITOU_PLANET_PROFILE:-${XDG_DATA_HOME:-$HOME/.local/share}/Meitou-Planet}/capture"
mkdir -p "$cache"
cache=$(realpath "$cache")
profile=$(mktemp -d "$cache/session.XXXXXXXX")
trap 'rm -rf -- "$profile"' EXIT
printf '%s\n' '{"graphicsPreset":"Extreme"}' > "$profile/meitou.user.json"
MEITOU_PLANET_FILM=1 MEITOU_PLANET_PROFILE="$profile" ./planet.sh --zeppelin --wildlife --headless --no-audio \
    --cache-root "$cache" --upscaler taa --render-scale native \
    --reflection-samples 8 --water-waves 256 --particle-divisor 1 --anisotropy 16 \
    --control-port "${MEITOU_CONTROL_PORT:-0}" --exec 'pause;gfx "Reflection samples" 3;select --squad' | tee "$control/game.log"
