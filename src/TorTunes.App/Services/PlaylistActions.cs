using Microsoft.UI.Xaml.Controls;
using TorTunes.Core;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>Playlist commands shared by the sidebar, the playlist page and the track menu.</summary>
public static class PlaylistActions
{
    public static async Task<Playlist?> NewAsync(IReadOnlyList<Track>? tracks = null)
    {
        var box = new TextBox { PlaceholderText = "Playlist name", Text = tracks is { Count: > 0 } && tracks.Select(t => t.Album).Distinct().Count() == 1 ? tracks[0].Album : "" };
        var dlg = new ContentDialog
        {
            Title = "New playlist", Content = box, PrimaryButtonText = "Create", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = App.MainWindow.Content.XamlRoot,
        };
        box.Loaded += (_, _) => { box.Focus(Microsoft.UI.Xaml.FocusState.Programmatic); box.SelectAll(); };
        ClickAway.Attach(dlg);
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;
        var p = App.Library.Playlists.Create(box.Text, tracks?.Select(t => t.Id));
        if (tracks is { Count: > 0 }) App.MainWindow.ShowInfo($"Created \"{p.Name}\" with {tracks.Count} {(tracks.Count == 1 ? "song" : "songs")}.");
        return p;
    }

    /// <summary>Adds songs to the end of a playlist. If some are already in it, asks whether to add them again or skip them.</summary>
    public static async Task Add(Playlist p, IReadOnlyList<Track> tracks)
    {
        var inList = App.Library.Playlists.GetTrackIds(p.Id).ToHashSet();
        var dupes = tracks.Count(t => inList.Contains(t.Id));
        if (dupes > 0)
        {
            var all = dupes == tracks.Count;
            var dlg = new ContentDialog
            {
                Title = all
                    ? (tracks.Count == 1 ? "Already in this playlist" : "All of these songs are already in this playlist")
                    : $"{dupes} of {tracks.Count} songs are already in this playlist",
                Content = $"\"{p.Name}\" already has {(dupes == 1 ? "1 of these songs" : all ? "these songs" : $"{dupes} of these songs")}. Add {(dupes == 1 ? "it" : "them")} again, or skip {(dupes == 1 ? "it" : "them")}?",
                PrimaryButtonText = "Skip duplicates",
                SecondaryButtonText = "Add duplicates",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = App.MainWindow.Content.XamlRoot,
            };
            ContentDialogResult choice;
            try { choice = await dlg.ShowAsync(); }
            catch (Exception) { return; } // another dialog is already open
            if (choice == ContentDialogResult.None) return;
            if (choice == ContentDialogResult.Primary) tracks = tracks.Where(t => !inList.Contains(t.Id)).ToList();
            if (tracks.Count == 0) { App.MainWindow.ShowInfo($"No new songs added to \"{p.Name}\"."); return; }
        }
        App.Library.Playlists.AddTracks(p.Id, tracks.Select(t => t.Id));
        App.MainWindow.ShowInfo($"Added {tracks.Count} {(tracks.Count == 1 ? "song" : "songs")} to \"{p.Name}\".");
    }

    /// <summary>"Add to Playlist" submenu for the track context menu.</summary>
    public static MenuFlyoutItemBase Menu(IReadOnlyList<Track> tracks)
    {
        var sub = new MenuFlyoutSubItem { Text = "Add to Playlist", Icon = new FontIcon { Glyph = "" } };
        var create = new MenuFlyoutItem { Text = "New Playlist…", Icon = new FontIcon { Glyph = "" } };
        create.Click += async (_, _) => await NewAsync(tracks);
        sub.Items.Add(create);
        var lists = App.Library.Playlists.GetAll();
        if (lists.Count > 0) sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var p in lists)
        {
            var item = new MenuFlyoutItem { Text = p.Name };
            var target = p;
            item.Click += (_, _) => _ = Add(target, tracks);
            sub.Items.Add(item);
        }
        return sub;
    }

    public static async Task ExportAsync(Playlist p)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = p.Name };
        picker.FileTypeChoices.Add("Playlist", [".m3u8"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;
        var byId = App.Library.AllTracks.ToDictionary(t => t.Id);
        var tracks = App.Library.Playlists.GetTracks(p.Id, byId);
        M3u8.Save(file.Path, tracks.Select(t => (t.Path, (Track?)t)), relative: true);
        App.MainWindow.ShowInfo($"Exported \"{p.Name}\" ({tracks.Count} songs).");
    }

    public static async Task ImportAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".m3u8");
        picker.FileTypeFilter.Add(".m3u");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;

        var entries = M3u8.Load(file.Path);
        var byKey = App.Library.AllTracks.GroupBy(t => PathUtil.Key(t.Path)).ToDictionary(g => g.Key, g => g.First());
        // Fall back to matching on "folder/file name" for playlists made on another PC or drive.
        var byTail = App.Library.AllTracks.GroupBy(t => Tail(t.Path)).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var found = new List<Track>();
        int missing = 0;
        foreach (var e in entries)
        {
            Track? t = null;
            try { byKey.TryGetValue(PathUtil.Key(e.Path), out t); } catch (ArgumentException) { }
            if (t == null) byTail.TryGetValue(Tail(e.Path), out t);
            if (t != null) found.Add(t); else missing++;
        }
        var p = App.Library.Playlists.Create(Path.GetFileNameWithoutExtension(file.Path), found.Select(t => t.Id));
        App.MainWindow.Reveal("playlist:" + p.Id, p.Id);
        if (missing > 0) App.MainWindow.ShowError($"{missing} of {entries.Count} songs in the playlist aren't in your library and were skipped.", $"Imported \"{p.Name}\"");
        else App.MainWindow.ShowInfo($"Imported \"{p.Name}\" with {found.Count} songs.");
    }

    private static string Tail(string path)
    {
        var parts = path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('\\', parts.TakeLast(2));
    }
}
