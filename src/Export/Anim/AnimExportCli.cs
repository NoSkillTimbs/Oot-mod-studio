using OotModStudio.Catalog;
using OotModStudio.Gui;
using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Export.Anim;

/// <c>anim export</c>: a character's or item's clips written to a folder (<see cref="AnimExport"/>), as the game draws
/// them or as a mod has them (--mod).
public static class AnimExportCli
{
    public const string Usage = """
          anim export <actor | model> [--clip name,name | --all] [--format glb|game|game-unpacked] [--out folder]
                 [--mod <mod folder>] [--with-model]
                                                           write game animations out: glb (default) opens in Blender
                                                           (skeleton and motion; --with-model adds mesh and textures),
                                                           game is the set file the clip is in, as the game stores it
                                                           (.anim.bfres.zs), game-unpacked that file decompressed;
                                                           --mod takes the mod's own clips and model where it has them;
                                                           without --clip or --all the clips are listed
        """;

    /// What <paramref name="actorOrModel"/> (an actor, a model name or a romfs model path) plays, and the model it
    /// plays on, as the mod at <paramref name="mod"/> has them (null: the game's own).
    public static (AnimExportSource Source, List<AnimExportClip> Clips) Resolve(Studio studio, string actorOrModel, string? mod)
    {
        if (!studio.EnsureExternalStrings() || studio.Vanilla is not { } game) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var actor = actorOrModel.Contains('/') ? null : ActorIndex.Read(studio, actorOrModel);
        string own = actor?.ModelPath ?? game.Resolve(actorOrModel.Contains('/') ? actorOrModel : $"Model/{actorOrModel}.{actorOrModel}.bfres.zs")
                     ?? throw new ArgumentException($"{actorOrModel} isn't an actor with a model, or a game model.");
        byte[] Read(string rel) => ModdedRomfs.Override(mod, rel) is { } f ? File.ReadAllBytes(f) : game.Read(rel) ?? throw new FileNotFoundException($"{rel} isn't in the game dump.");
        PreviewModel Load(byte[] raw, string path) => PreviewModelLoader.Load(studio.Game.Decompress(raw, path), Preview.Export.GltfExporter.ModelName(path));

        // the model drawn, and how the game plays the clips on it: a swap retargets them
        string? swapped = mod != null && actor != null ? ModModels.RedirectedModel(studio, actor.Name, mod) : null;
        var model = Load(Read(swapped ?? own), swapped ?? own);
        var playback = swapped == null ? ClipPlayback.Own
            : ClipPlayback.Swap(Load(game.Read(own)!, own), model, actor!.Name.StartsWith("Player_", StringComparison.Ordinal));

        var sets = (actor?.AnimationResources ?? []).Select(ResourcePaths.AnimArchive).Concat(AnimImporter.ArchivesFor(studio, own)).Distinct(StringComparer.Ordinal).Where(game.Exists);
        if (mod != null && actor != null)
        {
            var played = PlayedSets.For(studio, mod);
            sets = sets.Select(s => played.Where(s, [actor.Name]).Path);
        }
        var clips = new List<AnimExportClip>();
        foreach (var set in sets)
            clips.AddRange(ClipNames(studio.Game.Decompress(Read(set), set)).Select(c => new AnimExportClip(set, c, AnimExport.SetName(set).StartsWith("Dm_", StringComparison.Ordinal))));
        return (new AnimExportSource
        {
            Model = model, ReadSet = Read, Unpack = (d, p) => studio.Game.Decompress(d, p), Bind = playback.Bind,
            Textures = new TextureLibrary(rel => ModdedRomfs.Override(mod, rel) is { } f ? File.ReadAllBytes(f) : game.Read(rel), (d, p) => studio.Game.Decompress(d, p)),
        }, clips);
    }

    /// The skeletal clips of a decompressed set by name, straight from its headers: loading every clip of adult Link's
    /// sets takes 15 seconds.
    static IEnumerable<string> ClipNames(byte[] plain)
    {
        int at = (int)BitConverter.ToInt64(plain, 0x58), n = BitConverter.ToUInt16(plain, 0xE2);
        for (int i = 0; i < n; i++)
        {
            int name = (int)BitConverter.ToInt64(plain, at + i * Fska.ClipSize + 8);
            yield return System.Text.Encoding.UTF8.GetString(plain, name + 2, BitConverter.ToUInt16(plain, name));
        }
    }

    public static int Run(Studio studio, List<string> a)
    {
        string? Opt(string name)
        {
            int i = a.IndexOf(name);
            if (i < 0) return null;
            if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
            string v = a[i + 1];
            a.RemoveRange(i, 2);
            return v;
        }
        string? pick = Opt("--clip"), mod = Opt("--mod"), folder = Opt("--out");
        var format = Opt("--format") switch
        {
            null or "glb" => AnimExportFormat.Glb,
            "game" => AnimExportFormat.GameFile,
            "game-unpacked" => AnimExportFormat.GameFileUnpacked,
            var f => throw new ArgumentException($"--format {f}: use glb, game or game-unpacked."),
        };
        bool all = a.Remove("--all"), withModel = a.Remove("--with-model");
        if (a.Count != 1) throw new ArgumentException("anim export <actor | model> [--clip name,name | --all] [--format glb|game|game-unpacked] [--out folder]");
        var (source, clips) = Resolve(studio, a[0], mod);
        if (pick == null && !all)
        {
            foreach (var set in clips.GroupBy(c => c.SetPath)) Console.WriteLine($"{set.Key}: {string.Join(", ", set.Select(c => c.Clip))}");
            Console.WriteLine("Pick some with --clip name,name, or --all.");
            return 0;
        }
        if (pick != null)
        {
            var names = pick.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (names.FirstOrDefault(n => !clips.Any(c => c.Clip == n)) is { } missing) throw new ArgumentException($"{a[0]} has no animation {missing} (leave --clip out to list them).");
            clips = clips.Where(c => names.Contains(c.Clip)).ToList();
        }
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += stop;
        try
        {
            var r = AnimExport.Run(source, clips, new AnimExportOptions(Path.GetFullPath(folder ?? "."), format, withModel), null, cts.Token);
            foreach (var f in r.Files) Console.WriteLine("Wrote " + f);
            foreach (var n in r.Notes) Console.WriteLine("  " + n);
            if (r.Cancelled) Console.WriteLine("Cancelled; the files listed are complete.");
            return r.Failed > 0 || r.Cancelled ? 2 : 0;
        }
        finally { Console.CancelKeyPress -= stop; }
    }
}
