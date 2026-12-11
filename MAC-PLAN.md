# TorTunes — Mac version and GitHub plan

*Status: plan only, not started. Written 2026-11-29. **Decision 2026-12-06: hybrid** (native SwiftUI interface on the Mac, the C# engine underneath). Windows stays WinUI 3, untouched.*

## Why

Tor also has a MacBook Air and wants TorTunes there too. The music library lives on an **external exFAT disk** so it can move between the PC and the Mac. The Windows PC stays the main machine for development.

## Summary

- **Effort:** roughly 45–70% of the original build: a full SwiftUI interface (about the size of any interface rebuild) plus a bridge between Swift and C#.
- **Approach (chosen):** the Mac app is **native SwiftUI**. The C# engine (Core, Sync, Playback, and the shared logic extracted from the Windows screens) runs underneath as a helper process inside the app bundle; Swift asks it for things and listens for events. Windows keeps its WinUI 3 app.
- **Result:** each app looks and behaves like it belongs on its own system, both run on the same engine and the same tests, and Mac screens pick up new macOS looks automatically.
- **Consequences:** the Mac interface is built and tested on the MacBook (Xcode); the PC can't compile Swift. Every user-visible change is built in both interfaces, tracked in `PARITY.md`.

| Part | Size | Runs on Mac? |
|---|---|---|
| Core (library DB, scanning, tags, lookup) | ~117 KB | Mostly yes, with small fixes |
| Sync (rules, manifest, engine) | ~104 KB | Mostly yes; `VolumeInfo.cs` is Windows-only |
| Playback (BASS, queue, gapless) | ~42 KB | Partly; BASS works on Mac, WASAPI doesn't |
| App (all views and dialogs) | ~404 KB | No, WinUI 3 has to be replaced |
| Tests | ~104 KB | Yes, and they're the safety net for the move |

Analogy: the engine and gearbox (Core, Sync, Playback) can be moved into a new chassis. The dashboard and body (App) were made for one chassis and have to be rebuilt.

### Options considered

- **Hybrid: SwiftUI on top of the C# engine (chosen 2026-12-06):** fully native on the Mac, and the engine and tests are kept. Costs a bridge layer and means Mac work happens on the Mac.
- **Avalonia (runner-up):** one C# interface codebase for both systems. Cheaper and buildable on the PC, but its controls are drawn by Avalonia, so it only gets "very close" to native and doesn't pick up new macOS looks by itself.
- **Fully native SwiftUI (engine ported to Swift):** about 1.5–2× the original effort, loses the shared tests. Not needed now that the engine can run underneath.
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

### 0. Shared logic layer (first, on the PC; benefits Windows too)
Much of the app's logic lives in the WinUI screens' code-behind. Both interfaces need it, so move it into a UI-free project (`TorTunes.Shared` or into Core) with tests:
- Playlist rules (add, duplicate check), sidebar layout (which pages, what order), drag payloads, favorites, sort and filter, play-source and navigation rules, `AppSettings`.
- Put Windows-only things behind small interfaces: media keys, Recycle Bin/Trash, "Show in File Explorer/Finder", file pickers, device detection.
- Make wording per system: "Recycle Bin"/"Trash", "File Explorer"/"Finder".
- Make an inventory of every feature as the starting list in `PARITY.md`.

**Progress (updated as slices land):**
- [x] Slice 1 (2026-12-06): new `src/TorTunes.Shared` project (no UI code) with tests in `tests/TorTunes.Shared.Tests`. Moved in: `AppSettings`, `SidebarLayout`, `Format`, `LibraryFilter`, `LiveList`. New: `PlaylistRules` (duplicate split, prompt wording, notices).
- [x] Slice 2 (2026-12-06): `IUiDispatcher`/`IUiTimer`/`IAppNotices`/`ErrorLog` in `TorTunes.Shared`; `LibraryService`, `FavoritesService`, `SyncService`, `PlayerService`, `SyncSession`, the play-source rules and the device row models moved in. The Windows app supplies `WinUiDispatcher` and `WinPlayerService` (cover pictures).
- [x] Slice 3 (2026-12-06): tag saving/undo (`TagOperations`), delete (`DeleteRules`, `DeleteOperations`), one-click sync and sync all (`SyncOperations`), the import run (`ImportOperations`), page rules for search, sort and shuffle (`PageRules`), `TrackSets`, `FavoriteArtistRow`, `NoticeHub`, `ITrash` are shared. Windows keeps only the dialogs and screens.
- [x] Slice 4 (2026-12-06): `ITrash` and `IPlatform` (file manager name and opening) are shared interfaces; `MediaKeys`, `DriveKind` and `MultiFolderPicker` are self-contained Windows classes with no logic worth sharing, so the Mac replaces them.
- [x] Slice 5 (2026-12-06): wording per system via `ITrash.Name` and `IPlatform.FileManagerName`; feature inventory added to `PARITY.md`.

### 1. Make the engine work on any system
- `PathUtil`: handle `/` as well as `\`, and make the case handling platform-aware. exFAT ignores case, so the current behaviour is right for the library disk.
- **Unicode normalization:** standardize paths when comparing them. Accented letters such as Ø, Å and é can be stored in two forms, and Mac and Windows don't always agree. Without this, tracks show up as "new" or "missing" after switching machines.
- **Open, needed for the device view (found 2026-12-06):** `VolumeInfo` (sync cards) is still Windows-only. `GetSerial`, `List` and `ForFolder` call kernel32, which on a Mac throws `DllNotFoundException` that nothing catches. `DriveStorageInfo` and `Resolve(Folder)` use `Path.GetPathRoot`, which is always `/` on a Mac, so the storage bar would show the startup disk and an unplugged card's folder would count as connected. Finding the mount with `MacVolumeLocator.MountFor` fixes those without any format change. **Needs Tor's OK:** a card's id on the Mac (`Destination` only holds a `uint` Windows serial, so a new field is a stored-data change, PARITY rule 5). Don't fall back to `/Volumes/<name>`: two cards named "NO NAME" would look the same.
- `VolumeInfo`: identify volumes on Mac by volume UUID (`diskutil info -plist` or `statfs`) instead of the Windows serial number.
- `FfmpegLocator`: **done 2026-12-06** (works on Windows and Mac: own downloaded copy first, then `tools/`, then PATH, with Homebrew folders as a Mac fallback). Unicode-normalised path keys and ignoring `._*`/`.DS_Store`/system folders were already in place.
- `RecycleBin`: use the Mac Trash (`NSFileManager trashItem`) instead of the Windows function.
- **Ignore macOS junk files when scanning, on both systems:** `._*`, `.DS_Store`, `.Spotlight-V100`, `.fseventsd`, `.Trashes`. On exFAT the Mac writes `._` files next to masters it touches, including after tag edits.
- Run all existing tests on the Mac. **Done 2026-12-06 on Apple Silicon:** Core 226, Sync 163, Shared 71, Playback 18 all pass (needs `brew install ffmpeg-full` and `scripts/get-native-deps.sh`). Found and fixed: tests that hard-coded Windows paths and number formats, `file://` playlist links losing their leading slash, and a random conversion failure on a Mac (lowering ffmpeg's priority after it had already finished threw "No such process"). The fingerprint test skips itself on an ffmpeg without chromaprint (Homebrew's has none); **the app's own ffmpeg build now exists for the Mac (2026-12-07):** `scripts/build-ffmpeg.sh` has a Mac branch (static libraries, soxr/chromaprint/bs2b built from the sources Homebrew fetches, ad-hoc signed; needs the Homebrew packages listed at the top of the script), `scripts/package-ffmpeg.sh` makes `ffmpeg-9.1-mac-arm64.zip`, which is on the `ffmpeg-9.1` Release, and `FfmpegRelease.Current` has the Mac entry. All 486 engine tests pass with it, the fingerprint test included, and `FfmpegReleaseNetworkTests` downloads, verifies and runs it from the release. The result needs at least the macOS it was built on (the Homebrew libraries target it).

### 2. Identify library folders by disk, not by path

*Status 2026-12-06: the engine side is done (`IVolumeLocator`, `RootRepository` remembers each folder's disk id and the path inside it, `WindowsVolumeLocator`). The Mac needs its own locator (volume UUID); written and tested on the Mac. **Done 2026-12-06:** `MacVolumeLocator` (`TorTunes.Core.Library`), tests with pretend disks plus the real startup disk. The Mac host must set `Volumes.Locator = new MacVolumeLocator()` at startup.*
- Store library roots the same way SD card presets are stored: disk ID plus a path inside the disk. `E:\Music` on the PC and `/Volumes/<disk>/Music` on the Mac then resolve to the same library. This also fixes changing drive letters on Windows.

### 3. Store playlists and presets on the disk

*Status 2026-12-06: **done for ids, playlists, favorites, kept-out songs, play history and sync presets** (`LIBRARY-DISK-FORMAT.md`, `TorTunes.Core.Home`, Settings -> Library disk, switched off until Tor turns it on). Presets travel without their destination (a drive is per computer); a preset that arrives on a computer with no destination yet needs one chosen.*
- **On each computer (cache, can be rebuilt):** scan results, cover thumbnails, audio hashes.
- **On the disk (`.tortunes/`):** playlists, sync presets, library settings. Whichever machine the disk is plugged into sees the same setup.
- Write a one-time move from the current database.
- Sync manifests already keep a copy on the SD card using library-relative paths, so no change is needed there.
- On the Mac, put a `.metadata_never_index` file on the disk so Spotlight doesn't index it.

### 4. Playback on the Mac
- ManagedBass and BASS have Mac versions, so the queue and gapless playback carry over. **Checked 2026-12-06:** the Playback tests, gapless included, pass on Apple Silicon with BASS from `scripts/get-native-deps.sh` (`.dylib` files in `tools/bass`).
- Exclusive mode (WASAPI) is Windows-only. Leave it out of the Mac v1. A later Mac option could switch the output's sample rate to match each track through CoreAudio.
- `DeviceWatcher` uses Windows audio APIs (COM). Replace it with CoreAudio notifications, or rely on BASS's "device lost" signal.

### 5. The engine as a helper, and the SwiftUI interface
- **Bridge first:** the C# engine runs as a helper program inside the Mac app. Swift sends requests (list albums, play, start sync) and receives events (now playing changed, library updated). Start with a local channel (stdio or a Unix socket), not a compiled library. Big lists use a paged interface, never all 20,000 songs at once.
- **Small test before committing:** a SwiftUI window that lists albums through the helper, to check the bridge feels solid. **Built 2026-12-06 (waiting for Tor's verdict):** `src/TorTunes.MacHost` (the helper, `BRIDGE.md`) and `mac/TorTunes` (Xcode project made by `xcodegen` from `project.yml`; the build publishes the helper into the app). Checks: `dotnet test tests/TorTunes.MacHost.Tests`, `mac/check-host.sh`, `mac/check-app.sh`. Songs and the other views wait until Tor has judged this window. Tor tried it 2026-12-06: it opens and scans, but nothing is clickable yet and there is no import dialog (not built). Open questions for the Windows side are in `PARITY.md`, "Questions from the Mac side". **2026-12-07:** Windows answered them (all in `PARITY.md`). Mac now has the sidebar (Library pages from the shared `SidebarLayout`; only Albums and Songs are built, the rest say so), a search box that filters the open page, and a Songs list that loads a page at a time with sortable columns (`mac/check-app.sh` covers it). **Player bar and playback done (2026-12-07):** play/pause, previous/next, seek, volume, shuffle, repeat, cover and title; double-click a song or an album tile plays it (`PlayerService` through the bridge, BASS shared mode). Not yet: media keys and system Now Playing, output device choice, Up Next. **Open album done (2026-12-07), first version:** one click on a tile opens a card under its row (tinted from the cover, Play and Shuffle, songs in one or two columns, double-click a song plays from it), a second click closes it, double-click on a tile plays the album. Not yet in the card: hearts, the "..." menu and right-click menus, multi-select, drag cover art, the other two Albums views (Albums with songs, Gallery), tile size slider and sort buttons, arrow keys. Library-disk wiring: `LibraryService.StartAsync` already calls `Home.Prepare()` and syncs after scans, but the Settings switch is not built, so it stays off. Next (suggested): Import dialog, then Artists, tag editor, device view, playlists, Settings.
- Then go view by view in SPEC §10 order: Songs → now-playing bar → Albums/Artists → tag editor → device view → playlists → settings.
- **Mac look and behaviour, not a copy of Windows:** traffic-light window frame, a real menu bar with Cmd shortcuts (Cmd+, for settings), a translucent system sidebar, SF font and SF Symbols, sheets instead of centred dialogs, selection and focus following the system accent (amber stays for the icon and brand moments), trackpad scrolling, Quick Look on spacebar, Now Playing and media keys through the system.
- Keep drag-and-drop cover art and virtualized lists (20,000+ tracks) working.
- Develop and test on the MacBook (Xcode). The PC can't build Swift.

### 6. Package the Mac app
- Build a `.app` for Apple Silicon, with the C# helper (and the .NET runtime it needs), the BASS `.dylib` files and an arm64 `ffmpeg` bundled inside. Sign the helper as well as the app.
- For personal use, ad-hoc signing is enough; allow the app once in Privacy & Security. The Apple Developer account ($99/year) is only needed to share it without warnings.

---

## Distribution and licences

How people outside the project get the app (build from source, unsigned installers, no paid signing), what we may bundle, and the in-app licences section are in `DISTRIBUTION.md`. One repo for both apps; downloads on the Releases page.

## Things to watch on the Mac

1. **SD card junk:** macOS writes `._*` files and system folders to FAT/exFAT cards. The JM21 may show `._` files as broken tracks, and they skew the storage bar. Sync should avoid creating them (`COPYFILE_DISABLE`), clean them up afterwards (`dot_clean`), and write `.metadata_never_index` to the card. Remember the safety rule: delete only files the preset created, plus these known macOS junk files.
2. **Tag edits on either machine:** fine. The other machine sees the changed modification time and rescans. Tag-only changes don't change the audio hash, so they never cause re-conversion.
3. **SPEC.md:** "macOS/Linux" is listed under non-goals (§2). Update it when this work starts.

## Tor's to-dos

- [x] Create an empty private `TorTunes` repo on GitHub
- [x] Let Claude Code connect the repo and push
- [x] Add the commit-and-push rule to `CLAUDE.md`
- [x] Install the .NET SDK and Git on the MacBook (done 2026-12-06, with Xcode, ffmpeg-full and xcodegen)
- [ ] *(Later)* Test with the real library disk and the JM21 card on both machines
- [ ] *(Later)* Allow TorTunes once in macOS Privacy & Security

### Import to Library on the Mac (2026-12-07)
Done: helper methods `import.scan/plan/run/cancel` with progress events (BRIDGE.md), `MacTrash` (originals go to the Trash through NSFileManager, never deleted for good), and the SwiftUI sheet with the Windows dialog's three steps (Source with drop target, Tags per album with song tick boxes, Options with library folder, copy or convert to FLAC, quality, trash originals, live plan and duplicate check) plus a progress/result card at the bottom of the sidebar. Checks: `mac/check-import.sh` (real import through the helper, edited names, originals untouched) and `--check` in `mac/check-app.sh`. Not yet: per-song tag editing and cover choice in the Tags step (album level only), "convert only these quality groups" checkboxes (the helper supports `skipConvert`), folder cover option. Visual look untested here (no display).

### Artists and Genres (2026-12-07)
Done on the Mac: both pages are a list of names with the chosen name's albums beside it (`library.groups`, and `library.albums` takes `kind` + `name`). Rules come from `Grouping`/`PageRules`, so they match Windows. Not yet: artist hearts and menus.

### Tag editor (2026-12-07)
Done on the Mac: Get Info (⌘I, right-click, toolbar) on selected songs and Edit Tags on the album card open one sheet with all fields; fields that differ show "Multiple values" and are written only when typed in; cover choose/remove; Undo in a bottom notice. Engine: shared `TagOperations`. Checks: `mac/check-tags.sh`, app check. Not yet: drag a cover image onto an album, online lookup, "Move Featured Artists", folder-cover option, resize options (use the shared settings), tag editor on Artists pages.

### Playlists (2026-12-07)
Done on the Mac: Playlists section in the sidebar (New Playlist, rename, delete with confirmation), a playlist page (play, shuffle, double-click, remove), "Add to Playlist" in the song right-click menu (with New Playlist…) and the shared "already in this playlist" question. Checks: `mac/check-playlists.sh`, app check. Stored data is the shared `PlaylistRepository`, nothing new on disk. Not yet: drag songs in or reorder, add from album card, M3U8 import/export, "Add to Queue"/Up Next.

### Hearts and the other Library pages (2026-12-07)
Done on the Mac: hearts on songs (Songs page, lists), Favorites (songs), Recently Played, Most Played, Recently Added with date sections; the play queue follows tag edits and rescans; waveform seek bar and animated playing bars. Audit against the Windows startup found and fixed: queue refresh after library changes, ffmpeg download folder, number validation in the tag editor. Check: `mac/check-browse.sh`, app check. Not yet: hearts on albums and artists (and the Favorites page showing them), sort by heart in the Songs header.

### Looking at the Mac app without a display (2026-12-07)
`mac/snapshot.sh` builds the app, fills a throwaway library and has the app draw its own window into PNG files (`mac/snapshots/`, not committed): pages, an open album card with a song playing, the Import sheet and the tag editor. The sidebar is drawn on its own because the window server draws the real one. Screenshots of the Windows app are kept in `Windows screens/`, local only (git-ignored; never commit screenshots of the real library).
Done after that (same day): Albums page cover-size slider, A-Z/Z-A (also on Artists and Genres), the three views (covers, albums with songs, gallery), album heart, all remembered. Still open: album card "..." menu; no Devices section or Settings in the sidebar; no "Library" header with + ; no "Playing from" label, queue button or big now-playing cover view; song rows have no right-click "Show in Finder"; waveform only judged on test tones.
