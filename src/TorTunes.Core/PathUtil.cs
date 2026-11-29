using System.Text;

namespace TorTunes.Core;

public static class PathUtil
{
    private static readonly char Sep = System.IO.Path.DirectorySeparatorChar;

    /// <summary>Absolute path, no trailing separator, the system's separators. Keeps original casing.</summary>
    public static string Normalize(string path)
    {
        var full = System.IO.Path.GetFullPath(path.Trim());
        var root = System.IO.Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length)
            full = full.TrimEnd('\\', '/');
        return full;
    }

    /// <summary>
    /// Identity key for a path: ignores case (the library and SD card file systems do) and how accented letters are
    /// stored. "Ø", "Å" or "é" can be one character or a letter plus an accent, and Mac and Windows don't always
    /// write the same form, so both forms give the same key.
    /// </summary>
    public static string Key(string path) => Fold(Normalize(path));

    /// <summary>Same folding as <see cref="Key"/>, for relative paths (no making absolute).</summary>
    public static string Fold(string path) => path.Normalize(NormalizationForm.FormC).ToUpperInvariant();

    /// <summary>Compares relative paths the way <see cref="Key"/> compares absolute ones.</summary>
    public static readonly IEqualityComparer<string> RelComparer = new FoldComparer();

    /// <summary>A folder's key with a trailing separator, for "is inside" prefix tests.</summary>
    public static string FolderPrefix(string folderKey) => folderKey.TrimEnd('\\', '/') + Sep;

    /// <summary>True when <paramref name="child"/> is <paramref name="parent"/> or inside it.</summary>
    public static bool IsSameOrInside(string child, string parent)
    {
        var c = Key(child);
        var p = Key(parent);
        return c == p || c.StartsWith(FolderPrefix(p), StringComparison.Ordinal);
    }

    /// <summary>Path relative to <paramref name="root"/>, '/' separated (portable between systems).</summary>
    public static string Relative(string root, string fullPath) =>
        System.IO.Path.GetRelativePath(Normalize(root), Normalize(fullPath)).Replace(Sep, '/');

    /// <summary>A '/' separated relative path with this system's separators.</summary>
    public static string FromRelative(string rel) => rel.Replace('/', Sep);

    private sealed class FoldComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) =>
            ReferenceEquals(x, y) || x != null && y != null && Fold(x) == Fold(y);

        public int GetHashCode(string s) => Fold(s).GetHashCode(StringComparison.Ordinal);
    }
}
