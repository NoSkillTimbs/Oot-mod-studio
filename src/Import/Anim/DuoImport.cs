using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Rig;
using OotModStudio.Import.Swap;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;
using OotModStudio.Schedule;

namespace OotModStudio.Import.Anim;

/// One of the two characters of a duo animation, as it is in the user's file: which file, which figure in it (a file can
/// hold both), and which of its animations.
public sealed record DuoSide(string File, int Figure = 0, string? Clip = null);

/// A moment of the game's dancing couple: the clip each of the two plays then. They start together and are equally long.
public sealed record DuoMoment(string Name, string Lead, string Partner, int Frames);

/// How the partner is put beside the lead, on top of what the animation says: metres apart and aside, degrees turned.
public sealed record DuoPlacing(float Apart = 0, float Aside = 0, float Turn = 0);

/// A duo animation: two clips made for each other, imported onto the game's dancing couple.
///
/// The couple in the Market is the one pair the game plays in step: his actor holds hers (ActorHolderParam, bound to
/// his Root), so both stand on one spot and their distance is inside the clips; both sequences start their clips
/// together (SyncPlayAnimation), and each clip has a partner of the same length. So a duo is two clips of one length,
/// placed from one origin. By day and in the evening the couple has a main dance and two that come now and then: a
/// different duo for each makes a longer sequence.
public static class DuoImport
{
    public const string Lead = "Npc_Hylia_008_Child", Partner = "Npc_Hylia_050_Child";

    /// The moments the couple dances, main dance first.
    public static IReadOnlyList<DuoMoment> Moments(Studio studio)
    {
        var (lead, partner) = (ScheduleAnimations.For(studio, Lead), ScheduleAnimations.For(studio, Partner));
        var res = new List<DuoMoment>();
        foreach (var (name, clip) in new[]
        {
            ("By day", "Act_Dance_Wait_Day"), ("By day, now and then", "Act_Dance_Wait_Day_Random"), ("By day, now and then (2)", "Act_Dance_Wait_Day_Random_02"),
            ("In the evening", "Act_Dance_Wait"), ("In the evening, now and then", "Act_Dance_Random_01"), ("In the evening, now and then (2)", "Act_Dance_Random_02"),
        })
            if (lead.Clip(clip + "_Man") is { } a && partner.Clip(clip + "_Woman") is not null) res.Add(new(name, clip + "_Man", clip + "_Woman", a.Frames));
        return res;
    }

    /// The figures in a file: a file made of two characters has two skeletons side by side. One when it can't be split.
    public static IReadOnlyList<SourceSkeleton> Figures(SourceSkeleton sk, PreviewModel like)
    {
        var children = Enumerable.Range(0, sk.Joints.Count).ToLookup(i => sk.Joints[i].Parent);
        List<int> Under(int j) { var res = new List<int>(); void Walk(int i) { res.Add(i); foreach (int c in children[i]) Walk(c); } Walk(j); return res; }
        bool Body(int j)
        {
            if (Under(j) is not { Count: >= 12 } joints) return false;
            var map = BoneMapper.Map(Part(sk, joints).AsSourceModel(), like).SourceToTarget;
            return new[] { "Skl_Root", "Spine_1", "Arm_1_L", "Arm_1_R", "Leg_1_L", "Leg_1_R", "Head" }.Count(b => like.Bone(b) is >= 0 and var i && map.Contains(i)) >= 6;
        }
        for (int at = -1; ;)
        {
            var bodies = children[at].Where(Body).ToList();
            if (bodies.Count > 1) return [.. bodies.Select(b => Part(sk, Under(b)))];
            if (bodies.Count == 0) return [sk];
            at = bodies[0];
        }
    }

