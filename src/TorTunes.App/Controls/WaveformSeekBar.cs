using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using TorTunes.App.Services;
using TorTunes.Core.Models;
using TorTunes.Sync;

namespace TorTunes.App.Controls;

/// <summary>
/// The song's waveform as the seek bar, like the JM21 player: one thin rounded bar per peak standing on a flat
/// baseline, the played part amber and the rest faint. Hovering lights up the stretch you'd skip over (from where
/// the song is to the mouse). Click or drag to seek (the times follow while you drag; the song only jumps when you
/// let go). Left/Right arrows step 5 seconds. Without waveform data it shows a low flat wave, so seeking still works.
/// Used in the player bar and the big cover view.
/// </summary>
public sealed partial class WaveformSeekBar : UserControl
{
    private const int Bars = Waveform.Slices;
    private const double RestOpacity = 0.25;
    private readonly Grid _wave = new();        // all layers, grown up from the baseline when a waveform arrives
    private readonly Canvas _rest = new();      // the whole wave, faint
    private readonly Canvas _played = new();    // the whole wave in amber, clipped to the played part
    private readonly Canvas _skip = new();      // the whole wave, lighter, clipped to the stretch you'd skip
    private readonly RectangleGeometry _playedClip = new();
    private readonly RectangleGeometry _skipClip = new();
    private readonly ScaleTransform _grow = new() { ScaleY = 1 };
    private float[] _levels = Waveform.Levels([], Bars);
    private double _progress;
    private double? _drag;                      // where the mouse is while dragging (0–1)
    private double? _hover;                     // where the mouse is while hovering (0–1)
    private Track? _track;
    private CancellationTokenSource? _loadCts;
    private Brush? _playedBrush, _restBrush;

    /// <summary>The song's length in seconds (for the arrow keys).</summary>
    public double Duration { get; set; }

    /// <summary>Let go after a click or drag, or an arrow key: jump to this point (0–1).</summary>
    public event Action<double>? SeekRequested;

    /// <summary>While dragging: the point under the mouse (0–1); null when the drag ends or is cancelled.</summary>
    public event Action<double?>? Scrubbing;

    public WaveformSeekBar()
    {
        Height = 44;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        AutomationProperties.SetName(this, "Position");

        // A transparent background makes the whole area one target: without it the mouse "leaves" in the gaps
        // between the bars, and the hover highlight flickers.
        _wave.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _rest.Opacity = RestOpacity;
        _played.Clip = _playedClip;
        _skip.Clip = _skipClip;
        _wave.RenderTransform = _grow;
        _wave.Children.Add(_rest);
        _wave.Children.Add(_played);
        _wave.Children.Add(_skip);
        Content = _wave;
        ApplyBrushes();
        ActualThemeChanged += (_, _) => ApplyBrushes();

        SizeChanged += (_, _) => Redraw();
        PointerMoved += OnMoved;
        PointerExited += (_, _) => { _hover = null; UpdateSplit(); };
        PointerPressed += OnPressed;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => EndDrag(seek: false);
        KeyDown += OnKeyDown;
        Unloaded += (_, _) => { _loadCts?.Cancel(); _track = null; };
    }

    /// <summary>How far into the song (0–1). Ignored while dragging, so the bar follows the mouse.</summary>
    public double Progress
    {
        get => _progress;
        set
        {
            _progress = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            if (_drag == null) UpdateSplit();
        }
    }

