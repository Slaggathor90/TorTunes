#!/bin/bash
# End-to-end check of hearts, Favorites, Recently Played and Recently Added through the real helper (throwaway database and files).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A"
for n in 1 2; do ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$n:duration=3" -metadata artist=Aurora -metadata album=Snow -metadata title="Song $n" -metadata track=$n "$work/Library/A/0$n.flac"; done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
out="$(
    { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"
      sleep 4
      echo '{"id":2,"method":"favorites.set","params":{"ids":[1],"favorite":true}}'; sleep 0.5
      echo '{"id":3,"method":"favorites.songs","params":{}}'
      echo '{"id":4,"method":"library.songs","params":{"sort":"Title"}}'
      echo '{"id":5,"method":"library.recent","params":{}}'
      echo '{"id":6,"method":"player.volume","params":{"value":0}}'; sleep 0.3
      echo '{"id":7,"method":"player.playIds","params":{"ids":[2,1],"row":0}}'; sleep 1.5
      echo '{"id":8,"method":"history.songs","params":{"kind":"played"}}'
      echo '{"id":9,"method":"favorites.set","params":{"ids":[1],"favorite":false}}'; sleep 0.5
      echo '{"id":10,"method":"favorites.songs","params":{}}'
      echo '{"id":11,"method":"favorites.setAlbum","params":{"albumKey":"AURORA\u001fSNOW","favorite":true}}'; sleep 0.5
      echo '{"id":12,"method":"library.album","params":{"albumKey":"AURORA\u001fSNOW"}}'
      echo '{"id":13,"method":"ui.set","params":{"tileSize":250,"albumsView":"gallery","sortPage":"albums","descending":true}}'; sleep 0.5
      echo '{"id":14,"method":"ui.get","params":{}}'
      echo '{"id":15,"method":"library.albums","params":{"descending":true}}'
      echo '{"id":16,"method":"settings.set","params":{"coverMaxPx":1500,"folderCover":true,"syncPreview":false}}'; sleep 0.5
      echo '{"id":17,"method":"settings.get","params":{}}'
      echo '{"id":23,"method":"devices.list","params":{}}'
      echo '{"id":24,"method":"devices.volumes","params":{}}'
      echo '{"id":18,"method":"sidebar.set","params":{"rows":[{"tag":"songs","on":true},{"tag":"albums","on":false}]}}'; sleep 0.4
      echo '{"id":19,"method":"sidebar.get","params":{}}'
      echo '{"id":20,"method":"sidebar.set","params":{"rows":[{"tag":"songs","on":false}]}}'; sleep 0.3
      echo '{"id":21,"method":"sidebar.set","params":{"reset":true}}'; sleep 0.3
      echo '{"id":22,"method":"sidebar.get","params":{}}'
      sleep 1
    } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr"
)"
echo "$out" | grep -E '"id":(3|5|8|10),' | cut -c1-300
grep '"id":3,' <<<"$out" | grep -q '"favorite":true' || { echo "FAIL: favorite songs"; cat "$work/stderr"; exit 1; }
grep '"id":4,' <<<"$out" | grep -q '"favorite":true.*"favorite":false\|"favorite":false.*"favorite":true' || { echo "FAIL: songs carry the heart"; exit 1; }
grep '"id":5,' <<<"$out" | grep -q '"title":"Today"' || { echo "FAIL: recently added section"; exit 1; }
grep '"id":8,' <<<"$out" | grep -q '"title":"Song' || { echo "FAIL: recently played"; cat "$work/stderr"; exit 1; }
grep -q '"id":10,"result":\[\]' <<<"$out" || { echo "FAIL: un-heart"; exit 1; }
grep '"id":12,' <<<"$out" | grep -q '"favorite":true}' || { echo "FAIL: album heart"; exit 1; }
grep '"id":14,' <<<"$out" | grep -q '"tileSize":250.*"albumsView":"gallery".*"albums":true' || { echo "FAIL: remembered view settings"; cat "$work/stderr"; exit 1; }
grep '"id":17,' <<<"$out" | grep -q '"coverMaxPx":1500.*"folderCover":true.*"syncPreview":false' || { echo "FAIL: settings round trip"; exit 1; }
grep '"id":17,' <<<"$out" | grep -q '"about":{"version":"TorTunes' || { echo "FAIL: about info"; exit 1; }
grep '"id":19,' <<<"$out" | grep -q '^{"id":19,"result":\[{"tag":"songs","title":"Songs","on":true},{"tag":"albums","title":"Albums","on":false}' || { echo "FAIL: sidebar layout"; exit 1; }
grep '"id":20,' <<<"$out" | grep -q '"error"' || { echo "FAIL: hiding every page must be refused"; exit 1; }
grep '"id":22,' <<<"$out" | grep -q '^{"id":22,"result":\[{"tag":"recent"' || { echo "FAIL: sidebar reset"; exit 1; }
grep '"id":23,' <<<"$out" | grep -q '"result":\[\]' || { echo "FAIL: devices.list on a fresh database"; exit 1; }
grep '"id":24,' <<<"$out" | grep -q '"path":"/"' || { echo "FAIL: devices.volumes should list the startup disk"; exit 1; }
echo OK
