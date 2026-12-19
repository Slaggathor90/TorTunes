# LIBRARY-DISK-FORMAT.md — what TorTunes keeps on the library disk

Tor moves the external library disk between a PC and a Mac. Anything that is *his* (playlists, hearts, history, which songs he deleted) therefore lives on the disk, in a `.tortunes` folder inside the home library folder. Each computer keeps only a cache (scan results, thumbnails) and machine settings (volume, output device) locally.

This is a different file set from the SD card's `.tortunes` folder (`SYNC-FORMAT.md`). Changing this format needs Tor's OK.

## Where

`<music folder>/.tortunes/*.json`, next to the library file (below). Always on for an opened library (the old Settings switch `home_sync` is gone, 2026-12-19). The scanner ignores the `.tortunes` folder. TorTunes does not watch folders: it rescans when a library opens and when the person presses Rescan.

## The library file (2026-12-19)

`<music folder>/TorTunes Library.tortuneslibrary`, JSON: `{"format": 1, "name", "id" (GUID), "created"}`. Small on purpose; the data stays in `.tortunes`. The music folder is the folder the file sits in, so the library can be opened from any path: another drive letter, a backup disk, `\\server\share`, `/Volumes/share`. Written atomically with a `.bak`; a damaged file or a newer `format` is never overwritten. The existing library gets its file the first time it is opened. Opening a library switches to it; one library is never merged into another.

**On each computer (local only, never on the disk):** `libraries.json` in the app's data folder lists the library files opened here and the one open last. The database is `libraries/<library id>/library.db`, one per library id (the library that existed before library files keeps its old `library.db`). Only the remembered files are looked at when a disk appears; no other disk is read.

## Files

All share one wrapper: `{"format": 1, "writer": "<machine>", "saved": "<UTC>", "items": [ {"key", "changed", "deleted", "value"} ]}`

- `key`: a name that means the same on every computer.
- `changed`: UTC ticks of the last change (whole milliseconds).
- `deleted`: true is a marker, so a deletion travels too.
- `value`: the item's data (JSON object).

| File | Key | Value |
|---|---|---|
| `ids.json` | `t\|<path inside the library folder>` (Unicode NFC, upper-case, forward slashes; since 2026-12-19. Older files used `<folder path inside disk>/<path>`; those keys are still read, new ones are written) | `{uid, hash, added}`: the song's id, audio hash (fallback when a file is renamed) and date added |
|  | `al\|<album key>`, `ar\|<artist key>` | `{uid}` |
| `playlists.json` | `pl\|<playlist id>` | `{name, songs:[song ids in order]}` |
| `favorites.json` | `<track\|album\|artist>\|<id>` | `{}`; `deleted` = un-hearted |
| `removed.json` | same key as a song | `{rel}` (older files also have `root`, the folder's path inside its disk); songs deleted from the library with the files kept; `deleted` = restored |
| `presets.json` | `preset\|<preset id>` | the whole preset (name, what to include, conversion, covers, naming) **without its destination**; songs and playlists inside the selection are ids. Each computer keeps its own destination, so a preset new on a computer waits for one. Since 2026-12-12 a preset's `Profile` may hold `Rules` (the conversion rules, enums written as words; see `ConversionRule`); presets without it behave as before |
| `plays.json` | `p\|<song id>\|<start ticks>` | `{counted: 0 or 1}` |

Nothing on the disk contains a local database number or an absolute path.

## Rules

1. **Merge, never replace.** Per item the newer `changed` wins. At the very same moment: a deletion wins, then the larger value text (so both computers settle on the same answer). Items on one side only are kept. For `ids.json`, ties go to the disk: whoever wrote an id first is the master.
2. **Order on every start:** read `ids.json` first, then scan (new songs adopt the disk's ids), then merge everything else. A computer that scanned before it learned the disk's ids adopts them, and its hearts follow.
3. **Never overwrite what can't be read.** A damaged file, or one with a `format` newer than this build knows, is left alone and reported. Writes are atomic (temp file, rename); the previous version is kept as `.bak`.
4. **Songs not scanned yet are not lost.** A playlist taken from the disk keeps its full song list aside until every song has been scanned (`playlists.uids_json`).
5. **Deleting a song** removes it from playlists and counts as a change to them.
6. **The first open of an older library** copies its database to `library.db.before-library-file.bak`, adds the library file, and only ever writes to the disk; local rows are never deleted by it.
7. **Missing files are never deleted songs.** A folder that is missing, or shows no songs at all while the library has many, is skipped by the scan and its songs are kept.

## Not on the disk yet

- Machine settings (volume, output device, window layout) stay local on purpose.
- One library is one music folder. A database from before library files may hold more folders: the first (by path inside its disk) is the library, the others keep their old disk-path keys.
