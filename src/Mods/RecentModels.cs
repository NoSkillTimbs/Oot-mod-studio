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
                foreach (var f in dir.EnumerateFiles("*.bfres*"))
                    if ("Model/" + f.Name is var path && (!all.TryGetValue(path, out var had) || had.At < f.LastWriteTime)) all[path] = new Edit(path, m.Name, f.LastWriteTime);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // a mod being written or taken away: without it
        return [.. all.Values.OrderByDescending(e => e.At)];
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
