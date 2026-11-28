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
        App.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Services.PlayerService.LastError) && App.Player.LastError != null)
                ShowError(App.Player.LastError);
        };

        // Space toggles play/pause unless the user is typing.
        var space = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Space };
        space.Invoked += (_, a) =>
        {
            if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox or AutoSuggestBox or RichEditBox) return;
            App.Player.PlayPauseCommand.Execute(null);
            a.Handled = true;
        };
        Content.KeyboardAccelerators.Add(space);
        Content.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        Nav.SelectedItem = SongsItem;
    }

    public void ShowError(string message, string? title = null)
    {
        ErrorBar.Title = title ?? "";
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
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
