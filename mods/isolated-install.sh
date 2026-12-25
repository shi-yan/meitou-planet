# Sourced from the repository root by planetary launchers. Never link the user's mods or saves.
locate_kenshi_source() {
    source_dir="${KENSHI_PATH:-$(python3 -c 'import json; print(json.load(open("meitou.local.json"))["kenshiPath"])')}"
    source_dir=$(realpath "$source_dir")
    [[ -d "$source_dir/data" ]] || { echo "Cannot locate Kenshi data" >&2; exit 1; }
}

# KENSHI_PATH must point at a fresh temporary directory.
link_kenshi_source() {
    local item
    for item in "$source_dir"/*; do
        if [[ ${item##*/} == data && "${1:-PositiveY}" != PositiveY ]]; then continue; fi
        case "${item##*/}" in mods|save|saves) continue ;; esac
        ln -s "$item" "$KENSHI_PATH/"
    done
}
