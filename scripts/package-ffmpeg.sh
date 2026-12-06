#!/bin/bash
# Mac: packages the ffmpeg built by build-ffmpeg.sh for the GitHub Release (same layout as package-ffmpeg.ps1 makes for Windows):
#   dist/ffmpeg-release-mac/ffmpeg-<version>-mac-arm64.zip   what the app's "Get ffmpeg" button downloads (ffmpeg, licence texts, build info)
#   dist/ffmpeg-release-mac/SHA256SUMS-mac.txt               the zip's checksum, which goes into FfmpegRelease.Current (and is added to the release's SHA256SUMS.txt)
# The source archive is the same file as the Windows release already has, so it is not packaged twice.
set -euo pipefail
version="${1:-9.1}"
root="$(cd "$(dirname "$0")/.." && pwd)"
src="$root/dist/ffmpeg"
[ -f "$src/ffmpeg" ] || { echo "Run scripts/build-ffmpeg.sh first."; exit 1; }
out="$root/dist/ffmpeg-release-mac"
rm -rf "$out" && mkdir -p "$out/stage"
cp "$src/ffmpeg" "$src/BUILD-INFO.txt" "$out/stage/"
cp -R "$src/LICENSES" "$out/stage/"
echo "TorTunes' own ffmpeg $version for Apple Silicon (LGPL v3). Source and exact build settings: BUILD-INFO.txt and the source archive in the same release. Licence texts: LICENSES/." > "$out/stage/README.txt"
zip="ffmpeg-$version-mac-arm64.zip"
(cd "$out/stage" && zip -qr -X "$out/$zip" .)
rm -rf "$out/stage"
(cd "$out" && shasum -a 256 "$zip" | tee SHA256SUMS-mac.txt)
