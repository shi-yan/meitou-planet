#!/usr/bin/env bash
# Local single-world playtest with an isolated Meitou profile.
set -euo pipefail
cd "$(dirname "$0")"

# Only install a complete, verified release. Keep custom terrain and the player's install separate.
install_pack() (
    local pack=$1 sha=$2 tmp archive
    if [[ -d "$assets/$pack" ]]; then return; fi

    mkdir -p "$assets"
    tmp=$(mktemp -d "$assets/.install.XXXXXXXX")
    trap 'rm -rf -- "$tmp"' EXIT
    archive="planet-$pack.zip"
    echo "Downloading $archive from $tag"
    curl --fail --location --retry 3 --progress-bar --output "$tmp/$archive" \
        "https://github.com/shi-yan/meitou-planet/releases/download/$tag/$archive"
    (cd "$tmp" && printf '%s  %s\n' "$sha" "$archive" | sha256sum -c -)
    unzip -q "$tmp/$archive" -d "$tmp/content"
    mv -T "$tmp/content" "$assets/$pack"
)

select_terrain() {
    # The client also creates this directory for generated caches on first launch.
    if [[ -z "${MEITOU_PLANET_MARS:-}" && -f "$MEITOU_DATA_DIR/terrain/+X.tif" ]]; then
        MEITOU_PLANET_MARS="$MEITOU_DATA_DIR/terrain"
    fi
    if [[ -z "${MEITOU_PLANET_MARS:-}" ]]; then
        shopt -s nullglob
        local maps=(Mars-*.tif)
        shopt -u nullglob
        if (( ${#maps[@]} == 1 )); then MEITOU_PLANET_MARS="${maps[0]}"; fi
    fi

    if [[ -z "${MEITOU_PLANET_MARS:-}" ]]; then
        install_pack terrain 8bac1918d5e070d58e82df5af963ad97405420744af4c767806338fded7ce401
        export MEITOU_PLANET_MARS="$assets/terrain/terrain"
        export MEITOU_PLANET_CLIMATE="$assets/terrain/planet-climate"
        return
    fi

    # Custom maps need matching wind and rainfall grids across the equatorial charts.
    MEITOU_PLANET_MARS="$(realpath -e "$MEITOU_PLANET_MARS")"
    export MEITOU_PLANET_MARS
    if [[ -d "$MEITOU_PLANET_MARS" ]]; then
        export MEITOU_PLANET_CLIMATE="$MEITOU_DATA_DIR/planet-climate"
    else
        export MEITOU_PLANET_CLIMATE="$MEITOU_DATA_DIR/mars-climate.raw"
    fi
    "${NODE:-node}" tools/MarsTerrain/landing.cjs "$MEITOU_PLANET_MARS" "$MEITOU_PLANET_CLIMATE" --climate-only
}

if [[ -z "${DOTNET_ROOT:-}" ]]; then
    if [[ -x "$HOME/.dotnet/dotnet" ]]; then
        DOTNET_ROOT="$HOME/.dotnet"
    elif command -v dotnet >/dev/null; then
        DOTNET_ROOT=$(dirname "$(realpath "$(command -v dotnet)")")
    else
        echo "Install the .NET 11 SDK to build MeitouClient." >&2
        exit 1
    fi
fi
export DOTNET_ROOT
export MEITOU_DATA_DIR="${MEITOU_PLANET_PROFILE:-${XDG_DATA_HOME:-$HOME/.local/share}/Meitou-Planet}"
mkdir -p "$MEITOU_DATA_DIR"
tag=planet-assets-v1
assets="$(realpath "$MEITOU_DATA_DIR")/assets/$tag"
select_terrain
cfg="$MEITOU_DATA_DIR/planet-mods.cfg"
touch "$cfg"
client=src/Meitou.Game/bin/Release/net11.0/MeitouClient
"$DOTNET_ROOT/dotnet" build src/Meitou.Game -c Release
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
    if [[ "${MEITOU_PLANET_BUILD_MODS:-0}" == 1 ]]; then
        bash mods/Zeppelin/build.sh "$KENSHI_PATH/mods/Zeppelin"
    else
        install_pack mods c2be82859e611920f057f6c10d9a523cf6ab6db0d9de15ff4597954fd6aecef8
        cp -R "$assets/mods/mods/." "$KENSHI_PATH/mods/"
    fi
    cfg="$work/mods.cfg"
    echo Zeppelin.mod > "$cfg"
    if [[ "${1:-}" == --gallowmaw || "${1:-}" == --wildlife ]]; then
        wildlife=$1
        shift
        if [[ "${MEITOU_PLANET_BUILD_MODS:-0}" == 1 ]]; then
            TMPDIR="$work" bash Worm/build.sh --landing "$KENSHI_PATH/mods/Gallowmaw" "$wildlife"
        fi
        echo Gallowmaw.mod >> "$cfg"
        if [[ "$wildlife" == --wildlife ]]; then echo Stegodigrade.mod >> "$cfg"; fi
    fi
fi
display=(--windowed)
args=()
# The client accepts a single setup string. Boost fresh Wanderers before any caller commands.
# Money takes a delta. Clear the starting purse first, even if a mod changed it.
setup="maxstats; money -9223372036854775807; money 1000000"
while (( $# )); do
    case "$1" in
        --headless|--no-gpu) display=() ;;
        --exec|--setup)
            if [[ "${start[0]}" == --new-game && $# -ge 2 ]]; then
                setup+="; $2"
                shift 2
                continue
            fi
            ;;
    esac
    args+=("$1")
    shift
done
if [[ "${start[0]}" == --new-game ]]; then start+=(--exec "$setup"); fi
set -- "${args[@]}"
"$client" "${display[@]}" --size 1280x720 "${start[@]}" --distance 440 --pitch 32 \
    --radius 0.6 --object-distance 6500 --range-large 9500 --shadow-range 5000 --mods-cfg "$cfg" "$@"
