import MediaPlayer
import AppKit

/// The keyboard's media keys, the Control Centre / lock screen "Now Playing" card, and AirPods taps: all go through the system's
/// remote-command centre, so they work while TorTunes is in the background.
@MainActor
final class MediaKeys {
    private var wired = false
    private var shownId: Int?

    func wire(_ library: LibraryModel) {
        guard !wired else { return }
        wired = true
        let c = MPRemoteCommandCenter.shared()
        // The system calls these from its own queue, so they must not be treated as main-actor code: each one hops to the main actor itself.
        let run: @Sendable (@escaping @MainActor (LibraryModel) -> Void) -> MPRemoteCommandHandlerStatus = { work in
            Task { @MainActor in work(library) }
            return .success
        }
        c.playCommand.addTarget { _ in run { if !$0.player.playing { $0.playPause() } } }
        c.pauseCommand.addTarget { _ in run { if $0.player.playing { $0.playPause() } } }
        c.togglePlayPauseCommand.addTarget { _ in run { $0.playPause() } }
        c.nextTrackCommand.addTarget { _ in run { $0.next() } }
        c.previousTrackCommand.addTarget { _ in run { $0.previous() } }
        c.changePlaybackPositionCommand.addTarget { event in
            guard let e = event as? MPChangePlaybackPositionCommandEvent else { return .commandFailed }
            let t = e.positionTime
            return run { $0.seek(to: t) }
        }
    }

    /// Called whenever the player state changes.
    func update(_ player: PlayerState, cover: NSImage?) {
        let center = MPNowPlayingInfoCenter.default()
        guard let t = player.track else { center.nowPlayingInfo = nil; center.playbackState = .stopped; shownId = nil; return }
        var info: [String: Any] = [
            MPMediaItemPropertyTitle: t.title, MPMediaItemPropertyArtist: t.artist, MPMediaItemPropertyAlbumTitle: t.album,
            MPMediaItemPropertyPlaybackDuration: player.duration, MPNowPlayingInfoPropertyElapsedPlaybackTime: player.position,
            MPNowPlayingInfoPropertyPlaybackRate: player.playing ? 1.0 : 0.0,
        ]
        if let cover { info[MPMediaItemPropertyArtwork] = Self.artwork(cover) }
        center.nowPlayingInfo = info
        center.playbackState = player.playing ? .playing : .paused
        shownId = t.id
    }

    /// Built outside the main actor on purpose: MediaPlayer asks for the picture from its own queue.
    private nonisolated static func artwork(_ image: NSImage) -> MPMediaItemArtwork {
        nonisolated(unsafe) let image = image
        return MPMediaItemArtwork(boundsSize: image.size) { _ in image }
    }
}
