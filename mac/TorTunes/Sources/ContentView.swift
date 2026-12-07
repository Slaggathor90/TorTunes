import SwiftUI

/// The main window: the sidebar with the Library pages, and the open page.
struct ContentView: View {
    @Environment(LibraryModel.self) private var library
    @State private var renaming: PlaylistRow?
    @State private var renameText = ""
    @State private var deleting: PlaylistRow?
    @State private var newName = ""

    var body: some View {
        @Bindable var library = library
        @Bindable var importer = library.importer
        @Bindable var tagEditor = library.tagEditor
        // One window, no floating panels: the sidebar is part of it (and folds away), the player bar spans the bottom.
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                if library.showSidebar {
                    VStack(spacing: 0) {
                        SidebarList(renaming: $renaming, renameText: $renameText, deleting: $deleting)
                        ImportCard()
                    }
                    .frame(width: 220)
                    .background(Color(nsColor: .windowBackgroundColor))
                    Divider()
                }
                Group {
                    switch library.page {
                    case "albums": AlbumsView()
                    case "songs": SongsView()
                    case "artists", "genres": GroupsView()
                    case "settings": SettingsView()
                    case _ where library.currentDevice != nil: DeviceView(device: library.currentDevice!)
                    case "favorites": FavoritesPage()
                    case "played": SongListPage(title: "Recently Played", empty: "Songs you play show up here.")
                    case "mostplayed": SongListPage(title: "Most Played", empty: "Songs you play often show up here.")
                    case "recent": RecentView()
                    default:
                        if let p = library.currentPlaylist { PlaylistView(playlist: p) } else { PageSoon(title: library.sidebar.first { $0.tag == library.page }?.title ?? "") }
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                .searchable(text: $library.searchText, placement: .toolbar, prompt: "Search")
            }
            .frame(maxHeight: .infinity)
            Divider()
            PlayerBar()
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .tint(Color.amberFill) // the app's accent is amber (DESIGN.md), not the system blue
        .frame(minWidth: 800, minHeight: 500)
        .sheet(isPresented: $importer.showing) { ImportSheet() }
        .sheet(isPresented: $tagEditor.showing) { TagEditorSheet() }
        .sheet(item: $library.deleteRequest) { DeleteSheet(request: $0) }
        .overlay { if library.showNowPlaying, library.player.track != nil { NowPlayingView().transition(.opacity) } }
        .overlay(alignment: .bottom) { NoticeBar() }
        .alert("New Playlist", isPresented: Binding(get: { library.newPlaylist != nil }, set: { if !$0 { library.newPlaylist = nil } })) {
            TextField("Name", text: $newName)
            Button("Create") { let ids = library.newPlaylist?.ids ?? []; let n = newName; newName = ""; library.newPlaylist = nil; Task { await library.createPlaylist(named: n, with: ids) } }
            Button("Cancel", role: .cancel) { newName = "" }
        }
        .alert("Rename Playlist", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } })) {
            TextField("Name", text: $renameText)
            Button("Rename") { if let p = renaming { let n = renameText; Task { await library.renamePlaylist(p.id, to: n) } }; renaming = nil }
            Button("Cancel", role: .cancel) {}
        }
        .alert("Delete Playlist?", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } })) {
            Button("Delete", role: .destructive) { if let p = deleting { Task { await library.deletePlaylist(p.id) } }; deleting = nil }
            Button("Cancel", role: .cancel) {}
        } message: { Text("\"\(deleting?.name ?? "")\" is deleted. The songs stay in your library.") }
        .alert(library.duplicateQuestion?.title ?? "", isPresented: Binding(get: { library.duplicateQuestion != nil }, set: { if !$0 { library.duplicateQuestion = nil } })) {
            Button("Add Again") { if let q = library.duplicateQuestion { Task { await library.addToPlaylist(q.playlist, ids: q.ids, allowDuplicates: true) } }; library.duplicateQuestion = nil }
            Button("Skip", role: .cancel) { library.duplicateQuestion = nil }
        } message: { Text(library.duplicateQuestion?.message ?? "") }
        .toolbar {
            ToolbarItem(placement: .navigation) {
                Button("Sidebar", systemImage: "sidebar.left") { withAnimation(.snappy(duration: 0.2)) { library.showSidebar.toggle() } }
                    .keyboardShortcut("s", modifiers: [.command, .control]).help("Show or hide the sidebar")
            }
            ToolbarItem { Button("Import…", systemImage: "square.and.arrow.down") { library.importer.begin() }.disabled(library.importer.running) }
        }
    }

    static func symbol(for tag: String) -> String {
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
            VStack(spacing: 0) {
                HStack {
                    Text(library.page == "genres" ? "Genres" : "Artists").font(.title2.bold())
                    Spacer()
                    SortButton(page: library.page)
                }
                .padding(.horizontal, 12).padding(.vertical, 10)
            List(selection: $library.selectedGroup) {
                ForEach(library.groups) { g in
                    VStack(alignment: .leading) {
                        Text(g.name)
                        Text("\(g.albums) \(g.albums == 1 ? "album" : "albums") · \(g.songs) \(g.songs == 1 ? "song" : "songs")").font(.caption).foregroundStyle(.secondary)
                    }
                    .tag(g.name)
                    .draggable(library.page == "artists" ? DragItem.artist(g.name) : "")
                }
            }
            }
            .frame(minWidth: 220, idealWidth: 260, maxWidth: 340)
            AlbumsView(embeddedTitle: library.selectedGroup ?? (library.page == "genres" ? "All Genres" : "All Artists"))
        }
    }
}

