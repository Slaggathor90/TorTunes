using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Services;
using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Sync;
using TorTunes.Sync.Import;
using Windows.ApplicationModel.DataTransfer;

namespace TorTunes.App.Views;

/// <summary>
/// Import to Library, in three steps: Source (pick a folder or files), Tags (the tag editor, album by album, with
/// Look Up Online), Options (format, library folder), then the copy itself.
/// Tag edits are only collected, never written to the source files: they go into the new copies, which are named and
/// filed by the edited tags. Look Up Online is its own dialog and only one dialog can be open at a time, so this one
/// hides while it runs and <see cref="ImportActions"/> shows it again on the Tags step with the results filled in.
/// </summary>
public sealed partial class ImportDialog : ContentDialog
{
    private enum Step { Source, Tags, Options }

    private const double NarrowWidth = 760, WideWidth = 984;

    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _readCts;
    private Step _step = Step.Source;
    private bool _comingBack;            // hidden only for Look Up Online: keep everything for when it comes back

    // What was picked
    private List<string> _picked = [];
    private List<Track> _sources = [];
    private ImportPlan? _plan;
    private Task? _hashing;              // audio hashes being computed in the background
    private int _hashed;
    private readonly DispatcherTimer _hashProgress = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private readonly Grid _content = new() { Width = NarrowWidth, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), AllowDrop = true };
    private readonly TextBlock[] _crumbs = new[] { "Source", "Tags", "Options" }.Select(s => new TextBlock { Text = s }).ToArray();
    private readonly StackPanel _crumbRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 16) };

    // Step 1: source
    private readonly StackPanel _sourcePanel = new() { Spacing = 16 };
    private readonly TextBlock _sourceText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sourceDetail = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly HyperlinkButton _showBad = new() { Padding = new Thickness(0), FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _badScroll = new() { MaxHeight = 110, Visibility = Visibility.Collapsed, Content = new TextBlock { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } };
    private readonly HyperlinkButton _addMore = new() { Content = "Add more folders…", Padding = new Thickness(0), FontSize = 12, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };

    // Step 2: tags
    private readonly AlbumTagsPanel _tags = new() { Visibility = Visibility.Collapsed, Selectable = true };

    /// <summary>The songs to import: those read from the sources, minus removed albums and unticked songs.</summary>
    private List<Track> Chosen => _tags.IncludedTracks;

    // Step 3: options
    private readonly StackPanel _optionsPanel = new() { Spacing = 20, Visibility = Visibility.Collapsed };
    private readonly RadioButton _originalRadio = new() { Content = "Original files", GroupName = "importformat", IsChecked = true, MinWidth = 0 };
    private readonly RadioButton _flacRadio = new() { Content = "Convert to FLAC", GroupName = "importformat", MinWidth = 0 };
    private readonly ComboBox _quality = new() { MinWidth = 220, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sourceFormat = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7 };
    private readonly TextBlock _formatNote = new() { Text = "Lossy files are never re-encoded.", FontSize = 12, Opacity = 0.7 };
    // "Convert only these": one checkbox per lossless quality group; unticked groups are copied as they are.
    private readonly StackPanel _groupPanel = new() { Spacing = 2, Visibility = Visibility.Collapsed };
    private readonly StackPanel _groupBoxes = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly HashSet<string> _skipGroups = [];
    private string _groupsShownFor = "";
    private readonly StackPanel _libraryRow = new() { Spacing = 6 };
    private readonly ComboBox _root = new() { MinWidth = 320 };
    private readonly StackPanel _noRootRow = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
    private readonly CheckBox _recycle = new() { Content = "Move originals to the Recycle Bin" };
    private readonly TextBlock _planText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _skippedText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7 };
    private readonly TextBlock _exampleText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    /// <summary>Set when the dialog hid for Look Up Online: the songs to look up (as they look with the edits so far).</summary>
    public IReadOnlyList<Track>? PendingLookup { get; private set; }

    /// <summary>Set when Import was pressed: the import to run in the background (see <see cref="ImportRunner"/>).</summary>
    public ImportRequest? Request { get; private set; }

    public ImportDialog()
    {
        Title = "Import to library";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        TorTunes.App.Services.ClickAway.Attach(this);
        Resources["ContentDialogMaxWidth"] = WideWidth + 60;

        var strong = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        _error.Foreground = ThemeBrushes.Critical;

        // ---- breadcrumb ----
        for (int i = 0; i < _crumbs.Length; i++)
        {
            if (i > 0) _crumbRow.Children.Add(new FontIcon { Glyph = "", FontSize = 10, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
            _crumbRow.Children.Add(_crumbs[i]);
        }

        // ---- step 1: source ----
        var folderBtn = new Button { Content = Labelled("", "Choose folders…") };
        var filesBtn = new Button { Content = Labelled("", "Choose files…") };
        // Several folders at once: Ctrl or Shift + click in the dialog. "Add more…" adds folders from somewhere else.
        folderBtn.Click += (_, _) => { if (PickFolders() is { Count: > 0 } folders) Pick(folders); };
        filesBtn.Click += async (_, _) => { if (await PickFilesAsync() is { Count: > 0 } files) Pick(files); };
        _addMore.Click += (_, _) => { if (PickFolders() is { Count: > 0 } folders) Pick([.. _picked, .. folders]); };
        var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pickRow.Children.Add(folderBtn);
        pickRow.Children.Add(filesBtn);
        pickRow.Children.Add(new TextBlock { Text = "or drop here", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(6, 0, 0, 0) });
        _sourcePanel.Children.Add(pickRow);
        _showBad.Click += (_, _) => { _badScroll.Visibility = Vis(_badScroll.Visibility != Visibility.Visible); UpdateBadLink(); };
        _sourcePanel.Children.Add(Stack(2, _sourceText, _sourceDetail, _addMore, _showBad, _badScroll));

        // ---- step 2: tags ----
        _tags.Note = "Source files are never modified. Right-click an album to leave it out.";
        _tags.SelectionChanged += () => { if (_step == Step.Tags) IsPrimaryButtonEnabled = Chosen.Count > 0; };
        _tags.LookUpClicked += () =>
        {
            PendingLookup = _tags.CurrentTracks;
            _comingBack = true;
            Hide(); // ImportActions runs Look Up Online, calls UseLookup and shows this dialog again
        };

        // ---- step 3: options ----
        _quality.Items.Add(new ComboBoxItem { Content = "Original quality", Tag = ImportQuality.Original });
        _quality.Items.Add(new ComboBoxItem { Content = "Up to 24-bit / 96 kHz", Tag = ImportQuality.Max24x96 });
        _quality.Items.Add(new ComboBoxItem { Content = "Up to 16-bit / 44.1 kHz", Tag = ImportQuality.Max16x44 });
        _quality.SelectedIndex = 0;
        var formatRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        formatRow.Children.Add(_originalRadio);
        formatRow.Children.Add(_flacRadio);
        formatRow.Children.Add(_quality);
        _groupPanel.Children.Add(new TextBlock { Text = "Convert these (the rest are copied as they are):", FontSize = 12, Opacity = 0.7 });
        _groupPanel.Children.Add(new ScrollViewer
        {
            Content = _groupBoxes, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        _optionsPanel.Children.Add(Stack(6, new TextBlock { Text = "Format", Style = strong }, _sourceFormat, formatRow, _groupPanel, _formatNote));

        var chooseRoot = new Button { Content = "Choose library folder…" };
        chooseRoot.Click += async (_, _) => await ChooseRootAsync();
        _noRootRow.Children.Add(new TextBlock { Text = "No library folder yet.", VerticalAlignment = VerticalAlignment.Center });
        _noRootRow.Children.Add(chooseRoot);
        _libraryRow.Children.Add(new TextBlock { Text = "Library", Style = strong });
        _libraryRow.Children.Add(_root);
        _libraryRow.Children.Add(_noRootRow);
        _optionsPanel.Children.Add(_libraryRow);
        _optionsPanel.Children.Add(_recycle);
        _optionsPanel.Children.Add(Stack(4, _planText, _skippedText, _exampleText));
        _optionsPanel.Children.Add(_error);

        _originalRadio.Checked += (_, _) => Replan();
        _flacRadio.Checked += (_, _) => Replan();
        _quality.SelectionChanged += (_, _) => Replan();
        _root.SelectionChanged += (_, _) => Replan();

        var steps = new Grid();
        steps.Children.Add(_sourcePanel);
        steps.Children.Add(_tags);
        steps.Children.Add(_optionsPanel);
        _content.Children.Add(Stack(0, _crumbRow, steps));
        _content.DragOver += (_, e) =>
        {
            if (_step == Step.Source && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Import";
            }
        };
        _content.Drop += async (_, e) =>
        {
            if (_step != Step.Source || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (paths.Count > 0) Pick(paths);
        };
        Content = new ScrollViewer { Content = _content, MaxHeight = 680 };

        LoadRoots();
        PrimaryButtonClick += OnPrimary;
        _hashProgress.Tick += (_, _) =>
        {
            if (_step != Step.Options) { _hashProgress.Stop(); return; }
            if (HashingDone) Replan(); // (stops the timer)
            else _planText.Text = $"Checking for duplicates… {_hashed} of {_sources.Count}";
        };
        SecondaryButtonClick += OnBack;
        Closed += (_, _) =>
        {
            if (!_comingBack) _life.Cancel();
            _comingBack = false;
        };
        GoTo(Step.Source);
    }

    // ---------------- navigation ----------------

    private void GoTo(Step step)
    {
        _step = step;
        _sourcePanel.Visibility = Vis(step == Step.Source);
        _tags.Visibility = Vis(step == Step.Tags);
        _optionsPanel.Visibility = Vis(step == Step.Options);
        for (int i = 0; i < _crumbs.Length; i++)
        {
            var current = i == (int)step;
            _crumbs[i].FontWeight = current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            _crumbs[i].Opacity = current ? 1 : 0.55;
        }
        _content.Width = step == Step.Tags && _tags.AlbumCount > 1 ? WideWidth : NarrowWidth;

        switch (step)
        {
            case Step.Source:
                PrimaryButtonText = "Next";
                SecondaryButtonText = "";
                IsPrimaryButtonEnabled = _sources.Count > 0;
                break;
            case Step.Tags:
                PrimaryButtonText = "Next";
                SecondaryButtonText = "Back";
                IsPrimaryButtonEnabled = Chosen.Count > 0;
                break;
            case Step.Options:
                PrimaryButtonText = "Import";
                SecondaryButtonText = "Back";
                Replan();
                break;
        }
    }

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // the dialog only closes with Cancel / Close
        switch (_step)
        {
            case Step.Source:
                if (_sources.Count == 0) return;
                GoTo(Step.Tags);
                break;
            case Step.Tags:
                if (!_tags.Validate() || Chosen.Count == 0) return;
                _tags.Save();
                GoTo(Step.Options);
                break;
            case Step.Options:
                if (BuildRequest()) args.Cancel = false; // close: the import runs in the background
                break;
        }
    }

    private void OnBack(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        switch (_step)
        {
            case Step.Tags:
                if (!_tags.Validate()) return;
                _tags.Save();
                GoTo(Step.Source);
                break;
            case Step.Options:
                GoTo(Step.Tags);
                break;
        }
    }

    // ---------------- step 1: source ----------------

    private void Pick(IReadOnlyList<string> paths)
    {
        // No duplicates, and nothing inside another picked folder (its songs are already included).
        var normalized = paths.Select(PathUtil.Normalize).DistinctBy(PathUtil.Key).ToList();
        _picked = normalized.Where(p => !normalized.Any(other => other != p && Directory.Exists(other) && PathUtil.IsSameOrInside(p, other))).ToList();
        _addMore.Visibility = Visibility.Visible;
        _sources = [];
        _showBad.Visibility = Visibility.Collapsed;
        _badScroll.Visibility = Visibility.Collapsed;
        _tags.Load([]);
        _plan = null;
        IsPrimaryButtonEnabled = false;
        _ = ReadSourcesAsync();
    }

    private async Task ReadSourcesAsync()
    {
        _readCts?.Cancel();
        var cts = _readCts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _sourceText.Text = "Scanning…";
        _sourceDetail.Text = _picked.Count == 1 ? _picked[0] : SourceNames(_picked);
        var progress = new Progress<(int Done, int Total)>(p => _sourceText.Text = $"Reading {p.Done} of {p.Total}…");
        List<Track> tracks;
        List<string> unreadableFiles;
        try
        {
            var picked = _picked;
            (tracks, unreadableFiles) = await Task.Run(() =>
            {
                var files = ImportPlanner.FindAudio(picked);
                var list = new List<Track>();
                var bad = new List<string>();
                for (int i = 0; i < files.Count; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    ((IProgress<(int, int)>)progress).Report((i, files.Count));
                    try { list.Add(BackgroundWork.Run(() => TagReader.Read(files[i], hashAudio: false))); } // hashed afterwards, in the background
                    catch (Exception ex) { bad.Add($"{files[i]} — {ex.Message}"); }
                }
                return (list, bad);
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
        }
        catch (OperationCanceledException) { return; }

        _sources = tracks;
        var unreadable = unreadableFiles.Count;
        ((TextBlock)_badScroll.Content).Text = string.Join("\n", unreadableFiles);
        _badScroll.Visibility = Visibility.Collapsed;
        _showBad.Visibility = Vis(unreadable > 0);
        UpdateBadLink();
        if (_sources.Count == 0)
        {
            _sourceText.Text = unreadable > 0 ? $"None of the {unreadable} music files could be read." : "No music files found.";
            return;
        }
        _sourceText.Text = $"{_sources.Count} {(_sources.Count == 1 ? "song" : "songs")} · {Format.Bytes(_sources.Sum(t => t.Size))} · {Formats(_sources)}";
        if (unreadable > 0) _sourceText.Text += $" · {unreadable} unreadable, skipped";

        _tags.Load(_sources);
        if (_step == Step.Source) IsPrimaryButtonEnabled = true;
        _hashing = HashSourcesAsync(_sources, cts.Token);
    }

    private void UpdateBadLink()
    {
        var n = ((TextBlock)_badScroll.Content).Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        _showBad.Content = _badScroll.Visibility == Visibility.Visible ? "Hide unreadable files" : $"Show the {n} unreadable {(n == 1 ? "file" : "files")}";
    }

    /// <summary>
    /// The audio hashes (used to spot songs already in the library under other tags, and to check each copy) read
    /// whole files, so they're computed here in the background while you edit the tags. The Options step waits for them.
    /// Each drive is read at its own pace (one file at a time from a spinning disk, a few from an SSD), all drives at once.
    /// </summary>
    private async Task HashSourcesAsync(List<Track> tracks, CancellationToken ct)
    {
        _hashed = 0;
        try
        {
            var byDrive = tracks.GroupBy(t => Path.GetPathRoot(t.Path) ?? "", StringComparer.OrdinalIgnoreCase);
            await Task.WhenAll(byDrive.Select(drive => Task.Run(() =>
            {
                var parallel = Math.Max(1, DriveKind.ReadParallelism(drive.First().Path) / 2); // gently: playback comes first
                // Disk order: a spinning disk reads folder by folder, file by file, with the least head movement.
                var files = drive.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
                Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, t =>
                {
                    try { t.AudioHash = BackgroundWork.Run(() => AudioHasher.Compute(t.Path)); }
                    catch (Exception) { /* no hash: the duplicate check falls back to the tags */ }
                    Interlocked.Increment(ref _hashed);
                });
            }, ct)));
        }
        catch (OperationCanceledException) { return; }
        if (ReferenceEquals(tracks, _sources)) Replan();
    }

    private bool HashingDone => _hashing is not { IsCompleted: false };

    /// <summary>The edits Look Up Online collected for <see cref="PendingLookup"/> (nothing has been written).</summary>
    public void UseLookup(IEnumerable<(Track Track, TagChanges Changes)> edits, bool folderCover)
    {
        PendingLookup = null;
        _tags.UseLookup(edits, folderCover);
    }

    // ---------------- step 3: options ----------------

    private void LoadRoots()
    {
        var selected = (_root.SelectedItem as ComboBoxItem)?.Tag as string;
        _root.Items.Clear();
        foreach (var r in App.Library.Roots.GetAll())
            _root.Items.Add(new ComboBoxItem { Content = r.Path, Tag = r.Path });
        _root.SelectedItem = _root.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == selected) ?? _root.Items.FirstOrDefault();
    }

    private async Task ChooseRootAsync()
    {
        if (await FolderActions.PickFolderAsync() is not { } path) return;
        try
        {
            var r = App.Library.AddRoot(path);
            LoadRoots();
            _root.SelectedItem = _root.Items.Cast<ComboBoxItem>().FirstOrDefault(i => PathUtil.Key((string)i.Tag) == PathUtil.Key(r.Path));
            _error.Visibility = Visibility.Collapsed;
        }
        catch (NestedRootException ex)
        {
            ShowError(ex.Message);
        }
        Replan();
    }

    private ImportMode Mode => _flacRadio.IsChecked == true ? ImportMode.Convert : ImportMode.Copy;
    private ImportQuality Quality => (_quality.SelectedItem as ComboBoxItem)?.Tag is ImportQuality q ? q : ImportQuality.Original;
    private bool WriteFolderCover => _tags.WriteFolderCover;

    private void Replan()
    {
        if (_step != Step.Options) return;
        var convert = Mode == ImportMode.Convert;
        var chosen = Chosen;
        _sourceFormat.Text = $"Source: {Formats(chosen)}";
        _quality.Visibility = _formatNote.Visibility = Vis(convert);
        ShowQualityGroups(chosen, convert);
        // The library folder only needs a choice when there's more than one, or none yet.
        _root.Visibility = Vis(_root.Items.Count > 1);
        _noRootRow.Visibility = Vis(_root.Items.Count == 0);
        _libraryRow.Visibility = Vis(_root.Items.Count != 1);

        _skippedText.Text = "";
        _exampleText.Text = "";
        if ((_root.SelectedItem as ComboBoxItem)?.Tag is not string root)
        {
            _plan = null;
            _planText.Text = "";
            IsPrimaryButtonEnabled = false;
            return;
        }

        if (!HashingDone)
        {
            // The plan needs the audio hashes (duplicates); show how far the background check is and try again soon.
            _plan = null;
            _planText.Text = $"Checking for duplicates… {_hashed} of {_sources.Count}";
            IsPrimaryButtonEnabled = false;
            _hashProgress.Start();
            return;
        }
        _hashProgress.Stop();

        var roots = App.Library.Roots.GetAll().Select(r => r.Path).ToList();
        _plan = ImportPlanner.Plan(chosen, root, Mode, Quality, App.Library.AllTracks, roots, edits: _tags.AllEdits(), writeFolderCover: WriteFolderCover,
            skipConvertGroups: _skipGroups);
        var n = _plan.ToImport.Count();
        var converts = _plan.ToImport.Count(i => i.Decision?.Action == FileAction.Convert);
        _planText.Text = n == 0
            ? "These songs are already in your library."
            : $"{n} {(n == 1 ? "song" : "songs")} · about {Format.Bytes(_plan.EstimatedBytes)} → {root}" +
              (convert && converts > 0 ? $" · {converts} converted to FLAC" : "");
        if (_plan.SkippedCount > 0)
        {
            var reasons = _plan.Items.Where(i => i.Skipped)
                .GroupBy(i => i.SkipReason!.StartsWith("Same song") ? "duplicate" : "already in library")
                .Select(g => $"{g.Count()} {g.Key}");
            _skippedText.Text = $"Skipped: {string.Join(", ", reasons)}.";
        }
        if (_plan.ToImport.FirstOrDefault() is { } first)
            _exampleText.Text = first.DestRelPath.Replace('/', '\\');
        IsPrimaryButtonEnabled = n > 0;
    }

    /// <summary>
    /// When converting songs of more than one lossless quality, a checkbox per quality ("FLAC 24/192 (11)") so only
    /// some get converted. Rebuilt only when the songs change, so ticks survive switching back and forth.
    /// </summary>
    private void ShowQualityGroups(List<Track> chosen, bool convert)
    {
        var groups = chosen.Where(t => t.Codec.IsLossless())
            .GroupBy(ImportPlanner.QualityGroup)
            .OrderByDescending(g => g.First().BitDepth).ThenByDescending(g => g.First().SampleRate).ThenBy(g => g.Key)
            .Select(g => (g.Key, Count: g.Count())).ToList();
        _groupPanel.Visibility = Vis(convert && groups.Count > 1);
        var signature = string.Join("|", groups.Select(g => $"{g.Key}:{g.Count}"));
        if (signature == _groupsShownFor) return;
        _groupsShownFor = signature;
        _skipGroups.IntersectWith(groups.Select(g => g.Key));
        _groupBoxes.Children.Clear();
        foreach (var (key, count) in groups)
        {
            var box = new CheckBox { Content = $"{key} ({count})", IsChecked = !_skipGroups.Contains(key), MinWidth = 0, Margin = new Thickness(0, 0, 12, 0) };
            box.Checked += (_, _) => { _skipGroups.Remove(key); Replan(); };
            box.Unchecked += (_, _) => { _skipGroups.Add(key); Replan(); };
            _groupBoxes.Children.Add(box);
        }
    }

    // ---------------- import ----------------

    /// <summary>Checks the import can run and sets <see cref="Request"/>. False (with the reason shown) if it can't.</summary>
    private bool BuildRequest()
    {
        if (_plan is not { } plan) return false;
        string? ffmpeg = null;
        if (plan.NeedsFfmpeg && (ffmpeg = FfmpegLocator.Find()) == null)
        {
            ShowError("Converting needs ffmpeg. Install it with: winget install Gyan.FFmpeg");
            return false;
        }
        Request = new ImportRequest(plan, ffmpeg, _recycle.IsChecked == true, _picked);
        return true;
    }

    // ---------------- helpers ----------------

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static IReadOnlyList<string> PickFolders()
    {
        try
        {
            return MultiFolderPicker.Pick(WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow), "Choose folders to import");
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Couldn't open the folder picker");
            return [];
        }
    }

    /// <summary>"Folder A, Folder B and 3 more": the names of what was picked.</summary>
    private static string SourceNames(IReadOnlyList<string> paths)
    {
        var names = paths.Select(p => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p).ToList();
        var folders = paths.All(Directory.Exists) ? "folders" : "items";
        var shown = string.Join(", ", names.Take(5));
        return $"{paths.Count} {folders}: {shown}" + (names.Count > 5 ? $" and {names.Count - 5} more" : "");
    }

    private static async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in TagReader.SupportedExtensions) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var files = await picker.PickMultipleFilesAsync();
        return files?.Select(f => f.Path).ToList() ?? [];
    }

    /// <summary>"FLAC 24/96 (12), MP3 (3)": the most common formats.</summary>
    private static string Formats(IEnumerable<Track> tracks)
    {
        var groups = tracks.GroupBy(t => t.Codec.IsLossy() ? t.Codec.ToString().ToUpperInvariant() : t.FormatLabel)
            .OrderByDescending(g => g.Count()).ToList();
        var shown = string.Join(", ", groups.Take(4).Select(g => groups.Count == 1 ? g.Key : $"{g.Key} ({g.Count()})"));
        return groups.Count > 4 ? shown + ", …" : shown;
    }

    private static StackPanel Labelled(string glyph, string text)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        p.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        p.Children.Add(new TextBlock { Text = text });
        return p;
    }

    private static StackPanel Stack(double spacing, params UIElement[] children)
    {
        var p = new StackPanel { Spacing = spacing };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }
}
