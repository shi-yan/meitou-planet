#!/usr/bin/env bash
set -euo pipefail
source "$(dirname "$0")/prepare.sh"
export MEITOU_CROSSING=1
export MEITOU_DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/Meitou-PlanetCircuit${MEITOU_HYBRID:+-Mars}"
mkdir -p "$MEITOU_DATA_DIR"
"$MEITOU_BIN/MeitouClient" --windowed --size 1280x720 --new-game Wanderer --mods-cfg "$work/mods.cfg" \
    --time 12 --yaw 0 --pitch 32 --distance 430 --radius 0.6 --control-port "${MEITOU_CONTROL_PORT:-0}" --fps-limit 60 "$@"
