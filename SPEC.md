# TorTunes — Product Spec

*A Windows 11 music library app: iTunes-style player and tag editor, plus selective one-click mirror sync to a memory card or folder, converting files when needed.*

## 1. Goals

- Looks and feels like a modern iTunes: album grid with covers, clean lists, dark mode.
- Works properly as a day-to-day player on the PC.
- One or more **library folders** on disk are the source of truth (the "masters").
- **Sync presets** mirror a chosen selection of the library to a destination (SD card or folder) with one click, converting only when the source is higher quality than the preset's target.
- A **device view** shows what's on the destination, how storage is used, and how each file links back to its master.

## 2. Non-goals (v1)

- Streaming services, Apple Music integration
- Syncing over USB/MTP directly to an Android player (sync to the SD card through a card reader, or to a folder)
- Two-way sync. The destination never changes the library, with one exception: **favorites** come back from the card (§7.6). Favorites live only in the database, never in tags, so masters stay untouched.
- Linux. (macOS is in scope since 2026-12-06: a native SwiftUI app on the same engine, see `MAC-PLAN.md`.)

## 3. Core concepts

| Concept | Meaning |
|---|---|
| **Library root** | A folder the app watches. Masters live here. Nested roots are rejected (prevents duplicates). |
| **Master** | An audio file in a library root. Identified by normalized absolute path. |
| **Preset** | Destination + selection + conversion profile + options. |
| **Destination** | A folder path, or a removable volume identified by volume serial/label, so the preset follows the card even if its drive letter changes. |
| **Selection** | The artists, albums, playlists and individual tracks chosen for a preset. |
| **Manifest** | A record of every file the preset has written to the destination and which master it came from. |

## 4. Library

- Add/remove library roots in settings. Initial full scan, then a `FileSystemWatcher` for live changes, plus a manual **Rescan** button.
- Supported formats: FLAC, ALAC/M4A, AAC/M4A, MP3, WAV, AIFF, OGG/Opus (play + tag where TagLib supports it).
- Library DB (SQLite) stores path, mtime, size, duration, codec, bit depth, sample rate, bitrate, tags, **audio hash** (see §7.4) and cover thumbnail cache.
- **No duplicates:** one row per normalized path. Re-adding a folder or rescanning updates existing rows and never inserts duplicates.
- Grouping uses **Album Artist** (falls back to Artist), Album, Disc, Track.

## 5. Player

- Views: **Albums** (cover grid), **Artists**, **Songs** (sortable table), **Playlists**.
- Search box filtering all views live.
- Transport: play/pause, next/previous, seek, volume, shuffle, repeat; now-playing bar with cover.
- Play queue: "Play next", "Add to queue", reorder.
- **Gapless playback** between consecutive tracks.
- Output: shared mode by default; optional WASAPI exclusive mode in settings.
- Playlists: create, edit, reorder; stored in the DB; importable/exportable as `.m3u8`.

## 6. Tag editing

- Edit one or many tracks at once (multi-select → editor). Fields that differ across the selection show "Multiple values" and are left alone unless edited.
- Fields: Title, Artist, Album Artist, Album, Year, Genre, Track #/total, Disc #/total, Composer, Comment.
- **Cover art by drag and drop:** drop an image onto an album in the grid, the editor's art well, or a track selection → embedded in every affected file. Option: also write `cover.jpg` into the album folder. Option: resize on embed (default max 1000 px, JPEG quality 90).
- Tag edits write to the master files (the only time the app modifies masters). Views update **immediately** after a save; no stale lists.
- Undo for the most recent tag edit batch.
- **Delete Album / Delete Song** (album ⋯ menu, song right-click menu): after a confirmation, removes the songs from the library, playlists and play history. A tick box also moves the files to the Recycle Bin; unticked, the files stay on disk and scans skip them until restored (Settings → Restore, or Undo right after).

## 7. Sync

### 7.1 Presets

A preset contains:
- Name (e.g. "JM21 SD card")
- Destination (folder or removable volume) and a target subfolder (default `Music/`)
- Selection (§7.2)
- Conversion profile (§7.3)
- Cover art option for copies: keep as-is, or resize to max N px
- Folder/file naming pattern, default `{AlbumArtist}/{Album} ({Year})/{Disc-}{Track:00} - {Title}.{ext}` with characters FAT32/exFAT reject replaced
- Export selected playlists as `.m3u8` to the destination (on/off)

