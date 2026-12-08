#!/bin/bash
# Edit Album Tags through the real helper (throwaway copies): two albums are grouped, each gets its own genre in one batch, then Undo.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A"
n=0
for album in Snow Rain; do for t in 1 2; do n=$((n+1))
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=4$n$n:duration=1" -metadata artist=Aurora -metadata album=$album -metadata title="$album $t" -metadata track=$t "$work/Library/A/$album$t.flac"
done; done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
out="$(
    { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"
      sleep 4
      echo '{"id":3,"method":"tags.albums","params":{"ids":[1,2,3,4]}}'
      echo '{"id":4,"method":"tags.applyEach","params":{"albums":[{"ids":[1,2],"changes":{"genre":"Ambient"}},{"ids":[3,4],"changes":{"genre":"Drone"}}]}}'
      sleep 3
      echo '{"id":5,"method":"library.songs","params":{"sort":"Title"}}'
      echo '{"id":6,"method":"tags.undo","params":{}}'
      sleep 3
      echo '{"id":7,"method":"library.songs","params":{"sort":"Title"}}'
      sleep 1
    } | dotnet run --no-build --project "$repo/src/TorTunes.MacHost" 2>/dev/null
)"
echo "$out" | grep -E '"id":(3|4)' | cut -c1-300
echo "$out" | grep '"id":5' | grep -o '"genre":"[^"]*"' | sort | uniq -c
echo "$out" | grep '"id":7' | grep -o '"genre":"[^"]*"' | sort | uniq -c
echo "$out" | grep -q '"genre":"Ambient"' && echo "$out" | grep -q '"genre":"Drone"' && echo OK
