using System.Numerics;
using OotModStudio.Import.Rig;
using OotModStudio.Preview;

namespace OotModStudio.Import.Check;

/// Hands that hover beside a body without arms, with or without a cuff. Nothing is wrong with the file, but Link's moves
/// reach out as if there were arms, so the hands drift off further than in their own game; that can only be said, not
/// corrected.
public static class FreeHands
{
    /// An empty stretch of the way from shoulder to wrist over this is no seam under a sleeve.
    public const float Gap = 0.25f;
    const int Steps = 40;

    /// The longest stretch between shoulder and wrist without any skin that follows the arm, as a part of the way; a side
    /// without those bones or without a hand is left out.
    public static Dictionary<string, float> Of(SourceModel src, int[] map, PreviewModel target)
    {
        var r = new Dictionary<string, float>(); if (map.Length != src.Bones.Count) return r;
        // twist and helper bones carry most of an arm's skin; they ride on the bone above them
        var on = Enumerable.Range(0, map.Length).Select(i => map[i] >= 0 ? map[i] : BoneMapper.NearestMappedAncestor(src, map, i) is >= 0 and var a ? map[a] : -1).ToArray();
        foreach (var s in new[] { "L", "R" })
        {
            Vector3? At(string name) { int t = target.Bone(name + s), b = t < 0 ? -1 : Array.IndexOf(map, t); return b < 0 ? null : src.Bones[b].BindWorld.Translation; }
            if (At("Arm_1_") is not { } shoulder || At("Wrist_") is not { } wrist) continue;
            var way = At("Arm_2_") is { } elbow ? new[] { shoulder, elbow, wrist } : [shoulder, wrist];
            bool Follows(int b, bool hand) => b >= 0 && b < on.Length && on[b] >= 0 && target.Bones[on[b]].Name is var n && n.EndsWith("_" + s, StringComparison.Ordinal)
                && (n.StartsWith("Wrist", StringComparison.Ordinal) || n.StartsWith("Finger", StringComparison.Ordinal) || !hand && (n.StartsWith("Arm_", StringComparison.Ordinal) || n.StartsWith("Clavicle", StringComparison.Ordinal)));
            if (Skinned(src, b => Follows(b, true)).Any()) r[s] = Longest(way, Skinned(src, b => Follows(b, false)));
        }
        return r;
    }

    /// The shown triangles with a corner that follows such a bone.
    static IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> Skinned(SourceModel src, Func<int, bool> follows)
    {
        const int K = MeshData.MaxInfluences;
        foreach (var m in src.Meshes.Where(m => m.Weights.Length > 0 && !src.LooseParts.ContainsKey(src.ObjectOf(m.Name))))
        {
            var on = Enumerable.Range(0, m.VertexCount).Select(v => { for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0.2f && follows(m.BoneIndices[k])) return true; return false; }).ToArray();
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                if (on[m.Indices[t]] || on[m.Indices[t + 1]] || on[m.Indices[t + 2]]) yield return (m.Positions[m.Indices[t]], m.Positions[m.Indices[t + 1]], m.Positions[m.Indices[t + 2]]);
        }
    }

    static float Longest(Vector3[] way, IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> skin)
    {
        float all = 0; for (int i = 1; i < way.Length; i++) all += Vector3.Distance(way[i - 1], way[i]); if (!(all > 0)) return 0;
        var covered = new bool[Steps];
        foreach (var (a, b, c) in skin)
        {
            // a triangle covers all of the way between its corners' nearest spots on it
            float x = Along(way, a), y = Along(way, b), z = Along(way, c); int lo = (int)(MathF.Min(x, MathF.Min(y, z)) / all * Steps), hi = (int)(MathF.Max(x, MathF.Max(y, z)) / all * Steps);
            for (int i = Math.Max(lo, 0); i <= Math.Min(hi, Steps - 1); i++) covered[i] = true;
        }
        int run = 0, most = 0; foreach (bool c in covered) most = Math.Max(most, run = c ? 0 : run + 1);
        return most / (float)Steps;
    }

    /// How far along the way the nearest spot on it is.
    static float Along(Vector3[] way, Vector3 p)
    {
        float best = float.MaxValue, at = 0, before = 0;
        for (int i = 1; i < way.Length; i++)
        {
            var d = way[i] - way[i - 1]; float len = d.Length(), t = len > 0 ? Math.Clamp(Vector3.Dot(p - way[i - 1], d) / (len * len), 0, 1) : 0, off = Vector3.Distance(p, way[i - 1] + d * t);
            if (off < best) (best, at) = (off, before + t * len); before += len;
        }
        return at;
    }

    /// The warning for the window; null when both hands hang on an arm.
    public static string? Words(SourceModel src, int[] map, PreviewModel target)
    {
        var free = Of(src, map, target).Where(g => g.Value > Gap).Select(g => g.Key == "L" ? "left" : "right").ToList();
        return free.Count == 0 ? null : $"no arm reaches the {string.Join(" and ", free)} hand{(free.Count > 1 ? "s" : "")}: {(free.Count > 1 ? "they float" : "it floats")} beside the body, further off in some moves. If you want arms, add them in your 3D program";
    }
}
