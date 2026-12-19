using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Home;

namespace TorTunes.App.Services;

/// <summary>Picking a library, and switching to another one.</summary>
public static class LibraryPicker
{
    /// <summary>The note shown before the folder picker when making a new library. True if the person chose to go on.</summary>
    public static async Task<bool> ConfirmNewLibraryAsync(XamlRoot root)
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
            XamlRoot = root,
        };
        return await ask.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>"Where's your music folder?" Returns the folder, or null if cancelled.</summary>
    public static async Task<string?> PickMusicFolderAsync(nint hwnd)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { CommitButtonText = "Use this folder" };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    /// <summary>Pick an existing library file. Returns its path, or null if cancelled.</summary>
    public static async Task<string?> PickLibraryFileAsync(nint hwnd)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(LibraryFile.Extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>
    /// Opening a library switches to it: it is remembered as the one to open next, then TorTunes restarts into it
    /// (nothing is merged into the library that is open now). Returns an error text, or null when the restart began.
    /// </summary>
    public static string? SwitchTo(string libraryFile)
    {
        var r = LibraryOpener.Open(LibraryRegistry.ForThisComputer(), libraryFile);
        if (r.Location == null) return r.Error;
        if (App.Library.Location?.Info.Id == r.Location.Info.Id) return null; // already open
        App.Restart();
        return null;
    }
}

/// <summary>
/// The first window when TorTunes has no library to open: New library, or Open library. It also asks for help when a
/// remembered library can't be found (its disk isn't connected, or it moved).
/// </summary>
public sealed class LibraryChooser : Window
{
    private readonly TaskCompletionSource<LibraryLocation?> _done = new();
    private readonly LibraryRegistry _registry;
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
    private readonly StackPanel _buttons = new() { Spacing = 8 };
    private KnownLibrary? _missing;
    private bool _finished;
    private readonly Microsoft.UI.Xaml.DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(3) };

    private LibraryChooser(LibraryRegistry registry, StartResult start)
    {
        _registry = registry;
        Title = "TorTunes";
        ExtendsContentIntoTitleBar = false;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(520, 420));
        SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        Content = new StackPanel
        {
            Padding = new Thickness(32), Spacing = 16, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 440,
            Children =
            {
                new TextBlock { Text = "TorTunes", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                _message,
                _buttons,
            },
        };
        Show(start);
        // Waiting for a missing library: look only at that one remembered file, so plugging the disk in (or a network drive
        // connecting) carries on by itself. No other disk is read.
        _watch.Tick += (_, _) => { if (_missing != null && !_finished && File.Exists(_missing.FilePath)) _ = Retry(); };
        Closed += (_, _) => { _finished = true; _watch.Stop(); _done.TrySetResult(null); };
    }

    /// <summary>Shows the window and waits. Null means the person closed it without choosing.</summary>
    public static Task<LibraryLocation?> ShowAsync(LibraryRegistry registry, StartResult start)
    {
        var w = new LibraryChooser(registry, start);
        w.Activate();
        return w._done.Task;
    }

    private void Show(StartResult start)
    {
        _missing = start.Kind == StartKind.NotFound ? start.Missing : null;
        if (_missing != null) _watch.Start(); else _watch.Stop();
        _buttons.Children.Clear();
        if (_missing != null)
        {
            _message.Text = $"TorTunes can't find your library \"{_missing.Name}\" at\n{_missing.FilePath}\n\nIs the disk or network drive connected? If it has moved (for example to a backup disk), point TorTunes to the library file. Your songs, playlists and hearts come with it.";
            AddButton("Try again", () => Retry(manual: true), accent: true);
            AddButton("Locate library file…", () => OpenExisting(), accent: false);
            AddButton("New library…", NewLibrary, accent: false);
        }
        else
        {
            _message.Text = start.Message.Length > 0 ? start.Message : "Welcome. Your music stays where it is; TorTunes only adds a small library file to your music folder.";
            AddButton("New library…", NewLibrary, accent: true);
            AddButton("Open library…", () => OpenExisting(), accent: false);
        }
    }

    private void AddButton(string text, Func<Task> click, bool accent)
    {
        var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 10, 12, 10) };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += async (_, _) =>
        {
            try { await click(); }
            catch (Exception ex) { App.LogError(ex); _message.Text = "Something went wrong: " + ex.Message; }
        };
        _buttons.Children.Add(b);
    }

    private Task Retry(bool manual = false)
    {
        var s = LibraryOpener.Start(_registry);
        if (s.Kind == StartKind.Open) Finish(s.Location);
        else if (!_finished) { Show(s); if (manual) _message.Text = "Still not found.\n\n" + _message.Text; }
        return Task.CompletedTask;
    }

    private async Task NewLibrary()
    {
        if (!await LibraryPicker.ConfirmNewLibraryAsync(Content.XamlRoot)) return;
        var folder = await LibraryPicker.PickMusicFolderAsync(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (folder == null) return;
        var r = LibraryOpener.CreateIn(_registry, folder);
        if (r.Location != null) Finish(r.Location); else _message.Text = r.Error;
    }

    private async Task OpenExisting()
    {
        var file = await LibraryPicker.PickLibraryFileAsync(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (file == null) return;
        var r = LibraryOpener.Open(_registry, file);
        if (r.Location != null) Finish(r.Location); else _message.Text = r.Error;
    }

    private void Finish(LibraryLocation? location)
    {
        if (_finished) return;
        _finished = true;
        _done.TrySetResult(location);
        Close();
    }
}
