using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using TorTunes.App.Services;
using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Core.Lookup;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using Windows.System;

namespace TorTunes.App.Views;

/// <summary>
/// "Look Up Online": finds the album on MusicBrainz (by name) or AcoustID (by sound), shows the releases found,
/// and lets the user check and edit every album field and every track row before anything is written.
/// Nothing touches the files until Apply, and the write goes through the normal tag editor path (atomic, undoable).
/// </summary>
public sealed partial class LookupDialog : ContentDialog
{
    private readonly List<Track> _files;
    private readonly ObservableCollection<ResultRow> _results = [];
    private readonly ObservableCollection<TrackRow> _rows = [];
    private readonly Dictionary<string, ReleaseDetail> _details = [];
    private readonly CancellationTokenSource _life = new();
    private readonly TaskCompletionSource<bool> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _saving;

    /// <summary>Completes when the dialog is closed and anything it saves is saved: true if tags were written.</summary>
    public Task<bool> Finished => _finished.Task;

    /// <summary>
    /// Import mode: Apply doesn't write anything, it hands the edits back in <see cref="Collected"/> (the import writes them
    /// into the new copies, never the originals).
    /// </summary>
    public bool CollectOnly { get; set; }
    public List<(Track Track, TagChanges Changes)> Collected { get; } = [];
    public bool CollectedFolderCover { get; private set; }
    private TagReader.Extras[] _extras;
    private List<HashSet<string>>? _soundMatches; // per file: recordings AcoustID recognised
    private List<AlignSlot> _slots = [];
    private ReleaseDetail? _release;
    private CancellationTokenSource? _searchCts, _detailCts, _coverCts;
    private bool _populating;
    private bool _composerPerSong;

    private sealed record AlbumField(CheckBox Check, Func<string> Get, FontIcon? Warn, Func<Track, int, string>? Current);
    private readonly List<AlbumField> _fields = [];

    private bool _resultsFocused; // the results list got keyboard focus once (never again, so it can't jump while you work)

    public LookupDialog(IReadOnlyList<Track> tracks)
    {
        InitializeComponent();
        TorTunes.App.Services.ClickAway.Attach(this);
        _files = tracks
            .OrderBy(t => Math.Max(1, t.DiscNo))
            .ThenBy(t => t.TrackNo > 0 ? t.TrackNo : int.MaxValue)
            .ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _extras = _files.Select(_ => new TagReader.Extras("", "", "")).ToArray();

        ResultsList.ItemsSource = _results;
        TrackList.ItemsSource = _rows;
        ArtistSearch.Text = MostCommon(_files.Select(t => t.GroupArtist));
        AlbumSearch.Text = MostCommon(_files.Select(t => t.Album));
        FolderCoverCheck.IsChecked = App.Settings.WriteFolderCover;
        FeatCheck.IsChecked = App.Settings.FeaturedInTitle;
        Title = _files.Count == 1 ? "Look Up Online: 1 song" : $"Look Up Online: {_files.Count} songs";

        // Album fields: how to read the new value, and how to read what each file says now (for the red "!").
        AddField(AlbumArtistCheck, () => AlbumArtistBox.Text, AlbumArtistWarn, (t, _) => t.AlbumArtist, AlbumArtistBox);
        AddField(ComposerCheck, () => ComposerBox.Text, ComposerWarn, (t, _) => t.Composer, ComposerBox);
        AddField(AlbumCheck, () => AlbumBox.Text, AlbumWarn, (t, _) => t.Album, AlbumBox);
        AddField(PublisherCheck, () => PublisherBox.Text, PublisherWarn, (_, i) => _extras[i].Publisher, PublisherBox);
        AddField(DiscCheck, () => DiscBox.Text, null, null, DiscBox, DiscOfBox);
        AddField(YearCheck, () => YearBox.Text, YearWarn, (t, _) => t.Year > 0 ? t.Year.ToString() : "", YearBox);
        AddField(GenreCheck, () => GenreBox.Text, GenreWarn, (t, _) => t.Genre);
        GenreBox.TextSubmitted += (_, _) => FieldEdited(GenreCheck);
        GenreBox.SelectionChanged += (_, _) => { if (!_populating) FieldEdited(GenreCheck); };
        ArtCheck.Click += (_, _) => UpdateApplyInfo();

        TrackList.GotFocus += TrackCell_GotFocus; // bubbles up from the cell text boxes
        _rows.CollectionChanged += (_, _) => UpdateApplyInfo();
        SetDetailVisible(false);
        UpdateMoveButtons();

        Loaded += OnLoaded;
        Closing += (_, _) => _life.Cancel();
        Closed += (_, _) => { if (!_saving) _finished.TrySetResult(false); };
    }

