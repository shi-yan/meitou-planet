#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
bin=${MEITOU_BIN:-"$root/src/Meitou.Game/bin/Debug/net11.0"}
source "$root/mods/compile-mod.sh"
out=${1:-"$root/mods/Zeppelin/bin/Zeppelin"}
art="$root/ZeppelinDesign/Scout"
mkdir -p "$out"
compile_meitou_mod "$bin" "$out/Zeppelin.dll" "$root"/mods/Zeppelin/*.cs
cp "$root/mods/Zeppelin/meitou.json" "$art"/{Scout_{Envelope,Gondola,Hatch,Propeller}.mesh,MeitouScout.material,MeitouScout.png,pivots.json} "$out/"
# Empty V15 container for code-only mods.
printf '\017\0\0\0\001\0\0\0\0\0\0\0' > "$out/Zeppelin.mod"
