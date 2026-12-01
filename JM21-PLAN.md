# JM21 player support — plan for TorTunes Desktop

Goal: make every sync also write the files the **TorTunes for JM21** Android app reads, and bring
favorites back from the card. The exact file formats are in `SYNC-FORMAT.md` (the contract between
the two apps: follow it to the letter and don't change it without asking Tor).

## Rule changes Tor has approved
Update `SPEC.md` (§2 non-goals, §7, §8 as needed) and `CLAUDE.md` to say:
- **Favorites are the one thing that comes back from the card.** The destination still never changes masters, tags or anything else in the library. Masters stay sacred: favorites live only in the database, never in tags.
- Sync may write and own player files in `{target}/.tortunes/` (`library.json`, `covers/`) and reads and writes `{target}/.tortunes/favorites.json`. `favorites.json` is shared with the JM21 app and must never be deleted by sync.

## Steps (one commit each, tests first, build and tests passing)

### 1. Stable IDs
- Add a `uid` (GUID) to every track, set once and kept through rescans and tag edits.
- Add `albums` and `artists` tables with a `uid` each, keyed by the normalized grouping key (album: Album Artist/Artist + Album; artist: Album Artist/Artist).
- When the tag editor renames an album or artist (every track of the group moves to the new name), the existing `uid` moves to the new key instead of a new one being made. If only some tracks move, the moved ones join (or create) the target group.
- Nice to have: when a file is moved or renamed outside the app and a "new" track appears with the same audio hash as a just-removed one, carry over its `uid` and favorite.
- Playlists get a `uid` too.
- Tests: rescan keeps uids; tag edit of album name keeps the album uid; tag edit of one track moves only that track.

### 2. Favorites in the database
- New table `favorites (type TEXT, uid TEXT, favorite INTEGER, changed_ticks INTEGER, PRIMARY KEY(type, uid))`, with type `track` / `album` / `artist`.
- A small `FavoritesRepository` in `TorTunes.Core` (get, set with the current UTC time, merge).
- Merge rule (unit-tested): per item, newer `changed_ticks` wins; on a tie the desktop wins; un-favorites are kept as `favorite = 0` so removals propagate.
- Desktop UI is **optional for now**: if quick, a heart in the Songs table and the album detail, and a Favorites entry in the sidebar. Don't let it delay steps 3–7.

### 3. "First copied" time in the manifest
- Add `FirstSyncedAt` to manifest entries (DB and `manifest.json`). Set it when a song is added to the destination; keep it unchanged on tag-only updates, re-encodes, repairs and moves. Existing entries take their current `SyncedAt`.
- Tests for each case.

### 4. Waveforms
- New table `waveforms (audio_hash TEXT PRIMARY KEY, data BLOB)`: 120 peak values (0–255) from the master's decoded audio (ffmpeg to mono PCM at a low rate is fine), split into 120 equal time slices, scaled so the loudest slice is 255.
- Calculated during sync for songs that don't have one yet, off the UI thread, in parallel with conversions, and cancellable. Keyed by audio hash, so tag edits never recalculate it.
- If it fails for a song, log it and write an empty waveform; never fail the sync because of it.

### 5. Covers
- During sync, for every album on the destination, write `{target}/.tortunes/covers/<albumId>.jpg`: 600×600 JPEG from the master's embedded art (or `cover.jpg` in its folder). Rewrite only when the cover hash changed.
- Record covers in the manifest (a new entry kind, like playlists), so the delete-only-what-we-created rule covers them: covers of albums no longer on the card are removed.

### 6. Favorites sync
- At the **start** of every sync: if `{target}/.tortunes/favorites.json` exists, read it, merge it into the database (step 2's rule), and show "N favorites from JM21" in the sync summary/log.
- At the **end**: write the merged favorites (all of them) back to `favorites.json` (temp file + rename).
- A missing or broken file is logged and skipped, never fatal. Never delete it.

### 7. library.json
- At the very end of every sync (after songs, covers, playlists and favorites), build `library.json` from what is actually on the destination per the manifest, exactly as in `SYNC-FORMAT.md`, and write it with temp file + rename.
- `recentlyAdded`: per album, the latest `FirstSyncedAt` of its songs on the card; the 50 newest, newest first.
- Playlists: the preset's selected playlists, containing only songs on the card.
- Also write it on a dry run? No: dry runs write nothing.
- Add a CLI check: `tortunes-sync --preset X --dry-run` prints how many tracks/albums/covers/favorites would go into `library.json`.
- Tests: a sync against a throwaway folder produces a `library.json` that parses, has stable ids across two syncs, uses paths relative to the target folder, and lists only synced songs.

### 8. Preset option
- New preset checkbox **"Write JM21 player files"**, on by default. When off, steps 4–7 are skipped for that preset.

## Done when
A sync to a throwaway folder produces `.tortunes/library.json`, `.tortunes/covers/` and `.tortunes/favorites.json` matching `SYNC-FORMAT.md`; a hand-edited `favorites.json` merges correctly on the next sync; all existing tests still pass. Then Tor tests once on the real SD card.
