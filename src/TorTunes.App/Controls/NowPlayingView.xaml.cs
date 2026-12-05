using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using TorTunes.App.Services;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Playback;
using TorTunes.Sync;

namespace TorTunes.App.Controls;

/// <summary>
/// The big cover view: the playing song's cover filling most of the window, with its details, the controls and the
/// album's songs beside it. Opened by clicking the cover in the player bar; Esc or the arrow at the top closes it.
/// </summary>
public sealed partial class NowPlayingView : UserControl
{
    private PlayerService P => App.Player;
    private readonly Brush _normalBackground;
    private readonly Brush _normalLine;
    private bool _open;
    private Track? _shown;          // the song the details are for
    private string? _albumKey;      // the album in the song list
    private List<Track> _albumTracks = [];
    private CoverTint? _tint;

    public NowPlayingView()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
        _normalBackground = Root.Background;
        _normalLine = Root.BorderBrush;
        Root.TabFocusNavigation = KeyboardNavigationMode.Cycle; // Tab stays inside while it's open
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        ActualThemeChanged += (_, _) => ApplyTint();

        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        esc.Invoked += (_, a) => { if (!_open) return; Close(); a.Handled = true; };
        KeyboardAccelerators.Add(esc);

        // Seek only when the user lets go of the wave, not while dragging; the times follow the mouse meanwhile.
        SeekWave.Scrubbing += at =>
        {
            P.IsSeeking = at != null;
            _scrub = at;
            UpdatePosition();
        };
        SeekWave.SeekRequested += at => P.SeekTo(at * P.Duration);
    }

    private double? _scrub; // while dragging along the wave: where (0–1)

    public bool IsOpen => _open;

    /// <summary>Raised after the view closes, so the window can put keyboard focus back.</summary>
    public event Action? Closed;

    /// <summary>Raised as the view opens (before it grows), so the window can hide its title bar when maximized.</summary>
    public event Action? Opened;

    /// <summary>Opens the view. Given the player bar's cover, it grows out of that cover into the full window.</summary>
    public async void Open(FrameworkElement? from = null)
    {
        if (_open) return;
        _open = true;
        _from = from;
        _zoom?.Stop();
        _zoom = null;
        Root.RenderTransform = null;
        Root.Clip = null;
        Root.Opacity = 1;
        P.PropertyChanged += OnPlayerChanged;
        App.Library.Changed += OnLibraryChanged;
        _shown = null;
        _albumKey = null;
        var cover = UpdateAll();
        IsHitTestVisible = true;
        Visibility = Visibility.Visible;
        Opened?.Invoke();
        Focus(FocusState.Programmatic); // the view itself, so Space plays/pauses instead of pressing a button

        if (from == null) return;
        // Hidden for a moment while the layout settles (the big cover's size) and the cover loads, so it grows
        // with the picture in it rather than as an empty box.
        Root.Opacity = 0;
        await Task.WhenAny(cover, Task.Delay(150));
        if (!_open) return;
        UpdateLayout(); // twice: the first pass sets the big cover's size, the second places it
        UpdateLayout();
        Root.Opacity = 1;
        Zoom(opening: true);
    }

    public void Close()
    {
        if (!_open) return;
        _open = false;
        P.PropertyChanged -= OnPlayerChanged;
        App.Library.Changed -= OnLibraryChanged;
        _waveCts?.Cancel();
        Closed?.Invoke();
        if (_from == null || !Zoom(opening: false)) Visibility = Visibility.Collapsed;
        else IsHitTestVisible = false; // shrinking back into the player bar: clicks go to the window again
    }

    private FrameworkElement? _from; // the player bar's cover, which the view grows from and shrinks back into
    private Storyboard? _zoom;
    private static readonly TimeSpan ZoomTime = TimeSpan.FromSeconds(0.4);

    /// <summary>
    /// Animates between the player bar's small cover and the full view. The whole view is scaled so its big cover
    /// sits exactly on the small one, and clipped to just that cover; both ease to full size together, so the cover
    /// grows into place while the rest of the view opens out around it. Closing plays it backwards.
    /// Returns false if there's nothing to animate from (then the caller just shows or hides the view).
    /// </summary>
    private bool Zoom(bool opening)
    {
        _zoom?.Stop();
        Root.RenderTransform = null;
        Root.Clip = null;
        if (_from is not { } from || from.XamlRoot == null || !from.IsLoaded) return false;

        var w = Root.ActualWidth;
        var h = Root.ActualHeight;
        var big = CoverBox.TransformToVisual(Root).TransformBounds(new Rect(0, 0, CoverBox.ActualWidth, CoverBox.ActualHeight));
        var small = from.TransformToVisual(this).TransformBounds(new Rect(0, 0, from.ActualWidth, from.ActualHeight));
        if (w <= 0 || h <= 0 || big.Width <= 0 || small.Width <= 0) return false;

        // Where the view starts (opening) or ends (closing): scaled and moved so the big cover covers the small one.
        var scale = small.Width / big.Width;
        var move = new CompositeTransform();
        var clip = new CompositeTransform();
        Root.RenderTransform = move;
        Root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, h), Transform = clip };

        var board = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        void Animate(DependencyObject target, string property, double small_, double full)
        {
            var a = new DoubleAnimation
            {
                From = opening ? small_ : full,
                To = opening ? full : small_,
                Duration = ZoomTime,
                EasingFunction = ease,
                EnableDependentAnimation = true, // the clip is animated on the UI thread
            };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, property);
            board.Children.Add(a);
        }
        Animate(move, nameof(CompositeTransform.ScaleX), scale, 1);
        Animate(move, nameof(CompositeTransform.ScaleY), scale, 1);
        Animate(move, nameof(CompositeTransform.TranslateX), small.X - scale * big.X, 0);
        Animate(move, nameof(CompositeTransform.TranslateY), small.Y - scale * big.Y, 0);
        Animate(clip, nameof(CompositeTransform.ScaleX), big.Width / w, 1);
        Animate(clip, nameof(CompositeTransform.ScaleY), big.Height / h, 1);
        Animate(clip, nameof(CompositeTransform.TranslateX), big.X, 0);
        Animate(clip, nameof(CompositeTransform.TranslateY), big.Y, 0);

        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(board, _zoom)) return; // a newer open/close took over
            Root.RenderTransform = null;
            Root.Clip = null; // no clip once open, so resizing the window just works
            if (!opening) Visibility = Visibility.Collapsed;
        };
        _zoom = board;
        board.Begin();
        return true;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.Position):
            case nameof(PlayerService.Duration):
            case nameof(PlayerService.PositionText):
                UpdatePosition();
                break;
            default:
                UpdateAll();
                break;
        }
    }

    // After a tag edit or scan the song list and details show the new tags.
    private void OnLibraryChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_open) return;
        _shown = null;
        _albumKey = null;
        UpdateAll();
    });

    /// <summary>Shows the playing song. The task finishes when its cover has loaded (if it changed).</summary>
    private Task UpdateAll()
    {
        var t = P.CurrentTrack;
        if (t == null) { Close(); return Task.CompletedTask; } // nothing playing any more
        var cover = Task.CompletedTask;

        // Same song object (e.g. play/pause): only the buttons change, so the cover and list don't reload.
        if (!ReferenceEquals(t, _shown))
        {
            _shown = t;
            TitleText.Text = t.DisplayTitle;
            ArtistText.Text = t.Artist ?? t.GroupArtist ?? "";
            AlbumText.Text = string.Join(" · ", new[] { t.Album, t.Year > 0 ? t.Year.ToString() : null, t.FormatLabel }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            Heart.Uid = t.Uid ?? "";
            var (tag, parameter) = PlaySources.Destination(P.Source, t);
            SourceLink.Content = "Playing from " + PlaySources.Label(tag, parameter);
            cover = LoadCover(t);
            LoadWave(t);
            ShowAlbum(t);
        }

        PlayIcon.Glyph = P.IsPlaying ? "" : "";
        ShuffleButton.IsChecked = P.IsShuffle;
        RepeatButton.IsChecked = P.Repeat != RepeatMode.Off;
        RepeatIcon.Glyph = P.Repeat == RepeatMode.One ? "" : "";
        ToolTipService.SetToolTip(RepeatButton, P.Repeat switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat one", _ => "Repeat off" });
        if (Math.Abs(VolumeSlider.Value - P.Volume * 100) > 0.5) VolumeSlider.Value = P.Volume * 100;
        UpdatePosition();
        return cover;
    }

    private CancellationTokenSource? _waveCts;

    /// <summary>
    /// Shows the song's waveform in the seek bar. It's the same one sync works out for the JM21 player (cached by
    /// audio hash, so tag edits don't redo it); a song that was never synced gets it worked out now with ffmpeg,
    /// in the background, and cached for next time. Until then, and without ffmpeg, the wave is low and flat.
    /// </summary>
    private async void LoadWave(Track t)
    {
        _waveCts?.Cancel();
        var cts = _waveCts = new CancellationTokenSource();
        var repo = new WaveformRepository(App.Library.Db);
        var hash = t.AudioHash;
        byte[]? peaks = null;
        try
        {
            if (!string.IsNullOrEmpty(hash)) peaks = await Task.Run(() => repo.Get(hash), cts.Token);
            if (peaks == null)
            {
                SeekWave.SetPeaks([], animate: false);
                if (FfmpegLocator.Find() is { } ffmpeg)
                {
                    try { peaks = await Task.Run(() => Waveform.ComputeAsync(ffmpeg, t.Path, cts.Token), cts.Token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { peaks = []; } // can't be decoded: "tried and failed", like sync
                    if (!string.IsNullOrEmpty(hash)) { var p = peaks; await Task.Run(() => repo.Set(hash, p)); }
                }
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { peaks = null; } // the cache can't be read: the flat wave still seeks
        if (cts.IsCancellationRequested || !ReferenceEquals(t, _shown)) return;
        SeekWave.SetPeaks(peaks ?? [], animate: peaks is { Length: > 0 });
    }

    /// <summary>Loads the cover; the task finishes once it shows. The tint follows on its own.</summary>
    private async Task LoadCover(Track t)
    {
        CoverImage.Source = null;
        var src = await CoverLoader.LoadAsync(t, 800);
        if (ReferenceEquals(t, _shown)) CoverImage.Source = src;
        LoadTint(t);
    }

    private async void LoadTint(Track t)
    {
        var tint = await CoverTints.GetAsync(t);
        if (!ReferenceEquals(t, _shown)) return;
        _tint = tint;
        ApplyTint();
    }

    private void ApplyTint()
    {
        CoverTints.Apply(Root, _tint, _normalBackground, _normalLine);
        Divider.Fill = Root.BorderBrush;
    }

    /// <summary>The playing song's album, in album order. Kept when the next song is on the same album.</summary>
    private void ShowAlbum(Track t)
    {
        var key = Grouping.AlbumKey(t);
        if (key == _albumKey) return;
        _albumKey = key;
        var album = Grouping.Albums(App.Library.AllTracks.Where(x => Grouping.AlbumKey(x) == key)).FirstOrDefault();
        _albumTracks = album?.Tracks.ToList() ?? [t];
        SongList.ItemsSource = _albumTracks;
        var playing = _albumTracks.FirstOrDefault(x => x.Id == t.Id);
        if (playing != null) DispatcherQueue.TryEnqueue(() => SongList.ScrollIntoView(playing));
    }

    private void UpdatePosition()
    {
        SeekWave.Duration = P.Duration;
        if (_scrub is { } at && P.Duration > 0)
        {
            var pos = at * P.Duration;
            PositionText.Text = Format.Time(TimeSpan.FromSeconds(pos));
            RemainingText.Text = "-" + Format.Time(TimeSpan.FromSeconds(Math.Max(0, P.Duration - pos)));
            return;
        }
        if (!P.IsSeeking) SeekWave.Progress = P.Duration > 0 ? P.Position / P.Duration : 0;
        PositionText.Text = P.PositionText;
        RemainingText.Text = P.RemainingText;
    }

    /// <summary>The cover is as big as fits: the full height, leaving room for the details beside it.</summary>
    private void Body_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var size = Math.Min(e.NewSize.Height, e.NewSize.Width - Body.ColumnSpacing - 340);
        size = Math.Clamp(Math.Floor(size), 160, 760);
        CoverBox.Width = CoverBox.Height = size;
        // The details line up with the cover (top and bottom), but keep enough room for a few songs.
        Details.Height = Math.Min(e.NewSize.Height, Math.Max(size, 440));
    }

    /// <summary>Double-click a song to play the album from there (like the other song lists).</summary>
    private void SongList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Track t && _albumTracks.IndexOf(t) is var i and >= 0)
            P.PlayTracks(_albumTracks, i);
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        var t = P.CurrentTrack;
        Close();
        if (t != null) App.MainWindow.ShowPlaying(t);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => P.PlayPauseCommand.Execute(null);
    private void Next_Click(object sender, RoutedEventArgs e) => P.NextCommand.Execute(null);
    private void Previous_Click(object sender, RoutedEventArgs e) => P.PreviousCommand.Execute(null);
    private void Shuffle_Click(object sender, RoutedEventArgs e) => P.ToggleShuffleCommand.Execute(null);
    private void Repeat_Click(object sender, RoutedEventArgs e) => P.CycleRepeatCommand.Execute(null);

    private void Volume_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (App.Player == null) return;
        P.Volume = (float)(e.NewValue / 100);
        VolumeIcon.Glyph = e.NewValue == 0 ? "" : e.NewValue < 34 ? "" : e.NewValue < 67 ? "" : "";
        App.Settings.Volume = P.Volume;
    }
}
