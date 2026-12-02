namespace OotModStudio.Tools;

/// `tools scan` / `tools update toolbox|restbl|restbl-data|libs|all`: GitHub checks and updates of Switch Toolbox and the
/// RESTBL Calculator (see UpstreamTools).
public static class ToolsCli
{
    public static int Run(Studio studio, string[] args)
    {
        int li = Array.IndexOf(args, "--lib");
        string? lib = li >= 0 && li + 1 < args.Length ? args[li + 1] : null;
        var a = args.Where((x, i) => !x.StartsWith("--") && !(li >= 0 && i == li + 1)).ToArray();
        var up = new UpstreamTools(studio.Config.ToolboxExe, studio.Config.DataRoot, lib);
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
                    Console.WriteLine(up.LibFolder != null ? $"studio lib folder: {up.LibFolder}" : "studio lib folder: not found (library comparisons skipped)");
                    return 0;
                case "update":
                    string what = a.ElementAtOrDefault(1) ?? "all";
                    if (what is "toolbox" or "all") Print(up.UpdateToolbox(progress).GetAwaiter().GetResult(), false);
                    if (what is "restbl" or "all") Print(up.UpdateRestbl(progress).GetAwaiter().GetResult(), false);
                    if (what is "restbl-data" or "all") Print(up.UpdateRestblData(progress).GetAwaiter().GetResult(), false);
                    if (what is "libs" or "all") Print(up.UpdateStudioLibraries(), true);
                    if (what is not ("toolbox" or "restbl" or "restbl-data" or "libs" or "all")) { Console.Error.WriteLine("tools update toolbox|restbl|restbl-data|libs|all"); return 2; }
                    return 0;
                default:
                    Console.Error.WriteLine("tools scan | tools update toolbox|restbl|restbl-data|libs|all");
                    return 2;
            }
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("! " + e.Message);
            return 1;
        }

        // the progress lines already printed the download steps; print the rest
        static void Print(List<string> lines, bool all) { if (all) foreach (var l in lines) Console.WriteLine(l); }
    }
}
