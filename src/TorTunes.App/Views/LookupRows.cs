using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Services;
using TorTunes.Core.Lookup;
using TorTunes.Core.Models;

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
    private static Brush Normal => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
    private static Brush Warn => (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];

    public TrackRow(ReleaseTrack? track, Track? file, bool showDisc)
    {
        ReleaseTrack = track;
        ShowDisc = showDisc ? Visibility.Visible : Visibility.Collapsed;
        if (track != null)
        {
            Number = track.Number.ToString("00");
            Disc = track.Disc.ToString();
            Artist = track.Artist;
            Title = track.Title;
        }
        else if (file != null)
        {
            // A file with no track on the release: start from its own tags so a quick fix is easy.
            Number = file.TrackNo > 0 ? file.TrackNo.ToString("00") : "";
            Disc = file.DiscNo > 0 ? file.DiscNo.ToString() : "";
            Artist = file.Artist;
            Title = file.Title;
        }
        SetFile(file);
        _ready = true;
    }

    private readonly bool _ready;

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
    partial void OnArtistChanged(string value) => Touch();
    partial void OnTitleChanged(string value) { Touch(); Notify(); }

    private void Touch()
    {
        if (!_ready) return;
        Edited = true;
        if (File != null) Include = true; // typing in a row means "write this one"
    }

    public bool HasFile => File != null;
    public bool HasTrack => ReleaseTrack != null;
    public string NewTime => ReleaseTrack is { LengthMs: > 0 } t ? Format.Time(t.LengthMs) : "";
    public string OriginalTitle => File == null ? "" : File.DisplayTitle;
    public string OriginalTime => File == null ? "" : Format.Time(File.Duration);
    public string FileName => File == null ? "" : System.IO.Path.GetFileName(File.Path);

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
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(OriginalTitle));
        OnPropertyChanged(nameof(OriginalTitleBrush));
        OnPropertyChanged(nameof(OriginalTimeBrush));
    }
}
