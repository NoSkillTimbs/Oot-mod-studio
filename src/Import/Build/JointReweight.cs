using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Build;

/// Skin weights at a joint moved by hand in the import preview (ImportPlan.HandJoints): the vertices weighted to the
/// moved bone or its parent are shared between the two again by where they lie along the bone, so the mesh bends at
/// the joint's new place (a vertex the joint moved past changes side). A band as wide as a third of the shorter bone (1-6 cm each side) blends the two; past it a
/// vertex follows one side only. Weights on other bones are kept; the import's own shape is never moved.
internal static class JointReweight
{
    const int K = MeshData.MaxInfluences;

    /// Re-weights <paramref name="parts"/> (changed parts are replaced by copies) at each moved joint of
    /// <paramref name="skel"/> (bind joints already at their new place). Returns the vertices changed.
    public static int Apply(List<MeshData> parts, PreviewModel skel, IEnumerable<string> moved)
    {
        int changed = 0;
        foreach (var name in moved)
        {
            int b = skel.Bone(name);
            if (b < 0) continue;
            int p = skel.Bones[b].Parent;
            if (p < 0) continue;
            var J = skel.Bones[b].BindWorld.Translation;
            var P = skel.Bones[p].BindWorld.Translation;
            int c = MainChild(skel, b);
            var C = c >= 0 ? skel.Bones[c].BindWorld.Translation : J + (J - P);
            var axis = C - P;
            if (axis.LengthSquared() < 1e-12f) continue;
            axis = Vector3.Normalize(axis);
            float lenUp = Vector3.Distance(P, J), lenDown = Vector3.Distance(J, C);
            float half = Math.Clamp(MathF.Min(lenUp, lenDown) / 3f, 0.01f, 0.06f);
            float reach = MathF.Max(lenUp, lenDown);   // how far from the bone line a vertex may lie and still be its limb's
            // a parent that branches (the chest: neck and both clavicles) keeps its own vertices: only the bone's own are shared again
            bool branch = Enumerable.Range(0, skel.Bones.Count).Count(i => skel.Bones[i].Parent == p && Enumerable.Range(0, skel.Bones.Count).Any(j => skel.Bones[j].Parent == i)) > 1;

            for (int pi = 0; pi < parts.Count; pi++)
            {
                var m = parts[pi];
                if (m.BoneIndices.Length < m.Positions.Length * K || m.Weights.Length < m.Positions.Length * K) continue;
                int[]? bi = null; float[]? bw = null;
                for (int v = 0; v < m.Positions.Length; v++)
                {
                    int o = v * K;
                    float wb = 0, wp = 0;
                    for (int k = 0; k < K; k++)
                    {
                        if (m.BoneIndices[o + k] == b) wb += m.Weights[o + k];
                        else if (m.BoneIndices[o + k] == p) wp += m.Weights[o + k];
                    }
                    float pair = wb + wp;
                    if (pair <= 1e-4f) continue;
                    var rel = m.Positions[v] - J;
                    float t = Vector3.Dot(rel, axis) / half;
                    float radial = (rel - axis * Vector3.Dot(rel, axis)).Length();
                    if (radial > reach) continue;
                    float along = Vector3.Dot(rel, axis);
                    if (along < -lenUp || along > lenDown) continue;
                    // the parent's own vertices: re-weighted past the joint's band toward the child (where the joint moved down
                    // into them), never on the parent's side
                    if (wb <= 1e-4f && (branch || t <= -1)) continue;
                    float s = Math.Clamp((t + 1) * 0.5f, 0, 1); s = s * s * (3 - 2 * s);
                    float nb = pair * s, np = pair - nb;
                    if (MathF.Abs(nb - wb) < 1e-3f) continue;
                    bi ??= (int[])m.BoneIndices.Clone(); bw ??= (float[])m.Weights.Clone();
                    // the pair's slots are emptied, then refilled: the child's first, the parent's next
                    for (int k = 0; k < K; k++) if (bi[o + k] == b || bi[o + k] == p) { bi[o + k] = 0; bw[o + k] = 0; }
                    if (!Put(bi, bw, o, b, nb) || !Put(bi, bw, o, p, np))
                    {   // no free slot: keep this vertex as it was
                        Array.Copy(m.BoneIndices, o, bi, o, K); Array.Copy(m.Weights, o, bw, o, K);
                        continue;
                    }
                    changed++;
                }
                if (bi != null) parts[pi] = BuiltModel.WithWeightsOf(m, bi, bw!);
            }
        }
        return changed;
    }

    static bool Put(int[] bi, float[] bw, int o, int bone, float w)
    {
        if (w <= 1e-5f) return true;
        for (int k = 0; k < K; k++) if (bw[o + k] <= 0) { bi[o + k] = bone; bw[o + k] = w; return true; }
        return false;
    }

    /// The child the bone points to: the one with the most bones under it (the hand, not a twist helper).
    static int MainChild(PreviewModel skel, int b)
    {
        int best = -1, most = -1;
        for (int i = 0; i < skel.Bones.Count; i++)
        {
            if (skel.Bones[i].Parent != b) continue;
            int n = 0;
            for (int j = i + 1; j < skel.Bones.Count; j++) { int a = skel.Bones[j].Parent; while (a > i) a = skel.Bones[a].Parent; if (a == i) n++; }
            if (n > most) { most = n; best = i; }
        }
        return best;
    }
}
