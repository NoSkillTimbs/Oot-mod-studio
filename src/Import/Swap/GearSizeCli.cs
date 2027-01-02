using System.Globalization;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// gear-size &lt;mod folder&gt; adult [--size &lt;actor&gt;=&lt;percent&gt; ...] [--fit] [--plan] [--gear-size-mode repoint|replace]:
/// the equipment editor's Size from the command line (<see cref="GearSize"/>). Sizes given replace the swap's kept
/// sizes (a piece left out goes back to 100 %); with none given the kept ones are written again. --fit sizes the
/// Silver and Golden Gauntlets and the Iron and Hover Boots (those the size can fit) to the smallest size with nothing
/// through, unless --size names that piece. --plan says what it would write and writes nothing. Adult only.
public static class GearSizeCli
{
    public const string Usage = "gear-size <mod folder> adult [--size <actor>=<percent> ...] [--fit] [--plan] [--gear-size-mode repoint|replace] [--pictures <folder>]";

    public sealed class Options
    {
        public string Mod = "", Player = "Player_Adult";
        public Dictionary<string, float> Sizes = new(StringComparer.Ordinal);
        public bool Fit, Plan, SizesGiven;
        public GearSize.Mode Mode = GearSize.Mode.Repoint;
        public string? Error;
        /// --pictures &lt;folder&gt;: the preview's renderer draws the swapped body wearing each pair at 100 % and at its size.
        public string? Pictures;
    }

