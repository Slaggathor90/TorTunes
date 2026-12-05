using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Services;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Playback;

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
    private bool _updatingSlider;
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

        // Seek only when the user lets go of the slider (or clicks on it), not on every timer tick.
        SeekSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => P.IsSeeking = true), true);
        SeekSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => CommitSeek()), true);
        SeekSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => { if (P.IsSeeking) CommitSeek(); }), true);
        SeekSlider.ValueChanged += (_, args) =>
        {
            if (!_updatingSlider && !P.IsSeeking) P.SeekTo(args.NewValue); // keyboard arrows
        };
    }

    public bool IsOpen => _open;

    /// <summary>Raised after the view closes, so the window can put keyboard focus back.</summary>
    public event Action? Closed;

    public void Open()
    {
        if (_open) return;
        _open = true;
        P.PropertyChanged += OnPlayerChanged;
        App.Library.Changed += OnLibraryChanged;
        _shown = null;
        _albumKey = null;
        UpdateAll();
        Visibility = Visibility.Visible;
        Focus(FocusState.Programmatic); // the view itself, so Space plays/pauses instead of pressing a button
    }

    public void Close()
    {
        if (!_open) return;
        _open = false;
        P.PropertyChanged -= OnPlayerChanged;
        App.Library.Changed -= OnLibraryChanged;
        Visibility = Visibility.Collapsed;
        Closed?.Invoke();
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

    private void UpdateAll()
    {
        var t = P.CurrentTrack;
        if (t == null) { Close(); return; } // nothing playing any more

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
            LoadCover(t);
            ShowAlbum(t);
        }

        PlayIcon.Glyph = P.IsPlaying ? "" : "";
        ShuffleButton.IsChecked = P.IsShuffle;
        RepeatButton.IsChecked = P.Repeat != RepeatMode.Off;
        RepeatIcon.Glyph = P.Repeat == RepeatMode.One ? "" : "";
        ToolTipService.SetToolTip(RepeatButton, P.Repeat switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat one", _ => "Repeat off" });
        if (Math.Abs(VolumeSlider.Value - P.Volume * 100) > 0.5) VolumeSlider.Value = P.Volume * 100;
        UpdatePosition();
    }

    private async void LoadCover(Track t)
    {
        CoverImage.Source = null;
        var src = await CoverLoader.LoadAsync(t, 800);
        if (ReferenceEquals(t, _shown)) CoverImage.Source = src;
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
        _updatingSlider = true;
        SeekSlider.Maximum = Math.Max(1, P.Duration);
        if (!P.IsSeeking) SeekSlider.Value = Math.Min(P.Position, SeekSlider.Maximum);
        _updatingSlider = false;
        PositionText.Text = P.PositionText;
        RemainingText.Text = P.RemainingText;
    }

    private void CommitSeek()
    {
        P.SeekTo(SeekSlider.Value);
        P.IsSeeking = false;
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
