#!/usr/bin/env bash
# Local single-world playtest with an isolated Meitou profile.
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export MEITOU_DATA_DIR="${MEITOU_PLANET_PROFILE:-${XDG_DATA_HOME:-$HOME/.local/share}/Meitou-Planet}"
if [[ -z "${MEITOU_PLANET_MARS:-}" && -d "$MEITOU_DATA_DIR/terrain" ]]; then
    MEITOU_PLANET_MARS="$MEITOU_DATA_DIR/terrain"
fi
if [[ -z "${MEITOU_PLANET_MARS:-}" ]]; then
    shopt -s nullglob
    maps=(Mars-*.tif)
    if (( ${#maps[@]} != 1 )); then
        echo "Set MEITOU_PLANET_MARS to a planet folder or a single 16385 × 16385 Mars heightmap." >&2
        exit 2
    fi
    MEITOU_PLANET_MARS="${maps[0]}"
fi
MEITOU_PLANET_MARS="$(realpath -e "$MEITOU_PLANET_MARS")"
export MEITOU_PLANET_MARS
mkdir -p "$MEITOU_DATA_DIR"
# Keep wind and rainfall continuous across the three equatorial charts.
if [[ -d "$MEITOU_PLANET_MARS" ]]; then
    export MEITOU_PLANET_CLIMATE="$MEITOU_DATA_DIR/planet-climate"
else
    export MEITOU_PLANET_CLIMATE="$MEITOU_DATA_DIR/mars-climate.raw"
fi
"${NODE:-node}" tools/MarsTerrain/landing.cjs "$MEITOU_PLANET_MARS" "$MEITOU_PLANET_CLIMATE" --climate-only
cfg="$MEITOU_DATA_DIR/planet-mods.cfg"
touch "$cfg"
client=src/Meitou.Game/bin/Release/net11.0/MeitouClient
if [[ ! -x "$client" ]]; then
    "$DOTNET_ROOT/dotnet" build src/Meitou.Game -c Release
fi
start=(--new-game Wanderer --time 12)
if [[ "${1:-}" == --outpost ]]; then
    shift
    if [[ ! -d "$MEITOU_PLANET_MARS" ]]; then
        echo "The Mars outpost needs the coordinated terrain directory." >&2
        exit 2
    fi
    export MEITOU_PLANET_OUTPOST=1
elif [[ "${1:-}" == --load ]]; then
    save="${2:?Supply the planet save name or folder}"
    if [[ "$save" != */* ]]; then save="$MEITOU_DATA_DIR/save/$save"; fi
    if [[ ! -f "$save/quick.save" ]]; then
        echo "Missing planet save: $save/quick.save" >&2
        exit 2
    fi
    start=(--load "$(realpath -e "$save")")
    shift 2
fi
if [[ "${1:-}" == --zeppelin ]]; then
    shift
    source mods/isolated-install.sh
    locate_kenshi_source
    work=$(mktemp -d "$(realpath "$MEITOU_DATA_DIR")/launch.XXXXXXXX")
    trap 'rm -rf -- "$work"' EXIT
    export KENSHI_PATH="$work/install" MEITOU_BIN="$PWD/${client%/*}"
    mkdir -p "$KENSHI_PATH/mods"
    link_kenshi_source
    bash mods/Zeppelin/build.sh "$KENSHI_PATH/mods/Zeppelin"
    cfg="$work/mods.cfg"
    echo Zeppelin.mod > "$cfg"
    if [[ "${1:-}" == --gallowmaw || "${1:-}" == --wildlife ]]; then
        wildlife=$1
        shift
        TMPDIR="$work" bash Worm/build.sh --landing "$KENSHI_PATH/mods/Gallowmaw" "$wildlife"
        echo Gallowmaw.mod >> "$cfg"
        if [[ "$wildlife" == --wildlife ]]; then echo Stegodigrade.mod >> "$cfg"; fi
    fi
fi
display=(--windowed)
for option in "$@"; do
    case "$option" in --headless|--no-gpu) display=() ;; esac
done
"$client" "${display[@]}" --size 1280x720 "${start[@]}" --distance 440 --pitch 32 \
    --radius 0.6 --object-distance 6500 --range-large 9500 --shadow-range 5000 --mods-cfg "$cfg" "$@"
