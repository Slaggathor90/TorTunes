import SwiftUI

/// The main window: the sidebar with the Library pages, and the open page.
struct ContentView: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var library = library
        @Bindable var importer = library.importer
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
                default: PageSoon(title: library.sidebar.first { $0.tag == library.page }?.title ?? "")
                }
            }
            .searchable(text: $library.searchText, placement: .toolbar, prompt: "Search")
            .safeAreaInset(edge: .bottom, spacing: 0) { PlayerBar() }
        }
        .frame(minWidth: 800, minHeight: 500)
        .sheet(isPresented: $importer.showing) { ImportSheet() }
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
