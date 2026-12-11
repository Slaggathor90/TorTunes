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
            favoriteAlbums = (try? await host.call("favorites.albums", ["query": searchText], as: [Album].self)) ?? []
            favoriteArtists = (try? await host.call("favorites.artists", ["query": searchText], as: [GroupRow].self)) ?? []
        case "played", "mostplayed":
            let rows = (try? await host.call("history.songs", ["kind": page == "played" ? "played" : "most", "query": searchText], as: [PlayedSong].self)) ?? []
            pageSongs = rows.map(\.song); pagePlays = rows.map(\.plays)
        case "recent":
            recentSections = (try? await host.call("library.recent", ["query": searchText], as: [RecentSection].self)) ?? []
        default: break
        }
    }

    func setFavoritesView(_ view: String) {
        favoritesView = view
        Task { _ = try? await host.call("ui.set", ["favoritesView": view], as: Ignored.self) }
    }

    func setArtistFavorite(_ name: String, _ on: Bool) { Task { _ = try? await host.call("favorites.setArtist", ["name": name, "favorite": on], as: Ignored.self) } }

    func artistSongIds(_ name: String) async -> [Int] { (try? await host.call("artist.songs", ["name": name], as: [Int].self)) ?? [] }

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

/// Recently Played and Most Played: a plain list of songs with its own heading. Double-click plays from there.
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
            SongRows(title: title, empty: empty)
        }
    }
}

struct SongRows: View {
    @Environment(LibraryModel.self) private var library
    let title: String
    let empty: String
    @State private var selection = Set<Int>()

    /// The clicked row, or every selected row when the click is inside the selection.
    private func idsFor(_ row: Int) -> [Int] {
        let songs = library.pageSongs
        let rows = selection.contains(row) ? selection.sorted() : [row]
        return rows.compactMap { songs.indices.contains($0) ? songs[$0].id : nil }
    }

    var body: some View {
        if library.pageSongs.isEmpty {
            ContentUnavailableView(title, systemImage: "music.note", description: Text(empty))
        } else {
            List(selection: $selection) {
                ForEach(Array(library.pageSongs.enumerated()), id: \.offset) { row, song in
                    HStack(spacing: 12) {
                        HeartButton(on: song.favorite) { library.setFavorite([song.id], !song.favorite) }
                        HStack(spacing: 6) {
                            if song.id == library.player.track?.id { PlayingBars(animating: library.player.playing) }
                            Text(song.title).fontWeight(.medium)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        Text(song.artist).frame(maxWidth: .infinity, alignment: .leading)
                        Text(song.album).frame(maxWidth: .infinity, alignment: .leading)
                        if library.page == "mostplayed", row < library.pagePlays.count { Text("\(library.pagePlays[row]) plays").foregroundStyle(.secondary).frame(width: 70, alignment: .trailing) }
                        Text(String(format: "%d:%02d", song.durationMs / 60000, song.durationMs / 1000 % 60)).frame(width: 60, alignment: .trailing)
                    }
                    .lineLimit(1).frame(height: 24).padding(.horizontal, 12).contentShape(Rectangle())
                    .onTapGesture(count: 2) { library.playIds(library.pageSongs.map(\.id), row: row) }
                    .tag(row)
                    .draggable(DragItem.songs(idsFor(row)))
                    .contextMenu {
                        SongMenuItems(ids: idsFor(row), allFavorite: song.favorite, featured: song.featured ? 1 : 0,
                                      play: { library.playIds(library.pageSongs.map(\.id), row: row) })
                    }
                }
            }
            .listStyle(.plain)
        }
    }
}

/// Favorites: hearted songs, albums or artists, switched at the top (remembered, as on Windows).
struct FavoritesPage: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        let view = library.favoritesView
        let count = view == "albums" ? library.favoriteAlbums.count : view == "artists" ? library.favoriteArtists.count : library.pageSongs.count
        VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .bottom) {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Favorites").font(.system(size: 40, weight: .bold)).tracking(-0.8).lineLimit(1)
                    Text("\(count) \(view == "albums" ? (count == 1 ? "album" : "albums") : view == "artists" ? (count == 1 ? "artist" : "artists") : (count == 1 ? "song" : "songs"))").foregroundStyle(.secondary)
                }
                Spacer()
                Picker("Show", selection: Binding(get: { library.favoritesView }, set: { library.setFavoritesView($0) })) {
                    Text("Songs").tag("songs"); Text("Albums").tag("albums"); Text("Artists").tag("artists")
                }
                .pickerStyle(.segmented).labelsHidden().frame(width: 240)
            }
            .padding([.horizontal, .top], 24).padding(.bottom, 12)
            switch view {
            case "albums":
                if library.favoriteAlbums.isEmpty { empty("No favorite albums yet", "Click the heart next to an album's Play and Shuffle buttons.") }
                else { ScrollView { LazyVStack(spacing: 16) { ForEach(library.favoriteAlbums) { AlbumCard(album: $0) } }.padding(.horizontal, 24).padding(.bottom, 24) } }
            case "artists":
                if library.favoriteArtists.isEmpty { empty("No favorite artists yet", "Click the heart at the top of an artist on the Artists page.") }
                else { artistRows }
            default:
                SongRows(title: "No favorite songs yet", empty: "Click the heart next to a song to add it.")
            }
        }
    }

    private func empty(_ title: String, _ hint: String) -> some View { ContentUnavailableView(title, systemImage: "heart", description: Text(hint)) }

    private var artistRows: some View {
        List(library.favoriteArtists) { artist in
            HStack(spacing: 12) {
                VStack(alignment: .leading) {
                    Text(artist.name).fontWeight(.semibold)
                    Text("\(artist.albums) \(artist.albums == 1 ? "album" : "albums") · \(artist.songs) \(artist.songs == 1 ? "song" : "songs")").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Button("Play", systemImage: "play.fill") { library.playIds(artist.ids ?? [], row: 0) }
                Button("Shuffle", systemImage: "shuffle") { library.playIds((artist.ids ?? []).shuffled(), row: 0) }
                HeartButton(on: true) { library.setArtistFavorite(artist.name, false) }
            }
            .padding(.horizontal, 12).contentShape(Rectangle())
            .onTapGesture { library.page = "artists"; library.selectedGroup = artist.name }
        }
        .listStyle(.plain)
    }
}

/// Recently Added: the newest albums under Today / Yesterday / This Week / This Month / month headings.
struct RecentView: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        GeometryReader { geo in
            AlbumGridScroll(sections: { library.recentSections.map(\.albums) }) {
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
