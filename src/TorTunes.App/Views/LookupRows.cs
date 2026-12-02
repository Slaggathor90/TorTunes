using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Services;
using TorTunes.Core.Lookup;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>One found release in the results list.</summary>
public sealed partial class ResultRow(ReleaseCandidate c) : ObservableObject
{
    public ReleaseCandidate Candidate { get; private set; } = c;

    public string Id => Candidate.Id;
    public string Country => Candidate.Country;
    public string Year => Candidate.Year > 0 ? Candidate.Year.ToString() : "";
    public string Album => Candidate.DisplayTitle;
    public string AlbumArtist => Candidate.ArtistCredit;
    public string Tracks => Candidate.TrackCount > 0 ? Candidate.TrackCount.ToString() : "";
    public string Source => Candidate.Source == LookupSource.AcoustId
        ? $"AcoustID ({Candidate.FilesMatched})"
        : Candidate.Source;

    [ObservableProperty] public partial string Type { get; set; } = c.Type;
    [ObservableProperty] public partial string Publisher { get; set; } = c.Label;

    /// <summary>AcoustID results don't say the label or release type; fill them in once the details arrive.</summary>
    public void Enrich(ReleaseDetail d)
    {
        if (string.IsNullOrEmpty(Type)) Type = d.Type;
        if (string.IsNullOrEmpty(Publisher)) Publisher = d.Label;
    }
}

/// <summary>
/// One row of the track grid: a track from the found release (editable before writing) and the file it will be
/// written to. Either side may be empty.
/// </summary>
public sealed partial class TrackRow : ObservableObject
{
    private static Brush Normal => ThemeBrushes.SecondaryText;
    private static Brush Warn => ThemeBrushes.Critical;

    public TrackRow(ReleaseTrack? track, Track? file, bool showDisc, bool featuredInTitle)
    {
        ReleaseTrack = track;
        ShowDisc = showDisc ? Visibility.Visible : Visibility.Collapsed;
        if (track != null)
        {
            Number = track.Number.ToString("00");
            Disc = track.Disc.ToString();
            _baseArtist = track.Artist;
            _baseTitle = track.Title;
        }
        else if (file != null)
        {
            // A file with no track on the release: start from its own tags so a quick fix is easy.
            Number = file.TrackNo > 0 ? file.TrackNo.ToString("00") : "";
            Disc = file.DiscNo > 0 ? file.DiscNo.ToString() : "";
            _baseArtist = file.Artist;
            _baseTitle = file.Title;
        }
        SetFeaturing(featuredInTitle);
        SetFile(file);
        _ready = true;
    }

    private readonly bool _ready;
    private readonly string _baseArtist = "", _baseTitle = "";
    private bool _quiet, _textEdited;

    /// <summary>
    /// Shows the artist and title with "feat." artists moved into the title, or as MusicBrainz has them.
    /// Rows whose artist or title you've typed in are left as you wrote them.
    /// </summary>
    public void SetFeaturing(bool on)
    {
        if (_textEdited) return;
        var (a, t) = on ? Featuring.MoveToTitle(_baseArtist, _baseTitle) : (_baseArtist, _baseTitle);
        _quiet = true;
        try { Artist = a; Title = t; }
        finally { _quiet = false; }
    }

    /// <summary>True when this row's artist credits a featured artist (before any moving).</summary>
    public bool HasFeatured => Featuring.HasFeatured(_baseArtist);

    public ReleaseTrack? ReleaseTrack { get; }
    public Track? File { get; private set; }
    public Visibility ShowDisc { get; }

    [ObservableProperty] public partial bool Include { get; set; }
    [ObservableProperty] public partial string Number { get; set; } = "";
    [ObservableProperty] public partial string Disc { get; set; } = "";
    [ObservableProperty] public partial string Artist { get; set; } = "";
    [ObservableProperty] public partial string Title { get; set; } = "";

    /// <summary>True once the user typed in one of this row's cells.</summary>
    public bool Edited { get; private set; }

    partial void OnNumberChanged(string value) => Touch();
    partial void OnDiscChanged(string value) => Touch();
    partial void OnArtistChanged(string value) { if (_ready && !_quiet) _textEdited = true; Touch(); }
    partial void OnTitleChanged(string value) { if (_ready && !_quiet) _textEdited = true; Touch(); Notify(); }

    private void Touch()
    {
        if (!_ready || _quiet) return;
        Edited = true;
        if (File != null) Include = true; // typing in a row means "write this one"
    }

    public bool HasFile => File != null;
    public bool HasTrack => ReleaseTrack != null;
    public string NewTime => ReleaseTrack is { LengthMs: > 0 } t ? Format.Time(t.LengthMs) : "";
    public string OriginalTitle => File == null ? "" : File.DisplayTitle;
    public string OriginalTime => File == null ? "" : Format.Time(File.Duration);
    public string FileName => File == null ? "" : System.IO.Path.GetFileName(File.Path);
    public string FilePath => File?.Path ?? "";

    /// <summary>Hover text for a cell: the full text, or no tooltip at all when the cell is empty.</summary>
    public static object? Tip(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>Red when the file's current title doesn't match the new one (or the file has no track).</summary>
    public Brush OriginalTitleBrush => File != null && (ReleaseTrack == null || !LookupText.SameTitle(File.Title, Title)) ? Warn : Normal;

    /// <summary>Red when the lengths differ by more than 5 seconds: probably the wrong file for this track.</summary>
    public Brush OriginalTimeBrush => File != null && ReleaseTrack is { LengthMs: > 0 } t &&
                                      Math.Abs(File.DurationMs - t.LengthMs) > 5000 ? Warn : Normal;

    public void SetFile(Track? file)
    {
        File = file;
        Include = file != null && (ReleaseTrack != null || Edited);
        Notify();
        OnPropertyChanged(nameof(HasFile));
        OnPropertyChanged(nameof(OriginalTime));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(FilePath));
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(OriginalTitle));
        OnPropertyChanged(nameof(OriginalTitleBrush));
        OnPropertyChanged(nameof(OriginalTimeBrush));
    }
}
