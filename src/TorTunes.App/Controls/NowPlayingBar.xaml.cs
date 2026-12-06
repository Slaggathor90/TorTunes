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

public sealed partial class NowPlayingBar : UserControl
{
    private WinPlayerService P => App.Player;
    private readonly RecordSpin _spin;
    private readonly Brush _normalBackground;
    private readonly Brush _normalLine;
    private Track? _tintTrack;
    private CoverTint? _tint;

    public NowPlayingBar()
    {
        InitializeComponent();
        _spin = new RecordSpin(PlayIcon);
        _normalBackground = BarRoot.Background;
        _normalLine = BarRoot.BorderBrush;
        Loaded += OnLoaded;
        ActualThemeChanged += (_, _) => CoverTints.Apply(BarRoot, _tint, _normalBackground, _normalLine);
    }

    /// <summary>Tints the bar with the playing album's cover colour (or the normal background when there's none).</summary>
    private async void UpdateTint(Track? t)
    {
        if (ReferenceEquals(t, _tintTrack) && t != null) return;
        _tintTrack = t;
        var tint = await CoverTints.GetAsync(t);
        if (!ReferenceEquals(t, _tintTrack)) return; // the song changed meanwhile
        _tint = tint;
        CoverTints.Apply(BarRoot, tint, _normalBackground, _normalLine);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        P.PropertyChanged += OnPlayerChanged;
        VolumeSlider.Value = P.Volume * 100;
        QueueList.ItemsSource = P.UpNext;

        // Seek only when the user lets go of the wave, not while dragging; the times follow the mouse meanwhile.
        SeekWave.Scrubbing += at =>
        {
            P.IsSeeking = at != null;
            _scrub = at;
            UpdatePosition();
        };
        SeekWave.SeekRequested += at => P.SeekTo(at * P.Duration);
        UpdateAll();
    }

    private double? _scrub; // while dragging along the wave: where (0–1)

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

    private void UpdateAll()
    {
        var t = P.CurrentTrack;
        TitleText.Text = t?.DisplayTitle ?? "";
        SubtitleText.Text = t == null ? "" : string.Join(" — ", new[] { t.Artist, t.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        CoverImage.Source = P.Cover;
        UpdateTint(t);
        SeekWave.ShowTrack(t);
        _spin.Set(P.IsPlaying); // the triangle spins like a record while playing (no pause icon)
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, P.IsPlaying ? "Pause" : "Play");
        ShuffleButton.IsChecked = P.IsShuffle;
        RepeatButton.IsChecked = P.Repeat != RepeatMode.Off;
        RepeatIcon.Glyph = P.Repeat == RepeatMode.One ? "" : "";
        ToolTipService.SetToolTip(RepeatButton, P.Repeat switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat one", _ => "Repeat off" });
        QueueEmpty.Visibility = P.UpNext.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueNowRow.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
        QueueNowMeter.Track = t;
        QueueNowCover.Source = P.Cover;
        QueueNowTitle.Text = t?.DisplayTitle ?? "";
        QueueNowArtist.Text = t?.GroupArtist ?? "";
        // The big cover view has its own volume slider: follow it
        if (Math.Abs(VolumeSlider.Value - P.Volume * 100) > 0.5) VolumeSlider.Value = P.Volume * 100;
        UpdatePosition();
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
        PositionText.Text = P.CurrentTrack == null ? "" : P.PositionText;
        RemainingText.Text = P.CurrentTrack == null ? "" : P.RemainingText;
    }

    private void Cover_Click(object sender, RoutedEventArgs e)
    {
        CoverHoverOverlay.Opacity = 0; // the big view grows out of the plain cover (and it isn't left dimmed after)
        App.MainWindow.ShowBigCover(sender as FrameworkElement);
    }

    // Hovering the cover dims it and shows an "enlarge" arrow, so it's clear it can be clicked.
    private void Cover_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => CoverHoverOverlay.Opacity = 1;
    private void Cover_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => CoverHoverOverlay.Opacity = 0;

    private void ShowPlaying_Click(object sender, RoutedEventArgs e)
    {
        if (P.CurrentTrack is { } t) App.MainWindow.ShowPlaying(t);
    }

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

    private void QueueFlyout_Opening(object sender, object e) =>
        QueueEmpty.Visibility = P.UpNext.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void QueueList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Track t) P.PlayUpNextItem(t);
    }

    private void QueueList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => P.CommitUpNextOrder();

    private void RemoveQueueItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Track t) P.RemoveFromUpNext(t);
        QueueEmpty.Visibility = P.UpNext.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        P.ClearUpNext();
        QueueEmpty.Visibility = Visibility.Visible;
    }
}
