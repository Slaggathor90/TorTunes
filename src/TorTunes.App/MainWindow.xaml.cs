using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Views;

namespace TorTunes.App;

public sealed partial class MainWindow : Window
{
    /// <summary>Current search text; pages filter on this.</summary>
    public string SearchText { get; private set; } = "";
    public event EventHandler? SearchChanged;

    public MainWindow()
    {
        App.MainWindow = this;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 900));
        AppWindow.SetIcon("Assets/TorTunes.ico");

        App.Library.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Services.LibraryService.Status)) StatusText.Text = App.Library.Status;
        };
        Nav.SelectedItem = SongsItem;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }
        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        Navigate(tag);
    }

    public void Navigate(string? tag, object? parameter = null)
    {
        var page = tag switch
        {
            "songs" => typeof(SongsPage),
            _ => typeof(SongsPage),
        };
        ContentFrame.Navigate(page, parameter);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        SearchText = sender.Text ?? "";
        SearchChanged?.Invoke(this, EventArgs.Empty);
    }
}
