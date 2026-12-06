import SwiftUI

struct AlbumsView: View {
    @Environment(LibraryModel.self) private var library
    private let columns = [GridItem(.adaptive(minimum: 160, maximum: 220), spacing: 20, alignment: .top)]

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 4) {
                Text("Albums")
                    .font(.system(size: 40, weight: .bold))
                    .tracking(-0.8) // -0.02 em (DESIGN.md)
                    .lineLimit(1)
                Text(library.statusText)
                    .foregroundStyle(.secondary)
                    .padding(.bottom, 16)

                if library.albums.isEmpty && !library.scanning {
                    ContentUnavailableView("No albums yet", systemImage: "music.note.list",
                                           description: Text("Choose a music folder with Add Folder."))
                        .padding(.top, 60)
                } else {
                    LazyVGrid(columns: columns, spacing: 24) {
                        ForEach(library.albums) { AlbumTile(album: $0) }
                    }
                }
            }
            .padding(24)
            .frame(maxWidth: .infinity, alignment: .leading)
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

private struct AlbumTile: View {
    @Environment(LibraryModel.self) private var library
    let album: Album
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

            Text(album.title).fontWeight(.semibold).lineLimit(1)
            Text(album.artist).foregroundStyle(.secondary).lineLimit(1)
        }
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { library.playAlbum(album) }
        .task(id: album.key) { cover = await library.cover(for: album) } // only tiles on screen ask; scrolling away cancels
    }
}
