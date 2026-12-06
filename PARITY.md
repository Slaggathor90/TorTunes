# PARITY.md — keeping the Windows and Mac apps in step

TorTunes has two interfaces on one engine:

- **Windows:** WinUI 3, `src/TorTunes.App`.
- **Mac:** native SwiftUI (not started; see `MAC-PLAN.md`), built on the MacBook.
- **Shared:** Core, Sync, Playback and the shared logic layer. A change there reaches both apps by itself. Only what the user sees and touches needs to be built twice.

Git is how the two machines talk. This file is the notice board: whichever machine you work on, read it first, and add to it whenever you change something the other side must follow.

## Rules (for Claude Code on either machine)

1. **Start of every session:** `git pull`, then read **Open items** below and the **Last caught up** markers.
2. **When a change touches what the user sees or does** (a new setting, a screen, a menu item, a drag and drop, wording, a shortcut), add a line to **Open items** for the other side before committing. Say what changed, why, and the commit it came in. If the other side doesn't need it, write the item as `n/a` with the reason (for example, Windows-only focus handling).
3. **Shared-layer changes** (Core, Sync, Playback, shared logic) need no line unless the other side's screens must show something new. Mention the bridge or API change if there is one.
4. **When an item is done on the other side,** move it to **Done** with the commit.
5. **Data or format changes** (database, `.tortunes/` files, `SYNC-FORMAT.md`) always get a line, marked on both sides, and `SYNC-FORMAT.md` still needs Tor's OK.
6. Commit this file together with the change it describes, and push so the other machine sees it.

## Last caught up

Update these when a side has reviewed everything up to a commit. To see what changed in one interface since then:

```
git log --oneline <commit>..HEAD -- src/TorTunes.App     # Windows interface changes (for the Mac side)
git log --oneline <commit>..HEAD -- mac                  # Mac interface changes (for the Windows side; folder name may change)
git log --oneline <commit>..HEAD -- src/TorTunes.Core src/TorTunes.Sync src/TorTunes.Playback   # shared engine changes
```

| Side | Last caught up to | Date |
|---|---|---|
| Windows (has seen the Mac side up to) | — (no Mac app yet) | |
| Mac (has seen the Windows side up to) | — (Mac app not started) | |

## Open items

Format: `- [ ] <what changed> — came in <commit> — for <Windows|Mac> — <notes>`

The Mac interface doesn't exist yet. Until it does, the Windows changes below are the starting list for it, and the feature inventory from step 0 of `MAC-PLAN.md` replaces this seed.

- [ ] Customize sidebar: choose which Library pages show and their order (Settings → Sidebar). Saved as `sidebar_library`, format `recent,-played,albums,…` — Windows `0582838`, `45a51f4` — for Mac — the Mac sidebar should offer the same; pages: Recently Added, Recently Played, Most Played, Favorites, Albums, Artists, Genres, Songs. Playlists and Devices are not part of it. Parsing and saving the layout is shared (`TorTunes.Shared.SidebarLayout`).
- [ ] Drag albums, artists, genres and songs onto a playlist (sidebar row or an open playlist page) — Windows `36b1c18`, `1a545ef` — for Mac — drop highlight and "Add to <name>" caption.
- [ ] Adding songs to a playlist asks "Skip duplicates / Add duplicates / Cancel" when some are already in it; notice "No new songs added to "<name>"." when all were — Windows `5d5f1b2`, `d3b1c30` — for Mac — applies to every way of adding (drop and the "Add to Playlist" menu). The duplicate check and its wording are shared (`TorTunes.Shared.PlaylistRules`); the Mac app only needs the dialog.
- [ ] Clicking away from a text, number or suggestion box moves focus off it — Windows `d3c0f5c`, `69295e7` — for Mac — n/a, Windows-only quirk (WinUI can't focus empty areas). Check that macOS text fields behave normally.

## Done

(nothing yet)

## Feature inventory (starting list for the Mac interface)

*Written 2026-12-06 when the shared logic layer was finished. "Shared" = the logic is in `TorTunes.Shared`/Core/Sync/Playback, so the Mac interface only needs the screens. Tick a line when the Mac has it.*

**Pages and navigation** (sidebar order and visibility is user-chosen: `SidebarLayout`, shared)
- [ ] Recently Added, Recently Played, Most Played, Favorites, Albums, Artists, Genres, Songs
- [ ] Playlists (create, rename, delete, reorder songs; drop albums/artists/genres/songs on one; duplicate prompt: `PlaylistRules`)
- [ ] Devices (one page per sync preset), Settings, Customize sidebar
- [ ] Search box that filters the current page (`LibraryFilter`), sort and year-sort toggles

**Playback** (engine shared: `PlayerService`, queue, gapless)
- [ ] Player bar: play/pause, next/previous, seek with waveform, volume, shuffle/repeat, now-playing cover
- [ ] Big now-playing cover view; "go to where it was played from" (`PlaySources`)
- [ ] Media keys and system Now Playing
- [ ] Output device choice; Windows-only: exclusive mode (WASAPI)

**Library**
- [ ] Add/remove library folders (nested folders rejected), scan, live refresh after edits
- [ ] Hearts for songs, albums and artists (`FavoritesService`); favorites come back from the card
- [ ] Delete Album/Song with the "also move files to the trash" tick box and Undo (`DeleteOperations`; wording says Recycle Bin or Trash)
- [ ] Restore kept-out songs in Settings

**Tags**
- [ ] Tag editor (songs), Edit Artist Tags, Edit Album Tags (`TagOperations`: save, Undo, featured artists to title)
- [ ] Look Up Online, Find Cover Art, cover resize settings
- [ ] Import to Library (copy/move with tags, optionally move originals to the trash)

**Sync**
- [ ] Presets (what to include, conversion limits), preview dialog, progress, stop
- [ ] One-click sync and Sync all devices; storage bar; JM21 files (`library.json`, covers, `favorites.json`)

**Other**
- [ ] "Show in File Explorer" / "Show in Finder" (`IPlatform`), open data and log folders
- [ ] Settings: appearance, playback, cover art, sync, sidebar, About and licences (not built yet; see `DISTRIBUTION.md`)

**Still Windows-only classes (the Mac supplies its own):** `MediaKeys`, `DriveKind` (spinning-disk check for import speed), `MultiFolderPicker`, `WinPlayerService` (cover pictures), `WindowsTrash`, `WindowsPlatform`, `WinUiDispatcher`.
