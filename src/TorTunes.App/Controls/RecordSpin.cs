using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace TorTunes.App.Controls;

/// <summary>
/// Spins the play button's triangle like a record while a song plays (33⅓ rpm), instead of switching to a pause
/// icon. It spins up smoothly when playback starts; on pause it glides to a stop with one of its points facing
/// right, like a turntable winding down. The triangle is equilateral, so any of its three points will do: it never
/// needs more than about half a turn to settle. Runs only while it's moving.
/// </summary>
public sealed class RecordSpin
{
    private const double Speed = 200;         // degrees per second: 33⅓ rpm
    private const double SpinUpTime = 0.35;   // seconds (time constant) to come up to speed
    private const double MinGlideSpeed = 150; // a pause just after starting still glides home briskly
    private const double Symmetry = 120;      // the triangle looks the same every third of a turn
    private const double MinGlide = 40;       // a point just short of "right" glides on to the next one, no jolt

    private readonly RotateTransform _rotate = new();
    private bool _playing;
    private double _speed;
    private double? _brake;                   // deceleration that lands exactly on _target
    private double _target;                   // the angle it comes to rest at (a multiple of 120°)
    private TimeSpan? _lastFrame;
    private bool _running;

    public RecordSpin(UIElement icon)
    {
        icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        icon.RenderTransform = _rotate;
    }

    public void Set(bool playing)
    {
        if (playing == _playing) return;
        _playing = playing;
        _brake = null;
        if (!playing && _speed <= 0 && _rotate.Angle % Symmetry == 0) return; // already at rest
        if (_running) return;
        _running = true;
        _lastFrame = null;
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        _rotate.Angle = _target % 360;
        _speed = 0;
        _brake = null;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var dt = _lastFrame is { } last ? (now - last).TotalSeconds : 0;
        _lastFrame = now;
        if (dt <= 0) return;
        dt = Math.Min(dt, 0.1); // after a hitch, don't jump

        if (_playing)
        {
            _speed += (Speed - _speed) * (1 - Math.Exp(-dt / SpinUpTime));
            _rotate.Angle = (_rotate.Angle + _speed * dt) % 360;
            return;
        }

        // Winding down: brake evenly so a point comes to rest exactly facing right.
        if (_brake == null)
        {
            _speed = Math.Max(_speed, MinGlideSpeed);
            _target = (Math.Floor(_rotate.Angle / Symmetry) + 1) * Symmetry;
            if (_target - _rotate.Angle < MinGlide) _target += Symmetry;
            _brake = _speed * _speed / (2 * (_target - _rotate.Angle));
        }
        _speed -= _brake.Value * dt;
        var next = _rotate.Angle + Math.Max(_speed, 0) * dt;
        if (_speed <= 0 || next >= _target) Stop();
        else _rotate.Angle = next;
    }
}
