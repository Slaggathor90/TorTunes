import SwiftUI

extension LibraryModel {
    func loadUISettings() async {
        struct UI: Decodable, Sendable { let tileSize: Double; let albumsView: String; let favoritesView: String; let sortDescending: [String: Bool] }
        guard let ui = try? await host.call("ui.get", as: UI.self) else { return }
        tileSize = ui.tileSize; albumsView = ui.albumsView; favoritesView = ui.favoritesView; sortDescending = ui.sortDescending
    }

    func saveTileSize() { Task { _ = try? await host.call("ui.set", ["tileSize": Int(tileSize)], as: Ignored.self) } }

    func setAlbumsView(_ view: String) {
        albumsView = view
        Task { _ = try? await host.call("ui.set", ["albumsView": view], as: Ignored.self) }
    }

    /// A–Z or Z–A for this page, remembered.
    func flipSort(_ page: String) {
        let now = !(sortDescending[page] ?? false)
        sortDescending[page] = now
        Task { _ = try? await host.call("ui.set", ["sortPage": page, "descending": now], as: Ignored.self); await reload() }
    }

    func setAlbumFavorite(_ key: String, _ on: Bool) { Task { _ = try? await host.call("favorites.setAlbum", ["albumKey": key, "favorite": on], as: Ignored.self) } }
}

/// "A–Z" / "Z–A": click flips the order, remembered per page (as on Windows).
struct SortButton: View {
    @Environment(LibraryModel.self) private var library
    let page: String
    var body: some View {
        let desc = library.sortDescending[page] ?? false
        Button { library.flipSort(page) } label: {
            Label(desc ? "Z–A" : "A–Z", systemImage: "arrow.up.arrow.down").labelStyle(.titleAndIcon)
        }
        .help(desc ? "Sorted Z to A. Click for A to Z." : "Sorted A to Z. Click for Z to A.")
    }
}

/// Cover size slider, A–Z, and the three ways to show albums: covers, albums with songs, gallery.
struct AlbumControls: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var library = library
        HStack(spacing: 8) {
            if library.albumsView == "grid" {
                Image(systemName: "square.grid.3x3").font(.system(size: 9)).foregroundStyle(.secondary)
                Slider(value: $library.tileSize, in: 120...360, step: 10) { editing in if !editing { library.saveTileSize() } }
                    .frame(width: 140).help("Cover size")
                Image(systemName: "square.grid.2x2").font(.system(size: 14)).foregroundStyle(.secondary)
                Spacer().frame(width: 12)
            }
            SortButton(page: "albums")
            Spacer().frame(width: 8)
            viewButton("grid", "square.grid.2x2", "Covers")
            viewButton("list", "list.bullet.rectangle", "Albums with songs")
            viewButton("gallery", "rectangle.split.1x2", "Gallery")
        }
    }

    private func viewButton(_ view: String, _ symbol: String, _ help: String) -> some View {
        let on = library.albumsView == view
        return Button { library.setAlbumsView(view) } label: {
            Image(systemName: symbol).frame(width: 30, height: 24)
                .foregroundStyle(on ? Color.onAmber : Color.primary)
                .background(RoundedRectangle(cornerRadius: 5).fill(on ? Color.amberFill : Color.clear))
        }
        .buttonStyle(.plain).help(help)
    }
}

/// Gallery: the chosen album big on top, a strip of covers along the bottom.
struct AlbumGallery: View {
    @Environment(LibraryModel.self) private var library
    @FocusState private var focused: Bool
    var body: some View {
        let selected = library.albums.first { $0.key == library.openAlbumKey } ?? library.albums.first
        VStack(spacing: 12) {
            ScrollView { if let selected { AlbumCard(album: selected, coverSize: 400).id(selected.key).padding(.trailing, 24) } }
            ScrollViewReader { proxy in
                ScrollView(.horizontal) {
                    LazyHStack(spacing: 4) {
                        ForEach(library.albums) { album in
                            StripCover(album: album, selected: album.key == selected?.key) { library.openAlbumKey = album.key; focused = true }.id(album.key)
                        }
                    }
                    .padding(.vertical, 4)
                }
                .onChange(of: selected?.key) { _, key in withAnimation { proxy.scrollTo(key, anchor: .center) } }
            }
            .frame(height: 124)
        }
        // Left and right arrows step through the albums (Home and End jump to the ends).
        .focusable().focusEffectDisabled().focused($focused)
        .task { try? await Task.sleep(for: .milliseconds(300)); focused = true } // sooner and the window ignores it
        .onKeyPress(.leftArrow) { step(-1) }
        .onKeyPress(.rightArrow) { step(1) }
        .onKeyPress(.home) { step(.min) }
        .onKeyPress(.end) { step(.max) }
    }

    private func step(_ by: Int) -> KeyPress.Result {
        let all = library.albums
        guard !all.isEmpty else { return .ignored }
        let now = all.firstIndex { $0.key == library.openAlbumKey } ?? 0
        let next = by == .min ? 0 : by == .max ? all.count - 1 : min(max(now + by, 0), all.count - 1)
        library.openAlbumKey = all[next].key
        return .handled
    }
}

private struct StripCover: View {
    @Environment(LibraryModel.self) private var library
    let album: Album
    let selected: Bool
    let pick: () -> Void
    @State private var cover: NSImage?
    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 4).fill(.quaternary)
            if let cover { Image(nsImage: cover).resizable().scaledToFill() }
        }
        .frame(width: 104, height: 104).clipShape(RoundedRectangle(cornerRadius: 4))
        .overlay(RoundedRectangle(cornerRadius: 4).stroke(Color.amberFill, lineWidth: selected ? 3 : 0))
        .padding(4)
        .contentShape(Rectangle())
        .gesture(TapGesture(count: 2).onEnded { library.playAlbum(album) }.exclusively(before: TapGesture().onEnded { pick() }))
        .help("\(album.title), \(album.artist)")
        .task(id: "\(album.key)|\(library.coverVersion)") { cover = await library.cover(for: album, size: 104) }
    }
}
