namespace TorTunes.Core;

public static class PathUtil
{
    /// <summary>Absolute path, no trailing separator, backslashes. Keeps original casing.</summary>
    public static string Normalize(string path)
    {
        var full = System.IO.Path.GetFullPath(path.Trim());
        var root = System.IO.Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length)
            full = full.TrimEnd('\\', '/');
        return full;
    }

    /// <summary>Case-insensitive identity key for a path (Windows file systems ignore case).</summary>
    public static string Key(string path) => Normalize(path).ToUpperInvariant();

    /// <summary>True when <paramref name="child"/> is <paramref name="parent"/> or inside it.</summary>
    public static bool IsSameOrInside(string child, string parent)
    {
        var c = Key(child);
        var p = Key(parent);
        if (c == p) return true;
        if (!p.EndsWith('\\')) p += "\\";
        return c.StartsWith(p, StringComparison.Ordinal);
    }

    public static string Relative(string root, string fullPath) =>
        System.IO.Path.GetRelativePath(Normalize(root), Normalize(fullPath)).Replace('\\', '/');
}
