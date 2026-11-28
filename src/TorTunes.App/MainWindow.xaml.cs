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

        Nav.SelectedItem = AlbumsItem;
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
        var parameter = _pendingParameter;
        _pendingParameter = null;
        if (args.SelectedItem is NavigationViewItem item) NavigateTo(item.Tag as string, parameter);
    }

    /// <summary>Navigates by sidebar tag. Tags: albums, artists, songs.</summary>
    public void NavigateTo(string? tag, object? parameter = null)
    {
        var page = tag switch
        {
            "albums" => typeof(AlbumsPage),
            "artists" => typeof(ArtistsPage),
            _ => typeof(SongsPage),
        };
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
