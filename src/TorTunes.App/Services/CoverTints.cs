using System.Collections.Concurrent;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>
/// Cover-art tints for the player bar and the open album. Worked out once per cover (from the small cached
/// thumbnail, off the UI thread) and remembered for the session.
/// </summary>
public static class CoverTints
{
    private static readonly ConcurrentDictionary<string, CoverTint?> Cache = new();

    public static async Task<CoverTint?> GetAsync(Track? t)
    {
        if (t == null || !t.HasCover) return null;
        var key = string.IsNullOrEmpty(t.CoverHash) ? t.Path : t.CoverHash;
        if (Cache.TryGetValue(key, out var known)) return known;
        var tint = await Task.Run(() =>
        {
            var path = App.Covers.GetThumbnailPath(t, 128);
            return path == null ? null : CoverTint.FromImageFile(path);
        });
        Cache[key] = tint;
        return tint;
    }

    /// <summary>
    /// Paints <paramref name="target"/> with the tint for its current theme, or puts back the normal
    /// background and edge (<paramref name="normalBackground"/>, <paramref name="normalLine"/>) when there is none.
    /// </summary>
    public static void Apply(Panel target, CoverTint? tint, Brush normalBackground, Brush normalLine)
    {
        if (tint is not { } t)
        {
            target.Background = normalBackground;
            SetLine(target, normalLine);
            return;
        }
        bool dark = target.ActualTheme == ElementTheme.Dark;
        target.Background = Solid(dark ? t.Dark() : t.Light());
        SetLine(target, Solid(dark ? t.DarkLine() : t.LightLine()));
    }

    private static void SetLine(Panel target, Brush brush)
    {
        if (target is Grid g) g.BorderBrush = brush;
        else if (target is StackPanel s) s.BorderBrush = brush;
    }

    private static SolidColorBrush Solid(Rgb c) => new(Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B));
}
