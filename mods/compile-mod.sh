# Compile a code mod against the same client that will load it.
compile_meitou_mod() {
    local sdk="${DOTNET_ROOT:-$HOME/.dotnet}" bin=$1 output=$2 lib
    shift 2
    local refs=() compiler=("$sdk"/sdk/11.*/Roslyn/bincore/csc.dll)
    for lib in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.*/ref/net11.0/*.dll "$bin"/{0Harmony,MeitouClient,Meitou.Core,Meitou.Data,Meitou.Simulation}.dll; do
        refs+=("-r:$lib")
    done
    "$sdk/dotnet" "${compiler[-1]}" -nologo -warnaserror+ -nowarn:1701 -target:library -nullable:enable -optimize+ \
        -out:"$output" "${refs[@]}" "$@"
}
