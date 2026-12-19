# BRIDGE.md — how the Mac app talks to the C# engine

The Mac app (SwiftUI, `mac/`) starts the engine as a helper program (`src/TorTunes.MacHost`, built as `TorTunesHost`) and talks to it over its standard input and output: **one JSON object per line**. Changing this is not a stored-data change, but both sides must agree, so edit this file with the code.

| Kind | Shape |
|---|---|
| Request (app → helper) | `{"id": 1, "method": "library.albums", "params": {...}}` |
| Reply (helper → app) | `{"id": 1, "result": ...}` or `{"id": 1, "error": "message"}` |
| Event (helper → app, no id) | `{"event": "library.changed", "data": {...}}` |

Rules
- Only `Bridge` writes to stdout (one lock). Everything else that prints goes to stderr. The app must read stderr too, or the helper stalls when the pipe fills.
- Requests run at the same time; replies can come in any order. Match them by `id`.
- A failing request gets an `error` reply; the helper keeps running. The helper ends when the app closes its input.
- Big lists are paged: `offset`, `limit` (at most 500) in, `total`, `offset`, `items` out. Never all songs at once.
- Pictures are not sent through the bridge: `library.cover` returns the path of a small JPEG on disk.
- The library cache is `~/Library/Application Support/TorTunes/library.db` (`TORTUNES_DB` overrides it, for tests).

## Methods

| Method | Params | Result |
|---|---|---|
| `ping` | — | `"pong"` |
| `library.status` | — | `{songs, status, scanning}` |
| `library.albums` | `offset`, `limit`, `query` (optional search) | `{total, offset, items:[{key, title, artist, year, songs, durationMs, hasCover}]}` |
| `library.songs` | `offset`, `limit`, `query`, `sort` (`Title`, `Time`, `Album`, `Genre`, `Year`, `Format`; else by artist), `descending` | `{total, offset, items:[{id, title, artist, album, genre, year, durationMs, trackNo, format}]}` |
| `sidebar.get` | — | `[{tag, title, on}]`: the Library pages in the chosen order (`SidebarLayout`, shared with Windows) |
| `player.state` | — | `{playing, position, duration, track:{id,title,artist,album,albumKey,year}\|null, shuffle, repeat:"off"\|"all"\|"one", volume}` |
| `player.playSongs` | `row`, and the same `query`, `sort`, `descending` as `library.songs` | plays the list the person is looking at, from that row |
| `player.playAlbum` | `albumKey`, `index`, `shuffle` | plays the album |
| `player.playPause`, `player.next`, `player.previous`, `player.toggleShuffle`, `player.cycleRepeat` | — | — |
| `player.seek` | `seconds` | — |
| `player.volume` | `value` (0 to 1; remembered) | — |
| `library.album` | `albumKey` | `{key, title, artist, meta, songs:[{id,title,trackNo,discNo,durationMs}], tint:{dark,darkLine,light,lightLine}\|null}` (colours as `[r,g,b]`; null when the cover is grey or missing) |
| `library.groups` | `kind` ("artist" or "genre"), `query`, `descending?` | `[{name, albums, songs}]` for the Artists and Genres pages |
| `tags.get` | `ids` | `{count, fields:{title,artist,albumArtist,album,year,genre,trackNo,trackTotal,discNo,discTotal,composer,comment: {value, multiple}}, hasCover, paths}`: `multiple` = the songs differ |
| `tags.apply` | `ids`, `changes` (only fields to write; "" or 0 clears; `removeCover`), `coverPath?` | `{saved, canUndo}`; messages come as `notice` events |
| `tags.undo` | — | `{canUndo}` |
| `playlist.list` | — | `[{id, name, count}]` |
| `playlist.create` | `name`, `ids?` | the new playlist |
| `playlist.rename`, `playlist.delete` | `id` (+ `name`) | — |
| `playlist.add` | `id`, `ids`, `allowDuplicates?` | `{added, duplicates, notice, askTitle, askMessage}`: without `allowDuplicates`, songs already in it are skipped and the app asks (wording from `PlaylistRules`) |
| `playlist.songs` | `id` | songs in order |
| `playlist.removeAt` | `id`, `row` | — |
| `player.playPlaylist` | `id`, `row?`, `shuffle?` | — |
| `favorites.set` | `ids` (song ids), `favorite` | — ; hearts live only in the database. Songs now carry `favorite` |
| `favorites.songs` | `query?` | hearted songs |
| `history.songs` | `kind` ("played" or "most"), `query?` | `[{song, plays}]` |
| `library.recent` | `query?` | `[{title, albums}]`: Today / Yesterday / This Week / This Month / months |
| `player.playIds` | `ids`, `row?` | plays these songs in this order |
| `library.waveform` | `id` | `{levels}`: 120 bar heights 0–1 (shared rules; flat when unknown) |
| `ui.get` / `ui.set` | `ui.set`: `tileSize?`, `albumsView?` ("grid"/"list"/"gallery"), `sortPage?` + `descending?` | remembered page choices (shared `AppSettings`, same names as Windows) |
| `devices.create` / `devices.delete` / `devices.plan` | `name`, `folder`, `all?` / `id` | make or remove a preset; what a sync would do (counts, bytes), read only |
| `devices.list` / `devices.volumes` | – | sync presets with connection state (event `devices.changed`); disks that could be synced to. Read only |
| `sidebar.set` | `rows:[{tag,on}]` or `reset` | Customize sidebar (shared `SidebarLayout`, saved as `sidebar_library`) |
| `queue.get` / `queue.play` / `queue.remove` / `queue.clear` / `queue.move` | `id`, `from`, `to` | Up Next list (event `queue.changed`) |
| `player.setSource` | `tag`, `detail?` | the page the app is on, so "Playing from …" names it (`player.state` track now carries `year`, `format`, `favorite`, `from`) |
| `settings.get` / `settings.set` | `resizeCover`, `coverMaxPx`, `coverQuality`, `folderCover`, `syncPreview`, `acoustIdKey` | the Settings page (same stored names as Windows); `get` also returns roots, kept-out count, library-disk state, ffmpeg state and the About text |
| `library.removeRoot` / `library.rescan` / `library.restoreRemoved` / `home.set` / `ffmpeg.get` | `id` / `force` / – / `enabled` / – | Settings actions |
| `favorites.setArtist` / `favorites.albums` / `favorites.artists` / `artist.songs` | `name` / `query` | artist heart, hearted albums and artists for the Favorites page, an artist's song ids |
| `player.playNext` / `player.addToQueue` / `songs.reveal` / `songs.moveFeatured` | `ids` | song menu actions |
| `menu.deleteInfo` / `songs.delete` / `notice.undo` | `ids`, `fromAlbum`, `moveFiles` | delete sheet wording (shared `DeleteRules`), delete, Undo of the last notice |
| `favorites.setAlbum` | `albumKey`, `favorite` | — ; `library.album` now carries `favorite` |
| `import.scan` | `paths` (files and folders) | — ; progress and the songs come as events. Replaces any earlier scan |
| `import.plan` | options (below) | what Import would do: `{songs, bytes, root, converted, duplicates, alreadyInLibrary, example, needsFfmpeg, ffmpegFound, ffmpegProblem, hashing:{done,total,finished}}` |
| `import.run` | options (below) | — ; progress and the result come as events |
| `import.cancel` | — | stops a scan or the running import |
| `library.cover` | `albumKey`, `size` (px) | path of a JPEG, or `null` |
| `library.roots` | — | `[{id, path}]` |
| `library.addRoot` | `path` | `{id, path}` (scans in the background) |

