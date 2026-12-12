# CLAUDE.md — TorTunes

TorTunes is a Windows 11 desktop music library app: iTunes-style player and tag editor, with selective mirror sync to an SD card/folder that converts files when needed. **The full product spec is in `SPEC.md`. Read it before starting any milestone, and follow it.**

## Owner

Tor builds this with Claude Code and doesn't write C# by hand. Explain decisions briefly in plain language, keep the build working after every step, and say clearly when he needs to do something himself (install a tool, test on real hardware, pick an option).

## Stack

- **.NET 10 (LTS)**, C#, **WinUI 3** (Windows App SDK), MVVM with `CommunityToolkit.Mvvm`
- **SQLite** via `Microsoft.Data.Sqlite` (Dapper is fine for queries)
- **TagLibSharp** for reading/writing tags and embedded art
- **ManagedBass** (BASS + BASS_FLAC + BASSWASAPI) for playback and gapless; BASS is free for non-commercial use
- **ffmpeg** (bundled `ffmpeg.exe` under `tools/`, not committed if large; document download in README) for conversion, using `aresample` with `resampler=soxr` and `dither_method=triangular`
- **xUnit** for tests

## Solution layout

```
src/TorTunes.Core/      library DB, scanning, tags, models (no UI)
src/TorTunes.Sync/      sync engine, conversion rules, manifest (no UI)
src/TorTunes.Playback/  BASS wrapper, queue, gapless
src/TorTunes.Cli/       tortunes-sync command for testing sync without the UI
src/TorTunes.App/       WinUI 3 app
tests/               xUnit tests per project
```

Keep `Core`, `Sync` and `Playback` free of UI code so they can be tested.

## Commands

- Build: `dotnet build`
- Test: `dotnet test`
- Run app: from Visual Studio (F5) or `dotnet run --project src/TorTunes.App`
- Sync dry run: `dotnet run --project src/TorTunes.Cli -- --preset "<name>" --dry-run`
- First-time setup: `powershell -ExecutionPolicy Bypass -File scripts\get-native-deps.ps1` (BASS DLLs into `tools\`, not committed)
- Installer: `powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1` → `dist\TorTunes.msix`
- Test against fake data: `scripts\make-sample-library.ps1 -Out <folder>` and set `TORTUNES_DB` to a throwaway database path

## Non-negotiable rules

1. **Masters are sacred.** Only the tag editor writes to library files. Sync and conversion never modify, move or delete masters. One exception, approved by Tor: **Delete Album / Delete Song** may move master files to the **Recycle Bin** (never a permanent delete), and only when the user ticks that box in the confirmation dialog. Unticked, the files stay on disk and are kept out of the library (`removed_paths`). A second exception, asked for by Tor: the app writes its own `.tortunes` folder inside the home library folder (playlists, favorites, ids, history; see `LIBRARY-DISK-FORMAT.md`) so the data follows the disk between computers. It writes only those JSON files, never music files, and never deletes anything of Tor's.
2. **Sync deletes only what it created**: files listed in that preset's manifest, inside the preset's target folder. Never anything else. Sync may also write and own the JM21 player files in `{target}/.tortunes/` (`library.json`, `covers/`). It reads and writes `{target}/.tortunes/favorites.json`, which is shared with the JM21 app and must **never be deleted** by sync. Formats: `SYNC-FORMAT.md` (don't change it without asking Tor). One addition, approved by Tor: on the Mac, sync also removes the `._name` sidecar files macOS makes next to those same files (manifest entries and the app's own `.tortunes` files), never any other.
2a. **Favorites are the one thing that comes back from the card.** The destination still never changes masters, tags or anything else in the library. Favorites live only in the database, never in tags.
3. **Atomic writes** on the destination: write to a temp file, then rename. Update the manifest after each completed file. One exception, approved by Tor: **tag-only updates edit the copy in place** for speed, but only after its manifest entry is marked as being edited (`ManifestEntry.EditingSize`), so an interrupted edit is re-created on the next sync. A rename during a tag update records both names first, so no file is ever left unowned.
4. **Never upsample, never raise bit depth.** By default lossy sources are copied as they are; converting them happens only if the user adds a rule for it (Tor, 2026-12-12: the old "never transcode lossy" meant "no upsampling"). Follow SPEC §7.3 exactly.
5. **Tag-only changes never trigger re-conversion.** Change detection uses the audio hash (SPEC §7.4).
6. **No duplicate library rows.** Identity is the normalized absolute path; nested library roots are rejected.
7. UI must refresh immediately after tag edits and scans; never show stale data.
8. Long work (scanning, conversion, sync) runs off the UI thread and is cancellable.

## Working style

- Work milestone by milestone (SPEC §10). Finish one, with tests passing, before starting the next.
- Write unit tests for every conversion and sync rule before wiring up UI.
- Test sync against a throwaway folder, never a real SD card, until Tor says otherwise.
- Prefer small, focused commits with clear messages.
- **Commit after each completed step** (build and tests passing), and push to GitHub once the repo has a remote.
- Tell Tor when you start changing files and when you're done, so he doesn't run build scripts in between.
- **Two interfaces, one engine (Windows WinUI, Mac SwiftUI; see `MAC-PLAN.md`).** At the start of a session, `git pull` and read `PARITY.md`. Any change to what the user sees or does gets a line in `PARITY.md` for the other side, committed with the change. Shared engine and logic changes reach both apps by themselves.
- **Licences (`DISTRIBUTION.md`).** Before bundling any new library, font, icon, sound or image, check its licence and add it to the third-party notices. Bundle only what's needed; prefer letting the user fetch big tools themselves. BASS is non-commercial only: no sales or ads.
- Commits use Tor's GitHub no-reply address (set in this repo's git config), never his personal email.
