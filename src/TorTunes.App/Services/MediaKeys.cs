using System.ComponentModel;
using Microsoft.UI.Dispatching;
using TorTunes.Core.Models;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace TorTunes.App.Services;

/// <summary>
/// Connects TorTunes to Windows' own media controls, so the play/pause, next and previous keys on any keyboard
/// (Logitech or otherwise), headset buttons and the media panel in the volume flyout control it, even when the
/// window isn't in front. It also tells Windows what's playing (title, artist, album, cover) for that panel.
/// </summary>
public sealed class MediaKeys
{
    private readonly SystemMediaTransportControls _smtc;
    private readonly DispatcherQueue _ui;
    private PlayerService P => App.Player;
    private Track? _shown;

    public MediaKeys(IntPtr hwnd, DispatcherQueue ui)
    {
        _ui = ui;
        _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsStopEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.ButtonPressed += OnButton;
        P.PropertyChanged += OnPlayerChanged;
        Update();
    }

    // Windows calls this on a background thread: the player is driven from the UI thread.
    private void OnButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e) =>
        _ui.TryEnqueue(() =>
        {
            switch (e.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    if (!P.IsPlaying) P.PlayPauseCommand.Execute(null);
                    break;
                case SystemMediaTransportControlsButton.Pause:
                case SystemMediaTransportControlsButton.Stop:
                    if (P.IsPlaying) P.PlayPauseCommand.Execute(null);
                    break;
                case SystemMediaTransportControlsButton.Next:
                    P.NextCommand.Execute(null);
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    P.PreviousCommand.Execute(null);
                    break;
            }
        });

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.IsPlaying) or nameof(PlayerService.CurrentTrack)) Update();
    }

    private void Update()
    {
        var t = P.CurrentTrack;
        _smtc.PlaybackStatus = t == null ? MediaPlaybackStatus.Closed
            : P.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        if (!ReferenceEquals(t, _shown)) ShowTrack(t);
    }

    /// <summary>What Windows shows in its media panel: title, artist, album and the cover.</summary>
    private async void ShowTrack(Track? t)
    {
        _shown = t;
        var d = _smtc.DisplayUpdater;
        d.ClearAll();
        if (t == null) { d.Update(); return; }
        d.Type = MediaPlaybackType.Music;
        d.MusicProperties.Title = t.DisplayTitle;
        d.MusicProperties.Artist = t.Artist ?? t.GroupArtist ?? "";
        d.MusicProperties.AlbumTitle = t.Album ?? "";
        d.MusicProperties.AlbumArtist = t.GroupArtist ?? "";
        d.Update();

        if (!t.HasCover) return;
        try
        {
            var path = await Task.Run(() => App.Covers.GetThumbnailPath(t, 300));
            if (path == null || !ReferenceEquals(t, _shown)) return;
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!ReferenceEquals(t, _shown)) return;
            d.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
            d.Update();
        }
        catch (Exception) { } // no cover in the panel; the keys still work
    }
}
