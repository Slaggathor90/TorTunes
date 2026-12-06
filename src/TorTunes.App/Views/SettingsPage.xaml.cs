using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Audio;
using TorTunes.Playback;

namespace TorTunes.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;
        LoadRoots();
        LoadRemoved();

        var s = App.Settings;
        OutputMode.SelectedIndex = App.Player.Controller.Mode == Playback.OutputMode.Exclusive ? 1 : 0;
        DeviceBox.Items.Clear();
        DeviceBox.Items.Add(new ComboBoxItem { Content = "Default output device", Tag = -1 });
        try
        {
            foreach (var (index, name, isDefault) in AudioEngine.OutputDevices())
                DeviceBox.Items.Add(new ComboBoxItem { Content = isDefault ? $"{name} (default)" : name, Tag = index });
        }
        catch (Exception ex) { App.LogError(ex); }
        DeviceBox.SelectedItem = DeviceBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == s.WasapiDevice) ?? DeviceBox.Items[0];
        DeviceBox.IsEnabled = OutputMode.SelectedIndex == 1;

        ResizeToggle.IsOn = s.ResizeCoverOnEmbed;
        MaxPxBox.Value = s.CoverMaxPx;
        QualityBox.Value = s.CoverJpegQuality;
        MaxPxBox.IsEnabled = QualityBox.IsEnabled = s.ResizeCoverOnEmbed;
        FolderCoverToggle.IsOn = s.WriteFolderCover;
        PreviewToggle.IsOn = s.SyncPreview;
        AcoustIdBox.Text = s.AcoustIdKey;

        var ffmpeg = FfmpegLocator.Find();
        FfmpegText.Text = ffmpeg != null ? $"✓ ffmpeg: {ffmpeg}" : "✗ ffmpeg not found. Conversions won't work. Install it with: winget install Gyan.FFmpeg";
        var bass = Path.Combine(AppContext.BaseDirectory, "bass.dll");
        BassText.Text = File.Exists(bass) ? "✓ BASS audio engine (free for non-commercial use, un4seen.com)" : "✗ BASS not found next to the app. Run scripts\\get-native-deps.ps1 and rebuild.";
        DataText.Text = $"Library database: {App.Library.Db.FilePath}";
        // The installer script stamps every package with its own version (1.0.<day>.<minute>); a dev build stays 1.0.0.
        var v = typeof(App).Assembly.GetName().Version;
        VersionText.Text = v is { Build: > 0 } ? $"TorTunes {v.ToString(4)}" : $"TorTunes {v?.ToString(3)} (development build)";
        _loading = false;
    }

    private async void CustomizeSidebar_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SidebarLayoutDialog(App.Settings.SidebarLibrary) { XamlRoot = XamlRoot };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        App.Settings.SidebarLibrary = dlg.Result;
        App.MainWindow.ApplyLibraryItems(); // the sidebar changes right away
    }

    private void LoadRoots()
    {
        var roots = App.Library.Roots.GetAll();
        RootsList.ItemsSource = roots;
        NoRoots.Visibility = roots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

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

    private void Rescan_Click(object sender, RoutedEventArgs e) => App.Run(App.Library.RescanAsync());

    private void FullRescan_Click(object sender, RoutedEventArgs e) => App.Run(App.Library.RescanAsync(force: true));

    private void LoadRemoved()
    {
        var n = App.Library.Removed.Count();
        RemovedText.Text = n == 1 ? "1 song was deleted from the library with its file kept on disk."
            : $"{n} songs were deleted from the library with their files kept on disk.";
        RemovedPanel.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RestoreRemoved_Click(object sender, RoutedEventArgs e)
    {
        var paths = App.Library.Removed.RestoreAll();
        LoadRemoved();
        await App.Library.RefreshFilesAsync(paths);
    }

    // ---------- playback ----------

    private void Output_Changed(object sender, SelectionChangedEventArgs e)
    {
        DeviceBox.IsEnabled = OutputMode.SelectedIndex == 1;
        if (!_loading) ApplyOutput();
    }

    private void Device_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && OutputMode.SelectedIndex == 1) ApplyOutput();
    }

    private void ApplyOutput()
    {
        var mode = OutputMode.SelectedIndex == 1 ? Playback.OutputMode.Exclusive : Playback.OutputMode.Shared;
        var device = (DeviceBox.SelectedItem as ComboBoxItem)?.Tag is int d ? d : -1;
        App.Settings.OutputMode = mode;
        App.Settings.WasapiDevice = device;
        if (!App.Player.SetOutput(mode, device))
        {
            _loading = true;
            OutputMode.SelectedIndex = 0;
            App.Settings.OutputMode = Playback.OutputMode.Shared;
            _loading = false;
        }
    }

    // ---------- tag editor ----------

    private void Resize_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.ResizeCoverOnEmbed = ResizeToggle.IsOn;
        MaxPxBox.IsEnabled = QualityBox.IsEnabled = ResizeToggle.IsOn;
    }

    private void MaxPx_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loading && !double.IsNaN(args.NewValue)) App.Settings.CoverMaxPx = (int)args.NewValue;
    }

    private void Quality_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_loading && !double.IsNaN(args.NewValue)) App.Settings.CoverJpegQuality = (int)args.NewValue;
    }

    private void FolderCover_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) App.Settings.WriteFolderCover = FolderCoverToggle.IsOn;
    }

    private void Preview_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) App.Settings.SyncPreview = PreviewToggle.IsOn;
    }

    private void AcoustId_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loading) App.Settings.AcoustIdKey = AcoustIdBox.Text;
    }

    // ---------- tools ----------

    private void OpenData_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(App.Library.Db.FilePath)}\"");

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var logs = Path.Combine(App.DataFolder, "logs");
        Directory.CreateDirectory(logs);
        System.Diagnostics.Process.Start("explorer.exe", $"\"{logs}\"");
    }
}
