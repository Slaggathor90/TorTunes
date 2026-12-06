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
private struct Ignored: Decodable, Sendable {}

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
    var problem: String? // the screens clear it when the person closes the message
    private(set) var engineStarts = 0

    private let host = HostConnection()
    private let covers = NSCache<NSString, NSImage>()
    private var reloading = false
    private var reloadAgain = false

    /// Starts the engine once, however often a window appears (a second helper on the same database would be trouble).
    func start() async {
        guard engineStarts == 0 else { return }
        engineStarts = 1
        do {
            try await host.start()
            Task { for await event in host.events { handle(event) } }
            await reload()
        } catch { problem = error.localizedDescription }
    }

    private func handle(_ event: HostEvent) {
        switch event.name {
        case "library.changed", "library.status":
            statusText = event.data["status"] as? String ?? statusText
            scanning = event.data["scanning"] as? Bool ?? scanning
            if event.name == "library.changed" { Task { await reload() } }
        case "host.stopped":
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
                    let page = try await host.call("library.albums", ["offset": all.count, "limit": 500], as: AlbumPage.self)
                    total = page.total
                    all += page.items
                    if page.items.isEmpty { break }
                }
                albums = all
            } catch { problem = error.localizedDescription }
        } while reloadAgain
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
        exit(albums.isEmpty || problem != nil ? 1 : 0)
    }

    /// The album's cover as a small picture, or nil if it has none.
    func cover(for album: Album, size: Int = 300) async -> NSImage? {
        let key = "\(album.key)|\(size)" as NSString
        if let cached = covers.object(forKey: key) { return cached }
        guard let path = try? await host.call("library.cover", ["albumKey": album.key, "size": size], as: String?.self),
              let image = NSImage(contentsOfFile: path) else { return nil }
        covers.setObject(image, forKey: key)
        return image
    }
}
