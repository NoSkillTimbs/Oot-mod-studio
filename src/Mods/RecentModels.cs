namespace OotModStudio.Mods;

/// The models the user worked on last: what the Models list shows on top.
public static class RecentModels
{
    /// A model file of a mod. <paramref name="RomfsPath"/>: "Model/Npc_X.Npc_X.bfres.zs".
    public sealed record Edit(string RomfsPath, string Mod, DateTime At);

    /// The newest edit of each model in the user's own mods (imports, skins, swaps, saved positions: whatever writes a
    /// model file), newest first. Mods that came from someone else don't count: their files were only copied in.
    public static List<Edit> Of(IEnumerable<LibraryMod> mods)
    {
        var all = new Dictionary<string, Edit>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods.Where(m => !m.IsImported))
            try
            {
                var dir = new DirectoryInfo(Path.Combine(m.Romfs, "Model"));
                if (!dir.Exists) continue;
                var instead = new Stands(m.Folder);
                foreach (var f in dir.EnumerateFiles("*.bfres*"))
                    if (instead.For("Model/" + f.Name) is var path && (!all.TryGetValue(path, out var had) || had.At < f.LastWriteTime)) all[path] = new Edit(path, m.Name, f.LastWriteTime);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // a mod being written or taken away: without it
        return [.. all.Values.OrderByDescending(e => e.At)];
    }

    /// Whose model a mod's file stands for. An import onto Link and a character swap write a model under a name of their
    /// own (Model/Player_Adult.Player_Import_Adult.bfres.zs) and the character's pack points at it; the mod's build record
    /// says whose it is.
    public sealed class Stands(string modFolder)
    {
        Dictionary<string, string>? _of;
        /// The character's own model path, or the path itself.
        public string For(string romfsPath)
        {
            string[] name = Path.GetFileName(romfsPath).Split('.');
            if (name.Length < 4 || name[0] == name[1]) return romfsPath;   // (an animation file, a character's own model)
            _of ??= Read();
            if (_of.TryGetValue(romfsPath, out var whose)) return whose;
            // an import whose record is gone: its name says it
            return name[1] is "Player_Import_Adult" or "Player_Import_Child" ? $"Model/{name[0]}.{name[0]}.{string.Join('.', name.Skip(2))}" : romfsPath;
        }

        Dictionary<string, string> Read()
        {
            var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, entry) in Import.BuildRecords.ForMod(modFolder))
                // an import is recorded under the character's model, a swap under its own with the character's beside it
                if (entry.Build is { Swap: not null, MadeFrom: { } whose }) { res[key] = whose; foreach (var f in entry.Files) res.TryAdd(f, whose); }
                else if (entry.Build?.Model is { } own) res[own] = key;
            return res;
        }
    }

    /// The characters whose model a mod replaces with a file of another name, and that mod: what a look at the character's
    /// own file can't tell. <paramref name="winners"/>: the model files the game loads and whose they are.
    public static Dictionary<string, ModTarget> Replaced(IEnumerable<(string RomfsPath, ModTarget Mod)> winners)
    {
        var res = new Dictionary<string, ModTarget>(StringComparer.OrdinalIgnoreCase); var mods = new Dictionary<string, Stands>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, mod) in winners)
        {
            if (!mods.TryGetValue(mod.Root, out var s)) mods[mod.Root] = s = new(mod.Root);
            if (s.For(path) is var whose && whose != path) res.TryAdd(whose, mod);
        }
        return res;
    }

    /// "just now", "20 minutes ago", "3 hours ago", "yesterday", "5 days ago", else the date.
    public static string Ago(DateTime at, DateTime now)
    {
        var t = now - at;
        static string N(int n, string what) => n == 1 ? $"1 {what} ago" : $"{n} {what}s ago";
        return t.TotalMinutes < 2 ? "just now" : t.TotalHours < 1 ? N((int)t.TotalMinutes, "minute") : t.TotalHours < 12 || at.Date == now.Date ? N((int)t.TotalHours, "hour")
            : (now.Date - at.Date).Days == 1 ? "yesterday" : t.TotalDays < 14 ? N((now.Date - at.Date).Days, "day") : at.ToString("d");
    }
}
