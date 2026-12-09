using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// swap &lt;target actor&gt; &lt;source actor&gt; &lt;mod folder&gt; [--plan] [--no-cutscenes] [--cutscene-own-size] [--no-size] [--keep-axes] [--npc-dress] [--no-dialogue] [--no-equip-fit] [--no-hair-over-equip | --hair-over-equip] [--arm-covers]   (any character onto any other, the player included)
/// player-swap &lt;character actor&gt; child|adult &lt;mod folder&gt; [...]   (the same, the target given as child or adult)
/// Tunic colours (adult player): [--tunic-off] [--tunic-materials m,...] [--tunic-accent on|off|auto] [--tunic-eyes] [--tunic-kokiri-tint] [--tunic-hue goron=&lt;deg&gt;,zora=&lt;deg&gt;,kokiri=&lt;deg&gt;] (<see cref="TunicChoice.FromArgs"/>)
public static class SwapCli
{
    public static int RunPlayer(Studio studio, List<string> args)
    {
        if (args.Count < 3) { Console.Error.WriteLine("player-swap <character actor, e.g. Npc_Hylia_Malon_Child> child|adult <mod folder> [--plan] [--no-cutscenes] [--cutscene-own-size] [--no-size] [--keep-axes] [--npc-dress] [--no-dialogue] [--no-equip-fit] [--no-hair-over-equip | --hair-over-equip] [--arm-covers] " + TunicChoice.Help); return 1; }
        var kind = args[1].ToLowerInvariant() switch { "child" => PlayerKind.Child, "adult" => PlayerKind.Adult, _ => throw new ArgumentException("child or adult") };
        var rest = new List<string>(args) { [0] = ModelSwap.PlayerActor(kind), [1] = args[0] };
        return Run(studio, rest);
    }

