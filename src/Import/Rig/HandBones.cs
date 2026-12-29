using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Hand bones that lie in their hand back to front, the thumb's at the little finger: a tool that makes skeletons by
/// itself does that to a fist. Turned by them, the hand came out palm outwards with its sleeve wrung. The other hand
/// tells: its bones ask for no such turn, and the two hands have the same shape.
static class HandBones
{
    /// A hand is wrong from this turn on, when the other needs less than half of it.
    public const float Wrong = 120;

    /// The way from the wrist to the middle finger, and from the little finger to the index, mirrored from the other hand;
    /// null when this hand's own bones are to be believed. 
    /// All in the file's rest pose, set up like the game's by <paramref name="place"/>.
    public static (Vector3 Along, Vector3 Across)? Mirrored(SourceModel src, int[] map, PreviewModel target, Vector3[] tpos, Matrix4x4 place, Vector3[] at, string side)
    {
        string other = side == "L" ? "R" : "L";
        if (Row(map, target, at, side) is not { } own || Row(map, target, at, other) is not { } o || Row(null, target, tpos, side) is not { } want || Row(null, target, tpos, other) is not { } wantOther) return null;
        if (Degrees(Turn(own.Along, own.Across, want.Along, want.Across)) <= Wrong || Degrees(Turn(o.Along, o.Across, wantOther.Along, wantOther.Across)) >= Wrong / 2) return null;
        return SameShape(src, map, target, place, at[own.Wrist] - at[own.Elbow]) ? (Flip(o.Along), Flip(o.Across)) : null;
    }

    /// A finger's bones point this far from the finger itself before they are turned into it (degrees).
    public const float Beside = 15;

    /// Finger bones that leave their finger sideways: a file can hold its skeleton with the fingers spread and the skin with
    /// them side by side. Bent about joints out in the air the fingers crossed and the glove crumpled. Each such
    /// row of bones is turned about its knuckle until it runs along its finger's skin. Returns how many were.
    public static int IntoFingers(SourceModel src, int[] map, PreviewModel target, List<int>[] children, Matrix4x4[] bind, Matrix4x4 place)
    {
        const int K = MeshData.MaxInfluences; int n = src.Bones.Count, turned = 0;
        string? On(int b) => map[b] >= 0 && target.Bones[map[b]].Name is var t && t.StartsWith("Finger_", StringComparison.Ordinal) ? t : null;
        if (!Enumerable.Range(0, n).Any(b => On(b) != null)) return 0;
        var skin = new Vector3[n]; var weight = new float[n];
        foreach (var m in src.Meshes) for (int i = 0; i < m.Weights.Length; i++) if (m.Weights[i] > 0 && m.BoneIndices[i] is >= 0 and var b && b < n && On(b) != null) { skin[b] += m.Weights[i] * Vector3.Transform(m.Positions[i / K], place); weight[b] += m.Weights[i]; }
        for (int root = 0; root < n; root++)
        {
            // from the knuckle: the palm's own bone, if the file has one, lies where it lies
            if (On(root) is not { } name || name[7] == 'A' || name[9] != '1' || src.Bones[root].Parent is >= 0 and var up && On(up) is { } above && above[7] == name[7]) continue;
            var row = new List<int> { root };
            while (children[row[^1]].Where(c => On(c) is { } o && o[7] == name[7]).DefaultIfEmpty(-1).First() is >= 0 and var next) row.Add(next);
            var at = bind[root].Translation; Vector3 bones = default, flesh = default; int seen = 0;
            for (int k = 0; k + 1 < row.Count; k++)
                if (weight[row[k]] > 0) { bones += (bind[row[k]].Translation + bind[row[k + 1]].Translation) / 2 - at; flesh += skin[row[k]] / weight[row[k]] - at; seen++; }
            // the last bone with skin has no joint after it: half of the bone before says where its middle is
            if (row.Count > 1 && weight[row[^1]] > 0) { bones += bind[row[^1]].Translation + (bind[row[^1]].Translation - bind[row[^2]].Translation) / 2 - at; flesh += skin[row[^1]] / weight[row[^1]] - at; seen++; }
            if (seen < 2 || bones.LengthSquared() < 1e-10f || flesh.LengthSquared() < 1e-10f) continue;
            var turn = Swap.SwapAxes.Arc(Vector3.Normalize(bones), Vector3.Normalize(flesh)); if (Degrees(turn) <= Beside) continue;
            var about = Matrix4x4.CreateTranslation(-at) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(at); var under = new Stack<int>([root]);
            while (under.Count > 0) { int b = under.Pop(); bind[b] *= about; foreach (int c in children[b]) under.Push(c); }
            turned++;
        }
        return turned;
    }

