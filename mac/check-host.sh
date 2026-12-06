#!/bin/bash
# End-to-end check of the helper: makes two tiny albums, starts the real helper, adds the folder through the bridge and
# asks for the albums. Uses a throwaway database, never your real library. Needs ffmpeg (brew install ffmpeg-full).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mk() { # artist album track
    mkdir -p "$work/Music/$1/$2"
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=440:duration=1" -metadata artist="$1" -metadata album="$2" \
        -metadata title="Song $3" -metadata track="$3" "$work/Music/$1/$2/0$3.flac"
}
mk Aurora Snow 1; mk Aurora Snow 2; mk Karnivool Sound 1
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true

export TORTUNES_DB="$work/db/library.db"
out="$(
    { echo '{"id":1,"method":"ping"}'
      echo "{\"id\":2,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Music\"}}"
      sleep 6 # the scan runs in the background
      echo '{"id":3,"method":"library.albums","params":{"offset":0,"limit":10}}'
      echo '{"id":4,"method":"library.songs","params":{"offset":0,"limit":2,"sort":"Title","descending":true}}'
      echo '{"id":5,"method":"library.songs","params":{"query":"karnivool"}}'
      echo '{"id":6,"method":"library.albums","params":{"query":"aurora"}}'
      echo '{"id":7,"method":"sidebar.get"}'
      sleep 1
    } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr"
)"
echo "$out"
grep -q '"result":"pong"' <<<"$out" || { echo "FAIL: no pong"; exit 1; }
grep -q '"total":2' <<<"$out" || { echo "FAIL: expected 2 albums"; cat "$work/stderr"; exit 1; }
grep -q '"title":"Snow"' <<<"$out" || { echo "FAIL: Snow missing"; exit 1; }
grep -q '"id":4,"result":{"total":3,"offset":0,"items":\[{[^]]*"title":"Song 2"' <<<"$out" || { echo "FAIL: songs sorted by title, descending"; exit 1; }
grep -q '"id":5,"result":{"total":1' <<<"$out" || { echo "FAIL: song search"; exit 1; }
grep -q '"id":6,"result":{"total":1' <<<"$out" || { echo "FAIL: album search"; exit 1; }
grep -q '"tag":"songs"' <<<"$out" || { echo "FAIL: sidebar"; exit 1; }
# every stdout line must be JSON (nothing else may write there)
while IFS= read -r line; do python3 -c 'import json,sys; json.loads(sys.argv[1])' "$line" || { echo "FAIL: not JSON: $line"; exit 1; }; done <<<"$out"
echo "OK"
