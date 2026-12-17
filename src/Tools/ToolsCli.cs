namespace OotModStudio.Tools;

/// `tools install` / `tools scan` / `tools update toolbox|restbl|restbl-data|all`: installing, GitHub checks and updates
/// of the two required tools, Switch Toolbox and the RESTBL Calculator (see RequiredTools, UpstreamTools).
public static class ToolsCli
{
    public static int Run(Studio studio, string[] args)
    {
        var a = args.Where(x => !x.StartsWith("--")).ToArray();
        var up = new UpstreamTools(studio.Config.ToolboxExe, studio.Config.DataRoot);
        var progress = new Progress<string>(Console.WriteLine);
        string verb = a.ElementAtOrDefault(0) ?? "scan";
        try
        {
            switch (verb)
            {
                case "scan":
                    foreach (var s in up.ScanAsync().GetAwaiter().GetResult())
                    {
                        Console.WriteLine(s);
                        foreach (var d in s.Details) Console.WriteLine("    " + d);
                    }
                    return 0;
                case "update":
                    string what = a.ElementAtOrDefault(1) ?? "all";
                    if (what is "toolbox" or "all") Print(up.UpdateToolbox(progress).GetAwaiter().GetResult(), false);
                    if (what is "restbl" or "all") Print(up.UpdateRestbl(progress).GetAwaiter().GetResult(), false);
                    if (what is "restbl-data" or "all") Print(up.UpdateRestblData(progress).GetAwaiter().GetResult(), false);
                    if (what is not ("toolbox" or "restbl" or "restbl-data" or "all")) { Console.Error.WriteLine("tools update toolbox|restbl|restbl-data|all"); return 2; }
                    return 0;
                case "install":
                {
                    var (tb, rc) = RequiredTools.Install(studio.Config, progress).GetAwaiter().GetResult();
                    foreach (var t in new[] { tb, rc }) Console.WriteLine(t.Ready ? $"{t.Name}: ready ({t.Path})" : $"{t.Name}: {t.Problem}");
                    return tb.Ready && rc.Ready ? 0 : 1;
                }
                case "repairs":
                {
                    var list = Repair.RepairLog.All().Where(e => e.Open || !e.NeedsYou).OrderByDescending(e => e.Utc).Take(30).ToList();
                    foreach (var e in list) Console.WriteLine($"{e.Id}  {e.Utc.ToLocalTime():yyyy-MM-dd HH:mm}  {(e.NeedsYou ? "needs you" : e.UndoneUtc != null ? "undone" : e.CanUndo ? "repaired" : "repaired (no undo)")}: {e.Text()}");
                    if (list.Count == 0) Console.WriteLine("Nothing has needed a repair.");
                    return 0;
                }
                case "undo" when a.ElementAtOrDefault(1) is { } id:
                {
                    bool done = Repair.RepairLog.Undo(id, studio.Config, out var said);
                    Console.WriteLine(said);
                    return done ? 0 : 1;
                }
                default:
                    Console.Error.WriteLine("tools repairs | tools undo <id> | tools install | tools scan | tools update toolbox|restbl|restbl-data|all");
                    return 2;
            }
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("! " + (e is HttpRequestException ? RequiredTools.DownloadProblem(e) : e.Message));
            return 1;
        }

        // the progress lines already printed the download steps; print the rest
        static void Print(List<string> lines, bool all) { if (all) foreach (var l in lines) Console.WriteLine(l); }
    }
}
