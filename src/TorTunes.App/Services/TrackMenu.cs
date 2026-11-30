using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>The right-click menu shown for a track selection in every view.</summary>
public static class TrackMenu
{
    /// <summary>Extra items other features add (tag editor, presets…). Each gets the current selection.</summary>
    public static readonly List<Func<IReadOnlyList<Track>, MenuFlyoutItemBase?>> Extensions = [];

    public static MenuFlyout Build(Func<IReadOnlyList<Track>> selection, Action<IReadOnlyList<Track>>? play = null, bool isAlbum = false)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var tracks = selection();
            if (tracks.Count == 0) return;

            menu.Items.Add(Item("Play", "", () => (play ?? (t => App.Player.PlayTracks(t)))(tracks)));
            menu.Items.Add(Item("Play Next", "", () => App.Player.PlayNext(tracks)));
            menu.Items.Add(Item("Add to Queue", "", () => App.Player.AddToQueue(tracks)));

            var ext = Extensions.Select(e => e(tracks)).Where(i => i != null).ToList();
            if (ext.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                foreach (var i in ext) menu.Items.Add(i!);
            }

            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item("Show in File Explorer", "", () =>
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{tracks[0].Path}\"")));
            menu.Items.Add(Item(DeleteActions.MenuText(tracks, isAlbum), "", () =>
                _ = DeleteActions.DeleteAsync(App.MainWindow.Content.XamlRoot, tracks, isAlbum)));
        };
        return menu;
    }

    /// <summary>
    /// Gives a track list Explorer-style right-click: right-clicking a row that isn't selected selects just that row,
    /// then the menu opens for the selection.
    /// </summary>
    public static void Attach(ListViewBase list, Func<IReadOnlyList<Track>> selection, Action<IReadOnlyList<Track>>? play = null)
    {
        var menu = Build(selection, play);
        list.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as Microsoft.UI.Xaml.FrameworkElement)?.DataContext is Track t && !list.SelectedItems.Contains(t))
            {
                list.SelectedItems.Clear();
                list.SelectedItems.Add(t);
            }
            if (selection().Count == 0) return;
            menu.ShowAt(list, e.GetPosition(list));
            e.Handled = true;
        };
    }

    public static MenuFlyoutItem Item(string text, string glyph, Action click)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => click();
        return item;
    }
}
