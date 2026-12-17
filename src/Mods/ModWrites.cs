using OotModStudio.Restbl;

namespace OotModStudio.Mods;

/// A mod something can be written into: a library mod, or the Workshop mod when it lives outside the library.
public sealed record ModTarget(string Name, string Root)
{
    public string Romfs => Path.Combine(Root, "romfs");
    public string FileFor(string romfsPath) => Path.Combine(Romfs, romfsPath.Replace('/', Path.DirectorySeparatorChar));
}

/// A game file as a mod changes it: the mod's copy when it has one, else the game's own, unpacked.
/// <see cref="Stamp"/> changes whenever the bytes could have: use it in cache keys.
public sealed record GameFile(string RomfsPath, byte[] Plain, string? ModRoot, string Stamp)
{
    public bool FromMod => ModRoot != null;
}

/// Reading game files through a mod. One place for "the mod's copy if it has one, else the game's, unpacked":
/// schedules, sequences, animation sets and message archives all read this way.
public static class ModdedRomfs
{
    static string ModFile(string modRoot, string romfsPath) => Path.Combine(modRoot, "romfs", romfsPath.Replace('/', Path.DirectorySeparatorChar));

    /// The mod's file for a romfs path, when it has one.
    public static string? Override(string? modRoot, string romfsPath)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) return null;
        string f = ModFile(modRoot, romfsPath);
        return File.Exists(f) ? f : null;
    }

    /// Identifies the bytes <see cref="Read"/> would return, without reading them: the mod file's time and size,
    /// or the game dump for the game's own copy.
    public static string Stamp(Studio studio, string romfsPath, string? modRoot)
    {
        if (Override(modRoot, romfsPath) is { } f)
        {
            var fi = new FileInfo(f);
            return $"mod|{fi.FullName}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
        }
        var van = studio.Vanilla;
        return $"game|{van?.Description}|{van?.Count}|{romfsPath}";
    }

    /// The file as the mod has it, else as the game has it; null when neither does. Unpacked when it is zstd.
    public static GameFile? Read(Studio studio, string romfsPath, string? modRoot = null)
    {
        string stamp = Stamp(studio, romfsPath, modRoot);
        if (Override(modRoot, romfsPath) is { } f)
            return new GameFile(romfsPath, studio.ReadPlain(f, romfsPath), Path.GetFullPath(modRoot!), stamp);
        var raw = studio.Vanilla?.Read(romfsPath);
        if (raw == null) return null;
        return new GameFile(romfsPath, GameData.IsZstd(raw) ? studio.Game.Decompress(raw, romfsPath) : raw, null, stamp);
    }

    /// The game's own copy, whatever any mod has.
    public static GameFile? ReadGame(Studio studio, string romfsPath) => Read(studio, romfsPath, null);
}

/// One written file: where it went, and the copy of what it replaced.
public sealed record ModWrite(ModTarget Mod, string RomfsPath, string File, string? Backup)
{
    public string Folder => Path.GetDirectoryName(File)!;
}

/// Writing into a mod. Every editor (schedules, dialogue, animation import, sequence slots, dropped textures)
/// writes through here, so each write is backed up the same way, lands where the user chose, and is announced:
/// the Mods tab listens to <see cref="Changed"/> to show that the emulator is now behind the library.
/// Every write belongs to a write session (<see cref="Open"/>, ModWrites.Session.cs): the session holds the install
/// gate, so an install never copies a mod while it is half-written. A write with no session open for its mod is
/// refused under <see cref="RequireSessions"/> (tests) and reported through <see cref="OutsideSession"/> otherwise.
public static partial class ModWrites
{
    /// Raised after a file in a mod was written or removed (on the thread that did it).
    public static event Action<ModWrite>? Changed;

