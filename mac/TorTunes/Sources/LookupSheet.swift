import SwiftUI

/// One line of the results table. Columns as on Windows: Type, Country, Year, Album, Album artist, Publisher, Tracks, Source.
struct LookupResult: Decodable, Identifiable, Sendable, Hashable {
    let id: String
    let title: String
    let artist: String
    var type: String
    let country: String
    let year: String
    var publisher: String
    let tracks: Int
    let source: String
}
private struct SearchReply: Decodable, Sendable { let results: [LookupResult]; let hasKey: Bool? }

/// A track of the found release (editable before writing) next to the file it will be written to. Either side may be empty.
struct LookupRow: Decodable, Identifiable, Sendable {
    var fileId: Int?
    var fileName: String?
    var filePath: String
    let hasTrack: Bool
    let newMs: Int
    var origTitle: String
    var origArtist: String
    var origMs: Int
    var origNumber: Int
    var origDisc: Int
    let baseArtist: String
    let baseTitle: String
    let number: Int
    let disc: Int
    var title: String
    var artist: String
    let composer: String
    let recordingId: String
    let artistId: String
    let discTotalTracks: Int
    // what the person sees and types
    var numberText = ""
    var discText = ""
    var include = true
    var edited = false
    let uid = UUID()
    var id: UUID { uid }
    enum CodingKeys: String, CodingKey {
        case fileId, fileName, filePath, hasTrack, newMs, origTitle, origArtist, origMs, origNumber, origDisc, baseArtist, baseTitle
        case number, disc, title, artist, composer, recordingId, artistId, discTotalTracks
    }

    mutating func prepare() {
        numberText = number > 0 ? String(format: "%02d", number) : ""
        discText = disc > 0 ? String(disc) : ""
        include = fileId != nil && (hasTrack || edited)
    }
    /// Red when the file's own title doesn't match the new one (or the file has no track).
    var titleMismatch: Bool { fileId != nil && (!hasTrack || LookupRow.loose(origTitle) != LookupRow.loose(title)) }
    /// Red when the lengths differ by more than 5 seconds: probably the wrong file for this track.
    var timeMismatch: Bool { fileId != nil && hasTrack && newMs > 0 && abs(origMs - newMs) > 5000 }

    static func loose(_ s: String) -> String {
        String(s.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: nil).unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) })
    }
    static func time(_ ms: Int) -> String { ms > 0 ? String(format: "%d:%02d", ms / 60000, ms / 1000 % 60) : "" }

    mutating func touch() { edited = true; if fileId != nil { include = true } } // typing in a row means "write this one"

    /// Takes over the file side of another row (moving a file up or down).
    mutating func takeFile(of o: LookupRow) {
        fileId = o.fileId; fileName = o.fileName; filePath = o.filePath; origTitle = o.origTitle; origArtist = o.origArtist
        origMs = o.origMs; origNumber = o.origNumber; origDisc = o.origDisc
        include = fileId != nil && (hasTrack || edited)
        if !hasTrack && !edited { // a row with no track shows the file's own tags
            title = origTitle; artist = origArtist
            numberText = origNumber > 0 ? String(format: "%02d", origNumber) : ""; discText = origDisc > 0 ? String(origDisc) : ""
        }
    }
    static func empty() -> LookupRow {
        var r = try! JSONDecoder().decode(LookupRow.self, from: Data(#"{"filePath":"","hasTrack":false,"newMs":0,"origTitle":"","origArtist":"","origMs":0,"origNumber":0,"origDisc":0,"baseArtist":"","baseTitle":"","number":0,"disc":0,"title":"","artist":"","composer":"","recordingId":"","artistId":"","discTotalTracks":0}"#.utf8))
        r.include = false; return r
    }
}

struct ReleaseInfo: Decodable, Sendable {
    let id: String, groupId: String, artistId: String, title: String, artist: String, label: String, type: String
    let year: Int, discCount: Int
    let genres: [String]
    let composer: String
    let composerPerSong: Bool
    let feat: Bool
    let rows: [LookupRow]
}
private struct FeatReply: Decodable, Sendable {
    struct Item: Decodable, Sendable { let artist: String; let title: String; let hasFeatured: Bool }
    let items: [Item]
}
private struct CoverReply: Decodable, Sendable { let path: String? }

/// collect: set when Look Up runs inside Edit Album Tags; Apply then hands back what it found (token, songs, cover.jpg tick) instead of writing.
struct LookupRequest: Identifiable {
    let id = UUID(); let ids: [Int]
    /// The ids are positions in the Import scan, not library songs.
    var inImport = false
    var collect: (@MainActor (_ token: String, _ count: Int, _ folderCover: Bool) -> Void)?
}
private struct CollectReply: Decodable, Sendable { let token: String; let count: Int; let folderCover: Bool }

extension LibraryModel {
    func lookUp(_ ids: [Int]) { lookup = LookupRequest(ids: ids) }
}

/// A text box with an edge you can see (the plain style has none, and on this dark background it vanished).
private struct FieldBox: ViewModifier {
    var quiet = false
    func body(content: Content) -> some View {
        content.textFieldStyle(.plain).padding(.horizontal, 8).padding(.vertical, 5)
            .background(RoundedRectangle(cornerRadius: 6).fill(Color.primary.opacity(0.08)))
            .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.primary.opacity(quiet ? 0.2 : 0.35), lineWidth: 1))
    }
}
private extension View { func fieldBox(quiet: Bool = false) -> some View { modifier(FieldBox(quiet: quiet)) } }

