using OotModStudio.Restbl;

namespace OotModStudio.Mods;

/// `game-update …`: find what a game update changed and fix the library's mods for it.
public static class GameUpdateCli
{
    public const string Usage = """

          game-update status [--nup <file.nup>]            the dump's game versions, and whether one is newer than the RESTBL data
          game-update scan [--nup <new.nup>] [--from <ver>] [--all] [--no-data]
                                                           what changed between the version the mods were made for and the newest
                                                           (--nup: a newer dump that replaces the current one; --all lists every
                                                           file); builds the new version's vanilla size table and checksums
          game-update plan [--mod <name>]                  what each mod needs for the last scanned update
          game-update apply [--mod <name>] [--dry-run]     fix the mods (each file backed up first; mod.json records the version)
        """;

    public static int Run(Studio studio, string[] args)
    {
        var a = args.ToList();
        if (a.Count == 0 || a[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return 0; }
        string cmd = a[0];
        a.RemoveAt(0);
        string? Opt(string name) { int i = a.IndexOf(name); if (i < 0 || i + 1 >= a.Count) return null; var v = a[i + 1]; a.RemoveRange(i, 2); return v; }
        bool Flag(string name) => a.Remove(name);
        var progress = new SyncProgress<UpdateProgress>(p => { if (p.Total == 0 || p.Done == p.Total) Console.WriteLine("  " + p.Text); });
        using var svc = new GameUpdateService(studio);
        switch (cmd)
        {
            case "status":
            case "detect":
                Console.WriteLine(svc.Detect(Opt("--nup")).Text);
                return 0;

            case "scan":
            {
                string? nup = Opt("--nup");
                int? from = Opt("--from") is { } f ? ParseVersion(f) : null;
                bool all = Flag("--all"), noData = Flag("--no-data");
                var status = svc.Detect(nup);
                Console.WriteLine(status.Text);
                var report = svc.Scan(nup, from, out var msg, buildData: !noData, progress);
                if (report == null) { Console.WriteLine(msg); return 0; }
                PrintReport(report, all);
                Console.WriteLine($"Saved to {GameUpdateScanner.CacheFile(svc.CacheDir, report.From, report.To)}. Next: game-update plan");
                return 0;
            }

            case "plan":
            {
                var report = svc.Last() ?? throw new InvalidOperationException("No scan yet: run `game-update scan` first.");
                var plans = svc.Plan(report, Mods(studio, Opt("--mod")), progress);
                Console.WriteLine(report.Summary);
                PrintPlans(plans);
                return 0;
            }

            case "apply":
            {
                var report = svc.Last() ?? throw new InvalidOperationException("No scan yet: run `game-update scan` first.");
                bool dry = Flag("--dry-run");
                var plans = svc.Plan(report, Mods(studio, Opt("--mod")), progress);
                Console.WriteLine(report.Summary + (dry ? "   (dry run: nothing is written)" : ""));
                var results = svc.Apply(report, plans, dry, progress);
                foreach (var r in results)
                {
                    Console.WriteLine($"\n{r.Mod.Name}");
                    foreach (var d in r.Done) Console.WriteLine("  " + d);
                    foreach (var c in r.Conflicts) Console.WriteLine("  conflict: " + c);
                    foreach (var w in r.Warnings) Console.WriteLine("  warning: " + w);
                    foreach (var v in r.Review) Console.WriteLine("  review: " + v);
                    if (r.Backups.Count > 0) Console.WriteLine($"  {r.Backups.Count} file(s) backed up under {Path.Combine(r.Mod.Folder, Backups.FolderName)}");
                    if (r.Recorded) Console.WriteLine($"  mod.json: fixed for {report.ToName}");
                }
                if (!dry)
                {
                    if (svc.AdoptVersion(report.To) is { } v) Console.WriteLine("\n" + v);
                    if (report.ToSource is { Kind: "nup" } src && (studio.Config.GameNup == null || !Workspace.PathsEqual.Same(src.Path, studio.Config.GameNup)))
                        Console.WriteLine($"The mods are now fixed for {src.Path}: make it the game dump (Settings, game dump) so installs merge against it.");
                    Console.WriteLine("\nNothing was installed. Run `mods deploy` to install the fixed mods (with the merged RESTBL for " + report.ToName + ").");
                }
                return 0;
            }
            default:
                Console.WriteLine(Usage);
                return 1;
        }
    }

    static IEnumerable<LibraryMod> Mods(Studio studio, string? name) => name == null ? studio.Library.Mods : [studio.Library.Get(name)];

    /// "1.2.0", "120" or "1.2" → 120.
    public static int ParseVersion(string s)
    {
        s = s.Trim().TrimStart('v', 'V');
        var parts = s.Split('.');
        if (parts.Length == 1 && int.TryParse(s, out var n)) return n;
        if (parts.Length is 2 or 3 && parts.All(p => int.TryParse(p, out _)))
            return int.Parse(parts[0]) * 100 + int.Parse(parts[1]) * 10 + (parts.Length == 3 ? int.Parse(parts[2]) : 0);
        throw new ArgumentException($"'{s}' is not a game version (like 1.2.0 or 120)");
    }

    public static void PrintReport(GameUpdateReport r, bool all)
    {
        Console.WriteLine();
        Console.WriteLine(r.Summary);
        Console.WriteLine($"  from {r.FromSource} ({r.FromFiles:N0} files) to {r.ToSource} ({r.ToFiles:N0} files)");
        foreach (var n in r.Notes) Console.WriteLine("  note: " + n);
        if (r.DataBuilt != null) Console.WriteLine("  RESTBL data: " + r.DataBuilt);
        Console.WriteLine();
        Console.WriteLine($"  {"Folder",-22} {"Changed",8} {"Added",8} {"Removed",8} {"Renamed",8}");
        foreach (var f in r.Folders()) Console.WriteLine($"  {f.Folder,-22} {f.Changed,8:N0} {f.Added,8:N0} {f.Removed,8:N0} {f.Renamed,8:N0}");
        foreach (var g in r.Changes.GroupBy(c => c.Folder).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var list = g.ToList();
            int show = all ? list.Count : Math.Min(5, list.Count);
            Console.WriteLine($"\n  {g.Key}/");
            foreach (var c in list.Take(show)) Console.WriteLine($"    {c.Kind,-8} {c.Shown}{(c.ContentChanged ? " (contents changed)" : "")}");
            if (show < list.Count) Console.WriteLine($"    … {list.Count - show:N0} more (--all lists them)");
        }
    }

    public static void PrintPlans(List<ModFixPlan> plans)
    {
        foreach (var p in plans)
        {
            Console.WriteLine($"\n{p.Mod.Name}: " + (p.Skipped ?? (p.NeedsWork ? $"{p.AutomaticCount} fix(es), {p.ReviewCount} to review" : "nothing to fix")));
            foreach (var n in p.Notes) Console.WriteLine("  note: " + n);
            foreach (var f in p.Fixes) Console.WriteLine($"  {(f.Automatic ? "[x]" : f.Kind == GameFixKind.SizeTable ? "[i]" : "[!]")} {f}");
        }
    }
}
