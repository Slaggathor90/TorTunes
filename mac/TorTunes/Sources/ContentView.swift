import SwiftUI

/// The main window: the sidebar with the Library pages, and the open page.
struct ContentView: View {
    @Environment(LibraryModel.self) private var library
    @State private var renaming: PlaylistRow?
    @State private var renameText = ""
    @State private var deleting: PlaylistRow?
    @State private var newName = ""
    @FocusState private var searching: Bool
    @State private var fullScreen = false
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        @Bindable var library = library
        @Bindable var importer = library.importer
        @Bindable var tagEditor = library.tagEditor
        @Bindable var albumTags = library.albumTags
        // The standard Mac layout, as in Music and Xcode: the system sidebar on the left (it folds with the toolbar button), the page on the right.
        NavigationSplitView {
            SidebarList(renaming: $renaming, renameText: $renameText, deleting: $deleting)
                .safeAreaInset(edge: .bottom, spacing: 0) { ImportCard() }
                .navigationSplitViewColumnWidth(min: 190, ideal: 220, max: 280)
        } detail: {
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
            .safeAreaInset(edge: .bottom, spacing: 0) { VStack(spacing: 0) { Divider(); PlayerBar() } }
        }
        .background {
            ZStack {
                Color(nsColor: .windowBackgroundColor)
                if let t = library.playingTint {
                    let c = scheme == .dark ? t.dark : t.light
                    if c.count == 3 {
                        LinearGradient(colors: [Color(red: Double(c[0]) / 255, green: Double(c[1]) / 255, blue: Double(c[2]) / 255).opacity(scheme == .dark ? 0.9 : 0.5), .clear], startPoint: .top, endPoint: .bottom)
                    }
                }
            }
            .animation(.easeInOut(duration: 0.8), value: library.playingTint?.dark)
            .ignoresSafeArea()
        }
        // Full screen with the big cover view open: the toolbar goes away so the cover gets the whole screen (Windows: maximized).
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didEnterFullScreenNotification)) { _ in fullScreen = true }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didExitFullScreenNotification)) { _ in fullScreen = false }
        .toolbar(fullScreen && library.showNowPlaying ? .hidden : .automatic, for: .windowToolbar)
        .tint(Color.amberFill) // the app's accent is amber (DESIGN.md), not the system blue
        .overlay { if let choice = library.libraryChoice { LibraryChooserView(state: choice) } } // no library to show yet: New / Open / Locate
        .frame(minWidth: 800, minHeight: 500)
        .sheet(isPresented: $importer.showing) { ImportSheet() }
        .sheet(isPresented: $tagEditor.showing) { TagEditorSheet() }
        .sheet(isPresented: $albumTags.showing) { AlbumTagsSheet() }
        .sheet(item: $library.deleteRequest) { DeleteSheet(request: $0) }
        .sheet(item: $library.syncPreview) { SyncPreviewSheet(preview: $0) }
        .sheet(item: $library.lookup) { LookupSheet(request: $0) }
        .sheet(item: $library.coverSearch) { CoverSearchSheet(request: $0) }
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
            ToolbarItem(placement: .principal) {
                HStack(spacing: 6) {
                    TextField("Search (⌘F)", text: $library.searchText).textFieldStyle(.plain).focused($searching)
                        .onSubmit { }
                    if library.searchText.isEmpty { Image(systemName: "magnifyingglass").foregroundStyle(.secondary) }
                    else { Button("Clear", systemImage: "xmark.circle.fill") { library.searchText = "" }.labelStyle(.iconOnly).buttonStyle(.plain).foregroundStyle(.secondary) }
                }
                .padding(.horizontal, 10).frame(width: 340, height: 26)
                .background(RoundedRectangle(cornerRadius: 6).fill(.quaternary.opacity(0.6)))
                .background(Button("") { searching = true }.keyboardShortcut("f", modifiers: .command).opacity(0))
            }
            .noGlass() // no system capsule around my own search box
            // One glass panel: the library numbers and the Import button; it resizes with the text.
            ToolbarItem {
                HStack(spacing: 10) {
                    Text(library.statusText).font(.caption).foregroundStyle(.secondary).lineLimit(1).fixedSize().frame(height: 28)
                    Button { library.importer.begin() } label: { Image(systemName: "square.and.arrow.down").font(.system(size: 15)).frame(width: 30, height: 28) }
                        .buttonStyle(.plain).help("Import…").disabled(library.importer.running)
                }
                .padding(.leading, 10).padding(.trailing, 2)
            }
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

