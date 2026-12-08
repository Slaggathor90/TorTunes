import SwiftUI

/// The open album: opens under its row in the grid (DESIGN.md: tinted from the cover, corner 8, cover corner 4).
struct AlbumCard: View {
    @Environment(LibraryModel.self) private var library
    @Environment(\.colorScheme) private var scheme
    let album: Album
    var coverSize: CGFloat = 220 // the gallery shows it big
    @State private var detail: AlbumDetail?
    @State private var cover: NSImage?

    var body: some View {
        HStack(alignment: .top, spacing: 24) {
            coverView
            VStack(alignment: .leading, spacing: 6) {
                Text(album.title)
                    .font(.system(size: 26, weight: .bold))
                    .tracking(-0.26) // -0.01 em
                Text(album.artist).font(.system(size: 15)).foregroundStyle(Color.amberText)
                if let meta = detail?.meta { Text(meta).font(.caption).foregroundStyle(.secondary) }
                buttons.padding(.vertical, 8)
                songList
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(24)
        .background(RoundedRectangle(cornerRadius: 8).fill(fill))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(line, lineWidth: 1))
        .task(id: "\(album.key)|\(library.favoritesVersion)|\(library.coverVersion)") {
            detail = await library.albumDetail(album.key)
            cover = await library.cover(for: album, size: Int(coverSize * 2))
        }
    }

    private var coverView: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 4).fill(.quaternary)
            if let cover { Image(nsImage: cover).resizable().scaledToFill() }
            else { Image(systemName: "music.note").font(.system(size: 40)).foregroundStyle(.tertiary) }
        }
        .frame(width: coverSize, height: coverSize)
        .clipShape(RoundedRectangle(cornerRadius: 4))
        .draggable(DragItem.album(album.key))
        .dropDestination(for: URL.self) { urls, _ in library.dropCover(urls, onAlbum: album.key) }
    }

    private var buttons: some View {
        HStack(spacing: 10) {
            Button { library.playAlbum(album) } label: { Label("Play", systemImage: "play.fill").padding(.horizontal, 14).padding(.vertical, 7) }
                .buttonStyle(.plain).foregroundStyle(Color.onAmber).background(Capsule().fill(Color.amberFill))
            Button { library.playAlbum(album, shuffle: true) } label: { Label("Shuffle", systemImage: "shuffle").padding(.horizontal, 14).padding(.vertical, 7) }
                .buttonStyle(.plain).foregroundStyle(Color.amberText).background(Capsule().fill(Color.primary.opacity(0.12)))
            if let detail {
                Menu {
                    SongMenuItems(ids: detail.songs.map(\.id), allFavorite: detail.songs.allSatisfy(\.favorite), featured: detail.songs.filter(\.featured).count,
                                  fromAlbum: true, play: { library.playAlbum(album) })
                } label: { Image(systemName: "ellipsis").frame(width: 30, height: 24) }
                    .menuStyle(.button).menuIndicator(.hidden).fixedSize().help("More")
            }
            if let detail { HeartButton(on: detail.favorite) { library.setAlbumFavorite(album.key, !detail.favorite) }.font(.title3) }
        }
        .controlSize(.large)
    }

    /// More than 8 songs split into two columns, the first half on the left (as iTunes did).
    @ViewBuilder private var songList: some View {
        let songs = detail?.songs ?? []
        if songs.count > 8 {
            let half = (songs.count + 1) / 2
            HStack(alignment: .top, spacing: 24) {
                column(Array(songs.enumerated()).filter { $0.offset < half })
                column(Array(songs.enumerated()).filter { $0.offset >= half })
            }
        } else {
            column(Array(songs.enumerated()))
        }
    }

    private func column(_ rows: [(offset: Int, element: AlbumSong)]) -> some View {
        VStack(spacing: 0) {
            ForEach(rows, id: \.element.id) { index, song in
                let playing = song.id == library.player.track?.id
                HStack(spacing: 10) {
                    PlayingBars(animating: library.player.playing).opacity(playing ? 1 : 0).frame(width: 16)
                    Text(song.trackNo > 0 ? String(song.trackNo) : "").font(.caption).foregroundStyle(.secondary).frame(width: 24, alignment: .trailing)
                    Text(song.title).lineLimit(1).fontWeight(.semibold).foregroundStyle(playing ? Color.amberText : Color.primary)
                    Spacer(minLength: 8)
                    Text(Self.time(song.durationMs)).font(.caption).foregroundStyle(.secondary).monospacedDigit()
                    HeartButton(on: song.favorite) { library.setFavorite([song.id], !song.favorite) }.frame(width: 20)
                }
                .padding(.trailing, 4)
                .frame(height: 30)
                .background(playing ? Color.white.opacity(0.07) : Color.clear, in: RoundedRectangle(cornerRadius: 4))
                .contentShape(Rectangle())
                .onTapGesture(count: 2) { library.playAlbum(key: album.key, index: index) }
                .draggable(DragItem.songs([song.id]))
                .contextMenu { SongMenuItems(ids: [song.id], allFavorite: song.favorite, featured: song.featured ? 1 : 0, play: { library.playAlbum(key: album.key, index: index) }) }
            }
        }
        .frame(maxWidth: .infinity)
    }

    private var fill: Color {
        guard let tint = detail?.tint else { return Color(nsColor: .controlBackgroundColor) }
        return color(scheme == .dark ? tint.dark : tint.light)
    }

    private var line: Color {
        guard let tint = detail?.tint else { return Color(nsColor: .separatorColor) }
        return color(scheme == .dark ? tint.darkLine : tint.lightLine)
    }

    private func color(_ rgb: [Int]) -> Color {
        Color(red: Double(rgb[0]) / 255, green: Double(rgb[1]) / 255, blue: Double(rgb[2]) / 255)
    }

    private static func time(_ ms: Int) -> String {
        let s = ms / 1000
        return String(format: "%d:%02d", s / 60, s % 60)
    }
}

extension Color {
    /// Amber for text and icons (DESIGN.md): #E8A838 in dark, #9A5F00 in light (the fill amber is too pale to read on white).
    static let amberText = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(red: 0xE8 / 255, green: 0xA8 / 255, blue: 0x38 / 255, alpha: 1)
            : NSColor(red: 0x9A / 255, green: 0x5F / 255, blue: 0x00 / 255, alpha: 1)
    })
}
