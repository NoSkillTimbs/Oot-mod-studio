using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// How high a head reaches: the top of the skull with its ordinary hair, for "as tall as the character it replaces".
/// The highest corner says little (ears can stand 9 cm over the hair, spikes 13), so it is read as a hand laid
/// on the head would: the height that half of a palm-sized patch reaches, wherever that is highest. An ear, a horn, a
/// feather or a lock is narrower than the patch and doesn't count. A hat does fill it, so what is named as one, or stands on
/// the head with a step all round (<see cref="Standing"/>), is taken off first; a cap as thin as hair counts as hair does. A
/// nameless hat that hides the whole skull can't be told from a head and counts. The game character's head is read the same
/// way, so both err alike.
public static class HeadCrown
{
    /// In heights of the head over its joint: the patch's radius; how much lower the head must be without its hat for that
    /// not to be a cap (Link's hood stays on); the step that parts what stands on a head from the head.
    const float Palm = 0.2f, HatRise = 0.18f, Step = 0.1f;
    /// What is left under a hat must be at least this much of the head: less is a face or a rim of hair, no skull.
    const float Skull = 0.6f;
    /// Cells of the head's height; how many things may stand on a head, one on another or side by side.
    const int Cells = 50, Things = 4;

    static readonly Regex Between = new(@"[^A-Za-z]+|(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])");
    static readonly Regex Hat = new("^(hats?|caps?|helm|helmets?|hoods?|crown|tiara|boushi|bousi)$", RegexOptions.IgnoreCase);
    static bool IsHat(string name) => Between.Split(name).Any(Hat.IsMatch);

