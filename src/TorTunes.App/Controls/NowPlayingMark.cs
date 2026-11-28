using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using TorTunes.App.Services;
using TorTunes.Core.Models;

namespace TorTunes.App.Controls;

/// <summary>
/// Which song is playing, for the song lists. Matched by library id, because the library hands out new Track objects
/// after every edit or scan.
/// </summary>
public static class NowPlaying
{
    private static bool _hooked;
    private static event Action? ChangedInternal;

    public static long? CurrentId => App.Player.CurrentTrack?.Id;
    public static bool IsPlaying => App.Player.IsPlaying;

    public static bool IsCurrent(Track? t) => t != null && t.Id != 0 && t.Id == CurrentId;

    /// <summary>Raised on the UI thread when the playing song changes, or playback pauses/resumes.</summary>
    public static event Action? Changed
    {
        add
        {
            if (!_hooked)
            {
                _hooked = true;
                App.Player.PropertyChanged += OnPlayerChanged;
            }
            ChangedInternal += value;
        }
        remove => ChangedInternal -= value;
    }

    private static void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.CurrentTrack) or nameof(PlayerService.IsPlaying)) ChangedInternal?.Invoke();
    }

    // ---------- NowPlaying.Track on a TextBlock: accent colour while that song plays ----------

    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(Track), typeof(NowPlaying), new PropertyMetadata(null, OnTrackChanged));

    public static Track? GetTrack(DependencyObject o) => (Track?)o.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject o, Track? value) => o.SetValue(TrackProperty, value);

    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(Action), typeof(NowPlaying), new PropertyMetadata(null));

    private static void OnTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;
        if (tb.GetValue(HookedProperty) == null)
        {
            // Listen only while the row is on screen (rows are recycled as you scroll).
            Action update = () => Paint(tb);
            tb.SetValue(HookedProperty, update);
            tb.Loaded += (_, _) => { Changed -= update; Changed += update; Paint(tb); };
            tb.Unloaded += (_, _) => Changed -= update;
            if (tb.IsLoaded) Changed += update;
        }
        Paint(tb);
    }

    private static void Paint(TextBlock tb)
    {
        if (IsCurrent(GetTrack(tb)))
            tb.Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        else
            tb.ClearValue(TextBlock.ForegroundProperty);
    }
}

/// <summary>
/// A small bouncing EQ meter shown next to the song that's playing (decorative: it doesn't follow the music).
/// Frozen while paused, hidden on every other row.
/// </summary>
public sealed partial class EqMeter : UserControl
{
    private readonly Storyboard _bounce = new() { RepeatBehavior = RepeatBehavior.Forever };
    private bool _listening;

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Track), typeof(EqMeter), new PropertyMetadata(null, (d, _) => ((EqMeter)d).Update()));

    public Track? Track
    {
        get => (Track?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public EqMeter()
    {
        Width = 12;
        Height = 12;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1.5, VerticalAlignment = VerticalAlignment.Bottom };
        var accent = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];

        // Three bars, each with its own rhythm so they never move in step.
        double[][] steps =
        [
            [0.35, 1.0, 0.55, 0.85, 0.3],
            [0.9, 0.4, 1.0, 0.5, 0.75],
            [0.55, 0.8, 0.3, 1.0, 0.45],
        ];
        double[] seconds = [0.9, 0.75, 1.05];
        for (int i = 0; i < 3; i++)
        {
            var scale = new ScaleTransform { ScaleY = steps[i][0] };
            var bar = new Rectangle
            {
                Width = 3, Height = 12, Fill = accent, RadiusX = 1, RadiusY = 1,
                RenderTransform = scale, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1),
            };
            panel.Children.Add(bar);

            var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            var n = steps[i].Length;
            for (int k = 0; k <= n; k++)
                anim.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds[i] * k / n)),
                    Value = steps[i][k % n],
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                });
            Storyboard.SetTarget(anim, scale);
            Storyboard.SetTargetProperty(anim, "ScaleY");
            _bounce.Children.Add(anim);
        }
        Content = panel;

        Loaded += (_, _) =>
        {
            if (!_listening) { NowPlaying.Changed += Update; _listening = true; }
            Update();
        };
        Unloaded += (_, _) =>
        {
            NowPlaying.Changed -= Update;
            _listening = false;
            _bounce.Stop();
        };
    }

    private void Update()
    {
        var current = NowPlaying.IsCurrent(Track);
        Visibility = current ? Visibility.Visible : Visibility.Collapsed;
        if (!current || !IsLoaded)
        {
            _bounce.Stop();
            return;
        }
        var state = _bounce.GetCurrentState();
        if (NowPlaying.IsPlaying)
        {
            if (state == ClockState.Stopped) _bounce.Begin();
            else _bounce.Resume();
        }
        else
        {
            if (state == ClockState.Stopped) _bounce.Begin();
            _bounce.Pause(); // frozen mid-bounce while paused
        }
    }
}
