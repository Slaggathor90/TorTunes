import SwiftUI

struct DeleteInfo: Decodable, Sendable {
    let title: String
    let message: String
    let tickBox: String
    let hintOff: String
    let hintOn: String
    let menuText: String
}

/// A delete waiting for the person's answer in the confirmation sheet.
struct DeleteRequest: Identifiable {
    let id = UUID()
    let ids: [Int]
    let fromAlbum: Bool
    let info: DeleteInfo
}

extension LibraryModel {
    func playNext(_ ids: [Int]) { Task { await tell("player.playNext", ["ids": ids]) } }
    func addToQueue(_ ids: [Int]) { Task { await tell("player.addToQueue", ["ids": ids]) } }
    func reveal(_ ids: [Int]) { Task { _ = try? await host.call("songs.reveal", ["ids": ids], as: Ignored.self) } }
    func moveFeatured(_ ids: [Int]) { Task { _ = try? await host.call("songs.moveFeatured", ["ids": ids], as: Ignored.self) } }

    /// Fetches the confirmation's wording (shared with Windows), then shows the sheet.
    func askDelete(_ ids: [Int], fromAlbum: Bool) {
        Task {
            guard let info = try? await host.call("menu.deleteInfo", ["ids": ids, "fromAlbum": fromAlbum], as: DeleteInfo.self) else { return }
            deleteRequest = DeleteRequest(ids: ids, fromAlbum: fromAlbum, info: info)
        }
    }

    func confirmDelete(_ request: DeleteRequest, moveFiles: Bool) {
        deleteRequest = nil
        Task { _ = try? await host.call("songs.delete", ["ids": request.ids, "fromAlbum": request.fromAlbum, "moveFiles": moveFiles], as: Ignored.self) }
    }

    func undoNotice() { Task { _ = try? await host.call("notice.undo", as: Ignored.self) } }
}

/// The menu for songs, the same on every page (as on Windows): play, queue, info, favorites, playlist, Finder, delete.
struct SongMenuItems: View {
    @Environment(LibraryModel.self) private var library
    let ids: [Int]
    var allFavorite = false
    var featured = 0
    var fromAlbum = false
    let play: () -> Void

    var body: some View {
        let many = ids.count > 1
        Button("Play", action: play)
        Button("Play Next") { library.playNext(ids) }
        Button("Add to Queue") { library.addToQueue(ids) }
        Divider()
        Button(many ? "Edit Tags (\(ids.count) songs)…" : "Edit Tags…") { Task { await library.tagEditor.open(ids: ids) } }
        Button("Look Up Online…") { library.lookUp(ids) }
        Button("Find Cover Art…") { library.findCoverArt(ids) }
        if featured > 0 {
            Button(featured == 1 ? "Move Featured Artist to Title" : "Move Featured Artists to Title (\(featured) songs)") { library.moveFeatured(ids) }
        }
        Button(allFavorite ? "Remove from Favorites" : "Add to Favorites") { library.setFavorite(ids, !allFavorite) }
        AddToPlaylistMenu { ids }
        PresetsMenu(ids: ids)
        Divider()
        Button("Show in Finder") { library.reveal(ids) }
        Button(fromAlbum ? "Delete Album…" : many ? "Delete \(ids.count) Songs…" : "Delete Song…", role: .destructive) { library.askDelete(ids, fromAlbum: fromAlbum) }
    }
}

/// "Delete Song…" / "Delete Album…": the files stay on disk unless the box is ticked, and they are never deleted for good.
struct DeleteSheet: View {
    @Environment(LibraryModel.self) private var library
    let request: DeleteRequest
    @State private var moveFiles = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(request.info.title).font(.title3.bold())
            Text(request.info.message)
            Toggle(request.info.tickBox, isOn: $moveFiles)
            Text(moveFiles ? request.info.hintOn : request.info.hintOff).font(.caption).foregroundStyle(.secondary)
            HStack {
                Button("Cancel", role: .cancel) { library.deleteRequest = nil }.keyboardShortcut(.cancelAction)
                Spacer()
                Button("Delete", role: .destructive) { library.confirmDelete(request, moveFiles: moveFiles) }
            }
        }
        .padding(20).frame(width: 440)
    }
}

/// What is dragged to a playlist: songs, a whole album or a whole artist, as text the drop target can read.
enum DragItem {
    static func songs(_ ids: [Int]) -> String { "tortunes:songs:" + ids.map(String.init).joined(separator: ",") }
    static func album(_ key: String) -> String { "tortunes:album:" + key }
    static func artist(_ name: String) -> String { "tortunes:artist:" + name }
}

extension LibraryModel {
    /// The songs behind what was dropped (in drag order, nothing twice).
    func songIds(fromDrop items: [String]) async -> [Int] {
        var all: [Int] = []
        for item in items {
            if item.hasPrefix("tortunes:songs:") { all += item.dropFirst(15).split(separator: ",").compactMap { Int($0) } }
            else if item.hasPrefix("tortunes:album:") { all += await albumDetail(String(item.dropFirst(15)))?.songs.map(\.id) ?? [] }
            else if item.hasPrefix("tortunes:artist:") { all += await artistSongIds(String(item.dropFirst(16))) }
        }
        var seen = Set<Int>()
        return all.filter { seen.insert($0).inserted }
    }
}

/// "In 2 sync presets": which presets include these songs; picking one goes to its page (as on Windows).
struct PresetsMenu: View {
    @Environment(LibraryModel.self) private var library
    let ids: [Int]

    var body: some View {
        if library.devices.isEmpty {
            Button("Not in any sync preset") {}.disabled(true)
        } else {
            let including = Set(library.devices.filter { d in ids.contains { library.presetSongs[d.id]?.contains($0) == true } }.map(\.id))
            Menu(including.isEmpty ? "Not in any sync preset" : "In \(including.count) sync preset\(including.count == 1 ? "" : "s")") {
                ForEach(library.devices) { d in
                    Toggle(d.name, isOn: Binding(get: { including.contains(d.id) }, set: { _ in library.page = d.tag }))
                }
            }
        }
    }
}
