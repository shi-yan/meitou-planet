#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")"
dir="${1:?Pass an absolute output directory}"
mkdir -p "$dir"
cp index.html terrain.js app.js "$dir/"
base=https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived
for path in meg016/megt90n000eb.img meg128/megt00n270hb.img; do
    file="$dir/${path##*/}"
    if [[ ! -f "$file" ]]; then
        curl -fsSL --retry 2 "$base/$path" -o "$file.part"
        mv "$file.part" "$file"
    fi
done
python3 - "$dir" <<'PY'
import sys, pathlib, base64
root = pathlib.Path(sys.argv[1])
with (root/'grids.js').open('wb') as out:
    out.write(b'const maps = [];\n')
    for name, ppd, size in [('megt90n000eb',16,33177600),('megt00n270hb',128,129761280)]:
        raw=(root/(name+'.img')).read_bytes()
        if len(raw)!=size: raise ValueError('Wrong PDS file length for '+name)
        out.write(b'{const b=new Uint8Array(%d);\n'%size)
        out.write(b"const unpack=s=>Uint8Array.fromBase64 ? Uint8Array.fromBase64(s) : Uint8Array.from(atob(s),c=>c.charCodeAt(0));\n")
        for i in range(0,size,786432):
            out.write(b'b.set(unpack("'+base64.b64encode(raw[i:i+786432])+b'"),%d);\n'%i)
        out.write(b'maps.push(decode(b,%d));}\n'%ppd)
PY
