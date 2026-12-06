#!/bin/bash
# End-to-end check of Import to Library through the real helper: reads songs from a folder outside the library, plans with an
# edited album name, runs the import and checks the files arrived under the edited names. Throwaway folders only.
# Needs ffmpeg (brew install ffmpeg-full).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mk() { mkdir -p "$work/Incoming/$1/$2"; ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=$4:duration=1" -metadata artist="$1" -metadata album="$2" -metadata title="Song $3" -metadata track="$3" -metadata date=2024 "$work/Incoming/$1/$2/0$3.flac"; }
mk Aurora Snow 1 440; mk Aurora Snow 2 550; mk Karnivool Sound 1 660
mkdir -p "$work/Library"
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
opts="{\"mode\":\"copy\",\"quality\":\"original\",\"libraryRoot\":\"$work/Library\",\"recycleOriginals\":false,\"writeFolderCover\":false,\"excluded\":[],\"skipConvert\":[],\"edits\":[{\"key\":\"AURORA\\u001fSNOW\",\"album\":\"Snowfall\",\"year\":2025}]}"
out="$(
    { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"
      echo "{\"id\":2,\"method\":\"import.scan\",\"params\":{\"paths\":[\"$work/Incoming\"]}}"
      sleep 8 # reading, then hashing in the background
      echo "{\"id\":3,\"method\":\"import.plan\",\"params\":$opts}"
      echo "{\"id\":4,\"method\":\"import.run\",\"params\":$opts}"
      sleep 8
      echo '{"id":5,"method":"library.albums","params":{}}'
      sleep 1
    } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr"
)"
echo "$out" | grep -E '"import\.(scanned|finished)"|"id":3|"id":5' | cut -c1-400
grep -q '"event":"import.scanned","data":{"songs":3' <<<"$out" || { echo "FAIL: scan"; cat "$work/stderr"; exit 1; }
grep -q '"id":3,"result":{"songs":3' <<<"$out" || { echo "FAIL: plan"; exit 1; }
grep -q '"title":"Import complete"' <<<"$out" || { echo "FAIL: import did not complete"; cat "$work/stderr"; exit 1; }
[ -f "$work/Library/Aurora/2025 Snowfall/01 Song 1.flac" ] || { echo "FAIL: edited names missing"; find "$work/Library"; exit 1; }
[ -f "$work/Incoming/Aurora/Snow/01.flac" ] || { echo "FAIL: original was touched"; exit 1; }
grep -q '"id":5,"result":{"total":2' <<<"$out" || { echo "FAIL: library does not show 2 albums"; exit 1; }
echo OK
