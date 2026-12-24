#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
bin=${MEITOU_BIN:-"$root/src/Meitou.Game/bin/Debug/net11.0"}
sdk=${DOTNET_ROOT:-"$HOME/.dotnet"}
out=${1:-"$root/mods/Zeppelin/bin/Zeppelin"}
art="$root/ZeppelinDesign/Scout"
mkdir -p "$out"
refs=()
for lib in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll "$bin"/{0Harmony,MeitouClient,Meitou.Core,Meitou.Data,Meitou.Simulation}.dll; do
    refs+=("-r:$lib")
done
compiler=("$sdk"/sdk/11.*/Roslyn/bincore/csc.dll)
"$sdk/dotnet" "${compiler[-1]}" -nologo -warnaserror+ -nowarn:1701 -target:library -nullable:enable -optimize+ \
    -out:"$out/Zeppelin.dll" "${refs[@]}" "$root"/mods/Zeppelin/*.cs
cp "$root/mods/Zeppelin/meitou.json" "$art"/{Scout_{Envelope,Gondola,Hatch,Propeller}.mesh,MeitouScout.material,MeitouScout.png,pivots.json} "$out/"
# Empty V15 container for code-only mods.
printf '\017\0\0\0\001\0\0\0\0\0\0\0' > "$out/Zeppelin.mod"