    private static string MostCommon(IEnumerable<string> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v)).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";

    private void AddField(CheckBox check, Func<string> get, FontIcon? warn, Func<Track, int, string>? current, params TextBox[] boxes)
    {
        var f = new AlbumField(check, get, warn, current);
        _fields.Add(f);
        foreach (var b in boxes) b.TextChanged += (_, _) => { if (!_populating) FieldEdited(check); };
        check.Click += (_, _) => UpdateWarnings();
    }

    /// <summary>Typing in an album field means "write this one".</summary>
    private void FieldEdited(CheckBox check)
    {
        check.IsChecked = true;
        UpdateWarnings();
    }

    // ============ startup ============

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (XamlRoot != null)
        {
            Root.Width = Math.Clamp(XamlRoot.Size.Width - 140, 860, 1160);
            Root.Height = Math.Clamp(XamlRoot.Size.Height - 160, 520, 900);
        }

        // Label and MusicBrainz IDs aren't in the library database; read them from the files.
        try
        {
            var paths = _files.Select(f => f.Path).ToList();
            _extras = await Task.Run(() => paths.Select(p =>
            {
                try { return TagReader.ReadExtras(p); }
                catch { return new TagReader.Extras("", "", ""); }
            }).ToArray());
        }
        catch (Exception ex) { App.LogError(ex); }
        UpdateWarnings();

        // Files already tagged with a MusicBrainz release: offer exactly that release first.
        var known = MostCommon(_extras.Select(x => x.MusicBrainzReleaseId));
        if (known.Length > 0)
        {
            try
            {
                var d = await GetDetailAsync(known, _life.Token);
                MergeResults(LookupSource.FileTags, [new ReleaseCandidate
                {
                    Id = d.Id, Title = d.Title, ArtistCredit = d.ArtistCredit, Type = d.Type, Country = d.Country, Date = d.Date,
                    Label = d.Label, Format = d.Format, TrackCount = d.Tracks.Count, Source = LookupSource.FileTags,
                }]);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { App.LogError(ex); }
        }

        if (ArtistSearch.Text.Length > 0 || AlbumSearch.Text.Length > 0) await FindAsync();
        else if (HasKey) await IdentifyAsync();
        else if (_results.Count == 0) ShowStatus("Type the album name and click Find, or click Identify by sound.");
    }

    private static bool HasKey => App.Settings.AcoustIdKey.Length > 0;

    // ============ searching ============

    private void Find_Click(object sender, RoutedEventArgs e) => _ = FindAsync();

    private void Identify_Click(object sender, RoutedEventArgs e) => _ = IdentifyAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Hide();

    private void Search_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        _ = FindAsync();
    }

    private CancellationToken Restart(ref CancellationTokenSource? cts)
    {
        cts?.Cancel();
        cts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        return cts.Token;
    }

    private async Task FindAsync()
    {
        if (ArtistSearch.Text.Trim().Length == 0 && AlbumSearch.Text.Trim().Length == 0)
        {
            ShowStatus("Type an album name (and artist) to search for.");
            return;
        }
        var ct = Restart(ref _searchCts);
        ShowStatus("Searching MusicBrainz…", busy: true);
        try
        {
            int.TryParse(TracksSearch.Text.Trim(), out var trackCount);
            var found = await App.MusicBrainz.SearchReleasesAsync(ArtistSearch.Text, AlbumSearch.Text, trackCount, ct);
            ct.ThrowIfCancellationRequested();
            // Same score: prefer the edition with as many tracks as you have files, official releases, and earlier dates.
            found = found
                .OrderByDescending(c => c.Score)
                .ThenBy(c => Math.Abs(c.TrackCount - _files.Count))
                .ThenBy(c => c.Type.Contains("Official") ? 0 : 1)
                .ThenBy(c => string.IsNullOrEmpty(c.Date) ? "9999" : c.Date, StringComparer.Ordinal)
                .ToList();
            MergeResults(LookupSource.MusicBrainz, found);
            if (_results.Count == 0)
            {
                if (HasKey)
                {
                    await IdentifyAsync();
                    return;
                }
                ShowStatus("MusicBrainz found nothing. Try a shorter album name, or Identify by sound.");
                return;
            }
            HideStatus();
        }
        catch (OperationCanceledException) { }
        catch (LookupException ex) { ShowStatus(ex.Message); }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowStatus("Something went wrong while searching: " + ex.Message);
        }
    }

    private async Task IdentifyAsync()
    {
        if (!HasKey)
        {
            KeyBar.IsOpen = true;
            KeyBox.Focus(FocusState.Programmatic);
            return;
        }
        KeyBar.IsOpen = false;
        var ct = Restart(ref _searchCts);
        int total = _files.Count, done = 0, failed = 0;
        ShowStatus($"Listening to {total} {(total == 1 ? "song" : "songs")}…", busy: true);
        var perFile = new IReadOnlyList<AcoustIdMatch>[total];
        try
        {
            using var client = new AcoustIdClient(App.Settings.AcoustIdKey);
            using var gate = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
            var tasks = _files.Select(async (f, i) =>
            {
                try
                {
                    string fp;
                    await gate.WaitAsync(ct);
                    try { fp = await Fingerprinter.ComputeAsync(f.Path, ct); }
                    finally { gate.Release(); }
                    perFile[i] = await client.LookupAsync(fp, (int)Math.Round(f.DurationMs / 1000.0), ct);
                }
                catch (LookupException ex) when (!ex.Fatal)
                {
                    Interlocked.Increment(ref failed);
                    perFile[i] = [];
                }
                var n = Interlocked.Increment(ref done);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ct.IsCancellationRequested) StatusText.Text = $"Identifying by sound… {n} of {total}";
                });
            }).ToList();
            await Task.WhenAll(tasks);
            ct.ThrowIfCancellationRequested();

            _soundMatches = AcoustIdParser.RecordingIds(perFile);
            var found = AcoustIdParser.Aggregate(perFile);
            MergeResults(LookupSource.AcoustId, found, selectFirstOfSource: true);
            if (found.Count == 0)
                ShowStatus(_results.Count > 0
                    ? "AcoustID didn't recognise these songs. The name search results are still listed."
                    : "AcoustID didn't recognise these songs. Try searching by album name instead.");
            else HideStatus();
            if (failed > 0) DetailText.Text = $"{failed} {(failed == 1 ? "song" : "songs")} couldn't be fingerprinted.";
        }
        catch (OperationCanceledException) { }
        catch (LookupException ex)
        {
            ShowStatus(ex.Message);
            if (ex.Fatal && ex.Message.Contains("key")) KeyBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowStatus("Something went wrong while identifying: " + ex.Message);
        }
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Text.Trim();
        if (key.Length == 0) return;
        App.Settings.AcoustIdKey = key;
        KeyBar.IsOpen = false;
        _ = IdentifyAsync();
    }

    /// <summary>
    /// Replaces the results from one source with new ones. Order: releases named in your file tags, then AcoustID's,
    /// then MusicBrainz name search. A release found twice is listed once.
    /// </summary>
    private void MergeResults(string source, IReadOnlyList<ReleaseCandidate> found, bool selectFirstOfSource = false)
    {
        static int Rank(string s) => s switch { LookupSource.FileTags => 0, LookupSource.AcoustId => 1, _ => 2 };
        var selectedId = (ResultsList.SelectedItem as ResultRow)?.Id;
        var merged = _results.Where(r => r.Candidate.Source != source)
            .Concat(found.Select(c => new ResultRow(c)))
            .OrderBy(r => Rank(r.Candidate.Source)) // stable: keeps each source's own order
            .DistinctBy(r => r.Id)
            .ToList();

        _populating = true;
        _results.Clear();
        foreach (var r in merged) _results.Add(r);
        _populating = false;

        var pick = selectFirstOfSource ? merged.FirstOrDefault(r => r.Candidate.Source == source) : null;
        pick ??= merged.FirstOrDefault(r => r.Id == selectedId) ?? merged.FirstOrDefault();
        if (pick == null) return;
        if (ReferenceEquals(ResultsList.SelectedItem, pick)) return;
        ResultsList.SelectedItem = pick; // loads it
        ResultsList.ScrollIntoView(pick);
        if (!_resultsFocused) { _resultsFocused = true; KeyboardFocus.FocusList(ResultsList); } // arrow keys go through the results
    }

    private void ShowStatus(string text, bool busy = false)
    {
        StatusText.Text = text;
        StatusRing.IsActive = busy;
        StatusRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusPanel.Visibility = Visibility.Visible;
        ResultsList.Opacity = busy || _results.Count == 0 ? 0.35 : 1;
        FindButton.IsEnabled = IdentifyButton.IsEnabled = !busy;
    }

    private void HideStatus()
    {
        StatusPanel.Visibility = Visibility.Collapsed;
        StatusRing.IsActive = false;
        ResultsList.Opacity = 1;
        FindButton.IsEnabled = IdentifyButton.IsEnabled = true;
    }

    // ============ showing a release ============

    private async Task<ReleaseDetail> GetDetailAsync(string id, CancellationToken ct)
    {
        if (_details.TryGetValue(id, out var d)) return d;
        d = await App.MusicBrainz.GetReleaseAsync(id, ct);
        _details[id] = d;
        return d;
    }

    private async void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populating || ResultsList.SelectedItem is not ResultRow row) return;
        var ct = Restart(ref _detailCts);
        DetailText.Text = "";
        ApplyInfo.Text = "Loading the release…";
        ApplyButton.IsEnabled = false;
        try
        {
            var d = await GetDetailAsync(row.Id, ct);
            ct.ThrowIfCancellationRequested();
            row.Enrich(d);
            ShowRelease(d);
            _ = LoadCoverPreviewAsync(d);
        }
        catch (OperationCanceledException) { }
        catch (LookupException ex) { ApplyInfo.Text = ""; DetailText.Text = ex.Message; }
        catch (Exception ex)
        {
            App.LogError(ex);
            ApplyInfo.Text = "";
            DetailText.Text = "Couldn't load that release: " + ex.Message;
        }
    }

    private void ShowRelease(ReleaseDetail d)
    {
        _release = d;
        _populating = true;
        try
        {
            AlbumArtistBox.Text = d.ArtistCredit;
            AlbumArtistCheck.IsChecked = d.ArtistCredit.Length > 0;

            // Composer: one name for the whole album if every song agrees; otherwise each song gets its own.
            var composers = d.Tracks.Select(t => t.Composer).Where(c => c.Length > 0).Distinct().ToList();
            _composerPerSong = composers.Count > 1 || (composers.Count == 1 && d.Tracks.Any(t => t.Composer.Length == 0));
            ComposerBox.Text = composers.Count == 1 && !_composerPerSong ? composers[0] : "";
            ComposerBox.PlaceholderText = _composerPerSong ? "Different per song (from MusicBrainz). Type to use one name for all." : "";
            ComposerCheck.IsChecked = composers.Count > 0;

            AlbumBox.Text = d.Title;
            AlbumCheck.IsChecked = d.Title.Length > 0;
            PublisherBox.Text = d.Label;
            PublisherCheck.IsChecked = d.Label.Length > 0;

            bool multiDisc = d.DiscCount > 1;
            DiscBox.Text = multiDisc ? "" : "1";
            DiscBox.PlaceholderText = multiDisc ? "per song" : "";
            DiscOfBox.Text = d.DiscCount.ToString();
            DiscCheck.IsChecked = multiDisc;
            DiscHeader.Visibility = multiDisc ? Visibility.Visible : Visibility.Collapsed;

            YearBox.Text = d.Year > 0 ? d.Year.ToString() : "";
            YearCheck.IsChecked = d.Year > 0;

            // Genres MusicBrainz lists (most votes first, spelled the way your library spells them where it has them),
            // then whatever your files say now, then every other genre in your library.
            var library = Grouping.GenreNames(App.Library.AllTracks);
            var spelling = library.ToDictionary(g => g, StringComparer.OrdinalIgnoreCase);
            var suggested = d.Genres.Select(g => spelling.GetValueOrDefault(g.Trim(), g)).ToList();
            var genres = suggested.Concat(_files.Select(f => f.Genre.Trim()).Where(g => g.Length > 0)).Concat(library)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            GenreBox.ItemsSource = genres;
            // Select the item rather than setting Text: an editable ComboBox can drop Text when its items are replaced.
            var top = suggested.FirstOrDefault();
            GenreBox.SelectedIndex = top == null ? -1 : genres.FindIndex(g => string.Equals(g, top, StringComparison.OrdinalIgnoreCase));
            if (top == null) GenreBox.Text = "";
            GenreCheck.IsChecked = d.Genres.Count > 0;

            // Pair files with tracks.
            var files = _files.Select((f, i) =>
            {
                var recs = new HashSet<string>(_soundMatches?.ElementAtOrDefault(i) ?? []);
                if (_extras[i].MusicBrainzTrackId.Length > 0) recs.Add(_extras[i].MusicBrainzTrackId);
                return new AlignFile(i, f.DiscNo, f.TrackNo, f.Title, f.DurationMs, Path.GetFileName(f.Path), recs);
            }).ToList();
            _slots = TrackAligner.Align(d.Tracks, files);
            foreach (var r in _rows) r.PropertyChanged -= Row_PropertyChanged;
            _rows.Clear();
            foreach (var s in _slots) AddRow(new TrackRow(s.Track, FileAt(s), multiDisc, Feat));
        }
        finally
        {
            _populating = false;
        }
        SetDetailVisible(true);
        UpdateWarnings();
        UpdateApplyInfo();
        UpdateMoveButtons();
    }

    private Track? FileAt(AlignSlot s) => s.File is int i ? _files[i] : null;

    private void AddRow(TrackRow row, int? at = null)
    {
        row.PropertyChanged += Row_PropertyChanged;
        if (at is int i) _rows.Insert(i, row);
        else _rows.Add(row);
    }

    private void Row_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrackRow.Include)) UpdateApplyInfo();
    }

    private async Task LoadCoverPreviewAsync(ReleaseDetail d)
    {
        var ct = Restart(ref _coverCts);
        ArtImage.Source = null;
        ArtPlaceholder.Visibility = Visibility.Collapsed;
        ArtRing.IsActive = true;
        ArtCheck.IsEnabled = false;
        CoverOnlyButton.IsEnabled = false;
        ArtCheck.IsChecked = false;
        try
        {
            var bytes = await App.MusicBrainz.GetFrontCoverAsync(d.Id, d.ReleaseGroupId, 250, ct);
            ct.ThrowIfCancellationRequested();
            if (bytes == null)
            {
                ArtPlaceholderText.Text = "No cover on the Cover Art Archive";
                ArtPlaceholder.Visibility = Visibility.Visible;
                return;
            }
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
                await bmp.SetSourceAsync(ms.AsRandomAccessStream());
            ct.ThrowIfCancellationRequested();
            ArtImage.Source = bmp;
            ArtCheck.IsEnabled = true;
            ArtCheck.IsChecked = true;
            CoverOnlyButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.LogError(ex);
            ArtPlaceholderText.Text = "Couldn't load the cover";
            ArtPlaceholder.Visibility = Visibility.Visible;
        }
        finally
        {
            if (!ct.IsCancellationRequested) ArtRing.IsActive = false;
            UpdateApplyInfo();
        }
    }

    private void SetDetailVisible(bool on)
    {
        DetailPanel.Opacity = on ? 1 : 0.4;
        DetailPanel.IsHitTestVisible = on;
    }

    /// <summary>Shows the red "!" next to a field when writing it would change what your files say now.</summary>
    private void UpdateWarnings()
    {
        foreach (var f in _fields)
        {
            if (f.Warn == null || f.Current == null) continue;
            var now = _files.Select((t, i) => f.Current(t, i) ?? "").Distinct().ToList();
            var next = f.Get().Trim();
            bool perSongComposer = ReferenceEquals(f.Check, ComposerCheck) && next.Length == 0 && _composerPerSong;
            bool differs = _release != null && f.Check.IsChecked == true && !perSongComposer &&
                           now.Any(v => v.Length > 0 && !string.Equals(v, next, StringComparison.Ordinal));
            f.Warn.Visibility = differs ? Visibility.Visible : Visibility.Collapsed;
            if (differs)
            {
                var shown = now.Where(v => v.Length > 0).ToList();
                ToolTipService.SetToolTip(f.Warn, shown.Count == 1
                    ? $"Your files now say: {shown[0]}"
                    : $"Your files now say different things: {string.Join(", ", shown.Take(4))}{(shown.Count > 4 ? "…" : "")}");
            }
        }
    }

    private void UpdateApplyInfo()
    {
        var n = _rows.Count(r => r.Include && r.HasFile);
        ApplyButton.IsEnabled = _release != null && n > 0;
        if (_release == null) return;
        var missing = _rows.Count(r => r.HasTrack && !r.HasFile);
        var extra = _rows.Count(r => !r.HasTrack && r.HasFile);
        var parts = new List<string> { $"Writes {n} of {_files.Count} {(_files.Count == 1 ? "song" : "songs")}" };
        if (ArtCheck.IsChecked == true) parts[0] += " with the cover";
        if (missing > 0) parts.Add($"{missing} {(missing == 1 ? "track has" : "tracks have")} no file");
        if (extra > 0) parts.Add($"{extra} {(extra == 1 ? "file isn't" : "files aren't")} on this release");
        ApplyInfo.Text = string.Join(". ", parts) + ".";
        AllCheck.IsChecked = n == 0 ? false : n == _rows.Count(r => r.HasFile) ? true : null;
    }

    // ============ track grid ============

    /// <summary>Clicking into a cell selects its row, so the move arrows act on it.</summary>
    private void TrackCell_GotFocus(object sender, RoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRow row && !ReferenceEquals(TrackList.SelectedItem, row))
            TrackList.SelectedItem = row;
    }

    private void Tracks_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateMoveButtons();

    /// <summary>Right-click a row with a file: offer to show that file in File Explorer.</summary>
    private void Row_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackRow { File: { } file } } row) return;
        var menu = new MenuFlyout();
        menu.Items.Add(TrackMenu.Item("Show in File Explorer", "", () =>
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file.Path}\"")));
        if (e.TryGetPosition(row, out var at)) menu.ShowAt(row, at);
        else menu.ShowAt(row);
        e.Handled = true;
    }

    private void UpdateMoveButtons()
    {
        var i = TrackList.SelectedIndex;
        var hasFile = i >= 0 && i < _rows.Count && _rows[i].HasFile;
        UpButton.IsEnabled = hasFile && i > 0;
        DownButton.IsEnabled = hasFile;
    }

    private void Up_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void Down_Click(object sender, RoutedEventArgs e) => MoveSelected(+1);

    private void MoveSelected(int delta)
    {
        var i = TrackList.SelectedIndex;
        if (i < 0) return;
        var j = TrackAligner.MoveFile(_slots, i, delta);
        if (j == i) return;
        bool multiDisc = _release?.DiscCount > 1;
        for (int k = 0; k < _slots.Count; k++)
        {
            var file = FileAt(_slots[k]);
            if (k >= _rows.Count)
            {
                AddRow(new TrackRow(_slots[k].Track, file, multiDisc, Feat));
            }
            else if (_rows[k].ReleaseTrack == null && !ReferenceEquals(_rows[k].File, file) && !_rows[k].Edited)
            {
                // A row with no track shows the file's own tags; give it a fresh start for its new file.
                _rows[k].PropertyChanged -= Row_PropertyChanged;
                _rows.RemoveAt(k);
                AddRow(new TrackRow(null, file, multiDisc, Feat), k);
            }
            else if (!ReferenceEquals(_rows[k].File, file))
            {
                _rows[k].SetFile(file);
            }
        }
        while (_rows.Count > _slots.Count)
        {
            _rows[^1].PropertyChanged -= Row_PropertyChanged;
            _rows.RemoveAt(_rows.Count - 1);
        }
        TrackList.SelectedIndex = j;
        TrackList.ScrollIntoView(_rows[j]);
        UpdateApplyInfo();
        UpdateMoveButtons();
    }

    private void AllCheck_Click(object sender, RoutedEventArgs e)
    {
        var on = AllCheck.IsChecked != false;
        foreach (var r in _rows.Where(r => r.HasFile)) r.Include = on;
        AllCheck.IsChecked = on;
    }

    private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateApplyInfo();

    // ============ writing ============

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_release is not { } release) return;
        var rows = _rows.Where(r => r.Include && r.File != null).ToList();
        if (rows.Count == 0) return;

        // Numbers must be numbers.
        foreach (var (box, check) in new[] { (DiscBox, DiscCheck), (DiscOfBox, DiscCheck), (YearBox, YearCheck) })
        {
            if (check.IsChecked == true && !IsNumberOrEmpty(box.Text))
            {
                DetailText.Text = "That should be a number.";
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
                return;
            }
        }
        var bad = rows.FirstOrDefault(r => !IsNumberOrEmpty(r.Number) || !IsNumberOrEmpty(r.Disc));
        if (bad != null)
        {
            DetailText.Text = $"Track and disc numbers must be numbers (see \"{bad.Title}\").";
            TrackList.SelectedItem = bad;
            TrackList.ScrollIntoView(bad);
            return;
        }

        byte[]? cover = null;
        if (ArtCheck.IsChecked == true && ArtCheck.IsEnabled)
        {
            ApplyButton.IsEnabled = false;
            ApplyInfo.Text = "Downloading the cover…";
            DetailText.Text = "";
            try
            {
                cover = await App.MusicBrainz.GetFrontCoverAsync(release.Id, release.ReleaseGroupId, TagActions.CoverDownloadSize, _life.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                App.LogError(ex);
                DetailText.Text = "Couldn't download the cover: " + ex.Message + " Untick Artwork to write without it.";
                UpdateApplyInfo();
                return;
            }
        }

        var edits = rows.Select(r => (r.File!, BuildChanges(release, r, cover))).ToList();
        var options = TagActions.CoverOptionsFromSettings(FolderCoverCheck.IsChecked == true);
        if (Collect(edits, options)) return;
        _saving = true;
        Hide();
        _finished.TrySetResult(await TagActions.ApplyEachAsync(edits, options));
    }

    /// <summary>Writes only the found artwork to every song in the dialog; no other tag is touched.</summary>
    private async void CoverOnly_Click(object sender, RoutedEventArgs e)
    {
        if (_release is not { } release) return;
        CoverOnlyButton.IsEnabled = ApplyButton.IsEnabled = false;
        ApplyInfo.Text = "Downloading the cover…";
        DetailText.Text = "";
        byte[]? cover;
        try
        {
            cover = await App.MusicBrainz.GetFrontCoverAsync(release.Id, release.ReleaseGroupId, TagActions.CoverDownloadSize, _life.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            App.LogError(ex);
            cover = null;
            DetailText.Text = "Couldn't download the cover: " + ex.Message;
        }
        if (cover == null)
        {
            if (DetailText.Text.Length == 0) DetailText.Text = "The Cover Art Archive has no cover for this release.";
            CoverOnlyButton.IsEnabled = true;
            UpdateApplyInfo();
            return;
        }
        var options = TagActions.CoverOptionsFromSettings(FolderCoverCheck.IsChecked == true);
        if (Collect(_files.Select(t => (t, new TagChanges { Cover = cover })).ToList(), options)) return;
        _saving = true;
        Hide();
        _finished.TrySetResult(await TagActions.ApplyAsync(_files, new TagChanges { Cover = cover }, options));
    }

    private bool Collect(List<(Track, TagChanges)> edits, CoverOptions options)
    {
        if (!CollectOnly) return false;
        Collected.AddRange(edits);
        CollectedFolderCover = options.WriteFolderCover;
        _saving = true;
        Hide();
        _finished.TrySetResult(edits.Count > 0);
        return true;
    }

    private void FeatCheck_Click(object sender, RoutedEventArgs e)
    {
        var on = FeatCheck.IsChecked == true;
        App.Settings.FeaturedInTitle = on;
        foreach (var r in _rows) r.SetFeaturing(on);
    }

    private bool Feat => FeatCheck.IsChecked == true;

    private static bool IsNumberOrEmpty(string s) => s.Trim().Length == 0 || int.TryParse(s.Trim(), out var n) && n >= 0;

    private static int? NumberOrNull(string s) => int.TryParse(s.Trim(), out var n) ? n : null;

    private TagChanges BuildChanges(ReleaseDetail release, TrackRow row, byte[]? cover)
    {
        var c = new TagChanges
        {
            Title = row.Title.Trim(),
            Artist = row.Artist.Trim(),
            // A blank number on a track from the release clears it; on a file with no track it leaves it alone.
            TrackNo = NumberOrNull(row.Number) ?? (row.HasTrack ? 0 : null),
        };
        if (row.ReleaseTrack is { } rt)
        {
            c.TrackTotal = release.TracksOnDisc(rt.Disc);
            c.MusicBrainzReleaseId = release.Id;
            c.MusicBrainzReleaseGroupId = release.ReleaseGroupId;
            c.MusicBrainzTrackId = rt.RecordingId;
            c.MusicBrainzArtistId = rt.ArtistId;
            c.MusicBrainzReleaseArtistId = release.ArtistId;
        }
        if (AlbumArtistCheck.IsChecked == true) c.AlbumArtist = AlbumArtistBox.Text.Trim();
        if (ComposerCheck.IsChecked == true)
        {
            var typed = ComposerBox.Text.Trim();
            c.Composer = typed.Length > 0 || !_composerPerSong ? typed : row.ReleaseTrack?.Composer ?? "";
        }
        if (AlbumCheck.IsChecked == true) c.Album = AlbumBox.Text.Trim();
        if (PublisherCheck.IsChecked == true) c.Publisher = PublisherBox.Text.Trim();
        if (DiscCheck.IsChecked == true)
        {
            c.DiscNo = NumberOrNull(DiscBox.Text) ?? NumberOrNull(row.Disc) ?? 0;
            c.DiscTotal = NumberOrNull(DiscOfBox.Text) ?? 0;
        }
        if (YearCheck.IsChecked == true) c.Year = NumberOrNull(YearBox.Text) ?? 0;
        if (GenreCheck.IsChecked == true) c.Genre = GenreBox.Text.Trim();
        if (cover != null) c.Cover = cover;
        return c;
    }
}