    public static Options Parse(IReadOnlyList<string> args)
    {
        var o = new Options();
        var rest = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a == "--fit") o.Fit = true;
            else if (a == "--plan") o.Plan = true;
            else if (a == "--pictures")
            {
                if (++i >= args.Count) { o.Error = "--pictures needs a folder"; return o; }
                o.Pictures = args[i];
            }
            else if (a == "--gear-size-mode")
            {
                if (++i >= args.Count) { o.Error = "--gear-size-mode needs repoint or replace"; return o; }
                switch (args[i].ToLowerInvariant())
                {
                    case "repoint": o.Mode = GearSize.Mode.Repoint; break;
                    case "replace": o.Mode = GearSize.Mode.Replace; break;
                    default: o.Error = $"--gear-size-mode: “{args[i]}” isn't repoint or replace"; return o;
                }
            }
            else if (a == "--size")
            {
                if (++i >= args.Count) { o.Error = "--size needs <actor>=<percent>"; return o; }
                var parts = args[i].Split('=', 2);
                if (parts.Length != 2 || !float.TryParse(parts[1].TrimEnd('%', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out var pc) || !float.IsFinite(pc))
                { o.Error = $"--size {args[i]}: say it as <actor>=<percent>, e.g. Armor_Adult_Gauntlet_Gold=118"; return o; }
                if (GearSize.KindOf(parts[0]) == null) { o.Error = $"--size: {parts[0]} isn't a sword, shield, mask, gauntlets or boots"; return o; }
                float s = pc / 100f;
                if (s < GearSize.Min - 0.0001f || s > GearSize.Max + 0.0001f) { o.Error = $"--size {args[i]}: sizes go from {GearSize.Min * 100:0} to {GearSize.Max * 100:0} %"; return o; }
                o.Sizes[parts[0]] = GearSize.Clamp(s);
                o.SizesGiven = true;
            }
            else rest.Add(a);
        }
        if (rest.Count < 2) { o.Error = Usage; return o; }
        o.Mod = rest[0];
        if (!rest[1].Equals("adult", StringComparison.OrdinalIgnoreCase)) { o.Error = "the equipment size is for adult characters only (say adult)"; return o; }
        return o;
    }

    public static int Run(Studio studio, List<string> args)
    {
        var o = Parse(args);
        if (o.Error != null) { Console.Error.WriteLine(o.Error == Usage ? Usage : $"{o.Error}\n{Usage}"); return 1; }
        string mod = Path.GetFullPath(o.Mod);
        if (!Directory.Exists(mod)) { Console.Error.WriteLine($"No such mod folder: {mod}"); return 1; }
        // the models' names are in the game's string table (the clip check, the copies and the pictures read them)
        if (!studio.EnsureExternalStrings()) { Console.Error.WriteLine("The game dump is needed (its model names)."); return 1; }
        var target = ModWrites.For(studio, mod);
        var swap = EquipmentOffsets.FindPlayerSwap(studio, mod, o.Player);
        if (swap == null) { Console.Error.WriteLine($"“{target.Name}” has no swap onto {o.Player}."); return 1; }
        var kept = EquipmentOffsets.LoadSizes(mod, swap.Fmdb);
        var sizes = o.SizesGiven ? new Dictionary<string, float>(o.Sizes, StringComparer.Ordinal) : new Dictionary<string, float>(kept.Pieces, StringComparer.Ordinal);
        var mode = o.Mode;
        if (o.Fit)
        {
            var checker = MakeChecker(studio, mod, swap, o.Player);
            foreach (var n in checker.Notes) Console.WriteLine("note: " + n);
            foreach (var (actor, words) in GearSize.Worn)
            {
                if (o.Sizes.ContainsKey(actor)) continue;
                if (!checker.Pieces.ContainsKey(actor)) { Console.WriteLine($"fit: {words}: not on the clip check (not worn by {o.Player}?)"); continue; }
                var at100 = checker.Measure(actor, 1f);
                var (s, left, part) = checker.Fit(actor);
                var now = checker.Measure(actor, s);
                Console.WriteLine($"fit: {words}: {GearSize.Percent(s)} — {GearSize.ClipLine(words, at100, now, s)}{(left > 0 ? $" (no size up to {GearSize.Percent(GearSize.Max)} clears all of it: {part} {left:0} mm left)" : "")}");
                sizes[actor] = s;
            }
        }
        foreach (var (a, s) in sizes.OrderBy(kv => kv.Key, StringComparer.Ordinal)) Console.WriteLine($"size: {a} {GearSize.Percent(s)}");
        Console.WriteLine($"mode: {(mode == GearSize.Mode.Replace ? "replace (over the game's own model: pickups and the inventory show it too)" : "repoint (the piece's own pack names a copy; pickups and the inventory keep the game's model)")}");
        if (o.Plan) return 0;
        GearSize.Result res;
        using (var writing = ModWrites.Open(studio, target, "the equipment size"))
        {
            res = EquipmentOffsets.ApplySizes(studio, target, o.Player, new EquipmentOffsets.SizeSet(sizes, mode));
            writing.Commit();
        }
        foreach (var w in res.Written) Console.WriteLine($"wrote {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
        foreach (var r in res.Removed) Console.WriteLine($"took out {r}");
        foreach (var n in res.Notes) Console.WriteLine("note: " + n);
        foreach (var w in res.Warnings) Console.WriteLine("warning: " + w);
        if (o.Pictures != null) Pictures(studio, mod, swap, sizes, o.Pictures);
        return res.Failed.Count == 0 ? 0 : 2;
    }

    /// The preview's renderer (<see cref="CliHostHooks.RenderModel"/>, the Characters viewport's): the swapped body with the
    /// Silver Gauntlets and Iron Boots, then the Golden Gauntlets and Hover Boots, each at 100 % and at their sizes,
    /// drawn as the Equipment tab draws them (the game's own models, sized in memory, bound by bone name).
    static void Pictures(Studio studio, string mod, SwappedPlayer swap, IReadOnlyDictionary<string, float> sizes, string dir)
    {
        Directory.CreateDirectory(dir);
        Func<string, byte[]?> read = p => ModdedRomfs.Read(studio, p, mod)?.Plain;
        Func<string, byte[]?> game = p => ModdedRomfs.ReadGame(studio, p)?.Plain;
        var body = Preview.PreviewModelLoader.Load(read(swap.NewModel)!, swap.Fmdb);
        var tex = new Preview.Textures.TextureLibrary(rel => ModdedRomfs.Override(mod, rel) is { } f ? File.ReadAllBytes(f) : studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p));
        foreach (var (gl, bt, tag) in new[] { (Preview.GameDraw.Gauntlets.Silver, Preview.GameDraw.Boots.Iron, "silver_iron"), (Preview.GameDraw.Gauntlets.Golden, Preview.GameDraw.Boots.Hover, "golden_hover") })
        {
            var (worn, hidden) = GearSize.WornGear(read, game, gl, bt);
            try { tex.PrefetchAsync(body.Materials.Concat(worn.SelectMany(w => w.Own.Materials)).Select(m => m.Albedo).OfType<string>()).Wait(); } catch (AggregateException) { }
            foreach (var sized in new[] { false, true })
            {
                string label = string.Join(", ", worn.Select(w => $"{GearSize.WornWords(w.Actor)} {GearSize.Percent(sized ? sizes.GetValueOrDefault(w.Actor, 1f) : 1f)}"));
                foreach (var (view, turn) in new[] { ("front", 0f), ("side", MathF.PI / 2) })
                {
                    string png = Path.Combine(dir, $"{tag}_{(sized ? "sized" : "100")}_{view}.png");
                    var bound = worn.Select(w => new Preview.GameDraw.BoundModel { Model = GearSize.Scaled(w.Own, w.Kind, sized ? sizes.GetValueOrDefault(w.Actor, 1f) : 1f), HiddenMaterials = new HashSet<string>(w.Hidden, StringComparer.Ordinal) }).ToList();
                    CliHostHooks.Require(CliHostHooks.RenderModel, "gear-size --pictures")(body, png, new CliHostHooks.RenderOptions
                    {
                        Textures = tex, HiddenMaterials = hidden, BoundModels = bound, CameraYawDelta = turn,
                    });
                    Console.WriteLine($"picture: {png} ({label}, {view})");
                }
            }
        }
    }

    /// The clip check of the mod's swapped body against the gauntlets and boots at any size.
    public static GearSize.Checker MakeChecker(Studio studio, string mod, SwappedPlayer swap, string player)
    {
        Func<string, byte[]?> read = p => ModdedRomfs.Read(studio, p, mod)?.Plain;
        Func<string, byte[]?> game = p => ModdedRomfs.ReadGame(studio, p)?.Plain;
        var body = Preview.PreviewModelLoader.Load(read(swap.NewModel) ?? throw new InvalidOperationException($"{swap.NewModel} isn't in the mod."), swap.Fmdb);
        return GearSize.Checker.Make(body, player, read, game);
    }
}
