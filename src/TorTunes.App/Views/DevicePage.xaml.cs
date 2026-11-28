using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.App.Views;

/// <summary>A preset's device view (SPEC §8): storage, selection, contents, sync progress, logs.</summary>
public sealed partial class DevicePage : Page
{
    private Preset _preset = null!;
    private SelectionTree? _tree;
    private readonly ObservableCollection<SelectionRow> _rows = [];
    private DestinationSnapshot? _snapshot;
    private SyncPlan? _plan;
    private List<ContentRow> _contents = [];
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private int _planVersion;
    private CancellationTokenSource? _syncCts;
    private string? _lastLog;
    private readonly ObservableCollection<ProgressRow> _progressRows = [];
    private readonly Dictionary<PlanItem, ProgressRow> _progressByItem = [];

    public DevicePage()
    {
        InitializeComponent();
        Tree.ItemsSource = _rows;
        ProgressList.ItemsSource = _progressRows;
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            App.Sync.Save(_preset);
            await RefreshPlanAsync();
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var preset = App.Sync.Store.GetPreset((string)e.Parameter);
        if (preset == null) { App.MainWindow.NavigateTo("albums"); return; }
        _preset = preset;
        App.Sync.ConnectionChanged += OnConnectionChanged;
        App.Library.Changed += OnLibraryChanged;
        App.Sync.Playlists.Changed += OnLibraryChanged;
        UpdateHeader();
        BuildTree();
        await RefreshPlanAsync(newSnapshot: true);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Sync.ConnectionChanged -= OnConnectionChanged;
        App.Library.Changed -= OnLibraryChanged;
        App.Sync.Playlists.Changed -= OnLibraryChanged;
        if (_saveTimer.IsEnabled) { _saveTimer.Stop(); App.Sync.Save(_preset); }
    }

    private async void OnConnectionChanged(object? sender, EventArgs e)
    {
        UpdateHeader();
        await RefreshPlanAsync(newSnapshot: true);
    }

    private async void OnLibraryChanged(object? sender, EventArgs e)
    {
        if (_syncCts != null) return; // don't rebuild under a running sync
        BuildTree();
        await RefreshPlanAsync();
    }

    private bool Connected => App.Sync.IsConnected(_preset) || VolumeInfo.Resolve(_preset.Destination) != null;

    private void UpdateHeader()
    {
        NameText.Text = _preset.Name;
        var connected = Connected;
        ConnectedText.Text = connected ? "Connected" : "Not connected";
        ConnectedBadge.Background = (Brush)Application.Current.Resources[connected ? "SystemFillColorSuccessBackgroundBrush" : "SystemFillColorNeutralBackgroundBrush"];
        var root = VolumeInfo.Resolve(_preset.Destination);
        var where = root != null ? SyncPlanner.TargetDir(root, _preset) : _preset.Destination.DisplayName;
        var p = _preset.Profile;
        DestText.Text = $"{where}  ·  FLAC, max {p.MaxBitDepth}-bit / {p.MaxSampleRate / 1000.0:0.#} kHz" +
                        (_preset.CoverMode == CoverMode.Resize ? $"  ·  covers ≤ {_preset.CoverMaxPx} px" : "");
        SyncButton.IsEnabled = connected && _syncCts == null && App.Sync.SyncingPresetId == null;
    }

    // ---------------- selection tree ----------------

    private void BuildTree()
    {
        var expanded = _tree == null ? [] : AllNodes(_tree).Where(n => n.IsExpanded).Select(n => n.Kind + "|" + n.Key).ToHashSet();
        _tree = SelectionTree.Build(App.Library.AllTracks, App.Sync.Playlists.GetAll(), _preset.Selection);
        foreach (var n in AllNodes(_tree))
            if (expanded.Contains(n.Kind + "|" + n.Key)) n.IsExpanded = true;
        RebuildRows();
    }

    private static IEnumerable<SelectionNode> AllNodes(SelectionTree t)
    {
        IEnumerable<SelectionNode> Walk(SelectionNode n) => new[] { n }.Concat(n.Children.SelectMany(Walk));
        return t.Roots.SelectMany(Walk);
    }

    private void RebuildRows()
    {
        _rows.Clear();
        if (_tree == null) return;
        foreach (var n in _tree.Visible(TreeFilter.Text)) _rows.Add(new SelectionRow(n));
        UpdateSelectionSummary();
    }

