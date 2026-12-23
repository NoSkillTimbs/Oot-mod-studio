using System.Numerics;
using OotModStudio.Import.Rig;
using OotModStudio.Preview;

namespace OotModStudio.Import.Check;

/// What every imported model is checked for, however it is imported (the import screen, a quick import, a rebuild, the
/// command line). Each check is a fault that once came out of a test model. What can only be a mistake is put right; the
/// rest is said, with the part or joint it is about.
public static class ImportCheck
{
    public enum State { Fine, Fixed, Look }
    /// <param name="Name">what was checked, in a few words</param> <param name="Text">what was found; null when nothing was</param>
    public sealed record Item(string Name, State State, string? Text = null);

    const int K = MeshData.MaxInfluences;
    static Item Of(string name, string? wrong, bool put = true) => new(name, wrong == null ? State.Fine : put ? State.Fixed : State.Look, wrong);
    static string Parts(IEnumerable<string> names) { var l = names.Distinct().ToList(); return string.Join(", ", l.Take(3)) + (l.Count > 3 ? $" and {l.Count - 3} more" : ""); }

    /// The file as it was read, before anything uses it. Broken data is mended in place.
    public static List<Item> Source(SourceModel m) =>
    [
        Numbers(m), Triangles(m), Weights(m), Materials(m), Layout(m), Pictures(m),
    ];

    /// The model on the character: after the fit, before materials.
    public static List<Item> Fit(SourceModel src, RigMapping map, FittedModel fit, PreviewModel target, IReadOnlyList<string> joints)
    {
        var r = new List<Item> { Shape(src, fit), Finite(fit) };
        if (fit.Whole || src.FromN64) return r;
        r.Add(EyeSkin(fit, target));
        if (joints.Count > 0) r.Add(new("elbows and knees sit where the limbs bend", State.Fixed, string.Join("; ", joints)));
        else r.Add(new("elbows and knees sit where the limbs bend", State.Fine));
        // an effect or a prop has no body to look at
        if (map.BodyCoverage >= 0.6f) r.AddRange([Sides(fit, target), Feet(fit, target), Held(fit, target)]);
        return r;
    }

    // ---- the file

    /// <param name="torn">parts whose bones are not as far apart as their own skin has them (<see cref="Source.BindAgreement"/>)</param>
    public static Item Placed(IReadOnlyList<string> torn) => Of("every part sits where its own bones are", torn.Count == 0 ? null :
        $"{Parts(torn)}: the file's parts disagree on where the bones rest, so this can look stretched; if it does, try the model's other file (.fbx or .glb)", put: false);