    public static int Run(Studio studio, List<string> args)
    {
        bool planOnly = args.Remove("--plan");
        var options = new SwapOptions { Cutscenes = !args.Remove("--no-cutscenes"), CutsceneSize = !args.Remove("--cutscene-own-size"), MatchSize = !args.Remove("--no-size"), FixAxes = !args.Remove("--keep-axes"), TuneDresses = !args.Remove("--npc-dress"), Dialogue = !args.Remove("--no-dialogue"),
                                        FitEquipment = !args.Remove("--no-equip-fit"),
                                        // the fit policy: Settings › Mods' switch, then --no-hair-over-equip / --hair-over-equip / --arm-covers (B11)
                                        Fit = FitPolicy.From(studio.Config, args),
                                        // adult player swaps: what takes the Goron/Zora tunic colour (none given: the mod's record, else the default)
                                        Tunics = TunicChoice.FromArgs(args) };
        // --leave-out <part,part>: the source's parts left out of the new model (the Mods tab's Parts list names)
        int lo = args.IndexOf("--leave-out");
        if (lo >= 0 && lo + 1 < args.Count)
        {
            options = options with { LeftOutMeshes = args[lo + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() };
            args.RemoveRange(lo, 2);
        }
        if (args.Count < 3) { Console.Error.WriteLine("swap <target actor, e.g. Npc_Hylia_Malon_Child or Player_Child> <source actor, e.g. Player_Child or Npc_Zora_Ruto_Child_001> <mod folder> [--plan] [--no-cutscenes] [--cutscene-own-size] [--no-size] [--keep-axes] [--npc-dress] [--no-dialogue] [--no-equip-fit] [--no-hair-over-equip | --hair-over-equip] [--arm-covers] " + TunicChoice.Help); return 1; }
        string mod = Path.GetFullPath(args[2]);
        var plan = ModelSwap.Plan(studio, args[0], args[1], mod, options);
        Console.Write(plan.Describe());
        if (planOnly) return 0;
        SwapResult res;
        var into = ModWrites.For(studio, mod);
        using (var writing = ModWrites.Open(studio, into, "the swap"))
        {
            var point = SwapRestore.Begin(into);   // what the mod held before, for "Restore the game's model" (as the window's swap)
            res = ModelSwap.Write(studio, plan, into, Progress());
            writing.Commit();
            if (!ModelSwap.WasCancelled(res))
            {
                SwapRestore.Record(into, point, [plan], writing.Written, args[1], out var problem);
                if (problem != null) res.Warnings.Add(problem);
            }
        }
        foreach (var w in res.Written) Console.WriteLine($"wrote {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
        if (res.Unchanged.Count > 0) Console.WriteLine($"{res.Unchanged.Count} file(s) already as they should be (left alone)");
        foreach (var n in res.Notes.Except(plan.Notes)) Console.WriteLine("note: " + n);
        foreach (var w in res.Warnings.Except(plan.Warnings)) Console.WriteLine("warning: " + w);
        var problems = ModelSwap.Verify(studio, plan, mod);
        Console.WriteLine(problems.Count == 0 ? "check: every written file reads back; the model keeps the source's skinning matrices, textures and colours" : "check FAILED:\n  " + string.Join("\n  ", problems));
        return problems.Count == 0 ? 0 : 1;
    }

    /// equip-fit &lt;mod folder&gt; child|adult [--plan]: fits the equipment of the mod's player swap again (whatever
    /// offsets it keeps, hand-set ones too), prints how deep each piece went before and after, and writes only the
    /// swap's model files (--plan: prints, writes nothing).
    public static int RunEquipFit(Studio studio, List<string> args)
    {
        bool planOnly = args.Remove("--plan");
        var policy = FitPolicy.From(studio.Config, args);
        if (args.Count < 2) { Console.Error.WriteLine("equip-fit <mod folder> child|adult [--plan] [--no-hair-over-equip | --hair-over-equip] [--arm-covers]"); return 1; }
        var kind = args[1].ToLowerInvariant() switch { "child" => PlayerKind.Child, "adult" => PlayerKind.Adult, _ => throw new ArgumentException("child or adult") };
        string player = ModelSwap.PlayerActor(kind), mod = Path.GetFullPath(args[0]);
        var target = ModWrites.For(studio, mod);
        var fit = EquipmentOffsets.AutoFit(studio, target, player);
        Console.WriteLine("before:"); foreach (var l in EquipmentFit.Describe(fit.Before)) Console.WriteLine("  " + l);
        Console.WriteLine("after:"); foreach (var l in EquipmentFit.Describe(fit.After)) Console.WriteLine("  " + l);
        foreach (var n in fit.Notes) Console.WriteLine("note: " + n);
        if (planOnly) return 0;
        SwapResult res;
        using (var writing = ModWrites.Open(studio, target, "the equipment fit"))
        {
            res = EquipmentOffsets.Apply(studio, target, player, EquipmentOffsets.FitPoints(fit), policy);   // kept as auto-fitted
            writing.Commit();
        }
        foreach (var w in res.Written) Console.WriteLine($"wrote {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
        foreach (var w in res.Warnings) Console.WriteLine("warning: " + w);
        return 0;
    }

    /// hair-fit &lt;mod folder&gt; [--plan] [--hair-over-equip] [--arm-covers]: lays the long hair of the mod's playable characters over the stowed
    /// shield, sheath and sword (<see cref="HairOverEquipment.ApplyToMod"/>: what the Mods tab's "Fit long hair over
    /// equipment" does), for a mod the app didn't make as a swap or after its equipment was moved. Writes only the
    /// player's cloth file (and the player's pack when the shapes aren't listed there yet), each with its backup;
    /// --plan fits in memory and only says what would change. It reads Settings › Mods' "Lay long hair over the
    /// equipment" as the window does (B11): off, nothing is fitted (exit 1) unless --hair-over-equip asks for it.
    public static int RunHairFit(Studio studio, List<string> args)
    {
        bool planOnly = args.Remove("--plan");
        var policy = FitPolicy.From(studio.Config, args);
        if (args.Count < 1) { Console.Error.WriteLine("hair-fit <mod folder> [--plan] [--hair-over-equip] [--arm-covers]"); return 1; }
        string mod = Path.GetFullPath(args[0]);
        if (!Directory.Exists(mod)) { Console.Error.WriteLine($"No such mod folder: {mod}"); return 1; }
        var target = ModWrites.For(studio, mod);
        SwapResult res;
        if (!policy.HairOverEquipment)
        {
            Console.Error.WriteLine(HairOverEquipment.Summary(HairOverEquipment.ApplyToMod(studio, target, policy: policy), target.Name) + " (--hair-over-equip fits it anyway)");
            return 1;
        }
        if (planOnly) res = HairOverEquipment.ApplyToMod(studio, target, planOnly: true, policy: policy);
        else
            using (var writing = ModWrites.Open(studio, target, "the hair fit"))
            {
                res = HairOverEquipment.ApplyToMod(studio, target, policy: policy);
                writing.Commit();
            }
        foreach (var n in res.Notes) Console.WriteLine("note: " + n);
        foreach (var f in HairOverEquipment.Fits(res).Where(f => f.Changed && planOnly)) Console.WriteLine($"would write {f.ClothPath} ({string.Join(", ", f.Meshes)})");
        foreach (var w in res.Written) Console.WriteLine($"wrote {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
        foreach (var w in res.Warnings) Console.WriteLine("warning: " + w);
        Console.WriteLine(planOnly ? "plan only, nothing written: " + HairOverEquipment.Summary(res, target.Name) : HairOverEquipment.Summary(res, target.Name));
        return res.Warnings.Count > 0 ? 1 : 0;
    }

    static IProgress<(double Fraction, string File)> Progress() =>
        new SyncProgress<(double Fraction, string File)>(p => Console.Error.Write($"\r  {p.Fraction:P0} {p.File}".PadRight(100)[..100]));
}
