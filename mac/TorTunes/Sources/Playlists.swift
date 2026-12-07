import SwiftUI

struct PlaylistRow: Decodable, Identifiable, Hashable, Sendable {
    let id: Int
    let name: String
    let count: Int
    var tag: String { "pl:\(id)" }
}

struct AddResult: Decodable, Sendable {
    let added: Int
    let duplicates: Int
    let notice: String
    let askTitle: String
    let askMessage: String
}

/// Songs the person is adding to a playlist where some are already in it: asks "add again or skip?" (wording from the shared rules).
struct DuplicateQuestion: Identifiable {
    let id = UUID()
    let playlist: Int
    let ids: [Int]
    let title: String
    let message: String
}

extension LibraryModel {
    func loadPlaylists() async {
        playlists = (try? await host.call("playlist.list", as: [PlaylistRow].self)) ?? []
        if let current = currentPlaylist { await loadPlaylistSongs(current.id) } else { playlistSongs = [] }
    }

    var currentPlaylist: PlaylistRow? { playlists.first { $0.tag == page } }

    func loadPlaylistSongs(_ id: Int) async {
        playlistSongs = (try? await host.call("playlist.songs", ["id": id], as: [Song].self)) ?? []
    }

    func createPlaylist(named name: String, with ids: [Int] = []) async {
        do { let made = try await host.call("playlist.create", ["name": name, "ids": ids], as: PlaylistRow.self); await loadPlaylists(); page = made.tag }
        catch { problem = error.localizedDescription }
    }

    func renamePlaylist(_ id: Int, to name: String) async {
        do { _ = try await host.call("playlist.rename", ["id": id, "name": name], as: Ignored.self) } catch { problem = error.localizedDescription }
    }

    func deletePlaylist(_ id: Int) async {
        let wasOpen = currentPlaylist?.id == id
        _ = try? await host.call("playlist.delete", ["id": id], as: Ignored.self)
        if wasOpen { page = "albums" }
        await loadPlaylists()
    }

    func addToPlaylist(_ id: Int, ids: [Int], allowDuplicates: Bool = false) async {
        guard let r = try? await host.call("playlist.add", ["id": id, "ids": ids, "allowDuplicates": allowDuplicates], as: AddResult.self) else { return }
        if r.duplicates > 0 { duplicateQuestion = DuplicateQuestion(playlist: id, ids: ids, title: r.askTitle, message: r.askMessage) }
        else { notice = Notice(kind: "info", message: r.notice, canUndo: false) }
    }

    func removeFromPlaylist(_ id: Int, row: Int) async {
        _ = try? await host.call("playlist.removeAt", ["id": id, "row": row], as: Ignored.self)
    }

    func playPlaylist(_ id: Int, row: Int = 0, shuffle: Bool = false) { Task { await tell("player.playPlaylist", ["id": id, "row": row, "shuffle": shuffle]) } }
}

/// One playlist: its songs in order. Double-click plays from there; right-click removes.
struct PlaylistView: View {
    @Environment(LibraryModel.self) private var library
    let playlist: PlaylistRow

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 8) {
                Text(playlist.name).font(.system(size: 40, weight: .bold)).tracking(-0.8).lineLimit(1)
                Text("\(library.playlistSongs.count) \(library.playlistSongs.count == 1 ? "song" : "songs")").foregroundStyle(.secondary)
                HStack {
                    Button { library.playPlaylist(playlist.id) } label: { Label("Play", systemImage: "play.fill") }
                        .buttonStyle(.borderedProminent).tint(Color.amberFill).foregroundStyle(Color.onAmber)
                    Button { library.playPlaylist(playlist.id, shuffle: true) } label: { Label("Shuffle", systemImage: "shuffle") }
                }
                .controlSize(.large).disabled(library.playlistSongs.isEmpty)
            }
            .padding([.horizontal, .top], 24).padding(.bottom, 12)
            .dropDestination(for: String.self) { items, _ in
                Task { let ids = await library.songIds(fromDrop: items); if !ids.isEmpty { await library.addToPlaylist(playlist.id, ids: ids) } }
                return true
            }
            if library.playlistSongs.isEmpty {
                ContentUnavailableView("Empty playlist", systemImage: "music.note.list", description: Text("Drag songs or albums here, or right-click songs and choose Add to Playlist."))
            } else {
                List {
                    ForEach(Array(library.playlistSongs.enumerated()), id: \.offset) { row, song in
                        HStack(spacing: 12) {
                            HStack(spacing: 6) {
                                if song.id == library.player.track?.id { PlayingBars(animating: library.player.playing) }
                                Text(song.title).fontWeight(.semibold)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)
                            Text(song.artist).frame(maxWidth: .infinity, alignment: .leading)
                            Text(song.album).frame(maxWidth: .infinity, alignment: .leading)
                            Text(String(format: "%d:%02d", song.durationMs / 60000, song.durationMs / 1000 % 60)).frame(width: 60, alignment: .trailing)
                        }
                        .lineLimit(1).frame(height: 24).contentShape(Rectangle())
                        .onTapGesture(count: 2) { library.playPlaylist(playlist.id, row: row) }
                        .draggable(DragItem.songs([song.id]))
                        .contextMenu {
                            SongMenuItems(ids: [song.id], allFavorite: song.favorite, featured: song.featured ? 1 : 0, play: { library.playPlaylist(playlist.id, row: row) })
                            Divider()
                            Button("Remove from Playlist") { Task { await library.removeFromPlaylist(playlist.id, row: row) } }
                        }
                    }
                }
                .listStyle(.plain)
            }
        }
    }
}

/// The "Add to Playlist" submenu for songs.
struct AddToPlaylistMenu: View {
    @Environment(LibraryModel.self) private var library
    let ids: () -> [Int]
    var body: some View {
        Menu("Add to Playlist") {
            Button("New Playlist…") { library.newPlaylist = NewPlaylistRequest(ids: ids()) }
            if !library.playlists.isEmpty { Divider() }
            ForEach(library.playlists) { p in Button(p.name) { let list = ids(); Task { await library.addToPlaylist(p.id, ids: list) } } }
        }
    }
}

struct NewPlaylistRequest: Identifiable { let id = UUID(); let ids: [Int] }
