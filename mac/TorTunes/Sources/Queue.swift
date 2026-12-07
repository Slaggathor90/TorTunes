import SwiftUI

struct QueueItem: Decodable, Identifiable, Sendable, Hashable {
    let id: Int
    let title: String
    let artist: String
}

extension LibraryModel {
    func loadQueue() async { upNext = (try? await host.call("queue.get", as: [QueueItem].self)) ?? [] }
    func playQueued(_ id: Int) { Task { await tell("queue.play", ["id": id]) } }
    func removeQueued(_ id: Int) { Task { await tell("queue.remove", ["id": id]) } }
    func clearQueue() { Task { await tell("queue.clear") } }
    func moveQueued(from: Int, to: Int) { Task { await tell("queue.move", ["from": from, "to": to]) } }
}

/// "Up Next" in the player bar: the song playing now, then what is queued. Click plays, drag reorders, × removes.
struct QueueButton: View {
    @Environment(LibraryModel.self) private var library
    @State private var open = false

    var body: some View {
        Button { open.toggle() } label: { Image(systemName: "list.bullet").frame(width: 32, height: 28) }
            .buttonStyle(.plain).help("Up Next")
            .popover(isPresented: $open, arrowEdge: .top) { QueueList() }
            .task { await library.loadQueue() }
    }
}

private struct QueueList: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let track = library.player.track {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Now playing").font(.caption).foregroundStyle(.tertiary)
                    HStack(spacing: 8) {
                        PlayingBars(animating: library.player.playing)
                        Text(track.title).foregroundStyle(Color.amberText).lineLimit(1)
                    }
                    Text(track.artist).font(.callout).foregroundStyle(.secondary).lineLimit(1)
                }
                Divider()
            }
            HStack {
                Text("Up Next").font(.title3.bold())
                Spacer()
                Button("Clear") { library.clearQueue() }.disabled(library.upNext.isEmpty)
            }
            if library.upNext.isEmpty {
                Text("Nothing queued").foregroundStyle(.tertiary).frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List {
                    ForEach(library.upNext) { item in
                        HStack {
                            VStack(alignment: .leading) {
                                Text(item.title).lineLimit(1)
                                Text(item.artist).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                            }
                            Spacer()
                            Button { library.removeQueued(item.id) } label: { Image(systemName: "xmark").font(.caption) }.buttonStyle(.plain).help("Remove")
                        }
                        .contentShape(Rectangle())
                        .onTapGesture { library.playQueued(item.id) }
                    }
                    .onMove { from, to in
                        guard let f = from.first else { return }
                        library.moveQueued(from: f, to: to > f ? to - 1 : to)
                    }
                }
                .listStyle(.plain)
            }
        }
        .padding(14).frame(width: 380, height: 480)
    }
}
