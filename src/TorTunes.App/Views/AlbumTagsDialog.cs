using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>
/// Edit Album Tags: the same album-by-album editor as Import's Tags step, for albums already in the library. Nothing
/// is written until Save. Look Up Online is its own dialog, so this one hides while it runs and
/// <see cref="Services.TagActions.EditAlbumsAsync"/> shows it again with the results filled in.
/// </summary>
public sealed partial class AlbumTagsDialog : ContentDialog
{
    private readonly AlbumTagsPanel _tags = new();

    /// <summary>Set when the dialog hid for Look Up Online: the songs to look up (as they look with the edits so far).</summary>
    public IReadOnlyList<Track>? PendingLookup { get; private set; }

    /// <summary>True once Save was pressed.</summary>
    public bool Saved { get; private set; }

    public bool WriteFolderCover => _tags.WriteFolderCover;

    public AlbumTagsDialog(IReadOnlyList<Track> tracks, string title)
    {
        Title = title;
        PrimaryButtonText = "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        TorTunes.App.Services.ClickAway.Attach(this);
        _tags.Load(tracks);
        var wide = _tags.AlbumCount > 1;
        _tags.Width = wide ? 984 : 760;
        Resources["ContentDialogMaxWidth"] = 1044d;
        _tags.MaxHeight = 680;
        Content = _tags; // the album list and the editor each scroll by themselves

        _tags.LookUpClicked += () =>
        {
            PendingLookup = _tags.CurrentTracks;
            Hide();
        };
        PrimaryButtonClick += (_, args) =>
        {
            if (!_tags.Validate()) { args.Cancel = true; return; }
            _tags.Save(reload: false);
            Saved = true;
        };
    }

    /// <summary>The edits Look Up Online collected for <see cref="PendingLookup"/> (nothing has been written).</summary>
    public void UseLookup(IEnumerable<(Track Track, TagChanges Changes)> edits, bool folderCover)
    {
        PendingLookup = null;
        _tags.UseLookup(edits, folderCover);
    }

    /// <summary>Every changed song with its changes.</summary>
    public List<(Track Track, TagChanges Changes)> Edits() => _tags.EditedTracks();
}
