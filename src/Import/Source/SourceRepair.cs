using System.Numerics;
using OotModStudio.Import.Rig;

namespace OotModStudio.Import.Source;

/// Puts right what exporters get wrong about a skeleton, before anything reads it: the armature's name round every bone's,
/// bones in another frame than the skin they move, a model lying down or on its head. Each change is a line in the warnings.
public static class SourceRepair
{
    /// <param name="nodes">where each bone's node stands in the file's scene (null: unknown), in the model's space</param>
    public static void Run(SourceModel m, Matrix4x4?[]? nodes)
    {
        if (m.Bones.Count == 0) return;
        Names(m);
        if (nodes != null) Frame(m, nodes);
        Upright(m);
    }

    /// "Armature_003_Hips", "_goku_Skeleton_l_hand_geo1", "Hip_1": what (nearly) all names start or end with is dropped when
    /// that makes more of them body parts. The game's own names ("Arm_1_L") are no worse off: nothing is common to most of them.
    static void Names(SourceModel m)
    {
        var names = m.Bones.Select(b => b.Name).ToList(); int n = names.Count;
        if (n < 4) return;
        static int Known(IEnumerable<string> l) => l.Select(NameClassifier.Classify).Where(s => s != null).Select(s => s!.Value.Key).Distinct().Count();
        string? Common(Func<string, IEnumerable<string>> cuts) =>
            names.SelectMany(s => cuts(s).Distinct()).GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() >= 0.7f * n).OrderByDescending(g => g.Key.Length).Select(g => g.Key).FirstOrDefault();
        static bool Sep(char c) => c is '_' or ':' or '|' or '.' or '-' or ' ';
        string? pre = Common(s => Enumerable.Range(1, Math.Max(0, s.Length - 1)).Where(k => Sep(s[k - 1]) && s[..k].Any(char.IsLetter)).Select(k => s[..k]));
        string? post = Common(s => Enumerable.Range(1, Math.Max(0, s.Length - 1)).Where(k => Sep(s[k])).Select(k => s[k..]));
        if (pre == null && post == null) return;
        string Cut(string s)
        {
            if (pre != null && s.Length > pre.Length && s.StartsWith(pre, StringComparison.Ordinal)) s = s[pre.Length..];
            if (post != null && s.Length > post.Length && s.EndsWith(post, StringComparison.Ordinal)) s = s[..^post.Length];
            return s;
        }
        var cut = names.Select(Cut).ToList();
        if (cut.Distinct(StringComparer.Ordinal).Count() < names.Distinct(StringComparer.Ordinal).Count() || Known(cut) <= Known(names)) return;
        for (int i = 0; i < n; i++) m.Bones[i].Name = cut[i];
    }

    /// Bones whose bind is the node pose turned as a whole, while the node pose is the one that sits in the skin: take it.
    static void Frame(SourceModel m, Matrix4x4?[] nodes)
    {
        int n = m.Bones.Count; if (nodes.Length != n) return;
        const int K = MeshData.MaxInfluences;
        var sum = new Vector3[n]; var all = new float[n];
        foreach (var x in m.Meshes)
            for (int v = 0; v < x.VertexCount && x.Weights.Length > 0; v++)
                for (int k = 0; k < K; k++)
                    if (x.Weights[v * K + k] is > 0.3f and var w && x.BoneIndices[v * K + k] is >= 0 and var b && b < n) { sum[b] += x.Positions[v] * w; all[b] += w; }
        var used = Enumerable.Range(0, n).Where(i => all[i] > 0 && nodes[i] != null).ToList();
        if (used.Count < 4) return;
        // the same turn for every joint, else the scene holds some other pose
        Matrix4x4? turn = null; int same = 0;
        foreach (int i in used)
        {
            if (!Matrix4x4.Invert(m.Bones[i].BindWorld, out var inv)) continue;
            var r = inv * nodes[i]!.Value;
            if (turn is not { } t) { turn = r; same = 1; continue; }
            float size = 1 + m.Bones[i].BindWorld.Translation.Length();
            if (Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, r), Vector3.TransformNormal(Vector3.UnitX, t)) < 0.05f && Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, r), Vector3.TransformNormal(Vector3.UnitY, t)) < 0.05f
                && Vector3.Distance(r.Translation, t.Translation) < 0.05f * size) same++;
        }
        if (turn is not { } T || same < 0.9f * used.Count || Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, T), Vector3.UnitX) + Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, T), Vector3.UnitY) < 0.1f) return;
        float bind = used.Average(i => Vector3.Distance(sum[i] / all[i], m.Bones[i].BindWorld.Translation)), node = used.Average(i => Vector3.Distance(sum[i] / all[i], nodes[i]!.Value.Translation));
        if (node > 0.5f * bind) return;
        foreach (var b in m.Bones) b.BindWorld *= T;
        m.Warnings.Add("the file's bones were turned away from the body they move; they were put back into it");
    }

    /// Feet, hips and head say where up is. Only whole quarter turns: a hunched or leaning model is as its maker made it.
    static void Upright(SourceModel m)
    {
        var slot = m.Bones.Select(b => NameClassifier.Classify(b.Name)).ToList();
        Vector3? At(params Part[] parts)
        {
            foreach (var p in parts)
            {
                var l = Enumerable.Range(0, slot.Count).Where(i => slot[i] is { Twist: false } s && s.Part == p).Select(i => m.Bones[i].BindWorld.Translation).ToList();
                if (l.Count > 0) return l.Aggregate(Vector3.Add) / l.Count;
            }
            return null;
        }
        if (At(Part.Head, Part.Neck) is not { } head || At(Part.Foot, Part.Calf) is not { } foot || At(Part.Hips, Part.Thigh, Part.Spine) is not { } hips) return;
        var up = head - foot; if (up.Length() < 1e-6f) return; up = Vector3.Normalize(up);
        var axis = new[] { Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX }.OrderByDescending(a => Vector3.Dot(a, up)).First();
        // the hips between the two on the same line: a crouching beast with its head far forward isn't lying down
        if (axis == Vector3.UnitY || Vector3.Dot(axis, up) < 0.85f || Vector3.Dot(Vector3.Normalize(hips - foot), axis) < 0.7f || Vector3.Dot(Vector3.Normalize(head - hips), axis) < 0.7f) return;
        Rotate(m, Turn(axis, Vector3.UnitY));
        m.Warnings.Add(axis == -Vector3.UnitY ? "the model was upside down in its file; it was stood up" : "the model was lying down in its file; it was stood up");
    }

    /// The quarter or half turn that brings one axis onto another; a half turn is round X, so left stays left and the front comes round.
    public static Matrix4x4 Turn(Vector3 from, Vector3 to)
    {
        var c = Vector3.Cross(from, to);
        if (c.Length() < 1e-4f) return Vector3.Dot(from, to) > 0 ? Matrix4x4.Identity : Matrix4x4.CreateRotationX(MathF.PI);
        return Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(c), MathF.Acos(Math.Clamp(Vector3.Dot(from, to), -1, 1)));
    }

    public static void Rotate(SourceModel m, Matrix4x4 r)
    {
        foreach (var x in m.Meshes)
        {
            for (int i = 0; i < x.Positions.Length; i++) x.Positions[i] = Vector3.Transform(x.Positions[i], r);
            for (int i = 0; i < x.Normals.Length; i++) x.Normals[i] = Vector3.TransformNormal(x.Normals[i], r);
            if (x.Tangents is { } t) for (int i = 0; i < t.Length; i++) { var d = Vector3.TransformNormal(new(t[i].X, t[i].Y, t[i].Z), r); t[i] = new(d, t[i].W); }
        }
        foreach (var b in m.Bones) b.BindWorld *= r;
    }
}
