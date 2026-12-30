using System.Text;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// An import onto a game character other than the player (it replaces the character's own model file): the clips the
/// character plays are fitted to the new model offline, as the player's import fits Link's (in-game tests on adult Zelda and Ganondorf):
///  * the game plays animation-set clips and cutscene clips with their own bone translations, so the old character's
///    clips pull every joint to the old skeleton's lengths (one model's neck twice as long in Ganondorf's organ
///    scene). Each clip is baked onto the model (<see cref="CutsceneRetarget.Bake"/>: its bone lengths and rest);
///  * a set the game retargets ships the model itself as its skeleton file, so the game's retarget is an identity
///    (with the old skeleton the rest correction is applied twice);
///  * a set another character also plays is left as it is (baking it would fit that character's clips to this model);
///  * the cutscenes: every Model/*_&lt;name&gt;.anim archive for the model's project and for every actor that shows this
///    model (Ganondorf's organ scene is made for the actor Dm_Npc_Gerudo_Ganondorf, not his model's name).
public static class NpcAnimBake
{
    public sealed class Result
    {
        public List<(string RomfsPath, byte[] Plain)> Files { get; } = [];
        public List<string> Notes { get; } = [];
        public List<string> Warnings { get; } = [];
        /// Actor packs (romfs path -> plain) whose animation entries now name the shared sets' copies.
        public Dictionary<string, byte[]> Packs { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// The names a cutscene archive of this model can end with: the model's project and every actor showing the model
    /// (and their model projects), from the actor index.
    public static SortedSet<string> ArchiveNames(string modelRomfs, ActorIndex? index)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal) { ProjectOf(modelRomfs) };
        if (index == null) return names;
        foreach (var a in index.ActorsUsingModel(modelRomfs))
        {
            names.Add(a);
            if (index.Actor(a)?.ModelProjectName is { Length: > 0 } mp) names.Add(mp);
        }
        return names;
    }

    /// Model/Npc_X.Npc_X.bfres.zs -> Npc_X.
    public static string ProjectOf(string modelRomfs)
    {
        string f = modelRomfs.StartsWith("Model/", StringComparison.Ordinal) ? modelRomfs[6..] : modelRomfs;
        int dot = f.IndexOf('.');
        return dot > 0 ? f[..dot] : f;
    }

    /// The character's animation sets that only actors showing this model play (romfs project names, sorted), and the
    /// ones shared with other characters (left as they are).
    public static (List<string> Own, List<string> Shared) Sets(string modelRomfs, ActorIndex? index)
    {
        var own = new SortedSet<string>(StringComparer.Ordinal); var shared = new SortedSet<string>(StringComparer.Ordinal);
        if (index == null) return ([], []);
        var users = index.ActorsUsingModel(modelRomfs).ToHashSet(StringComparer.Ordinal);
        var sets = users.SelectMany(a => index.Actor(a)?.AnimationResources ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var s in sets)
        {
            bool others = index.Actors.Values.Any(a => !users.Contains(a.Name) && a.AnimationResources.Contains(s));
            (others ? shared : own).Add(s);
        }
        return ([.. own], [.. shared]);
    }

    /// The cutscene doubles (Dm_ actors) of this character shown on its other age's model (Npc_X_Adult <-> Npc_X_Child).
    public static List<string> Doubles(string modelRomfs, ActorIndex index)
    {
        string p = ProjectOf(modelRomfs);
        string? other = p.EndsWith("_Adult", StringComparison.Ordinal) ? p[..^6] + "_Child" : p.EndsWith("_Child", StringComparison.Ordinal) ? p[..^6] + "_Adult" : null;
        if (other == null) return [];
        return index.Actors.Values.Where(a => a.Name.StartsWith("Dm_", StringComparison.Ordinal) && a.ModelProjectName == other).Select(a => a.Name).Order(StringComparer.Ordinal).ToList();
    }