/// "Look Up Online", laid out like the Windows dialog: search, the releases found, the album's fields with its cover, then every
/// track next to the file it will be written to. Nothing touches the files until Apply; the write is the normal tag path (undoable).
struct LookupSheet: View {
    @Environment(LibraryModel.self) private var library
    @Environment(\.dismiss) private var dismiss
    let request: LookupRequest
    @State private var artist = ""
    @State private var album = ""
    @State private var trackFilter = ""
    @State private var results: [LookupResult] = []
    @State private var picked: String?
    @State private var release: ReleaseInfo?
    @State private var rows: [LookupRow] = []
    @State private var selectedRow: UUID?
    @State private var status = ""
    @State private var problem = ""
    @State private var busy = false
    @State private var hasKey = false
    @State private var cover = true
    @State private var coverImage: NSImage?
    @State private var coverLoading = false
    @State private var folderCover = false
    @State private var feat = false
    @State private var fields: [String: String] = [:]
    @State private var on: [String: Bool] = [:]
    @State private var disc = ""
    @State private var discOf = ""
    @State private var discOn = false

    private func args(_ d: [String: any Sendable]) -> [String: any Sendable] {
        var d = d; if request.inImport { d["import"] = true }; return d
    }

    private var multiDisc: Bool { (release?.discCount ?? 1) > 1 }
    private var writable: [LookupRow] { rows.filter { $0.include && $0.fileId != nil } }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(request.ids.count == 1 ? "Look Up Online: 1 song" : "Look Up Online: \(request.ids.count) songs").font(.title3.bold())
            searchRow
            resultsCard.frame(height: 136)
            if release != nil { detailPanel; legend; tracksCard } else { Spacer(minLength: 0) }
            bottomBar
        }
        .padding(20)
        .frame(minWidth: 940, idealWidth: 1100, maxWidth: .infinity, minHeight: 520, idealHeight: 800, maxHeight: .infinity)
        .task {
            if let info = try? await library.host.call("tags.get", args(["ids": request.ids]), as: TagInfo.self) {
                artist = info.fields["albumArtist"]?.value.flatMap { $0.isEmpty ? nil : $0 } ?? info.fields["artist"]?.value ?? ""
                album = info.fields["album"]?.value ?? ""
            }
            folderCover = (try? await library.host.call("settings.get", as: SettingsInfo.self))?.folderCover ?? false
            await find()
        }
    }

    // MARK: search

    private func labelled<V: View>(_ title: String, @ViewBuilder _ field: () -> V) -> some View {
        VStack(alignment: .leading, spacing: 3) { Text(title).font(.caption).foregroundStyle(.secondary); field() }
    }

    private var searchRow: some View {
        HStack(alignment: .bottom, spacing: 12) {
            labelled("Album artist") { TextField("", text: $artist).fieldBox().onSubmit { Task { await find() } } }
            labelled("Album") { TextField("", text: $album).fieldBox().onSubmit { Task { await find() } } }
            labelled("Tracks") { TextField("", text: $trackFilter).fieldBox().frame(width: 70).onSubmit { Task { await find() } } }
                .help("Only show releases with this many tracks (optional)")
            Button("Find") { Task { await find() } }.buttonStyle(.borderedProminent).controlSize(.large).disabled(busy).frame(minWidth: 70)
            Button { Task { await identify() } } label: { Label("Identify by sound", systemImage: "waveform") }
                .controlSize(.large).disabled(busy || !hasKey)
                .help(hasKey ? "Identify the songs by how they sound (AcoustID). Works even when the files have no tags." : "Identify by sound needs a free AcoustID key: add it in Settings.")
        }
    }

    // MARK: results

    private let resultCols: [(String, CGFloat?)] = [("Type", 120), ("Country", 56), ("Year", 44), ("Album", nil), ("Album artist", 160), ("Publisher", 170), ("Tracks", 44), ("Source", 104)]

    private func card<V: View>(@ViewBuilder _ content: () -> V) -> some View {
        content()
            .background(RoundedRectangle(cornerRadius: 8).fill(Color.primary.opacity(0.04)))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.primary.opacity(0.18), lineWidth: 1))
            .clipShape(RoundedRectangle(cornerRadius: 8))
    }

    private func header(_ cols: [(String, CGFloat?)]) -> some View {
        HStack(spacing: 8) {
            ForEach(Array(cols.enumerated()), id: \.offset) { _, c in
                Text(c.0).frame(width: c.1, alignment: .leading).frame(maxWidth: c.1 == nil ? .infinity : nil, alignment: .leading)
            }
        }.font(.caption).foregroundStyle(.secondary).lineLimit(1).padding(.horizontal, 10).frame(height: 26)
    }

    private var resultsCard: some View {
        card {
            VStack(spacing: 0) {
                header(resultCols)
                Divider()
                List(results, selection: Binding(get: { picked }, set: { id in
                    picked = id; if let r = results.first(where: { $0.id == id }) { Task { await load(r) } } })) { r in
                    let v = [r.type, r.country, r.year, r.title, r.artist, r.publisher, r.tracks > 0 ? String(r.tracks) : "", r.source]
                    HStack(spacing: 8) {
                        ForEach(Array(resultCols.enumerated()), id: \.offset) { i, c in
                            Text(v[i]).frame(width: c.1, alignment: .leading).frame(maxWidth: c.1 == nil ? .infinity : nil, alignment: .leading)
                        }
                    }.lineLimit(1).tag(r.id)
                }
                .listStyle(.plain).scrollContentBackground(.hidden)
                .overlay {
                    if busy && release == nil || busy && results.isEmpty { HStack { ProgressView().controlSize(.small); Text(status).foregroundStyle(.secondary) } }
                    else if results.isEmpty { Text(status).foregroundStyle(.secondary).multilineTextAlignment(.center).padding() }
                }
            }
        }
    }

    // MARK: the album's fields

    private var detailPanel: some View {
        HStack(alignment: .top, spacing: 20) {
            VStack(alignment: .leading, spacing: 6) {
                ZStack {
                    RoundedRectangle(cornerRadius: 4).fill(Color.primary.opacity(0.1))
                    if let coverImage { Image(nsImage: coverImage).resizable().aspectRatio(contentMode: .fill) }
                    else if coverLoading { ProgressView().controlSize(.small) }
                    else { VStack(spacing: 6) { Image(systemName: "photo").font(.title); Text("No cover found").font(.caption) }.foregroundStyle(.tertiary) }
                }
                .frame(width: 160, height: 160).clipShape(RoundedRectangle(cornerRadius: 4))
                Toggle("Artwork", isOn: $cover).toggleStyle(.checkbox).disabled(coverImage == nil && !coverLoading)
            }
            Grid(alignment: .leading, horizontalSpacing: 10, verticalSpacing: 8) {
                fieldRow("albumArtist", "Album artist")
                fieldRow("composer", "Composer")
                fieldRow("album", "Album")
                fieldRow("publisher", "Publisher")
                GridRow {
                    Toggle("Disc number", isOn: $discOn).toggleStyle(.checkbox).frame(width: 130, alignment: .leading)
                    HStack(spacing: 8) {
                        TextField(multiDisc ? "per song" : "", text: Binding(get: { disc }, set: { disc = $0; discOn = true })).fieldBox().frame(width: 80)
                        Text("of")
                        TextField("", text: Binding(get: { discOf }, set: { discOf = $0; discOn = true })).fieldBox().frame(width: 60)
                        Spacer(minLength: 16)
                        Toggle("Year", isOn: Binding(get: { on["year"] ?? false }, set: { on["year"] = $0 })).toggleStyle(.checkbox)
                        TextField("", text: Binding(get: { fields["year"] ?? "" }, set: { fields["year"] = $0; on["year"] = true })).fieldBox().frame(width: 80)
                    }
                }
                GridRow {
                    Toggle("Genre", isOn: Binding(get: { on["genre"] ?? false }, set: { on["genre"] = $0 })).toggleStyle(.checkbox).frame(width: 130, alignment: .leading)
                    HStack(spacing: 6) {
                        TextField("Type or pick a genre", text: Binding(get: { fields["genre"] ?? "" }, set: { fields["genre"] = $0; on["genre"] = true })).fieldBox()
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var bottomBar: some View {
        HStack(spacing: 12) {
            if release != nil {
                Toggle("Also save cover.jpg in the album folder", isOn: $folderCover).toggleStyle(.checkbox)
                Text(applyInfo).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                if !problem.isEmpty { Text(problem).font(.caption).foregroundStyle(.red).lineLimit(2) }
            }
            Spacer()
            Button("Cancel", role: .cancel) { dismiss() }.controlSize(.large).keyboardShortcut(.cancelAction)
            if request.collect == nil {
                Button("Apply cover only") { Task { await applyCoverOnly() } }.controlSize(.large)
                    .disabled(release == nil || coverImage == nil || busy).help("Write just this artwork to all the songs and leave every other tag as it is")
            }
            Button("Apply") { Task { await apply() } }.buttonStyle(.borderedProminent).controlSize(.large)
                .keyboardShortcut(.defaultAction).disabled(writable.isEmpty || busy)
        }
    }

    private func fieldRow(_ key: String, _ label: String) -> some View {
        GridRow {
            Toggle(label, isOn: Binding(get: { on[key] ?? false }, set: { on[key] = $0 })).toggleStyle(.checkbox).frame(width: 130, alignment: .leading)
            TextField(key == "composer" && (release?.composerPerSong ?? false) ? "Different per song (from MusicBrainz)" : "",
                      text: Binding(get: { fields[key] ?? "" }, set: { fields[key] = $0; on[key] = true })).fieldBox()
        }
    }

    private var applyInfo: String {
        guard release != nil else { return "" }
        let missing = rows.filter { $0.hasTrack && $0.fileId == nil }.count
        var s = "Writes \(writable.count) of \(request.ids.count) songs" + (cover && coverImage != nil ? " with the cover" : "")
        if missing > 0 { s += ". \(missing) \(missing == 1 ? "track has" : "tracks have") no file" }
        return s + "."
    }

    // MARK: tracks

    private var legend: some View {
        HStack(alignment: .center, spacing: 8) {
            Text("Click any track number, artist or title to change it before writing. Red on the right means your file doesn't match that track: select it and move it with the arrows.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 20)
            Toggle("Move \"feat.\" artists to the title", isOn: Binding(get: { feat }, set: { feat = $0; Task { await applyFeat() } }))
                .toggleStyle(.checkbox).font(.caption).help("Artist \"A feat. B\" becomes artist \"A\" and title \"Song (feat. B)\"")
            Text("Move file").font(.caption)
            Button { move(-1) } label: { Image(systemName: "arrow.up") }.help("Move the selected file up one track").disabled(!canMove(-1))
            Button { move(1) } label: { Image(systemName: "arrow.down") }.help("Move the selected file down one track").disabled(!canMove(1))
        }
    }

    private let trackCols: [(String, CGFloat?)] = [("", 22), ("#", 44), ("Artist", 150), ("Title", nil), ("Time", 40), ("Your file's title", nil), ("Time", 40), ("File name", 180)]

    private var tracksCard: some View {
        card {
            VStack(spacing: 0) {
                HStack(spacing: 6) {
                    Toggle("", isOn: Binding(get: { writable.count == rows.filter { $0.fileId != nil }.count && !writable.isEmpty },
                                             set: { v in for i in rows.indices where rows[i].fileId != nil { rows[i].include = v } }))
                        .labelsHidden().toggleStyle(.checkbox).frame(width: 22).help("Write all / none")
                    ForEach(Array(trackCols.dropFirst().enumerated()), id: \.offset) { _, c in
                        Text(c.0).frame(width: c.1, alignment: .leading).frame(maxWidth: c.1 == nil ? .infinity : nil, alignment: .leading)
                    }
                }.font(.caption).foregroundStyle(.secondary).lineLimit(1).padding(.horizontal, 10).frame(height: 28)
                Divider()
                List(selection: $selectedRow) {
                    ForEach($rows) { $row in
                        HStack(spacing: 6) {
                            Toggle("", isOn: $row.include).labelsHidden().toggleStyle(.checkbox).frame(width: 22).disabled(row.fileId == nil)
                            cell("–", Binding(get: { row.numberText }, set: { row.numberText = $0; row.touch() })).frame(width: 44)
                            cell("–", Binding(get: { row.artist }, set: { row.artist = $0; row.touch() })).frame(width: 150)
                            cell("–", Binding(get: { row.title }, set: { row.title = $0; row.touch() })).frame(maxWidth: .infinity)
                            Text(LookupRow.time(row.newMs)).foregroundStyle(.secondary).frame(width: 40, alignment: .leading)
                            Text(row.origTitle).foregroundStyle(row.titleMismatch ? Color.red : .secondary).lineLimit(1).frame(maxWidth: .infinity, alignment: .leading)
                            Text(LookupRow.time(row.origMs)).foregroundStyle(row.timeMismatch ? Color.red : .secondary).frame(width: 40, alignment: .leading)
                            Text(row.fileName ?? "").foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle).frame(width: 180, alignment: .leading)
                                .help(row.filePath)
                        }
                        .lineLimit(1).opacity(row.fileId == nil ? 0.8 : 1).tag(row.id)
                    }
                }
                .listStyle(.plain).scrollContentBackground(.hidden)
            }
        }
        .frame(maxHeight: .infinity)
    }

    private func cell(_ placeholder: String, _ text: Binding<String>) -> some View {
        TextField(placeholder, text: text).fieldBox(quiet: true)
    }

    // MARK: moving files between tracks (the same swap as the Windows arrows)

    private func canMove(_ delta: Int) -> Bool {
        guard let i = rows.firstIndex(where: { $0.id == selectedRow }), rows[i].fileId != nil else { return false }
        return i + delta >= 0
    }

    private func move(_ delta: Int) {
        guard let i = rows.firstIndex(where: { $0.id == selectedRow }), rows[i].fileId != nil, i + delta >= 0 else { return }
        if i + delta >= rows.count { rows.append(LookupRow.empty()) }
        let a = rows[i], b = rows[i + delta]
        rows[i].takeFile(of: b); rows[i + delta].takeFile(of: a)
        while let last = rows.last, !last.hasTrack, last.fileId == nil { rows.removeLast() } // empty rows at the end go
        selectedRow = rows.indices.contains(i + delta) ? rows[i + delta].id : nil
    }

    private func applyFeat() async {
        let idx = rows.indices.filter { !rows[$0].edited }
        guard !idx.isEmpty else { return }
        let items = idx.map { ["artist": rows[$0].baseArtist, "title": rows[$0].baseTitle] }
        guard let r = try? await library.host.call("lookup.feat", ["items": items, "on": feat, "remember": true], as: FeatReply.self), r.items.count == idx.count else { return }
        for (n, i) in idx.enumerated() { rows[i].artist = r.items[n].artist; rows[i].title = r.items[n].title }
    }

    // MARK: talking to the helper

    private func find() async {
        busy = true; status = "Searching MusicBrainz…"; problem = ""; defer { busy = false }
        do {
            let r = try await library.host.call("lookup.search", args(["ids": request.ids, "artist": artist, "album": album, "tracks": Int(trackFilter) ?? 0]), as: SearchReply.self)
            results = r.results; hasKey = r.hasKey ?? hasKey
            status = results.isEmpty ? "MusicBrainz found nothing. Try a shorter album name\(hasKey ? ", or Identify by sound" : "")." : ""
            if let first = results.first { picked = first.id; await load(first) }
        } catch { results = []; status = error.localizedDescription }
    }

    private func identify() async {
        busy = true; status = "Listening to your songs…"; results = []; problem = ""; defer { busy = false }
        do {
            let r = try await library.host.call("lookup.identify", args(["ids": request.ids]), as: SearchReply.self)
            results = r.results
            status = results.isEmpty ? "AcoustID didn't recognise these songs. Try searching by album name instead." : ""
            if let first = results.first { picked = first.id; await load(first) }
        } catch { status = error.localizedDescription }
    }

    private func load(_ r: LookupResult) async {
        problem = ""
        do {
            let d = try await library.host.call("lookup.release", args(["ids": request.ids, "releaseId": r.id]), as: ReleaseInfo.self)
            release = d; feat = d.feat
            rows = d.rows.map { var x = $0; x.prepare(); return x }
            selectedRow = nil
            fields = ["albumArtist": d.artist, "album": d.title, "publisher": d.label, "year": d.year > 0 ? String(d.year) : "", "genre": d.genres.first ?? "", "composer": d.composer]
            on = ["albumArtist": !d.artist.isEmpty, "album": !d.title.isEmpty, "publisher": !d.label.isEmpty, "year": d.year > 0, "genre": !d.genres.isEmpty, "composer": !d.composer.isEmpty || d.composerPerSong]
            disc = d.discCount > 1 ? "" : "1"; discOf = String(d.discCount); discOn = d.discCount > 1
            // AcoustID results don't say the label or release type; fill them in once the details arrive.
            if let i = results.firstIndex(where: { $0.id == r.id }) {
                if results[i].type.isEmpty { results[i].type = d.type }
                if results[i].publisher.isEmpty { results[i].publisher = d.label }
            }
            coverImage = nil; coverLoading = true; cover = true
            let reply = try? await library.host.call("lookup.cover", ["releaseId": d.id, "groupId": d.groupId], as: CoverReply.self)
            guard release?.id == d.id else { return } // another release was picked meanwhile
            coverLoading = false
            if let path = reply?.path { coverImage = NSImage(contentsOfFile: path); try? FileManager.default.removeItem(atPath: path) }
            if coverImage == nil { cover = false }
        } catch { status = error.localizedDescription; coverLoading = false }
    }

    private func apply() async {
        guard let release else { return }
        var f: [String: String] = [:]
        for (k, v) in fields where on[k] == true { f[k] = v }
        if discOn { f["discTotal"] = discOf; f["disc"] = disc }
        let sendRows: [[String: any Sendable]] = writable.map {
            ["fileId": $0.fileId!, "hasTrack": $0.hasTrack, "number": Int($0.numberText) ?? 0, "disc": Int($0.discText) ?? $0.disc, "title": $0.title, "artist": $0.artist,
             "composer": $0.composer, "recordingId": $0.recordingId, "artistId": $0.artistId, "discTotalTracks": $0.discTotalTracks]
        }
        let params: [String: any Sendable] = ["rows": sendRows, "fields": f, "releaseId": release.id, "groupId": release.groupId, "artistId": release.artistId,
                                              "cover": cover && coverImage != nil, "folderCover": folderCover]
        if let collect = request.collect {
            busy = true; defer { busy = false }
            var p = args(params); p["collect"] = true
            do {
                let r = try await library.host.call("lookup.apply", p, as: CollectReply.self)
                collect(r.token, r.count, r.folderCover); dismiss()
            } catch { problem = error.localizedDescription }
            return
        }
        library.inBackground("lookup.apply", params); dismiss()
    }

    private func applyCoverOnly() async {
        guard let release else { return }
        let params: [String: any Sendable] = ["ids": request.ids, "releaseId": release.id, "groupId": release.groupId, "folderCover": folderCover]
        library.inBackground("cover.apply", params); dismiss()
    }
}
