import AppKit
import Observation

struct Album: Decodable, Identifiable, Sendable, Hashable {
    let key: String
    let title: String
    let artist: String
    let year: Int
    let songs: Int
    let durationMs: Int
    let hasCover: Bool
    var id: String { key }
}

/// For answers we don't read.
struct Ignored: Decodable, Sendable {}

struct GroupRow: Decodable, Identifiable, Hashable, Sendable {
    let name: String
    let albums: Int
    let songs: Int
    let favorite: Bool?
    let ids: [Int]?
    var id: String { name }
}

struct Song: Decodable, Identifiable, Sendable, Hashable {
    let id: Int
    let title: String
    let artist: String
    let album: String
    let genre: String
    let year: Int
    let durationMs: Int
    let trackNo: Int
    let format: String
    let favorite: Bool
    let featured: Bool
}

struct AlbumSong: Decodable, Identifiable, Sendable, Hashable {
    let id: Int
    let title: String
    let trackNo: Int
    let discNo: Int
    let durationMs: Int
    let favorite: Bool
    let featured: Bool
}

struct Tint: Decodable, Sendable {
    let dark: [Int]
    let darkLine: [Int]
    let light: [Int]
    let lightLine: [Int]
}

struct AlbumDetail: Decodable, Sendable {
    let key: String
    let title: String
    let artist: String
    let meta: String
    let songs: [AlbumSong]
    let tint: Tint?
    let favorite: Bool
}

struct PlayingTrack: Decodable, Sendable, Hashable {
    let id: Int
    let title: String
    let artist: String
    let album: String
    let albumKey: String
    let year: Int
    let format: String
    let favorite: Bool
    let from: String
    let fromPage: String
    let fromParam: String
}

struct PlayerState: Decodable, Sendable {
    let playing: Bool
    let position: Double
    let duration: Double
    let track: PlayingTrack?
    let shuffle: Bool
    let repeat_: String
    let volume: Double

    enum CodingKeys: String, CodingKey { case playing, position, duration, track, shuffle, repeat_ = "repeat", volume }

    static let idle = PlayerState(playing: false, position: 0, duration: 1, track: nil, shuffle: false, repeat_: "off", volume: 1)
}

struct SidebarItem: Decodable, Identifiable, Sendable, Hashable {
    let tag: String
    let title: String
    var on: Bool
    var id: String { tag }
}

private struct SongPage: Decodable, Sendable {
    let total: Int
    let offset: Int
    let items: [Song]
}

private struct AlbumPage: Decodable, Sendable {
    let total: Int
    let offset: Int
    let items: [Album]
}

private struct Status: Decodable, Sendable {
    let songs: Int
    let status: String
    let scanning: Bool
}

