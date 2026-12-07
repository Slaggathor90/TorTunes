import SwiftUI

/// The main window: the sidebar with the Library pages, and the open page.
struct ContentView: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var library = library
        @Bindable var importer = library.importer
        @Bindable var tagEditor = library.tagEditor
        NavigationSplitView {
            List(library.sidebar, selection: $library.page) { item in
                Label(item.title, systemImage: Self.symbol(for: item.tag)).tag(item.tag)
            }
            .safeAreaInset(edge: .bottom, spacing: 0) { ImportCard() }
            .navigationSplitViewColumnWidth(min: 170, ideal: 200, max: 280)
        } detail: {
            Group {
                switch library.page {
                case "albums": AlbumsView()
                case "songs": SongsView()
                case "artists", "genres": GroupsView()
                default: PageSoon(title: library.sidebar.first { $0.tag == library.page }?.title ?? "")
                }
            }
            .searchable(text: $library.searchText, placement: .toolbar, prompt: "Search")
            .safeAreaInset(edge: .bottom, spacing: 0) { PlayerBar() }
        }
        .frame(minWidth: 800, minHeight: 500)
        .sheet(isPresented: $importer.showing) { ImportSheet() }
        .sheet(isPresented: $tagEditor.showing) { TagEditorSheet() }
        .overlay(alignment: .bottom) { NoticeBar() }
        .toolbar {
            ToolbarItem { Button("Import…", systemImage: "square.and.arrow.down") { library.importer.begin() }.disabled(library.importer.running) }
        }
    }

    private static func symbol(for tag: String) -> String {
        switch tag {
        case "recent": "clock"
        case "played": "play.circle"
        case "mostplayed": "chart.bar"
        case "favorites": "heart"
        case "albums": "square.stack"
        case "artists": "music.mic"
        case "genres": "guitars"
        case "songs": "music.note"
        default: "music.note.list"
        }
    }
}

/// Pages that are not built yet say so instead of staying empty.
private struct PageSoon: View {
    let title: String
    var body: some View {
        ContentUnavailableView(title, systemImage: "hammer", description: Text("This page is not built in the Mac app yet."))
    }
}

/// Artists and Genres: names on the left; the albums of the chosen name on the right (all of them until one is chosen).
private struct GroupsView: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var library = library
        HSplitView {
            List(selection: $library.selectedGroup) {
                ForEach(library.groups) { g in
                    VStack(alignment: .leading) {
                        Text(g.name)
                        Text("\(g.albums) \(g.albums == 1 ? "album" : "albums") · \(g.songs) \(g.songs == 1 ? "song" : "songs")").font(.caption).foregroundStyle(.secondary)
                    }
                    .tag(g.name)
                }
            }
            .frame(minWidth: 200, idealWidth: 240, maxWidth: 340)
            AlbumsView()
        }
    }
}
