#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")"
dir="${1:?Pass an absolute output directory}"
mkdir -p "$dir"
cp index.html terrain.js app.js "$dir/"
base=https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived
paths=(meg016/megt90n000eb.img meg128/megt00n270hb.img meg128/megt00n180hb.img)
if [[ ${2:-} == --all ]]; then
    paths+=(meg128/megt{88n,44n,00n,44s}{000,090,180,270}hb.img)
fi
for path in "${paths[@]}"; do
    file="$dir/${path##*/}"
    size=129761280
    if [[ $path == meg016/* ]]; then size=33177600; fi
    if [[ ! -f "$file" ]]; then
        curl -fsSL --retry 2 "$base/$path" -o "$file.part"
        [[ $(wc -c < "$file.part") -eq $size ]] || { echo "Incomplete $path" >&2; exit 1; }
        mv "$file.part" "$file"
    fi
    [[ $(wc -c < "$file") -eq $size ]] || { echo "Wrong size for $file" >&2; exit 1; }
done
python3 - "$dir" <<'PY'
import sys, pathlib, base64
root = pathlib.Path(sys.argv[1])
with (root/'grids.js').open('wb') as out:
    out.write(b'const maps = [null,{}];\n')
    for name, tile in [('megt90n000eb',None),('megt00n270hb',11),('megt00n180hb',10)]:
        raw=(root/(name+'.img')).read_bytes()
        size=len(raw)
        out.write(b'{const b=new Uint8Array(%d);\n'%size)
        out.write(b"const unpack=s=>Uint8Array.fromBase64 ? Uint8Array.fromBase64(s) : Uint8Array.from(atob(s),c=>c.charCodeAt(0));\n")
        for i in range(0,size,786432):
            out.write(b'b.set(unpack("'+base64.b64encode(raw[i:i+786432])+b'"),%d);\n'%i)
        if tile is None:
            out.write(b'maps[0]=decode(b,16);}\n')
        else:
            out.write(b'maps[1][%d]=decode(b,128).data;}\n'%tile)
PY
