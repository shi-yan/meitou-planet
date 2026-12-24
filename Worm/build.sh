#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
bin=${MEITOU_BIN:-"$PWD/src/Meitou.Game/bin/Debug/net11.0"}
sdk=${DOTNET_ROOT:-"$HOME/.dotnet"}
work=$(mktemp -d)
mkdir -p mods/Gallowmaw

refs=()
for lib in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll "$bin"/Meitou.{Core,Data}.dll; do
    refs+=("-r:$lib")
done
compiler=("$sdk"/sdk/11.*/Roslyn/bincore/csc.dll)
"$sdk/dotnet" "${compiler[-1]}" -nologo -warnaserror+ "-out:$work/Gallowmaw.dll" "${refs[@]}" Worm/Gallowmaw.cs
"$sdk/dotnet" exec --runtimeconfig "$bin/MeitouClient.runtimeconfig.json" --depsfile "$bin/MeitouClient.deps.json" "$work/Gallowmaw.dll"

if [[ ${1:-} != --data-only ]]; then
    "${BLENDER:-blender}" -b --factory-startup Worm/Grub.blend --python-exit-code 1 -P Worm/export_ogre.py
fi

cd mods
zip -q -X ../Worm/Gallowmaw.zip Gallowmaw/Gallowmaw.{mod,mesh,skeleton} Gallowmaw/Gallowmaw_{color,normal}.png
