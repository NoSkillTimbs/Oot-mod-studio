namespace OotModStudio.Workspace;

/// The copies the importers make of the user's files so that a reader can open them: Blender's exports and repaired
/// glTF files (kept, so the next look at the same file is quick), and files copied to a path the reader can read (made
/// anew every time). <see cref="KeptFiles"/> removes them.
public static class ImportCopies
{
    /// A test run's own folder (its module initializer sets it), so tests never write to the user's.
    internal static string? FolderForTests;
    static string Root => FolderForTests ?? AppPaths.Local;
    /// Blender's exports and the repaired glTF copies.
    public static string Converted => Path.Combine(Root, "blend_cache");
    /// Copies at a path of plain letters.
    public static string PlainPath => Path.Combine(Root, "unicode_read");

    // an import may be open on one for hours. A note beside a copy ("x.glb.note") goes with it; the export scripts stay
    internal static readonly KeptFiles KeptConverted = new(() => Converted, 512L << 20,
        name => name.IndexOf(".glb", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? name[..(at + 4)] : null) { Recent = TimeSpan.FromHours(12) };
    internal static readonly KeptFiles KeptPlainPath = new(() => PlainPath, 0, _ => null) { Folders = true, Recent = TimeSpan.FromHours(12) };
}
