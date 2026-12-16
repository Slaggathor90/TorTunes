using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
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
            menu.Items.Add(Item(App.Platform.ShowInText, "", () =>
                App.Platform.ShowInFileManager(tracks[0].Path)));
            menu.Items.Add(Item(DeleteActions.MenuText(tracks, isAlbum), "", () =>
                _ = DeleteActions.DeleteAsync(App.MainWindow.Content.XamlRoot, tracks, isAlbum)));
        };
        return menu;
    }

    /// <summary>
    /// Gives a list (songs, genres, artists…) Explorer-style right-click: right-clicking a row that isn't selected
    /// selects just that row, then the menu opens for the selection. Also covers Shift+F10 and the menu key.
    /// Don't set a list's ContextFlyout instead: it leaves the old selection, so the menu acts on the wrong row.
    /// </summary>
    public static void Attach(ListViewBase list, Func<IReadOnlyList<Track>> selection, Action<IReadOnlyList<Track>>? play = null)
    {
        var menu = Build(selection, play);
        list.ContextRequested += (_, e) =>
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not SelectorItem) element = VisualTreeHelper.GetParent(element);
            var row = element as SelectorItem;
            if (row != null && list.ItemFromContainer(row) is { } item && !list.SelectedItems.Contains(item))
            {
                if (list.SelectionMode == ListViewSelectionMode.Single) list.SelectedItem = item;
                else
                {
                    list.SelectedItems.Clear();
                    list.SelectedItems.Add(item);
                }
            }
            if (selection().Count == 0) return;
            if (e.TryGetPosition(list, out var at)) menu.ShowAt(list, at);
            else menu.ShowAt(row ?? (FrameworkElement)list);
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
