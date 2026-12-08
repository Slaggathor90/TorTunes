import SwiftUI

struct AlbumsView: View {
    @Environment(LibraryModel.self) private var library
    /// Inside Artists/Genres: the chosen name as the title, the albums as cards, no cover-size controls.
    var embeddedTitle: String?
    @AppStorage("sort.artists_year") private var newestFirst = false

    /// On the Artists page each artist's albums go by release year (the arrow button in the header); albums without a year come last by title.
    private var shown: [Album] {
        guard library.page == "artists", embeddedTitle != nil else { return library.albums }
        var out: [Album] = [], run: [Album] = []
        func flush() {
            let known = run.filter { $0.year > 0 }.sorted { $0.year != $1.year ? (newestFirst ? $0.year > $1.year : $0.year < $1.year) : $0.title.localizedStandardCompare($1.title) == .orderedAscending }
            out += known + run.filter { $0.year <= 0 }.sorted { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
            run = []
        }
        for a in library.albums { if let l = run.last, l.artist != a.artist { flush() }; run.append(a) }
        flush()
        return out
    }
    private let margin: CGFloat = 24

    var body: some View {
        GeometryReader { geo in
            VStack(alignment: .leading, spacing: 0) {
                header
                if library.albums.isEmpty && !library.scanning {
                    ContentUnavailableView("No albums yet", systemImage: "music.note.list",
                                           description: Text("Choose a music folder with Add Folder.")).padding(.top, 60)
                } else {
                    content(width: geo.size.width - 2 * margin)
                }
            }
            .padding(.horizontal, margin).padding(.top, margin)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        }
        .toolbar {
            ToolbarItem {
                if library.scanning { ProgressView().controlSize(.small) }
            }
            ToolbarItem {
                Button("Add Folder…", systemImage: "folder.badge.plus", action: chooseFolder)
            }
        }
        .alert("Something went wrong", isPresented: Binding(get: { library.problem != nil }, set: { if !$0 { library.problem = nil } })) {
            Button("OK") {}
        } message: { Text(library.problem ?? "") }
    }

    private var header: some View {
        HStack(alignment: .bottom) {
            VStack(alignment: .leading, spacing: 4) {
                Text(embeddedTitle ?? "Albums")
                    .font(.system(size: 40, weight: .bold))
                    .tracking(-0.8) // -0.02 em (DESIGN.md)
                    .lineLimit(1)
                Text(embeddedTitle == nil ? library.statusText : "\(library.albums.count) \(library.albums.count == 1 ? "album" : "albums")")
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if embeddedTitle == nil { AlbumControls() }
            else if library.page == "artists", let name = library.selectedGroup { ArtistActions(name: name, favorite: library.groups.first { $0.name == name }?.favorite ?? false) }
        }
        .padding(.bottom, 16)
    }

    @ViewBuilder private func content(width: CGFloat) -> some View {
        if embeddedTitle != nil || library.albumsView == "list" {
            ScrollView { LazyVStack(spacing: 16) { ForEach(shown) { AlbumCard(album: $0) } }.padding(.bottom, 24) }
        } else if library.albumsView == "gallery" {
            AlbumGallery()
        } else {
            ScrollView { AlbumGrid(albums: library.albums, width: width).padding(.bottom, 24) }
        }
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.prompt = "Add"
        panel.message = "Choose a folder with your music"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { await library.addFolder(url) }
    }
}

/// Tiles in rows that fill the width; the open album's card sits right under its row, full width.
struct AlbumGrid: View {
    let albums: [Album]
    let width: CGFloat
    @Environment(LibraryModel.self) private var library
    private var openKey: String? { library.openAlbumKey }
    private let spacing: CGFloat = 20
    private var tile: CGFloat { CGFloat(library.tileSize) }

    var body: some View {
        let columns = max(1, Int((width + spacing) / (tile + spacing)))
        let size = (width - spacing * CGFloat(columns - 1)) / CGFloat(columns)
        let chunks = stride(from: 0, to: albums.count, by: columns).map { Array(albums[$0..<min($0 + columns, albums.count)]) }
        LazyVStack(alignment: .leading, spacing: 24) {
            ForEach(chunks, id: \.first?.key) { row in
                HStack(alignment: .top, spacing: spacing) {
                    ForEach(row) { album in
                        AlbumTile(album: album, selected: album.key == openKey) {
                            withAnimation(.snappy(duration: 0.2)) { library.openAlbumKey = openKey == album.key ? nil : album.key }
                        }
                        .frame(width: size)
                    }
                }
                if let open = row.first(where: { $0.key == openKey }) {
                    AlbumCard(album: open).id(open.key).transition(.opacity)
                }
            }
        }
    }
}

private struct AlbumTile: View {
    @Environment(LibraryModel.self) private var library
    let album: Album
    let selected: Bool
    let onOpen: () -> Void
    @State private var cover: NSImage?

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            ZStack {
                RoundedRectangle(cornerRadius: 4).fill(.quaternary)
                if let cover {
                    Image(nsImage: cover).resizable().scaledToFill()
                } else {
                    Image(systemName: "music.note").font(.largeTitle).foregroundStyle(.tertiary)
                }
            }
            .aspectRatio(1, contentMode: .fit)
            .clipShape(RoundedRectangle(cornerRadius: 4)) // covers and artwork: corner 4 (DESIGN.md)
            .overlay(RoundedRectangle(cornerRadius: 4).stroke(Color.amberFill, lineWidth: selected ? 3 : 0))
            .draggable(DragItem.album(album.key))
            .dropDestination(for: URL.self) { urls, _ in library.dropCover(urls, onAlbum: album.key) }

            Text(album.title).fontWeight(.semibold).lineLimit(1)
            Text(album.artist).foregroundStyle(.secondary).lineLimit(1)
        }
        .contentShape(Rectangle())
        // One click opens the card, a double-click plays; the click waits just long enough to tell them apart.
        .gesture(TapGesture(count: 2).onEnded { library.playAlbum(album) }.exclusively(before: TapGesture().onEnded { onOpen() }))
        .task(id: "\(album.key)|\(library.coverVersion)") { cover = await library.cover(for: album) } // only tiles on screen ask; scrolling away cancels
    }
}

