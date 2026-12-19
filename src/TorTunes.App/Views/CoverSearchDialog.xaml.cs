using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using TorTunes.App.Services;
using TorTunes.Core.Audio;
using TorTunes.Core.Lookup;
using TorTunes.Core.Models;
using Windows.System;

namespace TorTunes.App.Views;

/// <summary>One cover found online.</summary>
public sealed class CoverChoice
{
    public required string ReleaseId { get; init; }
    /// <summary>Set when this is the release group's cover (the release itself has none).</summary>
    public string? ReleaseGroupId { get; init; }
    public required BitmapImage Image { get; init; }
    public required string Title { get; init; }
    public required string Info { get; init; }
    public int Order { get; init; }
    /// <summary>What the picture looks like, to show the same artwork only once.</summary>
    public ulong Look { get; init; }
}

/// <summary>
/// "Find Cover Art": searches MusicBrainz for the album and shows the covers the Cover Art Archive has for each
/// edition. Pick one and only the artwork is written; no other tag changes.
/// </summary>
public sealed partial class CoverSearchDialog : ContentDialog
{
    private const int MaxReleases = 25;
    private readonly ObservableCollection<CoverChoice> _covers = [];
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _searchCts;
    private bool _autoSelect, _userPicked;

    /// <summary>The chosen cover, full size, after the dialog closes with "Apply cover".</summary>
    public byte[]? Cover { get; private set; }
    public bool WriteFolderCover => FolderCoverCheck.IsChecked == true;

    public CoverSearchDialog(IReadOnlyList<Track> tracks)
    {
        InitializeComponent();
        TorTunes.App.Services.ClickAway.Attach(this);
        Covers.ItemsSource = _covers;
        ArtistSearch.Text = MostCommon(tracks.Select(t => t.GroupArtist));
        AlbumSearch.Text = MostCommon(tracks.Select(t => t.Album));
        FolderCoverCheck.IsChecked = App.Settings.WriteFolderCover;
        Title = tracks.Count == 1 ? "Find Cover Art: 1 song" : $"Find Cover Art: {tracks.Count} songs";
        PrimaryButtonClick += OnApply;
        Loaded += (_, _) =>
        {
            if (XamlRoot != null)
            {
                Root.Width = Math.Clamp(XamlRoot.Size.Width - 160, 560, 900);
                Root.Height = Math.Clamp(XamlRoot.Size.Height - 260, 360, 640);
            }
            _ = FindAsync();
        };
        Closing += (_, _) => _life.Cancel();
    }

