import SwiftUI

struct LookupResult: Decodable, Identifiable, Sendable, Hashable {
    let id: String
    let title: String
    let artist: String
    let info: String
    let source: String
    let tracks: Int
}
private struct SearchReply: Decodable, Sendable { let results: [LookupResult]; let hasKey: Bool? }

struct LookupRow: Decodable, Identifiable, Sendable {
    let fileId: Int?
    let fileName: String?
    let hasTrack: Bool
    var number: Int
    var disc: Int
    var title: String
    var artist: String
    let composer: String
    let recordingId: String
    let artistId: String
    let discTotalTracks: Int
    var include = true
    var id: String { "\(fileId ?? -1)|\(number)|\(disc)|\(title)" }
    enum CodingKeys: String, CodingKey { case fileId, fileName, hasTrack, number, disc, title, artist, composer, recordingId, artistId, discTotalTracks }
}

struct ReleaseInfo: Decodable, Sendable {
    let id: String, groupId: String, artistId: String, title: String, artist: String, label: String
    let year: Int, discCount: Int
    let genres: [String]
    let composer: String
    let composerPerSong: Bool
    let rows: [LookupRow]
}

struct LookupRequest: Identifiable { let id = UUID(); let ids: [Int] }

extension LibraryModel {
    func lookUp(_ ids: [Int]) { lookup = LookupRequest(ids: ids) }
}

/// "Look Up Online": finds the album on MusicBrainz (or by sound with AcoustID), and lets the person check every field and track
/// before anything is written. Nothing touches the files until Apply; the write is the normal tag path (undoable).
struct LookupSheet: View {
    @Environment(LibraryModel.self) private var library
    @Environment(\.dismiss) private var dismiss
    let request: LookupRequest
    @State private var artist = ""
    @State private var album = ""
    @State private var results: [LookupResult] = []
    @State private var picked: LookupResult?
    @State private var release: ReleaseInfo?
    @State private var rows: [LookupRow] = []
    @State private var status = ""
    @State private var busy = false
    @State private var hasKey = false
    @State private var cover = true
    @State private var folderCover = false
    // album fields: value + whether to write
    @State private var fields: [String: String] = [:]
    @State private var on: [String: Bool] = [:]

