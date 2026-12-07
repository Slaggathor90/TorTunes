#!/bin/bash
# Builds the Mac app, fills a throwaway library (with covers) and draws the app's windows into PNG files, so the look can be
# reviewed. Usage: mac/snapshot.sh [output folder]   (default: mac/snapshots, not committed)
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
out="${1:-$repo/mac/snapshots}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mk() { local d="$work/Music/$1/$2"; mkdir -p "$d"
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i "color=c=$4:s=600x600:d=1" -frames:v 1 "$d/cover.jpg"
    for n in 1 2 3 4; do ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=$((300+n*60)):duration=200" -c:a flac \
        -metadata artist="$1" -metadata album="$2" -metadata title="Song $n of $2" -metadata track="$n" -metadata date=2021 -metadata genre="$5" "$d/0$n.flac"; done; }
mk "Aurora" "Snow" 1 0x2a6fdb Pop; mk "Karnivool" "Sound" 1 0xe8a838 Rock; mk "Sigur Rós" "Ágætis" 1 0x8a3518 Ambient
mk "Massive Attack" "Mezzanine" 1 0x22aa66 Electronic; mk "Radiohead" "Kid A" 1 0xcc3333 Rock; mk "CHVRCHES" "Love Is Dead" 1 0xaa33cc Electronic
xcodebuild -project "$repo/mac/TorTunes/TorTunes.xcodeproj" -scheme TorTunes -configuration Debug -derivedDataPath "$work/dd" build >"$work/build.log" 2>&1 \
    || { grep -E "error:" "$work/build.log" | head; echo "FAIL: build"; exit 1; }
export TORTUNES_DB="$work/db/library.db"
{ echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Music\"}}"; sleep 6; } \
    | "$work/dd/Build/Products/Debug/TorTunes.app/Contents/Resources/host/TorTunesHost" >/dev/null 2>&1
mkdir -p "$out"
"$work/dd/Build/Products/Debug/TorTunes.app/Contents/MacOS/TorTunes" --snapshot "$out"
