#!/bin/bash
# End-to-end check of playlists through the real helper (throwaway database and files).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A"
for n in 1 2 3; do ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$n:duration=1" -metadata artist=Aurora -metadata album=Snow -metadata title="Song $n" -metadata track=$n "$work/Library/A/0$n.flac"; done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
out="$(
    { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"
      sleep 4
      echo '{"id":2,"method":"playlist.create","params":{"name":"Mix","ids":[1]}}'
      sleep 0.4
      echo '{"id":3,"method":"playlist.add","params":{"id":1,"ids":[1,2]}}'
      sleep 0.4
      echo '{"id":4,"method":"playlist.add","params":{"id":1,"ids":[1],"allowDuplicates":true}}'
      sleep 0.4
      echo '{"id":5,"method":"playlist.songs","params":{"id":1}}'
      sleep 0.4
      echo '{"id":6,"method":"playlist.removeAt","params":{"id":1,"row":0}}'
      sleep 0.4
      echo '{"id":7,"method":"playlist.rename","params":{"id":1,"name":"Better Mix"}}'
      sleep 0.4
      echo '{"id":8,"method":"playlist.list","params":{}}'
      sleep 0.4
      echo '{"id":11,"method":"playlist.songs","params":{"id":1}}'
      sleep 0.4
      echo '{"id":12,"method":"playlist.move","params":{"id":1,"from":0,"to":1}}'
      sleep 0.4
      echo '{"id":13,"method":"playlist.songs","params":{"id":1}}'
      sleep 0.4
      echo "{\"id\":14,\"method\":\"playlist.export\",\"params\":{\"id\":1,\"path\":\"$work/mix.m3u8\"}}"
      sleep 0.4
      echo "{\"id\":15,\"method\":\"playlist.import\",\"params\":{\"path\":\"$work/mix.m3u8\"}}"
      sleep 0.4
      echo '{"id":9,"method":"playlist.delete","params":{"id":1}}'
      sleep 0.4
      echo '{"id":10,"method":"playlist.list","params":{}}'
      sleep 0.4
      sleep 1
    } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr"
)"
echo "$out" | grep -E "\"id\":(4|5)," | cut -c1-700
grep -q '"id":3,"result":{"added":1,"duplicates":1' <<<"$out" || { echo "FAIL: duplicates"; cat "$work/stderr"; exit 1; }
grep -q '"id":4,"result":{"added":1' <<<"$out" || { echo "FAIL: allow duplicates"; exit 1; }
[ "$(grep '"id":5,' <<<"$out" | grep -o '"title"' | wc -l | tr -d " ")" = 3 ] || { echo "FAIL: 3 rows expected"; exit 1; }
grep '"id":8,' <<<"$out" | grep -q '"name":"Better Mix","count":2' || { echo "FAIL: rename/remove"; exit 1; }
grep -q '"id":10,"result":\[' <<<"$out" || { echo "FAIL: list after delete"; exit 1; }
first() { grep "\"id\":$1," <<<"$out" | grep -o '"title":"[^"]*"' | head -1; }
[ "$(first 11)" != "$(first 13)" ] || { echo "FAIL: move did not reorder"; exit 1; }
grep -q '"id":14,"result":{"songs":2' <<<"$out" || { echo "FAIL: export"; exit 1; }
grep -q '"id":15,"result":{.*"songs":2,"missing":0' <<<"$out" || { echo "FAIL: import"; exit 1; }
echo OK
