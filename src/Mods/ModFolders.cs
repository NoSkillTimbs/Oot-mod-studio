namespace OotModStudio.Mods;

/// Questions about where a file is, asked the same way everywhere.
public static class ModFolders
{
    /// True when <paramref name="file"/> is inside <paramref name="folder"/> (at any depth), or is the folder itself.
    /// "Lib\Malon" does not contain "Lib\Malon (2)\x": the folder is compared with a separator after it, whether
    /// or not the caller wrote one. Case is ignored, as Windows does.
    public static bool Contains(string? folder, string? file)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(file)) return false;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(file));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// The library mod a file belongs to, or null.
    public static LibraryMod? ModOf(ModLibrary library, string file) => library.Mods.FirstOrDefault(m => Contains(m.Folder, file));
}
