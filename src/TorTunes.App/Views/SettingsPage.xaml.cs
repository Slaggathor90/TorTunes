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
        ShowLibrary();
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
        HomeStatusText.Text = App.Library.HomeStatus;
        PreviewToggle.IsOn = s.SyncPreview;
        AcoustIdBox.Text = s.AcoustIdKey;

        RefreshFfmpeg();
        var bass = Path.Combine(AppContext.BaseDirectory, "bass.dll");
        BassText.Text = File.Exists(bass) ? "✓ BASS audio engine (free for non-commercial use, un4seen.com)" : "✗ BASS not found next to the app. Run scripts\\get-native-deps.ps1 and rebuild.";
        DataText.Text = $"Library database: {App.Library.Db.FilePath}";
        // The installer script stamps every package with its own version (1.0.<day>.<minute>); a dev build stays 1.0.0.
        VersionText.Text = AboutInfo.VersionLine(typeof(App).Assembly.GetName().Version);
        AboutSummary.Text = AboutInfo.Summary;
        BuildLicenceList();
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

    private void ShowLibrary()
    {
        var loc = App.Library.Location;
        LibraryFileText.Text = loc?.FilePath ?? "No library file";
    }

    private void LibraryProblem(string text)
    {
        LibraryMessage.Text = text;
        LibraryMessage.Visibility = Visibility.Visible;
    }

    private async void OpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        var file = await LibraryPicker.PickLibraryFileAsync(WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        if (file == null) return;
        if (LibraryPicker.SwitchTo(file) is { } error) LibraryProblem(error);
    }

    private async void NewLibrary_Click(object sender, RoutedEventArgs e)
    {
        var text = new StackPanel { Spacing = 10, MaxWidth = 420 };
        foreach (var line in new[]
        {
            "TorTunes will put its library files at the top level of this folder.",
            "The folder is scanned for new files when the library opens, and whenever you press Rescan in Settings.",
            "You can also use Import to library to organise your music and move the files into the folder at the same time.",
        })
            text.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        var ask = new ContentDialog
        {
            Title = "Where is your music folder?",
            Content = text,
            PrimaryButtonText = "Choose folder…",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;

        var folder = await LibraryPicker.PickMusicFolderAsync(WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        if (folder == null) return;
        var r = Core.Home.LibraryOpener.CreateIn(Core.Home.LibraryRegistry.ForThisComputer(), folder);
        if (r.Location == null) { LibraryProblem(r.Error); return; }
        if (LibraryPicker.SwitchTo(r.Location.FilePath) is { } error) LibraryProblem(error);
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        await FolderActions.AddLibraryFolderAsync(XamlRoot); // scans it in by itself
        LoadRoots();
    }

    private async void RemoveRoot_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Core.Models.LibraryRoot root) return;
        var ok = await FolderActions.ConfirmAsync(XamlRoot, "Take this folder out of the library?",
            $"The songs in {root.Path} leave the library. Nothing is deleted: the files stay where they are, and you can add the folder again later.", "Remove");
        if (!ok) return;
        App.Library.RemoveRoot(root.Id);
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

    private void RefreshFfmpeg()
    {
        var ffmpeg = FfmpegLocator.Find();
        var release = FfmpegRelease.Current;
        FfmpegText.Text = ffmpeg != null
            ? $"✓ ffmpeg: {ffmpeg}"
            : release != null
                ? "✗ ffmpeg not found. Conversions, waveforms and identifying songs by sound need it. Use Get ffmpeg."
                : "✗ ffmpeg not found. Conversions won't work. Install it with: winget install Gyan.FFmpeg";
        // Offered whenever a published build exists: to get it, or to update the downloaded copy.
        GetFfmpegButton.Visibility = release != null ? Visibility.Visible : Visibility.Collapsed;
        GetFfmpegButton.Content = ffmpeg == null ? "Get ffmpeg" : "Update ffmpeg";
    }

    private async void GetFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        if (FfmpegRelease.Current is not { } release) return;
        GetFfmpegButton.IsEnabled = false;
        FfmpegProgress.IsActive = true;
        FfmpegProgress.Visibility = Visibility.Visible;
        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TorTunes");
            var folder = FfmpegLocator.DownloadedFolder ?? Path.Combine(App.DataFolder, "ffmpeg");
            await new FfmpegInstaller(http).InstallAsync(release, folder);
            App.MainWindow.ShowInfo($"ffmpeg {release.Version} installed.");
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Couldn't get ffmpeg");
        }
        finally
        {
            FfmpegProgress.IsActive = false;
            FfmpegProgress.Visibility = Visibility.Collapsed;
            GetFfmpegButton.IsEnabled = true;
            RefreshFfmpeg();
        }
    }

    private void BuildLicenceList()
    {
        LicenceList.Children.Clear();
        void AddGroup(string title, IEnumerable<Component> items)
        {
            LicenceList.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 6, 0, 0), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            foreach (var c in items)
            {
                var line = new StackPanel { Spacing = 0 };
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                head.Children.Add(new HyperlinkButton { Content = c.Name, NavigateUri = new Uri(c.Url), Padding = new Thickness(0) });
                head.Children.Add(new TextBlock { Text = c.Licence, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 });
                line.Children.Add(head);
                if (c.Note.Length > 0) line.Children.Add(new TextBlock { Text = c.Note, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.65 });
                LicenceList.Children.Add(line);
            }
        }
        AddGroup("Built with", AboutInfo.Components);
        AddGroup("Online services (only when you ask for a lookup)", AboutInfo.Services);
    }

    private void OpenNotices_Click(object sender, RoutedEventArgs e)
    {
        var path = AboutInfo.NoticesPath(AppContext.BaseDirectory);
        if (File.Exists(path)) App.Platform.OpenTextFile(path);
        else App.MainWindow.ShowError("The licence file isn't next to the app. It is THIRD-PARTY-NOTICES.md in the TorTunes repository.");
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) =>
        App.Platform.OpenFolder(Path.GetDirectoryName(App.Library.Db.FilePath)!);

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var logs = Path.Combine(App.DataFolder, "logs");
        Directory.CreateDirectory(logs);
        App.Platform.OpenFolder(logs);
    }
}