/// What the screens show, kept up to date from the helper.
@MainActor @Observable
final class LibraryModel {
    private(set) var albums: [Album] = []
    private(set) var statusText = ""
    private(set) var scanning = false
    private(set) var sidebar: [SidebarItem] = []
    var playlists: [PlaylistRow] = []
    /// The album whose card is open under its row (Albums, Artists, Genres, Recently Added).
    var openAlbumKey: String?
    @ObservationIgnored var gridColumns = 1 // set by the album grid, read by its arrow keys
    var favoritesView = "songs"
    var favoriteAlbums: [Album] = []
    var favoriteArtists: [GroupRow] = []
    var deleteRequest: DeleteRequest?
    var coverSearch: CoverSearchRequest?
    var lookup: LookupRequest?
    var syncProgress: SyncProgress?
    var syncPreview: SyncPreview?
    var deviceVersion = 0
    /// Remembered per computer like on Windows: cover size, how Albums is shown (grid, list, gallery), A–Z or Z–A per page.
    var tileSize = 180.0
    var albumsView = "grid"
    var sortDescending: [String: Bool] = [:]
    /// Counts up whenever hearts change, so open album cards fetch their songs again.
    var favoritesVersion = 0
    var coverVersion = 0 // bumped when the library changes, so covers on screen are asked for again
    var snapshotFolder = ""
    var pageSongs: [Song] = []
    var pagePlays: [Int] = []
    var recentSections: [RecentSection] = []
    var playlistSongs: [Song] = []
    var duplicateQuestion: DuplicateQuestion?
    var newPlaylist: NewPlaylistRequest?
    var page = "albums" { // the sidebar tag of the page that is open
        didSet { if page != oldValue { selectedGroup = nil; sourceChanged(); Task { await reload() }; if let p = currentPlaylist { Task { await loadPlaylistSongs(p.id) } } } }
    }
    /// Artists and Genres pages: the names on the left and the one chosen (its albums fill the right).
    var groups: [GroupRow] = []
    var selectedGroup: String? { didSet { if selectedGroup != oldValue { sourceChanged(); Task { await reload() } } } }
    var showNowPlaying = false
    var showSidebar = true
    var upNext: [QueueItem] = []
    var devices: [DeviceRow] = []
    var groupKind: String? { page == "artists" ? "artist" : page == "genres" ? "genre" : nil }
    var searchText = "" { didSet { searchChanged() } }
    private(set) var songTotal = 0
    private(set) var songs: [Int: Song] = [:] // by row number; filled a page at a time as rows scroll into view
    private(set) var songSort = ""
    private(set) var songDescending = false
    private(set) var player = PlayerState.idle
    private(set) var nowPlayingCover: NSImage?
    /// The playing album's cover colours: the whole window takes them, like Windows.
    private(set) var playingTint: Tint?
    /// The playing song's waveform for the seek bar (flat until it arrives).
    private(set) var waveform: [Float] = Array(repeating: 0.3, count: 120)
    private var waveformTrack: Int?
    private var coverKeyShown: String?
    var problem: String? // the screens clear it when the person closes the message
    private(set) var engineStarts = 0
    /// Non-nil while TorTunes has no library to show: the New / Open / Locate screen (LibraryChooserView).
    var libraryChoice: LibraryState?
    /// The library that is open (its name and file), for Settings.
    private(set) var currentLibrary: LibraryState?
    private var eventsStarted = false
    private var restartingEngine = false

    let host = HostConnection()
    let importer: ImportModel
    let tagEditor: TagEditorModel
    let albumTags: AlbumTagsModel
    /// The songs each sync preset includes, by preset id (for the song menu's "In N sync presets").
    var presetSongs: [String: Set<Int>] = [:]
    var notice: Notice?
    private let covers = NSCache<NSString, NSImage>()
    private var songGeneration = 0 // a new search or sort makes answers to older questions obsolete
    private var songPagesAsked: Set<Int> = []
    private var searchTask: Task<Void, Never>?
    private var reloading = false
    private var reloadAgain = false

    /// Starts the engine once, however often a window appears (a second helper on the same database would be trouble).
    init() { importer = ImportModel(host: host); tagEditor = TagEditorModel(host: host); albumTags = AlbumTagsModel(host: host) }

    func start() async {
        guard engineStarts == 0 else { return }
        engineStarts = 1
        do {
            try await host.start()
            if !eventsStarted { eventsStarted = true; Task { for await event in host.events { handle(event) } } }
            if let state = try? await host.call("library.current", as: LibraryState.self) {
                if state.state != "open" { libraryChoice = state; return } // the start screen asks; choosing restarts the engine
                currentLibrary = state
            }
            libraryChoice = nil
            await loadUISettings()
            await loadPlaylists()
            await loadDevices()
            sidebar = (try? await host.call("sidebar.get", as: [SidebarItem].self))?.filter(\.on) ?? []
            if let first = sidebar.first(where: { $0.tag == page }) ?? sidebar.first { page = first.tag }
            await reload()
        } catch { problem = error.localizedDescription }
    }

    /// Opening or making a library switches to it: the helper remembers the choice and ends itself, and `handle` starts it again.
    /// Returns an error text, or nil when the switch began.
    func switchLibrary(_ method: String, _ params: [String: any Sendable]) async -> String? {
        do {
            let answer = try await host.call(method, params, as: LibraryAnswer.self)
            if !answer.ok { return answer.error }
            restartingEngine = true
            return nil
        } catch { return error.localizedDescription }
    }

    /// File → Open Library… (also the start screen's Open and Locate).
    func openLibraryPanel(report: @escaping (String) -> Void = { _ in }) async {
        guard let file = LibraryPanels.libraryFile() else { return }
        await openLibraryFile(file, report: report)
    }