    /// <summary>
    /// The playing song: its waveform is loaded (worked out the first time if it was never synced) and grows up out
    /// of the baseline. Until then, or without one, the wave is low and flat.
    /// </summary>
    public async void ShowTrack(Track? t)
    {
        if (ReferenceEquals(t, _track)) return;
        // The same song as a fresh copy (library reloads swap the objects): keep the wave as it is.
        if (t != null && _track != null && t.Id == _track.Id && t.AudioHash == _track.AudioHash) { _track = t; return; }
        _track = t;
        _loadCts?.Cancel();
        SetLevels(Waveform.Levels([], Bars), animate: false);
        if (t == null) return;
        var cts = _loadCts = new CancellationTokenSource();
        byte[]? peaks;
        try { peaks = await WaveformLoader.LoadAsync(t, cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception) { return; } // keep the flat wave
        if (!ReferenceEquals(t, _track) || peaks is not { Length: > 0 }) return;
        SetLevels(Waveform.Levels(peaks, Bars), animate: true);
    }

    private void SetLevels(float[] levels, bool animate)
    {
        _levels = levels;
        Redraw();
        if (!animate) return;
        var a = new DoubleAnimation
        {
            From = 0, To = 1, Duration = TimeSpan.FromSeconds(0.45),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(a, _grow);
        Storyboard.SetTargetProperty(a, nameof(ScaleTransform.ScaleY));
        var board = new Storyboard();
        board.Children.Add(a);
        board.Begin();
    }

    private void ApplyBrushes()
    {
        _playedBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        _restBrush = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        foreach (var r in _played.Children.OfType<Rectangle>()) r.Fill = _playedBrush;
        foreach (var r in _rest.Children.OfType<Rectangle>()) r.Fill = _restBrush;
        foreach (var r in _skip.Children.OfType<Rectangle>()) r.Fill = _restBrush;
    }

    /// <summary>
    /// One thin rounded bar per peak on a common baseline. The wave is half the control's height, centred,
    /// like the JM21 player; the full height still takes clicks.
    /// </summary>
    private void Redraw()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        _rest.Children.Clear();
        _played.Children.Clear();
        _skip.Children.Clear();
        if (w <= 0 || h <= 0) return;

        var maxH = h / 2;
        var baseline = (h + maxH) / 2;
        const double minH = 2;
        var barW = w / Bars * 0.6;
        var step = (w - barW) / (Bars - 1);
        _grow.CenterY = baseline;
        for (int i = 0; i < Bars; i++)
        {
            var barH = minH + (maxH - minH) * _levels[i];
            foreach (var (layer, brush) in new[] { (_rest, _restBrush), (_played, _playedBrush), (_skip, _restBrush) })
            {
                var r = new Rectangle { Width = barW, Height = barH, RadiusX = barW / 2, RadiusY = barW / 2, Fill = brush };
                Canvas.SetLeft(r, i * step);
                Canvas.SetTop(r, baseline - barH);
                layer.Children.Add(r);
            }
        }
        UpdateSplit();
    }

    /// <summary>
    /// Amber up to where the song is (or the mouse, while dragging). While hovering, the stretch between the song's
    /// position and the mouse is a little lighter: ahead, the faint bars brighten; behind, the amber ones lighten.
    /// </summary>
    private void UpdateSplit()
    {
        var w = Math.Max(0, ActualWidth);
        var h = Math.Max(0, ActualHeight);
        var shown = _drag ?? _progress;
        _playedClip.Rect = new Rect(0, 0, w * shown, h);

        if (_drag == null && _hover is { } at)
        {
            var from = Math.Min(at, _progress);
            var to = Math.Max(at, _progress);
            _skipClip.Rect = new Rect(w * from, 0, w * (to - from), h);
            _skip.Opacity = at >= _progress ? 0.2 : 0.3;
            _skip.Visibility = Visibility.Visible;
        }
        else _skip.Visibility = Visibility.Collapsed;
    }

    private double FractionAt(PointerRoutedEventArgs e) =>
        ActualWidth > 0 ? Math.Clamp(e.GetCurrentPoint(this).Position.X / ActualWidth, 0, 1) : 0;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus(FocusState.Pointer);
        CapturePointer(e.Pointer);
        _drag = FractionAt(e);
        UpdateSplit();
        Scrubbing?.Invoke(_drag);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var at = FractionAt(e);
        if (_drag == null)
        {
            _hover = at;
            UpdateSplit();
            return;
        }
        _drag = at;
        UpdateSplit();
        Scrubbing?.Invoke(_drag);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag == null) return;
        _drag = FractionAt(e);
        EndDrag(seek: true);
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void EndDrag(bool seek)
    {
        if (_drag is not { } at) return;
        _drag = null;
        if (seek) _progress = at; // the bar stays put until playback catches up
        UpdateSplit();
        Scrubbing?.Invoke(null);
        if (seek) SeekRequested?.Invoke(at);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Duration <= 0 || e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        var to = Math.Clamp(_progress + (e.Key == VirtualKey.Right ? 5 : -5) / Duration, 0, 1);
        Progress = to;
        SeekRequested?.Invoke(to);
        e.Handled = true;
    }
}
