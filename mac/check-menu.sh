#!/bin/bash
# End-to-end check of the song and album menu actions through the real helper (throwaway database and files): delete wording,
# delete that keeps the files and its Undo, move featured artists, queue, hearts for albums and artists, Favorites lists.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A" "$work/Library/B"
mk() { ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$4:duration=30" -metadata artist="$1" -metadata album_artist="${1%% feat.*}" -metadata album="$2" -metadata title="$3" -metadata track=$4 "$work/Library/$5/0$4.flac"; }
mk "Aurora feat. Bob" Snow "Song 1" 1 A; mk Aurora Snow "Song 2" 2 A; mk Karnivool Sound "Song 3" 1 B
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
host() { dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr"; }
first="$( { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"; sleep 4
            echo '{"id":2,"method":"library.songs","params":{"sort":"Title"}}'; sleep 1; } | host )"
ids="$(python3 -I -c 'import sys,json
for l in sys.stdin:
    d=json.loads(l)
    if d.get("id")==2: print(" ".join(str(i["id"]) for i in d["result"]["items"]))' <<<"$first")"
read -r s1 s2 s3 <<<"$ids"
out="$( { sleep 3
  echo "{\"id\":10,\"method\":\"menu.deleteInfo\",\"params\":{\"ids\":[$s1,$s2],\"fromAlbum\":true}}"
  echo "{\"id\":11,\"method\":\"menu.deleteInfo\",\"params\":{\"ids\":[$s3],\"fromAlbum\":false}}"
  echo "{\"id\":12,\"method\":\"songs.moveFeatured\",\"params\":{\"ids\":[$s1]}}"; sleep 2
  echo '{"id":13,"method":"library.songs","params":{"sort":"Title"}}'
  echo '{"id":14,"method":"favorites.setAlbum","params":{"albumKey":"KARNIVOOL\u001fSOUND","favorite":true}}'
  echo '{"id":15,"method":"favorites.setArtist","params":{"name":"Aurora","favorite":true}}'; sleep 0.6
  echo '{"id":16,"method":"favorites.albums","params":{}}'
  echo '{"id":17,"method":"favorites.artists","params":{}}'
  echo '{"id":18,"method":"library.groups","params":{"kind":"artist"}}'
  echo "{\"id\":19,\"method\":\"songs.delete\",\"params\":{\"ids\":[$s3],\"moveFiles\":false}}"; sleep 2
  echo '{"id":20,"method":"library.songs","params":{}}'
  echo '{"id":21,"method":"notice.undo","params":{}}'; sleep 2
  echo '{"id":22,"method":"library.songs","params":{}}'
  sleep 1; } | host )"
# Up Next, in a run of its own: undoing a delete gives a song a new id, so ask for the ids again.
ids2="$( { sleep 3; echo '{"id":2,"method":"library.songs","params":{"sort":"Title"}}'; sleep 1; } | host | python3 -I -c 'import sys,json
for l in sys.stdin:
    d=json.loads(l)
    if d.get("id")==2: print(" ".join(str(i["id"]) for i in d["result"]["items"]))')"
read -r s1 s2 s3 <<<"$ids2"
out2="$( { sleep 3
  echo "{\"id\":30,\"method\":\"player.playIds\",\"params\":{\"ids\":[$s1],\"row\":0}}"; sleep 0.6
  echo "{\"id\":31,\"method\":\"player.addToQueue\",\"params\":{\"ids\":[$s2,$s3]}}"; sleep 0.6
  echo '{"id":32,"method":"queue.get","params":{}}'
  echo '{"id":33,"method":"queue.move","params":{"from":0,"to":1}}'; sleep 0.4
  echo '{"id":34,"method":"queue.get","params":{}}'
  echo "{\"id\":35,\"method\":\"queue.remove\",\"params\":{\"id\":$s2}}"; sleep 0.4
  echo '{"id":36,"method":"queue.get","params":{}}'
  echo '{"id":37,"method":"queue.clear","params":{}}'; sleep 0.4
  echo '{"id":38,"method":"queue.get","params":{}}'
  sleep 1; } | host )"
echo "$out" | grep -E '"id":(10|11|16|17|20|22),' | cut -c1-260
grep '"id":10,' <<<"$out" | grep -q 'Delete the album' || { echo "FAIL: album delete wording"; exit 1; }
grep '"id":11,' <<<"$out" | grep -q 'Delete.*Song 3' || { echo "FAIL: song delete wording"; exit 1; }
grep '"id":13,' <<<"$out" | grep -q '"title":"Song 1 (feat. Bob)","artist":"Aurora"' || { echo "FAIL: featured artist moved to title"; grep '"id":13,' <<<"$out" | cut -c1-300; exit 1; }
grep '"id":16,' <<<"$out" | grep -q 'Sound' || { echo "FAIL: favorite albums"; exit 1; }
grep '"id":17,' <<<"$out" | grep -q '"name":"Aurora"' || { echo "FAIL: favorite artists"; exit 1; }
grep '"id":18,' <<<"$out" | grep -q '"name":"Aurora","albums":1,"songs":2,"favorite":true' || { echo "FAIL: artist heart in groups"; exit 1; }
grep '"id":20,' <<<"$out" | grep -q '"total":2' || { echo "FAIL: delete kept the song in the library"; exit 1; }
[ -f "$work/Library/B/01.flac" ] || { echo "FAIL: the file must stay on disk when not ticked"; exit 1; }
grep '"id":22,' <<<"$out" | grep -q '"total":3' || { echo "FAIL: undo did not bring the song back"; exit 1; }
q() { grep "\"id\":$1," <<<"$out2" | python3 -I -c 'import sys,json; print(",".join(str(i["id"]) for i in json.loads(sys.stdin.read())["result"]))'; }
[ "$(q 32)" = "$s2,$s3" ] || { echo "FAIL: queue after Add to Queue: $(q 32)"; exit 1; }
[ "$(q 34)" = "$s3,$s2" ] || { echo "FAIL: queue after move: $(q 34)"; exit 1; }
[ "$(q 36)" = "$s3" ] || { echo "FAIL: queue after remove: $(q 36)"; exit 1; }
[ "$(q 38)" = "" ] || { echo "FAIL: queue after clear"; exit 1; }
echo OK
