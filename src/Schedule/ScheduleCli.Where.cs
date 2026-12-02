using System.Globalization;
using OotModStudio.Mods;
using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// <c>schedule where | force | place</c>: where characters are, and moving them (see <see cref="NpcPlaces"/>).
public static partial class ScheduleCli
{
    /// The character's day schedule (the loose file), by its name or its actor; case does not matter.
    public static CharacterSchedule? FindCharacter(IEnumerable<CharacterSchedule> all, string name) =>
        all.FirstOrDefault(s => !s.InPack && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? all.FirstOrDefault(s => !s.InPack && s.Character.Equals(name, StringComparison.OrdinalIgnoreCase));

    static int WhereCmd(Studio studio, List<string> a)
    {
        string? mod = Opt(a, "--mod");
        if (a.Count < 1) throw new ArgumentException("schedule where <character> [--mod <folder>]");
        var all = ScheduleReader.ReadAll(studio, mod);
        var s = FindCharacter(all, a[0]);
        string actor = s?.Character ?? a[0];
        var places = NpcPlaces.ScanAll(studio, mod, progress: new Progress<string>(Console.Error.WriteLine));
        var mine = places.GetValueOrDefault(actor) ?? [];
        if (s == null && mine.Count == 0) throw new ArgumentException($"No schedule and no placement for {a[0]}.");
        Console.Write(NpcPlaces.Where(actor, s, mine).Describe());
        return 0;
    }

    /// A session over the schedules as the mod has them, for the commands that edit.
    static (ScheduleSession Session, ModTarget Mod) SessionFor(Studio studio, string modFolder)
    {
        string root = Path.GetFullPath(modFolder);
        var mod = new ModTarget(Path.GetFileName(root.TrimEnd('\\', '/')), root);
        var session = new ScheduleSession(studio, () => mod);
        session.Use(ScheduleReader.ReadAll(studio, root), root);
        return (session, mod);
    }

    static int Finish(Studio studio, ScheduleSession session, ModTarget mod, EditOutcome o, bool plan)
    {
        foreach (var e in o.Result.Errors) Console.WriteLine("error: " + e);
        if (!o.Ok) return 1;
        foreach (var d in o.Result.Done) Console.WriteLine(d);
        foreach (var w in o.Result.Warnings) Console.WriteLine("warning: " + w);
        foreach (var n in o.Result.Notes.Distinct()) Console.WriteLine("note: " + n);
        var files = session.Dirty.Select(s => s.PackMember ?? s.RomfsPath).Concat(session.DirtyScenes.Select(Banc.PathOf)).ToList();
        if (plan)
        {
            Console.WriteLine($"Plan only: {files.Count} file(s) would be written into {mod.Root}: {string.Join(", ", files)}");
            return 0;
        }
        WriteReport report;
        using (var writing = ModWrites.Open(studio, mod, "the schedules"))
        {
            report = session.Write(mod);
            if (report.AllWritten) writing.Commit(); else writing.Fail();
        }
        foreach (var line in report.Lines()) Console.WriteLine(line);
        return report.AllWritten ? 0 : 2;
    }

    static int ForceCmd(Studio studio, List<string> a)
    {
        bool plan = a.Remove("--plan"), onlyHere = a.Remove("--only-here");
        if (a.Count < 3) throw new ArgumentException("schedule force <character> <table#|default> <mod folder> [--plan] [--only-here]");
        var (session, mod) = SessionFor(studio, a[2]);
        var s = FindCharacter(session.All, a[0]) ?? throw new ArgumentException($"No schedule named {a[0]}");
        int table = a[1].Equals("default", StringComparison.OrdinalIgnoreCase) ? -1 : int.Parse(a[1].TrimStart('#'), CultureInfo.InvariantCulture);
        return Finish(studio, session, mod, session.ForceTable(s, table, onlyHere), plan);
    }

    static int PlaceCmd(Studio studio, List<string> a)
    {
        bool plan = a.Remove("--plan"), alongside = a.Remove("--alongside"), always = a.Remove("--always");
        string? like = Opt(a, "--like"), off = Opt(a, "--offset"), hash = Opt(a, "--hash");
        if (a.Count < 3 || like == null) throw new ArgumentException("schedule place <character> <scene> --like <other character> <mod folder> [--plan] [--alongside [--offset x,y,z]] [--always] [--hash <instance>]");
        var (session, mod) = SessionFor(studio, a[2]);
        var who = FindCharacter(session.All, a[0]) ?? throw new ArgumentException($"No schedule named {a[0]}");
        string likeActor = FindCharacter(session.All, like)?.Character ?? like;
        var spots = (NpcPlaces.ScanAll(studio, mod.Root, animals: true).GetValueOrDefault(likeActor) ?? [])
            .Where(p => p.Scene.Contains(a[1], StringComparison.OrdinalIgnoreCase) || p.Where.Contains(a[1], StringComparison.OrdinalIgnoreCase))
            .Where(p => hash == null || p.Hash.ToString(CultureInfo.InvariantCulture) == hash).ToList();
        if (spots.Count == 0) throw new ArgumentException($"{likeActor} has no placement in a scene matching \"{a[1]}\" (see: schedule where {likeActor}).");
        if (spots.Count > 1) throw new ArgumentException($"{likeActor} has {spots.Count} placements there; name one with --hash: " + string.Join("; ", spots.Select(p => $"{p.Hash} in {p.Scene}" + (p.Gate != null ? $" while {p.Gate.Exact}" : ""))));
        float[] offset = off?.Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray() ?? [0, 0, 0];
        if (offset.Length != 3) throw new ArgumentException("--offset needs x,y,z");
        var o = session.PlaceAt(who, spots[0].Id, alongside ? ScheduleSession.SpotMode.Alongside : ScheduleSession.SpotMode.Instead, always, offset);
        return Finish(studio, session, mod, o, plan);
    }
}