    private let albumFields: [(key: String, label: String)] = [("albumArtist", "Album Artist"), ("album", "Album"), ("publisher", "Label"), ("year", "Year"), ("genre", "Genre"), ("composer", "Composer")]

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(request.ids.count == 1 ? "Look Up Online: 1 song" : "Look Up Online: \(request.ids.count) songs").font(.title3.bold())
            HStack {
                TextField("Artist", text: $artist).onSubmit { Task { await find() } }
                TextField("Album", text: $album).onSubmit { Task { await find() } }
                Button("Find") { Task { await find() } }.disabled(busy)
                Button("Identify by sound") { Task { await identify() } }.disabled(busy || !hasKey)
                    .help(hasKey ? "Listens to your songs and asks AcoustID" : "Needs an AcoustID key: add it in Settings")
            }
            HSplitView {
                VStack(alignment: .leading) {
                    List(results, selection: Binding(get: { picked?.id }, set: { id in
                        picked = results.first { $0.id == id }; if let p = picked { Task { await load(p) } } })) { r in
                        VStack(alignment: .leading, spacing: 1) {
                            Text(r.title).lineLimit(1).fontWeight(.semibold)
                            Text(r.artist).lineLimit(1).font(.caption)
                            Text([r.source, r.info, r.tracks > 0 ? "\(r.tracks) tracks" : ""].filter { !$0.isEmpty }.joined(separator: " · ")).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                        }.tag(r.id)
                    }
                    .overlay { if busy { ProgressView(status) } else if results.isEmpty { Text(status).foregroundStyle(.secondary).padding() } }
                }
                .frame(minWidth: 240, idealWidth: 280, maxWidth: 340)
                detail.frame(minWidth: 480)
            }
            HStack {
                Toggle("Also save cover.jpg in the album folder", isOn: $folderCover).toggleStyle(.checkbox)
                Spacer()
                Text(applyInfo).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                Button("Cancel", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Apply") { Task { await apply() } }.keyboardShortcut(.defaultAction).disabled(release == nil || rows.filter { $0.include && $0.fileId != nil }.isEmpty || busy)
            }
        }
        .padding(20).frame(width: 1000, height: 660)
        .task {
            if let info = try? await library.host.call("tags.get", ["ids": request.ids], as: TagInfo.self) {
                artist = info.fields["albumArtist"]?.value.flatMap { $0.isEmpty ? nil : $0 } ?? info.fields["artist"]?.value ?? ""
                album = info.fields["album"]?.value ?? ""
            }
            folderCover = (try? await library.host.call("settings.get", as: SettingsInfo.self))?.folderCover ?? false
            await find()
        }
    }

    private var applyInfo: String {
        guard release != nil else { return "" }
        let n = rows.filter { $0.include && $0.fileId != nil }.count
        let missing = rows.filter { $0.hasTrack && $0.fileId == nil }.count
        var s = "Writes \(n) of \(request.ids.count) songs" + (cover ? " with the cover" : "")
        if missing > 0 { s += ". \(missing) \(missing == 1 ? "track has" : "tracks have") no file" }
        return s + "."
    }

    @ViewBuilder private var detail: some View {
        if let release {
            VStack(alignment: .leading, spacing: 8) {
                Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 6) {
                    ForEach(albumFields, id: \.key) { f in
                        GridRow {
                            Toggle("", isOn: Binding(get: { on[f.key] ?? false }, set: { on[f.key] = $0 })).labelsHidden().toggleStyle(.checkbox)
                            Text(f.label).frame(width: 90, alignment: .leading)
                            TextField(f.key == "composer" && release.composerPerSong ? "Different per song (from MusicBrainz)" : "", text: Binding(get: { fields[f.key] ?? "" }, set: { fields[f.key] = $0; on[f.key] = true }))
                        }
                    }
                    GridRow {
                        Toggle("", isOn: $cover).labelsHidden().toggleStyle(.checkbox)
                        Text("Artwork")
                        Text("The front cover from the Cover Art Archive").font(.caption).foregroundStyle(.secondary)
                    }
                }
                Divider()
                List($rows) { $row in
                    HStack(spacing: 8) {
                        Toggle("", isOn: $row.include).labelsHidden().toggleStyle(.checkbox).disabled(row.fileId == nil)
                        Text(row.number > 0 ? String(format: "%02d", row.number) : "").monospacedDigit().foregroundStyle(.secondary).frame(width: 26)
                        TextField("Title", text: $row.title).textFieldStyle(.plain).frame(maxWidth: .infinity)
                        TextField("Artist", text: $row.artist).textFieldStyle(.plain).frame(maxWidth: .infinity)
                        Text(row.fileName ?? "no file").font(.caption).foregroundStyle(row.fileId == nil ? .orange : .secondary).lineLimit(1).frame(width: 150, alignment: .leading)
                    }
                    .opacity(row.fileId == nil ? 0.5 : 1)
                }
                .listStyle(.plain)
            }
            .padding(.leading, 8)
        } else {
            Text("Pick a release on the left to see what would be written.").foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private func find() async {
        busy = true; status = "Searching MusicBrainz…"; defer { busy = false }
        do {
            let r = try await library.host.call("lookup.search", ["ids": request.ids, "artist": artist, "album": album], as: SearchReply.self)
            results = r.results; hasKey = r.hasKey ?? hasKey
            status = results.isEmpty ? "MusicBrainz found nothing. Try a shorter album name\(hasKey ? ", or Identify by sound" : "")." : ""
            if let first = results.first { picked = first; await load(first) }
        } catch { status = error.localizedDescription }
    }

    private func identify() async {
        busy = true; status = "Listening to your songs…"; results = []; defer { busy = false }
        do {
            let r = try await library.host.call("lookup.identify", ["ids": request.ids], as: SearchReply.self)
            results = r.results
            status = results.isEmpty ? "AcoustID didn't recognise these songs. Try searching by album name instead." : ""
            if let first = results.first { picked = first; await load(first) }
        } catch { status = error.localizedDescription }
    }

    private func load(_ r: LookupResult) async {
        do {
            let d = try await library.host.call("lookup.release", ["ids": request.ids, "releaseId": r.id], as: ReleaseInfo.self)
            release = d; rows = d.rows.map { var x = $0; x.include = x.fileId != nil; return x }
            fields = ["albumArtist": d.artist, "album": d.title, "publisher": d.label, "year": d.year > 0 ? String(d.year) : "", "genre": d.genres.first ?? "", "composer": d.composer]
            on = ["albumArtist": !d.artist.isEmpty, "album": !d.title.isEmpty, "publisher": !d.label.isEmpty, "year": d.year > 0, "genre": !d.genres.isEmpty, "composer": !d.composer.isEmpty || d.composerPerSong]
        } catch { status = error.localizedDescription }
    }

    private func apply() async {
        guard let release else { return }
        busy = true; defer { busy = false }
        var f: [String: String] = [:]
        for (k, v) in fields where on[k] == true { f[k] = v }
        if release.discCount > 1 { f["discTotal"] = String(release.discCount) }
        let sendRows: [[String: any Sendable]] = rows.filter { $0.include && $0.fileId != nil }.map {
            ["fileId": $0.fileId!, "hasTrack": $0.hasTrack, "number": $0.number, "disc": $0.disc, "title": $0.title, "artist": $0.artist,
             "composer": $0.composer, "recordingId": $0.recordingId, "artistId": $0.artistId, "discTotalTracks": $0.discTotalTracks]
        }
        let params: [String: any Sendable] = ["rows": sendRows, "fields": f, "releaseId": release.id, "groupId": release.groupId, "artistId": release.artistId, "cover": cover, "folderCover": folderCover]
        do { _ = try await library.host.call("lookup.apply", params, as: SavedResult.self); library.coversChanged(); dismiss() }
        catch { status = error.localizedDescription }
    }
}
