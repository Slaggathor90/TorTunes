import SwiftUI

struct PlayedSong: Decodable, Sendable { let song: Song; let plays: Int }
struct RecentSection: Decodable, Identifiable, Sendable { let title: String; let albums: [Album]; var id: String { title } }

extension LibraryModel {
    /// The page's own list: Favorites, Recently Played, Most Played (songs) or Recently Added (albums by date).
    func loadBrowsePage() async {
        switch page {
        case "favorites":
            pageSongs = (try? await host.call("favorites.songs", ["query": searchText], as: [Song].self)) ?? []
            pagePlays = []
        case "played", "mostplayed":
            let rows = (try? await host.call("history.songs", ["kind": page == "played" ? "played" : "most", "query": searchText], as: [PlayedSong].self)) ?? []
            pageSongs = rows.map(\.song); pagePlays = rows.map(\.plays)
        case "recent":
            recentSections = (try? await host.call("library.recent", ["query": searchText], as: [RecentSection].self)) ?? []
        default: break
        }
    }

    func setFavorite(_ ids: [Int], _ on: Bool) { Task { _ = try? await host.call("favorites.set", ["ids": ids, "favorite": on], as: Ignored.self) } }

    func playIds(_ ids: [Int], row: Int) { Task { await tell("player.playIds", ["ids": ids, "row": row]) } }
}

/// A heart that fills when the song is a favorite; click to toggle.
struct HeartButton: View {
    let on: Bool
    let toggle: () -> Void
    var body: some View {
        Button(action: toggle) { Image(systemName: on ? "heart.fill" : "heart").foregroundStyle(on ? Color.amberFill : Color.secondary.opacity(0.5)) }
            .buttonStyle(.plain)
            .help(on ? "Remove from Favorites" : "Add to Favorites")
    }
}

/// Favorites, Recently Played and Most Played: a plain list of songs with its own heading. Double-click plays from there.
struct SongListPage: View {
    @Environment(LibraryModel.self) private var library
    let title: String
    let empty: String

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(.system(size: 40, weight: .bold)).tracking(-0.8).lineLimit(1)
                Text("\(library.pageSongs.count) \(library.pageSongs.count == 1 ? "song" : "songs")").foregroundStyle(.secondary)
            }
            .padding([.horizontal, .top], 24).padding(.bottom, 12)
            if library.pageSongs.isEmpty {
                ContentUnavailableView(title, systemImage: "music.note", description: Text(empty))
            } else {
                List {
                    ForEach(Array(library.pageSongs.enumerated()), id: \.offset) { row, song in
                        HStack(spacing: 12) {
                            HeartButton(on: song.favorite) { library.setFavorite([song.id], !song.favorite) }
                            HStack(spacing: 6) {
                                if song.id == library.player.track?.id { PlayingBars(animating: library.player.playing) }
                                Text(song.title).fontWeight(.semibold)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)
                            Text(song.artist).frame(maxWidth: .infinity, alignment: .leading)
                            Text(song.album).frame(maxWidth: .infinity, alignment: .leading)
                            if library.page == "mostplayed", row < library.pagePlays.count { Text("\(library.pagePlays[row]) plays").foregroundStyle(.secondary).frame(width: 70, alignment: .trailing) }
                            Text(String(format: "%d:%02d", song.durationMs / 60000, song.durationMs / 1000 % 60)).frame(width: 60, alignment: .trailing)
                        }
                        .lineLimit(1).frame(height: 24).contentShape(Rectangle())
                        .onTapGesture(count: 2) { library.playIds(library.pageSongs.map(\.id), row: row) }
                        .contextMenu {
                            Button("Play") { library.playIds(library.pageSongs.map(\.id), row: row) }
                            Button("Get Info…") { Task { await library.tagEditor.open(ids: [song.id]) } }
                            AddToPlaylistMenu { [song.id] }
                        }
                    }
                }
                .listStyle(.plain)
            }
        }
    }
}

/// Recently Added: the newest albums under Today / Yesterday / This Week / This Month / month headings.
struct RecentView: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        GeometryReader { geo in
            ScrollView {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Recently Added").font(.system(size: 40, weight: .bold)).tracking(-0.8).lineLimit(1)
                    if library.recentSections.isEmpty {
                        ContentUnavailableView("Nothing added yet", systemImage: "clock").padding(.top, 60)
                    }
                    ForEach(library.recentSections) { section in
                        Text(section.title).font(.title3.bold()).padding(.top, 16).padding(.bottom, 8)
                        AlbumGrid(albums: section.albums, width: geo.size.width - 48)
                    }
                }
                .padding(24).frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }
}
