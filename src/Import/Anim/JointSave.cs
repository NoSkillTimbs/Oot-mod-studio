using OotModStudio.Catalog;
using OotModStudio.Import.Swap;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Import.Anim;

/// Saving the skeleton editor's joint edits into a mod: into one animation, into every animation of its set, or into the
/// model itself. Everything is built and written inside one open write session (<see cref="IntoClips"/>,
/// <see cref="IntoModel"/>), from the mod's files as they are then: two saves one after the other both stay.
public static class JointSave
{
    /// What a replaced clip is said to play (the ⇄ mark, the mod's record).
    public const string Plays = "its own motion with joints edited by hand";

    public sealed record Clips(string Set, byte[] Plain, AnimationArchive Archive, IReadOnlyList<string> Names, IReadOnlyList<string> Notes);

    /// The set <paramref name="set"/> (the one the character plays in the mod) with the edits in <paramref name="clip"/>,
    /// or (null) the every-frame edits in all its clips. <paramref name="skeleton"/>: the model the set is made for, whose
    /// bones <paramref name="edits"/> names. <paramref name="key"/>: what the edits call a clip. The mod's own copy is
    /// built on when it has one. Null when no clip changes, with why in <paramref name="notes"/>.
    public static Clips? BuildClips(Studio studio, ModTarget mod, string set, string? clip, PreviewModel skeleton, JointOffsets edits, Func<string, string> key, List<string> notes, CancellationToken cancel = default)
    {
        var plain = SetChanges.Plain(studio, mod, set) ?? throw new FileNotFoundException($"{set} isn't in the game files.");
        var img = new BfresImage(plain);
        var stored = Fska.ReadAll(img);
        var seen = AnimationArchive.Load(plain, Path.GetFileName(set));
        var unbound = PlayedSets.Unbound(stored);
        var changes = new List<AnimArchiveWriter.Edit>();
        var skipped = new List<string>();
        foreach (var raw in stored)
        {
            cancel.ThrowIfCancellationRequested();
            if (clip != null && raw.Name != clip) continue;
            if (seen.FindSkeletal(raw.Name) is not { } c) continue;
            edits.UseClip(key(raw.Name), c.Loop ? c.FrameCount : 0);
            var r = JointClipBake.Bake(raw, c, skeleton, edits, unbound, onlyItsTracks: clip == null);
            skipped.AddRange(r.Skipped);
            if (r.Tracks > 0) changes.Add(new AnimArchiveWriter.Edit(raw.Name, raw));
        }
        if (clip != null && stored.All(c => c.Name != clip)) throw new ArgumentException($"{Path.GetFileName(set)} has no animation {clip}.");
        foreach (var g in skipped.GroupBy(s => s)) notes.Add(g.Key + (g.Count() > 1 ? $" ({g.Count()} animations)" : ""));
        if (changes.Count == 0) return null;
        var bytes = AnimArchiveWriter.Patch(plain, changes);
        // read back as the previews and the game's set lists do: a clip that doesn't come back is never written
        var loaded = AnimationArchive.Load(bytes, Path.GetFileName(set));
        foreach (var e in changes)
            if (loaded.FindSkeletal(e.Clip.Name)?.FrameCount != e.Clip.FrameCount) throw new InvalidDataException($"internal: {e.Clip.Name} didn't load back");
        return new Clips(set, bytes, loaded, changes.Select(e => e.Clip.Name).ToList(), notes);
    }

    /// Saves the edits into one animation of the set the character plays, or (null) into all of them, inside an open
    /// write session. Null when nothing changes, with why in <paramref name="notes"/>.
    public static (Clips Built, ModWrite Write, string? RecordProblem)? IntoClips(ModWriteSession writing, string set, string? clip, PreviewModel skeleton, JointOffsets edits, Func<string, string> key, List<string> notes)
    {
        var studio = writing.Studio!; var mod = writing.Mod!;
        return SetChanges.Alone<(Clips, ModWrite, string?)?>(mod, () =>
        {
            if (BuildClips(studio, mod, set, clip, skeleton, edits, key, notes) is not { } built) return null;
            var (w, problem) = Write(studio, mod, built);
            return (built, w, problem);
        });
    }

    /// Writes the set into the mod (the previous copy backed up) and records the replaced clips, so the lists mark them
    /// and "Restore the game's animation" puts them back.
    public static (ModWrite Write, string? RecordProblem) Write(Studio studio, ModTarget mod, Clips built)
    {
        var w = ModWrites.Write(studio, mod, built.Set, built.Plain);
        return (w, ClipSwap.Record(mod.Root, built.Set, built.Names, Plays));
    }

    /// The model <paramref name="path"/> with the every-frame edits in its shape, and the mod's copies of it that have the
    /// same meshes (its worn tunics). Empty when it can't be written, with why in <paramref name="notes"/>.
    public static List<(string Path, byte[] Plain)> BuildModel(Studio studio, ModTarget mod, string path, PreviewModel editedOn, JointOffsets edits, List<string> notes)
    {
        var res = new List<(string, byte[])>();
        var plain = SetChanges.Plain(studio, mod, path) ?? throw new FileNotFoundException($"{path} isn't in the mod or the game files.");
        if (JointModelBake.Bake(plain, editedOn, edits, notes) is not { } bytes) return res;
        res.Add((path, bytes));
        const string Ext = ".bfres.zs";
        string file = mod.FileFor(path);
        if (!path.EndsWith(Ext, StringComparison.Ordinal) || !Directory.Exists(Path.GetDirectoryName(file))) return res;
        var main = PreviewModelLoader.Load(plain, "main");
        string stem = Path.GetFileName(path)[..^Ext.Length], folder = path[..(path.LastIndexOf('/') + 1)];
        foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(file)!, stem + "_*" + Ext).Order(StringComparer.Ordinal))
        {
            string rel = folder + Path.GetFileName(f);
            if (rel.Contains(GearSize.Tag, StringComparison.Ordinal) || SetChanges.Plain(studio, mod, rel) is not { } other) continue;
            var o = PreviewModelLoader.Load(other, "other");
            if (!o.Meshes.Select(m => m.Positions.Length).SequenceEqual(main.Meshes.Select(m => m.Positions.Length))) continue;
            var said = new List<string>();
            if (JointModelBake.Bake(other, editedOn, edits, said) is { } b) res.Add((rel, b));
            else notes.Add($"{Path.GetFileName(rel)} (a worn tunic) wasn't changed{(said.Count > 0 ? $": {string.Join("; ", said)}" : "")}");
        }
        if (res.Count > 1) notes.Add($"{res.Count - 1} tunic copy(ies) of the model changed with it");
        return res;
    }

    /// Saves the every-frame edits into the model's shape inside an open write session. Empty when nothing was written,
    /// with why in <paramref name="notes"/>.
    public static List<ModWrite> IntoModel(ModWriteSession writing, string path, PreviewModel editedOn, JointOffsets edits, List<string> notes) =>
        SetChanges.Alone(writing.Mod!, () => BuildModel(writing.Studio!, writing.Mod!, path, editedOn, edits, notes).Select(f => ModWrites.Write(writing.Studio!, writing.Mod!, f.Path, f.Plain)).ToList());
}
