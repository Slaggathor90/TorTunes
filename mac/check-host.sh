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
      echo '{"id":13,"method":"library.album","params":{"albumKey":"AURORA\u001fSNOW"}}'
      echo '{"id":8,"method":"player.volume","params":{"value":0}}' # no beep while checking
      echo '{"id":9,"method":"player.playSongs","params":{"sort":"Title","row":2}}'
      sleep 0.4 # the test songs are only a second long
      echo '{"id":10,"method":"player.state"}'
      echo '{"id":11,"method":"player.playPause"}'
      sleep 0.3
      echo '{"id":12,"method":"player.state"}'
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
grep -q '"id":10,"result":{"playing":true,[^}]*"track":{"id":[0-9]*,"title":"Song 2"' <<<"$out" || { echo "FAIL: playing song 2 (third by title)"; cat "$work/stderr"; exit 1; }
grep -q '"id":12,"result":{"playing":false' <<<"$out" || { echo "FAIL: pause"; exit 1; }
grep -q '"id":13,"result":{"key":"AURORA[^}]*"title":"Snow","artist":"Aurora","meta":"[^"]*2 songs, 0:02' <<<"$out" || { echo "FAIL: album detail"; exit 1; }
# every stdout line must be JSON (nothing else may write there)
while IFS= read -r line; do python3 -c 'import json,sys; json.loads(sys.argv[1])' "$line" || { echo "FAIL: not JSON: $line"; exit 1; }; done <<<"$out"
echo "OK"
