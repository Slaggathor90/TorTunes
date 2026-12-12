using System.Text.Json.Serialization;
using TorTunes.Core.Models;

namespace TorTunes.Sync.Models;

/// <summary>A sync preset: where, what, and how (SPEC §7.1).</summary>
public sealed class Preset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New preset";
    public Destination Destination { get; set; } = new();
    /// <summary>Folder on the destination that the preset owns, e.g. "Music". Empty = the destination root.</summary>
    public string TargetSubfolder { get; set; } = "Music";
    public Selection Selection { get; set; } = new();
    public ConversionProfile Profile { get; set; } = new();
    public CoverMode CoverMode { get; set; } = CoverMode.KeepAsIs;
    public int CoverMaxPx { get; set; } = 500;
    public string NamingPattern { get; set; } = PathNaming.DefaultPattern;
    public bool ExportPlaylists { get; set; } = true;
    /// <summary>
    /// Write the TorTunes for JM21 player files on each sync (SPEC §7.6): waveforms, album covers, favorites.json and
    /// library.json in {target}/.tortunes/. Off: only the songs and playlists are synced.
    /// </summary>
    public bool WritePlayerFiles { get; set; } = true;
}

public enum CoverMode { KeepAsIs, Resize }

public enum DestinationKind { Folder, Volume }

/// <summary>
/// Where the preset syncs to. A removable volume is identified by its serial number, so the preset
/// follows the card even when Windows gives it a different drive letter.
/// </summary>
public sealed class Destination
{
    public DestinationKind Kind { get; set; } = DestinationKind.Folder;
    /// <summary>Folder kind: the absolute folder path.</summary>
    public string FolderPath { get; set; } = "";
    /// <summary>Volume kind: the Windows volume serial number (older presets; Windows keeps writing it next to <see cref="VolumeId"/>).</summary>
    public uint VolumeSerial { get; set; }
    /// <summary>Volume kind: the disk's id as <see cref="Core.Library.IVolumeLocator"/> writes it ("win-serial:XXXXXXXX", "mac-uuid:..."). Empty in older presets; then the serial is used.</summary>
    public string VolumeId { get; set; } = "";
    /// <summary>Volume kind: label at the time it was chosen (for display).</summary>
    public string VolumeLabel { get; set; } = "";
    /// <summary>Volume kind: path below the volume root (usually empty).</summary>
    public string VolumeRelativePath { get; set; } = "";

    /// <summary>
    /// A drive or folder has been picked on this computer. A preset that arrived from the library disk has none yet
    /// (the destination never travels), and says "Choose where to sync" instead of "Not connected".
    /// </summary>
    [JsonIgnore]
    public bool IsChosen => Kind == DestinationKind.Folder
        ? !string.IsNullOrWhiteSpace(FolderPath)
        : VolumeId.Length > 0 || VolumeSerial != 0;

    public const string ChooseText = "Choose where to sync";

    [JsonIgnore]
    public string DisplayName => Kind == DestinationKind.Folder
        ? FolderPath
        : !string.IsNullOrEmpty(VolumeLabel) ? VolumeLabel : VolumeSerial != 0 ? $"Volume {VolumeSerial:X8}" : "Removable disk";
}

/// <summary>What a preset includes (SPEC §7.2).</summary>
public sealed class Selection
{
    /// <summary>Whole artists by name; includes albums added to them later.</summary>
    public List<string> Artists { get; set; } = [];
    /// <summary>Album keys (see <see cref="Core.Library.Grouping.AlbumKey"/>).</summary>
    public List<string> Albums { get; set; } = [];
    /// <summary>Individual tracks by normalized path key.</summary>
    public List<string> Tracks { get; set; } = [];
    /// <summary>Playlists by id; their current contents are synced.</summary>
    public List<long> Playlists { get; set; } = [];
    /// <summary>Albums unchecked inside a checked artist.</summary>
    public List<string> ExcludedAlbums { get; set; } = [];
    /// <summary>Tracks unchecked inside a checked artist or album.</summary>
    public List<string> ExcludedTracks { get; set; } = [];
    /// <summary>Everything in the library.</summary>
    public bool All { get; set; }

    [JsonIgnore]
    public bool IsEmpty => !All && Artists.Count == 0 && Albums.Count == 0 && Tracks.Count == 0 && Playlists.Count == 0;
}

/// <summary>How files are converted (SPEC §7.3).</summary>
public sealed class ConversionProfile
{
    /// <summary>v1 supports FLAC only.</summary>
    public AudioCodec TargetFormat { get; set; } = AudioCodec.Flac;
    public int MaxBitDepth { get; set; } = 24;
    public int MaxSampleRate { get; set; } = 96000;
    public List<AudioCodec> PassThrough { get; set; } = [AudioCodec.Flac, AudioCodec.Mp3, AudioCodec.Aac, AudioCodec.Alac];

    public static readonly int[] AllowedBitDepths = [16, 24];
    public static readonly int[] AllowedSampleRates = [44100, 48000, 88200, 96000];

    /// <summary>
    /// The preset's conversion rules, read top to bottom. Empty = an older preset that only has the limits above:
    /// it behaves exactly as before, and <see cref="EffectiveRules"/> shows it as rules.
    /// </summary>
    public List<ConversionRule> Rules { get; set; } = [];

    /// <summary>The rules in force: the preset's own, or the old limits written out as rules (same behaviour).</summary>
    public List<ConversionRule> EffectiveRules() => Rules.Count > 0 ? Rules : FromLimits();

    private List<ConversionRule> FromLimits()
    {
        var rules = new List<ConversionRule>();
        void CopyRule(RuleSource s) => rules.Add(new ConversionRule
        {
            Source = s, When = RuleWhen.UpTo, MaxBitDepth = MaxBitDepth, MaxSampleRate = MaxSampleRate, Action = RuleAction.Copy,
        });
        bool Has(AudioCodec c) => PassThrough.Contains(c);
        if (Has(AudioCodec.Flac) && Has(AudioCodec.Alac)) CopyRule(RuleSource.FlacOrAlac);
        else { if (Has(AudioCodec.Flac)) CopyRule(RuleSource.Flac); if (Has(AudioCodec.Alac)) CopyRule(RuleSource.Alac); }
        if (Has(AudioCodec.Wav) && Has(AudioCodec.Aiff)) CopyRule(RuleSource.WavOrAiff);
        else { if (Has(AudioCodec.Wav)) CopyRule(RuleSource.Wav); if (Has(AudioCodec.Aiff)) CopyRule(RuleSource.Aiff); }
        rules.Add(new ConversionRule
        {
            Source = RuleSource.AnyLossless, When = RuleWhen.Any, Action = RuleAction.Convert, Format = OutputFormat.Flac,
            OutBitDepth = MaxBitDepth, OutSampleRate = MaxSampleRate,
        });
        rules.Add(new ConversionRule { Source = RuleSource.Lossy, When = RuleWhen.Any, Action = RuleAction.Copy });
        return rules;
    }

    /// <summary>One short line for the preset page: what gets converted, and to what.</summary>
    public string Summary()
    {
        var targets = EffectiveRules().Where(r => r.Action == RuleAction.Convert)
            .Select(r => $"{r.Format.Label()} {r.OutQualityText}").Distinct().ToList();
        return targets.Count == 0 ? "Everything copied as it is" : "Converts to " + string.Join(", ", targets);
    }
}
