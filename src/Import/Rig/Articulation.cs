using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Where an imported model bends. The model is laid over the character it replaces (same hips, height and facing), and each
/// joint of the neck, arms and legs is read four ways, all in the file's own space:
///  - the file's bone for it;
///  - its skin: the ring where the weights pass from one part of the limb to the next, which is where it really bends;
///  - its shape alone (<see cref="ShapeReview"/>), for a file without usable bones;
///  - the character's own joint, as far along the model's limb as it is along the character's.
/// The file is believed unless its bone can't be right (<see cref="Correct"/>): an elbow on top of the shoulder, or a joint
/// far from where its own skin bends. The mesh is never changed, only the place its limbs turn about.
public sealed class Articulation
{
    public enum Basis { File, Skin, Shape, Overlay }

    /// One joint, by the game's bone name. <paramref name="At"/>: the place chosen; <paramref name="Why"/>: what was wrong
    /// with the file's, in plain words (null: nothing).
    public sealed record Joint(string Name, Vector3? File, Vector3? Skin, Vector3? Shape, Vector3? Overlay, Vector3 At, Basis From, string? Why)
    {
        /// The file has a bone for it that sits elsewhere.
        public bool Corrected => File != null && From != Basis.File;
    }

    public IReadOnlyList<Joint> Joints { get; private init; } = [];
    /// The file's space laid over the character.
    public RigAlign Over { get; private init; } = new();

    /// A limb: its joints from the body outwards, and the game bones the first one hands over from.
    sealed record Limb(string Words, string[] Chain, string[] Root);
    static readonly Limb[] Limbs = [.. new[] { "_L", "_R" }.SelectMany(s => new[]
    {
        new Limb("arm", ["Arm_1" + s, "Arm_2" + s, "Wrist" + s], ["Clavicle" + s, "Spine_2"]),
        new Limb("leg", ["Leg_1" + s, "Leg_2" + s, "Ankle" + s], ["Waist", "Spine_1"]),
    })];

    /// A half of a limb shorter than this share of it has no joint worth the name.
    const float Short = 0.15f;
    /// How far (share of the limb) the file's joint may sit from where its skin bends.
    const float Off = 0.22f;
    /// The same for a shoulder or hip: a wide belly or a loose sleeve moves the bend further from a joint that is right.
    const float OffRoot = 0.3f;
    /// How far an elbow or knee may be from the straight limb when the skin disagrees too (0.29 is the most any of 511 files has).
    const float Astray = 0.3f;

