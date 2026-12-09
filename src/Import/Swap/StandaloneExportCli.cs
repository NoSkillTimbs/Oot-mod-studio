using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// export-playable &lt;mod name | mod folder | character actor&gt; &lt;out folder | .zip&gt; [--layout eden|ryujinx|zip]
///   [--name "Playable Dampe"] [--version 111] [--author A] [--mod-version 1.0] [--library folder]
///   [--child|--adult] [--no-cutscenes] [--keep-axes] [--npc-dress] [--npc-shows-link] [--all-files] [--no-npc-swaps] [--no-check] [--no-hair-over-equip | --hair-over-equip] [--arm-covers]
/// Exports a player swap as a standalone mod with its own RESTBL (<see cref="StandaloneExport"/>). Given a character
/// actor instead of a mod, the swap is built first into a temp folder (never into the library).
public static class StandaloneExportCli
{
    public const string Usage = """
          export-playable <mod name | mod folder | character actor> <out folder | file.zip> [--layout eden|ryujinx|zip]
                 [--name "Playable Dampe"] [--version 111] [--author A] [--mod-version 1.0] [--library <folder>]
                 [--child|--adult] [--no-cutscenes] [--keep-axes] [--npc-dress] [--npc-shows-link] [--all-files] [--no-npc-swaps] [--no-check] [--no-hair-over-equip | --hair-over-equip] [--arm-covers]
                                                           export one playable character as a standalone mod with its own
                                                           RESTBL (Eden/Lichii/yuzu: <out>/<Name>/romfs; Ryujinx:
                                                           mods/contents/<title>/<Name>/romfs; zip: <Name>/romfs inside)
        """;

    public static int Run(Studio studio, List<string> args)
    {
        string? Opt(string name)
        {
            int i = args.IndexOf(name);
            if (i < 0) return null;
            if (i + 1 >= args.Count) throw new ArgumentException($"{name} needs a value");
            var v = args[i + 1];
            args.RemoveRange(i, 2);
            return v;
        }
        bool Flag(string name) => args.Remove(name);

        string? layoutText = Opt("--layout"), name = Opt("--name"), versionText = Opt("--version"), author = Opt("--author"), modVersion = Opt("--mod-version"), library = Opt("--library");
        bool adult = Flag("--adult"), child = Flag("--child"), noCuts = Flag("--no-cutscenes"), keepAxes = Flag("--keep-axes"), npcDress = Flag("--npc-dress"), npcShowsLink = Flag("--npc-shows-link"),
             allFiles = Flag("--all-files"), noNpc = Flag("--no-npc-swaps"), noCheck = Flag("--no-check");
        // the fit policy of a swap built here: Settings › Mods' switch, then --no-hair-over-equip / --hair-over-equip / --arm-covers (B11)
        var policy = FitPolicy.From(studio.Config, args);
        if (args.Count < 2) { Console.Error.WriteLine(Usage); return 1; }
        string source = args[0], dest = args[1];

        var layout = layoutText?.ToLowerInvariant() switch
        {
            null => dest.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ExportLayout.Zip : ExportLayout.Eden,
            "eden" or "lichii" or "yuzu" => ExportLayout.Eden,
            "ryujinx" => ExportLayout.Ryujinx,
            "zip" => ExportLayout.Zip,
            _ => throw new ArgumentException("--layout eden|ryujinx|zip"),
        };
        int? version = versionText == null ? null : int.TryParse(versionText.Replace(".", ""), out var v) ? v : throw new ArgumentException("--version 111 (for 1.1.1)");
        if (studio.Vanilla == null) { Console.Error.WriteLine("The game dump is needed (config GameNup or GameRomfs)."); return 1; }

        // what to export: a mod folder, a library mod, or a character to build the swap for
        string? modRoot = null, temp = null;
        if (Directory.Exists(Path.Combine(source, "romfs"))) modRoot = Path.GetFullPath(source);
        else
        {
            ModLibrary? lib = null;
            if (library != null)
            {
                if (!Directory.Exists(library)) { Console.Error.WriteLine($"No library folder {library}"); return 1; }
                lib = new ModLibrary(library);
            }
            else try { lib = studio.Library; } catch { }
            var m = lib?.Mods.FirstOrDefault(x => x.Name.Equals(source, StringComparison.OrdinalIgnoreCase) || x.Info.Name.Equals(source, StringComparison.OrdinalIgnoreCase));
            if (m != null) modRoot = m.Folder;
        }
        // Ctrl+C stops the build or the export after the file being made (temp folders are removed; nothing is
        // written to the destination unless it was already being written)
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) => { e.Cancel = true; cts.Cancel(); Console.Error.WriteLine("\r\n  stopping after the file being made…"); };
        Console.CancelKeyPress += stop;
        try
        {
            if (modRoot == null)
            {
                if (!studio.Vanilla.Exists(ResourcePaths.ActorPack(source)))
                {
                    Console.Error.WriteLine($"'{source}' is not a mod folder, a mod in the library, or a game actor (Pack/Actor/{source}.pack.zs).");
                    return 1;
                }
                var kind = adult ? PlayerKind.Adult : child ? PlayerKind.Child : source.Contains("_Adult", StringComparison.Ordinal) ? PlayerKind.Adult : PlayerKind.Child;
                Console.WriteLine($"building {source} as Player_{kind} into a temp folder{(noCuts ? " (no cutscenes)" : "")}{(npcShowsLink ? ", the character showing Link" : "")}…");
                var log = new List<string>();
                modRoot = temp = StandaloneExport.BuildSwap(studio, source, kind, new SwapOptions { Cutscenes = !noCuts, FixAxes = !keepAxes, TuneDresses = !npcDress, Fit = policy }, npcShowsLink, log, Progress(), cts.Token);
                Console.Error.WriteLine();
                foreach (var l in log) Console.WriteLine("  " + l);
            }

            var o = new StandaloneExportOptions
            {
                Name = name, Author = author, ModVersion = modVersion, Layout = layout, Destination = dest, GameVersion = version,
                IncludeCharacterSwaps = !noNpc, IncludeOtherFiles = allFiles, Verify = !noCheck,
            };
            Console.WriteLine($"exporting {modRoot}…");
            var res = StandaloneExport.Export(studio, modRoot, o, new SyncProgress<(double Fraction, string Step)>(p => Console.Error.Write($"\r  {p.Fraction:P0} {p.Step}".PadRight(100)[..100])), cts.Token);
            Console.Error.WriteLine();
            Console.Write(res.Describe());
            return res.Ok ? 0 : 1;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("Cancelled: nothing was written to the destination, and the temp files were removed.");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= stop;
            if (temp != null) try { Directory.Delete(Path.GetDirectoryName(temp)!, true); } catch { }
        }
    }

    static IProgress<(double Fraction, string File)> Progress() =>
        new SyncProgress<(double Fraction, string File)>(p => Console.Error.Write($"\r  {p.Fraction:P0} {Path.GetFileName(p.File)}".PadRight(100)[..100]));
}
