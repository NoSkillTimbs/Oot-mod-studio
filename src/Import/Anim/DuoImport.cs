using System.Numerics;
using OotModStudio.Import.Rig;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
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
        var away = pa - la;
        away = away.LengthSquared() > .0025f ? Vector3.Normalize(away) : Vector3.UnitZ;
        var aside = new Vector3(away.Z, 0, -away.X);
        var moved = away * placing.Apart + aside * placing.Aside;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, placing.Turn * MathF.PI / 180);
        var middle = (la + pa + moved) / 2;
        return new(lead.Side, partner.Side, new(l.Facing, Vector3.Zero, scale, -middle),
            new(Quaternion.Normalize(turn * l.Facing), Vector3.Zero, scale, pa - Vector3.Transform(pa, turn) + moved - middle), frames, notes);
    }

    /// The couple's clip for a side of the plan, built for a preview or to be written.
    public static AnimImportResult Build(Studio studio, Plan plan, DuoMoment moment, bool partner, string? modRoot, CancellationToken cancel = default)
    {
        string who = partner ? Partner : Lead, clip = partner ? moment.Partner : moment.Lead;
        var anims = ScheduleAnimations.For(studio, who);
        var at = anims.Clip(clip) ?? throw new InvalidOperationException($"The game has no {clip}.");
        return AnimImporter.Build(studio, plan.Ask(partner, anims.ModelPath ?? throw new InvalidOperationException($"{who} has no model."), at.Archive, clip, at.Loop), modRoot, null, cancel);
    }

    /// Writes the plan for each of the moments into a mod: both clips of a moment, one after the other.
    public static List<string> Write(Studio studio, Plan plan, IReadOnlyList<DuoMoment> moments, ModTarget mod, IProgress<(double, string)>? progress = null)
    {
        var files = new List<string>();
        int done = 0;
        foreach (var m in moments)
            foreach (bool partner in new[] { false, true })
            {
                progress?.Report((done++ / (2.0 * moments.Count), m.Name));
                var r = Build(studio, plan, m, partner, mod.Root);
                if (AnimImporter.Write(studio, r, r.AskedSet ?? r.Set!, mod) is { } file && !files.Contains(file)) files.Add(file);
            }
        return files;
    }

    /// The couple's model as the preview and the retarget see it.
    public static PreviewModel Model(Studio studio, bool partner) =>
        AnimImporter.LoadModel(studio, ScheduleAnimations.For(studio, partner ? Partner : Lead).ModelPath ?? throw new InvalidOperationException("The couple’s model is missing."));
}