Several presets can exist; each has its own manifest.

### 7.2 Selection and storage

- Tree with checkboxes: Artist → Album → Track, plus a Playlists section. Checking an artist includes albums added to that artist later; checking a playlist syncs its current contents.
- **Storage bar** (always visible in the device view), segmented like iTunes:
  - Other files on the volume
  - Music already synced by this preset
  - **To be added**
  - **To be removed**
  - Free space after sync
- Sizes for files that will be converted are **estimated** from duration × the profile's typical bitrate, then corrected with real sizes as files are written.
- Sync is blocked, with a clear message, if the projected result exceeds free space.

### 7.3 Conversion profile

- Target format (v1: FLAC) with **max bit depth** (16/24) and **max sample rate** (44.1/48/88.2/96 kHz).
- **Pass-through formats:** a list of formats copied untouched as long as they are within the limits (default: FLAC, MP3, AAC, ALAC).
- Rules, applied per file:
  1. Lossy source (MP3, AAC, OGG, Opus) → **always copied as-is**. Never transcoded.
  2. Lossless source within the limits and in a pass-through format → copied as-is.
  3. Lossless source above the limits, or not in a pass-through format → converted to the target.
  4. **Never upsample, never increase bit depth.**
- Sample rate mapping keeps the rate family: 88.2/176.4/352.8 → 44.1; 96/192/384 → 48 (both capped at the profile max).
- Bit depth reduction uses **triangular dither**. Resampling uses the high-quality soxr resampler.
- Tags and cover art are written onto converted files **after** conversion by the app (TagLib), not left to ffmpeg, so copies always match the master.

**Conversion rules (added 2026-12-12, asked for by Tor).** A preset can instead hold an ordered list of rules (`ConversionProfile.Rules`). Each rule is "songs like *source* (FLAC or ALAC, WAV or AIFF, any lossless, lossy …), *up to / above / any* a limit (bit depth and sample rate for lossless, kbps for lossy) → copy as it is, or convert to FLAC, ALAC, MP3 or AAC". The first rule that fits a song is used; a song no rule fits is copied as it is. A preset with no rules behaves exactly as described above. The default rules (shown for older presets) are the rules above written out, so lossy songs are still copied as they are. Only the user can add a rule that converts lossy songs, and what stays absolute is **no upsampling**:
- lossless → lossless: never more bits or a higher rate than the song, and never above the rule's own limit;
- lossy → lossy: never a higher bit rate than the song has;
- lossless → MP3/AAC: sample rate is the song's own, in its rate family, up to 48 kHz; bit rate is the rule's. MP3 files get ID3v2.3 tags.
Cover size can be set per rule for MP3 and AAC copies. Details of the file names and output types: `FileDecision` in `ConversionRules.cs`.

### 7.4 Sync engine

- **True mirror of the selection:** after a sync, the preset's destination folder contains exactly the selected tracks, no more, no less.
- One-click **Sync** button. Before running, a **preview** lists additions, updates, tag-only updates and deletions, plus the net storage change. "Sync" confirms it. (A setting can skip the preview.)
- Change detection per selected master, compared against the manifest:
  - Not in manifest → **add** (copy or convert)
  - In manifest, **audio hash changed** → **re-encode/re-copy**
  - In manifest, audio hash same but tags/art changed → **tag-only update** on the copy (no re-conversion)
  - Destination copy missing or size mismatch → **repair** (re-create)
  - Preset profile changed in a way that affects this file → **re-encode**
  - In manifest but no longer selected, or master deleted → **delete** copy
- **Audio hash:** for FLAC, the STREAMINFO MD5 of the decoded audio; for other formats, a hash of the audio data with tag blocks excluded. Tag edits therefore never change the audio hash.
- **Safety rules:**
  - The engine only deletes files listed in its own manifest. Files it didn't create are never touched, even if they sit in the target folder.
  - Player files: the engine writes and owns `{target}/.tortunes/library.json` and `{target}/.tortunes/covers/` (covers are manifest entries like songs). It reads and writes `{target}/.tortunes/favorites.json`, which is shared with the JM21 app and is **never deleted** by sync.
  - Writes go to a temp file on the destination, then rename, so an interrupted sync never leaves half-written tracks.
  - Exception: a **tag-only update** edits the copy's tags in place (a few KB instead of the whole file). Its manifest entry is marked "being edited" first; if the edit is interrupted, the next sync re-creates that copy.
  - The manifest is updated after every completed file. Interrupted syncs resume cleanly.
  - Empty folders left after deletions are removed (only inside the target folder).
