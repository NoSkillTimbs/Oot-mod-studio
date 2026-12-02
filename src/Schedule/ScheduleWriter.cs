using OotModStudio.Mods;
using OotModStudio.Containers;

namespace OotModStudio.Schedule;

/// Writes edited schedules into a mod, through <see cref="ModWrites"/> (so each replaced file is backed up, the
/// file is written whole, and the Mods tab hears of it): the loose BYML (Component/AIScheduleParam/…bgyml,
/// uncompressed like the game's) or members of Pack/AIScheduleParam.pack.zs (the mod's copy of the pack, else the
/// game's, rewritten ONCE with every edited member and recompressed with the game dictionary).
public static class ScheduleWriter
{
    /// The file's own document with the edited tables: the merged DefaultSchedule / ConditionalSchedule replace the
    /// file's own (inherited tables become the file's, which is what the merge meant anyway). Right only for the
    /// mod the schedule was read from: writing into another mod goes through <see cref="ScheduleSession.Write"/>,
    /// which puts the edits on that mod's own copy.
    public static Dictionary<string, object?> OwnDocument(CharacterSchedule s)
    {
        var own = ScheduleEditor.Copy(s.Own);
        foreach (var key in new[] { "DefaultSchedule", "ConditionalSchedule" })
            if (s.Merged.ContainsKey(key)) own[key] = ScheduleEditor.DeepCopy(s.Merged[key]);
        return own;
    }

    public static byte[] Bytes(CharacterSchedule s) => BymlDoc.Write(OwnDocument(s), s.Version);

    public sealed record Written(string File, string? Backup, string RomfsPath);

    /// One file of a write: the schedules in it, and the write or why it failed.
    public sealed record FileResult(string RomfsPath, IReadOnlyList<CharacterSchedule> Schedules, ModWrite? Write, string? Error)
    {
        public bool Ok => Write != null;
    }

    static ModTarget Target(string modRoot)
    {
        string root = Path.GetFullPath(modRoot);
        return new ModTarget(Path.GetFileName(root.TrimEnd('\\', '/')), root);
    }

    /// Writes one schedule as it is in memory into the mod it was read from.
    public static Written Write(Studio studio, CharacterSchedule s, string modRoot)
    {
        var r = WriteFiles(studio, Target(modRoot), [(s, Bytes(s))])[0];
        if (r.Write == null) throw new IOException(r.Error);
        return new Written(r.Write.File, r.Write.Backup, r.RomfsPath);
    }

    /// Writes schedule documents into a mod: each loose file on its own, and every quest-step variant in one
    /// rewrite of the pack (one backup). A file that fails doesn't stop the others; each has its result.
    public static List<FileResult> WriteFiles(Studio studio, ModTarget mod, IReadOnlyList<(CharacterSchedule Schedule, byte[] Bytes)> documents)
    {
        var res = new List<FileResult>();
        foreach (var (s, bytes) in documents.Where(d => !d.Schedule.InPack))
        {
            try { res.Add(new FileResult(s.RomfsPath, [s], ModWrites.Write(studio, mod, s.RomfsPath, bytes), null)); }
            catch (Exception e) { res.Add(new FileResult(s.RomfsPath, [s], null, e.Message)); }
        }
        var members = documents.Where(d => d.Schedule.InPack).ToList();
        if (members.Count > 0)
        {
            var schedules = members.Select(m => m.Schedule).ToList();
            try
            {
                var pack = ModdedRomfs.Read(studio, ScheduleReader.Pack, mod.Root) ?? throw new FileNotFoundException(ScheduleReader.Pack);
                var plain = ReplaceMembers(pack.Plain, members.ToDictionary(m => m.Schedule.PackMember!, m => m.Bytes, StringComparer.Ordinal));
                res.Add(new FileResult(ScheduleReader.Pack, schedules, ModWrites.Write(studio, mod, ScheduleReader.Pack, plain), null));
            }
            catch (Exception e) { res.Add(new FileResult(ScheduleReader.Pack, schedules, null, e.Message)); }
        }
        return res;
    }

    /// The SARC with one member's bytes replaced (other members, order, hash key and alignment as SarcSharp keeps them).
    public static byte[] ReplaceMember(byte[] plainSarc, string member, byte[] data) => ReplaceMembers(plainSarc, new Dictionary<string, byte[]> { [member] = data });

    /// The SARC with several members replaced in one rewrite.
    public static byte[] ReplaceMembers(byte[] plainSarc, IReadOnlyDictionary<string, byte[]> members) => GameSarc.ReplaceMembers(plainSarc, members);
}