Import options: `{mode: "copy"|"convert", quality: "original"|"max24x96"|"max16x44", libraryRoot, recycleOriginals, writeFolderCover, excluded: [song ref], skipConvert: [quality group], edits: [{key (album key), artist, album, year, genre}]}`. Songs are named by `ref`, their number in the `import.scanned` list. Edits go into the copies, never the originals. `recycleOriginals` moves the originals to the Trash afterwards.

## Events

| Event | Data |
|---|---|
| `library.changed` | `{songs, status, scanning}`: the song list changed, ask again |
| `library.status` | the same, for the status line while scanning |
| `player.state` | the same as the `player.state` answer; sent whenever something changes, and about four times a second while playing (the position) |
| `import.scan` | `{stage: "looking"\|"reading", done, total}` |
| `import.scanned` | `{songs, bytes, unreadable, formats, groups:[{name,count}], albums:[{key,title,artist,year,genre,songs:[{ref,title,trackNo,format}]}], error?}` |
| `notice` | `{kind: "info"\|"error"\|"busy"\|"idle", message, title, canUndo}`: messages from shared operations (saving tags, undo) |
| `playlists.changed` | `{}` |
| `favorites.changed` | `{}` |
| `import.hashing` | `{done, total}`: duplicate check, in the background |
| `import.started`, `import.progress`, `import.status`, `import.finished` | `{total}`, `{done,total,current,remaining,bytesPerSecond}`, `{text}`, `{title,message,failures}` |
| `player.error` | `{message}` playback problem to show |

## Checking it

- `dotnet test tests/TorTunes.MacHost.Tests` (the line protocol).
- `mac/check-host.sh` (starts the real helper on a throwaway library and asks for albums).