    static bool Ok(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    static bool Ok(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    static Item Numbers(SourceModel m)
    {
        int gone = 0, other = 0; var where = new List<string>();
        foreach (var x in m.Meshes)
        {
            int was = gone + other;
            var bad = new HashSet<uint>(Enumerable.Range(0, x.VertexCount).Where(v => !Ok(x.Positions[v])).Select(v => (uint)v));
            if (bad.Count > 0)
            {
                var keep = new List<uint>(x.Indices.Length);
                for (int t = 0; t + 2 < x.Indices.Length; t += 3)
                    if (bad.Contains(x.Indices[t]) || bad.Contains(x.Indices[t + 1]) || bad.Contains(x.Indices[t + 2])) gone++; else keep.AddRange([x.Indices[t], x.Indices[t + 1], x.Indices[t + 2]]);
                x.Indices = [.. keep]; var some = x.Positions.FirstOrDefault(Ok);
                foreach (var v in bad) x.Positions[v] = some;
            }
            for (int v = 0; v < x.Normals.Length; v++) if (!Ok(x.Normals[v])) { x.Normals[v] = Vector3.UnitY; other++; }
            for (int v = 0; v < x.Uv0.Length; v++) if (!Ok(x.Uv0[v])) { x.Uv0[v] = default; other++; }
            if (gone + other > was) where.Add(x.Name);
        }
        return Of("every number in the file is a number", gone + other == 0 ? null : $"{Parts(where)}: {(gone > 0 ? $"{gone:N0} triangles have no real place and were left out" : "")}{(gone > 0 && other > 0 ? "; " : "")}{(other > 0 ? $"{other:N0} broken normals or texture places were reset" : "")}");
    }

    static Item Triangles(SourceModel m)
    {
        int gone = 0; var where = new List<string>();
        foreach (var x in m.Meshes)
        {
            if (x.Indices.Length % 3 == 0 && !x.Indices.Any(i => i >= x.VertexCount)) continue;
            var keep = new List<uint>(x.Indices.Length);
            for (int t = 0; t + 2 < x.Indices.Length; t += 3) if (x.Indices[t] < x.VertexCount && x.Indices[t + 1] < x.VertexCount && x.Indices[t + 2] < x.VertexCount) keep.AddRange([x.Indices[t], x.Indices[t + 1], x.Indices[t + 2]]);
            gone += Math.Max(1, (x.Indices.Length - keep.Count) / 3); x.Indices = [.. keep]; where.Add(x.Name);
        }
        return Of("triangles use points that exist", gone == 0 ? null : $"{Parts(where)}: {gone:N0} triangles name points the file doesn't have and were left out");
    }

    static Item Weights(SourceModel m)
    {
        int bad = 0; var where = new List<string>();
        foreach (var x in m.Meshes)
        {
            if (x.Weights.Length < x.VertexCount * K || x.BoneIndices.Length < x.VertexCount * K) continue;
            int was = bad;
            for (int v = 0; v < x.VertexCount; v++)
            {
                float sum = 0; bool broken = false;
                for (int k = v * K; k < v * K + K; k++)
                {
                    float w = x.Weights[k]; if (w == 0) continue;
                    if (!float.IsFinite(w) || w < 0 || x.BoneIndices[k] < 0 || x.BoneIndices[k] >= m.Bones.Count) { x.Weights[k] = 0; x.BoneIndices[k] = 0; broken = true; } else sum += w;
                }
                // (a sum far from 1 is left to the reader's own rules: a point on no bone says so)
                if (broken && sum > 0) for (int k = v * K; k < v * K + K; k++) x.Weights[k] /= sum;
                if (broken) bad++;
            }
            if (bad > was) where.Add(x.Name);
        }
        return Of("skin follows bones that exist", bad == 0 ? null : $"{Parts(where)}: {bad:N0} points followed a bone the file doesn't have; they follow their other bones now");
    }

    static Item Materials(SourceModel m)
    {
        var where = new List<string>();
        foreach (var x in m.Meshes) if (m.Materials.Count > 0 && (x.Material < 0 || x.Material >= m.Materials.Count)) { x.Material = 0; where.Add(x.Name); }
        return Of("each part has its material", where.Count == 0 ? null : $"{Parts(where)}: the material isn't in the file; the first one is used");
    }

    static bool Painted(SourceMaterial x) => x.AlbedoFile != null || x.EmbeddedAlbedo != null || x.GameTexture != null;

    /// A picture on a part whose corners all use one spot of it shows as one flat colour.
    static Item Layout(SourceModel m)
    {
        var flat = m.Meshes.Where(x => x.VertexCount > 30 && x.Material >= 0 && x.Material < m.Materials.Count && Painted(m.Materials[x.Material]) && (x.Uv0.Length == 0 || x.Uv0.All(u => Vector2.DistanceSquared(u, x.Uv0[0]) < 1e-10f)) && !m.HiddenInFile.Contains(m.ObjectOf(x.Name))).ToList();
        // most of a model like that: the file lost its layout; one part: often a plain colour picked from a palette
        bool lost = flat.Sum(x => x.TriangleCount) > 0.5 * Math.Max(1, m.TriangleCount);
        return Of("textures have a layout", !lost ? null : $"{Parts(flat.Select(x => x.Name))}: every corner uses the same spot of the texture, so it shows as one colour. Export the model again with its UV map.", false);
    }

    static Item Pictures(SourceModel m)
    {
        var used = m.Meshes.GroupBy(x => x.Material).Where(g => g.Key >= 0 && g.Key < m.Materials.Count).ToDictionary(g => m.Materials[g.Key], g => g.Sum(x => x.TriangleCount));
        if (used.Count == 0 || !used.Keys.Any(Painted)) return new("every material has its texture", State.Fine);   // a model in plain colours
        // a material of its own colour needs none; one left plain white or grey beside painted ones has lost it
        static bool Plain(Vector4 c) => MathF.Max(c.X, MathF.Max(c.Y, c.Z)) - MathF.Min(c.X, MathF.Min(c.Y, c.Z)) < 0.02f && c.X > 0.45f;
        // (the game's own names, "Mt_Eye_Outer": the game's material is used, textures and all)
        var none = used.Where(x => !Painted(x.Key) && !x.Key.Name.StartsWith("Mt_", StringComparison.Ordinal) && !x.Key.NoSheet && x.Value > 0 && Plain(x.Key.BaseColor)).Select(x => x.Key.Name).ToList();
        return Of("every material has its texture", none.Count == 0 ? null : $"no texture was found for {Parts(none)}; pick one in the Materials list", false);
    }

    // ---- on the character

    static Item Shape(SourceModel src, FittedModel fit)
    {
        var w = fit.Warnings.FirstOrDefault(x => x.StartsWith("the import changed the model", StringComparison.Ordinal));
        return Of("the model kept its shape", w, false);
    }

    static Item Finite(FittedModel fit)
    {
        var bad = fit.Meshes.Where(x => x.Positions.Any(p => !Ok(p)) || x.Weights.Any(w => !float.IsFinite(w))).Select(x => x.Name).ToList();
        return Of("nothing broke in the fit", bad.Count == 0 ? null : $"{Parts(bad)} came out broken; leave it out, or import the model in another format", false);
    }

    static bool OnEye(PreviewModel t, int b) { for (; b >= 0; b = t.Bones[b].Parent) if (t.Bones[b].Name.StartsWith("Eyeball_", StringComparison.Ordinal)) return true; return false; }

    /// The eye bones turn all the time in game. An eyeball is a piece of its own that follows them whole; face skin that
    /// follows them a little is torn about with every look, so it follows the head instead.
    static Item EyeSkin(FittedModel fit, PreviewModel target)
    {
        const string name = "only eyes follow the eye bones"; int moved = 0; var where = new List<string>();
        int head = -1; var eye = new bool[target.Bones.Count];
        for (int b = 0; b < eye.Length; b++) if (OnEye(target, b)) { eye[b] = true; int p = target.Bones[b].Parent; if (head < 0 && (p < 0 || !OnEye(target, p))) head = p; }
        if (head < 0) return new(name, State.Fine);
        foreach (var x in fit.Meshes)
        {
            int n = x.VertexCount; if (x.Weights.Length < n * K) continue;
            var on = new float[n]; bool any = false;
            for (int v = 0; v < n; v++) for (int k = 0; k < K; k++) if (x.Weights[v * K + k] > 0 && x.BoneIndices[v * K + k] is var b && b < eye.Length && eye[b]) { on[v] += x.Weights[v * K + k]; any = true; }
            if (!any) continue;
            var piece = Pieces(x); var all = new Dictionary<int, (int N, int On)>();
            var used = new bool[n]; foreach (var i in x.Indices) used[i] = true;
            for (int v = 0; v < n; v++) if (used[v]) { var a = all.GetValueOrDefault(piece[v]); all[piece[v]] = (a.N + 1, a.On + (on[v] > 0.5f ? 1 : 0)); }
            int was = moved;
            for (int v = 0; v < n; v++)
            {
                if (on[v] == 0 || !used[v] || all[piece[v]] is var a && a.On >= 0.5f * a.N) continue;
                for (int k = v * K; k < v * K + K; k++) if (x.Weights[k] > 0 && eye[x.BoneIndices[k]]) x.BoneIndices[k] = head;
                Merge(x, v); moved++;
            }
            if (moved > was) where.Add(x.Name);
        }
        return Of(name, moved == 0 ? null : $"{Parts(where)}: {moved:N0} points of the face followed the eyes; they follow the head now");
    }

    /// One bone once per point.
    static void Merge(MeshData x, int v)
    {
        for (int i = v * K; i < v * K + K; i++) for (int j = i + 1; j < v * K + K; j++)
            if (x.Weights[i] > 0 && x.Weights[j] > 0 && x.BoneIndices[i] == x.BoneIndices[j]) { x.Weights[i] += x.Weights[j]; x.Weights[j] = 0; x.BoneIndices[j] = 0; }
    }

    /// The connected piece of each point (points in one place count as one: texture seams split them).
    static int[] Pieces(MeshData x)
    {
        var up = Enumerable.Range(0, x.VertexCount).ToArray(); var at = new Dictionary<Vector3, int>();
        int Top(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        void Join(int a, int b) { a = Top(a); b = Top(b); if (a != b) up[a] = b; }
        for (int v = 0; v < up.Length; v++) if (!at.TryAdd(x.Positions[v], v)) Join(v, at[x.Positions[v]]);
        for (int t = 0; t + 2 < x.Indices.Length; t += 3) { Join((int)x.Indices[t], (int)x.Indices[t + 1]); Join((int)x.Indices[t], (int)x.Indices[t + 2]); }
        for (int v = 0; v < up.Length; v++) up[v] = Top(v);
        return up;
    }

    static Vector3? Joint(FittedModel fit, PreviewModel t, string bone) => fit.Joints.TryGetValue(bone, out var p) ? p : t.Bone(bone) is >= 0 and var b ? t.Bones[b].BindWorld.Translation : null;

    /// Left on the left: a limb matched to the other side crosses over in every animation.
    static Item Sides(FittedModel fit, PreviewModel t)
    {
        var bad = new List<string>();
        foreach (var (bone, words) in new[] { ("Arm_1", "shoulders"), ("Wrist", "hands"), ("Leg_1", "hips"), ("Ankle", "feet") })
            if (Joint(fit, t, bone + "_L") is { } l && Joint(fit, t, bone + "_R") is { } r && t.Bone(bone + "_L") is >= 0 and var a && t.Bone(bone + "_R") is >= 0 and var b)
            {
                var game = t.Bones[a].BindWorld.Translation - t.Bones[b].BindWorld.Translation;
                if (game.LengthSquared() > 1e-6f && Vector3.Dot(l - r, game) < -0.1f * game.LengthSquared()) bad.Add(words);
            }
        return Of("left is left and right is right", bad.Count == 0 ? null : $"the {string.Join(" and ", bad)} are on each other's side; swap them in the Bones list", false);
    }

    static float Height(FittedModel fit) { float lo = float.MaxValue, hi = float.MinValue; foreach (var m in fit.Meshes) foreach (var p in m.Positions) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); } return MathF.Max(0.01f, hi - lo); }

    /// The lowest point of what follows the ankles and toes, against the floor.
    static Item Feet(FittedModel fit, PreviewModel t)
    {
        const string name = "the feet stand on the floor"; float low = float.MaxValue; int n = 0;
        var foot = new HashSet<int>(Enumerable.Range(0, t.Bones.Count).Where(b => t.Bones[b].Name is var s && (s.StartsWith("Ankle_", StringComparison.Ordinal) || s.StartsWith("Toe", StringComparison.Ordinal))));
        if (foot.Count == 0) return new(name, State.Fine);
        foreach (var x in fit.Meshes) for (int v = 0; v < x.VertexCount && x.Weights.Length >= x.VertexCount * K; v++)
        {
            float w = 0; for (int k = 0; k < K; k++) if (foot.Contains(x.BoneIndices[v * K + k])) w += x.Weights[v * K + k];
            if (w > 0.5f) { low = MathF.Min(low, x.Positions[v].Y); n++; }
        }
        if (n < 10) return new(name, State.Fine);
        float off = low / Height(fit);
        return Of(name, MathF.Abs(off) < 0.04f ? null : $"they stand {MathF.Abs(low) * 100:0} cm {(low > 0 ? "above" : "below")} it", false);
    }

    /// Each hand, foot and head turns about a joint inside or beside its own skin; one far away swings and stretches it.
    static Item Held(FittedModel fit, PreviewModel t)
    {
        var bad = new List<string>(); float tall = Height(fit);
        foreach (var (bone, words) in new[] { ("Wrist_L", "left hand"), ("Wrist_R", "right hand"), ("Ankle_L", "left foot"), ("Ankle_R", "right foot"), ("Head", "head") })
        {
            if (Joint(fit, t, bone) is not { } at || t.Bone(bone) is not (>= 0 and var own)) continue;
            float near = float.MaxValue; int n = 0;
            foreach (var x in fit.Meshes) for (int v = 0; v < x.VertexCount && x.Weights.Length >= x.VertexCount * K; v++)
                for (int k = 0; k < K; k++) if (x.BoneIndices[v * K + k] == own && x.Weights[v * K + k] > 0.3f) { near = MathF.Min(near, Vector3.Distance(at, x.Positions[v])); n++; break; }
            if (n >= 10 && near > 0.08f * tall) bad.Add($"{words} ({near * 100:0} cm)");
        }
        return Of("hands, feet and head turn about their own joints", bad.Count == 0 ? null : $"the joint is far from its skin: {string.Join(", ", bad)}; drag it there in the skeleton", false);
    }
}
