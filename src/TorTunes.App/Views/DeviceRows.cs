using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using TorTunes.App.Services;
using TorTunes.Core.Models;
using TorTunes.Sync;

namespace TorTunes.App.Views;

/// <summary>A row in the selection tree.</summary>
public sealed partial class SelectionRow(SelectionNode node) : ObservableObject
{
    public SelectionNode Node { get; } = node;
    public string Name => Node.Name;
    public string Detail => Node.Detail;
    public Thickness Indent => new(Node.Depth * 20, 0, 0, 0);
    public Visibility ChevronVisibility => Node.HasChildren ? Visibility.Visible : Visibility.Collapsed;
    public string Chevron => Node.IsExpanded ? "" : "";
    public bool IsGroup => Node.Kind is NodeKind.ArtistsGroup or NodeKind.PlaylistsGroup;
    public Windows.UI.Text.FontWeight Weight => IsGroup ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    public bool? IsChecked => Node.State switch { CheckState.Checked => true, CheckState.Unchecked => false, _ => null };

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(Chevron));
    }
}