    /// The joints of one figure as a skeleton of its own, where they stand in the file.
    static SourceSkeleton Part(SourceSkeleton sk, List<int> joints)
    {
        var index = joints.Select((j, i) => (j, i)).ToDictionary(x => x.j, x => x.i);
        var part = new SourceSkeleton { File = sk.File, Space = sk.Space };
        foreach (int j in joints)
        {
            var from = sk.Joints[j];
            int p = index.GetValueOrDefault(from.Parent, -1);
            part.Joints.Add(new(from.Name, p, p >= 0 ? from.RestLocal : from.RestWorld, from.RestWorld));
        }
        foreach (var clip in sk.Clips)
        {
            var local = new Matrix4x4[clip.Local.Length][];
            for (int f = 0; f < local.Length; f++)
            {
                var world = clip.World(sk, f);
                local[f] = [.. joints.Select((j, i) => part.Joints[i].Parent < 0 ? world[j] : clip.Local[f][j])];
            }
            var own = new SourceClip { Name = clip.Name, FrameCount = clip.FrameCount, Fps = clip.Fps, Local = local };
            foreach (int j in clip.Animated)
            {
                if (index.TryGetValue(j, out int i)) own.Animated.Add(i);
                else if (Above(sk, joints[0], j)) own.Animated.Add(0);
            }
            if (own.Animated.Count > 0) part.Clips.Add(own);   // a file has an animation per character: the other's isn't this one's
        }
        return part;
    }

    static bool Above(SourceSkeleton sk, int j, int ancestor) { for (int p = sk.Joints[j].Parent; p >= 0; p = sk.Joints[p].Parent) if (p == ancestor) return true; return false; }

    /// What a request's side of a duo is read as: its figure, and its clip cut to the length both get.
    internal static (SourceSkeleton, SourceClip) Side(SourceSkeleton sk, SourceClip clip, int figure, int? frames, PreviewModel like)
    {
        var figures = Figures(sk, like);
        if (figures.Count > 1 && figure < figures.Count)
        {
            sk = figures[figure];
            clip = sk.Clips.FirstOrDefault(c => c.Name == clip.Name) ?? sk.Clips.FirstOrDefault() ?? throw new InvalidDataException($"{Path.GetFileName(sk.File)}: this character has no animation.");
        }
        return (sk, frames is { } n && n < clip.FrameCount ? Cut(clip, n) : clip);
    }

    static SourceClip Cut(SourceClip clip, int frames)
    {
        var res = new SourceClip { Name = clip.Name, FrameCount = frames, Fps = clip.Fps, Local = clip.Local[..(frames + 1)] };
        res.Animated.UnionWith(clip.Animated);
        return res;
    }

    /// Both sides read, and how they are placed together.
    public sealed record Plan(DuoSide Lead, DuoSide Partner, DuoSpace LeadSpace, DuoSpace PartnerSpace, int Frames, IReadOnlyList<string> Notes)
    {
        internal AnimImportRequest Ask(bool partner, string model, string set, string replace, bool loop)
        {
            var side = partner ? Partner : Lead;
            return new() { Source = side.File, SourceClip = side.Clip, Figure = side.Figure, Frames = Frames, Duo = partner ? PartnerSpace : LeadSpace, TargetModel = model, TargetArchive = set, Replace = replace, Loop = loop };
        }
    }

    /// Whether both stand on the same spot, so nothing says where the partner belongs (two files, each made on its own).
    public static bool OnOneSpot(SourceSkeleton a, SourceClip ca, SourceSkeleton b, SourceClip cb, PreviewModel leadModel, PreviewModel partnerModel)
    {
        var (sa, sb) = (AnimRetarget.Stance(a, leadModel), AnimRetarget.Stance(b, partnerModel));
        if (sa.Pelvis < 0 || sb.Pelvis < 0) return false;
        return Gap(a, ca, sa.Pelvis, b, cb, sb.Pelvis) * sa.Ratio < .12f;
    }

    static float Gap(SourceSkeleton a, SourceClip ca, int pa, SourceSkeleton b, SourceClip cb, int pb)
    {
        int n = Math.Min(ca.FrameCount, cb.FrameCount), step = Math.Max(1, n / 24), count = 0;
        float sum = 0;
        for (int f = 0; f <= n; f += step, count++) { var d = ca.World(a, f)[pa].Translation - cb.World(b, f)[pb].Translation; sum += MathF.Sqrt(d.X * d.X + d.Z * d.Z); }
        return sum / count;
    }