### Playlist extras (2026-12-07)
- `playlist.move {id, from, to}`: moves one row. `playlist.export {id, path}` → `{songs}` (M3U8, paths relative to the file). `playlist.import {path}` → `{id, name, songs, missing, total}` (matches by path, then by "folder/file" tail).

### Cover search (2026-12-07)
- `cover.search {artist, album}` → `{covers:[{releaseId, releaseGroupId?, title, info, order, thumb(base64)}], message}`; `cover.apply {ids, releaseId, groupId?, folderCover?}` writes only the artwork. Network only when called (MusicBrainz / Cover Art Archive, generic user agent).

### Look Up Online (2026-12-07)
- `lookup.search {ids, artist, album}` → `{results:[{id,title,artist,info,source,tracks}], hasKey}`; `lookup.identify {ids}` (AcoustID, needs the key from Settings); `lookup.release {ids, releaseId}` → release fields + `rows` (each file paired with a track by `TrackAligner`); `lookup.apply {releaseId, groupId, artistId, rows, fields, cover, folderCover}` writes through `TagOperations.ApplyEachAsync` (one undoable batch). Fields present in `fields` are written, absent ones left alone. With `collect: true` nothing is written: the edits are kept in the helper and the reply is `{token, count, folderCover}`; `lookup.discard {tokens}` drops them; with `import: true` on `tags.get` and the `lookup.*` methods, `ids` are positions in the Import scan (each song's `ref`) instead of library song ids; `import.useLookup {token}` hands a collected lookup to the import plan and replies `{count, songs:[{ref,title,trackNo}], albums:[{key,artist,album,year,genre}]}` (found tags name the copies; fields typed in the Tags step win; the originals are never written); `tags.applyEach` takes `lookups: [token]` and folds them into its one batch (typed album fields win over the found tags).

### Devices and sync (2026-12-07)
- `device.get {id}` (preset settings; `message` is only the reason Sync is greyed out, empty when it can be used; `rules` and `ruleChoices` for the rule editor), `device.update {id, …}` (name, folder, subfolder, `rules` [the conversion rules, see below], coverMode, coverMaxPx, pattern, exportPlaylists, writePlayerFiles; maxBitDepth, maxSampleRate and passThrough still work for presets that have no rules yet), `device.tree {id, filter?, rebuild?}`, `device.tree.toggle|expand {id, index, filter?}` (rows are the visible ones; the selection is saved on every toggle), `device.contents {id, fresh?}` (storage numbers, rows with status/badge/size, `next` and `nextDetail` = the "Next sync" line and its hover text; with no card the rows and the line come from the last sync's manifest), `device.sync {id}`, `sync.answer {yes, skipAgain?}`, `sync.stop`, `sync.dismiss`, `sync.state`, `device.logs {id}`, `device.log {path}`.
- Events: `sync.preview` (waits for `sync.answer`), `sync.progress` (about twice a second while a sync runs, and once at the end), `device.refresh` (library or playlists changed).
- Sync writes to the device only after `device.sync`. `mac/check-sync.sh` runs it on throwaway folders and checks the engine leaves files it did not write alone.

**Conversion rules (`device.get` → `rules`, `device.update` ← `rules`).** A list, read top to bottom, the first rule that fits a song is used. Fields (camelCase; words, not numbers): `formats` (names from `Flac Alac Wav Aiff` or `Mp3 Aac Vorbis Opus`, all of one kind), `when` (`UpTo` `Above` `Any`), `maxBitDepth` `maxSampleRate` `maxBitrate` (the limit; bit rate for lossy songs), `action` (`Copy` `Convert`), `format` (`Flac` `Alac` `Mp3` `Aac`), `outBitDepth` `outSampleRate` `outBitrate` (output limits), `coverMaxPx` (-1 like the preset, 0 keep, above 0 resize). `ruleChoices` lists what each menu offers, with the words to show. Sending an empty list means "copy everything as it is". Engine and wording: `ConversionRule` in `TorTunes.Sync.Models`.

### Open library (2026-12-19)
- The helper opens `--library <file>` if the app passes one, else the library open last time (an older library gets its library file first). With neither (or the file can't be found) it still runs, with no library, so the app can ask.
- `library.current` → `{state: "open"|"choose"|"notfound", name, file, message, missing:{id,name,file}|null}`. `library.known` → `[{id, name, file, present, current}]` (only remembered files are checked). `library.new {folder}`, `library.open {file}`, `library.retry` → `{ok, error, name}`.
- After an `ok` answer the helper ends itself (about 300 ms later) and the app starts it again, which opens the library just chosen (`host.stopped` while the app expects it is not an error). The app also shows the start screen while `state` is not `open`, and while "notfound" looks only at the one missing file every few seconds.
- `home.set` is a leftover: it only syncs. `settings.get` still returns `home`, always on.
