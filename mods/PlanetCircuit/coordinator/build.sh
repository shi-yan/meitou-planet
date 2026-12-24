#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
bin=$(realpath "${MEITOU_BIN:-../../../src/Meitou.Game/bin/Release/net11.0}")
sdk="${DOTNET_ROOT:-$HOME/.dotnet}"
out="${1:?Provide a private build directory}"
mkdir -p "$out"
refs=()
for lib in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll "$bin"/{Meitou.Core,Meitou.Data,Meitou.Simulation}.dll; do
    refs+=("-r:$lib")
done
"$sdk/dotnet" "$sdk"/sdk/11.*/Roslyn/bincore/csc.dll -nologo -nowarn:1701 -target:exe -nullable:enable -optimize+ -out:"$out/Transfer.dll" "${refs[@]}" *.cs
for lib in "$bin"/*.dll; do ln -s "$lib" "$out/"; done
cp "$bin/MeitouClient.runtimeconfig.json" "$out/Transfer.runtimeconfig.json"
