#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")"
bin="${MEITOU_BIN:-../../src/Meitou.Game/bin/Release/net11.0}"
sdk="${DOTNET_ROOT:-$HOME/.dotnet}"
out="${1:?Pass an output directory for the Rope mod folder}"
mkdir -p "$out"
args=()
for lib in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll "$bin"/{MeitouClient,Meitou.Core,Meitou.Data,Meitou.Simulation,0Harmony}.dll; do
    args+=("-r:$lib")
done
"$sdk/dotnet" "$sdk"/sdk/11.*/Roslyn/bincore/csc.dll -nologo -nowarn:1701 -target:library -nullable:enable -optimize+ -out:"$out/Rope.dll" "${args[@]}" *.cs
cp meitou.json "$out/"
# Empty V15 container. The code mod adds its records during the data phase.
printf '\017\0\0\0\001\0\0\0\0\0\0\0' > "$out/Rope.mod"
python3 coil.py "$out"
mkdir -p "$out/icons"
cp coil.png "$out/icons/RopeCoil.png"
cp hemp.png "$out/RopeHemp.png"