/// Play, Shuffle and the heart at the top of one artist.
private struct ArtistActions: View {
    @Environment(LibraryModel.self) private var library
    let name: String
    let favorite: Bool
    @AppStorage("sort.artists_year") private var newestFirst = false
    var body: some View {
        HStack(spacing: 8) {
            Button { newestFirst.toggle() } label: { Image(systemName: newestFirst ? "arrow.up" : "arrow.down").frame(width: 24, height: 24) }
                .help(newestFirst ? "Newest albums first. Click for oldest first." : "Oldest albums first. Click for newest first.")
            Button { Task { library.playIds(await library.artistSongIds(name), row: 0) } } label: { Label("Play", systemImage: "play.fill").padding(.horizontal, 12).padding(.vertical, 6) }
                .buttonStyle(.plain).foregroundStyle(Color.onAmber).background(Capsule().fill(Color.amberFill))
            Button { Task { library.playIds(await library.artistSongIds(name).shuffled(), row: 0) } } label: { Label("Shuffle", systemImage: "shuffle").padding(.horizontal, 12).padding(.vertical, 6) }
                .buttonStyle(.plain).foregroundStyle(Color.amberText).background(Capsule().fill(Color.primary.opacity(0.12)))
            Menu {
                Button("Edit Artist Tags…") { Task { let ids = await library.artistSongIds(name); await library.tagEditor.open(ids: ids) } }
                Button("Look Up Online…") { Task { library.lookUp(await library.artistSongIds(name)) } }
                Button("Find Cover Art…") { Task { library.findCoverArt(await library.artistSongIds(name)) } }
                Divider()
                Button("Play Next") { Task { library.playNext(await library.artistSongIds(name)) } }
                Button("Add to Queue") { Task { library.addToQueue(await library.artistSongIds(name)) } }
            } label: { Image(systemName: "ellipsis").frame(width: 30, height: 24) }
                .menuStyle(.button).menuIndicator(.hidden).fixedSize().help("More")
            HeartButton(on: favorite) { library.setArtistFavorite(name, !favorite) }.font(.title3)
        }
    }
}
