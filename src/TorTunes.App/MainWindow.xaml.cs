using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TorTunes.App.Services;
using TorTunes.App.Views;
using TorTunes.Core.Models;
using Windows.System;

namespace TorTunes.App;

/// <summary>A page that has a track selection (for Ctrl+I and similar shortcuts).</summary>
public interface ITrackSelectionSource
{
    IReadOnlyList<Track> SelectedTracks { get; }
}

public sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private Action? _noticeAction;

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
            if (e.PropertyName == nameof(LibraryService.Status)) StatusText.Text = App.Library.Status;
        };
        App.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerService.LastError) && App.Player.LastError != null)
                ShowError(App.Player.LastError, "Can't play");
        };

        _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); if (NoticeBar.Severity == InfoBarSeverity.Success) NoticeBar.IsOpen = false; };
        NoticeAction.Click += (_, _) => { NoticeBar.IsOpen = false; _noticeAction?.Invoke(); };

        AddShortcut(VirtualKey.Space, VirtualKeyModifiers.None, () => App.Player.PlayPauseCommand.Execute(null), skipWhenTyping: true);
        AddShortcut(VirtualKey.Z, VirtualKeyModifiers.Control, () => _ = TagActions.UndoAsync(), skipWhenTyping: true);
        AddShortcut(VirtualKey.I, VirtualKeyModifiers.Control, EditSelection, skipWhenTyping: false);
        AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard), skipWhenTyping: false);
        AddShortcut(VirtualKey.Right, VirtualKeyModifiers.Control, () => App.Player.NextCommand.Execute(null), skipWhenTyping: true);
        AddShortcut(VirtualKey.Left, VirtualKeyModifiers.Control, () => App.Player.PreviousCommand.Execute(null), skipWhenTyping: true);
        Content.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        TrackMenu.Extensions.Add(tracks => TrackMenu.Item(tracks.Count == 1 ? "Get Info" : $"Get Info ({tracks.Count} songs)", "",
            () => _ = TagActions.EditAsync(Content.XamlRoot, tracks)));
        TrackMenu.Extensions.Add(PresetsMenu);

        App.Sync.PresetsChanged += (_, _) => RebuildSidebar();
        App.Sync.ConnectionChanged += (_, _) => RebuildSidebar();
        App.Sync.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SyncService.SyncingPresetId)) RebuildSidebar(); };
        RebuildSidebar();

        Nav.SelectedItem = AlbumsItem;
    }

    /// <summary>The master's context menu shows which presets include it (SPEC §8).</summary>
    private MenuFlyoutItemBase PresetsMenu(IReadOnlyList<Track> tracks)
    {
        var including = App.Sync.PresetsIncluding(tracks);
        if (App.Sync.Presets.Count == 0) return new MenuFlyoutItem { Text = "Not in any sync preset", IsEnabled = false, Icon = new FontIcon { Glyph = "" } };
        var sub = new MenuFlyoutSubItem { Text = including.Count == 0 ? "Not in any sync preset" : $"In {including.Count} sync preset{(including.Count == 1 ? "" : "s")}", Icon = new FontIcon { Glyph = "" } };
        foreach (var p in App.Sync.Presets)
        {
            var on = including.Any(x => x.Id == p.Id);
            var item = new ToggleMenuFlyoutItem { Text = p.Name, IsChecked = on };
            var preset = p;
            item.Click += (_, _) => Reveal("preset:" + preset.Id, preset.Id);
            sub.Items.Add(item);
        }
        return sub;
    }

    // ---------- sidebar: devices / presets ----------

    private readonly List<object> _dynamicItems = [];

    private void RebuildSidebar()
    {
        var selectedTag = (Nav.SelectedItem as NavigationViewItem)?.Tag as string;
        foreach (var i in _dynamicItems) Nav.MenuItems.Remove(i);
        _dynamicItems.Clear();

        void Add(object item) { _dynamicItems.Add(item); Nav.MenuItems.Add(item); }

        Add(new NavigationViewItemHeader { Content = "Devices" });
        foreach (var p in App.Sync.Presets)
        {
            var connected = App.Sync.IsConnected(p);
            var syncing = App.Sync.SyncingPresetId == p.Id;
            var item = new NavigationViewItem
            {
                Content = p.Name,
                Tag = "preset:" + p.Id,
                Icon = new FontIcon { Glyph = syncing ? "" : "", Opacity = connected ? 1 : 0.45 },
            };
            ToolTipService.SetToolTip(item, syncing ? "Syncing…" : connected ? "Connected" : "Not connected");
            if (connected) item.InfoBadge = new InfoBadge { Style = (Style)Application.Current.Resources["SuccessDotInfoBadgeStyle"] };
            Add(item);
        }
        Add(new NavigationViewItem { Content = "Add sync preset…", Tag = "newpreset", Icon = new FontIcon { Glyph = "" } });

        if (selectedTag != null)
        {
            var again = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == selectedTag);
            if (again != null && !ReferenceEquals(Nav.SelectedItem, again)) { _suppressNav = true; Nav.SelectedItem = again; _suppressNav = false; }
        }
    }

    private bool _suppressNav;

    private async Task NewPresetAsync()
    {
        var preset = new Sync.Models.Preset();
        var dlg = new PresetEditorDialog(preset, isNew: true) { XamlRoot = Content.XamlRoot };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        dlg.ApplyTo(preset);
        App.Sync.Save(preset);
        Reveal("preset:" + preset.Id, preset.Id);
    }

    /// <summary>Shows a track's master in the Songs list (from the device view or elsewhere).</summary>
    public void RevealTrack(Track t)
    {
        if (SearchText.Length > 0) SearchBox.Text = "";
        Reveal("songs", t.Id);
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers mods, Action action, bool skipWhenTyping)
    {
        var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
        acc.Invoked += (_, a) =>
        {
            if (skipWhenTyping && FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox or AutoSuggestBox or RichEditBox or PasswordBox) return;
            action();
            a.Handled = true;
        };
        Content.KeyboardAccelerators.Add(acc);
    }

    private void EditSelection()
    {
        if (ContentFrame.Content is ITrackSelectionSource { SelectedTracks.Count: > 0 } src)
            _ = TagActions.EditAsync(Content.XamlRoot, src.SelectedTracks);
    }

    // ---------- notices ----------

    public void ShowError(string message, string? title = null) => Notice(InfoBarSeverity.Error, title ?? "", message, null, null);

    public void ShowInfo(string message, string? actionText = null, Action? action = null) =>
        Notice(InfoBarSeverity.Success, "", message, actionText, action);

    private void Notice(InfoBarSeverity severity, string title, string message, string? actionText, Action? action)
    {
        NoticeBar.Severity = severity;
        NoticeBar.Title = title;
        NoticeBar.Message = message;
        _noticeAction = action;
        NoticeAction.Content = actionText;
        NoticeAction.Visibility = actionText == null ? Visibility.Collapsed : Visibility.Visible;
        NoticeBar.IsOpen = true;
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(action != null ? 10 : 5);
        _noticeTimer.Start();
    }

    public void ShowBusy(string message)
    {
        BusyText.Text = message;
        BusyBar.IsOpen = true;
    }

    public void HideBusy() => BusyBar.IsOpen = false;

    // ---------- navigation ----------

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }
        if (_suppressNav) return;
        var parameter = _pendingParameter;
        _pendingParameter = null;
        if (args.SelectedItem is not NavigationViewItem item) return;
        var tag = item.Tag as string;
        if (tag == "newpreset")
        {
            // Not a page: open the dialog and go back to where we were.
            _suppressNav = true;
            Nav.SelectedItem = args.SelectedItem == item && _lastPageItem != null ? _lastPageItem : AlbumsItem;
            _suppressNav = false;
            _ = NewPresetAsync();
            return;
        }
        _lastPageItem = item;
        if (tag?.StartsWith("preset:") == true) parameter ??= tag["preset:".Length..];
        NavigateTo(tag, parameter);
    }

    private NavigationViewItem? _lastPageItem;

    /// <summary>Navigates by sidebar tag. Tags: albums, artists, songs.</summary>
    public void NavigateTo(string? tag, object? parameter = null)
    {
        var page = tag switch
        {
            "albums" => typeof(AlbumsPage),
            "artists" => typeof(ArtistsPage),
            _ when tag?.StartsWith("preset:") == true => typeof(DevicePage),
            _ => typeof(SongsPage),
        };
        if (page == typeof(DevicePage)) parameter ??= tag!["preset:".Length..];
        ContentFrame.Navigate(page, parameter, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
    }

    /// <summary>Selects the sidebar item with this tag and navigates (used to reveal things from other views).</summary>
    public void Reveal(string tag, object? parameter)
    {
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag);
        if (item != null && !ReferenceEquals(Nav.SelectedItem, item))
        {
            _pendingParameter = parameter;
            Nav.SelectedItem = item;
            return;
        }
        NavigateTo(tag, parameter);
    }

    private object? _pendingParameter;

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        SearchText = sender.Text ?? "";
        SearchChanged?.Invoke(this, EventArgs.Empty);
    }
}
