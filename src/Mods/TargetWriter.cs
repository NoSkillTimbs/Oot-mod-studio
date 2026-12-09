using System.Diagnostics;

namespace OotModStudio.Mods;

/// The one place where writes into an install folder happen (review of 2026-11-25, candidate 4; GUARD-B1): copy,
/// write, backup (.bak), delete and the install record, for the Switch install (<see cref="Deployer"/>), the other
/// games' install (Games.ModeLibrary.Install) and the recomps' code-patch rebuild (<see cref="RecompCodePatches"/>).
///
/// A writer is only ever handed out by <see cref="For(string, string)"/>, which asks <see cref="TargetGuard"/> first:
/// inside a test run a real emulator, port or recomp folder is refused there, before anything is written. So an
/// installer written against this class is guarded without having to remember the guard (it was called by hand in
/// one installer, and the other two skipped it).
///
/// Every path a writer is given has to be inside its folder: a path outside it (a ".." in an install record, a
/// mistake in an installer) throws instead of writing or deleting somewhere else. Apart from those two checks each
/// method is the plain file operation it names and throws what that throws, so an installer keeps its own handling
/// of a file the game holds open.
public sealed class TargetWriter
{
    /// The install folder (full path) everything this writer does stays inside.
    public string Folder { get; }
    /// What the folder is, for messages ("Azahar USA", "Longshot").
    public string Name { get; }

    TargetWriter(string folder, string name)
    {
        Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        Name = name;
    }

    /// The writer for an install folder. Inside a test run it throws InvalidOperationException for a folder that isn't
    /// a throwaway one (<see cref="TargetGuard.Check(string, string)"/>); nothing has been written by then.
    public static TargetWriter For(string folder, string name)
    {
        TargetGuard.Check(folder, name);
        return new TargetWriter(folder, name);
    }

    /// The writer for a Switch install target.
    public static TargetWriter For(DeployTarget target) => For(target.Path, target.Name);

    /// The writers for several targets, every one checked before the first is handed out: one refused target stops
    /// the whole install before any other is touched.
    public static IReadOnlyList<TargetWriter> ForAll(IEnumerable<DeployTarget> targets)
    {
        var list = targets.ToList();
        foreach (var t in list) TargetGuard.Check(t);
        return list.ConvertAll(t => new TargetWriter(t.Path, t.Name));
    }

    /// Whether <paramref name="path"/> is the folder or inside it.
    public bool Holds(string path)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        return full.Equals(Folder, StringComparison.OrdinalIgnoreCase) || full.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    string Inside(string path) =>
        Holds(path) ? path : throw new ArgumentException($"'{path}' is outside {Name}'s folder ({Folder}): nothing was written there.", nameof(path));

    /// Makes the install folder itself (and its parents).
    public void CreateFolder() => Directory.CreateDirectory(Folder);

    /// Makes a folder inside the install folder (and its parents).
    public void CreateFolder(string folder) => Directory.CreateDirectory(Inside(folder));

    /// Copies a file into the folder, over what is there. <paramref name="keepTime"/>: the copy gets the source's
    /// time where the drive didn't keep it (how an installed file is known to be unchanged).
    public void Copy(string source, string dest, bool keepTime = false)
    {
        File.Copy(source, Inside(dest), overwrite: true);
        if (!keepTime) return;
        var time = new FileInfo(source).LastWriteTimeUtc;
        if (File.GetLastWriteTimeUtc(dest) != time) File.SetLastWriteTimeUtc(dest, time);
    }

    /// Writes a file in the folder (an in-memory file of the install, a baked main).
    public void WriteBytes(string dest, byte[] data) => File.WriteAllBytes(Inside(dest), data);

    /// Writes a text file in the folder (the install record).
    public void WriteText(string dest, string text) => File.WriteAllText(Inside(dest), text);

    /// Keeps a copy of a file in the folder beside it as &lt;file&gt;.bak (over an older .bak); returns the copy's path.
    public string Backup(string file)
    {
        string bak = Inside(file) + ".bak";
        File.Copy(file, bak, overwrite: true);
        return bak;
    }

    /// Deletes a file in the folder (no error when it isn't there).
    public void Delete(string file) => File.Delete(Inside(file));

    /// Deletes a folder inside the install folder (never the install folder itself).
    public void DeleteFolder(string folder, bool recursive = true)
    {
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(Inside(folder))).Equals(Folder, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"{Name}'s folder itself ({Folder}) is never deleted.", nameof(folder));
        Directory.Delete(folder, recursive);
    }

    /// Deletes <paramref name="from"/> and then each folder above it while they are empty, stopping below the install
    /// folder (which stays, empty or not). Returns how many went.
    public int DeleteEmptyFolders(string? from)
    {
        int gone = 0;
        string? dir = from;
        while (dir != null && Holds(dir) && Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)).Length > Folder.Length &&
               Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            gone++;
            dir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir));
        }
        return gone;
    }

    /// Starts a program that writes into this folder (a recomp's own builder making the new build). Null when the
    /// system started none.
    public Process? Start(ProcessStartInfo program) => Process.Start(program);
}
