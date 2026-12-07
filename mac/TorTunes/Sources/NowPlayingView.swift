import SwiftUI

/// The big now-playing view (Windows: click the cover in the player bar): large cover, where it is playing from,
/// the song, the waveform, the controls and the songs of the album with the playing one marked.
struct NowPlayingView: View {
    @Environment(LibraryModel.self) private var library
    @State private var album: AlbumDetail?
    @State private var cover: NSImage?
    @State private var scrubbing = false
    @State private var scrubValue = 0.0

    var body: some View {
        let player = library.player
        if let track = player.track {
            ZStack {
                tint.ignoresSafeArea()
                VStack(spacing: 0) {
                    HStack {
                        Button { library.showNowPlaying = false } label: { Image(systemName: "chevron.down").frame(width: 32, height: 32) }.buttonStyle(.plain).help("Close (Esc)")
                        Spacer()
                        Image(systemName: "speaker.fill").foregroundStyle(.secondary).font(.caption)
                        Slider(value: Binding(get: { player.volume }, set: { library.setVolume($0) }), in: 0...1).tint(Color.amberFill).frame(width: 120)
                        Image(systemName: "speaker.wave.3.fill").foregroundStyle(.secondary).font(.caption)
                    }.padding(.horizontal, 20).padding(.top, 14)
                    GeometryReader { geo in
                        let size = max(160, min(geo.size.height - 40, geo.size.width - 420, 760))
                        HStack(alignment: .center, spacing: 48) {
                            ZStack {
                                RoundedRectangle(cornerRadius: 6).fill(.quaternary)
                                if let cover { Image(nsImage: cover).resizable().scaledToFill() } else { Image(systemName: "music.note").font(.largeTitle).foregroundStyle(.tertiary) }
                            }
                            .frame(width: size, height: size).clipShape(RoundedRectangle(cornerRadius: 6)).shadow(radius: 20)
                            details(track, player).frame(minWidth: 320, maxWidth: 560, maxHeight: max(size, 440))
                        }
                        .frame(maxWidth: .infinity, maxHeight: .infinity).padding(.horizontal, 40)
                    }
                }
            }
            .background(.background)
            .task(id: track.albumKey) {
                album = await library.albumDetail(track.albumKey)
                cover = await library.cover(forAlbumKey: track.albumKey, size: 800)
            }
            .onExitCommand { library.showNowPlaying = false }
        }
    }

    private var tint: Color {
        guard let t = album?.tint?.dark, t.count == 3 else { return Color(nsColor: .windowBackgroundColor) }
        return Color(red: Double(t[0]) / 255, green: Double(t[1]) / 255, blue: Double(t[2]) / 255)
    }

    private func details(_ track: PlayingTrack, _ player: PlayerState) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Button { library.showNowPlaying = false; library.reveal(track) } label: { Text("Playing from \(track.from)").foregroundStyle(Color.amberText) }.buttonStyle(.plain)
            Text(track.title).font(.system(size: 40, weight: .bold)).tracking(-0.8).lineLimit(2)
            Text(track.artist).font(.title2.weight(.medium))
            Text([track.album, track.year > 0 ? String(track.year) : "", track.format].filter { !$0.isEmpty }.joined(separator: " · ")).foregroundStyle(.secondary)
            HStack(spacing: 8) {
                Text(time(scrubbing ? scrubValue : player.position)).monospacedDigit().frame(width: 44, alignment: .trailing)
                WaveformSeekBar(levels: library.waveform, progress: player.duration > 0 ? (scrubbing ? scrubValue : player.position) / player.duration : 0, duration: player.duration,
                                onScrub: { at in if let at { scrubValue = at * player.duration; scrubbing = true } else { scrubbing = false } },
                                onSeek: { at in library.seek(to: at * player.duration) })
                    .frame(height: 40)
                Text("-" + time(max(0, player.duration - (scrubbing ? scrubValue : player.position)))).monospacedDigit().frame(width: 50, alignment: .leading)
            }
            .font(.caption).foregroundStyle(.secondary).padding(.top, 10)
            HStack(spacing: 28) {
                Button("Shuffle", systemImage: "shuffle") { library.toggleShuffle() }.foregroundStyle(player.shuffle ? Color.amberFill : .secondary)
                Button("Previous", systemImage: "backward.fill") { library.previous() }
                RecordPlayButton(playing: player.playing, size: 60) { library.playPause() }
                Button("Next", systemImage: "forward.fill") { library.next() }
                Button("Repeat", systemImage: player.repeat_ == "one" ? "repeat.1" : "repeat") { library.cycleRepeat() }.foregroundStyle(player.repeat_ != "off" ? Color.amberFill : .secondary)
                Spacer()
                HeartButton(on: track.favorite) { library.setFavorite([track.id], !track.favorite) }.font(.title3)
            }
            .buttonStyle(.plain).labelStyle(.iconOnly).font(.title3).padding(.vertical, 6)
            Divider()
            if let album {
                List(Array(album.songs.enumerated()), id: \.offset) { index, song in
                    HStack(spacing: 10) {
                        ZStack { if song.id == track.id { PlayingBars(animating: player.playing) } else { Text("\(song.trackNo)").foregroundStyle(.secondary) } }.frame(width: 28)
                        Text(song.title).foregroundStyle(song.id == track.id ? Color.amberText : .primary).lineLimit(1)
                        Spacer()
                        Text(time(Double(song.durationMs) / 1000)).monospacedDigit().foregroundStyle(.secondary)
                    }
                    .contentShape(Rectangle()).onTapGesture(count: 2) { library.playAlbum(key: track.albumKey, index: index) }
                    .listRowBackground(Color.clear)
                }
                .listStyle(.plain).scrollContentBackground(.hidden)
            }
        }
    }

    private func time(_ seconds: Double) -> String {
        let s = Int(seconds.isFinite ? max(0, seconds) : 0)
        return String(format: "%d:%02d", s / 60, s % 60)
    }
}

private extension LibraryModel {
    /// "Playing from …" goes to the page the song was started from (an artist, a genre, a playlist…), or its album when that is gone.
    func reveal(_ track: PlayingTrack) {
        switch track.fromPage {
        case "artists", "genres":
            page = track.fromPage; selectedGroup = track.fromParam.isEmpty ? nil : track.fromParam
        case "albums":
            page = "albums"; openAlbumKey = track.fromParam.isEmpty ? track.albumKey : track.fromParam
        case "":
            page = "albums"; openAlbumKey = track.albumKey
        default:
            page = track.fromPage // songs, favorites, recent, played, mostplayed, pl:<id>
        }
    }
}
