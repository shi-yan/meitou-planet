#!/usr/bin/env bash
set -euo pipefail
case "${1:-}" in
    kenshi) export MEITOU_FACE=PositiveY ;;
    mars) export MEITOU_FACE=PositiveX ;;
    -x) export MEITOU_FACE=NegativeX ;;
    -y) export MEITOU_FACE=NegativeY ;;
    +z) export MEITOU_FACE=PositiveZ ;;
    -z) export MEITOU_FACE=NegativeZ ;;
    *) echo 'Usage: face.sh {kenshi|mars|-x|-y|+z|-z} [Meitou options]' >&2; exit 2 ;;
esac
shift
export MEITOU_HYBRID=1 MEITOU_CROSSING=1
source "$(dirname "$0")/prepare.sh"
profile="${XDG_DATA_HOME:-$HOME/.local/share}/Meitou-PlanetCircuit-Faces/$planet_id/$MEITOU_FACE"
if [[ -n "${MEITOU_CAMPAIGN:-}" ]]; then profile="$MEITOU_CAMPAIGN/worlds/$MEITOU_FACE"; fi
export MEITOU_DATA_DIR="$profile"
mkdir -p "$profile"
exec 9>"$profile/active.lock"
flock -n 9 || { echo "Already using $profile" >&2; exit 1; }
args=(--windowed --size 1280x720 --time 12 --yaw 0 --pitch 32 --distance 430 --radius 0.6 --fps-limit 60)
start=(--new-game Wanderer)
for option in "$@"; do
    case "$option" in
        --server) args=() ;;
        --load|--connect|--new-game) start=() ;;
    esac
done
"$MEITOU_BIN/MeitouClient" "${args[@]}" "${start[@]}" --mods-cfg "$work/mods.cfg" --control-port "${MEITOU_CONTROL_PORT:-0}" "$@"
