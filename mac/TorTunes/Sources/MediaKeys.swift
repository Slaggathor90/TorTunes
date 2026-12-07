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
        c.playCommand.addTarget { _ in library.player.playing ? .success : { library.playPause(); return .success }() }
        c.pauseCommand.addTarget { _ in library.player.playing ? { library.playPause(); return .success }() : .success }
        c.togglePlayPauseCommand.addTarget { _ in library.playPause(); return .success }
        c.nextTrackCommand.addTarget { _ in library.next(); return .success }
        c.previousTrackCommand.addTarget { _ in library.previous(); return .success }
        c.changePlaybackPositionCommand.addTarget { event in
            guard let e = event as? MPChangePlaybackPositionCommandEvent else { return .commandFailed }
            library.seek(to: e.positionTime); return .success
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
        if let cover { info[MPMediaItemPropertyArtwork] = MPMediaItemArtwork(boundsSize: cover.size) { _ in cover } }
        center.nowPlayingInfo = info
        center.playbackState = player.playing ? .playing : .paused
        shownId = t.id
    }
}