    /// The mods that can be written into: the library's, and the Workshop mod when it is outside the library.
    public static List<ModTarget> Targets(Studio studio)
    {
        var res = new List<ModTarget>();
        try { foreach (var m in studio.Library.Mods) res.Add(new ModTarget(m.Name, Path.GetFullPath(m.Folder))); } catch { }
        if (Current(studio) is { } cur && !res.Any(m => m.Root.Equals(cur.Root, StringComparison.OrdinalIgnoreCase))) res.Add(cur);
        return res;
    }

    /// The mod chosen for edits elsewhere in the app (Workshop: "Pick the mod"); null when none is chosen.
    public static ModTarget? Current(Studio studio)
    {
        if (string.IsNullOrWhiteSpace(studio.Config.ModRoot)) return null;
        string root = Path.GetFullPath(studio.Config.ModRoot);
        return new ModTarget(Path.GetFileName(root.TrimEnd('\\', '/')), root);
    }

    /// The target for a mod folder (a library mod's name when it is one).
    public static ModTarget For(Studio studio, string modRoot)
    {
        string root = Path.GetFullPath(modRoot);
        return Targets(studio).FirstOrDefault(m => m.Root.Equals(root, StringComparison.OrdinalIgnoreCase))
               ?? new ModTarget(Path.GetFileName(root.TrimEnd('\\', '/')), root);
    }

    /// Writes a file into the mod. <paramref name="plain"/> is the unpacked content: a ".zs" path is packed the way
    /// the game reads that file. The mod's previous copy is backed up first (&lt;mod&gt;/.backups).
    public static ModWrite Write(Studio studio, ModTarget mod, string romfsPath, byte[] plain)
    {
        bool pack = romfsPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) && !GameData.IsZstd(plain);
        return WriteRaw(mod, romfsPath, pack ? studio.Game.Compress(plain, romfsPath) : plain);
    }

    /// Writes bytes as they are (already packed, or a file the game stores unpacked).
    public static ModWrite WriteRaw(ModTarget mod, string romfsPath, byte[] bytes)
    {
        bool inside = Inside(mod, romfsPath);
        string file = mod.FileFor(romfsPath);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string? backup = File.Exists(file) ? Backups.Save(file) : null;
        // written beside the target and moved over it: a crash or a full disk never leaves half a file in the mod
        string tmp = file + ".writing";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, file, overwrite: true);
        }
        catch
        {
            // a half-written temp file would otherwise sit in the mod's romfs and be installed with it
            try { File.Delete(tmp); } catch { }
            throw;
        }
        var w = new ModWrite(mod, romfsPath, file, backup);
        Wrote(w, inside);
        return w;
    }

    /// Writes several files as one change: when one can't be written (held by another program, a full disk), the ones
    /// already written go back to what they were and the failure is thrown. Make every file's bytes first.
    public static List<ModWrite> WriteAll(ModTarget mod, IReadOnlyList<(string RomfsPath, byte[] Bytes)> files)
    {
        var done = new List<ModWrite>();
        try { foreach (var (path, bytes) in files) done.Add(WriteRaw(mod, path, bytes)); }
        catch { UndoAll(done); throw; }
        return done;
    }

    /// Puts back what <paramref name="writes"/> replaced, the last first. One that can't be put back doesn't stop the others.
    public static void UndoAll(IReadOnlyList<ModWrite> writes)
    {
        foreach (var w in writes.Reverse())
            try { Undo(w); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Removes the mod's copy of a file (backed up first), so the game's own is used again. Null when it had none.
    public static ModWrite? Remove(ModTarget mod, string romfsPath)
    {
        bool inside = Inside(mod, romfsPath);
        string file = mod.FileFor(romfsPath);
        if (!File.Exists(file)) return null;
        string? backup = Backups.Save(file) ?? throw new IOException($"Couldn't back up {file}, so it was left in place.");
        File.Delete(file);
        var w = new ModWrite(mod, romfsPath, file, backup);
        Wrote(w, inside);
        return w;
    }
}
