import AppKit
import Observation

struct ImportSong: Decodable, Identifiable, Sendable, Hashable {
    let ref: Int
    let title: String
    let trackNo: Int
    let format: String
    var id: Int { ref }
}

struct ImportAlbum: Decodable, Identifiable, Sendable, Hashable {
    let key: String
    let title: String
    let artist: String
    let year: Int
    let genre: String
    let songs: [ImportSong]
    var id: String { key }
}

/// What Look Up Online changed for the Tags step to show: new titles and numbers, and each album's found fields.
struct LookupUse: Decodable, Sendable {
    struct Song: Decodable, Sendable { let ref: Int; let title: String; let trackNo: Int }
    struct Album: Decodable, Sendable { let key: String; let artist: String; let album: String; let year: Int?; let genre: String }
    let count: Int
    let songs: [Song]
    let albums: [Album]
}

struct QualityGroup: Decodable, Sendable, Hashable { let name: String; let count: Int }

struct Scanned: Decodable, Sendable {
    let songs: Int
    let bytes: Int
    let unreadable: Int
    let formats: String
    let groups: [QualityGroup]
    let albums: [ImportAlbum]
    let error: String?
}

struct HashingState: Decodable, Sendable { let done: Int; let total: Int; let finished: Bool }

struct ImportPlanSummary: Decodable, Sendable {
    let songs: Int
    let bytes: Int
    let root: String
    let converted: Int
    let duplicates: Int
    let alreadyInLibrary: Int
    let example: String?
    let needsFfmpeg: Bool
    let ffmpegProblem: String?
    let hashing: HashingState
}

struct LibraryFolder: Decodable, Sendable, Hashable { let id: Int; let path: String }

/// An album's tag clean-up as typed in the Tags step. Empty means "keep what the files say".
struct AlbumEditText: Sendable, Equatable {
    var artist = ""
    var album = ""
    var year = ""
    var genre = ""
}

/// The three-step Import to Library sheet (Source, Tags, Options) and the progress of the run. The wording follows the Windows dialog.
@MainActor @Observable
final class ImportModel {
    enum Step { case source, tags, options }

    var showing = false
    private(set) var step = Step.source
    private(set) var picked: [URL] = []
    private(set) var scanText = ""
    private(set) var scanning = false
    private(set) var scanned: Scanned?
    private(set) var hashing: HashingState?
    var excluded: Set<Int> = []
    var edits: [String: AlbumEditText] = [:]
    /// Songs Look Up Online found tags for (their new title and number), kept in the helper until the import runs.
    private(set) var found: [Int: LookupUse.Song] = [:]
    var convert = false
    var quality = "original"
    var skipConvert: Set<String> = []
    var libraryRoot = ""
    var recycleOriginals = false
    private(set) var folders: [LibraryFolder] = []
    private(set) var plan: ImportPlanSummary?
    var problem: String?

    // the run
    private(set) var running = false
    private(set) var runDone = 0
    private(set) var runTotal = 0
    private(set) var runStatus = ""
    private(set) var finished: (title: String, message: String, failures: [String])?

    private let host: HostConnection
    private var planTask: Task<Void, Never>?

    init(host: HostConnection) { self.host = host }

    func begin() {
        step = .source; picked = []; scanned = nil; scanText = ""; excluded = []; edits = [:]; found = [:]; plan = nil
        convert = false; quality = "original"; skipConvert = []; recycleOriginals = false; hashing = nil
        showing = true
        Task { await loadFolders() }
    }

    func cancel() {
        Task { _ = try? await host.call("import.cancel", as: Ignored.self) }
        showing = false
    }

    // MARK: Source

    func add(_ urls: [URL]) {
        for url in urls where !picked.contains(url) { picked.append(url) }
        // A folder inside another picked folder is already covered.
        picked = picked.filter { u in !picked.contains { $0 != u && u.path.hasPrefix($0.path + "/") } }
        scanned = nil
        scanning = true
        scanText = "Scanning…"
        Task { try? await host.call("import.scan", ["paths": picked.map(\.path)], as: Ignored.self) }
    }

