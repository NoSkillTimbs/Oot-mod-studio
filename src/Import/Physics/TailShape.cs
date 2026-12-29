using System.Numerics;

namespace OotModStudio.Import.Physics;

/// What a tail looks like in the model, as far as it tells how the tail moves (<see cref="TailMove"/>).
/// <param name="Length">along it, in metres in the game, as the next two</param>
/// <param name="Wide">half of how wide it is, on the average over its length</param>
/// <param name="Thick">the same the narrow way</param>
/// <param name="Down">which way its end lies from its root: 1 straight down, 0 level, -1 up</param>
/// <param name="Hair">how much of it is drawn with a material or picture that is the hair's own, or named for hair (a share)</param>
/// <param name="Loose">how much of it is made of open strips, not of a closed skin (a share)</param>
/// <param name="Tuft">how much thicker it gets than it is where it starts (1: nowhere)</param>
/// <param name="Joints">the file's bones along it</param>
public sealed record TailShape(float Length, float Wide, float Thick, float Down, float Hair, float Loose, float Tuft, int Joints)
{
    /// Its bulk, in litres (as heavy as water, near enough: in kilograms).
    public float Litres => MathF.PI * Wide * Thick * Length * 1000;
    /// How flat it is: 0 round, 1 a sheet.
    public float Flat => Wide > 1e-6f ? 1 - Thick / Wide : 0;
    /// Half its thickness against its length.
    public float Slim => Length > 1e-6f ? MathF.Sqrt(Wide * Thick) / Length : 0;

    const int Rings = 10;

    /// <param name="hair">the strands of hair the model has: what they are drawn with counts as hair</param>
    internal static TailShape Of(SourceModel src, IReadOnlyList<MeshData> fitted, HairStrands.Strand tail, IEnumerable<HairStrands.Strand> hair, Vector3 hips)
    {
        const int K = MeshData.MaxInfluences;
        var path = new HairStrands.Path(tail.Points, hips); float length = path.Length;
        string? Look(MeshData m) => m.Material >= 0 && m.Material < src.Materials.Count ? src.Materials[m.Material] is var x && (x.AlbedoFile ?? x.GameTexture) is { } file ? file : src.Materials[m.Material].Name : null;
        float Held(MeshData m, int v, Func<int, bool> bone) { float w = 0; for (int k = 0; k < K; k++) if (m.Weights[v * K + k] is > 0 and var x && bone(m.BoneIndices[v * K + k])) w += x; return w; }
        var pairs = HairStrands.Pairs(src, fitted).ToList(); var locks = hair.SelectMany(s => s.Of.Keys).ToHashSet();
        // what is drawn for hair: many files have one picture for the whole body, and that says nothing
        var looks = new Dictionary<string, (float Locks, float Others)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (s, _) in pairs)
            if (locks.Count > 0 && Look(s) is { } look)
                for (int v = 0; v < s.VertexCount; v++) if (Held(s, v, tail.Of.ContainsKey) < 0.05f) { float w = Held(s, v, locks.Contains); var had = looks.GetValueOrDefault(look); looks[look] = (had.Locks + w, had.Others + 1 - w); }
        bool IsHair(MeshData m) => ImportPipeline.IsHair(m.Name, m.Material >= 0 && m.Material < src.Materials.Count ? src.Materials[m.Material].Name : null) || Look(m) is { } look && looks.GetValueOrDefault(look) is var l && l.Locks > l.Others;

        var ring = new (float Y, float Z, float N)[Rings]; float all = 0, own = 0, faces = 0, open = 0;
        foreach (var (s, f) in pairs)
        {
            bool drawn = IsHair(s); var on = new bool[s.VertexCount];
            for (int v = 0; v < s.VertexCount; v++)
            {
                float w = Held(s, v, tail.Of.ContainsKey); if (w < 0.05f) continue;
                on[v] = w > 0.5f; all += w; if (drawn) own += w;
                var (at, off) = path.Local(f.Positions[v]); ref var r = ref ring[Math.Clamp((int)(at / length * Rings), 0, Rings - 1)];
                r.Y += w * off.Y * off.Y; r.Z += w * off.Z * off.Z; r.N += w;
            }
            // an edge only one triangle has is a rim; corners split by a seam of the picture are one
            var place = new Dictionary<(int, int, int), int>(); int Id(uint v) { var p = f.Positions[v] * 5000; var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z)); if (!place.TryGetValue(key, out int id)) place[key] = id = place.Count; return id; }
            var edges = new Dictionary<(int, int), int>();
            for (int t = 0; t + 2 < s.Indices.Length; t += 3)
            {
                if (!on[s.Indices[t]] || !on[s.Indices[t + 1]] || !on[s.Indices[t + 2]]) continue;
                int[] id = [Id(s.Indices[t]), Id(s.Indices[t + 1]), Id(s.Indices[t + 2])]; faces++;
                for (int k = 0; k < 3; k++) { var e = (Math.Min(id[k], id[(k + 1) % 3]), Math.Max(id[k], id[(k + 1) % 3])); edges[e] = edges.GetValueOrDefault(e) + 1; }
            }
            open += edges.Values.Count(n => n == 1);
        }
        var used = ring.Where(r => r.N > 0).Select(r => (Y: MathF.Sqrt(2 * r.Y / r.N), Z: MathF.Sqrt(2 * r.Z / r.N))).ToList();   // a tube's corners lie all round it
        float y = used.Count > 0 ? used.Average(r => r.Y) : 0, z = used.Count > 0 ? used.Average(r => r.Z) : 0; var to = tail.Points[^1] - tail.Points[0];
        float Size((float Y, float Z) r) => MathF.Sqrt(r.Y * r.Y + r.Z * r.Z); float start = used.Count > 1 ? (Size(used[0]) + Size(used[1])) / 2 : 0;
        return new(length, MathF.Max(y, z), MathF.Min(y, z), to.Length() > 1e-6f ? -to.Y / to.Length() : 0, all > 0 ? own / all : 0, faces > 0 ? MathF.Min(1, open / faces) : 0, start > 1e-6f ? used.Max(Size) / start : 1, tail.Of.Count);
    }
}