/// The sidebar: Library pages, Playlists and Devices; each heading folds, like Windows.
struct SidebarList: View {
    @Environment(LibraryModel.self) private var library
    @Binding var renaming: PlaylistRow?
    @Binding var renameText: String
    @Binding var deleting: PlaylistRow?

    private func heading(_ title: String, @ViewBuilder trailing: () -> some View = { EmptyView() }) -> some View {
        HStack(spacing: 6) { Text(title); Spacer(); trailing().padding(.trailing, 10) }
    }
    private func plus(_ help: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: "plus") }.buttonStyle(.plain).help(help)
    }

    var body: some View {
        @Bindable var library = library
        List(selection: $library.page) {
            Section {
                ForEach(library.sidebar) { item in Label(item.title, systemImage: ContentView.symbol(for: item.tag)).tag(item.tag) }
            } header: { heading("Library") { plus("Import to Library…") { library.importer.begin() } } }
            Section {
                ForEach(library.playlists) { p in
                    Label(p.name, systemImage: "music.note.list").tag(p.tag)
                        .dropDestination(for: String.self) { items, _ in
                            Task { let ids = await library.songIds(fromDrop: items); if !ids.isEmpty { await library.addToPlaylist(p.id, ids: ids) } }
                            return true
                        }
                        .contextMenu {
                            Button("Play") { library.playPlaylist(p.id) }
                            Button("Rename…") { renaming = p; renameText = p.name }
                            Button("Export as M3U8…") { library.exportPlaylist(p) }
                            Button("Delete", role: .destructive) { deleting = p }
                        }
                }
                Button { library.importPlaylist() } label: { Label("Import .m3u8…", systemImage: "square.and.arrow.down.on.square") }.buttonStyle(.plain).foregroundStyle(.secondary)
            } header: { heading("Playlists") { plus("New playlist") { library.newPlaylist = NewPlaylistRequest(ids: []) } } }
                .dropDestination(for: String.self) { items, _ in
                    Task { let ids = await library.songIds(fromDrop: items); if !ids.isEmpty { library.newPlaylist = NewPlaylistRequest(ids: ids) } }
                    return true
                }
            Section {
                ForEach(library.devices) { d in
                    Label { Text(d.name) } icon: { Image(systemName: "sdcard").foregroundStyle(d.connected ? Color.amberFill : .secondary) }
                        .tag(d.tag).help(d.connected ? "Connected" : d.chosen ? "Not connected" : d.where)
                }
                Button { library.addDevice() } label: { Label("Add sync preset…", systemImage: "plus") }.buttonStyle(.plain).foregroundStyle(.secondary)
            } header: {
                heading("Devices") {
                    Button { Task { await library.loadDevices() } } label: { Image(systemName: "arrow.clockwise") }.buttonStyle(.plain).help("Check which devices are connected")
                }
            }
            Section { Label("Settings", systemImage: "gearshape").tag("settings") }
        }
        .listStyle(.sidebar)
        .scrollDisabled(true)
    }
}

extension ToolbarContent {
    /// macOS 26 draws a glass capsule around each toolbar item; this one item goes without it (older systems have none).
    @ToolbarContentBuilder func noGlass() -> some ToolbarContent {
        if #available(macOS 26.0, *) { self.sharedBackgroundVisibility(.hidden) } else { self }
    }
}
