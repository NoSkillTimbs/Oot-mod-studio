using System.Numerics;
using OotModStudio.Import.Anim;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Swap;

/// A person in the place of a winged ball (Navi). Her clips turn her Head, which is her whole body, and beat her wings;
/// put on a person by bone name they twist the head off the neck and leave the arms held out. Here the person flies
/// instead: carried where she is, as big as she is, leaning as she leans, the head a little further than the body, the
/// arms and legs hanging and swaying after it. The sways come round evenly in each clip, so a looping clip has no jump.
static class Floating
{
    /// How much of her lean the body takes; the head makes up the rest.
    const float BodyLean = 0.6f;

    /// Her clips on a model with arms and legs.
    public static bool Suits(PreviewModel from, PreviewModel to) =>
        Rig.RoundBody.Suits(from) && !Rig.RoundBody.Suits(to) && to.Bone("Arm_1_L") >= 0 && to.Bone("Leg_1_L") >= 0 && to.Bone("Skl_Root") >= 0 && to.Bone("Head") >= 0;

    /// One limb bone: where it points in the model's space (its own side outward), and how it sways (degrees forward and
    /// outward, the part of a turn it runs behind the body).
    readonly record struct Limb(string Bone, string Next, Vector3 Points, float Forward, float Out, float Behind);

    static readonly Limb[] Limbs =
    [
        new("Arm_1", "Arm_2", new(0.42f, -0.90f, 0.02f), 5, 5, 0.10f),
        new("Arm_2", "Wrist", new(0.36f, -0.86f, 0.36f), 7, 4, 0.18f),
        new("Leg_1", "Leg_2", new(0.10f, -0.99f, 0.14f), 5, 1.5f, 0.15f),
        new("Leg_2", "Ankle", new(0.05f, -0.94f, -0.34f), 8, 1, 0.27f),
        new("Ankle", "Toe", new(0.06f, -0.72f, 0.69f), 5, 0, 0.35f),
    ];

    static (Vector3 Lo, Vector3 Hi) Box(PreviewModel m)
    {
        var p = m.Meshes.SelectMany(x => x.Positions).DefaultIfEmpty(Vector3.Zero).ToList();
        return (p.Aggregate(Vector3.Min), p.Aggregate(Vector3.Max));
    }

    /// The person's size against her: as long as she is with her wings, one and a half times over (a person is thin).
    static float SizeOn(PreviewModel from, PreviewModel to)
    {
        var (a, b) = Box(from); var (c, d) = Box(to); float hers = MathF.Max(b.X - a.X, MathF.Max(b.Y - a.Y, b.Z - a.Z));
        return d.Y - c.Y > 1e-4f && hers > 1e-4f ? 1.5f * hers / (d.Y - c.Y) : 1;
    }

