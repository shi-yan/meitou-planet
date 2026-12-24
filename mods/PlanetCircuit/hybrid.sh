#!/usr/bin/env bash
set -euo pipefail
if [[ ${1:-} == --legacy ]]; then
    shift
    export MEITOU_HYBRID=1
    exec bash "$(dirname "$0")/play.sh" --weather "Desert Calm" "$@"
fi
exec bash "$(dirname "$0")/face.sh" mars --weather "Desert Calm" "$@"
