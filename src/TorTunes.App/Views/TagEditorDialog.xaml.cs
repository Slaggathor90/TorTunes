using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>Edit one or many tracks: the <see cref="TagEditorPanel"/> in a dialog with Save and Cancel.</summary>
public sealed partial class TagEditorDialog : ContentDialog
{
    public bool WriteFolderCover => Editor.WriteFolderCover;

    /// <summary>Also move "feat." credits from each song's artist into its title when saving.</summary>
    public bool MoveFeatured => Editor.MoveFeatured;

    /// <param name="artistFields">Only the tags shared by an artist's songs (Edit Artist Tags).</param>
    public TagEditorDialog(IReadOnlyList<Track> tracks, string? title = null, bool artistFields = false)
    {
        InitializeComponent();
        TorTunes.App.Services.ClickAway.Attach(this);
        Title = title ?? (tracks.Count == 1 ? tracks[0].DisplayTitle : $"{tracks.Count} songs");
        if (artistFields)
        {
            Editor.UseArtistFields();
            Editor.Width = 520;
        }
        Editor.Load(tracks);
        PrimaryButtonClick += (_, args) => { if (!Editor.Validate()) args.Cancel = true; };
    }

    public TagChanges GetChanges() => Editor.GetChanges();
}
