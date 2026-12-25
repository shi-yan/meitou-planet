#!/usr/bin/env bash
set -euo pipefail
out=${1:?Pass a new MP4 path}
[[ "$out" = /* ]] || out="$PWD/$out"
if [[ -e "$out" ]]; then echo "Output already exists" >&2; exit 1; fi
source "$(dirname "$0")/prepare.sh"
unset MEITOU_CROSSING
command -v ffmpeg >/dev/null
command -v ffprobe >/dev/null
export MEITOU_CIRCUIT="$work/frames.raw" MEITOU_CIRCUIT_STEPS="${MEITOU_CIRCUIT_STEPS:-27000}"
if ! [[ "$MEITOU_CIRCUIT_STEPS" =~ ^[1-9][0-9]*$ ]] || (( MEITOU_CIRCUIT_STEPS > 1400000 )); then
    echo "Choose 1 to 1400000 frames so the walking segments fit within a single circuit" >&2
    exit 1
fi
# Stream to the encoder to avoid storing tens of gigabytes of raw frames.
size=1280x720
weather=()
if [[ "${MEITOU_GLOBE_REVEAL:-}" == 1 ]]; then
    size=1920x1080
    weather=(--weather "Desert Calm" --clouds 0)
fi
mkfifo "$MEITOU_CIRCUIT"
export MEITOU_CIRCUIT_PIPE=1
ffmpeg -nostdin -n -loglevel error -f rawvideo -pixel_format rgba -video_size "$size" -framerate 30 -i "$MEITOU_CIRCUIT" \
    -pix_fmt yuv420p -c:v libx264 -preset veryfast -crf 17 -movflags +frag_keyframe+empty_moov -g 90 "$out" &
encoder=$!
trap 'kill "$encoder" 2>/dev/null || true; rm -rf -- "$work"' EXIT
"$MEITOU_BIN/MeitouClient" --headless --size "$size" --new-game Wanderer --mods-cfg "$work/mods.cfg" \
    --no-audio --no-particles --time 12 "${weather[@]}" --no-foliage --radius 0.3 --control-port "${MEITOU_CONTROL_PORT:-0}" --fps-limit 0 \
    --texture-quality 1 --shadow-quality 0 --render-scale native \
    --faithful aa,displace,parallax,clouds,cloudfog,fog,impostors,shadows,particles,trails,gi,heathaze,shafts
wait "$encoder"
trap 'rm -rf -- "$work"' EXIT
frames=$(ffprobe -v error -count_packets -select_streams v:0 -show_entries stream=nb_read_packets -of csv=p=0 "$out")
[[ "$frames" == $((MEITOU_CIRCUIT_STEPS+1)) ]]
