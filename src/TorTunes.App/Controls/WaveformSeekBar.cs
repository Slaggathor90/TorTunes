using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using TorTunes.Sync;

namespace TorTunes.App.Controls;

/// <summary>
/// The song's waveform as the seek bar, like the JM21 player: one thin rounded bar per peak standing on a flat
/// baseline, the played part amber and the rest faint. Click or drag to seek (the times follow while you drag;
/// the song only jumps when you let go). Left/Right arrows step 5 seconds. Without waveform data it shows a low
/// flat wave, so seeking still works.
/// </summary>
public sealed partial class WaveformSeekBar : UserControl
{
    private const int Bars = Waveform.Slices;
    private readonly Grid _wave = new();        // both layers, grown up from the baseline when a waveform arrives
    private readonly Canvas _rest = new();      // the whole wave, faint
    private readonly Canvas _played = new();    // the whole wave in amber, clipped to the played part
    private readonly RectangleGeometry _playedClip = new();
    private readonly ScaleTransform _grow = new() { ScaleY = 1 };
    private float[] _levels = Waveform.Levels([], Bars);
    private double _progress;
    private double? _drag;                      // where the mouse is while dragging (0–1)
    private bool _hover;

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
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // the whole height takes clicks
        AutomationProperties.SetName(this, "Position");

        _rest.Opacity = 0.25;
        _played.Clip = _playedClip;
        _wave.RenderTransform = _grow;
        _wave.Children.Add(_rest);
        _wave.Children.Add(_played);
        Content = _wave;
        ApplyBrushes();
        ActualThemeChanged += (_, _) => ApplyBrushes();

        SizeChanged += (_, _) => Redraw();
        PointerEntered += (_, _) => { _hover = true; UpdateRest(); };
        PointerExited += (_, _) => { _hover = false; UpdateRest(); };
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => EndDrag(seek: false);
        KeyDown += OnKeyDown;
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

    /// <summary>Shows a new waveform (120 peaks, or empty for the flat wave). It grows up out of the baseline.</summary>
    public void SetPeaks(ReadOnlySpan<byte> peaks, bool animate)
    {
        _levels = Waveform.Levels(peaks, Bars);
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
        var played = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var rest = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        foreach (var r in _played.Children.OfType<Rectangle>()) r.Fill = played;
        foreach (var r in _rest.Children.OfType<Rectangle>()) r.Fill = rest;
        _playedBrush = played;
        _restBrush = rest;
    }

    private Brush? _playedBrush, _restBrush;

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
            foreach (var (layer, brush) in new[] { (_rest, _restBrush), (_played, _playedBrush) })
            {
                var r = new Rectangle { Width = barW, Height = barH, RadiusX = barW / 2, RadiusY = barW / 2, Fill = brush };
                Canvas.SetLeft(r, i * step);
                Canvas.SetTop(r, baseline - barH);
                layer.Children.Add(r);
            }
        }
        UpdateSplit();
    }

    private void UpdateSplit()
    {
        var shown = _drag ?? _progress;
        _playedClip.Rect = new Rect(0, 0, Math.Max(0, ActualWidth * shown), Math.Max(0, ActualHeight));
    }

    // Hovering lifts the unplayed part a little, so it's clear the wave can be clicked.
    private void UpdateRest() => _rest.Opacity = _hover || _drag != null ? 0.4 : 0.25;

    private double FractionAt(PointerRoutedEventArgs e) =>
        ActualWidth > 0 ? Math.Clamp(e.GetCurrentPoint(this).Position.X / ActualWidth, 0, 1) : 0;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus(FocusState.Pointer);
        CapturePointer(e.Pointer);
        _drag = FractionAt(e);
        UpdateSplit();
        UpdateRest();
        Scrubbing?.Invoke(_drag);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag == null) return;
        _drag = FractionAt(e);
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
        UpdateRest();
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
