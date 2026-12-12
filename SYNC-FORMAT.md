# TorTunes sync format (desktop ⇄ JM21), version 1

This is the contract between TorTunes Desktop and TorTunes for JM21. Keep an identical copy
in both repositories. Any change bumps `formatVersion` and is made in both apps.

## Folder layout on the SD card
TorTunes Desktop syncs each preset into its **target folder** (default `Music/` on the card).
The player files live next to the sync manifest, in that folder's hidden `.tortunes` folder:

```
<SD card>/Music/                 ← the preset's target folder (whatever the preset says)
  Massive Attack/Mezzanine (1998)/03 - Teardrop.flac   ← synced songs (preset naming pattern)
  …
  .tortunes/
    manifest.json                ← desktop sync manifest (already exists; the app ignores it)
    library.json                 ← written by the desktop on every sync; the app only reads it
    favorites.json               ← written by BOTH; merged by the desktop during sync
    covers/<albumId>.jpg         ← album covers, 600×600 JPEG
```

- The JM21 app asks once for the target folder (e.g. `Music` on the SD card) and reads `.tortunes/library.json` inside it.
- All paths in `library.json` are **relative to the target folder**, with forward slashes.
- The desktop's existing safety rule (delete only what the manifest lists) means it never deletes `favorites.json`.

## IDs
Every track, album and artist has a stable ID stored in the desktop database. IDs must **not**
change when tags are edited, files are re-converted, or an album or artist is renamed in the tag editor,
or favorites would be lost. Format: a prefix plus a GUID without dashes, e.g. `t_3f2c…`, `al_…`, `ar_…`, `pl_…`.

## library.json
```json
{
  "formatVersion": 1,
  "generatedAt": "2026-12-01T18:00:00Z",
  "generator": "TorTunes Desktop 0.5",
  "presetName": "JM21 SD card",
  "recentlyAdded": [
    { "albumId": "al_…", "addedAt": "2026-12-01T17:58:12Z" }
  ],
  "artists": [
    { "id": "ar_…", "name": "Massive Attack", "sortName": "Massive Attack" }
  ],
  "albums": [
    { "id": "al_…", "title": "Mezzanine", "artistId": "ar_…", "year": 1998,
      "genre": "Trip-hop", "cover": ".tortunes/covers/al_….jpg", "trackIds": ["t_…"] }
  ],
  "tracks": [
    { "id": "t_…", "path": "Massive Attack/Mezzanine (1998)/03 - Teardrop.flac",
      "title": "Teardrop", "artist": "Massive Attack", "artistId": "ar_…", "albumId": "al_…",
      "discNo": 1, "trackNo": 3, "durationMs": 330000, "format": "FLAC 16/44.1",
      "waveform": "<base64 of 120 bytes, each a peak level 0–255>" }
  ],
  "playlists": [
    { "id": "pl_…", "name": "Late night", "trackIds": ["t_…"] }
  ]
}
```
- Only songs that are actually on the card for this preset are listed. Albums, artists and playlists only include those songs.
- `artistId` is the album artist (Album Artist, falling back to Artist); `artist` is the song's own artist text for display.
- `format` describes the **copy on the card** (after any conversion), e.g. "FLAC 16/44.1", "ALAC 16/44.1", "MP3 320 kbps" or "AAC 192 kbps". Added 2026-12-12 (approved by Tor): conversion rules can also produce **ALAC** (`.m4a`), **MP3** (`.mp3`, ID3v2.3 tags) and **AAC** (`.m4a`) files, so the manifest's `OutCodec` can be `Alac`, `Mp3` or `Aac` as well as `Flac`. The player must be able to play these when a preset uses such a rule; the layout and every other field are unchanged, so `formatVersion` stays 1.
- `cover` is omitted when the album has no cover. Genres are taken from albums (`album.genre`).
- `waveform` is worked out by the desktop from the master audio and cached, so it isn't recalculated every sync. Empty string if not available.
- `recentlyAdded`: the 50 most recently added albums, newest first. An album's `addedAt` is the latest time any of its songs was **first** copied to the card. Tag-only updates, re-converts, repairs and re-copies of songs already on the card don't change it. A song removed from the card and added again later counts as new.
- The desktop writes `library.json` last, after all audio and covers are copied, as a temp file renamed into place, so the app never reads a half-finished sync.

## favorites.json
```json
{
  "formatVersion": 1,
  "items": [
    { "type": "track",  "id": "t_…",  "favorite": true,  "changedAt": "2026-12-01T20:14:03Z" },
    { "type": "album",  "id": "al_…", "favorite": false, "changedAt": "2026-12-02T08:01:10Z" },
    { "type": "artist", "id": "ar_…", "favorite": true,  "changedAt": "2026-12-02T08:05:44Z" }
  ]
}
```
- `type` is `track`, `album` or `artist`.
- Un-favoriting keeps the item with `"favorite": false`, so removals sync too.
- **The app** updates an item (with the current time, UTC) whenever a heart is tapped, writing atomically (temp file + rename).
- **The desktop, during sync:** reads the card's `favorites.json` at the start, merges it with its own favorites (for each item, the newer `changedAt` wins; on a tie the desktop wins), saves the result in its database, and writes the merged file back (temp file + rename). The written file contains **all** the library's favorites, not only those on the card.
- The app ignores items whose IDs aren't in `library.json`.
