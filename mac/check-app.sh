#!/bin/bash
# Builds the Mac app, makes a throwaway library with a few albums (covers included), starts the app on it in "--check" mode
# and checks that the albums and covers came through the real helper. Never touches your real library.
# Needs: Xcode, the .NET 10 SDK, ffmpeg (brew install ffmpeg-full), scripts/get-native-deps.sh run once.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mk() { # artist album track color
    local d="$work/Music/$1/$2"; mkdir -p "$d"
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i "color=c=$4:s=600x600:d=1" -frames:v 1 "$d/cover.jpg"
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=440:duration=2" -c:a flac \
        -metadata artist="$1" -metadata album="$2" -metadata title="Song $3" -metadata track="$3" "$d/0$3.flac"
}
mk "Aurora" "Snow" 1 0x2a6fdb; mk "Aurora" "Snow" 2 0x2a6fdb; mk "Karnivool" "Sound" 1 0xe8a838
mk "Sigur Rós" "Ágætis" 1 0x8a3518; mk "Massive Attack" "Mezzanine" 1 0x22aa66; mk "Radiohead" "Kid A" 1 0xcc3333

xcodebuild -project "$repo/mac/TorTunes/TorTunes.xcodeproj" -scheme TorTunes -configuration Debug -derivedDataPath "$work/dd" build >"$work/build.log" 2>&1 \
    || { grep -E "error:" "$work/build.log" | head; echo "FAIL: build"; exit 1; }

export TORTUNES_DB="$work/db/library.db"
# Put the folder into the throwaway library first (the app has no way to do it without a click).
{ echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Music\"}}"; sleep 6; } \
    | "$work/dd/Build/Products/Debug/TorTunes.app/Contents/Resources/host/TorTunesHost" >/dev/null 2>&1
out="$("$work/dd/Build/Products/Debug/TorTunes.app/Contents/MacOS/TorTunes" --check)"
echo "$out"
for expected in "albums: 5, with cover: 5, engines started: 1, problem: none" "songs: 6, sidebar pages: 8" \
    "first song by title: Song 1" "album card: Snow, 2 songs, tint: true" "playing: true, Song 2, volume 0.0" "search karn: albums 1, songs 1"; do
    grep -q "$expected" <<<"$out" || { echo "FAIL: expected '$expected'"; exit 1; }
done
echo OK