    /// The archive's first clip stands at <paramref name="model"/>'s pelvis height (Skl_Root above Root, within 20%).
    internal static bool StandsAt(byte[] archivePlain, PreviewModel model)
    {
        try
        {
            var arc = Preview.Animation.AnimationArchive.Load(archivePlain);
            int b = model.Bone("Skl_Root");
            if (b < 0 || arc.Skeletal.Count == 0) return false;
            var clip = arc.Skeletal[0];
            var pose = clip.SamplePose(0, Preview.Animation.ClipBinding.Same(clip, model));
            float rest = model.Bones[b].Translation.Y, now = pose.Translation[b].Y;
            return rest > 0.05f && now / rest is > 0.8f and < 1.25f;
        }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException) { return false; }
    }

    /// The cutscene archives for <paramref name="names"/> (Model/*_&lt;name&gt;.anim.bfres.zs) that aren't animation sets.
    public static List<string> Cutscenes(IEnumerable<string> gamePaths, IEnumerable<string> names, IEnumerable<string> sets)
    {
        var setPaths = sets.Select(ResourcePaths.AnimArchive).ToHashSet(StringComparer.Ordinal);
        var suffixes = names.Select(n => "_" + n + ".anim.bfres.zs").ToList();
        return gamePaths.Where(p => p.StartsWith("Model/", StringComparison.Ordinal) && p.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)
                                    && !setPaths.Contains(p) && suffixes.Any(s => p.EndsWith(s, StringComparison.Ordinal)))
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// The baked set archives, their skeleton files (the model itself) and the baked cutscene archives for the NPC's
    /// new <paramref name="model"/> (plain, as it will be written) at <paramref name="modelRomfs"/>.
    /// <param name="still">bones that carry the model's own hair: the clips leave them where the model has them</param>
    /// <param name="packOf">an actor pack as this build has it so far (null: the mod's, else the game's)</param>
    /// <param name="ownFace">the model brings a face of its own; false for a game model's own export, whose clips stay as they were</param>
    public static Result Make(Studio studio, string modelRomfs, byte[] model, bool cutscenes = true, IProgress<(double, string)>? progress = null, CancellationToken cancel = default, Func<string, byte[]?>? packOf = null,
        IReadOnlyDictionary<string, System.Numerics.Quaternion>? turns = null, IReadOnlyCollection<string>? still = null, bool ownFace = true)
    {
        var res = new Result(); var unbind = SwapTracks.Unbind(still ?? []);
        if (studio.Vanilla == null) { res.Warnings.Add("animations: no game dump, the character's clips aren't fitted to the model"); return res; }
        if (studio.Vanilla.Read(modelRomfs) is not { } gameZs) { res.Warnings.Add($"animations: {modelRomfs} isn't in the game; nothing to fit the clips from"); return res; }
        var gamePlain = studio.Game.Decompress(gameZs, modelRomfs);
        ActorIndex? index = null;
        try { index = ActorIndex.For(studio); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException) { res.Warnings.Add($"animations: the actor list couldn't be read ({e.Message}); only the model's own sets and cutscenes are fitted"); }
        var (own, shared) = Sets(modelRomfs, index);
        string project = ProjectOf(modelRomfs);
        if (index == null) own = [project];   // without the index: the set named like the model (Ganondorf's)
        var names = ArchiveNames(modelRomfs, index);
        var allSets = own.Concat(shared).Concat(index?.Actors.Values.SelectMany(a => a.AnimationResources) ?? []).ToList();
        var cuts = cutscenes ? Cutscenes(studio.Vanilla.Paths, names, allSets) : [];
        if (cutscenes && index != null)
        {
            // the character's cutscene double on its other age's model (Dm_Npc_Gerudo_Ganondorf names young Ganondorf's
            // model, yet his organ scene shows the grown-up one): its archives are this model's when their clips stand at
            // this model's pelvis height (the grown-up's 1.49 m against the young one's)
            var game = PreviewModelLoader.Load(gamePlain);
            foreach (var dbl in Doubles(modelRomfs, index))
                foreach (var arc in Cutscenes(studio.Vanilla.Paths, [dbl], allSets).Where(a => !cuts.Contains(a)))
                    if (studio.Vanilla.Read(arc) is { } z && StandsAt(studio.Game.Decompress(z, arc), game)) { cuts.Add(arc); names.Add(dbl); }
            cuts.Sort(StringComparer.Ordinal);
        }

        var jobs = new List<(string Archive, string? WriteSkeleton)>();
        foreach (var s in own)
        {
            string arc = ResourcePaths.AnimArchive(s);
            if (!studio.Vanilla.Exists(arc)) continue;
            string sk = ResourcePaths.Skeleton(s);
            jobs.Add((arc, studio.Vanilla.Exists(sk) ? sk : null));
        }
        int nSets = jobs.Count;
        jobs.AddRange(cuts.Select(c => (c, (string?)null)));

        var baked = new (string, byte[]?)[jobs.Count];
        var warn = new System.Collections.Concurrent.ConcurrentBag<string>();
        var readGate = new object();
        int done = 0;
        using var to = new ThreadLocal<PreviewModel>(() => PreviewModelLoader.Load(model));
        using var fromGame = new ThreadLocal<PreviewModel>(() => PreviewModelLoader.Load(gamePlain));
        Parallel.For(0, jobs.Count, Workspace.Throttle.CpuOptions(cancel), i =>
        {
            var (arc, _) = jobs[i];
            byte[]? src;
            lock (readGate) src = studio.Vanilla.Read(arc);   // one read at a time (the disk); unpacked beside the others
            if (src != null) src = studio.Game.Decompress(src, arc);
            if (src == null) { warn.Add($"{arc} not found: left as it is"); return; }
            try
            {
                var f = i < nSets ? MadeOn(studio, arc, src, modelRomfs, fromGame.Value!, ownFace) : fromGame.Value!;   // a scene's clips are made on the character's own model
                baked[i] = (arc, Still(CutsceneRetarget.Bake(src, f, to.Value, out _, false, importedFace: true, turns: turns, import: true), Path.GetFileName(arc).Replace(".bfres.zs", ""), unbind));
            }
            catch (Exception e) when (e is not OperationCanceledException) { warn.Add($"{arc}: couldn't be fitted to the model ({e.Message}); its clips pull the model to the old lengths"); }
            lock (readGate) progress?.Report((++done / (double)Math.Max(1, jobs.Count), arc));
        });
        foreach (var (a, b) in baked) if (b != null) res.Files.Add((a, b));
        // a set left as the game has it keeps the skeleton it was made for
        for (int i = 0; i < nSets; i++)
            if (jobs[i].WriteSkeleton is { } sk && baked[i].Item2 != null) res.Files.Add((sk, BfresNames.Rename(model, sk["Model/".Length..^".bfres.zs".Length], "Skeleton")));
        res.Warnings.AddRange(warn.Order(StringComparer.Ordinal));
        int setsDone = res.Files.Count(f => jobs.Take(nSets).Any(j => j.Archive == f.RomfsPath));
        res.Notes.Add($"animations: {setsDone} of the character's {nSets} own animation set(s) fitted to the model's bone lengths{(jobs.Take(nSets).Any(j => j.WriteSkeleton != null) ? ", with the model as their retarget skeleton" : "")}");
        if (shared.Count > 0 && index != null) SharedCopies(studio, modelRomfs, model, gamePlain, shared, index, packOf, res, cancel, turns, unbind, ownFace);
        if (cutscenes) res.Notes.Add($"cutscenes: {res.Files.Count(f => cuts.Contains(f.RomfsPath))} of {cuts.Count} cutscene clip archive(s) fitted to the model (made for {string.Join(", ", names)})");
        else res.Warnings.Add("cutscenes: left out (asked): the character's cutscene clips will pull the model to the old lengths");
        var lengths = ClipBody.Rest(model);
        res.Warnings.AddRange(res.Files.AsParallel().AsOrdered().Where(f => f.RomfsPath.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)).Select(f => ClipBody.Stretched(ProjectOf(f.RomfsPath), f.Plain, lengths)).OfType<string>());
        return res;
    }

    /// The body a set's clips were made on (<see cref="ClipBody"/>), with the face they were made on.
    static PreviewModel MadeOn(Studio studio, string archive, byte[] plain, string modelRomfs, PreviewModel game, bool ownFace)
    {
        string path = ClipBody.Of(studio, archive, modelRomfs, plain);
        if (path == modelRomfs || ClipBody.Game(studio, path) is not { } b) return game;
        return ownFace ? FaceOf(plain, PreviewModelLoader.Load(b), game) : PreviewModelLoader.Load(b);
    }

    /// The skeleton of a set with the face its face clips were made on. Several characters share one skeleton file, and its face is
    /// not theirs: read from there, the character's own lids seemed 4 cm out of place in every frame, and an import's lids
    /// were pulled down to its neck. The clips say whose face they rest on; the body stays the skeleton's.
    internal static PreviewModel FaceOf(byte[] archive, PreviewModel skeleton, PreviewModel game)
    {
        var clips = Preview.Animation.AnimationArchive.Load(archive).Skeletal.Where(c => c.Name.StartsWith("Face_", StringComparison.Ordinal)).Take(12).ToList(); if (clips.Count == 0) return skeleton;
        float Off(PreviewModel m)
        {
            var bones = new[] { "Eyelid_Up_L", "Eyelid_Up_R", "Eyelid_Down_L", "Eyelid_Down_R", "Nose" }.Select(m.Bone).Where(b => b >= 0).ToList(); if (bones.Count == 0) return float.MaxValue;
            return clips.Average(c => { var p = c.SamplePose(0, Preview.Animation.ClipBinding.Same(c, m)); return bones.Average(b => System.Numerics.Vector3.Distance(p.Translation[b], m.Bones[b].Translation)); });
        }
        float have = Off(skeleton); if (have < 0.01f || Off(game) > 0.3f * have) return skeleton;
        // the character's own bones, for the helpers the clips' lids hang under aren't in the skeleton either; the body where the skeleton has it
        var res = new PreviewModel { Name = skeleton.Name }; int root = game.Bone("Face_Root"); if (root < 0) return skeleton;
        bool InFace(int b) { for (; b >= 0; b = game.Bones[b].Parent) if (b == root) return true; return false; }
        string? Up(PreviewModel m, int b) => m.Bones[b].Parent is var p and >= 0 ? m.Bones[p].Name : null;
        for (int i = 0; i < game.Bones.Count; i++)
        {
            var b = game.Bones[i]; var o = !InFace(i) && skeleton.Bone(b.Name) is var g and >= 0 && Up(skeleton, g) == Up(game, i) ? skeleton.Bones[g] : b;
            var local = PreviewModel.Local(o.Scale, o.Rotation, o.Translation); var world = b.Parent >= 0 ? local * res.Bones[b.Parent].BindWorld : local;
            res.BoneIndex[b.Name] = res.Bones.Count;
            res.Bones.Add(new PreviewBone { Name = b.Name, Parent = b.Parent, Scale = o.Scale, Rotation = o.Rotation, Translation = o.Translation, BindWorld = world, InverseBind = System.Numerics.Matrix4x4.Invert(world, out var inv) ? inv : System.Numerics.Matrix4x4.Identity, Visible = b.Visible });
        }
        return res;
    }

    static byte[] Still(byte[] archive, string name, IReadOnlyDictionary<string, string> unbind) => unbind.Count > 0 ? SwapTracks.RenameArchive(archive, name, unbind) : archive;

    /// The copy of a shared set for the model at <paramref name="modelRomfs"/>: Npc_Hylia_MF_Animation_As_Import_Npc_Hylia_MF_004.
    public static string SharedCopyName(string set, string modelRomfs) => ModelSwap.AnimProjectFor(set, "Import_" + ProjectOf(modelRomfs));

    /// The path a pack member changed for the model at <paramref name="modelRomfs"/> goes under. The game knows a member by its path
    /// alone: of 13,683 paths that several of its packs carry, none has two contents. Changed in place, whoever's pack was loaded
    /// first counted for everybody: a market woman's import played the game's clips, since another woman there names the same list.
    internal static string OwnMember(string member, string modelRomfs)
    {
        int at = member.IndexOf('.', member.LastIndexOf('/') + 1); string tag = "_As_Import_" + ProjectOf(modelRomfs);
        return at < 0 || member[..at].EndsWith(tag, StringComparison.Ordinal) ? member : member[..at] + tag + member[at..];
    }

    /// Sets other characters also play, written as a swap writes them: a renamed copy baked onto the model, played as stored,
    /// and every actor showing the model pointed at the copy through a list of its own (the other characters keep the game's set).
    static void SharedCopies(Studio studio, string modelRomfs, byte[] model, byte[] gamePlain, List<string> shared, ActorIndex index, Func<string, byte[]?>? packOf, Result res, CancellationToken cancel, IReadOnlyDictionary<string, System.Numerics.Quaternion>? turns, IReadOnlyDictionary<string, string> unbind, bool ownFace)
    {
        byte[]? Game(string p) => studio.Vanilla!.Read(p) is { } z ? studio.Game.Decompress(z, p) : null;
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var set in shared)
        {
            cancel.ThrowIfCancellationRequested();
            if (Game(ResourcePaths.AnimArchive(set)) is not { } plain) continue;
            try { if (Preview.Animation.AnimationArchive.Load(plain).Skeletal.Count == 0) continue; } catch { continue; }
            string copy = SharedCopyName(set, modelRomfs);
            var from = MadeOn(studio, ResourcePaths.AnimArchive(set), plain, modelRomfs, PreviewModelLoader.Load(gamePlain), ownFace);
            try { res.Files.Add((ResourcePaths.AnimArchive(copy), Still(CutsceneRetarget.Bake(BfresNames.Rename(plain, copy + ".anim"), from, PreviewModelLoader.Load(model), out _, false, importedFace: true, turns: turns, import: true), copy + ".anim", unbind))); }
            catch (Exception e) when (e is not OperationCanceledException) { res.Warnings.Add($"{set}: couldn't be copied onto the model ({e.Message}); its clips pull the model to the old lengths"); continue; }
            if (Game(ResourcePaths.AnimEvents(set)) is { } ev) res.Files.Add((ResourcePaths.AnimEvents(copy), ev));
            copies[set] = copy;
        }
        if (copies.Count == 0) return;
        var packs = new List<PackEdit>(); var changedActors = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var showing = index.ActorsUsingModel(modelRomfs);
        // whoever else plays one of the sets may carry the list too, as its own or as its list's parent; one nobody else carries (an item's) is changed where it is
        var players = index.Actors.Values.Where(a => !showing.Contains(a.Name) && a.AnimationResources.Any(shared.Contains)).ToList();
        bool Others(string member) => players.Any(a => a.Components.GetValueOrDefault("AnimationRef") == member)
            || players.Any(a => Game(ResourcePaths.ActorPack(a.Name)) is { } p && Containers.GameSarc.Read(p).ContainsKey(member));
        foreach (var actor in showing)
        {
            string packPath = ResourcePaths.ActorPack(actor);
            if ((packOf?.Invoke(packPath) ?? Game(packPath)) is not { } current || Game(packPath) is not { } game) continue;
            var pack = new PackEdit(packPath, current, Containers.GameSarc.Read(current), Containers.GameSarc.Read(game));
            if (ActorPacks.Merged(pack.Files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is not Dictionary<string, object?> comps
                || comps.GetValueOrDefault("AnimationRef") is not string apRef) continue;
            string apKey = ResourcePaths.Member(apRef), mine = Others(apKey) ? OwnMember(apKey, modelRomfs) : apKey, actorKey = ResourcePaths.ActorParamMember(actor);
            if (ActorPacks.Merged(pack.Files, apKey)?.GetValueOrDefault("AnimationResources") is not List<object?> entries) continue;
            var doc = ActorPacks.Clone(ActorPacks.Doc(pack.Files, apKey) ?? new Dictionary<string, object?>(StringComparer.Ordinal));
            var list = new List<object?>(); bool changed = false;
            foreach (var e in entries)
            {
                if (e is Dictionary<string, object?> d && d.GetValueOrDefault("ModelProjectName") is string mp && copies.TryGetValue(mp, out var copy))
                {
                    var ne = ActorPacks.Clone(d); ne["ModelProjectName"] = copy; ModelSwap.AsStored(ne);
                    list.Add(ne); changed = true;
                }
                else
                {
                    var kept = e is Dictionary<string, object?> d2 ? ActorPacks.Clone(d2) : null;
                    list.Add(kept ?? e);
                    // a rebuild: the pack already names the copy, and is written again (left out, it went as a leftover)
                    if (kept?.GetValueOrDefault("ModelProjectName") is string named && copies.ContainsValue(named)) { ModelSwap.AsStored(kept); changed = true; }
                }
            }
            if (!changed) continue;
            doc["AnimationResources"] = list;
            ActorPacks.Put(pack.Files, mine, doc, pack.Before.ContainsKey(mine) ? pack.Before : new Dictionary<string, byte[]>(StringComparer.Ordinal) { [mine] = pack.Before[apKey] });
            // the game's own list goes back as it was: an earlier build changed it in place
            if (apKey != mine && pack.Game.TryGetValue(apKey, out var stock)) pack.Files[apKey] = stock;
            packs.Add(pack);
            if (mine == apKey) continue;
            var param = ActorPacks.Clone(ActorPacks.Doc(pack.Files, actorKey)!);
            if (param.GetValueOrDefault("Components") is not Dictionary<string, object?> parts) param["Components"] = parts = new Dictionary<string, object?>(StringComparer.Ordinal);
            parts["AnimationRef"] = ResourcePaths.PackRef(mine);
            ActorPacks.Put(pack.Files, actorKey, param, pack.Before);
            changedActors[actorKey] = pack.Files[actorKey];
        }
        // one of them can be another's parent (Npc_Goron_001_Child of _Adult), whose pack then carries its settings too
        foreach (var pack in packs)
        {
            foreach (var (key, bytes) in changedActors) if (pack.Files.ContainsKey(key)) pack.Files[key] = bytes;
            res.Packs[pack.RomfsPath] = pack.Write();
        }
        res.Notes.Add($"animations: {copies.Count} set(s) other characters also play copied onto the model ({string.Join(", ", copies.Values)}), played as stored; {packs.Count} actor(s) showing the model play the copies, the other characters keep the game's");
    }

    /// The model with its eyeball bones renamed (Eyeball_L/R -> Eyeball_Q/W) when its own eye meshes hang on them: the
    /// game's eye-look controllers (Player: EyeBoneKinematicsController, LookIK_Eyelid) drive bones by those names and
    /// turned an import's eyeballs out of sight (one import's eyes showed in game only once renamed). The names
    /// keep their length, so the file is changed in place. Null when nothing is renamed.
    public static byte[]? EyesOffLookControl(byte[] model)
    {
        PreviewModel m;
        try { m = PreviewModelLoader.Load(model); } catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException) { return null; }
        var pairs = new[] { ("Eyeball_L", "Eyeball_Q"), ("Eyeball_R", "Eyeball_W") }.Where(p => EquipmentFit.Skinned(m, p.Item1)).ToList();
        // the eyelid helpers the game turns with the eye look (the LookIK_Eyelid bone group and the helper-bone rules,
        // gameplay only): an import's own lids hung under them (FaceBoneMap's Eyelid_Up_Mid_L ...) swung about Link's
        // pivot, so in game her face sat offset and stretched on blinks while the pause menu was right.
        // Renamed, they stay where the lid bones above them put them (the blinks turn Eyelid_Up/Down_L/R)
        foreach (var (from, to) in new[] { ("Ph_Eyelid_Up_L", "Ph_Eyelid_Up_Q"), ("Ph_Eyelid_Up_R", "Ph_Eyelid_Up_W"), ("Ph_Eyelid_Down_L", "Ph_Eyelid_Down_Q"), ("Ph_Eyelid_Down_R", "Ph_Eyelid_Down_W") })
            if (m.Bone(from) is var h and >= 0 && SkinnedUnder(m, h)) pairs.Add((from, to));
        if (pairs.Count == 0) return null;
        var b = (byte[])model.Clone();
        foreach (var (from, to) in pairs) ReplaceName(b, from, to);
        return b;
    }

    /// Whether any bone below <paramref name="bone"/> carries skin.
    internal static bool SkinnedUnder(PreviewModel m, int bone)
    {
        for (int i = 0; i < m.Bones.Count; i++)
        {
            if (i == bone || !EquipmentFit.Skinned(m, m.Bones[i].Name)) continue;
            for (int p = m.Bones[i].Parent; p >= 0; p = m.Bones[p].Parent) if (p == bone) return true;
        }
        return false;
    }

    /// Replaces a whole string in the bfres string pool (u16 length, the bytes, a zero) by one of the same length.
    internal static int ReplaceName(byte[] b, string from, string to)
    {
        if (from.Length != to.Length) throw new ArgumentException("the names must have the same length");
        var x = Encoding.ASCII.GetBytes(from + "\0"); var y = Encoding.ASCII.GetBytes(to + "\0");
        int n = 0;
        for (int i = 2; i + x.Length <= b.Length; i++)
            if (b[i - 2] == from.Length && b[i - 1] == 0 && b.AsSpan(i, x.Length).SequenceEqual(x)) { y.CopyTo(b, i); n++; }
        return n;
    }
}
