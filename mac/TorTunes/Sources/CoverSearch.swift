import SwiftUI

struct CoverChoice: Decodable, Identifiable, Sendable, Hashable {
    let releaseId: String
    let releaseGroupId: String?
    let title: String
    let info: String
    let order: Int
    let thumb: String
    var id: String { releaseId + (releaseGroupId ?? "") }
}
private struct CoverSearchResult: Decodable, Sendable { let covers: [CoverChoice]; let message: String }

struct CoverSearchRequest: Identifiable { let id = UUID(); let ids: [Int] }

extension LibraryModel {
    func findCoverArt(_ ids: [Int]) { coverSearch = CoverSearchRequest(ids: ids) }

    /// A picture dropped on an album's cover becomes the art of all its songs (with the cover.jpg option from Settings).
    func dropCover(_ urls: [URL], onAlbum key: String) -> Bool {
        guard let url = urls.first(where: { ["jpg", "jpeg", "png", "gif", "webp", "heic", "tiff", "bmp"].contains($0.pathExtension.lowercased()) }) else { return false }
        Task {
            guard let detail = await albumDetail(key) else { return }
            let folder = (try? await host.call("settings.get", as: SettingsInfo.self))?.folderCover ?? false
            _ = try? await host.call("tags.apply", ["ids": detail.songs.map(\.id), "changes": [String: String](), "coverPath": url.path, "folderCover": folder], as: SavedResult.self)
            coversChanged()
        }
        return true
    }
}

/// "Find Cover Art": searches MusicBrainz for the album and shows the covers the Cover Art Archive has. Pick one: only the artwork is written.
struct CoverSearchSheet: View {
    @Environment(LibraryModel.self) private var library
    @Environment(\.dismiss) private var dismiss
    let request: CoverSearchRequest
    @State private var artist = ""
    @State private var album = ""
    @State private var covers: [CoverChoice] = []
    @State private var picked: CoverChoice?
    @State private var status = ""
    @State private var busy = false
    @State private var folderCover = false
    @State private var applying = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(request.ids.count == 1 ? "Find Cover Art: 1 song" : "Find Cover Art: \(request.ids.count) songs").font(.title3.bold())
            HStack {
                TextField("Artist", text: $artist).onSubmit { Task { await find() } }
                TextField("Album", text: $album).onSubmit { Task { await find() } }
                Button("Find") { Task { await find() } }.disabled(busy)
            }
            ZStack {
                ScrollView {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 150), spacing: 14)], spacing: 14) {
                        ForEach(covers) { c in
                            VStack(alignment: .leading, spacing: 4) {
                                Group {
                                    if let data = Data(base64Encoded: c.thumb), let image = NSImage(data: data) { Image(nsImage: image).resizable().scaledToFill() }
                                    else { Color.gray.opacity(0.2) }
                                }
                                .aspectRatio(1, contentMode: .fit).clipShape(RoundedRectangle(cornerRadius: 4))
                                .overlay(RoundedRectangle(cornerRadius: 4).stroke(Color.amberFill, lineWidth: picked == c ? 3 : 0))
                                Text(c.title).lineLimit(1).font(.callout.weight(.semibold))
                                if !c.info.isEmpty { Text(c.info).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
                            }
                            .contentShape(Rectangle())
                            .onTapGesture { picked = c }
                        }
                    }
                    .padding(2)
                }
                if busy { ProgressView(status).padding() }
                else if covers.isEmpty { Text(status).foregroundStyle(.secondary) }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            if !covers.isEmpty { Text("Pick a cover and choose Apply cover. Only the artwork is written; your other tags stay as they are.").font(.caption).foregroundStyle(.secondary) }
            HStack {
                Toggle("Also save cover.jpg in the album folder", isOn: $folderCover).toggleStyle(.checkbox)
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button(applying ? "Downloading…" : "Apply cover") { Task { await apply() } }
                    .keyboardShortcut(.defaultAction).disabled(picked == nil || applying)
            }
        }
        .padding(20).frame(width: 720, height: 520)
        .task {
            if let info = try? await library.host.call("tags.get", ["ids": request.ids], as: TagInfo.self) {
                artist = info.fields["albumArtist"]?.value.flatMap { $0.isEmpty ? nil : $0 } ?? info.fields["artist"]?.value ?? ""
                album = info.fields["album"]?.value ?? ""
            }
            folderCover = (try? await library.host.call("settings.get", as: SettingsInfo.self))?.folderCover ?? false
            await find()
        }
    }

    private func find() async {
        guard !busy else { return }
        busy = true; status = "Searching MusicBrainz…"; covers = []; picked = nil
        defer { busy = false }
        do {
            let r = try await library.host.call("cover.search", ["artist": artist, "album": album], as: CoverSearchResult.self)
            covers = r.covers; status = r.message; picked = covers.first
        } catch { status = error.localizedDescription }
    }

    private func apply() async {
        guard let c = picked else { return }
        applying = true; defer { applying = false }
        var params: [String: any Sendable] = ["ids": request.ids, "releaseId": c.releaseId, "folderCover": folderCover]
        if let g = c.releaseGroupId { params["groupId"] = g }
        do { _ = try await library.host.call("cover.apply", params, as: SavedResult.self); library.coversChanged(); dismiss() }
        catch { status = error.localizedDescription }
    }
}
