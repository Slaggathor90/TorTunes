# TorTunes

A Windows 11 music library app: an iTunes-style player and tag editor, plus one-click mirror sync of a chosen part of the library to an SD card or folder, converting only when the source is higher quality than the device needs. The full spec is in [SPEC.md](SPEC.md).

## Features

- **Library**: watch one or more music folders (FLAC, ALAC/AAC M4A, MP3, WAV, AIFF, Ogg, Opus). Live updates when files change, no duplicates, and nested folders are rejected. If a folder is missing (say the drive is unplugged), its songs are kept.
- **Import to library** (the **+** next to "Library" in the left menu) copies music into a library folder in three steps:
  1. **Source**: pick one or more folders (Ctrl or Shift + click, and "Add more folders…" for folders elsewhere) or files, or drop them in.
  2. **Tags**: the tag editor, album by album, with **Look Up Online…** to fill it in from MusicBrainz and adjust by hand afterwards. Edits go into the new copies only; source files are never modified.
  3. **Options**: original files, or converted to FLAC (original quality, or capped at 24/96 or 16/44.1; lossy files are never re-encoded and nothing is raised in quality), and optionally move the originals to the Recycle Bin.

  Import runs in the background, with progress and a Stop button at the bottom of the sidebar. Copies are named and filed from the tags, like `Karnivool/2026 In Verses/01 Ghost.flac`. Songs already in the library are skipped. To use a folder where it is instead, add it in **Settings → Library folders**.