/// The sidebar: Library pages, then Playlists.
struct SidebarList: View {
    @Environment(LibraryModel.self) private var library
    @Binding var renaming: PlaylistRow?
    @Binding var renameText: String
    @Binding var deleting: PlaylistRow?

    var body: some View {
        @Bindable var library = library
        List(selection: $library.page) {
            Section {
                ForEach(library.sidebar) { item in Label(item.title, systemImage: ContentView.symbol(for: item.tag)).tag(item.tag) }
            } header: {
                HStack { Text("Library"); Spacer(); Button { library.chooseFolder() } label: { Image(systemName: "plus") }.buttonStyle(.plain).help("Add a library folder") }
            }
            Section("Playlists") {
                ForEach(library.playlists) { p in
                    Label(p.name, systemImage: "music.note.list").tag(p.tag)
                        .dropDestination(for: String.self) { items, _ in
                            Task { let ids = await library.songIds(fromDrop: items); if !ids.isEmpty { await library.addToPlaylist(p.id, ids: ids) } }
                            return true
                        }
                        .contextMenu {
                            Button("Play") { library.playPlaylist(p.id) }
                            Button("Rename…") { renaming = p; renameText = p.name }
                            Button("Delete", role: .destructive) { deleting = p }
                        }
                }
                Button { library.newPlaylist = NewPlaylistRequest(ids: []) } label: { Label("New Playlist", systemImage: "plus") }.buttonStyle(.plain).foregroundStyle(.secondary)
                    .dropDestination(for: String.self) { items, _ in
                        Task { let ids = await library.songIds(fromDrop: items); if !ids.isEmpty { library.newPlaylist = NewPlaylistRequest(ids: ids) } }
                        return true
                    }
            }
            if !library.devices.isEmpty {
                Section("Devices") {
                    ForEach(library.devices) { d in
                        Label { Text(d.name) } icon: { Image(systemName: "sdcard").foregroundStyle(d.connected ? Color.amberFill : .secondary) }
                            .tag(d.tag).help(d.connected ? "Connected" : d.chosen ? "Not connected" : d.where)
                    }
                }
            }
            Section { Label("Settings", systemImage: "gearshape").tag("settings") }
        }
        .listStyle(.sidebar)
        .scrollContentBackground(.hidden)
    }
}
