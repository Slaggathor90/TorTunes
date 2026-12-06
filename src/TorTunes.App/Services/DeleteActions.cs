using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>
/// "Delete Album…" / "Delete Song…" on Windows: the confirmation dialog. The rules, wording and the deleting itself
/// are shared (<see cref="DeleteRules"/>, <see cref="DeleteOperations"/>).
/// </summary>
public static class DeleteActions
{
    public static bool IsWholeAlbum(IReadOnlyList<Track> tracks) => App.Deletes.IsWholeAlbum(tracks);

    /// <summary>The menu text: "Delete Album…", "Delete Song…" or "Delete 5 Songs…".</summary>
    public static string MenuText(IReadOnlyList<Track> tracks, bool fromAlbumMenu = false) => App.Deletes.MenuText(tracks, fromAlbumMenu);

    public static async Task DeleteAsync(XamlRoot root, IReadOnlyList<Track> tracks, bool fromAlbumMenu = false)
    {
        if (tracks.Count == 0) return;
        var whole = App.Deletes.AsAlbum(tracks, fromAlbumMenu);
        var trash = App.Deletes.Trash.Name;

        var deleteFiles = new CheckBox { Content = DeleteRules.TickBoxText(trash) };
        var hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Text = DeleteRules.Hint(false, trash),
        };
        deleteFiles.Checked += (_, _) => hint.Text = DeleteRules.Hint(true, trash);
        deleteFiles.Unchecked += (_, _) => hint.Text = DeleteRules.Hint(false, trash);
        var dlg = new ContentDialog
        {
            XamlRoot = root,
            Title = DeleteRules.Title(tracks, whole),
            Content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 440,
                Children =
                {
                    new TextBlock { TextWrapping = TextWrapping.Wrap, Text = DeleteRules.Message(tracks.Count) },
                    deleteFiles,
                    hint,
                },
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        }
        catch (Exception) { return; } // another dialog is already open

        await App.Deletes.DeleteAsync(tracks, whole, deleteFiles.IsChecked == true);
    }

    /// <summary>Lets kept files back into the library.</summary>
    public static Task RestoreAsync(IReadOnlyList<string> paths) => App.Deletes.RestoreAsync(paths);
}