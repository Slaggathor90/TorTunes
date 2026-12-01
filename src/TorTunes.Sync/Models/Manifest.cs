namespace TorTunes.Sync.Models;

/// <summary>What a manifest entry is. Covers are the JM21 player's album covers in .tortunes/covers/.</summary>
public enum EntryKind { Track, Playlist, Cover }

/// <summary>One file the preset wrote to the destination, and where it came from (SPEC §7.5).</summary>
public sealed class ManifestEntry
{
    public EntryKind Kind { get; set; } = EntryKind.Track;
    /// <summary>Path relative to the preset's target folder, '/' separated.</summary>
    public string DestPath { get; set; } = "";
    /// <summary>Master path relative to its library root, '/' separated (portable between PCs).</summary>
    public string MasterRelPath { get; set; } = "";
    /// <summary>Normalized absolute master path key on this PC (rebuilt when re-matched).</summary>
    public string MasterKey { get; set; } = "";
    public string MasterAudioHash { get; set; } = "";
    public string MasterTagHash { get; set; } = "";
    /// <summary>Per-file outcome signature (see <see cref="FileDecision.Signature"/>); for playlists, a hash of the content.</summary>
    public string ProfileHash { get; set; } = "";
    public string Action { get; set; } = "copied";
    public string OutCodec { get; set; } = "";
    public int OutBitDepth { get; set; }
    public int OutSampleRate { get; set; }
    public long OutSize { get; set; }
    public DateTime SyncedAt { get; set; }
    /// <summary>
    /// When this song was first copied to the destination (UTC). Kept through tag-only updates, re-encodes, repairs
    /// and moves; a song removed and added again later starts over. Feeds "recently added" in library.json.
    /// </summary>
    public DateTime FirstSyncedAt { get; set; }

    /// <summary>Entries written before <see cref="FirstSyncedAt"/> existed fall back to their synced time.</summary>
    public void FillFirstSynced()
    {
        if (FirstSyncedAt == default) FirstSyncedAt = SyncedAt;
    }

    /// <summary>
    /// <see cref="OutSize"/> while a copy's tags are being edited in place on the destination. If a sync stops
    /// before the edit is finished, the entry keeps this size, no file ever matches it, and the next sync
    /// re-creates the copy (a repair).
    /// </summary>
    public const long EditingSize = -1;

    public ManifestEntry Clone() => (ManifestEntry)MemberwiseClone();
}

/// <summary>The manifest as stored on the destination at {target}/.tortunes/manifest.json.</summary>
public sealed class ManifestDocument
{
    public int Version { get; set; } = 1;
    public string PresetId { get; set; } = "";
    public string PresetName { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public List<ManifestEntry> Entries { get; set; } = [];
}