    /// Places two sides in one space: the lead's facing for both, one scale, the middle between them on the couple's spot.
    public static Plan Of((SourceSkeleton Skeleton, SourceClip Clip, DuoSide Side) lead, (SourceSkeleton Skeleton, SourceClip Clip, DuoSide Side) partner, PreviewModel leadModel, PreviewModel partnerModel, DuoPlacing? placing = null)
    {
        placing ??= new();
        var (l, p) = (AnimRetarget.Stance(lead.Skeleton, leadModel), AnimRetarget.Stance(partner.Skeleton, partnerModel));
        if (l.Pelvis < 0) throw new InvalidDataException($"{Path.GetFileName(lead.Side.File)}: no hips were found in the first character’s skeleton.");
        if (p.Pelvis < 0) throw new InvalidDataException($"{Path.GetFileName(partner.Side.File)}: no hips were found in the second character’s skeleton.");
        var notes = new List<string>();
        int a = lead.Clip.FrameCount, b = partner.Clip.FrameCount, frames = Math.Min(a, b);
        if (Math.Abs(a - b) > 1) notes.Add($"The two animations aren’t equally long ({a / 30f:0.0} s and {b / 30f:0.0} s). Both end after {frames / 30f:0.0} s, so they stay in step.");
        float scale = (l.Ratio + p.Ratio) / 2;
        Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
        Vector3 Game(Vector3 v) => Flat(Vector3.Transform(v, l.Facing) * scale);
        var (la, pa) = (Game(lead.Clip.World(lead.Skeleton, 0)[l.Pelvis].Translation), Game(partner.Clip.World(partner.Skeleton, 0)[p.Pelvis].Translation));
        // the partner's own turn is about where it stands; apart is away from the lead (forwards when both are on one spot)
        // (in every frame: a couple turning round each other would otherwise be pushed into each other half a turn later)
        var moved = new Vector3[frames + 1];
        var away = Vector3.UnitZ;
        bool apart = (pa - la).LengthSquared() > .0025f;
        for (int f = 0; f <= frames && placing is not { Apart: 0, Aside: 0 }; f++)
        {
            var line = apart ? Game(partner.Clip.World(partner.Skeleton, f)[p.Pelvis].Translation) - Game(lead.Clip.World(lead.Skeleton, f)[l.Pelvis].Translation) : default;
            if (line.LengthSquared() > .0025f) away = Vector3.Normalize(line);
            moved[f] = (away * placing.Apart + new Vector3(away.Z, 0, -away.X) * placing.Aside) / 2;
        }
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, placing.Turn * MathF.PI / 180);
        var middle = (la + pa) / 2;
        return new(lead.Side, partner.Side, new(l.Facing, Vector3.Zero, scale, -middle, [.. moved.Select(v => -v)]),
            new(Quaternion.Normalize(turn * l.Facing), Vector3.Zero, scale, pa - Vector3.Transform(pa, turn) - middle, moved), frames, notes);
    }

    /// The couple's clip for a side of the plan, built for a preview or to be written.
    /// <param name="model">for a preview: the model it is shown on (a romfs path or a file); null: the couple's</param>
    public static AnimImportResult Build(Studio studio, Plan plan, DuoMoment moment, bool partner, string? modRoot, CancellationToken cancel = default, string? model = null)
    {
        string who = partner ? Partner : Lead, clip = partner ? moment.Partner : moment.Lead;
        var anims = ScheduleAnimations.For(studio, who);
        var at = anims.Clip(clip) ?? throw new InvalidOperationException($"The game has no {clip}.");
        return AnimImporter.Build(studio, plan.Ask(partner, model ?? anims.ModelPath ?? throw new InvalidOperationException($"{who} has no model."), at.Archive, clip, at.Loop), modRoot, null, cancel);
    }

    /// Writes the plan for each of the moments into a mod, one write per character.
    /// <param name="edits">joints moved or turned by hand on each of the two, and the model they were edited on; they go into the clips</param>
    public static List<string> Write(Studio studio, Plan plan, IReadOnlyList<DuoMoment> moments, ModTarget mod, IProgress<(double, string)>? progress = null, Func<bool, (JointOffsets Edits, PreviewModel On)?>? edits = null)
    {
        int done = 0;
        var made = new AnimImportResult[2, moments.Count];
        Parallel.For(0, 2 * moments.Count, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i =>
        {
            made[i % 2, i / 2] = Build(studio, plan, moments[i / 2], i % 2 == 1, mod.Root);
            progress?.Report((Interlocked.Increment(ref done) / (2.0 * moments.Count + 1), moments[i / 2].Name));
        });
        var files = new List<string>();
        foreach (int side in new[] { 0, 1 })
        {
            var clips = Enumerable.Range(0, moments.Count).Select(k => made[side, k]).ToList();
            var first = clips[0];
            if (edits?.Invoke(side == 1) is { Edits.IsEmpty: false } by)
            {
                // a swapped character's clips are kept for the couple's own skeleton: it takes the turns, its joints stay
                var kept = by.Edits.For(by.On, first.Target, moves: first.Target.Name == by.On.Name);
                kept.UseClip(EditsClip, first.Loaded.Loop ? plan.Frames : 0);
                var unbound = PlayedSets.Unbound(Fska.ReadAll(new BfresImage(first.BuiltFrom)));
                foreach (var r in clips) JointClipBake.Bake(r.Clip, r.Loaded, first.Target, kept, unbound, onlyItsTracks: false);
            }
            // all were built on the same copy of the set: put into it together
            first.ArchivePlain = AnimArchiveWriter.Patch(first.BuiltFrom, [.. clips.Select(r => new AnimArchiveWriter.Edit(r.Replaced, r.Clip))]);
            first.Archive = AnimationArchive.Load(first.ArchivePlain, Path.GetFileName(first.Set!));
            files.Add(AnimImporter.Write(studio, first, first.AskedSet ?? first.Set!, mod));
            foreach (var r in clips.Skip(1)) AnimImporter.RecordReplaced(mod.Root, first.Set!, r.Replaced, r.Plays, r.Clip.Name);
        }
        return files;
    }

    /// What a side of the plan put into the mod, for the storage of the Schedules tab.
    public static ImportedMove Move(Studio studio, Plan plan, DuoMoment moment, bool partner, ModTarget mod)
    {
        string who = partner ? Partner : Lead, clip = partner ? moment.Partner : moment.Lead;
        return new([who], clip, ScheduleAnimations.For(studio, who, mod.Root).Clip(clip)!.Value.Archive, (partner ? plan.Partner : plan.Lead).Clip ?? clip, mod);
    }

    /// What one-frame joint edits made in the duo window call their clip.
    public const string EditsClip = "duo";

    /// Puts another game character's model on the man or the woman (<see cref="ModelSwap"/>): everyone with that model of
    /// the couple's, so both ages of it change together. Throws, in the user's words, when it can't.
    public static void Dress(Studio studio, bool partner, CatalogEntry who, string model, ModTarget mod, IProgress<(double, string)>? progress = null)
    {
        string own = ScheduleAnimations.For(studio, partner ? Partner : Lead).ModelPath!;
        var q = ModelSwap.Resolve(ActorIndex.For(studio), who.Id, model, partner ? Partner : Lead, own);
        if (!q.CanSwap) throw new InvalidOperationException(q.WhyNot ?? "This model can’t be used here.");
        var before = SwapRestore.Begin(mod);   // for "Restore the game's model"
        var written = new List<ModWrite>();
        void Note(ModWrite w) { if (w.Mod.Root == mod.Root) lock (written) written.Add(w); }
        ModWrites.Changed += Note;
        List<ModelSwap.Done> done;
        try { done = ModelSwap.Run(studio, q.SourceActor!, q.Targets, mod, null, progress); }
        finally { ModWrites.Changed -= Note; }
        SwapRestore.Record(mod, before, [.. done.Select(d => d.Plan)], written, who.DisplayName, out _);
        var problems = done.SelectMany(d => d.Problems).ToList();
        if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems.Take(3)));
    }

    /// The model the man or the woman shows in a mod (a file there, or the game's own).
    public static string ShownIn(Studio studio, bool partner, string? modRoot) =>
        ShownModel.PathOf(studio, ScheduleAnimations.For(studio, partner ? Partner : Lead).ModelPath!, modRoot);

    /// The couple's model as the preview and the retarget see it.
    public static PreviewModel Model(Studio studio, bool partner) =>
        AnimImporter.LoadModel(studio, ScheduleAnimations.For(studio, partner ? Partner : Lead).ModelPath ?? throw new InvalidOperationException("The couple’s model is missing."));
}
