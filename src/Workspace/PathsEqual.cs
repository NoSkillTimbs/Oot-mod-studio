namespace OotModStudio.Workspace;

/// Whether two paths name the same file or folder, the one way the app compares them: each made a full path, a
/// trailing \ or / dropped, compared ignoring case (Windows paths). A path that can't be made full (bad characters,
/// too long) is compared as it was written, less the trailing separator.
public static class PathsEqual
{
    /// <paramref name="path"/> as a full path without a trailing separator (as written, trimmed, when it can't be).
    public static string Full(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return Path.TrimEndingDirectorySeparator(path); }
    }

    /// True when <paramref name="a"/> and <paramref name="b"/> are the same path (see the class). Null or blank
    /// paths are the same only as each other.
    public static bool Same(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b);
        return string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
    }

    /// For sets and dictionaries keyed by <see cref="Full"/> paths.
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;
}