    /// A triangle of the head: its corners, the piece it belongs to and whether its mesh is named as a hat.
    readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, int Piece, bool Hat);
    /// The head from above: how high it reaches in each cell (nothing: <see cref="float.MinValue"/>) and which piece that is.
    sealed record Tops(float[,] Y, int[,] Whose, int N);

    /// The head's top (model space), or null when nothing over the joint follows the head.
    /// <param name="at">the corners' places when they aren't at rest: per mesh of the model</param>
    public static float? Of(PreviewModel model, float neck, IReadOnlyList<Vector3[]>? at = null) => model.Bone("Head") is var h and >= 0
        ? Of(model.Meshes.Select((m, i) => (at?[i] ?? m.Positions, (IReadOnlyList<uint>)m.Indices.Select(x => (uint)x).ToArray(), Heaviest(m.Bones, m.Weights, m.Influences, m.Positions.Length), IsHat(m.Name) || m.Material >= 0 && m.Material < model.Materials.Count && IsHat(model.Materials[m.Material].Name))), Heads(model, h), neck) : null;

    /// The same for a fitted import, whose skin follows <paramref name="target"/>'s bones.
    /// <param name="leftOut">meshes that aren't built (by name)</param>
    public static float? Of(FittedModel fit, PreviewModel target, float neck, Func<string, bool>? leftOut = null) => target.Bone("Head") is var h and >= 0
        ? Of(fit.Meshes.Where(m => leftOut?.Invoke(m.Name) != true).Select(m => (m.Positions, (IReadOnlyList<uint>)m.Indices, Heaviest(m.BoneIndices, m.Weights, MeshData.MaxInfluences, m.VertexCount), IsHat(m.Name) || m.Material >= 0 && m.Material < fit.Materials.Count && IsHat(fit.Materials[m.Material].Name))), Heads(target, h), neck) : null;

    static HashSet<int> Heads(PreviewModel m, int head)
    {
        var res = new HashSet<int> { head };
        for (bool more = true; more;) { more = false; for (int b = 0; b < m.Bones.Count; b++) if (res.Contains(m.Bones[b].Parent) && res.Add(b)) more = true; }
        return res;
    }

    static int[] Heaviest(int[] bones, float[] weights, int per, int count)
    {
        var res = new int[count];
        for (int v = 0; v < count; v++)
        {
            float w = 0; res[v] = -1;
            for (int k = v * per; k < (v + 1) * per && k < weights.Length; k++) if (weights[k] > w) (w, res[v]) = (weights[k], bones[k]);
        }
        return res;
    }

    static float? Of(IEnumerable<(Vector3[] At, IReadOnlyList<uint> Corners, int[] Bone, bool Hat)> meshes, HashSet<int> head, float neck)
    {
        var tris = new List<Tri>(); int pieces = 0;
        foreach (var (at, corners, bone, hat) in meshes)
        {
            // pieces: triangles that share a place (corners are doubled along the seams of the texture)
            var place = new Dictionary<(int, int, int), int>(); var up = new List<int>(); int from = tris.Count;
            int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
            int Corner(Vector3 p) { var key = ((int)MathF.Round(p.X * 1e4f), (int)MathF.Round(p.Y * 1e4f), (int)MathF.Round(p.Z * 1e4f)); if (!place.TryGetValue(key, out int i)) { place[key] = i = up.Count; up.Add(i); } return i; }
            for (int i = 0; i + 2 < corners.Count; i += 3)
            {
                int a = (int)corners[i], b = (int)corners[i + 1], c = (int)corners[i + 2];
                if (!head.Contains(bone[a]) || !head.Contains(bone[b]) || !head.Contains(bone[c])) continue;
                int ra = Root(Corner(at[a]));
                up[Root(Corner(at[b]))] = ra; up[Root(Corner(at[c]))] = Root(ra);
                tris.Add(new(at[a], at[b], at[c], ra, hat));
            }
            for (int i = from; i < tris.Count; i++) tris[i] = tris[i] with { Piece = pieces + Root(tris[i].Piece) };
            pieces += up.Count;
        }
        tris.RemoveAll(t => MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y)) <= neck);
        if (Top(tris, neck) is not { } whole) return null;
        if (tris.Any(t => t.Hat) && Top(tris.Where(t => !t.Hat).ToList(), neck) is { } bare && bare - neck >= Skull * (whole - neck) && bare - neck < (1 - HatRise) * (whole - neck)) return bare;
        return whole;
    }

    /// The height half of the patch reaches where that is highest, once what stands on the head is taken off.
    static float? Top(List<Tri> tris, float neck)
    {
        if (tris.Count == 0) return null;
        float high = tris.Max(t => MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y))) - neck;
        var all = tris.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
        float x0 = all.Min(p => p.X), z0 = all.Min(p => p.Z), wide = MathF.Max(all.Max(p => p.X) - x0, all.Max(p => p.Z) - z0), cell = MathF.Max(high / Cells, wide / 400);
        if (!(cell > 1e-6f)) return null;
        int n = (int)(wide / cell) + 1; var y = new float[n, n]; var whose = new int[n, n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) y[i, j] = float.MinValue;
        foreach (var t in tris)
        {
            var (ab, ac) = (t.B - t.A, t.C - t.A);
            int steps = Math.Clamp((int)MathF.Ceiling(MathF.Max((t.C - t.B).Length(), MathF.Max(ab.Length(), ac.Length())) / (cell * 0.7f)), 1, 600);
            for (int u = 0; u <= steps; u++)
                for (int v = 0; v <= steps - u; v++)
                {
                    var p = t.A + ab * ((float)u / steps) + ac * ((float)v / steps);
                    int i = Math.Clamp((int)((p.X - x0) / cell), 0, n - 1), j = Math.Clamp((int)((p.Z - z0) / cell), 0, n - 1);
                    if (p.Y > y[i, j]) (y[i, j], whose[i, j]) = (p.Y, t.Piece);
                }
        }
        var seen = new Tops(y, whose, n); float? res = null;
        for (int i = 0; i <= Things; i++)
        {
            if (Fit(seen, high, neck, cell) is not { } got) return res;
            res = got.Y;
            if (i == Things || Standing(seen, got.On, Step * (got.Y - neck), neck) is not { } thing) break;
            foreach (var (a, b) in thing.Cells) (y[a, b], whose[a, b]) = (thing.Beside, -1);
        }
        return res;
    }

    /// The patch goes by the head's height, which the patch finds: from the highest corner down until it stays.
    static (float Y, List<(int I, int J)> On)? Fit(Tops seen, float high, float neck, float cell)
    {
        (float Y, List<(int I, int J)> On)? res = null;
        for (int round = 0; round < 8; round++)
        {
            if (Patch(seen, Palm * high / cell) is not { } got || got.Y <= neck) return res;
            res = got;
            if (high - (got.Y - neck) < 0.002f * high) break;
            high = got.Y - neck;
        }
        return res;
    }

    /// What the patch lies on when it stands on the head: the cells reached from there without a step, on the same piece
    /// first (a big lock, a bow), then on any (a hat of several, or one grown into the hair), when their edge stands a step
    /// over what lies beside it nearly all round and most of the head lies beside it (a flat top of hair is the head). With the height beside it where that is high (the head goes on rising under it), which is put in its place. Null: it is the head.
    static (List<(int I, int J)> Cells, float Beside)? Standing(Tops seen, List<(int I, int J)> on, float step, float neck)
    {
        int all = 0; float half = (on.Max(c => seen.Y[c.I, c.J]) + neck) / 2;
        foreach (float y in seen.Y) if (y > half) all++;
        foreach (bool alike in new[] { true, false })
        {
            var done = new HashSet<(int, int)>(); (List<(int I, int J)> Cells, List<float> Steps, List<float> Beside) most = ([], [], []); int hits = 0;
            foreach (var from in on)
            {
                if (!done.Add(from)) continue;
                var cells = new List<(int I, int J)> { from }; var edge = new List<((int I, int J) In, (int I, int J) Out)>(); var steps = new List<float>(); var beside = new List<float>();
                for (int k = 0; k < cells.Count; k++)
                {
                    var (i, j) = cells[k];
                    foreach (var to in new[] { (I: i + 1, J: j), (I: i - 1, J: j), (I: i, J: j + 1), (I: i, J: j - 1) })
                    {
                        bool there = to.I >= 0 && to.J >= 0 && to.I < seen.N && to.J < seen.N && seen.Y[to.I, to.J] > neck;
                        if (there && MathF.Abs(seen.Y[i, j] - seen.Y[to.I, to.J]) < step / 2 && (!alike || seen.Whose[i, j] == seen.Whose[to.I, to.J])) { if (done.Add(to)) cells.Add(to); }
                        else edge.Add(((i, j), there ? to : (-1, -1)));
                    }
                }
                var mine = cells.ToHashSet();
                foreach (var (a, b) in edge)
                    if (b.I < 0) steps.Add(0);
                    else if (!mine.Contains(b)) { steps.Add(seen.Y[a.I, a.J] - seen.Y[b.I, b.J]); beside.Add(seen.Y[b.I, b.J]); }
                int hit = on.Count(mine.Contains);
                if (hit > hits) (hits, most) = (hit, (cells, steps, beside));
            }
            if (most.Beside.Count == 0 || most.Cells.Count > all / 2) continue;
            most.Steps.Sort(); most.Beside.Sort();
            if (most.Steps[most.Steps.Count / 4] >= step / 2 && most.Steps[most.Steps.Count / 2] >= step) return (most.Cells, most.Beside[most.Beside.Count * 3 / 4]);
        }
        return null;
    }

    /// Where half a patch of this radius (cells) reaches highest, and the cells of it that do.
    static (float Y, List<(int I, int J)> On)? Patch(Tops seen, float r)
    {
        var (y, _, n) = seen;
        int reach = (int)r; var disc = new List<(int I, int J)>();
        for (int i = -reach; i <= reach; i++) for (int j = -reach; j <= reach; j++) if (i * i + j * j <= r * r) disc.Add((i, j));
        float best = float.MinValue; (int I, int J) at = default; var ys = new float[disc.Count];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                if (y[i, j] <= best) continue;
                int over = 0;
                for (int k = 0; k < ys.Length; k++) { int a = i + disc[k].I, b = j + disc[k].J; ys[k] = a >= 0 && b >= 0 && a < n && b < n ? y[a, b] : float.MinValue; if (ys[k] > best) over++; }
                if (over <= ys.Length / 2) continue;
                Array.Sort(ys);
                if (ys[ys.Length / 2] > best) (best, at) = (ys[ys.Length / 2], (i, j));
            }
        if (best == float.MinValue) return null;
        return (best, disc.Select(d => (I: at.I + d.I, J: at.J + d.J)).Where(c => c.I >= 0 && c.J >= 0 && c.I < n && c.J < n && y[c.I, c.J] >= best).ToList());
    }
}
