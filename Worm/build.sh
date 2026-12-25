#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
bin=${MEITOU_BIN:-"$PWD/src/Meitou.Game/bin/Debug/net11.0"}
sdk=${DOTNET_ROOT:-"$HOME/.dotnet"}
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
out=mods/Gallowmaw
destination=()
if [[ ${1:-} == --landing ]]; then
    out="${2:?Pass the isolated Gallowmaw mod directory}"
    if [[ -e "$out" ]]; then
        echo "Use a fresh directory for the landing demo." >&2
        exit 2
    fi
    destination=("$out/Gallowmaw.mod")
fi
mkdir -p "$out"

refs=()
for lib in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll "$bin"/Meitou.{Core,Data}.dll; do
    refs+=("-r:$lib")
done
compiler=("$sdk"/sdk/11.*/Roslyn/bincore/csc.dll)
"$sdk/dotnet" "${compiler[-1]}" -nologo -warnaserror+ "-out:$work/Gallowmaw.dll" "${refs[@]}" Worm/Gallowmaw.cs
generate=("$sdk/dotnet" exec --runtimeconfig "$bin/MeitouClient.runtimeconfig.json" --depsfile "$bin/MeitouClient.deps.json" "$work/Gallowmaw.dll")
"${generate[@]}" "${destination[@]}"

if [[ ${1:-} == --landing ]]; then
    source mods/compile-mod.sh
    compile_meitou_mod "$bin" "$out/Landing.dll" Worm/Landing.cs
    cp Worm/landing.json "$out/meitou.json"
    for file in Gallowmaw.{mesh,skeleton} Gallowmaw_{color,normal}.png; do
        if [[ -f Worm/Gallowmaw-SoftRim.zip ]]; then
            unzip -p Worm/Gallowmaw-SoftRim.zip "Gallowmaw/$file" > "$out/$file"
        else
            cp "mods/Gallowmaw/$file" "$out/"
        fi
    done
    if [[ ${3:-} == --wildlife ]]; then
        stego="$(dirname "$out")/Stegodigrade"
        mkdir "$stego"
        "${generate[@]}" "$stego/Stegodigrade.mod" --stegodigrade
        cp Stegodigrade/Stegodigrade.{mesh,skeleton} "$stego/"
        "${NODE:-node}" Worm/stegodigrade.cjs "$work"

        # The character shader reads gloss from diffuse alpha and normal X from normal alpha.
        for channel in color normal; do
            alpha=normal
            filter=extractplanes=r
            if [[ $channel == color ]]; then
                alpha=roughness
                filter=extractplanes=r,negate
            fi
            ffmpeg -nostdin -v error -i "$work/$channel.png" -i "$work/$alpha.png" \
                -filter_complex "[1:v]format=rgba,$filter[a];[0:v]format=rgb24[rgb];[rgb][a]alphamerge,format=rgba" \
                -frames:v 1 "$stego/Stegodigrade_$channel.png"
        done
    fi
    exit 0
fi

if [[ ${1:-} != --data-only ]]; then
    "${BLENDER:-blender}" -b --factory-startup Worm/Grub.blend --python-exit-code 1 -P Worm/export_ogre.py
fi

cd mods
zip -q -X ../Worm/Gallowmaw.zip Gallowmaw/Gallowmaw.{mod,mesh,skeleton} Gallowmaw/Gallowmaw_{color,normal}.png
