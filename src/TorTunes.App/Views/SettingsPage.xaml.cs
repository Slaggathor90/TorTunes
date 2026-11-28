using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;

namespace TorTunes.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => LoadRoots();

    private void LoadRoots() => RootsList.ItemsSource = App.Library.Roots.GetAll();

    private async void AddRoot_Click(object sender, RoutedEventArgs e)
    {
        await FolderActions.AddLibraryFolderAsync(XamlRoot);
        LoadRoots();
    }

    private async void RemoveRoot_Click(object sender, RoutedEventArgs e)
    {
        var id = (long)((Button)sender).Tag;
        if (!await FolderActions.ConfirmAsync(XamlRoot, "Remove library folder?",
                "Its songs disappear from TorTunes. The files on disk are not touched.", "Remove"))
            return;
        App.Library.RemoveRoot(id);
        LoadRoots();
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => _ = App.Library.RescanAsync();

    private void FullRescan_Click(object sender, RoutedEventArgs e) => _ = App.Library.RescanAsync(force: true);
}
