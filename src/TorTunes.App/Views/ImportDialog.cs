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

public enum ImportCleanup { None, LookUp, TagEditor }

/// <summary>
/// Import to Library: pick a folder or files, choose copy as is / copy converted to FLAC / add the folder as a
/// library folder, and whether to clean up the tags first.
/// When copying with a clean-up, the dialog closes so Look Up Online or the tag editor can open (only one dialog can
/// be open at a time), collects the edits without writing anything, and then opens again to run: the edits are
/// written into the new copies, which are named and filed by the cleaned-up tags. See <see cref="ImportActions"/>.
/// </summary>
public sealed partial class ImportDialog : ContentDialog
{
    private enum Step { Pick, Running, Done }

    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _readCts, _runCts;
    private Step _step = Step.Pick;
    private bool _comingBack;            // closed only to clean up tags: keep everything for the second visit

    // What was picked
    private List<string> _picked = [];
    private string? _folder;            // set when exactly one folder was picked: only then can it be added as is
    private List<Track> _sources = [];
    private int _unreadable;
    private ImportPlan? _plan;
    private Dictionary<string, TagChanges>? _edits;  // tag clean-up collected before copying (by source path key)
    private bool _writeFolderCover;

    // Pick step controls
    private readonly StackPanel _pickPanel = new() { Spacing = 14 };
    private readonly StackPanel _pickRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock _sourceText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sourceDetail = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 };
    private readonly StackPanel _options = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly RadioButton _copyRadio = new() { Content = "Copy into my library folder, as is", GroupName = "importmode", IsChecked = true };
    private readonly RadioButton _convertRadio = new() { Content = "Copy into my library folder, converted to FLAC", GroupName = "importmode" };
    private readonly ComboBox _quality = new() { MinWidth = 300, Margin = new Thickness(28, 0, 0, 0) };
    private readonly TextBlock _convertNote = new()
    {
        Text = "WAV, AIFF and ALAC become FLAC. MP3 and AAC are copied as they are (never re-encoded). Nothing is ever raised in quality.",
        TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, Margin = new Thickness(28, 0, 0, 0),
    };
    private readonly RadioButton _addRadio = new() { Content = "Add this folder as a library folder (nothing is copied)", GroupName = "importmode" };
    private readonly TextBlock _addNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, Margin = new Thickness(28, 0, 0, 0) };
    private readonly StackPanel _rootRow = new() { Spacing = 6 };
    private readonly ComboBox _root = new() { Header = "Library folder", MinWidth = 300 };
    private readonly Button _chooseRoot = new() { Content = "Choose library folder…" };
    private readonly TextBlock _noRoot = new() { Text = "You don't have a library folder yet. Choose one to copy the songs into.", TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _tagsPanel = new() { Spacing = 10 };
    private readonly RadioButton _tagsKeep = new() { Content = "Keep the tags as they are", GroupName = "importtags", IsChecked = true };
    private readonly RadioButton _tagsLookUp = new() { Content = "Clean up with Look Up Online first", GroupName = "importtags" };
    private readonly RadioButton _tagsEditor = new() { Content = "Clean up with the tag editor first", GroupName = "importtags" };
    private readonly TextBlock _tagsNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 };
    private readonly TextBlock _editedText = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly CheckBox _deleteOriginals = new() { Content = "Delete the originals after importing (they go to the Recycle Bin)" };
    private readonly TextBlock _planText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _exampleText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    // Running / done controls
    private readonly StackPanel _runPanel = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly ProgressBar _bar = new() { Maximum = 1 };
    private readonly TextBlock _runText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _timeLeft = new() { FontSize = 12, Opacity = 0.75 };
    private readonly TextBlock _failures = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed };

    /// <summary>
    /// Set when the dialog closed so the tags can be cleaned up before copying: collect the edits for
    /// <see cref="TracksToImport"/>, call <see cref="UseEdits"/> and show the dialog again.
    /// </summary>
    public ImportCleanup CleanupBeforeCopy { get; private set; }
    /// <summary>The songs that will be copied (before any clean-up).</summary>
    public IReadOnlyList<Track> TracksToImport => _plan?.ToImport.Select(i => i.Source).ToList() ?? [];

    /// <summary>After adding a folder: clean up its songs (now library songs, edited in place).</summary>
    public ImportCleanup CleanupAfterAdd { get; private set; }
    public IReadOnlyList<Track> AddedTracks { get; private set; } = [];

    public ImportDialog()
    {
        Title = "Import to library";
        PrimaryButtonText = "Import";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        IsPrimaryButtonEnabled = false;
        Resources["ContentDialogMaxWidth"] = 720.0;

        _quality.Items.Add(new ComboBoxItem { Content = "Keep the original quality", Tag = ImportQuality.Original });
        _quality.Items.Add(new ComboBoxItem { Content = "At most 24-bit / 96 kHz", Tag = ImportQuality.Max24x96 });
        _quality.Items.Add(new ComboBoxItem { Content = "At most 16-bit / 44.1 kHz (CD quality)", Tag = ImportQuality.Max16x44 });
        _quality.SelectedIndex = 0;
        _error.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        _failures.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        var strong = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];

        // ---- step 1: pick ----
        var folderBtn = new Button { Content = Labelled("", "Choose folder…") };
        var filesBtn = new Button { Content = Labelled("", "Choose files…") };
        folderBtn.Click += async (_, _) => { if (await FolderActions.PickFolderAsync() is { } f) Pick([f]); };
        filesBtn.Click += async (_, _) => { if (await PickFilesAsync() is { Count: > 0 } files) Pick(files); };
        _pickRow.Children.Add(folderBtn);
        _pickRow.Children.Add(filesBtn);
        _pickRow.Children.Add(new TextBlock { Text = "or drop files or folders here", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(6, 0, 0, 0) });
        _pickPanel.Children.Add(_pickRow);
        _pickPanel.Children.Add(Stack(2, _sourceText, _sourceDetail));

        _options.Children.Add(new TextBlock { Text = "How should they go in?", Style = strong });
        _options.Children.Add(_copyRadio);
        _options.Children.Add(_convertRadio);
        _options.Children.Add(_quality);
        _options.Children.Add(_convertNote);
        _options.Children.Add(_addRadio);
        _options.Children.Add(_addNote);
        _chooseRoot.Click += async (_, _) => await ChooseRootAsync();
        _rootRow.Children.Add(_noRoot);
        _rootRow.Children.Add(_root);
        _rootRow.Children.Add(_chooseRoot);
        _options.Children.Add(_rootRow);

        _tagsPanel.Children.Add(new TextBlock { Text = "Tags", Style = strong, Margin = new Thickness(0, 6, 0, 0) });
        _tagsPanel.Children.Add(_tagsKeep);
        _tagsPanel.Children.Add(_tagsLookUp);
        _tagsPanel.Children.Add(_tagsEditor);
        _tagsPanel.Children.Add(_tagsNote);
        _options.Children.Add(_tagsPanel);
        _options.Children.Add(_editedText);

        _options.Children.Add(_deleteOriginals);
        _options.Children.Add(Stack(2, _planText, _exampleText));
        _pickPanel.Children.Add(_options);
        _pickPanel.Children.Add(_error);

        foreach (var r in new[] { _copyRadio, _convertRadio, _addRadio, _tagsKeep, _tagsLookUp, _tagsEditor }) r.Checked += (_, _) => Replan();
        _quality.SelectionChanged += (_, _) => Replan();
        _root.SelectionChanged += (_, _) => Replan();
        _deleteOriginals.Click += (_, _) => Replan();

        // ---- step 2/3: running, done ----
        _runPanel.Children.Add(_runText);
        _runPanel.Children.Add(_bar);
        _runPanel.Children.Add(_timeLeft);
        _runPanel.Children.Add(_failures);

        var content = new Grid { Width = 640, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), AllowDrop = true };
        content.Children.Add(_pickPanel);
        content.Children.Add(_runPanel);
        content.DragOver += (_, e) =>
        {
            if (CanPick && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Import";
            }
        };
        content.Drop += async (_, e) =>
        {
            if (!CanPick || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (paths.Count > 0) Pick(paths);
        };
        Content = new ScrollViewer { Content = content, MaxHeight = 640 };

        LoadRoots();
        PrimaryButtonClick += OnPrimary;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            if (!_comingBack) _life.Cancel();
            _comingBack = false;
        };
    }

    /// <summary>Picking something else is only allowed before tags were cleaned up for the current pick.</summary>
    private bool CanPick => _step == Step.Pick && _edits == null;

    // ---------------- step 1: what to import ----------------

    private void Pick(IReadOnlyList<string> paths)
    {
        _picked = paths.Select(PathUtil.Normalize).ToList();
        _folder = _picked.Count == 1 && Directory.Exists(_picked[0]) ? _picked[0] : null;
        _sources = [];
        _plan = null;
        _options.Visibility = Visibility.Collapsed;
        IsPrimaryButtonEnabled = false;
        _error.Visibility = Visibility.Collapsed;
        _ = ReadSourcesAsync();
    }

    private async Task ReadSourcesAsync()
    {
        _readCts?.Cancel();
        var cts = _readCts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _sourceText.Text = "Looking for music…";
        _sourceDetail.Text = _folder ?? (_picked.Count == 1 ? _picked[0] : $"{_picked.Count} items");
        var progress = new Progress<(int Done, int Total)>(p => _sourceText.Text = $"Reading {p.Done} of {p.Total} songs…");
        try
        {
            var picked = _picked;
            var (tracks, unreadable) = await Task.Run(() =>
            {
                var files = ImportPlanner.FindAudio(picked);
                var list = new List<Track>();
                int bad = 0;
                for (int i = 0; i < files.Count; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    ((IProgress<(int, int)>)progress).Report((i, files.Count));
                    try { list.Add(TagReader.Read(files[i])); }
                    catch (Exception) { bad++; }
                }
                return (list, bad);
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            _sources = tracks;
            _unreadable = unreadable;
        }
        catch (OperationCanceledException) { return; }

        if (_sources.Count == 0)
        {
            _sourceText.Text = _unreadable > 0 ? $"None of the {_unreadable} music files could be read." : "No music files found there.";
            return;
        }
        _sourceText.Text = $"{_sources.Count} {(_sources.Count == 1 ? "song" : "songs")} · {Format.Bytes(_sources.Sum(t => t.Size))} · {Formats(_sources)}";
        if (_unreadable > 0) _sourceText.Text += $" · {_unreadable} couldn't be read and will be left out";

        // Adding as a library folder only works for one whole folder that isn't inside/around a library folder.
        var roots = App.Library.Roots.GetAll();
        string? addProblem = _folder == null
            ? "Only for a whole folder. Single files must be copied into a library folder."
            : roots.FirstOrDefault(r => PathUtil.IsSameOrInside(_folder, r.Path)) is { } inside
                ? $"This folder is already part of the library folder \"{inside.Path}\"."
                : roots.FirstOrDefault(r => PathUtil.IsSameOrInside(r.Path, _folder)) is { } around
                    ? $"This folder contains the library folder \"{around.Path}\", so it can't be added on top."
                    : null;
        _addRadio.IsEnabled = addProblem == null;
        _addNote.Text = addProblem ?? "The songs stay where they are, and TorTunes keeps watching the folder for changes.";
        if (addProblem != null && _addRadio.IsChecked == true) _copyRadio.IsChecked = true;

        _options.Visibility = Visibility.Visible;
        Replan();
    }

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

    private ImportMode Mode => _convertRadio.IsChecked == true ? ImportMode.Convert : ImportMode.Copy;
    private bool AddingFolder => _addRadio.IsChecked == true && _addRadio.IsEnabled;
    private ImportQuality Quality => (_quality.SelectedItem as ComboBoxItem)?.Tag is ImportQuality q ? q : ImportQuality.Original;
    private ImportCleanup TagChoice => _tagsLookUp.IsChecked == true ? ImportCleanup.LookUp : _tagsEditor.IsChecked == true ? ImportCleanup.TagEditor : ImportCleanup.None;

    private void Replan()
    {
        if (_sources.Count == 0 || _step != Step.Pick) return;
        var copying = !AddingFolder;
        _quality.IsEnabled = _convertRadio.IsChecked == true;
        _quality.Opacity = _convertNote.Opacity = _convertRadio.IsChecked == true ? 1 : 0.5;
        _rootRow.Visibility = copying ? Visibility.Visible : Visibility.Collapsed;
        _noRoot.Visibility = _root.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _chooseRoot.Visibility = _noRoot.Visibility; // only needed when there is no library folder yet
        _root.Visibility = _root.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _deleteOriginals.Visibility = copying ? Visibility.Visible : Visibility.Collapsed;

        var albums = _sources.Select(Grouping.AlbumKey).Distinct().Count();
        _tagsNote.Text = (copying
                ? "The clean-up is written into the new copies, which are then named and filed by the cleaned-up tags. Your originals are never changed."
                : "The clean-up runs after the folder is added and edits the files in that folder.") +
            (albums > 1 ? $" This import has {albums} albums: Look Up Online goes through them one at a time, the tag editor edits all songs at once." : "");

        if (!copying)
        {
            _plan = null;
            _planText.Text = $"\"{_folder}\" becomes a library folder with its {_sources.Count} songs.";
            _exampleText.Text = "";
            PrimaryButtonText = "Add folder";
            IsPrimaryButtonEnabled = true;
            return;
        }

        PrimaryButtonText = NeedsCleanupFirst ? "Next: clean up tags" : "Import";
        if ((_root.SelectedItem as ComboBoxItem)?.Tag is not string root)
        {
            _plan = null;
            _planText.Text = "";
            _exampleText.Text = "";
            IsPrimaryButtonEnabled = false;
            return;
        }

        var roots = App.Library.Roots.GetAll().Select(r => r.Path).ToList();
        _plan = ImportPlanner.Plan(_sources, root, Mode, Quality, App.Library.AllTracks, roots, edits: _edits, writeFolderCover: _writeFolderCover);
        var n = _plan.ToImport.Count();
        var converts = _plan.ToImport.Count(i => i.Decision?.Action == FileAction.Convert);
        var text = n == 0
            ? "Nothing to import: these songs are already in your library."
            : $"{n} {(n == 1 ? "song" : "songs")} (about {Format.Bytes(_plan.EstimatedBytes)}) will be {(Mode == ImportMode.Convert ? converts == 0 ? $"copied into {root} (none of them need converting)." : $"copied into {root}, {converts} of them converted to FLAC." : $"copied into {root}.")}";
        if (_plan.SkippedCount > 0)
        {
            var reasons = _plan.Items.Where(i => i.Skipped).GroupBy(i => i.SkipReason!.StartsWith("Same song") ? "listed twice" : "already in your library")
                .Select(g => $"{g.Count()} {g.Key}");
            text += $" Skipped: {string.Join(", ", reasons)}.";
        }
        if (_deleteOriginals.IsChecked == true && n > 0)
            text += " The originals go to the Recycle Bin once their copies are safely in place.";
        _planText.Text = text;
        var first = _plan.ToImport.FirstOrDefault();
        _exampleText.Text = first == null ? "" : NeedsCleanupFirst
            ? $"Named by their tags after the clean-up, like Artist\\Year Album\\01 Title{first.Decision!.OutExtension}"
            : $"Named by their tags, e.g. {first.DestRelPath.Replace('/', '\\')}";
        IsPrimaryButtonEnabled = n > 0;
    }

    /// <summary>Copying with a clean-up chosen, and the clean-up hasn't happened yet.</summary>
    private bool NeedsCleanupFirst => !AddingFolder && TagChoice != ImportCleanup.None && _edits == null;

    /// <summary>
    /// The tag clean-up collected for the songs to import (nothing has been written). They go into the copies, so names
    /// and folders follow the cleaned-up tags. Call before showing the dialog again.
    /// </summary>
    public void UseEdits(IEnumerable<(Track Track, TagChanges Changes)> edits, bool writeFolderCover)
    {
        _edits = new Dictionary<string, TagChanges>();
        foreach (var (t, c) in edits)
            if (!c.IsEmpty) _edits[PathUtil.Key(t.Path)] = c;
        _writeFolderCover = writeFolderCover;
        CleanupBeforeCopy = ImportCleanup.None;

        // The pick and the mode are settled now: the edits belong to these songs and to copying.
        _pickRow.Visibility = Visibility.Collapsed;
        _tagsPanel.Visibility = Visibility.Collapsed;
        _addRadio.IsEnabled = false;
        _addNote.Text = "Not available after cleaning up tags for copying.";
        var n = _edits.Count;
        _editedText.Text = n == 0
            ? "No tag changes were made, so the songs are copied with their tags as they are."
            : $"✓ Cleaned-up tags for {n} {(n == 1 ? "song" : "songs")} will be written into the copies. Your originals stay as they are.";
        _editedText.Visibility = Visibility.Visible;
        Title = "Import to library: ready";
        Replan();
    }

    // ---------------- step 2: run ----------------

    private void OnPrimary(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_step == Step.Done)
        {
            CleanupAfterAdd = TagChoice; // close and let ImportActions open the clean-up
            return;
        }
        if (NeedsCleanupFirst)
        {
            // Close for now so the clean-up dialog can open; ImportActions shows this dialog again afterwards.
            CleanupBeforeCopy = TagChoice;
            _comingBack = true;
            return;
        }
        args.Cancel = true; // keep the dialog open while it works
        _ = AddingFolder ? AddFolderAsync() : CopyAsync();
    }

    private void StartRunning(string text)
    {
        _step = Step.Running;
        _pickPanel.Visibility = Visibility.Collapsed;
        _runPanel.Visibility = Visibility.Visible;
        _runText.Text = text;
        _bar.IsIndeterminate = true;
        Title = "Importing…";
        IsPrimaryButtonEnabled = false;
        PrimaryButtonText = "";
        CloseButtonText = "Stop";
        _runCts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
    }

    private async Task CopyAsync()
    {
        if (_plan is not { } plan) return;
        string? ffmpeg = null;
        if (plan.NeedsFfmpeg && (ffmpeg = FfmpegLocator.Find()) == null)
        {
            ShowError("ffmpeg.exe is needed to convert. Install it with: winget install Gyan.FFmpeg (or choose \"as is\").");
            return;
        }
        var deleteOriginals = _deleteOriginals.IsChecked == true;
        StartRunning($"Copying {plan.ToImport.Count()} songs into {plan.LibraryRoot}…");
        var progress = new Progress<ImportProgress>(p =>
        {
            _bar.IsIndeterminate = false;
            _bar.Value = p.Total == 0 ? 0 : (double)p.Done / p.Total;
            _runText.Text = p.CurrentFile == null ? $"{p.Done} of {p.Total}" : $"{p.Done} of {p.Total} · {p.CurrentFile.Replace('/', '\\')}";
            _timeLeft.Text = p.Remaining is { } left
                ? (p.BytesPerSecond > 0 ? $"{SyncEta.Describe(left)} · {Format.Bytes((long)p.BytesPerSecond)}/s" : SyncEta.Describe(left))
                : "";
        });

        ImportResult result;
        try
        {
            result = await new LibraryImporter(ffmpeg != null ? new Converter(ffmpeg) : null).RunAsync(plan, progress, _runCts!.Token);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            Finish($"The import failed: {ex.Message}", "Import failed");
            return;
        }

        _bar.IsIndeterminate = true;
        _timeLeft.Text = "";
        _runText.Text = "Adding the songs to the library…";
        await App.Library.RefreshFilesAsync(result.Imported.Select(f => f.Path));

        var summary = result.Summary.Replace("Imported", "Copied").TrimEnd('.') + $" into {plan.LibraryRoot}.";
        var edited = result.Imported.Count(f => f.Item.Changes != null);
        if (edited > 0) summary += $" {edited} of them with cleaned-up tags.";
        if (deleteOriginals && result.Imported.Count > 0)
        {
            _runText.Text = "Moving the originals to the Recycle Bin…";
            var roots = App.Library.Roots.GetAll().Select(r => r.Path).ToList();
            var originals = LibraryImporter.DeletableOriginals(result, roots);
            var picked = _picked;
            var gone = await Task.Run(() =>
            {
                var n = RecycleBin.Send(originals);
                foreach (var top in picked.Where(Directory.Exists)) RecycleBin.RemoveEmptyFolders(originals, top);
                return n;
            });
            summary += gone == result.Imported.Count
                ? " The originals are in the Recycle Bin."
                : $" {gone} of {result.Imported.Count} originals went to the Recycle Bin; the rest were kept.";
        }

        if (result.Failed.Count > 0)
        {
            _failures.Text = string.Join("\n", result.Failed.Take(8).Select(f => $"✗ {Path.GetFileName(f.Item.Source.Path)}: {f.Error}")) +
                             (result.Failed.Count > 8 ? $"\n…and {result.Failed.Count - 8} more" : "");
            _failures.Visibility = Visibility.Visible;
        }
        Finish(summary, result.Cancelled ? "Import stopped" : null);
    }

    private async Task AddFolderAsync()
    {
        var folder = _folder!;
        StartRunning($"Adding {folder} and reading its songs…");
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total <= 0) return;
            _bar.IsIndeterminate = false;
            _bar.Value = (double)p.Processed / p.Total;
            _runText.Text = $"Reading {p.Processed} of {p.Total} songs…";
        });
        try
        {
            var root = await App.Library.AddRootAndScanAsync(folder, progress, _runCts!.Token);
            AddedTracks = await Task.Run(() => App.Library.Tracks.GetByRoot(root.Id).ToList());
            Finish($"Added {folder} as a library folder with {AddedTracks.Count} songs.");
            if (AddedTracks.Count > 0 && TagChoice != ImportCleanup.None)
            {
                PrimaryButtonText = TagChoice == ImportCleanup.LookUp ? "Look Up Online" : "Open tag editor";
                IsPrimaryButtonEnabled = true;
                CloseButtonText = "Skip";
            }
        }
        catch (OperationCanceledException)
        {
            await App.Library.ReloadAsync();
            Finish($"Stopped. {folder} is a library folder now; the rest of its songs are read in on the next scan.", "Import stopped");
        }
        catch (NestedRootException ex)
        {
            Finish(ex.Message, "Couldn't add the folder");
        }
    }

    // ---------------- step 3: done ----------------

    private void Finish(string summary, string? title = null)
    {
        _step = Step.Done;
        Title = title ?? "Import complete";
        _bar.IsIndeterminate = false;
        _bar.Visibility = Visibility.Collapsed;
        _timeLeft.Text = "";
        _runText.Text = summary;
        PrimaryButtonText = "";
        CloseButtonText = "Close";
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_step != Step.Running) return;
        // Stop rather than close: the dialog shows the result once the current file is finished.
        args.Cancel = true;
        if (_runCts is { IsCancellationRequested: false } cts)
        {
            cts.Cancel();
            _runText.Text = "Stopping after the current file…";
            CloseButtonText = "";
        }
    }

    // ---------------- helpers ----------------

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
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
