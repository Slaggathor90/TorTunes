#!/bin/bash
# Conversion rules end to end through the real helper, on throwaway folders only (never a real card): one preset per output format
# (AAC, MP3, ALAC) with the rule "any lossless -> convert". Checks the files on the "device" (extension, codec, tags, cover) and that
# a second sync changes nothing.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/Library/A"
ffmpeg -hide_banner -loglevel error -y -f lavfi -i "color=c=red:s=600x600:d=1" -frames:v 1 "$work/cover.jpg"
for n in 1 2; do
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=44$n:duration=2" -i "$work/cover.jpg" -map 0 -map 1 -c:a flac -c:v mjpeg -disposition:v attached_pic \
    -metadata artist=Aurora -metadata album_artist=Aurora -metadata album=Snow -metadata title="Song $n" -metadata track=$n "$work/Library/A/0$n.flac"
done
dotnet build "$repo/src/TorTunes.MacHost" -v q -nologo | grep -E "error" || true
export TORTUNES_DB="$work/db/library.db"
python3 - "$repo" "$work" <<'PY'
import json, subprocess, sys, time, os
repo, work = sys.argv[1], sys.argv[2]
p = subprocess.Popen(["dotnet", f"{repo}/src/TorTunes.MacHost/bin/Debug/net10.0/TorTunesHost.dll"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=open(f"{work}/stderr", "w"), text=True)
n = [0]
def call(m, params=None, wait=60):
    n[0] += 1; i = n[0]
    p.stdin.write(json.dumps({"id": i, "method": m, "params": params or {}}) + "\n"); p.stdin.flush()
    end = time.time() + wait
    while time.time() < end:
        d = json.loads(p.stdout.readline())
        if d.get("id") == i:
            if "error" in d: raise SystemExit(f"FAIL {m}: {d['error']}")
            return d["result"]
    raise SystemExit(f"FAIL {m}: timeout")
def fail(msg): print("FAIL:", msg); p.kill(); sys.exit(1)
def sync(pid):
    n[0] += 1; i = n[0]
    p.stdin.write(json.dumps({"id": i, "method": "device.sync", "params": {"id": pid}}) + "\n"); p.stdin.flush()
    answered = False; deadline = time.time() + 120
    while time.time() < deadline:
        d = json.loads(p.stdout.readline())
        if d.get("id") == i and "error" in d: fail("device.sync " + str(d["error"]))
        if d.get("event") == "sync.preview" and not answered:
            answered = True; n[0] += 1
            p.stdin.write(json.dumps({"id": n[0], "method": "sync.answer", "params": {"yes": True}}) + "\n"); p.stdin.flush()
        elif d.get("event") == "sync.progress" and d["data"] and not d["data"]["running"]:
            return d["data"]
    fail("sync did not finish")
def probe(path, what):
    return subprocess.run(["ffprobe", "-v", "error", "-show_entries", what, "-of", "default=nw=1", path], capture_output=True, text=True).stdout

call("library.addRoot", {"path": f"{work}/Library"}); time.sleep(4)
for fmt, ext, codec in [("Aac", ".m4a", "aac"), ("Mp3", ".mp3", "mp3"), ("Alac", ".m4a", "alac")]:
    folder = f"{work}/Card-{fmt}"; os.makedirs(folder)
    pid = call("devices.create", {"name": fmt, "folder": folder, "all": True})["id"]
    rule = {"formats": ["Flac", "Alac", "Wav", "Aiff"], "when": "Any", "maxBitDepth": 16, "maxSampleRate": 44100, "maxBitrate": 256,
            "action": "Convert", "format": fmt, "outBitDepth": 16, "outSampleRate": 44100, "outBitrate": 192, "coverMaxPx": -1}
    call("device.update", {"id": pid, "rules": [rule]})
    done = sync(pid)
    files = sorted(os.path.join(dp, f) for dp, _, fs in os.walk(folder) for f in fs if f.endswith((".flac", ".m4a", ".mp3")) and ".tortunes" not in dp)
    print(fmt, "->", [os.path.relpath(f, folder) for f in files], done["summary"])
    if len(files) != 2 or not all(f.endswith(ext) for f in files): fail(f"{fmt}: expected 2 {ext} files, got {files}")
    info = probe(files[0], "stream=codec_name,codec_type:format_tags=title,artist,album")
    if f"codec_name={codec}" not in info: fail(f"{fmt}: wrong codec: {info}")
    if "Song 1" not in info or "Aurora" not in info or "Snow" not in info: fail(f"{fmt}: tags missing: {info}")
    if "codec_type=video" not in info: fail(f"{fmt}: cover missing: {info}")
    again = call("device.contents", {"id": pid, "fresh": True})
    print("  second look:", again["next"])
    if again["next"] != "Up to date": fail(f"{fmt}: a second sync would change something: {again['next']}")
print("OK"); p.stdin.close()
PY