    func chooseFolders() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = true
        panel.prompt = "Choose"
        if panel.runModal() == .OK { add(panel.urls) }
    }

    func chooseFiles() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = true
        panel.allowedContentTypes = [.audio]
        panel.prompt = "Choose"
        if panel.runModal() == .OK { add(panel.urls) }
    }

    var canGoNext: Bool {
        switch step {
        case .source: (scanned?.songs ?? 0) > 0 && !scanning
        case .tags: includedCount > 0
        case .options: false
        }
    }

    var includedCount: Int { (scanned?.songs ?? 0) - excluded.count }

    var canImport: Bool {
        guard step == .options, let plan, !libraryRoot.isEmpty, !running else { return false }
        return plan.songs > 0 && plan.hashing.finished && plan.ffmpegProblem == nil
    }

    func next() {
        if step == .source { step = .tags }
        else if step == .tags { step = .options; Task { await loadFolders(); replan() } }
    }

    func back() {
        if step == .options { step = .tags } else if step == .tags { step = .source }
    }

    // MARK: Tags

    func toggle(song: ImportSong) { if excluded.contains(song.ref) { excluded.remove(song.ref) } else { excluded.insert(song.ref) } }

    func setAlbum(_ album: ImportAlbum, included: Bool) {
        for song in album.songs { if included { excluded.remove(song.ref) } else { excluded.insert(song.ref) } }
    }

    func isIncluded(_ album: ImportAlbum) -> Bool { album.songs.contains { !excluded.contains($0.ref) } }

    /// Look Up Online finished for an album: the helper keeps the found tags, the Tags step shows them. Fields you typed are kept.
    func useLookup(token: String) {
        Task {
            do {
                let use = try await host.call("import.useLookup", ["token": token], as: LookupUse.self)
                for s in use.songs { found[s.ref] = s }
                for a in use.albums {
                    var e = edits[a.key] ?? AlbumEditText()
                    if e.artist.isEmpty { e.artist = a.artist }
                    if e.album.isEmpty { e.album = a.album }
                    if e.year.isEmpty, let y = a.year { e.year = String(y) }
                    if e.genre.isEmpty { e.genre = a.genre }
                    edits[a.key] = e
                }
            } catch { problem = error.localizedDescription }
        }
    }

    // MARK: Options

    func loadFolders() async {
        folders = (try? await host.call("library.roots", as: [LibraryFolder].self)) ?? []
        if libraryRoot.isEmpty || !folders.contains(where: { $0.path == libraryRoot }) { libraryRoot = folders.first?.path ?? "" }
    }

    func chooseLibraryFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.prompt = "Choose"
        panel.message = "Choose the folder for your music library"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task {
            do { _ = try await host.call("library.addRoot", ["path": url.path], as: Ignored.self) } catch { problem = error.localizedDescription; return }
            await loadFolders()
            libraryRoot = url.path
            replan()
        }
    }

    private var optionsPayload: [String: any Sendable] {
        let editList: [[String: any Sendable]] = edits.compactMap { key, e in
            guard !(e.artist.isEmpty && e.album.isEmpty && e.year.isEmpty && e.genre.isEmpty) else { return nil }
            var d: [String: any Sendable] = ["key": key]
            if !e.artist.isEmpty { d["artist"] = e.artist }
            if !e.album.isEmpty { d["album"] = e.album }
            if let year = Int(e.year) { d["year"] = year }
            if !e.genre.isEmpty { d["genre"] = e.genre }
            return d
        }
        return [
            "mode": convert ? "convert" : "copy", "quality": quality, "libraryRoot": libraryRoot,
            "recycleOriginals": recycleOriginals, "writeFolderCover": false,
            "excluded": Array(excluded), "skipConvert": Array(skipConvert), "edits": editList,
        ]
    }

    /// Asks what Import would do with the current choices (and again while the duplicate check is still running).
    func replan() {
        planTask?.cancel()
        guard step == .options, !libraryRoot.isEmpty else { plan = nil; return }
        planTask = Task {
            while !Task.isCancelled {
                guard let result = try? await host.call("import.plan", optionsPayload, as: ImportPlanSummary.self) else { return }
                plan = result
                hashing = result.hashing
                if result.hashing.finished { return }
                try? await Task.sleep(for: .milliseconds(500))
            }
        }
    }

    func start() {
        Task {
            do {
                _ = try await host.call("import.run", optionsPayload, as: Ignored.self)
                running = true; finished = nil; runDone = 0; runTotal = plan?.songs ?? 0; runStatus = ""
                showing = false
            } catch { problem = error.localizedDescription }
        }
    }

    func stop() { Task { _ = try? await host.call("import.cancel", as: Ignored.self) } }
    func dismissResult() { finished = nil }

    // MARK: events from the helper

    func handle(_ event: HostEvent) {
        switch event.name {
        case "import.scan":
            let stage = event.data["stage"] as? String
            if stage == "reading", let done = event.data["done"] as? Int, let total = event.data["total"] as? Int { scanText = "Reading \(done) of \(total)…" }
        case "import.scanned":
            guard let data = try? JSONSerialization.data(withJSONObject: event.data), let result = try? JSONDecoder().decode(Scanned.self, from: data) else { return }
            scanning = false
            scanned = result
            excluded = []
            edits = [:]
            found = [:]
            if let error = result.error { problem = error }
            if result.songs == 0 {
                scanText = result.unreadable > 0 ? "None of the \(result.unreadable) music files could be read." : "No music files found."
            } else {
                scanText = "\(result.songs) \(result.songs == 1 ? "song" : "songs") · \(Self.bytes(result.bytes)) · \(result.formats)"
                if result.unreadable > 0 { scanText += " · \(result.unreadable) unreadable, skipped" }
            }
        case "import.hashing":
            if let done = event.data["done"] as? Int, let total = event.data["total"] as? Int { hashing = HashingState(done: done, total: total, finished: done >= total) }
        case "import.started":
            running = true; runTotal = event.data["total"] as? Int ?? runTotal
        case "import.progress":
            runDone = event.data["done"] as? Int ?? runDone
            runTotal = event.data["total"] as? Int ?? runTotal
            if let file = event.data["current"] as? String { runStatus = file }
        case "import.status":
            runStatus = event.data["text"] as? String ?? runStatus
        case "import.finished":
            running = false
            finished = (event.data["title"] as? String ?? "Import finished", event.data["message"] as? String ?? "", event.data["failures"] as? [String] ?? [])
        default: break
        }
    }

    static func bytes(_ n: Int) -> String { ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file) }
}
