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
        AppWindow.Closing += OnAppClosing;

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
        AddShortcut(VirtualKey.L, VirtualKeyModifiers.Control, LookUpSelection, skipWhenTyping: false);
        AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard), skipWhenTyping: false);
        AddShortcut(VirtualKey.Right, VirtualKeyModifiers.Control, () => App.Player.NextCommand.Execute(null), skipWhenTyping: true);
        AddShortcut(VirtualKey.Left, VirtualKeyModifiers.Control, () => App.Player.PreviousCommand.Execute(null), skipWhenTyping: true);
        Content.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        TrackMenu.Extensions.Add(tracks => TrackMenu.Item(tracks.Count == 1 ? "Get Info" : $"Get Info ({tracks.Count} songs)", "",
            () => _ = TagActions.EditAsync(Content.XamlRoot, tracks)));
        TrackMenu.Extensions.Add(tracks => TrackMenu.Item("Look Up Online…", "", () => _ = TagActions.LookUpAsync(Content.XamlRoot, tracks)));
        TrackMenu.Extensions.Add(tracks => TrackMenu.Item("Find Cover Art…", "", () => _ = TagActions.FindCoverAsync(Content.XamlRoot, tracks)));
        TrackMenu.Extensions.Add(tracks => tracks.Count(t => Core.Tags.Featuring.HasFeatured(t.Artist)) is var n and > 0
            ? TrackMenu.Item(n == 1 ? "Move Featured Artist to Title" : $"Move Featured Artists to Title ({n} songs)", "",
                () => _ = TagActions.MoveFeaturedAsync(tracks))
            : null);
        TrackMenu.Extensions.Add(PlaylistActions.Menu);
        TrackMenu.Extensions.Add(tracks => PlaylistPage.Current is { } page && ReferenceEquals(ContentFrame.Content, page)
            ? TrackMenu.Item("Remove from Playlist", "", () => page.Remove(tracks))
            : null);
        TrackMenu.Extensions.Add(PresetsMenu);
        App.Library.Playlists.Changed += (_, _) => DispatcherQueue.TryEnqueue(RebuildSidebar);

        App.Sync.PresetsChanged += (_, _) => RebuildSidebar();
        App.Sync.ConnectionChanged += (_, _) => RebuildSidebar();
        App.Sync.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SyncService.SyncingPresetId)) RebuildSidebar(); };
        LibraryHeaderGrid.Children.Insert(0, SectionToggle("Library"));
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

        Add(SectionHeader("Playlists"));
        foreach (var pl in App.Library.Playlists.GetAll())
            Add(new NavigationViewItem { Content = pl.Name, Tag = "playlist:" + pl.Id, Icon = new FontIcon { Glyph = "" } });
        Add(new NavigationViewItem { Content = "New playlist…", Tag = "newplaylist", Icon = new FontIcon { Glyph = "" } });
        Add(new NavigationViewItem { Content = "Import .m3u8…", Tag = "importplaylist", Icon = new FontIcon { Glyph = "" } });

        Add(SectionHeader("Devices"));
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
        ApplySectionVisibility();
    }

    // ---------- sidebar: collapsible sections ----------

    private readonly Dictionary<string, (Button Toggle, FontIcon Chevron)> _sections = [];

    /// <summary>Which section a sidebar item belongs to, from its tag; null for headers.</summary>
    private static string? SectionOf(object item) => (item as NavigationViewItem)?.Tag is not string tag ? null : tag switch
    {
        "newplaylist" or "importplaylist" => "Playlists",
        "newpreset" => "Devices",
        _ when tag.StartsWith("playlist:") => "Playlists",
        _ when tag.StartsWith("preset:") => "Devices",
        _ => "Library",
    };

    /// <summary>A section header (same template as Library's) whose name collapses or expands the section.</summary>
    private NavigationViewItemHeader SectionHeader(string section) => new()
    {
        Template = LibraryHeader.Template,
        IsEnabled = true,
        IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Content = new Grid { Width = 198, Children = { SectionToggle(section) } },
    };

    /// <summary>The clickable section name with a small arrow: down when open, right when collapsed.</summary>
    private Button SectionToggle(string section)
    {
        var chevron = new FontIcon { FontSize = 10, Margin = new Thickness(8, 1, 0, 0), Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["NavigationViewItemHeaderForeground"] };
        var button = new Button
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 2, 6, 2),
            Margin = new Thickness(-4, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock
                    {
                        Text = section, VerticalAlignment = VerticalAlignment.Center,
                        Style = (Style)Application.Current.Resources["NavigationViewItemHeaderTextStyle"],
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["NavigationViewItemHeaderForeground"],
                    },
                    chevron,
                },
            },
        };
        button.Click += (_, _) =>
        {
            App.Settings.SetSidebarSectionCollapsed(section, !App.Settings.SidebarSectionCollapsed(section));
            ApplySectionVisibility();
        };
        _sections[section] = (button, chevron);
        return button;
    }

    /// <summary>Hides the items of collapsed sections and turns their arrows.</summary>
    private void ApplySectionVisibility()
    {
        var collapsed = _sections.Keys.Where(App.Settings.SidebarSectionCollapsed).ToHashSet();
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>())
            if (SectionOf(item) is { } s)
                item.Visibility = collapsed.Contains(s) ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (section, (toggle, chevron)) in _sections)
        {
            var isCollapsed = collapsed.Contains(section);
            chevron.Glyph = isCollapsed ? "" : ""; // ChevronRight / ChevronDown

            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, $"{section}, {(isCollapsed ? "collapsed" : "expanded")}");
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

    private async Task NewPlaylistAsync()
    {
        var p = await PlaylistActions.NewAsync();
        if (p != null) Reveal("playlist:" + p.Id, p.Id);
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

    private void Import_Click(object sender, RoutedEventArgs e) => _ = ImportActions.RunAsync(Content.XamlRoot);

    private void LookUpSelection()
    {
        if (ContentFrame.Content is ITrackSelectionSource { SelectedTracks.Count: > 0 } src)
            _ = TagActions.LookUpAsync(Content.XamlRoot, src.SelectedTracks);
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
        if (tag is "newpreset" or "newplaylist" or "importplaylist")
        {
            // Not pages: run the command and keep the previous page selected.
            _suppressNav = true;
            Nav.SelectedItem = _lastPageItem ?? AlbumsItem;
            _suppressNav = false;
            _ = tag switch
            {
                "newpreset" => NewPresetAsync(),
                "newplaylist" => NewPlaylistAsync(),
                _ => PlaylistActions.ImportAsync(),
            };
            return;
        }
        _lastPageItem = item;
        NavigateTo(tag, parameter);
    }

    private NavigationViewItem? _lastPageItem;

    private bool _closeAfterImport;

    /// <summary>Closing during an import: ask, then stop it cleanly (after the current file) before the app quits.</summary>
    private async void OnAppClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (!ImportRunner.IsRunning || _closeAfterImport) return;
        args.Cancel = true;
        var dlg = new ContentDialog
        {
            Title = "Import in progress",
            Content = "Stop the import and quit? Songs already copied stay in your library.",
            PrimaryButtonText = "Stop and quit",
            CloseButtonText = "Keep importing",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        try
        {
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        }
        catch (Exception) { return; } // another dialog is open
        _closeAfterImport = true;
        await ImportRunner.StopAsync();
        Close();
    }

    /// <summary>The background import's progress card at the bottom of the sidebar.</summary>
    public Controls.ImportProgressCard ImportCard => ImportProgress;

    /// <summary>Navigates by sidebar tag. Tags: recent, albums, artists, genres, songs.</summary>
    public void NavigateTo(string? tag, object? parameter = null)
    {
        var page = tag switch
        {
            "recent" => typeof(RecentPage),
            "played" or "mostplayed" => typeof(PlayHistoryPage),
            "albums" => typeof(AlbumsPage),
            "artists" => typeof(ArtistsPage),
            "genres" => typeof(GenresPage),
            _ when tag?.StartsWith("preset:") == true => typeof(DevicePage),
            _ when tag?.StartsWith("playlist:") == true => typeof(PlaylistPage),
            _ => typeof(SongsPage),
        };
        if (page == typeof(DevicePage)) parameter ??= tag!["preset:".Length..];
        if (page == typeof(PlaylistPage)) parameter ??= long.Parse(tag!["playlist:".Length..]);
        if (page == typeof(PlayHistoryPage)) parameter ??= tag;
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

    private DispatcherTimer? _searchTimer;

    /// <summary>Filters after a short pause in typing so big libraries stay smooth.</summary>
    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_searchTimer == null)
        {
            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _searchTimer.Tick += (_, _) =>
            {
                _searchTimer.Stop();
                var text = SearchBox.Text ?? "";
                if (text == SearchText) return;
                SearchText = text;
                SearchChanged?.Invoke(this, EventArgs.Empty);
            };
        }
        _searchTimer.Stop();
        if (string.IsNullOrEmpty(sender.Text)) { _searchTimer.Interval = TimeSpan.FromMilliseconds(1); }
        else _searchTimer.Interval = TimeSpan.FromMilliseconds(180);
        _searchTimer.Start();
    }
}
