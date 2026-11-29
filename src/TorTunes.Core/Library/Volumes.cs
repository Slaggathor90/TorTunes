namespace TorTunes.Core.Library;

/// <summary>
/// Identifies disks, so a library folder is remembered as "this folder on that disk" rather than a drive letter
/// (which can change on Windows, and is a different path altogether on a Mac). Each system has its own implementation.
/// </summary>
public interface IVolumeLocator
{
    /// <summary>A stable ID for the disk holding <paramref name="path"/>, or null if it can't be told.</summary>
    string? IdOf(string path);

    /// <summary>Where the disk is right now (e.g. <c>F:\</c>), or null if it isn't connected.</summary>
    string? RootOf(string volumeId);
}

public static class Volumes
{
    /// <summary>Set by the app at startup. Without one, library folders are kept by path only.</summary>
    public static IVolumeLocator? Locator { get; set; }
}

/// <summary>A library folder found on its disk under a new path (e.g. the drive letter changed).</summary>
public sealed record RootMove(long RootId, string OldPath, string NewPath);