    private void Tree_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SelectionRow row || !row.Node.HasChildren) return;
        // Expand/collapse in place so the list doesn't jump.
        row.Node.IsExpanded = !row.Node.IsExpanded;
        row.Refresh();
        int index = _rows.IndexOf(row);
        if (row.Node.IsExpanded)
        {
            var add = new List<SelectionNode>();
            void Collect(SelectionNode n) { foreach (var c in n.Children) { add.Add(c); if (c.IsExpanded) Collect(c); } }
            Collect(row.Node);
            for (int i = 0; i < add.Count; i++) _rows.Insert(index + 1 + i, new SelectionRow(add[i]));
        }
        else
        {
            while (index + 1 < _rows.Count && _rows[index + 1].Node.Depth > row.Node.Depth) _rows.RemoveAt(index + 1);
        }
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_tree == null || (sender as CheckBox)?.Tag is not SelectionRow row) return;
        _tree.Toggle(row.Node);
        foreach (var r in _rows) r.Refresh();
        _preset.Selection = _tree.ToSelection();
        UpdateSelectionSummary();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void TreeFilter_TextChanged(object sender, TextChangedEventArgs e) => RebuildRows();

    private void UpdateSelectionSummary()
    {
        if (_tree == null) return;
        int songs = _tree.Artists.Leaves().Count(l => l.State == CheckState.Checked);
        int lists = _tree.Playlists.Children.Count(p => p.State == CheckState.Checked);
        SelectionSummary.Text = $"{songs:N0} songs" + (lists > 0 ? $" + {lists} playlist{(lists == 1 ? "" : "s")}" : "");
    }

    // ---------------- plan, storage, contents ----------------

    private async Task RefreshPlanAsync(bool newSnapshot = false)
    {
        int version = ++_planVersion;
        PlanBusy.IsActive = true;
        try
        {
            if (!Connected)
            {
                _plan = null;
                Storage.Visibility = Visibility.Collapsed;
                StorageMessage.Visibility = Visibility.Visible;
                StorageMessage.Text = _preset.Destination.Kind == DestinationKind.Volume
                    ? $"Insert \"{_preset.Destination.DisplayName}\" to see its storage and sync."
                    : $"The folder {_preset.Destination.FolderPath} isn't available.";
                ShowOfflineContents();
                return;
            }
            if (newSnapshot || _snapshot == null) _snapshot = await App.Sync.SnapshotAsync(_preset);
            var plan = await App.Sync.PlanAsync(_preset, _snapshot);
            if (version != _planVersion) return; // a newer refresh started meanwhile
            _plan = plan;
            if (plan == null) return;
            Storage.Visibility = Visibility.Visible;
            StorageMessage.Visibility = Visibility.Collapsed;
            Storage.Update(plan);
            var masters = App.Library.AllTracks.GroupBy(t => Core.PathUtil.Key(t.Path)).ToDictionary(g => g.Key, g => g.First());
            _contents = plan.Items.Select(i => ContentRow.From(i, masters)).OrderBy(r => r.Item.DestPath, StringComparer.CurrentCultureIgnoreCase).ToList();
            ApplyContentsFilter();
            var pending = plan.Items.Count(i => i.Action != PlanAction.Unchanged);
            ContentsSummary.Text = pending == 0 ? "Up to date" : $"{pending:N0} changes to sync";
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ContentsSummary.Text = "Couldn't read the destination: " + ex.Message;
        }
        finally
        {
            if (version == _planVersion) PlanBusy.IsActive = false;
            UpdateHeader();
        }
    }

    private void ShowOfflineContents()
    {
        // Show what the manifest says is on the device, as last synced.
        var manifest = App.Sync.Store.GetManifest(_preset.Id);
        var byKey = App.Library.AllTracks.ToDictionary(t => Core.PathUtil.Key(t.Path));
        _contents = manifest.Where(m => m.Kind == EntryKind.Track).Select(m =>
        {
            byKey.TryGetValue(m.MasterKey, out var t);
            var item = new PlanItem { Action = PlanAction.Unchanged, Track = t, Existing = m, DestPath = m.DestPath, ExistingSize = m.OutSize,
                Decision = new FileDecision(m.Action == "converted" ? FileAction.Convert : FileAction.Copy, Core.Models.AudioCodec.Flac, m.OutBitDepth, m.OutSampleRate, "", "") };
            return ContentRow.From(item);
        }).OrderBy(r => r.Item.DestPath, StringComparer.CurrentCultureIgnoreCase).ToList();
        ApplyContentsFilter();
        ContentsSummary.Text = manifest.Count == 0 ? "" : $"{manifest.Count:N0} songs at last sync";
    }

    private void StatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyContentsFilter();

    private void ApplyContentsFilter()
    {
        if (Contents == null) return;
        IEnumerable<ContentRow> rows = StatusFilter.SelectedIndex switch
        {
            1 => _contents.Where(r => r.Status == ContentStatus.Pending),
            2 => _contents.Where(r => r.Status == ContentStatus.OutOfDate),
            3 => _contents.Where(r => r.Status == ContentStatus.WillBeRemoved),
            4 => _contents.Where(r => r.Status == ContentStatus.Converted),
            _ => _contents,
        };
        var list = rows.ToList();
        Contents.ItemsSource = list;
        ContentsEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ContentsEmpty.Text = _contents.Count == 0
            ? (_preset.Selection.IsEmpty ? "Tick artists, albums, songs or playlists on the left to choose what goes on this device." : "Nothing here yet.")
            : "Nothing matches this filter.";
    }

    private void Contents_ItemClick(object sender, ItemClickEventArgs e)
    {
        // Reveal the master in the library (SPEC §8).
        if (e.ClickedItem is ContentRow { Track: { } t }) App.MainWindow.RevealTrack(t);
    }

    public static Brush BadgeBrush(ContentStatus s) => new SolidColorBrush(s switch
    {
        ContentStatus.Synced => ColorHelper.FromArgb(0x30, 0x3B, 0x82, 0xF6),
        ContentStatus.Converted => ColorHelper.FromArgb(0x30, 0x8B, 0x5C, 0xF6),
        ContentStatus.Pending => ColorHelper.FromArgb(0x30, 0x22, 0xA0, 0x6B),
        ContentStatus.OutOfDate => ColorHelper.FromArgb(0x38, 0xF5, 0x9E, 0x0B),
        _ => ColorHelper.FromArgb(0x38, 0xE5, 0x48, 0x4D),
    });

    public static Brush BadgeForeground(ContentStatus s) =>
        (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

    // ---------------- sync ----------------

    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        if (_saveTimer.IsEnabled) { _saveTimer.Stop(); App.Sync.Save(_preset); }
        SyncButton.IsEnabled = false;
        App.MainWindow.ShowBusy("Checking the device…");
        SyncPlan? plan;
        try
        {
            _snapshot = await App.Sync.SnapshotAsync(_preset);
            plan = await App.Sync.PlanAsync(_preset, _snapshot);
        }
        finally
        {
            App.MainWindow.HideBusy();
            UpdateHeader();
        }
        if (plan == null) { App.MainWindow.ShowError("The destination isn't connected."); return; }
        _plan = plan;
        Storage.Update(plan);

        if (!plan.HasChanges)
        {
            App.MainWindow.ShowInfo($"\"{_preset.Name}\" is already up to date.");
            return;
        }
        if (!plan.Fits)
        {
            await FolderActions.ShowMessageAsync(XamlRoot, "Not enough space",
                $"This sync needs about {Format.Bytes(-plan.ProjectedFree + SyncPlan.Margin)} more than the device has free. " +
                "Untick some music, lower the conversion limits, or free up space on the device.");
            return;
        }
        if (App.Settings.SyncPreview)
        {
            var dlg = new SyncPreviewDialog(plan) { XamlRoot = XamlRoot };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        }
        await RunSyncAsync(plan);
    }

    private async Task RunSyncAsync(SyncPlan plan)
    {
        _syncCts = new CancellationTokenSource();
        _progressRows.Clear();
        _progressByItem.Clear();
        ContentsPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        DoneButton.Visibility = ViewLogButton.Visibility = Visibility.Collapsed;
        ProgressTitle.Text = $"Syncing \"{_preset.Name}\"…";
        OverallProgress.Value = 0;
        OverallProgress.IsIndeterminate = false;
        UpdateHeader();

        var progress = new Progress<SyncProgress>(p =>
        {
            OverallProgress.Maximum = Math.Max(1, p.Total);
            OverallProgress.Value = p.Done;
            CurrentFileText.Text = p.CurrentFile == null ? $"{p.Done} of {p.Total}" : $"{p.Done} of {p.Total} · {p.CurrentFile}";
            if (p.Event is not { } ev) return;
            if (!_progressByItem.TryGetValue(ev.Item, out var row))
            {
                row = new ProgressRow { Path = ev.Item.DestPath };
                _progressByItem[ev.Item] = row;
                _progressRows.Insert(0, row);
                if (_progressRows.Count > 1000) _progressRows.RemoveAt(_progressRows.Count - 1);
            }
            row.Activity = ev.Status == FileStatus.Done && ev.ActualSize > 0 ? $"{ev.Activity} · {Format.Bytes(ev.ActualSize)}" : ev.Activity;
            row.Glyph = ev.Status switch { FileStatus.Started => "", FileStatus.Done => "", FileStatus.Failed => "", _ => "" };
            row.Error = ev.Error;
        });

        try
        {
            var r = await App.Sync.RunAsync(plan, progress, _syncCts.Token);
            _lastLog = r.LogPath;
            ProgressTitle.Text = r.Cancelled ? "Sync cancelled" : r.Failed > 0 ? "Sync finished with errors" : "Sync complete";
            CurrentFileText.Text = r.Summary;
            OverallProgress.Value = OverallProgress.Maximum;
            if (r.Failed > 0) App.MainWindow.ShowError($"{r.Failed} files couldn't be synced. See the log for details.", "Sync finished with errors");
            else App.MainWindow.ShowInfo(r.Summary, "View log", () => OpenLog(r.LogPath));
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ProgressTitle.Text = "Sync failed";
            CurrentFileText.Text = ex.Message;
            App.MainWindow.ShowError(ex.Message, "Sync failed");
        }
        finally
        {
            _syncCts = null;
            CancelButton.Visibility = Visibility.Collapsed;
            DoneButton.Visibility = Visibility.Visible;
            ViewLogButton.Visibility = _lastLog != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeader();
            await RefreshPlanAsync(newSnapshot: true);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _syncCts?.Cancel();
        CancelButton.IsEnabled = false;
        ProgressTitle.Text = "Stopping after the current file…";
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        ContentsPanel.Visibility = Visibility.Visible;
    }

    private void ViewLog_Click(object sender, RoutedEventArgs e)
    {
        if (_lastLog != null) OpenLog(_lastLog);
    }

    // ---------------- logs & settings ----------------

    private void LogsMenu_Opening(object sender, object e)
    {
        LogsMenu.Items.Clear();
        var runs = App.Sync.Store.GetRuns(_preset.Id, 20);
        if (runs.Count == 0)
        {
            LogsMenu.Items.Add(new MenuFlyoutItem { Text = "No syncs yet", IsEnabled = false });
            return;
        }
        foreach (var r in runs)
        {
            var item = new MenuFlyoutItem
            {
                Text = $"{r.StartedAt:g} — {(string.IsNullOrEmpty(r.Summary) ? "interrupted" : r.Summary)}",
                Icon = new FontIcon { Glyph = r.Errors > 0 ? "" : r.Cancelled ? "" : "" },
            };
            var path = r.LogPath;
            item.Click += (_, _) => OpenLog(path);
            LogsMenu.Items.Add(item);
        }
    }

    private async void OpenLog(string path)
    {
        string text;
        try { text = await File.ReadAllTextAsync(path); }
        catch (Exception ex) { text = $"Couldn't open the log: {ex.Message}"; }
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Height = 480, Width = 820,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var dlg = new ContentDialog
        {
            Title = Path.GetFileName(path), Content = box, CloseButtonText = "Close", PrimaryButtonText = "Open folder",
            XamlRoot = XamlRoot, Resources = { ["ContentDialogMaxWidth"] = 900.0 },
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PresetEditorDialog(_preset) { XamlRoot = XamlRoot };
        var result = await dlg.ShowAsync();
        if (dlg.Deleted)
        {
            App.Sync.Delete(_preset);
            App.MainWindow.NavigateTo("albums");
            App.MainWindow.ShowInfo($"Deleted \"{_preset.Name}\". Nothing on the device was removed.");
            return;
        }
        if (result != ContentDialogResult.Primary) return;
        dlg.ApplyTo(_preset);
        App.Sync.Save(_preset);
        UpdateHeader();
        await RefreshPlanAsync(newSnapshot: true);
    }
}