    /// A library file chosen in a panel, or double-clicked in Finder.
    func openLibraryFile(_ file: String, report: @escaping (String) -> Void = { _ in }) async {
        if let error = await switchLibrary("library.open", ["file": file]) { report(error); if libraryChoice == nil { problem = error } }
    }

    /// File → New Library…: asks for the music folder.
    func newLibraryPanel(report: @escaping (String) -> Void = { _ in }) async {
        guard let folder = LibraryPanels.musicFolder() else { return }
        if let error = await switchLibrary("library.new", ["folder": folder]) { report(error); if libraryChoice == nil { problem = error } }
    }

    private func handle(_ event: HostEvent) {
        if event.name.hasPrefix("import.") { importer.handle(event); return }
        if handleSyncEvent(event) { return }
        if event.name == "notice" {
            let kind = event.data["kind"] as? String ?? "info"
            notice = kind == "idle" ? (notice?.kind == "busy" ? nil : notice) : Notice(kind: kind, message: event.data["message"] as? String ?? "", canUndo: event.data["canUndo"] as? Bool ?? false)
            // A finished message goes away by itself (errors stay until closed).
            if kind == "info", let shown = notice?.message {
                Task { try? await Task.sleep(for: .seconds(10)); if notice?.message == shown, notice?.kind == "info" { notice = nil } }
            }
            return
        }
        switch event.name {
        case "library.changed", "library.status":
            statusText = event.data["status"] as? String ?? statusText
            scanning = event.data["scanning"] as? Bool ?? scanning
            if event.name == "library.changed" { covers.removeAllObjects(); coverVersion += 1; Task { await reload() } }
        case "playlists.changed": Task { await loadPlaylists() }
        case "devices.changed": Task { await loadDevices() }; deviceVersion += 1
        case "queue.changed": Task { await loadQueue() }
        case "favorites.changed": favoritesVersion += 1; Task { await reload() }
        case "player.state":
            if let data = try? JSONSerialization.data(withJSONObject: event.data), let state = try? JSONDecoder().decode(PlayerState.self, from: data) { applyPlayer(state) }
        case "player.error":
            if let message = event.data["message"] as? String { problem = message }
        case "host.stopped":
            if restartingEngine { restartingEngine = false; engineStarts = 0; Task { await start() }; break } // a library was chosen: start again, which opens it
            problem = HostError.stopped.localizedDescription
        default: break
        }
    }

    /// Fetches the albums a page at a time. Changes that arrive meanwhile cause one more round, not many.
    func reload() async {
        if reloading { reloadAgain = true; return }
        reloading = true
        defer { reloading = false }
        repeat {
            reloadAgain = false
            do {
                var all: [Album] = []
                var total = Int.max
                while all.count < total {
                    var params: [String: any Sendable] = ["offset": all.count, "limit": 500, "query": searchText]
                    if page == "albums" { params["descending"] = sortDescending["albums"] ?? false }
                    if let kind = groupKind, let name = selectedGroup { params["kind"] = kind; params["name"] = name }
                    let page = try await host.call("library.albums", params, as: AlbumPage.self)
                    total = page.total
                    all += page.items
                    if page.items.isEmpty { break }
                }
                albums = all
                if let kind = groupKind {
                    groups = try await host.call("library.groups", ["kind": kind, "query": searchText, "descending": sortDescending[page] ?? false], as: [GroupRow].self)
                    if let name = selectedGroup, !groups.contains(where: { $0.name == name }) { selectedGroup = nil }
                } else { groups = [] }
            } catch { problem = error.localizedDescription }
            await reloadSongs()
            await loadBrowsePage()
        } while reloadAgain
    }

    // MARK: playback

    let mediaKeys = MediaKeys()
    private var lastMediaUpdate = Date.distantPast

    private func applyPlayer(_ state: PlayerState) {
        let trackChanged = state.track?.id != player.track?.id || state.playing != player.playing
        player = state
        mediaKeys.wire(self)
        // The system card needs the position only now and then (it counts on its own); a change of song or play/pause updates it at once.
        if trackChanged || Date().timeIntervalSince(lastMediaUpdate) > 5 { lastMediaUpdate = Date(); mediaKeys.update(state, cover: nowPlayingCover) }
        if state.track?.id != waveformTrack { loadWaveform(for: state.track?.id) }
        let key = state.track?.albumKey
        guard key != coverKeyShown else { return }
        coverKeyShown = key
        guard let key else { nowPlayingCover = nil; playingTint = nil; return }
        Task {
            let tint = await albumDetail(key)?.tint
            if coverKeyShown == key { playingTint = tint }
            let image = await cover(forAlbumKey: key, size: 96)
            if coverKeyShown == key { nowPlayingCover = image }
        }
    }