    public static Articulation Read(SourceModel src, RigMapping map, PreviewModel target, ShapeReview? shape = null)
    {
        var over = RigAlign.Compute(src, map.SourceToTarget, target); var joints = new List<Joint>();
        if (src.Bones.Count == 0 || map.SourceToTarget.Length != src.Bones.Count) return new Articulation { Over = over };
        Matrix4x4.Invert(over.Matrix, out var back);
        var part = PartOf(src, map); var mine = src.Meshes.Select(m => (m.Positions, m.Indices, m.BoneIndices, m.Weights)).ToList();
        var its = target.Meshes.Select(m => (m.Positions, m.Indices, m.Bones, m.Weights)).ToList(); var own = Enumerable.Range(0, target.Bones.Count).ToArray();
        float tall = 0; { float lo = float.MaxValue, hi = float.MinValue; foreach (var m in src.Meshes) foreach (var p in m.Positions) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); } tall = hi - lo; }
        bool turned = Turned(src, map, target, shape);
        foreach (var limb in Limbs)
        {
            var at = limb.Chain.Select(target.Bone).ToArray(); if (at.Any(b => b < 0)) continue;
            var game = at.Select(b => target.Bones[b].BindWorld.Translation).ToArray();
            var file = at.Select(b => First(src, map, b)).ToArray();
            var skin = new Vector3?[3]; var form = new Vector3?[3]; var laid = new Vector3?[3];
            for (int k = 0; k < 3; k++)
            {
                var from = (k == 0 ? limb.Root : [limb.Chain[k - 1]]).Select(target.Bone).Where(b => b >= 0).ToHashSet();
                skin[k] = Ring(mine, part, Under(target, at[k]), from, tall);
                // the character's own ring says how far beside its joint a limb bends
                if (skin[k] is { } r && Ring(its, own, Under(target, at[k]), from, over.TargetHeight) is { } g) skin[k] = r - Vector3.TransformNormal(Along(g - game[k], game, k), back);
                string name = limb.Chain[k]; if (turned) name = name[..^1] + (name[^1] == 'L' ? 'R' : 'L');
                if (shape != null && shape.Points.TryGetValue(name, out var sp)) form[k] = sp;
            }
            // the character's joint, laid on the model's own limb: between its two ends, as far along as the character's
            Vector3? a = file[0] ?? form[0] ?? skin[0], c = file[2] ?? form[2] ?? skin[2];
            float upper = Vector3.Distance(game[0], game[1]), whole = upper + Vector3.Distance(game[1], game[2]);
            if (a is { } a0 && c is { } c0 && whole > 1e-5f) { laid[0] = a0; laid[1] = Vector3.Lerp(a0, c0, upper / whole); laid[2] = c0; }
            joints.AddRange(Settle(limb, file, skin, form, laid));
        }
        return new Articulation { Joints = joints, Over = over };
    }

    static IEnumerable<Joint> Settle(Limb limb, Vector3?[] file, Vector3?[] skin, Vector3?[] form, Vector3?[] laid)
    {
        string[] words = limb.Words == "arm" ? ["shoulder", "elbow", "wrist"] : ["hip", "knee", "ankle"];
        var at = new Vector3?[3]; var from = new Basis[3]; var why = new string?[3];
        float all = file[0] is { } a && file[2] is { } c ? MathF.Max(Vector3.Distance(a, c), file[1] is { } b ? Vector3.Distance(a, b) + Vector3.Distance(b, c) : 0) : 0;
        bool Near(Vector3? x, Vector3? y, float share) => x is { } p && y is { } q && Vector3.Distance(p, q) < share * all;
        for (int k = 0; k < 3; k++)
        {
            // without a bone the skin says nothing (the part's weights sit on the bone above it): the character's own joint
            // for the middle one, the shape for the ends
            (at[k], from[k]) = file[k] is { } f ? (f, Basis.File) : k == 1 && laid[1] is { } l ? (l, Basis.Overlay) : form[k] is { } o ? (o, Basis.Shape) : (skin[k], Basis.Skin);
            if (file[k] == null || all < 1e-6f) continue;
            // the middle joint can't be on one of its neighbours
            if (k == 1 && (Near(file[1], file[0], Short) || Near(file[1], file[2], Short)))
            {
                why[1] = $"the file's {words[1]} sits on the {(Near(file[1], file[0], Short) ? words[0] : words[2])}";
                (at[1], from[1]) = Near(skin[1], laid[1], 0.3f) ? (skin[1], Basis.Skin) : (laid[1], Basis.Overlay);
                continue;
            }
            // two other readings that agree with each other, against the file's (a wide sleeve fools the skin alone)
            var other = k == 1 ? laid[1] : form[k]; float off = k == 0 ? OffRoot : Off;
            if (skin[k] is { } bend && other != null && !Near(file[k], bend, off) && !Near(file[k], other, off) && Near(bend, other, 0.6f * Off))
            {
                why[k] = $"the file's {words[k]} is {Vector3.Distance(file[k]!.Value, bend) / all:P0} of the {limb.Words} away from where its skin bends";
                (at[k], from[k]) = (bend, Basis.Skin);
            }
            // the skin is no help (a wide sleeve), but nothing speaks for the file's place either
            else if (k == 1 && skin[1] is { } far && !Near(file[1], far, Off) && !Near(file[1], laid[1], Astray))
            {
                why[1] = $"the file's {words[1]} is {Vector3.Distance(file[1]!.Value, laid[1]!.Value) / all:P0} of the {limb.Words} beside it";
                (at[1], from[1]) = (laid[1], Basis.Overlay);
            }
        }
        for (int k = 0; k < 3; k++) if (at[k] is { } p) yield return new Joint(limb.Chain[k], file[k], skin[k], form[k], laid[k], p, from[k], why[k]);
    }

    /// Moves the file's bones onto the joints that were corrected (the mesh and its weights stay as they are); one line per
    /// limb for the import's notes.
    public List<string> Correct(SourceModel src, RigMapping map, PreviewModel target)
    {
        var said = new List<string>();
        foreach (var j in Joints.Where(j => j.Corrected && !src.BoneChoice.ContainsKey(j.Name)))   // a bone the user picked stays
        {
            int b = FirstBone(src, map, target.Bone(j.Name)); if (b < 0) continue;
            var w = src.Bones[b].BindWorld; w.Translation = j.At; src.Bones[b].BindWorld = w;
            said.Add($"{Words(j.Name)}: {j.Why}; it was put {(j.From switch { Basis.Skin => "where the skin bends", Basis.Shape => "where the body's shape bends", _ => "as far along as the character's" })}");
        }
        return said;
    }

    static string Words(string bone) => (bone.EndsWith("_L", StringComparison.Ordinal) ? "left " : "right ") + bone[..^2] switch { "Arm_1" => "shoulder", "Arm_2" => "elbow", "Wrist" => "wrist", "Leg_1" => "hip", "Leg_2" => "knee", _ => "ankle" };

    static int FirstBone(SourceModel src, RigMapping map, int target) => target < 0 ? -1 : Array.IndexOf(map.SourceToTarget, target);
    static Vector3? First(SourceModel src, RigMapping map, int target) => FirstBone(src, map, target) is >= 0 and var i ? src.Bones[i].BindWorld.Translation : null;

    /// The shape was read facing the other way than the bones say.
    static bool Turned(SourceModel src, RigMapping map, PreviewModel target, ShapeReview? shape)
    {
        if (shape == null || shape.Points.Count == 0) return false;
        float s = 0;
        foreach (var g in new[] { "Arm_1", "Wrist", "Leg_1", "Ankle" })
            if (First(src, map, target.Bone(g + "_L")) is { } l && First(src, map, target.Bone(g + "_R")) is { } r && shape.Points.TryGetValue(g + "_L", out var pl) && shape.Points.TryGetValue(g + "_R", out var pr))
                s += MathF.Sign((l.X - r.X) * (pl.X - pr.X));
        return s < 0;
    }

    /// Per file bone, the game bone it (or the nearest bone above it that has one) stands for; -1: none.
    static int[] PartOf(SourceModel src, RigMapping map) =>
        [.. Enumerable.Range(0, src.Bones.Count).Select(i => map.SourceToTarget[i] >= 0 ? map.SourceToTarget[i] : BoneMapper.NearestMappedAncestor(src, map.SourceToTarget, i) is >= 0 and var a ? map.SourceToTarget[a] : -1)];

    static HashSet<int> Under(PreviewModel m, int bone)
    {
        var set = new HashSet<int> { bone };
        for (bool grew = true; grew;) { grew = false; for (int i = 0; i < m.Bones.Count; i++) if (set.Contains(m.Bones[i].Parent) && set.Add(i)) grew = true; }
        return set;
    }

    /// The part of <paramref name="d"/> along the limb at joint <paramref name="k"/>.
    static Vector3 Along(Vector3 d, Vector3[] chain, int k)
    {
        var ax = k == 0 ? chain[1] - chain[0] : chain[k] - chain[k - 1]; if (ax.LengthSquared() < 1e-10f) return Vector3.Zero;
        ax = Vector3.Normalize(ax); return ax * Vector3.Dot(d, ax);
    }

    /// The middle of the line round the limb where half the weight belongs to <paramref name="below"/> and the rest to
    /// <paramref name="from"/>; null when the skin has no such line. Dense patches count no more than coarse ones.
    static Vector3? Ring(List<(Vector3[] P, uint[] I, int[] B, float[] W)> meshes, int[] part, HashSet<int> below, HashSet<int> from, float tall)
    {
        float cell = MathF.Max(1e-6f, 0.008f * tall); var cells = new Dictionary<(int, int, int), (Vector3 Sum, int N)>();
        foreach (var (pos, idx, bones, weights) in meshes)
        {
            int k = pos.Length == 0 ? 0 : weights.Length / pos.Length; if (k == 0 || bones.Length < weights.Length) continue;
            var child = new float[pos.Length]; var up = new float[pos.Length]; bool any = false;
            for (int v = 0; v < pos.Length; v++)
                for (int i = v * k; i < v * k + k; i++)
                {
                    float w = weights[i]; int b = bones[i]; if (!(w > 0) || b < 0 || b >= part.Length) continue;
                    if (below.Contains(part[b])) { child[v] += w; any = true; } else if (from.Contains(part[b])) up[v] += w;
                }
            if (!any) continue;
            for (int t = 0; t + 2 < idx.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    uint a = idx[t + e], b = idx[t + (e + 1) % 3]; if (a >= pos.Length || b >= pos.Length) continue;
                    float ca = child[a], cb = child[b]; if (ca >= 0.5f == cb >= 0.5f || up[a] + up[b] < 0.4f) continue;
                    var p = Vector3.Lerp(pos[a], pos[b], (0.5f - ca) / (cb - ca)); var key = ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
                    var c = cells.GetValueOrDefault(key); cells[key] = (c.Sum + p, c.N + 1);
                }
        }
        if (cells.Count < 5) return null;
        var at = cells.Values.Select(c => c.Sum / c.N).ToList(); float Mid(Func<Vector3, float> f) { var s = at.Select(f).Order().ToList(); return s[s.Count / 2]; }
        // the middle of the line, without what lies far off it (a sleeve's hem, a loose strap)
        var m = new Vector3(Mid(p => p.X), Mid(p => p.Y), Mid(p => p.Z)); float reach = 2.5f * Mid(p => Vector3.Distance(p, m)); var kept = at.Where(p => Vector3.Distance(p, m) <= reach).ToList();
        return kept.Aggregate(Vector3.Zero, (s, p) => s + p) / kept.Count;
    }
}
