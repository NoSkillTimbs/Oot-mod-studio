using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Puts a row of bones that stands out like a pole (<see cref="HangingParts"/>) into the pose it rests in: each bone is
/// turned about its own joint, up or down only, and takes its corners along. Lengths, weights and shapes stay the file's.
public static class HangingPose
{
    /// Degrees below the horizon along the way from root to end. Cloth falls; a thin tail falls and curls up at its end; a
    /// heavy one sinks to a slope and lies out behind.
    static readonly float[] Cloth = [88, 88, 88, 88, 88], Light = [35, 70, 62, 12, -55], Heavy = [12, 34, 38, 18, -4];
    /// Hair leaves the head the way it is tied, goes over in a bow and falls.
    static readonly float[] Hair = [22, 62, 80, 86, 88];
    /// How far a stowed shield stands off the back and up to where, as shares of the body's height; it ends below at the hips.
    /// On a child's back the big one stands off further and reaches the head.
    public static (float Out, float Top) Gear(string target) => target == "Player_Adult" ? (0.1f, 0.84f) : target == "Player_Child" ? (0.14f, 0.9f) : default;
    const float GearLow = 0.45f;

    /// How far off straight down a tail that falls is carried, from its root to its tip, in degrees.
    public const float Carried = 25;
    /// How that is spread along it: most where it starts, so that it goes out in an arch and then falls.
    static readonly float[] Arch = [2.4f, 1.5f, 0.9f, 0.55f, 0.3f];

    static float Of(float[] line, float u) { float x = Math.Clamp(u, 0, 1) * (line.Length - 1); int i = Math.Min((int)x, line.Length - 2); return line[i] + (line[i + 1] - line[i]) * (x - i); }

    /// How much of a band on a sleeve goes with the arm, by the way along it: all where it starts, nothing from half way on.
    public static float OnArm(float share) { float t = 1 - Math.Clamp(share / 0.5f, 0, 1); return t * t * (3 - 2 * t); }

    /// How much of hair that was hung goes with the head, by the way along it: all where it is tied, nothing from half way on.
    public static float OnHead(float share) { float t = 1 - Math.Clamp((share - 0.05f) / 0.5f, 0, 1); return t * t * (3 - 2 * t); }

    /// A band on a sleeve or hair, once it is fitted: its end hangs at the back and doesn't swing with the arm or the head like a pole.
    public static void LetGo(SourceModel src, FittedModel fit, PreviewModel target, IReadOnlyList<HangingParts.Row> rows)
    {
        const int K = MeshData.MaxInfluences; int trunk = target.Bone("Spine_2"); if (trunk < 0) return;
        foreach (var r in rows.Where(r => r.OnArm && !r.AlongArm || r.OnHead))
        {
            int arm = target.Bone(r.On); var mine = r.Bones.ToHashSet(); var path = new HairStrands.Path(r.Line, default); if (arm < 0) continue;
            foreach (var (s, f) in HairStrands.Pairs(src, fit.Meshes).ToList())
            {
                int[]? bi = null; float[]? bw = null; if (f.BoneIndices.Length != f.VertexCount * K) continue;
                for (int v = 0; v < s.VertexCount; v++)
                {
                    float w = 0; for (int k = 0; k < K; k++) if (s.Weights[v * K + k] is > 0 and var x && mine.Contains(s.BoneIndices[v * K + k])) w += x;
                    float at = path.At(s.Positions[v]) / path.Length, off = w * (1 - (r.OnHead ? OnHead(at) : OnArm(at))); if (off < 0.004f) continue;
                    int to = -1; float moved = 0; bi ??= (int[])f.BoneIndices.Clone(); bw ??= (float[])f.Weights.Clone();
                    for (int k = 0; k < K; k++) if (bw[v * K + k] > 0 && bi[v * K + k] == arm) { float x = MathF.Min(bw[v * K + k], off - moved); bw[v * K + k] -= x; moved += x; }
                    for (int k = 0; k < K; k++) if (bw[v * K + k] > 0 && bi[v * K + k] == trunk) to = k;
                    for (int k = 0; k < K && to < 0; k++) if (bw[v * K + k] <= 0) to = k;
                    if (to >= 0) { bi[v * K + to] = trunk; bw[v * K + to] += moved; }
                }
                if (bi != null) { f.BoneIndices = bi; f.Weights = bw!; }
            }
        }
    }

