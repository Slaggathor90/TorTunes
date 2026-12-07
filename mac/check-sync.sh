#!/bin/bash
# End-to-end sync through the real helper, on throwaway folders only (never a real card): a device pointing at a temp folder,
# the selection tree, the contents list, Sync (with the preview answered), the files on the "device", the log, then an unticked
# album is removed by the next sync.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A" "$work/Library/B" "$work/Card"
for n in 1 2; do
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$n:duration=2" -metadata artist=Aurora -metadata album_artist=Aurora -metadata album=Snow -metadata title="Song $n" -metadata track=$n "$work/Library/A/0$n.flac"
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=55$n:duration=2" -metadata artist=Karnivool -metadata album_artist=Karnivool -metadata album=Sound -metadata title="Tune $n" -metadata track=$n "$work/Library/B/0$n.flac"
done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
# The preset id is only known after creation: drive the helper from a small script that reads replies.
python3 - "$repo" "$work" <<'PY'
import json, subprocess, sys, time, os
repo, work = sys.argv[1], sys.argv[2]
p = subprocess.Popen(["dotnet", f"{repo}/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=open(f"{work}/stderr", "w"), text=True)
events = []
def call(i, m, params=None, wait=60):
    p.stdin.write(json.dumps({"id": i, "method": m, "params": params or {}}) + "\n"); p.stdin.flush()
    end = time.time() + wait
    while time.time() < end:
        d = json.loads(p.stdout.readline())
        if d.get("id") == i:
            if "error" in d: raise SystemExit(f"FAIL {m}: {d['error']}")
            return d["result"]
        events.append(d)
    raise SystemExit(f"FAIL {m}: timeout")
def fail(msg): print("FAIL:", msg); p.kill(); sys.exit(1)

call(1, "library.addRoot", {"path": f"{work}/Library"}); time.sleep(4)
pid = call(2, "devices.create", {"name": "Test card", "folder": f"{work}/Card", "all": False})["id"]
dev = call(3, "device.get", {"id": pid})
if not dev["connected"] or not dev["selectionEmpty"]: fail(f"device.get {dev}")
tree = call(4, "device.tree", {"id": pid})
roots = [r["name"] for r in tree["rows"]]
print("tree roots:", roots)
# tick Aurora only: expand the artists group first if needed
rows = tree["rows"]
art = next((r for r in rows if r["kind"] == "Artist" and r["name"] == "Aurora"), None)
if art is None:
    g = next(r for r in rows if r["kind"] == "ArtistsGroup")
    if not g["expanded"]: rows = call(5, "device.tree.expand", {"id": pid, "index": g["index"]})["rows"]
    art = next(r for r in rows if r["kind"] == "Artist" and r["name"] == "Aurora")
tree = call(6, "device.tree.toggle", {"id": pid, "index": art["index"]})
print("summary:", tree["summary"])
if not tree["summary"].startswith("2 songs"): fail("tree summary " + tree["summary"])
c = call(7, "device.contents", {"id": pid})
print("contents:", c["summary"], [r["badge"] for r in c["rows"]])
if len(c["rows"]) != 2 or any(r["status"] != "Pending" for r in c["rows"]): fail("expected 2 pending rows")

# Sync: the call returns once started; the preview (if the setting is on) is answered like the app would
# one reader loop: the preview event is answered from the same loop that waits for the reply
p.stdin.write(json.dumps({"id": 8, "method": "device.sync", "params": {"id": pid}}) + "\n"); p.stdin.flush()
answered = False; started = None; deadline = time.time() + 120; finished = None
while time.time() < deadline:
    d = json.loads(p.stdout.readline())
    if d.get("id") == 8:
        if "error" in d: fail("device.sync " + str(d["error"]))
        started = d["result"]; print("sync:", started)
    elif d.get("event") == "sync.preview" and not answered:
        print("preview:", d["data"]["title"], "|", d["data"]["summary"]); answered = True
        p.stdin.write(json.dumps({"id": 9, "method": "sync.answer", "params": {"yes": True}}) + "\n"); p.stdin.flush()
    elif d.get("event") == "sync.progress" and d["data"] and not d["data"]["running"]:
        finished = d["data"]; break
if started is None or started["kind"] != "Started": fail(f"sync did not start: {started}")
if finished is None: fail("sync did not finish")
print("finished:", finished["summary"], "rows", len(finished["rows"]))
files = sorted(os.path.relpath(os.path.join(dp, f), f"{work}/Card") for dp, _, fs in os.walk(f"{work}/Card") for f in fs if not f.startswith(".") and ".tortunes" not in dp)
print("on card:", files)
if len([f for f in files if f.endswith(".flac")]) != 2: fail("expected 2 flac files on the card")
if any("Karnivool" in f for f in files): fail("Karnivool must not be on the card")
logs = call(10, "device.logs", {"id": pid})
if not logs: fail("no log")
text = call(11, "device.log", {"path": logs[0]["path"]})["text"]
if "Song 1" not in text and "01" not in text: print("note: log text:", text[:200])
c = call(12, "device.contents", {"id": pid, "fresh": True})
print("after:", c["summary"])
if c["summary"] != "Up to date": fail("expected Up to date, got " + c["summary"])

# Untick Aurora: the next sync removes only what the engine itself wrote
rows = call(13, "device.tree", {"id": pid})["rows"]
art = next(r for r in rows if r["kind"] == "Artist" and r["name"] == "Aurora")
call(14, "device.tree.toggle", {"id": pid, "index": art["index"]})
open(f"{work}/Card/mine.txt", "w").write("not from TorTunes")
p.stdin.write(json.dumps({"id": 15, "method": "device.sync", "params": {"id": pid}}) + "\n"); p.stdin.flush()
answered = False; finished = None; deadline = time.time() + 120
while time.time() < deadline:
    d = json.loads(p.stdout.readline())
    if d.get("event") == "sync.preview" and not answered:
        answered = True; p.stdin.write(json.dumps({"id": 16, "method": "sync.answer", "params": {"yes": True}}) + "\n"); p.stdin.flush()
    elif d.get("event") == "sync.progress" and d["data"] and not d["data"]["running"]:
        finished = d["data"]; break
if finished is None: fail("second sync did not finish")
left = [f for dp, _, fs in os.walk(f"{work}/Card") for f in fs if f.endswith(".flac")]
if left: fail(f"flac files should be gone: {left}")
if not os.path.exists(f"{work}/Card/mine.txt"): fail("a file TorTunes did not write was touched")
print("OK")
p.kill()
PY