    public static RetargetResult Make(SkeletalClip clip, PreviewModel from, PreviewModel to)
    {
        int nf = clip.FrameCount + 1, nt = to.Bones.Count; var binding = ClipBinding.Same(clip, from);
        float size = SizeOn(from, to); var (lo, hi) = Box(to);
        int root = to.Bone("Root"), skl = to.Bone("Skl_Root"), head = to.Bone("Head"), fHead = from.Bone("Head");
        var rest = to.World(Pose.Bind(to)); var restTurn = rest.Select(Turn).ToArray(); var hers = Turn(from.World(Pose.Bind(from))[fHead]);
        var middle = new Vector3(rest[skl].Translation.X, (lo.Y + hi.Y) / 2, rest[skl].Translation.Z);
        var limbs = new (Limb L, int Side, Quaternion Hang)?[nt]; var driven = new bool[nt];
        foreach (var l in Limbs)
            foreach (int side in new[] { 1, -1 })
            {
                string s = side > 0 ? "_L" : "_R"; int b = to.Bone(l.Bone + s), next = to.Bone(l.Next + s); if (b < 0 || next < 0) continue;
                var now = rest[next].Translation - rest[b].Translation; if (now.Length() < 1e-5f) continue;
                limbs[b] = (l, side, SwapAxes.Arc(Vector3.Normalize(now), Vector3.Normalize(l.Points with { X = l.Points.X * side }))); driven[b] = true;
            }
        driven[skl] = driven[head] = true; if (root >= 0) driven[root] = true;
        // about one sway in two seconds, and a whole number of them in the clip
        int sways = Math.Max(1, (int)MathF.Round(clip.FrameCount / 60f));
        float Wave(int f, float behind, int times = 1) => MathF.Sin(MathF.Tau * (times * sways * f / (float)Math.Max(1, clip.FrameCount) - behind));
        const float Deg = MathF.PI / 180;
        // flying fast the body lies into it, and the head, which keeps her own turn, looks ahead
        float dive = clip.Name.Contains("Dash", StringComparison.OrdinalIgnoreCase) ? 30 : clip.Name.Contains("Run", StringComparison.OrdinalIgnoreCase) ? 18 : 4;
        var rot = new Quaternion[nf][]; var tr = new Vector3[nf][]; var world = new Quaternion[nt];
        for (int f = 0; f < nf; f++)
        {
            var p = Pose.Bind(from); clip.Sample(f, p, binding); var w = from.World(p);
            int fr = from.Bone("Root"); var stand = fr >= 0 ? Turn(w[fr]) : Quaternion.Identity; var place = fr >= 0 ? w[fr].Translation : Vector3.Zero;
            var lean = Quaternion.Normalize(Quaternion.Inverse(stand) * Turn(w[fHead]) * Quaternion.Inverse(hers));   // within the root's own turn
            var at = Vector3.Transform(w[fHead].Translation - place, Quaternion.Inverse(stand)) / size;
            var body = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, lean, BodyLean) * Quaternion.CreateFromYawPitchRoll(0, (dive + 2 * Wave(f, 0)) * Deg, 1.5f * Wave(f, 0.25f) * Deg));
            at.Y += 0.012f * (hi.Y - lo.Y) * Wave(f, 0);
            var r = new Quaternion[nt]; var t = new Vector3[nt];
            for (int b = 0; b < nt; b++)
            {
                int par = to.Bones[b].Parent; var pw = par >= 0 ? world[par] : Quaternion.Identity;
                r[b] = to.Bones[b].Rotation; t[b] = to.Bones[b].Translation;
                if (b == root && fr >= 0) { r[b] = Quaternion.Normalize(stand * restTurn[b]); t[b] = place; world[b] = restTurn[b]; continue; }   // the rest is worked out within the root
                if (b == skl)
                {
                    r[b] = Quaternion.Normalize(Quaternion.Inverse(pw) * body * restTurn[b]);
                    var here = at + Vector3.Transform(rest[b].Translation - middle, body); var up = par >= 0 ? rest[par].Translation : Vector3.Zero;
                    t[b] = Vector3.Transform(here - up, Quaternion.Inverse(pw));
                }
                else if (b == head) r[b] = Quaternion.Normalize(Quaternion.Inverse(pw) * lean * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 2 * Wave(f, 0.5f) * Deg) * restTurn[b]);
                else if (limbs[b] is var (l, side, hang))
                {
                    // the two sides a little apart: not two halves of a puppet
                    float late = l.Behind + (side < 0 ? 0.13f : 0);
                    var sway = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -l.Forward * Wave(f, late) * Deg) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * l.Out * Wave(f, late + 0.2f) * Deg);
                    r[b] = Quaternion.Normalize(Quaternion.Inverse(pw) * body * sway * hang * restTurn[b]);
                }
                world[b] = Quaternion.Normalize(pw * r[b]);
            }
            rot[f] = r; tr[f] = t;
        }
        var scales = to.Bones.Select(b => b.Scale).ToArray(); if (root >= 0) scales[root] *= size;
        return new RetargetResult
        {
            Target = to, FrameCount = clip.FrameCount, Fps = 30, Rotation = rot, Translation = tr, Driven = driven, BaseScale = scales,
            Mapping = new RigMapping { SourceToTarget = [] }, HeightRatio = 1, Pelvis = skl, Coverage = 1, SourceClip = clip.Name,
        };
    }

    static Quaternion Turn(Matrix4x4 m) => Matrix4x4.Decompose(m, out _, out var q, out _) ? Quaternion.Normalize(q) : Quaternion.Identity;
}
