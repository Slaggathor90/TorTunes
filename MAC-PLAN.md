# TorTunes — Mac version and GitHub plan

*Status: plan only, not started. Written 2026-11-29.*

## Why

Tor also has a MacBook Air and wants TorTunes there too. The music library lives on an **external exFAT disk** so it can move between the PC and the Mac. The Windows PC stays the main machine for development.

## Summary

- **Effort:** moderate, roughly 35–50% of the original build. Nearly all of it is rebuilding the interface.
- **Approach:** move the interface from WinUI 3 (Windows only) to **Avalonia** (C#, runs on Windows and Mac). Core, Sync and Playback keep their code.
- **Result:** one app, one codebase, running on both machines.

| Part | Size | Runs on Mac? |
|---|---|---|
| Core (library DB, scanning, tags, lookup) | ~117 KB | Mostly yes, with small fixes |
| Sync (rules, manifest, engine) | ~104 KB | Mostly yes; `VolumeInfo.cs` is Windows-only |
| Playback (BASS, queue, gapless) | ~42 KB | Partly; BASS works on Mac, WASAPI doesn't |
| App (all views and dialogs) | ~404 KB | No, WinUI 3 has to be replaced |
| Tests | ~104 KB | Yes, and they're the safety net for the move |

Analogy: the engine and gearbox (Core, Sync, Playback) can be moved into a new chassis. The dashboard and body (App) were made for one chassis and have to be rebuilt.

### Options considered

- **Avalonia (chosen):** its layout language is close to WinUI XAML, so views can be translated rather than redesigned. It gives one codebase for both systems.
- **Native SwiftUI:** looks the most like a Mac app, but means rewriting everything, losing the tests and maintaining two codebases. That's about 1.5–2× the original effort.
- **.NET MAUI:** a poor fit for a desktop app with many lists and tables.

---

## Part 1 — GitHub workflow (do this first)

The project is already a Git repo with history. `.gitignore` already keeps out `tools/` (ffmpeg is 231 MB, which GitHub would refuse), `dist/`, `bin/` and `obj/`. The AcoustID key is stored in app settings, not in the code. The only thing missing is a GitHub remote.

```
PC (main workshop)                 GitHub                    MacBook
Claude Code makes changes  ──push──▶  TorTunes repo  ──pull──▶  "Update TorTunes"
commit after each step                (private)                 rebuilds + installs app
```

### Steps

1. Create an **empty private** repository on GitHub called `TorTunes`. Don't add a README.
2. On the PC, ask Claude Code: *"Connect this repo to github.com/Slaggathor90/TorTunes and push main."* A browser login to GitHub appears the first time. GitHub Desktop is optional if you want a visual overview.
3. Add this rule to `CLAUDE.md`: **Commit and push to GitHub after each completed step, with a clear message.**
4. Later, on the Mac: install the .NET SDK and Git (Xcode Command Line Tools), download the project once, then use the update script.

### Updating the Mac app

- **Start with a local build:** an `Update TorTunes.command` file on the Mac. Double-clicking it downloads the latest code (`git pull`), builds the app and copies it to Applications. Because the app is built on the Mac, macOS doesn't show security warnings after each update.
- **Possible later upgrade:** GitHub Actions builds the Mac and Windows apps on each push and publishes a Release, possibly with an in-app "Update available" button (for example Velopack). Downloaded unsigned apps trigger Gatekeeper each time, and macOS builds use up the private-repo free allowance faster, so this waits until the Mac version is mature.
- Use `.gitattributes` to make sure Mac scripts (`*.sh`, `*.command`) are checked out with LF line endings.

---

## Part 2 — Mac version, in order

Steps 1–3 also improve the Windows version and can be tested on the PC first.

### 1. Make the engine work on any system
- `PathUtil`: handle `/` as well as `\`, and make the case handling platform-aware. exFAT ignores case, so the current behaviour is right for the library disk.
- **Unicode normalization:** standardize paths when comparing them. Accented letters such as Ø, Å and é can be stored in two forms, and Mac and Windows don't always agree. Without this, tracks show up as "new" or "missing" after switching machines.
- `VolumeInfo`: identify volumes on Mac by volume UUID (`diskutil info -plist` or `statfs`) instead of the Windows serial number.
- `FfmpegLocator`: look for a bundled `ffmpeg` (no `.exe`) or the Homebrew install.
- `RecycleBin`: use the Mac Trash (`NSFileManager trashItem`) instead of the Windows function.
- **Ignore macOS junk files when scanning, on both systems:** `._*`, `.DS_Store`, `.Spotlight-V100`, `.fseventsd`, `.Trashes`. On exFAT the Mac writes `._` files next to masters it touches, including after tag edits.
- Run all existing tests on the Mac.

### 2. Identify library folders by disk, not by path
- Store library roots the same way SD card presets are stored: disk ID plus a path inside the disk. `E:\Music` on the PC and `/Volumes/<disk>/Music` on the Mac then resolve to the same library. This also fixes changing drive letters on Windows.

### 3. Store playlists and presets on the disk
- **On each computer (cache, can be rebuilt):** scan results, cover thumbnails, audio hashes.
- **On the disk (`.tortunes/`):** playlists, sync presets, library settings. Whichever machine the disk is plugged into sees the same setup.
- Write a one-time move from the current database.
- Sync manifests already keep a copy on the SD card using library-relative paths, so no change is needed there.
- On the Mac, put a `.metadata_never_index` file on the disk so Spotlight doesn't index it.

### 4. Playback on the Mac
- ManagedBass and BASS have Mac versions, so the queue and gapless playback carry over.
- Exclusive mode (WASAPI) is Windows-only. Leave it out of the Mac v1. A later Mac option could switch the output's sample rate to match each track through CoreAudio.
- `DeviceWatcher` uses Windows audio APIs (COM). Replace it with CoreAudio notifications, or rely on BASS's "device lost" signal.

### 5. Rebuild the interface in Avalonia
- Go view by view in SPEC §10 order: Songs → now-playing bar → Albums/Artists → tag editor → device view → playlists → settings.
- Replace Mica and Windows 11 styling with Mac-appropriate styling: a sidebar, dark mode that follows the system, and native menus.
- Keep drag-and-drop cover art and virtualized lists (20,000+ tracks) working on both systems.

### 6. Package the Mac app
- Build a `.app` for Apple Silicon, with the BASS `.dylib` files and an arm64 `ffmpeg` bundled inside.
- For personal use, ad-hoc signing is enough; allow the app once in Privacy & Security. The Apple Developer account ($99/year) is only needed to share it without warnings.

---

## Things to watch on the Mac

1. **SD card junk:** macOS writes `._*` files and system folders to FAT/exFAT cards. The JM21 may show `._` files as broken tracks, and they skew the storage bar. Sync should avoid creating them (`COPYFILE_DISABLE`), clean them up afterwards (`dot_clean`), and write `.metadata_never_index` to the card. Remember the safety rule: delete only files the preset created, plus these known macOS junk files.
2. **Tag edits on either machine:** fine. The other machine sees the changed modification time and rescans. Tag-only changes don't change the audio hash, so they never cause re-conversion.
3. **SPEC.md:** "macOS/Linux" is listed under non-goals (§2). Update it when this work starts.

## Tor's to-dos

- [x] Create an empty private `TorTunes` repo on GitHub
- [x] Let Claude Code connect the repo and push
- [x] Add the commit-and-push rule to `CLAUDE.md`
- [ ] *(Later)* Install the .NET SDK and Git on the MacBook
- [ ] *(Later)* Test with the real library disk and the JM21 card on both machines
- [ ] *(Later)* Allow TorTunes once in macOS Privacy & Security
