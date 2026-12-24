# Sourced by the two PlanetCircuit entry points. Keep game data and saves isolated.
cd "$(dirname "$0")/../.."
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
source_dir="${KENSHI_PATH:-$(python3 -c 'import json; print(json.load(open("meitou.local.json"))["kenshiPath"])')}"
source_dir=$(realpath "$source_dir")
[[ -d "$source_dir/data" ]] || { echo "Cannot locate Kenshi data" >&2; exit 1; }
if [[ -z "${MEITOU_MARS:-}" ]]; then
    candidates=(Mars-*.tif)
    if (( ${#candidates[@]} > 1 )); then
        echo "Choose a heightmap with MEITOU_MARS=/path/to/map.tif" >&2
        exit 1
    fi
    if [[ -f "${candidates[0]}" ]]; then MEITOU_MARS="${candidates[0]}"; fi
fi
if [[ -n "${MEITOU_MARS:-}" ]]; then
    [[ -r "$MEITOU_MARS" ]] || { echo "Cannot read $MEITOU_MARS" >&2; exit 1; }
    export MEITOU_MARS="$(realpath "$MEITOU_MARS")"
fi
bin="${MEITOU_BIN:-src/Meitou.Game/bin/Release/net11.0}"
export MEITOU_BIN="$(realpath "$bin")"
[[ -x "$MEITOU_BIN/MeitouClient" ]] || { echo "Build Meitou.Game in Release first" >&2; exit 1; }
if [[ -z "${MEITOU_FACE:-}" ]] && pgrep -x MeitouClient >/dev/null; then echo "Close MeitouClient first" >&2; exit 1; fi

work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
if [[ "${MEITOU_HYBRID:-}" == 1 ]]; then
    : "${MEITOU_MARS:?Place a Mars explorer TIFF in the repository root}"
    export MEITOU_CLIMATE="$work/biomes.raw"
    MEITOU_SITE=$("${NODE:-node}" tools/MarsTerrain/landing.cjs "$MEITOU_MARS" "$MEITOU_CLIMATE" --regions)
    export MEITOU_SITE
fi
export KENSHI_PATH="$work/install" MEITOU_DATA_DIR="$work/user"
mkdir -p "$KENSHI_PATH/mods" "$work/control" "$work/user"
for item in "$source_dir"/*; do
    if [[ ${item##*/} == data && -n "${MEITOU_FACE:-}" && "$MEITOU_FACE" != PositiveY ]]; then continue; fi
    case "${item##*/}" in mods|save|saves) continue ;; esac
    ln -s "$item" "$KENSHI_PATH/"
done
bash mods/PlanetCircuit/build.sh "$KENSHI_PATH/mods/PlanetCircuit"
echo PlanetCircuit.mod > "$work/mods.cfg"
if [[ -n "${MEITOU_FACE:-}" ]]; then source mods/PlanetCircuit/prepare-face.sh; fi