- Parallel conversion (default: CPU cores − 1); copying to the destination is sequential to keep card writes fast and orderly.
- Cancel button stops cleanly after the current file.

### 7.5 Manifest

- Stored in the app's DB **and** as a copy on the destination at `{target}/.tortunes/manifest.json`, so the master↔copy links survive reinstalling the app or plugging the card into another PC (re-matched by library-relative path).
- Per entry: destination relative path, master library-relative path, master audio hash, master tag hash, profile hash, action (copied/converted), output codec/bit depth/sample rate, output size, synced-at time, first-synced time (when the song was first copied to this destination; kept through tag updates, re-encodes, repairs and moves). Covers are entries too (kind `Cover`).

### 7.6 JM21 player files and favorites

The exact formats are in `SYNC-FORMAT.md`, the contract with the TorTunes for JM21 Android app. Follow it to the letter; don't change it without asking Tor.

- Tracks, albums, artists and playlists have stable IDs (`t_…`, `al_…`, `ar_…`, `pl_…`) stored in the database. They survive rescans, tag edits, re-conversions, and album or artist renames made in the tag editor.
- Per preset, the checkbox **"Write TorTunes player files"** (on by default). When on, each sync also:
  - calculates a 120-value waveform per song (cached by audio hash; a failure gives an empty waveform, never a failed sync),
  - writes a 600×600 cover per album to `.tortunes/covers/<albumId>.jpg` (rewritten only when the cover changes; covers of albums no longer on the card are removed),
  - **favorites:** at the start, merges `.tortunes/favorites.json` into the database (per item, newer change wins; on a tie the desktop wins; un-favorites are kept so removals sync); at the end, writes all the library's favorites back (temp file + rename). A missing or broken file is logged and skipped,
  - writes `.tortunes/library.json` last, from what is actually on the card per the manifest (temp file + rename).
- **Favorites are the one thing that comes back from the card.** They live only in the database, never in tags or files in the library.
- Dry runs write nothing.

## 8. Device view

- Appears in the sidebar for each preset; shows "connected"/"not connected" for removable destinations.
- Storage bar (§7.2) at the top, the selection tree beside the contents list.
- Contents list: every synced track with status badge — **Synced**, **Converted** (with e.g. "24/96 → 16/48"), **Pending**, **Out of date**, **Will be removed**.
- Clicking a track reveals its **master** in the library; the master's context menu shows which presets include it.
- **Sync progress panel** during a sync: overall progress, current file, and a live list of each file with its action — Copying, Converting (with source → target format), Updating tags, Deleting — and errors.
- Sync log saved per run, viewable afterwards.

## 9. Look and feel

- Windows 11 native (WinUI 3, Mica background), light/dark following the system.
- iTunes-inspired layout: left sidebar (Library: Albums/Artists/Songs; Playlists; Devices/presets), main content, bottom now-playing bar.
- Album grid with large covers; clicking an album expands its track list in place.
- Responsive with 20,000+ tracks (virtualized lists, cached thumbnails, background scanning).

## 10. Build milestones

1. **Library core:** roots, scan, SQLite DB, watcher, Songs table view. Verify no duplicates on rescan/re-add.
2. **Playback:** queue, transport, now-playing bar, gapless.
3. **Album/Artist views** with cover cache and search.
4. **Tag editor** with multi-edit, drag-and-drop covers, undo, instant view refresh.
5. **Sync engine as a testable library + CLI** (`tortunes-sync --preset X --dry-run`): rules, conversion, manifest, safety. Unit tests for every rule in §7.3 and §7.4.
6. **Presets UI and device view:** selection tree, storage bar, preview, progress panel, log.
7. **Playlists** and `.m3u8` export.
8. **Polish:** styling, exclusive mode, settings, installer (MSIX).
