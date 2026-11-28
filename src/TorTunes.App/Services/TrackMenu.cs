using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>The right-click menu shown for a track selection in every view.</summary>
public static class TrackMenu
{
    /// <summary>Extra items other features add (tag editor, presets…). Each gets the current selection.</summary>
    public static readonly List<Func<IReadOnlyList<Track>, MenuFlyoutItemBase?>> Extensions = [];

    public static MenuFlyout Build(Func<IReadOnlyList<Track>> selection, Action<IReadOnlyList<Track>>? play = null)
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
        };
        return menu;
    }

    public static MenuFlyoutItem Item(string text, string glyph, Action click)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => click();
        return item;
    }
}
