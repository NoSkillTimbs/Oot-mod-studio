using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Check;

/// Legs that came out THROUGH a skirt's fabric, told apart from legs that stepped out under its hem: from the hip joint
/// the way down inside the leg (hip, knee, ankle) and out to its surface is followed, and every time it goes through the
/// skirt it changes sides. A leg point whose way crosses the fabric an odd number of times is on the outside. Counted:
/// the leg's skin and whatever hugs it (stockings, drawers), from just below the hips to the ankles, that the skirt's
/// height covers standing still. Layers closer than 2 cm (a lining) count as one.
public sealed class LegsThrough
{
    const float Layer = 0.02f, Beyond = 0.01f, AboveHips = 0.12f;

    readonly PreviewModel _model;
    readonly (int Mesh, int V, int Seg, int Side)[] _legs;
    readonly (int Mesh, int V)[] _cover;
    readonly int[] _tris;
    readonly int[][] _joints;
    readonly bool[] _insideAtRest;

    /// Leg points measured (0: no skirt or no legs to measure).
    public int Points { get; }

    /// <param name="driven">the bones the skirt's cloth writes: the drawn fabric they carry is the skirt's</param>
    /// <param name="sewn">the fabric sewn to it above counts too (a leg can come out there; where it lies double over the
    /// skirt, a leg through both counts as inside: measure both ways)</param>
    public LegsThrough(PreviewModel model, Func<string, bool> garment, Func<string, bool> onLeg, IReadOnlySet<string> driven, bool sewn)
    {
        _model = model;
        _joints = [.. new[] { "L", "R" }.Select(s => new[] { model.Bone("Leg_1_" + s), model.Bone("Leg_2_" + s), model.Bone("Ankle_" + s) })];
        var isLeg = model.Bones.Select(b => onLeg(b.Name)).ToArray();
        var isSkirt = model.Bones.Select(b => driven.Contains(b.Name)).ToArray();
        var cover = new List<(int, int)>(); var slot = new Dictionary<(int, int), int>(); var tris = new List<int>();
        var legs = new List<(int, int, int, int)>();
        float bottom = float.MaxValue;
        var P = new Vector3[2][];
        for (int s = 0; s < 2; s++) P[s] = [.. _joints[s].Select(b => model.Bones[b].BindWorld.Translation)];
        var skirt = Skirt(model, garment, isSkirt, MathF.Max(P[0][0].Y, P[1][0].Y) + AboveHips, sewn);
        for (int k = 0; k < model.Meshes.Count; k++)
        {
            var me = model.Meshes[k];
            string mat = model.Materials[me.Material].Name;
            bool skin = mat.Contains("Skin", StringComparison.OrdinalIgnoreCase), cloth = garment(mat);
            if (!skin && !cloth) continue;
            float Sum(int v, bool[] on) { float w = 0; for (int i = 0; i < me.Influences; i++) { int b = me.Bones[v * me.Influences + i]; if (b >= 0 && b < on.Length && on[b]) w += me.Weights[v * me.Influences + i]; } return w; }
            if (cloth)
                for (int i = 0; i + 2 < me.Indices.Length; i += 3)
                {
                    int a = (int)me.Indices[i], b = (int)me.Indices[i + 1], c = (int)me.Indices[i + 2];
                    if (!skirt.Contains((k, i))) continue;
                    foreach (int v in new[] { a, b, c })
                    {
                        if (!slot.TryGetValue((k, v), out int at)) { slot[(k, v)] = at = cover.Count; cover.Add((k, v)); bottom = MathF.Min(bottom, me.Positions[v].Y); }
                        tris.Add(at);
                    }
                }
            for (int v = 0; v < me.Positions.Length; v += 2)
            {
                if (Sum(v, isLeg) < 0.5f || slot.ContainsKey((k, v))) continue;
                var p = me.Positions[v];
                int side = Vector3.DistanceSquared(p, Closest(p, P[0][0], P[0][1])) + Vector3.DistanceSquared(p, Closest(p, P[0][1], P[0][2]))
                         <= Vector3.DistanceSquared(p, Closest(p, P[1][0], P[1][1])) + Vector3.DistanceSquared(p, Closest(p, P[1][1], P[1][2])) ? 0 : 1;
                int seg = p.Y >= P[side][1].Y ? 0 : 1;
                if (p.Y < P[side][2].Y + 0.02f || p.Y > P[side][0].Y - (P[side][0].Y - P[side][1].Y) * 0.2f) continue;
                legs.Add((k, v, seg, side));
            }
        }
        _cover = [.. cover]; _tris = [.. tris];
        _legs = [.. legs.Where(l => model.Meshes[l.Item1].Positions[l.Item2].Y > bottom + 0.03f)];
        _insideAtRest = new bool[_legs.Length];
        if (_cover.Length == 0 || _legs.Length == 0) return;
        var rest = Outside(model.Skin(Pose.Bind(model)), [.. model.Bones.Select(b => b.BindWorld)]);
        for (int i = 0; i < rest.Length; i++) _insideAtRest[i] = !rest[i];
        Points = _insideAtRest.Count(x => x);
    }