    private static string MostCommon(IEnumerable<string> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v)).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";

    private void Find_Click(object sender, RoutedEventArgs e) => _ = FindAsync();

    private void Search_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        _ = FindAsync();
    }

    private async Task FindAsync()
    {
        if (ArtistSearch.Text.Trim().Length == 0 && AlbumSearch.Text.Trim().Length == 0)
        {
            ShowStatus("Type the album name (and artist) and click Find.");
            return;
        }
        _searchCts?.Cancel();
        _searchCts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var ct = _searchCts.Token;
        _userPicked = false;
        _covers.Clear();
        IsPrimaryButtonEnabled = false;
        InfoText.Text = "";
        ShowStatus("Searching MusicBrainz…", busy: true);
        try
        {
            var found = await App.MusicBrainz.SearchReleasesAsync(ArtistSearch.Text, AlbumSearch.Text, 0, ct);
            ct.ThrowIfCancellationRequested();
            var releases = found
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.Type.Contains("Official") ? 0 : 1)
                .ThenBy(c => string.IsNullOrEmpty(c.Date) ? "9999" : c.Date, StringComparer.Ordinal)
                .Take(MaxReleases)
                .ToList();
            if (releases.Count == 0)
            {
                ShowStatus("MusicBrainz found nothing. Try a shorter album name.");
                return;
            }
            ShowStatus($"Fetching covers for {releases.Count} {(releases.Count == 1 ? "edition" : "editions")}…", busy: true);

            // Each edition's own cover first; the same artwork used by several editions is shown once.
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(releases.Select((r, i) => AddCoverAsync(r, null, i, gate, ct)));
            ct.ThrowIfCancellationRequested();

            // No edition has its own cover: fall back to each album's (release group's) cover.
            if (_covers.Count == 0)
            {
                var groups = releases.Where(r => r.ReleaseGroupId.Length > 0).DistinctBy(r => r.ReleaseGroupId).ToList();
                await Task.WhenAll(groups.Select((r, i) => AddCoverAsync(r, r.ReleaseGroupId, i, gate, ct)));
                ct.ThrowIfCancellationRequested();
            }

            if (_covers.Count == 0) ShowStatus("The Cover Art Archive has no covers for this album.");
            else
            {
                HideStatus();
                InfoText.Text = "Pick a cover and click Apply cover. Only the artwork is written; your other tags stay as they are.";
                if (!_userPicked)
                {
                    Covers.SelectedIndex = 0; // best match, unless you already clicked one
                    KeyboardFocus.FocusList(Covers); // arrow keys go through the covers
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (LookupException ex) { ShowStatus(ex.Message); }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowStatus("Something went wrong while searching: " + ex.Message);
        }
    }

    private async Task AddCoverAsync(ReleaseCandidate r, string? groupId, int order, SemaphoreSlim gate, CancellationToken ct)
    {
        byte[]? bytes;
        await gate.WaitAsync(ct);
        try
        {
            // Release only (no group fallback) so each edition shows its own artwork.
            bytes = groupId == null
                ? await App.MusicBrainz.GetFrontCoverAsync(r.Id, null, 250, ct)
                : await App.MusicBrainz.GetFrontCoverAsync(r.Id, groupId, 250, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            App.LogError(ex);
            return;
        }
        finally { gate.Release(); }
        if (bytes == null || ct.IsCancellationRequested) return;
        if (await Task.Run(() => ImageTools.LookFingerprint(bytes), ct) is not ulong look) return;

        // The same artwork is often uploaded separately for many editions: show it once, under the best-ranked edition.
        var twin = _covers.FirstOrDefault(c => ImageTools.LooksAlike(c.Look, look));
        if (twin != null && twin.Order < order) return;

        var bmp = new BitmapImage();
        try
        {
            using var ms = new MemoryStream(bytes);
            await bmp.SetSourceAsync(ms.AsRandomAccessStream());
        }
        catch (Exception ex) { App.LogError(ex); return; } // a picture Windows can't read: skip it
        if (ct.IsCancellationRequested) return;
        Core.Breadcrumbs.Note($"cover search: showing {r.DisplayTitle}");
        var info = string.Join(" · ", new[] { r.Year > 0 ? r.Year.ToString() : "", r.Country, r.Format }.Where(s => s.Length > 0));
        var choice = new CoverChoice
        {
            ReleaseId = r.Id, ReleaseGroupId = groupId, Image = bmp, Order = order, Look = look,
            Title = r.DisplayTitle, Info = info,
        };
        // Re-check after the awaits: another lookalike may have arrived meanwhile.
        twin = _covers.FirstOrDefault(c => ImageTools.LooksAlike(c.Look, look));
        if (twin != null)
        {
            if (twin.Order < order) return;
            var wasSelected = ReferenceEquals(Covers.SelectedItem, twin);
            _covers.Remove(twin);
            if (wasSelected) _userPicked = false;
        }
        // Keep the search's order (best match first) even though covers arrive in any order.
        var at = 0;
        while (at < _covers.Count && _covers[at].Order < order) at++;
        _covers.Insert(at, choice);
        if (Covers.SelectedItem == null) { _autoSelect = true; Covers.SelectedItem = choice; _autoSelect = false; }
        if (StatusPanel.Visibility == Visibility.Visible && StatusRing.IsActive) HideStatus();
    }

    private void Covers_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        IsPrimaryButtonEnabled = Covers.SelectedItem is CoverChoice;
        if (!_autoSelect && Covers.SelectedItem != null) _userPicked = true;
    }

    private void Covers_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Covers.SelectedItem is not CoverChoice) return;
        _ = DownloadAndCloseAsync();
    }

    private async void OnApply(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // closes itself once the full-size cover is downloaded
        await DownloadAndCloseAsync();
    }

    private async Task DownloadAndCloseAsync()
    {
        if (Covers.SelectedItem is not CoverChoice c) return;
        IsPrimaryButtonEnabled = false;
        InfoText.Text = "Downloading the cover…";
        try
        {
            Cover = await App.MusicBrainz.GetFrontCoverAsync(c.ReleaseId, c.ReleaseGroupId, TagActions.CoverDownloadSize, _life.Token);
            if (Cover == null)
            {
                InfoText.Text = "That cover isn't available any more. Pick another one.";
                IsPrimaryButtonEnabled = true;
                return;
            }
            Hide();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.LogError(ex);
            InfoText.Text = "Couldn't download the cover: " + ex.Message;
            IsPrimaryButtonEnabled = true;
        }
    }

    private void ShowStatus(string text, bool busy = false)
    {
        StatusText.Text = text;
        StatusRing.IsActive = busy;
        StatusRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusPanel.Visibility = Visibility.Visible;
        FindButton.IsEnabled = !busy;
    }

    private void HideStatus()
    {
        StatusPanel.Visibility = Visibility.Collapsed;
        StatusRing.IsActive = false;
        FindButton.IsEnabled = true;
    }
}
