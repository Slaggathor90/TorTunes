#!/bin/bash
# Devices through the real helper, with a throwaway library and a throwaway folder as the "card": the preset is created,
# listed, planned (nothing is written to the folder) and deleted. Never point this at a real card.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A" "$work/card"
for n in 1 2 3; do ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$n:duration=2" -metadata artist=Aurora -metadata album=Snow -metadata title="Song $n" -metadata track=$n "$work/Library/A/0$n.flac"; done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
out="$( { echo "{\"id\":1,\"method\":\"library.addRoot\",\"params\":{\"path\":\"$work/Library\"}}"; sleep 4
  echo "{\"id\":2,\"method\":\"devices.create\",\"params\":{\"name\":\"Test card\",\"folder\":\"$work/card\",\"all\":true}}"; sleep 0.6
  echo '{"id":3,"method":"devices.list","params":{}}'; sleep 3.5
  echo '{"id":4,"method":"devices.list","params":{}}'
  id="$(sleep 0)"; sleep 1; } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>"$work/stderr" )"
echo "$out" | grep -E '"id":[34],' | cut -c1-300
grep '"id":4,' <<<"$out" | grep -q '"name":"Test card","connected":true' || { echo "FAIL: device not listed as connected"; cat "$work/stderr"; exit 1; }
presetId="$(python3 -I -c 'import sys,json
for l in sys.stdin:
    d=json.loads(l)
    if d.get("id")==4: print(d["result"][0]["id"])' <<<"$out")"
plan="$( { sleep 3; echo "{\"id\":5,\"method\":\"devices.plan\",\"params\":{\"id\":\"$presetId\"}}"; sleep 3
  echo "{\"id\":6,\"method\":\"devices.delete\",\"params\":{\"id\":\"$presetId\"}}"; sleep 0.5
  echo '{"id":7,"method":"devices.list","params":{}}'; sleep 1; } | dotnet "$repo/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll" 2>>"$work/stderr" )"
echo "$plan" | grep -E '"id":[57],' | cut -c1-400
grep '"id":5,' <<<"$plan" | grep -q '"connected":true.*"add":3' || { echo "FAIL: plan should add the 3 songs"; exit 1; }
grep '"id":7,' <<<"$plan" | grep -q '"result":\[\]' || { echo "FAIL: delete"; exit 1; }
[ -z "$(ls -A "$work/card")" ] || { echo "FAIL: planning wrote into the card folder: $(ls -A "$work/card")"; exit 1; }
echo OK