    /// The skirt's triangles (mesh, first index): those the cloth carries, and what they are sewn to up to the waist (it
    /// moves with the body, and a leg can come out there too). Drawers and stockings under it aren't sewn to it.
    static HashSet<(int, int)> Skirt(PreviewModel model, Func<string, bool> garment, bool[] driven, float top, bool sewn)
    {
        var at = new Dictionary<(int, int, int), List<(int Mesh, int Tri)>>();
        var queue = new Queue<(int Mesh, int Tri)>();
        var res = new HashSet<(int, int)>();
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 2000), (int)MathF.Round(p.Y * 2000), (int)MathF.Round(p.Z * 2000));
        for (int k = 0; k < model.Meshes.Count; k++)
        {
            var me = model.Meshes[k];
            if (!garment(model.Materials[me.Material].Name)) continue;
            bool Carried(int v) { float w = 0; for (int i = 0; i < me.Influences; i++) { int b = me.Bones[v * me.Influences + i]; if (b >= 0 && b < driven.Length && driven[b]) w += me.Weights[v * me.Influences + i]; } return w >= 0.5f; }
            for (int i = 0; i + 2 < me.Indices.Length; i += 3)
            {
                int a = (int)me.Indices[i], b = (int)me.Indices[i + 1], c = (int)me.Indices[i + 2];
                if (MathF.Min(me.Positions[a].Y, MathF.Min(me.Positions[b].Y, me.Positions[c].Y)) > top) continue;
                foreach (int v in new[] { a, b, c })
                {
                    var key = Key(me.Positions[v]);
                    if (!at.TryGetValue(key, out var l)) at[key] = l = [];
                    l.Add((k, i));
                }
                if (Carried(a) && Carried(b) && Carried(c) && res.Add((k, i))) queue.Enqueue((k, i));
            }
        }
        while (sewn && queue.TryDequeue(out var t))
            for (int j = 0; j < 3; j++)
                foreach (var n in at[Key(model.Meshes[t.Mesh].Positions[(int)model.Meshes[t.Mesh].Indices[t.Tri + j]])])
                    if (res.Add(n)) queue.Enqueue(n);
        return res;
    }

    /// The share of the leg points that are outside the skirt now (%).
    public double Measure(Matrix4x4[] skin, Matrix4x4[] world)
    {
        if (Points == 0) return 0;
        var o = Outside(skin, world);
        int n = 0;
        for (int i = 0; i < o.Length; i++) if (o[i] && _insideAtRest[i]) n++;
        return 100.0 * n / Points;
    }

    Vector3 Skinned(int k, int v, Matrix4x4[] skin)
    {
        var me = _model.Meshes[k]; Vector3 acc = default;
        for (int i = 0; i < me.Influences; i++) { float w = me.Weights[v * me.Influences + i]; if (w > 0) acc += Vector3.Transform(me.Positions[v], skin[me.Bones[v * me.Influences + i]]) * w; }
        return acc;
    }

    bool[] Outside(Matrix4x4[] skin, Matrix4x4[] world)
    {
        var c = new Vector3[_cover.Length];
        for (int i = 0; i < c.Length; i++) c[i] = Skinned(_cover[i].Mesh, _cover[i].V, skin);
        var res = new bool[_legs.Length];
        for (int side = 0; side < 2; side++)
        {
            var j = _joints[side].Select(b => world[b].Translation).ToArray();
            // the skirt near each half of the leg
            var near = new List<int>[2];
            var axis = new List<float>[2];
            for (int s = 0; s < 2; s++)
            {
                var lo = Vector3.Min(j[s], j[s + 1]) - new Vector3(0.15f); var hi = Vector3.Max(j[s], j[s + 1]) + new Vector3(0.15f);
                near[s] = []; axis[s] = [];
                for (int t = 0; t < _tris.Length; t += 3)
                {
                    var a = c[_tris[t]]; var b = c[_tris[t + 1]]; var d = c[_tris[t + 2]];
                    var mn = Vector3.Min(a, Vector3.Min(b, d)); var mx = Vector3.Max(a, Vector3.Max(b, d));
                    if (mn.X > hi.X || mn.Y > hi.Y || mn.Z > hi.Z || mx.X < lo.X || mx.Y < lo.Y || mx.Z < lo.Z) continue;
                    near[s].Add(t);
                    if (Cross(j[s], j[s + 1], a, b, d) is { } x) axis[s].Add(x * Vector3.Distance(j[s], j[s + 1]));
                }
                axis[s].Sort();
            }
            int thigh = Layers(axis[0], float.MaxValue);
            var hits = new List<float>();
            for (int i = 0; i < _legs.Length; i++)
            {
                var (k, v, seg, sd) = _legs[i];
                if (sd != side) continue;
                var p = Skinned(k, v, skin);
                var q = Closest(p, j[seg], j[seg + 1]);
                float len = Vector3.Distance(q, p);
                int n = Layers(axis[seg], Vector3.Distance(j[seg], q)) + (seg == 1 ? thigh : 0);
                hits.Clear();
                if (len > 1e-4f)
                    foreach (int t in near[seg])
                        if (Cross(q, p, c[_tris[t]], c[_tris[t + 1]], c[_tris[t + 2]]) is { } x && x * len < len - Beyond) hits.Add(x * len);
                hits.Sort();
                res[i] = ((n + Layers(hits, float.MaxValue)) & 1) == 1;
            }
        }
        return res;
    }

    /// Fabric layers in sorted distances up to <paramref name="to"/>.
    static int Layers(List<float> at, float to)
    {
        int n = 0; float last = float.MinValue;
        foreach (float x in at) { if (x > to) break; if (x - last > Layer) n++; last = x; }
        return n;
    }

    static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a; float l = ab.LengthSquared();
        return l < 1e-12f ? a : a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / l, 0, 1);
    }

    /// Where a segment goes through a triangle (0-1 along it), or null.
    static float? Cross(Vector3 o, Vector3 to, Vector3 a, Vector3 b, Vector3 c)
    {
        var d = to - o; var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return null;
        float inv = 1 / det; var s = o - a;
        float u = Vector3.Dot(s, p) * inv; if (u < 0 || u > 1) return null;
        var q = Vector3.Cross(s, e1); float v = Vector3.Dot(d, q) * inv; if (v < 0 || u + v > 1) return null;
        float t = Vector3.Dot(e2, q) * inv;
        return t is >= 0 and <= 1 ? t : null;
    }
}