    /// The same model with these rows hung. The one given stays as it is.
    /// <param name="lies">the rows with the lines they lie in now</param>
    public static SourceModel Hung(SourceModel src, IReadOnlyList<HangingParts.Row> rows, out IReadOnlyList<HangingParts.Row> lies, (float Out, float Top) gear = default)
    {
        var now = new List<HangingParts.Row>(); lies = now;
        const int K = MeshData.MaxInfluences; int n = src.Bones.Count; var res = src.WithOwnPose(); var by = new Matrix4x4?[n];
        var kids = Enumerable.Range(0, n).ToLookup(i => src.Bones[i].Parent); var hung = new bool[n];
        void Mark(int b) { if (hung[b]) return; hung[b] = true; foreach (int k in kids[b]) Mark(k); }
        foreach (var r in rows) Mark(r.Bones[0]);
        var body = new List<Vector3>(); var arms = new List<Vector3>(); var first = rows[0]; var across = Vector3.Normalize(Vector3.Cross(first.Behind, Vector3.UnitY));   // arms: a stretched arm past the shoulder
        foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K && src.WhyLeftOut(src.ObjectOf(m.Name)) == null))
            for (int v = 0; v < m.VertexCount; v++) { float w = 0; for (int k = 0; k < K; k++) if (m.Weights[v * K + k] is > 0 and var x && m.BoneIndices[v * K + k] is >= 0 and var b && b < n && hung[b]) w += x; if (w >= 0.05f) continue; bool arm = false; for (int k = 0; k < K; k++) arm |= m.Weights[v * K + k] > 0.3f && first.Arms.Contains(m.BoneIndices[v * K + k]); (arm && MathF.Abs(Vector3.Dot(m.Positions[v] - first.Middle, across)) > first.Broad ? arms : body).Add(m.Positions[v]); }
        if (body.Count == 0) { now.AddRange(rows); return src; }
        foreach (var r in rows)
        {
            var at = r.Bones.Select(b => src.Bones[b].BindWorld.Translation).Append(r.Line[^1]).ToArray(); var root = at[0];
            var dir = Vector3.Normalize(r.Line[^1] - root);
            if (r.AlongArm)
            {
                // turned as one piece, the shortest way, nearly onto the arm's line
                var goal = Vector3.Normalize(r.Arm * 0.7f + dir * 0.3f); var over = Vector3.Cross(dir, goal);
                var lay = over.Length() < 1e-5f ? Matrix4x4.Identity : Matrix4x4.CreateTranslation(-root) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(over), MathF.Acos(Math.Clamp(Vector3.Dot(dir, goal), -1, 1))) * Matrix4x4.CreateTranslation(root);
                foreach (int b in r.Bones) by[b] = lay;
                now.Add(r with { Line = [.. r.Line.Select(p => Vector3.Transform(p, lay))] }); continue;
            }
            var outward = r.Falls ? r.Behind : Vector3.Normalize(dir with { Y = 0 }); var axis = Vector3.Cross(outward, Vector3.UnitY);
            // how steeply each bone lies: a rod's all alike, a tail that falls keeps its own waves
            var was = new float[r.Bones.Length]; float all = MathF.Asin(Math.Clamp(-dir.Y, -1, 1));
            for (int i = 0; i < was.Length; i++) { var d = at[i + 1] - at[i]; was[i] = !r.Falls ? all : d.Length() < 0.002f * r.Height ? i > 0 ? was[i - 1] : all : MathF.Atan2(-d.Y, Vector3.Dot(d, outward)); }
            var angles = Angles(r, at, was, outward, r.OnHead ? body : [.. body, .. arms], r.OnHead && r.Back > 0.7f ? gear : default); var to = root; var line = new List<Vector3> { root };
            for (int i = 0; i < r.Bones.Length; i++)
            {
                var turn = Quaternion.CreateFromAxisAngle(axis, was[i] - angles[i]);   // about this axis a positive turn lifts
                by[r.Bones[i]] = Matrix4x4.CreateTranslation(-at[i]) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(to);
                to += Vector3.Transform(at[i + 1] - at[i], turn); if (Vector3.Distance(to, line[^1]) > 0.002f * r.Height) line.Add(to);
            }
            now.Add(r with { Line = [.. line] });
        }
        // what branches off a bone goes with it
        for (int b = 0; b < n; b++)
            if (hung[b]) { int up = b, c = 0; while (by[up] == null && c++ <= n) up = src.Bones[up].Parent; by[b] = by[up]; }
        for (int b = 0; b < n; b++) if (by[b] is { } move) res.Bones[b].BindWorld = src.Bones[b].BindWorld * move;
        for (int i = 0; i < res.Meshes.Count; i++)
        {
            var m = res.Meshes[i]; if (m.BoneIndices.Length != m.VertexCount * K) continue;
            Vector3[]? p = null, nor = null; Vector4[]? tan = null;
            for (int v = 0; v < m.VertexCount; v++)
            {
                var sum = new Matrix4x4(); float rest = 0, all = 0;
                for (int k = 0; k < K; k++) if (m.Weights[v * K + k] is > 0 and var w) { all += w; if (m.BoneIndices[v * K + k] is >= 0 and var b && b < n && by[b] is { } move) sum += move * w; else rest += w; }
                if (all - rest < 1e-4f) continue;
                sum = (sum + Matrix4x4.Identity * rest) * (1 / all);
                if (p == null) { m.Positions = p = (Vector3[])m.Positions.Clone(); if (m.Normals.Length == p.Length) m.Normals = nor = (Vector3[])m.Normals.Clone(); if (m.Tangents?.Length == p.Length) m.Tangents = tan = (Vector4[])m.Tangents.Clone(); }
                p[v] = Vector3.Transform(p[v], sum);
                if (nor != null) nor[v] = Turned(nor[v], sum);
                if (tan != null) tan[v] = new(Turned(new(tan[v].X, tan[v].Y, tan[v].Z), sum), tan[v].W);
            }
        }
        return res;
    }

    static Vector3 Turned(Vector3 v, Matrix4x4 by) { var t = Vector3.TransformNormal(v, by); return t.LengthSquared() > 1e-12f ? Vector3.Normalize(t) * v.Length() : v; }

    /// How steeply each bone lies (radians below the horizon): as its kind likes to, past the body and over the floor.
    static float[] Angles(HangingParts.Row r, Vector3[] at, float[] was, Vector3 outward, List<Vector3> body, (float Out, float Top) gear)
    {
        int n = r.Bones.Length; var root = at[0]; float h = r.Height; var side = Vector3.Cross(outward, Vector3.UnitY);
        var link = Enumerable.Range(0, n).Select(i => Vector3.Distance(at[i], at[i + 1])).ToArray(); float length = MathF.Max(link.Sum(), 1e-6f);
        float half = MathF.Max(r.Shape.Wide, r.Shape.Thick), room = (r.Cloth ? r.Shape.Thick : half) + 0.012f * h, floor = body.Min(p => p.Y) + room;
        // how far out the body comes at each height, as wide as the row is
        const int Bins = 80; float low = body.Min(p => p.Y), bin = MathF.Max((root.Y + 0.1f * h - low) / Bins, 1e-6f); var skin = new float[Bins];
        foreach (var p in body)
        {
            var d = p - root; if (MathF.Abs(Vector3.Dot(d, side)) > half + 0.02f * h) continue;
            int b = (int)((p.Y - low) / bin); float o = Vector3.Dot(d, outward);
            for (int k = Math.Max(0, b - 1); k <= Math.Min(Bins - 1, b + 1); k++) skin[k] = MathF.Max(skin[k], o);
        }
        // what is carried on the back stands off the skin there
        if (gear.Out > 0)
        {
            bool Behind(int k) => k * bin > GearLow * h && k * bin < gear.Top * h;
            float back = skin.Where((_, k) => Behind(k)).DefaultIfEmpty(0).Max(); for (int k = 0; k < Bins; k++) if (Behind(k)) skin[k] = MathF.Max(skin[k], back + gear.Out * h);
        }
        float weight = TailMove.Of(r.Shape, h).Weight; const float Deg = MathF.PI / 180; var want = new float[n]; float gone = 0;
        for (int i = 0; i < n; i++) { float u = (gone + link[i] / 2) / length; gone += link[i]; want[i] = Deg * (r.Cloth ? Of(Cloth, u) : r.OnHead ? Of(Hair, u) : Of(Light, u) * (1 - weight) + Of(Heavy, u) * weight); }
        if (r.Falls)
        {
            // as much of the arch as brings its tip there
            float less = 0, more = 80; void Try(float by) { float way = 0; for (int i = 0; i < n; i++) { want[i] = was[i] - Deg * by * Of(Arch, (way + link[i] / 2) / length); way += link[i]; } }
            float Off() { float o = 0, y = 0; for (int i = 0; i < n; i++) { o += MathF.Cos(want[i]) * link[i]; y += MathF.Sin(want[i]) * link[i]; } return MathF.Atan2(o, y) / Deg; }
            for (int k = 0; k < 30; k++) { float by = (less + more) / 2; Try(by); if (Off() < Carried) less = by; else more = by; }
        }
        float Cost(float[] a)
        {
            float cost = 0, o = 0, y = root.Y, way = 0;
            for (int i = 0; i < n; i++)
            {
                // the end gives way first, the end of a band longer than its drop nearly alone
                float share = link[i] / length; cost += share * (a[i] - want[i]) * (a[i] - want[i]) * (r.Cloth ? 0.2f + 2 * (1 - way / length) * (1 - way / length) : 1.5f - way / length);
                // cloth folds where it is sewn on; a tail leaves the body the way it grows
                float bend = i > 0 ? a[i] - a[i - 1] - (want[i] - want[i - 1]) : r.Cloth ? 0 : a[0] - want[0]; cost += (r.Cloth ? 0.2f : 0.3f) * bend * bend / n;
                for (int k = 1; k <= 3; k++)
                {
                    float s = link[i] * k / 3, oo = o + MathF.Cos(a[i]) * s, yy = y - MathF.Sin(a[i]) * s;
                    float need = MathF.Min(skin[Math.Clamp((int)((yy - low) / bin), 0, Bins - 1)] + room, 0.95f * (way + s));   // no further than it reaches
                    float inside = MathF.Max(0, need - oo) / h, under = MathF.Max(0, floor - yy) / h; cost += 3000 * share * (inside * inside + under * under);
                }
                o += MathF.Cos(a[i]) * link[i]; y -= MathF.Sin(a[i]) * link[i]; way += link[i];
            }
            return cost;
        }
        var best = (float[])want.Clone(); float least = Cost(best);
        foreach (float step in new[] { 24f, 12, 6, 3, 1.5f, 0.75f, 0.3f })
            for (int round = 0; round < 200; round++)
            {
                bool any = false;
                for (int i = 0; i < n; i++)
                    for (int span = 0; span < 3; span++)   // one bone, all from it on, or against the next
                        foreach (int sign in new[] { 1, -1 })
                        {
                            var a = (float[])best.Clone(); a[i] += sign * step * Deg; if (span == 1) for (int k = i + 1; k < n; k++) a[k] += sign * step * Deg; else if (span == 2) { if (i + 1 >= n) continue; a[i + 1] -= sign * step * Deg; }
                            if (Cost(a) is var c && c < least - 1e-7f) (best, least, any) = (a, c, true);
                        }
                if (!any) break;
            }
        return best;
    }
}
