import SwiftUI

extension Color {
    /// The accent amber (DESIGN.md): fills #E8A838 in dark, #C07F10 in light.
    static let amberFill = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(red: 0xE8 / 255, green: 0xA8 / 255, blue: 0x38 / 255, alpha: 1)
            : NSColor(red: 0xC0 / 255, green: 0x7F / 255, blue: 0x10 / 255, alpha: 1)
    })
    /// Text and icons on an amber fill: always near-black, never white.
    static let onAmber = Color(red: 0x1A / 255, green: 0x1A / 255, blue: 0x1A / 255)
}

/// The now-playing bar at the bottom of the window.
struct PlayerBar: View {
    @Environment(LibraryModel.self) private var library
    @State private var scrubbing = false
    @State private var scrubValue = 0.0

    var body: some View {
        let player = library.player
        HStack(spacing: 20) {
            nowPlaying(player).frame(width: 260, alignment: .leading)

            VStack(spacing: 4) {
                HStack(spacing: 18) {
                    toggle("shuffle", on: player.shuffle) { library.toggleShuffle() }
                    Button("Previous", systemImage: "backward.fill") { library.previous() }
                    Button(player.playing ? "Pause" : "Play", systemImage: player.playing ? "pause.fill" : "play.fill") { library.playPause() }
                        .labelStyle(.iconOnly)
                        .foregroundStyle(Color.onAmber)
                        .frame(width: 34, height: 34)
                        .background(Circle().fill(Color.amberFill))
                        .keyboardShortcut(.space, modifiers: [])
                    Button("Next", systemImage: "forward.fill") { library.next() }
                    toggle(player.repeat_ == "one" ? "repeat.1" : "repeat", on: player.repeat_ != "off") { library.cycleRepeat() }
                }
                .buttonStyle(.plain)
                .labelStyle(.iconOnly)
                .disabled(player.track == nil)

                HStack(spacing: 8) {
                    Text(Self.time(scrubbing ? scrubValue : player.position)).monospacedDigit().frame(width: 44, alignment: .trailing)
                    WaveformSeekBar(levels: library.waveform, progress: player.duration > 0 ? (scrubbing ? scrubValue : player.position) / player.duration : 0,
                                    duration: player.duration,
                                    onScrub: { at in if let at { scrubValue = at * player.duration; scrubbing = true } else { scrubbing = false } },
                                    onSeek: { at in library.seek(to: at * player.duration) })
                    Text("-" + Self.time(max(0, player.duration - (scrubbing ? scrubValue : player.position)))).monospacedDigit().frame(width: 50, alignment: .leading)
                }
                .font(.caption)
                .foregroundStyle(.secondary)
                .disabled(player.track == nil)
            }
            .frame(maxWidth: .infinity)

            HStack(spacing: 6) {
                Image(systemName: "speaker.fill").foregroundStyle(.secondary).font(.caption)
                Slider(value: Binding(get: { player.volume }, set: { library.setVolume($0) }), in: 0...1)
                    .tint(Color.amberFill)
                    .frame(width: 100)
                Image(systemName: "speaker.wave.3.fill").foregroundStyle(.secondary).font(.caption)
                QueueButton()
            }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 10)
        .background(.bar)
        .overlay(alignment: .top) { Divider() }
    }

    @ViewBuilder private func nowPlaying(_ player: PlayerState) -> some View {
        HStack(spacing: 10) {
            ZStack {
                RoundedRectangle(cornerRadius: 4).fill(.quaternary)
                if let image = library.nowPlayingCover { Image(nsImage: image).resizable().scaledToFill() }
                else { Image(systemName: "music.note").foregroundStyle(.tertiary) }
            }
            .frame(width: 48, height: 48)
            .clipShape(RoundedRectangle(cornerRadius: 4))
            .onTapGesture { if player.track != nil { library.showNowPlaying = true } }
            .help("Show what is playing")
            VStack(alignment: .leading, spacing: 2) {
                Text(player.track?.title ?? "Not playing").fontWeight(.semibold).lineLimit(1)
                if let track = player.track { Text(track.artist).foregroundStyle(.secondary).lineLimit(1) }
            }
        }
    }

    private func toggle(_ symbol: String, on: Bool, action: @escaping () -> Void) -> some View {
        Button(symbol, systemImage: symbol, action: action)
            .foregroundStyle(on ? Color.amberFill : Color.secondary)
    }

    private static func time(_ seconds: Double) -> String {
        let s = Int(seconds.isFinite ? max(0, seconds) : 0)
        return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s % 3600 / 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60)
    }
}
