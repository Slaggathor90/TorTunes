import SwiftUI

struct TagAlbum: Decodable, Identifiable, Sendable {
    let key: String
    let title: String
    let artist: String
    let year: Int
    let ids: [Int]
    var id: String { key }
}

/// Edit Album Tags: one tag editor per album, kept side by side so you can go through an artist's albums and save them all in one step.
@MainActor @Observable
final class AlbumTagsModel {
    var showing = false
    private(set) var albums: [TagAlbum] = []
    private(set) var editors: [String: TagEditorModel] = [:]
    var current: String?
    /// Look Up Online results waiting for Save: helper tokens, the songs they cover, and the cover.jpg tick.
    private(set) var lookups: [String] = []
    private(set) var lookedUp: Set<Int> = []
    private var lookupFolderCover = false
    private let host: HostConnection

    init(host: HostConnection) { self.host = host }

    func open(ids: [Int]) async {
        guard let list = try? await host.call("tags.albums", ["ids": ids], as: [TagAlbum].self), !list.isEmpty else { return }
        var made: [String: TagEditorModel] = [:]
        for album in list {
            let editor = TagEditorModel(host: host)
            await editor.load(ids: album.ids)
            made[album.key] = editor
        }
        albums = list; editors = made; current = list.first?.key
        discardLookups()
        showing = true
    }

    func edited(_ key: String) -> Bool {
        editors[key]?.hasChanges == true || albums.first { $0.key == key }?.ids.contains(where: lookedUp.contains) == true
    }
    var hasChanges: Bool { !lookups.isEmpty || editors.values.contains { $0.hasChanges } }

    func addLookup(token: String, ids: [Int], count: Int, folderCover: Bool) {
        guard count > 0 else { discard([token]); return }
        lookups.append(token); lookedUp.formUnion(ids); lookupFolderCover = lookupFolderCover || folderCover
    }
    /// Cancel: the found tags are thrown away in the helper too (they can hold a cover picture).
    func discardLookups() {
        let tokens = lookups; lookups = []; lookedUp = []; lookupFolderCover = false
        discard(tokens)
    }
    private func discard(_ tokens: [String]) {
        guard !tokens.isEmpty else { return }
        let host = host
        Task { _ = try? await host.call("lookup.discard", ["tokens": tokens], as: Ignored.self) }
    }
    /// The first album whose fields can't be saved (a number field holding text).
    var invalid: (album: String, field: String)? {
        for a in albums { if let f = editors[a.key]?.invalidField { return (a.title, f) } }
        return nil
    }

    /// All albums in one undoable batch; the progress and result come back as notices.
    func save() async {
        let payload: [[String: any Sendable]] = albums.compactMap { a in
            guard let e = editors[a.key], e.hasChanges else { return nil }
            var item: [String: any Sendable] = ["ids": a.ids, "changes": e.changes]
            if let path = e.coverPath { item["coverPath"] = path }
            return item
        }
        let folder = editors.values.contains { $0.coverPath != nil && $0.folderCover } || lookupFolderCover
        let tokens = lookups; lookups = []; lookedUp = []; lookupFolderCover = false // the helper uses and drops them
        showing = false
        _ = try? await host.call("tags.applyEach", ["albums": payload, "folderCover": folder, "lookups": tokens], as: SavedResult.self)
    }
}

struct AlbumTagsSheet: View {
    @Environment(LibraryModel.self) private var library
    @State private var lookingUp: LookupRequest?

    var body: some View {
        @Bindable var model = library.albumTags
        VStack(alignment: .leading, spacing: 16) {
            HStack(alignment: .top, spacing: 16) {
                if model.albums.count > 1 {
                    List(model.albums, selection: $model.current) { album in
                        VStack(alignment: .leading, spacing: 1) {
                            HStack(spacing: 4) {
                                Text(album.title).fontWeight(.medium).lineLimit(1)
                                if model.edited(album.key) { Circle().fill(Color.amberFill).frame(width: 6, height: 6) }
                            }
                            Text(album.artist).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                        .tag(album.key)
                    }
                    .frame(width: 200)
                }
                ScrollView {
                    if let key = model.current, let editor = model.editors[key] { TagEditorForm(model: editor).id(key).padding(.trailing, 4) }
                }
            }
            .frame(height: 520)
            if let bad = model.invalid { Text("\(bad.album): \(bad.field) must be a number.").font(.caption).foregroundStyle(.red) }
            HStack {
                Button("Look Up Online…") { lookUp(model) }.disabled(model.current == nil)
                    .help("Find this album on MusicBrainz. What you pick is saved together with the other changes when you click Save.")
                Text(model.lookedUp.isEmpty ? "Changes are written into your music files. Undo is offered right after saving."
                     : "Look Up Online: \(model.lookedUp.count) songs will get the found tags. Fields you type here win.")
                    .font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Cancel", role: .cancel) { model.discardLookups(); model.showing = false }.keyboardShortcut(.cancelAction)
                Button("Save") { Task { await model.save() } }.keyboardShortcut(.defaultAction).disabled(!model.hasChanges || model.invalid != nil)
            }
        }
        .padding(24)
        .frame(width: model.albums.count > 1 ? 1000 : 780)
        .sheet(item: $lookingUp) { LookupSheet(request: $0) }
    }

    private func lookUp(_ model: AlbumTagsModel) {
        guard let key = model.current, let album = model.albums.first(where: { $0.key == key }) else { return }
        var request = LookupRequest(ids: album.ids)
        request.collect = { token, count, folder in model.addLookup(token: token, ids: album.ids, count: count, folderCover: folder) }
        lookingUp = request
    }
}
