#!/usr/bin/env bash
set -euo pipefail
export MEITOU_GLOBE_REVEAL=1 MEITOU_CIRCUIT_STEPS=719
exec bash "$(dirname "$0")/record.sh" "$@"
