using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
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

public sealed partial class MainWindow : Window, IAppNotices
{
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private Action? _noticeAction;
    private MediaKeys? _mediaKeys; // kept alive for the window's lifetime

    /// <summary>Current search text; pages filter on this.</summary>
    public string SearchText { get; private set; } = "";
    public event EventHandler? SearchChanged;

    /// <summary>Tells Windows the search box is not part of the title bar's caption area (no drag, no double-click maximize).</summary>
    private void UpdateTitleBarPassthrough()
    {
        try
        {
            if (SearchHost.XamlRoot == null || SearchHost.ActualWidth <= 0) return;
            var scale = SearchHost.XamlRoot.RasterizationScale;
            var b = SearchHost.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, SearchHost.ActualWidth, SearchHost.ActualHeight));
            var rect = new Windows.Graphics.RectInt32((int)(b.X * scale), (int)(b.Y * scale), (int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale));
            Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
                .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, new[] { rect });
        }
        catch (Exception) { }
    }

    public MainWindow()
    {
        App.MainWindow = this;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // The search box sits inside the title bar's drag area, where a double-click maximizes/restores the window.
        // Cut it out as a normal clickable area so double-click selects a word like in any text field.
        SearchHost.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        SearchHost.Loaded += (_, _) => UpdateTitleBarPassthrough();
        InitImmersive();
        // Media keys on any keyboard, and Windows' media panel (best effort: the app works without it).
        try { _mediaKeys = new MediaKeys(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue); }
        catch (Exception) { }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 900));
        AppWindow.SetIcon("Assets/TorTunes.ico");
        AppWindow.Closing += OnAppClosing;
        ClickAway.Attach(RootGrid, FocusSink);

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
        SearchBox.Loaded += (_, _) => HideBuiltInSearchClear();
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
        TrackMenu.Extensions.Add(tracks =>
        {
            // All favorites already → offer to remove; otherwise add (the rest).
            var all = tracks.All(App.Favorites.IsFavorite);
            var what = tracks.Count == 1 ? "" : $" ({tracks.Count} songs)";
            return TrackMenu.Item(all ? $"Remove from Favorites{what}" : $"Add to Favorites{what}", all ? "" : "",
                () => App.Favorites.Set(Core.Data.FavoriteType.Track, tracks.Select(t => t.Uid), !all));
        });
        TrackMenu.Extensions.Add(PlaylistActions.Menu);
        TrackMenu.Extensions.Add(tracks => PlaylistPage.Current is { } page && ReferenceEquals(ContentFrame.Content, page)
            ? TrackMenu.Item("Remove from Playlist", "", () => page.Remove(tracks))
            : null);
        TrackMenu.Extensions.Add(PresetsMenu);
        App.Library.Playlists.Changed += (_, _) => DispatcherQueue.TryEnqueue(RebuildSidebar);

        App.Sync.PresetsChanged += (_, _) => RebuildSidebar();
        App.Sync.ConnectionChanged += (_, _) => RebuildSidebar();
        App.Sync.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SyncService.SyncingPresetId)) RebuildSidebar(); };
        SyncActions.SyncAllRunningChanged += (_, _) => RebuildSidebar();
        LibraryHeaderGrid.Children.Insert(0, SectionToggle("Library"));
        ApplyLibraryItems();
        RebuildSidebar();

        Nav.SelectedItem = DefaultItem();
    }

    // ---------- sidebar: Library pages (chosen in Settings → Customize sidebar) ----------

    private readonly Dictionary<string, NavigationViewItem> _libraryItems = [];

    /// <summary>Shows the Library pages the user turned on, in the order they chose, right under the Library header.</summary>
    public void ApplyLibraryItems()
    {
        foreach (var item in _libraryItems.Values) Nav.MenuItems.Remove(item);
        var at = Nav.MenuItems.IndexOf(LibraryHeader) + 1;
        foreach (var (entry, on) in SidebarLayout.Parse(App.Settings.SidebarLibrary))
        {
            if (!_libraryItems.TryGetValue(entry.Tag, out var item))
                _libraryItems[entry.Tag] = item = new NavigationViewItem { Content = entry.Title, Tag = entry.Tag, Icon = new FontIcon { Glyph = entry.Glyph } };
            if (on) Nav.MenuItems.Insert(at++, item);
        }
        // A page that was just turned off can't be where "go back" lands.
        if (_lastPageItem != null && _libraryItems.ContainsValue(_lastPageItem) && !Nav.MenuItems.Contains(_lastPageItem)) _lastPageItem = null;
        ApplySectionVisibility();
    }

    /// <summary>Where the app starts, and where "go back" lands: Albums if it's on, otherwise the first page that is.</summary>
    private NavigationViewItem DefaultItem() =>
        (_libraryItems.TryGetValue("albums", out var albums) && Nav.MenuItems.Contains(albums) ? albums : null)
        ?? Nav.MenuItems.OfType<NavigationViewItem>().First(i => _libraryItems.ContainsValue(i));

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

        var playlistsHeader = SectionHeader("Playlists");
        var (newPlaylist, newPlaylistButton) = SidebarIconButton(new FontIcon { Glyph = "", FontSize = 12 }, "New playlist…", enabled: true, "New playlist");
        newPlaylistButton.Click += (_, _) => _ = NewPlaylistAsync();
        ((Grid)playlistsHeader.Content).Children.Add(newPlaylist);
        Add(playlistsHeader);
        foreach (var pl in App.Library.Playlists.GetAll())
        {
            var plItem = new NavigationViewItem { Content = pl.Name, Tag = "playlist:" + pl.Id, Icon = new FontIcon { Glyph = "" }, AllowDrop = true };
            // Drop songs, albums, artists or genres here to add them to the playlist.
            var target = pl;
            plItem.DragOver += (_, e) => TrackDrag.Highlight(plItem, TrackDrag.Over(e, $"Add to {target.Name}"));
            plItem.DragLeave += (_, _) => TrackDrag.Highlight(plItem, false);
            plItem.Drop += (_, e) => { TrackDrag.Highlight(plItem, false); if (TrackDrag.Dropped(e) is { Count: > 0 } tracks) _ = PlaylistActions.Add(target, tracks); };
            Add(plItem);
        }
        Add(new NavigationViewItem { Content = "Import .m3u8…", Tag = "importplaylist", Icon = new FontIcon { Glyph = "" } });

        var devicesHeader = SectionHeader("Devices");
        ((Grid)devicesHeader.Content).Children.Add(SyncAllButton());
        Add(devicesHeader);
        foreach (var p in App.Sync.Presets)
        {
            var connected = App.Sync.IsConnected(p);
            var syncing = App.Sync.SyncingPresetId == p.Id;
            var name = new TextBlock { Text = p.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 30, 0) };
            var row = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { name } };
            var item = new NavigationViewItem
            {
                Content = row,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Tag = "preset:" + p.Id,
                Icon = new FontIcon { Glyph = syncing ? "" : "", Opacity = connected ? 1 : 0.45 },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, p.Name);
            // On the name (not the whole row) so it doesn't cover the sync button's own tooltip.
            ToolTipService.SetToolTip(name, syncing ? "Syncing…" : connected ? "Connected" : p.Destination.IsChosen ? "Not connected" : TorTunes.Sync.Models.Destination.ChooseText);
            if (connected) item.InfoBadge = new InfoBadge { Style = (Style)Application.Current.Resources["SuccessDotInfoBadgeStyle"] };
            if (connected) AddRowSyncButton(item, row, p, syncing);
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

    // ---------- sidebar: sync buttons ----------

    private const string SyncGlyph = "";

    /// <summary>A small icon button in the Library header's + style. The tooltip sits on a wrapper so it still shows when the button is greyed out.</summary>
    private static (Border Wrapper, Button Button) SidebarIconButton(UIElement icon, string tooltip, bool enabled, string automationName)
    {
        var button = new Button
        {
            Padding = new Thickness(7, 5, 7, 5),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = enabled,
            Content = icon,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, automationName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(button, tooltip);
        var wrapper = new Border
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = button,
        };
        ToolTipService.SetToolTip(wrapper, tooltip);
        return (wrapper, button);
    }

    /// <summary>The sync icon, turning while <paramref name="spinning"/>.</summary>
    private static FontIcon SyncIcon(bool spinning)
    {
        var icon = new FontIcon { Glyph = SyncGlyph, FontSize = 12 };
        if (!spinning) return icon;
        icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var rotate = new Microsoft.UI.Xaml.Media.RotateTransform();
        icon.RenderTransform = rotate;
        var spin = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0, To = 360, Duration = TimeSpan.FromSeconds(1.2),
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(spin, rotate);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(spin, "Angle");
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { spin } };
        icon.Loaded += (_, _) => story.Begin();
        icon.Unloaded += (_, _) => story.Stop();
        return icon;
    }

    /// <summary>"Sync all devices" next to the Devices heading: every connected preset, one after another.</summary>
    private Border SyncAllButton()
    {
        var running = SyncActions.SyncAllRunning;
        var busy = App.Sync.SyncingPresetId != null;
        var connected = SyncActions.ConnectedPresets().Count;
        var tooltip = running ? "Syncing all devices…"
            : busy ? "Sync all devices (wait for the current sync to finish)"
            : connected == 0 ? (App.Sync.Presets.Count == 0 ? "Sync all devices (add a sync preset first)" : "Sync all devices (no device with a sync preset is connected)")
            : "Sync all devices";
        // While running it stays clickable-looking but ignores clicks, so the spinning icon isn't greyed out.
        var (wrapper, button) = SidebarIconButton(SyncIcon(running), tooltip, enabled: running || (!busy && connected > 0), "Sync all devices");
        button.Click += (_, _) => { if (!SyncActions.SyncAllRunning) _ = SyncActions.SyncAllAsync(Content.XamlRoot); };
        return wrapper;
    }

    /// <summary>A sync button on the right of a connected device's row: shown on hover, and always while that device syncs.</summary>
    private void AddRowSyncButton(NavigationViewItem item, Grid row, Sync.Models.Preset preset, bool syncing)
    {
        var busy = App.Sync.SyncingPresetId != null || SyncActions.SyncAllRunning;
        var tooltip = syncing ? $"Syncing {preset.Name}…" : busy ? $"Sync {preset.Name} (wait for the current sync to finish)" : $"Sync {preset.Name}";
        var (wrapper, button) = SidebarIconButton(SyncIcon(syncing), tooltip, enabled: syncing || !busy, $"Sync {preset.Name}");
        wrapper.Margin = new Thickness(0, 0, -6, 0);
        wrapper.Opacity = syncing ? 1 : 0;
        var id = preset.Id;
        button.Click += async (_, _) =>
        {
            if (App.Sync.SyncingPresetId != null || SyncActions.SyncAllRunning) return; // already syncing: do nothing
            if (App.Sync.Store.GetPreset(id) is not { } p) return;
            button.IsEnabled = false;
            var start = await SyncActions.StartAsync(Content.XamlRoot, p);
            if (start.Session == null) button.IsEnabled = true; // nothing started (up to date, no space, cancelled)
        };
        if (!syncing)
        {
            item.PointerEntered += (_, _) => wrapper.Opacity = 1;
            item.PointerExited += (_, _) => wrapper.Opacity = 0;
            item.PointerCanceled += (_, _) => wrapper.Opacity = 0;
            button.GotFocus += (_, _) => wrapper.Opacity = 1; // keyboard users can still find it
            button.LostFocus += (_, _) => wrapper.Opacity = 0;
        }
        row.Children.Add(wrapper);
    }

    // ---------- sidebar: collapsible sections ----------

    private readonly Dictionary<string, (Button Toggle, FontIcon Chevron)> _sections = [];

    /// <summary>Which section a sidebar item belongs to, from its tag; null for headers.</summary>
    private static string? SectionOf(object item) => (item as NavigationViewItem)?.Tag is not string tag ? null : tag switch
    {
        "importplaylist" => "Playlists",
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
        if (tag is "newpreset" or "importplaylist")
        {
            // Not pages: run the command and keep the previous page selected.
            _suppressNav = true;
            Nav.SelectedItem = _lastPageItem ?? DefaultItem();
            _suppressNav = false;
            _ = tag switch
            {
                "newpreset" => NewPresetAsync(),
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

    /// <summary>Navigates by sidebar tag. Tags: recent, played, mostplayed, favorites, albums, artists, genres, songs.</summary>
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
        if (tag == "favorites") parameter ??= "favorites"; // the Songs list, favorites only
        _currentTag = tag ?? "songs";
        ContentFrame.Navigate(page, parameter, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
        PendingReveal = null; // the page has read it in OnNavigatedTo
    }

    private string? _currentTag;

    /// <summary>Where you are now, recorded when playback starts so the player bar can take you back here.</summary>
    public PlaySource? CurrentPlaySource() =>
        _currentTag == null || ContentFrame.Content is SettingsPage || BigCover.IsOpen ? null  // the big cover view's songs: their album
            : new PlaySource(_currentTag, (ContentFrame.Content as IPlaySourcePage)?.PlaySourceDetail);

    /// <summary>Opens the big cover view of the playing song.</summary>
    public void ShowBigCover(FrameworkElement? from = null)
    {
        if (App.Player.CurrentTrack != null) BigCover.Open(from);
    }

    /// <summary>The song the page being opened should scroll to and select (only during that navigation).</summary>
    public PendingReveal? PendingReveal { get; private set; }

    /// <summary>Goes to where the playing song was started from, scrolled to the song (or its album).</summary>
    public void ShowPlaying(Core.Models.Track t)
    {
        var (tag, parameter) = PlayNav.Destination(App.Player.Source, t);
        PendingReveal = new PendingReveal(t.Id, Core.Library.Grouping.AlbumKey(t));
        Reveal(tag, parameter);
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
        // A page turned off in the sidebar still opens (e.g. from the player bar), with nothing highlighted.
        if (item == null && Nav.SelectedItem != null) { _suppressNav = true; Nav.SelectedItem = null; _suppressNav = false; }
        NavigateTo(tag, parameter);
    }

    private object? _pendingParameter;

    private DispatcherTimer? _searchTimer;

    /// <summary>Hides the box's own clear button (it only shows with focus) so ours is the only X.</summary>
    private void HideBuiltInSearchClear()
    {
        SearchBox.ApplyTemplate();
        void Walk(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is Button { Name: "DeleteButton" } b) { b.Opacity = 0; b.IsHitTestVisible = false; b.Width = 0; }
                else Walk(c);
            }
        }
        Walk(SearchBox);
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Filters after a short pause in typing so big libraries stay smooth.</summary>
    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        SearchClearButton.Visibility = string.IsNullOrEmpty(sender.Text) ? Visibility.Collapsed : Visibility.Visible;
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
