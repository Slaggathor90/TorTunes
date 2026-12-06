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
| `library.cover` | `albumKey`, `size` (px) | path of a JPEG, or `null` |
| `library.roots` | — | `[{id, path}]` |
| `library.addRoot` | `path` | `{id, path}` (scans in the background) |

## Events

| Event | Data |
|---|---|
| `library.changed` | `{songs, status, scanning}`: the song list changed, ask again |
| `library.status` | the same, for the status line while scanning |

## Checking it

- `dotnet test tests/TorTunes.MacHost.Tests` (the line protocol).
- `mac/check-host.sh` (starts the real helper on a throwaway library and asks for albums).