    private func loadWaveform(for id: Int?) {
        waveformTrack = id
        waveform = Array(repeating: 0.3, count: 120)
        guard let id else { return }
        Task {
            struct Wave: Decodable, Sendable { let levels: [Float] }
            guard let wave = try? await host.call("library.waveform", ["id": id], as: Wave.self), waveformTrack == id, !wave.levels.isEmpty else { return }
            waveform = wave.levels
        }
    }

    /// Plays the Songs list the person sees, from this row (double-click).
    func playSongs(from row: Int) { Task { await tell("player.playSongs", ["row": row, "query": searchText, "sort": songSort, "descending": songDescending]) } }
    func playAlbum(_ album: Album, shuffle: Bool = false) { playAlbum(key: album.key, index: 0, shuffle: shuffle) }
    func playAlbum(key: String, index: Int, shuffle: Bool = false) { Task { await tell("player.playAlbum", ["albumKey": key, "index": index, "shuffle": shuffle]) } }

    func albumDetail(_ key: String) async -> AlbumDetail? {
        try? await host.call("library.album", ["albumKey": key], as: AlbumDetail.self)
    }
    func playPause() { Task { await tell("player.playPause") } }
    func next() { Task { await tell("player.next") } }
    func previous() { Task { await tell("player.previous") } }
    func toggleShuffle() { Task { await tell("player.toggleShuffle") } }
    func cycleRepeat() { Task { await tell("player.cycleRepeat") } }
    func seek(to seconds: Double) { Task { await tell("player.seek", ["seconds": seconds]) } }
    func setVolume(_ value: Double) { Task { await tell("player.volume", ["value": value]) } }

    func tell(_ method: String, _ params: [String: any Sendable] = [:]) async {
        do { _ = try await host.call(method, params, as: Ignored.self) }
        catch { problem = error.localizedDescription }
    }

    // MARK: songs

    /// Starts the Songs list over (new search, new sort, or the library changed) and fetches the first page.
    func reloadSongs() async {
        songGeneration += 1
        songs = [:]
        songPagesAsked = []
        await askSongPage(0)
    }

    /// A row came into view: make sure its page of songs is loaded.
    func songRowAppeared(_ row: Int) {
        let page = row / Self.songPageSize
        Task { await askSongPage(page) }
        if row % Self.songPageSize > Self.songPageSize / 2 { Task { await askSongPage(page + 1) } } // a little ahead
    }

    private static let songPageSize = 200

    private func askSongPage(_ page: Int) async {
        guard page >= 0, !songPagesAsked.contains(page), page == 0 || page * Self.songPageSize < songTotal else { return }
        songPagesAsked.insert(page)
        let generation = songGeneration
        do {
            let result = try await host.call("library.songs", [
                "offset": page * Self.songPageSize, "limit": Self.songPageSize,
                "query": searchText, "sort": songSort, "descending": songDescending,
            ], as: SongPage.self)
            guard generation == songGeneration else { return }
            songTotal = result.total
            for (i, song) in result.items.enumerated() { songs[result.offset + i] = song }
        } catch { if generation == songGeneration { problem = error.localizedDescription } }
    }

    /// Clicking a column header: sort by it, or flip the direction when it is already the sort.
    func sortSongs(by column: String) {
        if songSort == column { songDescending.toggle() } else { songSort = column; songDescending = false }
        Task { await reloadSongs() }
    }

    func sortSongsAndWait(by column: String) async {
        songSort = column
        songDescending = false
        await reloadSongs()
    }

    private func searchChanged() {
        searchTask?.cancel()
        searchTask = Task {
            try? await Task.sleep(for: .milliseconds(250)) // wait for the typing to pause
            guard !Task.isCancelled else { return }
            await reload()
        }
    }

