namespace TorTunes.Core.Models;

public sealed class LibraryRoot
{
    public long Id { get; set; }

    /// <summary>Where the folder was last seen.</summary>
    public string Path { get; set; } = "";

    /// <summary>The disk the folder is on (see <see cref="Library.IVolumeLocator"/>), or empty if unknown.</summary>
    public string VolumeId { get; set; } = "";

    /// <summary>The folder's path inside that disk, e.g. <c>Music</c> for <c>D:\Music</c>.</summary>
    public string VolumePath { get; set; } = "";
}
