using System.Numerics;
using OotModStudio.Import.Rig;

namespace OotModStudio.Import.Check;

/// Whether a fit left the imported model as its file has it. An own-shape fit may only scale a model evenly and turn its
/// limbs, so what follows a single bone keeps every length; skin shared by two bones bends with them. Anything else that
/// changed is a fault, and is said.
public static class ShapeKept
{
    /// <param name="Triangles">triangles lost</param> <param name="Uvs">corners whose place in the texture changed</param>
    /// <param name="Stiff">edges on one bone</param> <param name="Changed">of those, how many changed length</param>
    /// <param name="Where">the part with most of them</param>
    public sealed record Result(int Triangles, int Uvs, int Stiff, int Changed, string? Where)
    {
        public bool Exact => Triangles <= 0 && Uvs == 0 && Changed == 0;
        /// In plain words; null: nothing is wrong.
        public string? Warning => Exact ? null : "the import changed the model: " + string.Join("; ", new[]
        {
            Triangles > 0 ? $"{Triangles:N0} triangles were lost" : null, Uvs > 0 ? $"{Uvs:N0} points moved in their texture" : null,
            Changed > 0 ? $"{Changed:N0} of {Stiff:N0} edges that should be rigid changed length (most in {Where})" : null,
        }.OfType<string>());
    }

    /// Compares the fit with the file's meshes, straight after <see cref="RigFitter"/> (before parts are split or reduced).
    public static Result Of(SourceModel src, FittedModel fit)
    {
        const int K = MeshData.MaxInfluences; int uvs = 0, stiff = 0; var bad = new Dictionary<string, int>(StringComparer.Ordinal); float lo = float.MaxValue, hi = float.MinValue;
        foreach (var m in fit.Meshes) foreach (var p in m.Positions) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); }
        float least = 0.0005f * MathF.Max(0, hi - lo);
        if (fit.Meshes.Count == src.Meshes.Count)
            for (int i = 0; i < fit.Meshes.Count; i++)
            {
                MeshData a = src.Meshes[i], b = fit.Meshes[i]; if (a.VertexCount != b.VertexCount || !a.Indices.AsSpan().SequenceEqual(b.Indices)) continue;
                if (a.Uv0 != null && b.Uv0 != null) for (int v = 0; v < a.VertexCount; v++) if (Vector2.DistanceSquared(a.Uv0[v], b.Uv0[v]) > 1e-8f) uvs++;
                if (a.Weights.Length < a.VertexCount * K) continue;
                int Only(uint v) { for (int k = 0; k < K; k++) if (a.Weights[v * K + k] > 0.995f) return a.BoneIndices[v * K + k]; return -1; }
                for (int t = 0; t < a.Indices.Length; t++)
                {
                    uint u = a.Indices[t], w = a.Indices[t % 3 == 2 ? t - 2 : t + 1]; int on = Only(u); if (on < 0 || on != Only(w)) continue;
                    stiff++; float was = Vector3.Distance(a.Positions[u], a.Positions[w]) * fit.Scale, d = MathF.Abs(Vector3.Distance(b.Positions[u], b.Positions[w]) - was);
                    if (d > least && d > 0.02f * was) bad[b.Name] = bad.GetValueOrDefault(b.Name) + 1;
                }
            }
        return new Result(src.TriangleCount - fit.Meshes.Sum(m => m.TriangleCount), uvs, stiff, bad.Values.Sum(), bad.Count == 0 ? null : bad.MaxBy(x => x.Value).Key);
    }
}