    static Vector3 Flip(Vector3 v) => v with { X = -v.X };

    public static float Degrees(Quaternion q) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(q.W), 0, 1)) * 180 / MathF.PI;

    static Quaternion Turn(Vector3 along, Vector3 across, Vector3 toAlong, Vector3 toAcross) => Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(Frame(along, across)), Frame(toAlong, toAcross)));

    static Quaternion Frame(Vector3 along, Vector3 across)
    {
        var x = Vector3.Normalize(along); var y = Vector3.Normalize(across - x * Vector3.Dot(across, x)); var z = Vector3.Cross(x, y);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    }

    static (int Elbow, int Wrist, Vector3 Along, Vector3 Across)? Row(int[]? map, PreviewModel target, Vector3[] at, string side)
    {
        int Bone(string name) { int t = target.Bone(name); return map == null || t < 0 ? t : Array.IndexOf(map, t); }
        int elbow = Bone("Arm_2_" + side), wrist = Bone("Wrist_" + side), index = Bone("Finger_B_1_" + side), middle = Bone("Finger_C_1_" + side), little = Bone("Finger_E_1_" + side); if (little < 0) little = Bone("Finger_D_1_" + side);
        if (elbow < 0 || wrist < 0 || index < 0 || middle < 0 || little < 0) return null;
        Vector3 along = at[middle] - at[wrist], across = at[index] - at[little];
        return Vector3.Cross(along, across).LengthSquared() < 1e-14f ? null : (elbow, wrist, along, across);
    }

    /// Whether one hand's skin is the other's mirror image as it stands, rather than half a turn about the arm away.
    static bool SameShape(SourceModel src, int[] map, PreviewModel target, Matrix4x4 place, Vector3 arm)
    {
        var left = Skin(src, map, target, place, "L"); var right = Skin(src, map, target, place, "R"); if (left.Count < 20 || right.Count < 20 || arm.LengthSquared() < 1e-12f) return false;
        // the arm's direction is this hand's; a mirrored one does as well for half a turn, seen from the mirrored side
        var half = Quaternion.CreateFromAxisAngle(Vector3.Normalize(arm), MathF.PI);
        var some = right.Where((_, i) => i % (right.Count / 300 + 1) == 0).ToList();
        float Off(bool turned) => some.Average(p => { var q = Flip(p); if (turned) q = Vector3.Transform(q, half); return left.Min(l => Vector3.Distance(l, q)); });
        return Off(false) < 0.9f * Off(true);
    }

    /// The skin that mostly follows the hand or its fingers, about its middle; some thousands of points of it.
    static List<Vector3> Skin(SourceModel src, int[] map, PreviewModel target, Matrix4x4 place, string side)
    {
        const int K = MeshData.MaxInfluences; var r = new List<Vector3>();
        bool Hand(int b) => map[b] >= 0 && target.Bones[map[b]].Name is var n && n.EndsWith("_" + side, StringComparison.Ordinal) && (n.StartsWith("Wrist", StringComparison.Ordinal) || n.StartsWith("Finger", StringComparison.Ordinal));
        foreach (var m in src.Meshes.Where(m => m.Weights.Length > 0)) for (int v = 0; v < m.VertexCount; v++) { float w = 0; for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0 && Hand(m.BoneIndices[k])) w += m.Weights[k]; if (w > 0.5f) r.Add(Vector3.Transform(m.Positions[v], place)); }
        if (r.Count == 0) return r;
        var mid = r.Aggregate((a, b) => a + b) / r.Count; int step = r.Count / 3000 + 1;
        return [.. r.Where((_, i) => i % step == 0).Select(p => p - mid)];
    }
}
