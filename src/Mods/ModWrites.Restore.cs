namespace OotModStudio.Mods;

/// Putting files back (WRITE-B2): Undo, "Restore previous version", the backups list and "Remove from mod" used to
/// copy and delete inside a mod with File.Copy / Backups.Restore / the Recycle Bin and no write session, so the
/// install countdown wasn't held, an install could copy the mod under them, and nothing heard
/// <see cref="Changed"/>. They are writes like any other: they go through a session (<see cref="ModWriteSession.Restore"/>,
/// <see cref="ModWriteSession.Undo"/>, <see cref="ModWriteSession.PutBack"/>, <see cref="ModWriteSession.Touched"/>),
/// are checked for one like the raw writes, and are announced.
public static partial class ModWrites
{
    /// The mod a file belongs to: the mod whose romfs it is in, else (with a studio) the known mod whose folder it
    /// is in; null when it is in no mod.
    public static ModTarget? TargetOf(Studio? studio, string file)
    {
        if (Backups.ModRootOf(file) is { } root)
            return studio != null ? For(studio, root) : new ModTarget(Path.GetFileName(Root(root)), Path.GetFullPath(root));
        if (studio == null) return null;
        string full = Path.GetFullPath(file);
        return Targets(studio).FirstOrDefault(m => full.StartsWith(Root(m.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    static string RelOf(ModTarget mod, string file) => Path.GetRelativePath(mod.Romfs, Path.GetFullPath(file)).Replace('\\', '/');

    /// Copied beside the target and moved over it, like <see cref="WriteRaw"/>: never half a file in the mod.
    static void CopyWhole(string from, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + ".writing";
        try
        {
            File.Copy(from, tmp, overwrite: true);
            File.Move(tmp, file, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// Puts a backup version back over <paramref name="file"/> (a file of <paramref name="mod"/>). The version it
    /// replaces is backed up first (<see cref="ModWrite.Backup"/>: what an Undo puts back; null when there was none).
    public static ModWrite Restore(ModTarget mod, string file, BackupVersion v)
    {
        string rel = RelOf(mod, file);
        bool inside = Inside(mod, rel);
        string? saved = Backups.Save(file);
        CopyWhole(v.File, file);
        var w = new ModWrite(mod, rel, Path.GetFullPath(file), saved);
        Track(w);
        Wrote(w, inside);
        return w;
    }

    /// Undoes a write: puts back what it replaced (its backup), or removes the file it added. Null when there was
    /// nothing to do. No new backup is made (the write's own backup is the older version); when that backup is gone the
    /// mod's file stays (it is the only copy left) and this throws.
    public static ModWrite? Undo(ModWrite w)
    {
        if (w.Same) return null;
        bool inside = Inside(w.Mod, w.RomfsPath);
        if (w.Backup != null && !File.Exists(w.Backup)) throw new IOException($"{w.RomfsPath} was left as it is: the copy of what it replaced ({w.Backup}) is gone.");
        Untrack(w);
        if (w.Backup != null) CopyWhole(w.Backup, w.File);
        else if (File.Exists(w.File)) File.Delete(w.File);
        else return null;
        var undone = new ModWrite(w.Mod, w.RomfsPath, w.File, null);
        Wrote(undone, inside);
        return undone;
    }

    /// Gives a mod file the bytes it had (null: it wasn't there, so it is removed). Null when nothing changed.
    public static ModWrite? PutBack(ModTarget mod, string file, byte[]? bytes)
    {
        string rel = RelOf(mod, file);
        bool inside = Inside(mod, rel);
        if (bytes != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".writing";
            try
            {
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, file, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }
        else if (File.Exists(file)) File.Delete(file);
        else return null;
        var w = new ModWrite(mod, rel, Path.GetFullPath(file), null);
        Wrote(w, inside);
        return w;
    }

    /// Says that <paramref name="file"/> of <paramref name="mod"/> was changed or removed by other means while a
    /// session was open (the Recycle Bin, which only the window can ask for): checked for a session and announced
    /// like a write.
    public static ModWrite Touched(ModTarget mod, string file, string? backup = null)
    {
        string rel = RelOf(mod, file);
        var w = new ModWrite(mod, rel, Path.GetFullPath(file), backup);
        Wrote(w, Inside(mod, rel));
        return w;
    }
}

public sealed partial class ModWriteSession
{
    /// The session's mod, or for a session over any mod the one <paramref name="file"/> is in.
    ModTarget TargetFor(string file) => Mod ?? ModWrites.TargetOf(Studio, file) ?? throw new IOException($"{file} isn't in a mod.");

    /// Puts a backup version back over a file of the mod; the version it replaces is backed up first.
    public ModWrite Restore(string file, BackupVersion v)
    {
        Open();
        return ModWrites.Restore(TargetFor(file), file, v);
    }

    /// Undoes a write into the mod: its backup goes back, or the file it added is removed.
    public ModWrite? Undo(ModWrite w)
    {
        Open();
        return ModWrites.Undo(w);
    }

    /// Gives a file of the mod the bytes it had (null: it is removed).
    public ModWrite? PutBack(string file, byte[]? bytes)
    {
        Open();
        return ModWrites.PutBack(TargetFor(file), file, bytes);
    }

    /// A file of the mod was changed or removed by other means while this session was open (the Recycle Bin).
    public ModWrite Touched(string file, string? backup = null)
    {
        Open();
        return ModWrites.Touched(TargetFor(file), file, backup);
    }
}
