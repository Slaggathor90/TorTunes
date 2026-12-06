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
| `library.cover` | `albumKey`, `size` (px) | path of a JPEG, or `null` |
| `library.roots` | — | `[{id, path}]` |
| `library.addRoot` | `path` | `{id, path}` (scans in the background) |

## Events

| Event | Data |
|---|---|
| `library.changed` | `{songs, status, scanning}`: the song list changed, ask again |
| `library.status` | the same, for the status line while scanning |
| `player.state` | the same as the `player.state` answer; sent whenever something changes, and about four times a second while playing (the position) |
| `player.error` | `{message}` playback problem to show |

## Checking it

- `dotnet test tests/TorTunes.MacHost.Tests` (the line protocol).
- `mac/check-host.sh` (starts the real helper on a throwaway library and asks for albums).
