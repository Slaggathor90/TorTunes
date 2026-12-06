using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using Windows.ApplicationModel.DataTransfer;

namespace TorTunes.App.Services;

/// <summary>
/// Dragging songs, albums, artists and genres from the library onto a playlist (in the sidebar, or an open playlist).
/// The songs travel inside the app (<see cref="Current"/>); the package only carries a private marker, so nothing
/// else on the PC (a text box, another app) accepts the drop.
/// </summary>
public static class TrackDrag
{
    private const string Format = "TorTunes.Tracks";

    /// <summary>The songs of the drag in progress. Only used when the dropped package carries our marker.</summary>
    private static IReadOnlyList<Track>? Current { get; set; }

    /// <summary>The songs a library item stands for: a song, an album, an artist (all their albums) or a genre.</summary>
    public static List<Track> TracksOf(object? item) => item switch
    {
        Track t => [t],
        Album a => a.Tracks.ToList(),
        Artist a => a.Albums.SelectMany(x => x.Tracks).ToList(),
        Genre g => g.Albums.SelectMany(x => x.Tracks).ToList(),
        Views.FavoriteArtistRow r => r.Artist.Albums.SelectMany(x => x.Tracks).ToList(),
        _ => [],
    };

    private static void Start(DataPackage data, List<Track> tracks)
    {
        Current = tracks;
        data.RequestedOperation = DataPackageOperation.Copy;
        data.SetData(Format, tracks.Count.ToString());
    }

    /// <summary>A single element (an album's cover) starts a drag.</summary>
    public static void Begin(DragStartingEventArgs e, object? item)
    {
        var tracks = TracksOf(item);
        if (tracks.Count == 0) { e.Cancel = true; return; }
        Start(e.Data, tracks);
    }

    /// <summary>A list starts dragging its items (albums, artists, genres or songs).</summary>
    public static void Begin(DragItemsStartingEventArgs e)
    {
        var tracks = e.Items.SelectMany(TracksOf).DistinctBy(t => t.Id).ToList();
        if (tracks.Count == 0) { e.Cancel = true; return; }
        Start(e.Data, tracks);
    }

    /// <summary>True if this is one of our drags. Call from DragOver; says "Add to …" next to the pointer.</summary>
    public static bool Over(DragEventArgs e, string caption)
    {
        if (Current == null || !e.DataView.Contains(Format)) return false;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = caption;
        e.DragUIOverride.IsGlyphVisible = true;
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
        return true;
    }

    /// <summary>Tints a drop target in the accent colour while a drag is over it; <c>on: false</c> puts it back.</summary>
    public static void Highlight(Control target, bool on)
    {
        if (!on) { target.ClearValue(Control.BackgroundProperty); return; }
        var accent = ThemeBrushes.Get("AccentFillColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0xE8, 0xA8, 0x38)) is Microsoft.UI.Xaml.Media.SolidColorBrush b
            ? b.Color : Windows.UI.Color.FromArgb(0xFF, 0xE8, 0xA8, 0x38);
        target.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x40, accent.R, accent.G, accent.B));
    }

    /// <summary>The songs dropped, or null if this isn't one of our drags. Call from Drop.</summary>
    public static IReadOnlyList<Track>? Dropped(DragEventArgs e)
    {
        if (Current == null || !e.DataView.Contains(Format)) return null;
        var tracks = Current;
        Current = null;
        e.Handled = true;
        return tracks;
    }
}
