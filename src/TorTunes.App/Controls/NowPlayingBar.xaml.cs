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
    private PlayerService P => App.Player;
    private bool _updatingSlider;
    private readonly Brush _normalBackground;
    private readonly Brush _normalLine;
    private Track? _tintTrack;
    private CoverTint? _tint;

    public NowPlayingBar()
    {
        InitializeComponent();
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

        // Seek only when the user lets go of the slider (or clicks on it), not on every timer tick.
        SeekSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => P.IsSeeking = true), true);
        SeekSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => CommitSeek()), true);
        SeekSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => { if (P.IsSeeking) CommitSeek(); }), true);
        SeekSlider.ValueChanged += (_, args) =>
        {
            if (!_updatingSlider && !P.IsSeeking) P.SeekTo(args.NewValue); // keyboard arrows
        };
        UpdateAll();
    }

    private void CommitSeek()
    {
        P.SeekTo(SeekSlider.Value);
        P.IsSeeking = false;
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

    private void UpdateAll()
    {
        var t = P.CurrentTrack;
        TitleText.Text = t?.DisplayTitle ?? "";
        SubtitleText.Text = t == null ? "" : string.Join(" — ", new[] { t.Artist, t.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        CoverImage.Source = P.Cover;
        UpdateTint(t);
        PlayIcon.Glyph = P.IsPlaying ? "" : "";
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
        _updatingSlider = true;
        SeekSlider.Maximum = Math.Max(1, P.Duration);
        if (!P.IsSeeking) SeekSlider.Value = Math.Min(P.Position, SeekSlider.Maximum);
        _updatingSlider = false;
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
