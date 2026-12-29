using System.Numerics;

namespace OotModStudio.Import.Rig;

/// Which way a figure without a skeleton faces, by its shape: its head mirrors itself left and right, never front and back,
/// and its feet reach forwards. Files face front nearly always; one that stands sideways has its arms and legs where nobody
/// looks for them.
static class FrontTurn
{
    /// <param name="Turn">the turn that brings its front to the front; null when its feet don't say which side that is</param>
    public readonly record struct Sideways(Matrix4x4? Turn);

    const int N = 72;   // cells over the height

    /// Null for a figure that faces front or back, or whose head is as even one way as the other.
    public static Sideways? Of(SourceModel m)
    {
        var at = Points(m); if (at.Count < 200) return null;
        float lo = at.Min(p => p.Y), h = at.Max(p => p.Y) - lo; if (!(h > 1e-6f)) return null;
        var head = at.Where(p => p.Y > lo + 0.75f * h).ToList(); if (head.Count < 60) return null;
        float across = Mirrors(head, h, p => p), along = Mirrors(head, h, p => new(p.Z, p.Y, p.X));
        if (along < 0.8f || along < across + 0.1f) return null;
        float ahead = Feet(at, lo, h);
        return new(MathF.Abs(ahead) < 0.02f * h ? null : Matrix4x4.CreateRotationY(ahead > 0 ? -MathF.PI / 2 : MathF.PI / 2));
    }

    /// The surface as points about a cell apart.
    static List<Vector3> Points(SourceModel m)
    {
        var shown = m.Meshes.Where(x => x.VertexCount > 0 && !m.LooseParts.ContainsKey(m.ObjectOf(x.Name))).ToList(); if (shown.Count == 0) return [];
        float step = (shown.Max(x => x.Positions.Max(p => p.Y)) - shown.Min(x => x.Positions.Min(p => p.Y))) / N; var r = new List<Vector3>(); if (!(step > 0)) return r;
        foreach (var x in shown)
            for (int t = 0; t + 2 < x.Indices.Length; t += 3)
            {
                Vector3 a = x.Positions[x.Indices[t]], b = x.Positions[x.Indices[t + 1]] - a, c = x.Positions[x.Indices[t + 2]] - a;
                int n = Math.Clamp((int)MathF.Ceiling(MathF.Max(b.Length(), MathF.Max(c.Length(), (b - c).Length())) / step), 1, 60);
                for (int u = 0; u <= n; u++) for (int v = 0; u + v <= n; v++) r.Add(a + b * ((float)u / n) + c * ((float)v / n));
            }
        return r;
    }

    /// The share of the points whose mirror image, left for right, lies on the surface too; the best middle counts.
    static float Mirrors(List<Vector3> at, float h, Func<Vector3, Vector3> seen)
    {
        var p = at.Select(seen).ToList(); float c = h / N, mid = (p.Min(q => q.X) + p.Max(q => q.X)) / 2, best = 0;
        (int, int, int) Cell(Vector3 q) => ((int)MathF.Floor(q.X / c), (int)MathF.Floor(q.Y / c), (int)MathF.Floor(q.Z / c));
        var on = new HashSet<(int, int, int)>(); foreach (var q in p) { var (x, y, z) = Cell(q); for (int k = -1; k <= 1; k++) { on.Add((x + k, y, z)); on.Add((x, y, z + k)); } }
        for (float s = -4; s <= 4; s += 0.5f) best = MathF.Max(best, p.Count(q => on.Contains(Cell(q with { X = 2 * (mid + s * c) - q.X }))) / (float)p.Count);
        return best;
    }

    /// How far, seen along X, the soles reach past the legs over them, both feet together.
    static float Feet(List<Vector3> at, float lo, float h)
    {
        float Mid(List<Vector3> l) => l.Average(p => p.X);
        var low = at.Where(p => p.Y < lo + 0.25f * h).ToList(); if (low.Count == 0) return 0;
        float between = (low.Min(p => p.Z) + low.Max(p => p.Z)) / 2, sum = 0;
        foreach (int side in new[] { 1, -1 })
        {
            var foot = low.Where(p => side * (p.Z - between) > 0).ToList(); var sole = foot.Where(p => p.Y < lo + 0.07f * h).ToList(); var leg = foot.Where(p => p.Y > lo + 0.18f * h).ToList();
            if (sole.Count > 0 && leg.Count > 0) sum += Mid(sole) - Mid(leg);
        }
        return sum;
    }
}
