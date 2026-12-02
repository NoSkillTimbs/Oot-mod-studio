using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Anim;

/// How closely a retargeted clip follows its source: for every mapped limb segment (a game bone to its mapped
/// child) the direction it points in world space, compared with the source segment turned into the game's facing.
public static class AnimFidelity
{
    public sealed record Report(int Segments, float MeanDegrees, float MaxDegrees, string Worst, float MeanMotionDegrees);

    /// <paramref name="absolute"/>: compare where the limbs point (rest poses matched) instead of how far they moved from rest.
    public static Report Measure(SourceSkeleton sk, SourceClip clip, RetargetResult r, bool absolute = false)
    {
        var t = r.Target;
        var map = r.Mapping.SourceToTarget;
        var srcOf = Enumerable.Repeat(-1, t.Bones.Count).ToArray();
        for (int s = 0; s < map.Length; s++) if (map[s] >= 0 && srcOf[map[s]] < 0) srcOf[map[s]] = s;
        // segments: mapped game bone -> nearest mapped descendant
        var segs = new List<(int A, int B)>();
        for (int b = 0; b < t.Bones.Count; b++)
        {
            if (srcOf[b] < 0) continue;
            for (int c = b + 1; c < t.Bones.Count; c++)
            {
                if (srcOf[c] < 0) continue;
                int p = t.Bones[c].Parent;
                while (p >= 0 && p != b && srcOf[p] < 0) p = t.Bones[p].Parent;
                if (p == b && Vector3.Distance(t.Bones[b].BindWorld.Translation, t.Bones[c].BindWorld.Translation) > 0.02f) { segs.Add((b, c)); break; }
            }
        }
        if (segs.Count == 0) return new Report(0, 0, 0, "", 0);
        var restT = t.World(Pose.Bind(t));
        var restS = sk.Joints.Select(j => j.RestWorld).ToArray();
        double sum = 0, sumMotion = 0; float max = 0; string worst = ""; int n = 0;
        for (int f = 0; f <= r.FrameCount; f += Math.Max(1, r.FrameCount / 30))
        {
            var pose = new Pose(t.Bones.Count);
            for (int i = 0; i < t.Bones.Count; i++) { pose.Scale[i] = t.Bones[i].Scale; pose.Rotation[i] = r.Rotation[f][i]; pose.Translation[i] = r.Translation[f][i]; }
            var wt = t.World(pose);
            var ws = clip.World(sk, f);
            foreach (var (a, b) in segs)
            {
                var dt = Dir(wt[a], wt[b]); var ds = Vector3.Transform(Dir(ws[srcOf[a]], ws[srcOf[b]]), r.Facing);
                var dt0 = Dir(restT[a], restT[b]); var ds0 = Vector3.Transform(Dir(restS[srcOf[a]], restS[srcOf[b]]), r.Facing);
                float motionT = Angle(dt0, dt), motionS = Angle(ds0, ds);
                // the change from rest must match (absolute directions differ when the rest poses do)
                float err = absolute ? Angle(ds, dt) : Angle(Rotate(dt0, ds0, ds), dt);
                sum += err; sumMotion += MathF.Abs(motionT - motionS); n++;
                if (err > max) { max = err; worst = $"{t.Bones[a].Name} frame {f}"; }
            }
        }
        return new Report(segs.Count, (float)(sum / n), max, worst, (float)(sumMotion / n));
    }

    static Vector3 Dir(Matrix4x4 a, Matrix4x4 b) { var d = b.Translation - a.Translation; return d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitY; }
    static float Angle(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) * 180 / MathF.PI;

    /// v rotated by the shortest rotation taking from → to.
    static Vector3 Rotate(Vector3 v, Vector3 from, Vector3 to)
    {
        var axis = Vector3.Cross(from, to);
        float s = axis.Length(), c = Vector3.Dot(from, to);
        if (s < 1e-6f) return c > 0 ? v : -v;
        var q = Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, c));
        return Vector3.Transform(v, q);
    }
}
