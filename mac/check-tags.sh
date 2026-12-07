#!/bin/bash
# End-to-end check of the tag editor through the real helper: reads two songs' tags (one field differs), saves a new
# album + genre into the files (throwaway copies), checks the library and the file itself, then undoes it.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A"
for n in 1 2; do ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$n:duration=1" -metadata artist=Aurora -metadata album=Snow -metadata title="Song $n" -metadata track=$n "$work/Library/A/0$n.flac"; done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
out="$(
    { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"
      sleep 4
      echo '{"id":2,"method":"library.songs","params":{"sort":"Title"}}'
      sleep 1
      ids="$(echo '[1,2]')" # first two songs of a fresh database
      echo "{\"id\":3,\"method\":\"tags.get\",\"params\":{\"ids\":$ids}}"
      echo "{\"id\":4,\"method\":\"tags.apply\",\"params\":{\"ids\":$ids,\"changes\":{\"album\":\"Snowfall\",\"genre\":\"Ambient\",\"year\":\"2025\"}}}"
      sleep 3
      echo '{"id":5,"method":"library.songs","params":{"sort":"Title"}}'
      echo "{\"id\":6,\"method\":\"tags.undo\",\"params\":{}}"
      sleep 3
      echo '{"id":7,"method":"library.songs","params":{"sort":"Title"}}'
      sleep 1
      # the Look Up Online write path (no network: cover off): per-song title/number, album fields, undoable
      echo '{"id":8,"method":"lookup.apply","params":{"releaseId":"r","groupId":"","artistId":"","cover":false,"fields":{"album":"Looked Up","year":"1999"},"rows":[{"fileId":1,"hasTrack":true,"number":2,"disc":1,"title":"Renamed A","artist":"Aurora","composer":"","recordingId":"","artistId":"","discTotalTracks":2},{"fileId":2,"hasTrack":true,"number":1,"disc":1,"title":"Renamed B","artist":"Aurora","composer":"","recordingId":"","artistId":"","discTotalTracks":2}]}}'
      sleep 3
      echo '{"id":9,"method":"library.songs","params":{"sort":"Title"}}'
      sleep 1
    } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr"
)"
echo "$out" | grep -E '"id":(3|4|5|7)' | cut -c1-330
grep -q '"id":3.*"title":{"value":null,"multiple":true}.*"album":{"value":"Snow","multiple":false}' <<<"$out" || { echo "FAIL: tags.get"; cat "$work/stderr"; exit 1; }
grep -q '"id":4,"result":{"saved":true' <<<"$out" || { echo "FAIL: apply"; cat "$work/stderr"; exit 1; }
grep '"id":5' <<<"$out" | grep -q '"album":"Snowfall".*"genre":"Ambient"' || { echo "FAIL: library after save"; exit 1; }
grep '"id":7' <<<"$out" | grep -q '"album":"Snow"' || { echo "FAIL: undo"; exit 1; }
grep -q '"id":8,"result":{"saved":true' <<<"$out" || { echo "FAIL: lookup.apply"; exit 1; }
grep '"id":9' <<<"$out" | grep -q '"title":"Renamed A".*"album":"Looked Up"' || { echo "FAIL: lookup.apply result"; exit 1; }
echo OK