- **Player**: Albums as a grid of covers that expand in place (with a size slider), a list with songs, or a gallery (the album big, a strip of covers below), plus Recently Added, Recently Played (the last 100 songs played, newest first, including ones skipped straight away, so a song skipped by mistake is easy to find), Most Played (the 100 most played, with play counts; a play counts once you've listened to half the song or 2 minutes, whichever comes first), Artists, Genres, Songs, Playlists. A–Z / Z–A button on Albums, Artists, Genres and Songs. Live search, a queue (Play Next / Add to Queue, drag to reorder), shuffle, repeat, and **sample-exact gapless playback**. Output is shared by default, with optional WASAPI exclusive mode.
- **Tag editor**: edit one or many songs ("Multiple values" fields are left alone unless you type in them). Genre suggests the genres already in your library, so each one is spelled the same way everywhere. Drop an image onto an album, the editor or a song selection to set the cover, with optional resizing and `cover.jpg`. Writes are atomic, and **Ctrl+Z** undoes the last edit.
- **Artist menu** (⋯ next to Shuffle on an artist): **Edit Artist Tags…** changes artist, album artist, genre, composer and comment on all the artist's songs at once. **Edit Album Tags…** opens the same album-by-album editor as Import, with Look Up Online, and saves everything as one undoable edit.
- **Look Up Online** (right-click an album or songs, or **Ctrl+L**): finds the album on MusicBrainz by name, or by how the songs sound with AcoustID, and lists every matching release (edition) with country, year, label and track count.
  - Pick a release to see its cover, album fields and track list next to your files. Every album field has a tick box, and a red **!** means writing it would change what your files say now.
  - Every track row can be edited before writing: track number, disc, artist and title. Untick rows you want left alone.
  - Red on the right means a file doesn't match its track (a different title, or a length more than 5 seconds off). Select the file and move it up or down with the arrows.
  - Nothing is written until **Apply**. It saves like the tag editor (atomic, one **Ctrl+Z** undoes it) and also stores the label and MusicBrainz IDs, so the next lookup finds the exact release straight away.
  - **Move "feat." artists to the title** (on by default): artist "A feat. B" becomes artist "A" and title "Song (feat. B)" on every row at once. Rows you've typed in are left as you wrote them.
  - **Apply cover only** writes just the release's artwork and leaves every other tag alone.
  - Identifying by sound needs a free AcoustID key: *Settings → Online lookup*. The fingerprints are made with the bundled ffmpeg, so no extra tool is needed.
- **Delete Album / Delete Song** (the ⋯ next to an album, or right-click songs): asks first, then removes the songs from the library, playlists and play history. Tick **Also move the files to the Recycle Bin** to delete the files too (restorable from the Recycle Bin; synced copies go at the next sync). Leave it unticked to keep the files: TorTunes won't add them back on rescans, and *Settings → Restore* (or **Undo** right after) brings them back.
- **Find Cover Art** (right-click): shows the covers the Cover Art Archive has for each edition of the album (the same artwork is shown once). Pick one and only the artwork is written.
- **Move Featured Artists to Title** (right-click, shown when some selected songs say "feat." in the artist): fixes all of them in one undoable step. The tag editor offers the same as a tick box.
- **Sync presets**: destination (cards are recognised by serial number, so a changed drive letter doesn't matter), a selection tree, and a conversion profile.
  - Lossy files are always copied as they are.
  - Lossless files above the limits become FLAC at the highest same-family rate under the limit (for example 24/96 → 16/48), using soxr resampling and triangular dither. Nothing is ever upsampled.
  - A preview shows the changes first, a storage bar shows the space, a live progress panel runs during the sync, and logs are kept.
  - The engine only ever deletes files it created itself.
- **Playlists**: create, reorder, import and export `.m3u8`, and copy them to the device alongside the songs.

## Download

Windows 11, from the repository's Releases page once a release is published:

- **Portable zip** (easiest): unzip anywhere and run `TorTunes\TorTunes.exe`. No installer, no certificate, no administrator rights.
- **Installer** (`TorTunes.msix`): signed with a personal certificate, so Windows asks you to trust it once. Put `TorTunes.msix`, `TorTunes.cer` and `install-msix.ps1` in one folder and run `powershell -ExecutionPolicy Bypass -File install-msix.ps1`.
- You can also build either yourself: see *Build, test, run* and `scripts\package-portable.ps1` below. Neither needs a paid signing account.

**ffmpeg** is used for conversion, waveforms and identifying songs by sound. It isn't in the download; until the app can fetch it for you, run `winget install Gyan.FFmpeg`.

TorTunes is free and open source (MIT) and has no ads, because the BASS audio library it plays through is free only for non-commercial use. The full list of components and their licences is in **Settings â†’ About and licences** and in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

**Privacy:** nothing leaves your PC unless you ask for a lookup. Looking up an album sends artist and album names to MusicBrainz; identifying by sound sends an audio fingerprint of each song to AcoustID. There is no tracking and no account.
## Setup on a new PC

```powershell
winget install Microsoft.DotNet.SDK.10
winget install Gyan.FFmpeg
winget install Git.Git
powershell -ExecutionPolicy Bypass -File scripts\get-native-deps.ps1   # downloads BASS into tools\
```

BASS ([un4seen.com](https://www.un4seen.com)) is free for non-commercial use. It isn't committed to git; the script fetches it.

If Windows refuses to load the built DLLs ("An Application Control policy has blocked this file"), Smart App Control is on. Turn it off in *Windows Security → App & browser control → Smart App Control*.

## Build, test, run

```powershell
dotnet build
dotnet test
dotnet run --project src/TorTunes.App
```

To try things on fake data without touching your real library:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\make-sample-library.ps1 -Out C:\Temp\SampleMusic
$env:TORTUNES_DB = "C:\Temp\tortunes-test\library.db"   # any path: a separate database
dotnet run --project src/TorTunes.Cli -- library add C:\Temp\SampleMusic
dotnet run --project src/TorTunes.Cli -- library scan
dotnet run --project src/TorTunes.App
```

## Command line (`tortunes-sync`)

```powershell
dotnet run --project src/TorTunes.Cli -- preset add --name "Test" --dest C:\Temp\FakeCard --all --max-bits 16 --max-rate 48000
dotnet run --project src/TorTunes.Cli -- --preset "Test" --dry-run    # show what would happen
dotnet run --project src/TorTunes.Cli -- --preset "Test"              # sync
dotnet run --project src/TorTunes.Cli -- preset list
dotnet run --project src/TorTunes.Cli -- --help
```

## Installer

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1            # builds dist\TorTunes.msix
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Install   # also trusts the certificate and installs
```

The package is signed with a personal certificate (`CN=TorTunes`) created on first run. Installing needs that certificate trusted on the PC once, which takes administrator permission. ffmpeg and BASS are bundled inside the package.

## Where things are stored

| What | Where |
|---|---|
| Library database, settings, presets, manifests | `%LOCALAPPDATA%\TorTunes\library.db` |
| Cover thumbnails | `%LOCALAPPDATA%\TorTunes\covers\` |
| Sync logs | `%LOCALAPPDATA%\TorTunes\logs\` |
| App error log | `%LOCALAPPDATA%\TorTunes\errors.log` |
| Copy of a preset's manifest | `{device}\Music\.tortunes\manifest.json` (hidden) |

When installed from the MSIX, Windows keeps the app's `%LOCALAPPDATA%` files inside the package's own data folder.

## Project layout

```
src/TorTunes.Core/      library DB, scanning, tags, audio hash, covers, playlists (no UI)
src/TorTunes.Sync/      conversion rules, planner, sync engine, manifest (no UI)
src/TorTunes.Playback/  BASS engine, queue, gapless (no UI)
src/TorTunes.Shared/    logic both the Windows and the planned Mac interface use: services, sync-all, import run, tag and delete operations, page rules (no UI)
src/TorTunes.Cli/       tortunes-sync
src/TorTunes.App/       WinUI 3 app
tests/                  xUnit tests (real audio generated with ffmpeg; sync runs against temp folders)
scripts/                dependency download, sample library, installer, portable zip, licence notices
```