    func reloadSidebar() async {
        sidebar = (try? await host.call("sidebar.get", as: [SidebarItem].self))?.filter(\.on) ?? []
        if !sidebar.contains(where: { $0.tag == page }), page != "settings", currentPlaylist == nil, currentDevice == nil, let first = sidebar.first { page = first.tag }
    }

    /// Asks for a music folder and adds it to the library.
    func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.prompt = "Add"
        panel.message = "Choose a folder with your music"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { await addFolder(url) }
    }

    func addFolder(_ url: URL) async {
        do { _ = try await host.call("library.addRoot", ["path": url.path], as: Ignored.self) }
        catch { problem = error.localizedDescription }
    }

    /// For `--check` (mac/check-app.sh): waits for the scan, then reports what the screens would show, and quits.
    func check() async {
        for _ in 0..<60 where albums.isEmpty || scanning { try? await Task.sleep(for: .milliseconds(250)) }
        await start() // a second window opening must not start a second engine
        await reload()
        let withCover = await { () -> Int in
            var n = 0
            for album in albums where await cover(for: album, size: 100) != nil { n += 1 }
            return n
        }()
        print("albums: \(albums.count), with cover: \(withCover), engines started: \(engineStarts), problem: \(problem ?? "none")")
        print("songs: \(songTotal), sidebar pages: \(sidebar.count)")
        await sortSongsAndWait(by: "Title")
        print("first song by title: \(songs[0]?.title ?? "none")")
        if let first = albums.first, let detail = await albumDetail(first.key) {
            print("album card: \(detail.title), \(detail.songs.count) songs, tint: \(detail.tint != nil), meta: \(detail.meta)")
        }
        // Import: scan the library's own folder through the sheet's model; every song should come back "already in the library".
        let im = importer
        await im.loadFolders()
        if let root = im.folders.first?.path {
            im.begin()
            im.add([URL(fileURLWithPath: root)])
            for _ in 0..<80 where im.scanning || im.scanned == nil { try? await Task.sleep(for: .milliseconds(250)) }
            im.next(); im.next()
            for _ in 0..<80 where im.plan == nil || im.plan?.hashing.finished == false { try? await Task.sleep(for: .milliseconds(250)) }
            print("import: scanned \(im.scanned?.songs ?? -1) songs in \(im.scanned?.albums.count ?? -1) albums, plan: \(im.plan?.songs ?? -1) to import, \(im.plan?.alreadyInLibrary ?? -1) already in library")
            im.showing = false
        }
        // Tag editor: save a genre into the first song (a throwaway file), see it in the list, undo it.
        if let id = songs[0]?.id {
            await tagEditor.open(ids: [id])
            tagEditor.text["genre"] = "CheckGenre"
            await tagEditor.save()
            try? await Task.sleep(for: .milliseconds(1500))
            await reloadSongs()
            let saved = songs[0]?.genre ?? "?"
            await tagEditor.undo()
            try? await Task.sleep(for: .milliseconds(1500))
            await reloadSongs()
            print("tag editor: genre after save '\(saved)', after undo '\(songs[0]?.genre ?? "?")', notice: \(notice?.message ?? "none")")
        }
        // Playlists: create from two songs, add one already in it (asks), play, delete.
        if let a = songs[0]?.id, let b = songs[1]?.id {
            await createPlaylist(named: "Check Mix", with: [a, b])
            let made = currentPlaylist
            if let made { await addToPlaylist(made.id, ids: [a]) }
            try? await Task.sleep(for: .milliseconds(500))
            let asked = duplicateQuestion?.title ?? "no question"
            duplicateQuestion = nil
            if let made { playPlaylist(made.id, row: 1); try? await Task.sleep(for: .milliseconds(800)) }
            print("playlist: page \(page), \(playlistSongs.count) songs, asked '\(asked)', playing \(player.playing)")
            if let made { await deletePlaylist(made.id) }
            print("playlists after delete: \(playlists.count), page \(page)")
        }
        // Hearts and the pages built on them.
        if let id = songs[0]?.id {
            setFavorite([id], true)
            try? await Task.sleep(for: .milliseconds(800))
            let hearted = songs[0]?.favorite ?? false
            page = "favorites"
            try? await Task.sleep(for: .milliseconds(800))
            let favoriteCount = pageSongs.count
            page = "recent"
            try? await Task.sleep(for: .milliseconds(800))
            let sections = recentSections.map(\.title).joined(separator: ",")
            setFavorite([id], false)
            try? await Task.sleep(for: .milliseconds(500))
            page = "played"
            try? await Task.sleep(for: .milliseconds(800))
            print("hearts: song 0 hearted \(hearted), favorites page \(favoriteCount), recent sections '\(sections)', played page \(pageSongs.count) songs")
            page = "albums"
        }
        // Album and artist hearts, the Favorites views, and the delete wording.
        if let first = albums.first {
            setAlbumFavorite(first.key, true); setArtistFavorite(first.artist, true)
            try? await Task.sleep(for: .milliseconds(800))
            page = "favorites"; try? await Task.sleep(for: .milliseconds(800))
            print("favorites views: \(favoriteAlbums.count) album(s), \(favoriteArtists.count) artist(s), view \(favoritesView)")
            setAlbumFavorite(first.key, false); setArtistFavorite(first.artist, false)
            try? await Task.sleep(for: .milliseconds(500))
            if let id = songs[0]?.id {
                askDelete([id], fromAlbum: false)
                try? await Task.sleep(for: .milliseconds(500))
                print("delete sheet: \(deleteRequest?.info.title ?? "none") / \(deleteRequest?.info.tickBox ?? "")")
                deleteRequest = nil
            }
            page = "albums"
        }
        page = "artists"
        try? await Task.sleep(for: .milliseconds(800))
        let artistCount = groups.count
        selectedGroup = "Aurora"
        try? await Task.sleep(for: .milliseconds(800))
        print("artists: \(artistCount), Aurora has \(albums.count) album(s)")
        page = "genres"
        try? await Task.sleep(for: .milliseconds(800))
        print("genres: \(groups.map(\.name).joined(separator: ","))")
        page = "albums"
        try? await Task.sleep(for: .milliseconds(800))
        print("albums again: \(albums.count)")
        setVolume(0) // no beep while checking
        try? await Task.sleep(for: .milliseconds(300))
        playSongs(from: 5) // the only "Song 2" when sorted by title
        try? await Task.sleep(for: .milliseconds(500))
        try? await Task.sleep(for: .milliseconds(300))
        print("waveform: \(waveform.count) bars, min \(waveform.min() ?? -1), max \(waveform.max() ?? -1)")
        print("playing: \(player.playing), \(player.track?.title ?? "nothing"), volume \(player.volume)")
        searchText = "karn" // the typed-search path, debounce included
        try? await Task.sleep(for: .milliseconds(1500))
        print("search karn: albums \(albums.count), songs \(songTotal)")
        exit(albums.isEmpty || problem != nil ? 1 : 0)
    }

    /// Pictures were rewritten: forget the small copies and let every cover on screen ask again.
    func coversChanged() { covers.removeAllObjects(); coverVersion += 1 }

    /// Runs a file-writing call after its window has closed: a "Saving…" notice, then the pictures refresh, or an error notice.
    func inBackground(_ method: String, _ params: [String: any Sendable]) {
        notice = Notice(kind: "busy", message: "Saving…", canUndo: false)
        Task {
            do { _ = try await host.call(method, params, as: SavedResult.self); coversChanged() }
            catch { notice = Notice(kind: "error", message: error.localizedDescription, canUndo: false) }
            if notice?.kind == "busy" { notice = nil }
        }
    }

    func cover(for album: Album, size: Int = 300) async -> NSImage? { await cover(forAlbumKey: album.key, size: size) }

    /// The album's cover as a small picture, or nil if it has none.
    func cover(forAlbumKey albumKey: String, size: Int) async -> NSImage? {
        let key = "\(albumKey)|\(size)" as NSString
        if let cached = covers.object(forKey: key) { return cached }
        guard let path = try? await host.call("library.cover", ["albumKey": albumKey, "size": size], as: String?.self),
              let image = NSImage(contentsOfFile: path) else { return nil }
        covers.setObject(image, forKey: key)
        return image
    }
}

extension LibraryModel {
    /// Tells the helper which page we are on, so "Playing from …" can name it when a list is started.
    func sourceChanged() {
        let tag = page, detail = selectedGroup ?? ""
        Task { _ = try? await host.call("player.setSource", ["tag": tag, "detail": detail], as: Ignored.self) }
    }
}
