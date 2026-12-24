#!/usr/bin/env bash
# Inspect the actual export, including the frame used for social previews.
set -euo pipefail
if (( $# == 0 )); then
    echo "Usage: $0 video.mp4 [...]" >&2
    exit 2
fi

status=0
for video in "$@"; do
    # Limit conversion to the opening half-second. Compare limited-range luma above black (16).
    if ! ffmpeg -nostdin -v error -i "$video" -an -t 0.5 \
        -vf 'trim=duration=0.5,scale=240:-2:out_range=tv,format=yuv420p,signalstats,metadata=print:key=lavfi.signalstats.YAVG:file=-' \
        -f null - | awk -F= -v video="$video" '
        /^lavfi.signalstats.YAVG=/ {
            if (!count++) first = $2
            if ($2 + 0 > peak) peak = $2 + 0
        }
        END {
            if (!count) { print video " has no decoded opening"; exit 1 }
            # Flag black frames and substantial brightening for review, including partial fades.
            dark = first < 32 || (first - 16) < 0.8 * (peak - 16)
            printf "%s  first %.1f  peak %.1f  %s\n", video, first, peak, dark ? "review opening" : "ok"
            exit dark
        }'; then
        status=1
    fi
done
exit "$status"
