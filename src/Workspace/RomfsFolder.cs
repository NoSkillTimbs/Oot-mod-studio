namespace OotModStudio.Workspace;

/// The romfs folder a file sits in: the nearest folder above it named "romfs" (any case). Only the path is read;
/// nothing is looked up on disk.
public static class RomfsFolder
{
    /// The nearest folder above <paramref name="file"/> named "romfs", or null when it isn't under one.
    public static string? Above(string file)
    {
        for (var d = Path.GetDirectoryName(file); d != null; d = Path.GetDirectoryName(d))
            if (Path.GetFileName(d).Equals("romfs", StringComparison.OrdinalIgnoreCase)) return d;
        return null;
    }

    /// <paramref name="file"/> from that romfs folder on, with / separators ("…\romfs\actor\x.zar" -> "romfs/actor/x.zar"),
    /// or null when it isn't under one.
    public static string? PathFromRomfs(string file) =>
        Above(file) is { } romfs ? Path.GetRelativePath(Path.GetDirectoryName(romfs) ?? romfs, file).Replace('\\', '/') : null;
}
