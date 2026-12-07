import SwiftUI

struct SongsView: View {
    @Environment(LibraryModel.self) private var library
    @State private var selection = Set<Int>()

    // Column widths shared by the header and the rows. Title and Artist share what is left.
    private static let year: CGFloat = 56, time: CGFloat = 60, format: CGFloat = 120

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Songs")
                    .font(.system(size: 40, weight: .bold))
                    .tracking(-0.8)
                    .lineLimit(1)
                Text("\(library.songTotal.formatted()) songs")
                    .foregroundStyle(.secondary)
            }
            .padding([.horizontal, .top], 24)
            .padding(.bottom, 12)

            header
            Divider()
            List(selection: $selection) {
                ForEach(0..<library.songTotal, id: \.self) { row in
                    SongRow(song: library.songs[row], playing: library.songs[row].map { $0.id == library.player.track?.id } ?? false, animating: library.player.playing,
                            toggleHeart: { if let s = library.songs[row] { library.setFavorite(rowsIds(row), !s.favorite) } })
                        .onAppear { library.songRowAppeared(row) }
                        .contentShape(Rectangle())
                        .onTapGesture(count: 2) { library.playSongs(from: row) }
                        .draggable(DragItem.songs(idsFor(row)))
                        .frame(height: 24)
                        .tag(row)
                        .contextMenu {
                            let ids = idsFor(row)
                            let chosen = ids.compactMap { id in (0..<library.songTotal).lazy.compactMap { library.songs[$0] }.first { $0.id == id } }
                            SongMenuItems(ids: ids, allFavorite: !chosen.isEmpty && chosen.allSatisfy(\.favorite), featured: chosen.filter(\.featured).count,
                                          play: { library.playSongs(from: row) })
                        }
                        .listRowSeparator(.hidden)
                }
            }
            .listStyle(.plain)
            .onKeyPress(.return) { if let row = selection.min() { library.playSongs(from: row); return .handled }; return .ignored }
        }
        .toolbar {
            ToolbarItem { Button("Get Info", systemImage: "info.circle") { edit(selection.min() ?? -1) }.disabled(selection.isEmpty).keyboardShortcut("i") }
        }
    }

    /// Opens the tag editor for the selected songs (or just this row when it is not part of the selection).
    /// The hearts apply to the whole selection when the clicked row is part of it.
    private func rowsIds(_ row: Int) -> [Int] { idsFor(row) }

    private func idsFor(_ row: Int) -> [Int] {
        let rows = selection.contains(row) ? selection.sorted() : [row]
        return rows.compactMap { library.songs[$0]?.id }
    }

    private func edit(_ row: Int) {
        let ids = idsFor(row)
        Task { await library.tagEditor.open(ids: ids) }
    }

    private var header: some View {
        HStack(spacing: 12) {
            Color.clear.frame(width: 18, height: 1)
            column("Title", sort: "Title").frame(maxWidth: .infinity, alignment: .leading)
            column("Artist", sort: "").frame(maxWidth: .infinity, alignment: .leading)
            column("Album", sort: "Album").frame(maxWidth: .infinity, alignment: .leading)
            column("Genre", sort: "Genre").frame(width: 100, alignment: .leading)
            column("Year", sort: "Year").frame(width: Self.year, alignment: .trailing)
            column("Time", sort: "Time").frame(width: Self.time, alignment: .trailing)
            column("Format", sort: "Format").frame(width: Self.format, alignment: .leading)
        }
        .padding(.horizontal, 24)
        .padding(.bottom, 6)
    }

    private func column(_ title: String, sort: String) -> some View {
        Button {
            library.sortSongs(by: sort)
        } label: {
            HStack(spacing: 3) {
                Text(title).fontWeight(.semibold)
                if library.songSort == sort {
                    Image(systemName: library.songDescending ? "chevron.down" : "chevron.up").font(.caption2)
                }
            }
        }
        .buttonStyle(.plain)
        .foregroundStyle(library.songSort == sort ? Color.primary : Color.secondary)
    }

    private struct SongRow: View {
        let song: Song?
        let playing: Bool
        var animating = false
        var toggleHeart: () -> Void = {}

        var body: some View {
            HStack(spacing: 12) {
                if let song { HeartButton(on: song.favorite, toggle: toggleHeart).frame(width: 18) } else { Color.clear.frame(width: 18) }
                HStack(spacing: 6) {
                    if playing { PlayingBars(animating: animating) }
                    Text(song?.title ?? "").fontWeight(.semibold).foregroundStyle(playing ? Color.amberText : Color.primary)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                Text(song?.artist ?? "").frame(maxWidth: .infinity, alignment: .leading)
                Text(song?.album ?? "").frame(maxWidth: .infinity, alignment: .leading)
                Text(song?.genre ?? "").frame(width: 100, alignment: .leading)
                Text(song.map { $0.year > 0 ? String($0.year) : "" } ?? "").frame(width: SongsView.year, alignment: .trailing)
                Text(song.map { Self.time($0.durationMs) } ?? "").frame(width: SongsView.time, alignment: .trailing)
                Text(song?.format ?? "").frame(width: SongsView.format, alignment: .leading)
            }
            .lineLimit(1)
            .foregroundStyle(.primary)
            .redacted(reason: song == nil ? .placeholder : [])
        }

        private static func time(_ ms: Int) -> String {
            let seconds = ms / 1000
            return seconds >= 3600
                ? String(format: "%d:%02d:%02d", seconds / 3600, seconds % 3600 / 60, seconds % 60)
                : String(format: "%d:%02d", seconds / 60, seconds % 60)
        }
    }
}
