# Sourced by prepare.sh. The shared game installation is always read-only.
export MEITOU_HOME_MAP="$source_dir/data/newland/land/fullmap.tif"
mod="$KENSHI_PATH/mods/PlanetCircuit"
planet_id=$(sha256sum < "$MEITOU_MARS" | cut -d' ' -f1)
if [[ "$MEITOU_FACE" != PositiveY ]]; then
    # Preserve art, scripts and record definitions. No original zone buildings, roads or town placements.
    mkdir -p "$KENSHI_PATH/data/newland/leveldata"
    for item in "$source_dir/data"/*; do
        [[ ${item##*/} == newland ]] || ln -s "$item" "$KENSHI_PATH/data/"
    done
    ln -s "$source_dir/data/newland/Assets" "$KENSHI_PATH/data/newland/"
    land="$KENSHI_PATH/data/newland/land"
    mkdir -p "$land/navtiles"
    for item in "$source_dir/data/newland/land"/*; do
        case "${item##*/}" in navtiles|fullmap.tif|features.dat|fogfeatures.dat) continue ;; esac
        ln -s "$item" "$land/"
    done
    if [[ "$MEITOU_FACE" == PositiveX ]]; then
        ln -s "$MEITOU_MARS" "$mod/surface.tif"
    else
        "${NODE:-node}" -e '
            const fs = require("node:fs");
            const path = process.argv[1];
            const n = 16385;
            const header = require("./tools/MarsTerrain/terrain.js").tiffHeader(n);
            fs.writeFileSync(path, header);
            fs.truncateSync(path, header.length + 2*n*n);
        ' "$mod/surface.tif"
    fi
    ln -s "$mod/surface.tif" "$land/fullmap.tif"
    cat > "$mod/RE_Kenshi.json" <<'JSON'
{"FileRebinds":{"data/newland/land/fullmap.tif":"$(modroot \"PlanetCircuit\")/surface.tif"}}
JSON
fi
# The host hashes meitou.json for multiplayer. Include the face and external terrain inputs.
python3 - "$mod/meitou.json" "$planet_id" <<'PY'
import hashlib, json, os, pathlib, sys
manifest = pathlib.Path(sys.argv[1])
data = json.loads(manifest.read_text())
digest = hashlib.sha256(sys.argv[2].encode())
for suffix in ("", ".wet"):
    digest.update(pathlib.Path(os.environ["MEITOU_CLIMATE"] + suffix).read_bytes())
digest.update(os.environ["MEITOU_SITE"].encode())
data["version"] = "1.0.0+" + os.environ["MEITOU_FACE"] + "." + digest.hexdigest()
manifest.write_text(json.dumps(data) + "\n")
PY
