using System.Collections.Concurrent;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Anim;

/// A mod's copy of an animation set is changed by reading it, putting clips in and writing it whole, with the record of
/// what was replaced beside it. Everything that does so does it in <see cref="Alone"/>: two changes made at once would
/// each write the set as it was before the other.
public static class SetChanges
{
    static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// Runs a change of a mod's sets while no other one runs on the same mod (one change may make another inside it).
    public static T Alone<T>(ModTarget mod, Func<T> change)
    {
        lock (Locks.GetOrAdd(ModWrites.Root(mod.Root), _ => new object())) return change();
    }

    /// A romfs file as the mod has it, else the game's, decompressed; null when neither has it.
    public static byte[]? Plain(Studio studio, ModTarget mod, string path)
    {
        string f = mod.FileFor(path);
        var raw = File.Exists(f) ? File.ReadAllBytes(f) : studio.Vanilla?.Read(path);
        return raw != null && Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, path) : raw;
    }
}
