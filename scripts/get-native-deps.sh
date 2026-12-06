#!/bin/bash
# Mac: downloads the native audio libraries TorTunes needs into tools/bass (not committed to git).
#   BASS (un4seen.com) - playback engine. Free for non-commercial use.
# ffmpeg: brew install ffmpeg-full, or the app's own build (scripts/build-ffmpeg.sh).
set -euo pipefail
dest="$(cd "$(dirname "$0")/.." && pwd)/tools/bass"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$dest"
for lib in bass bassflac bassopus bassmix; do
    echo "Downloading ${lib}24-osx.zip"
    curl -fsSL -o "$tmp/$lib.zip" "https://www.un4seen.com/files/${lib}24-osx.zip"
    unzip -oq "$tmp/$lib.zip" "lib$lib.dylib" -d "$tmp/$lib"
    cp "$tmp/$lib/lib$lib.dylib" "$dest/"
done
echo "BASS libraries installed in $dest"
ls "$dest"
