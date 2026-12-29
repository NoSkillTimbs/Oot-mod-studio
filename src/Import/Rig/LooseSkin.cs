using System.Numerics;

namespace OotModStudio.Import.Rig;

/// The bones of a mesh without any, on a skeleton it has no joints for: each corner by itself went to its nearest bone, and
/// a boot torn between shin, ankle and the other foot. A stiff piece follows one bone whole; a piece too long for that is
/// given out softly along its own surface.
static class LooseSkin
{
    /// Up to this much of the model's height a piece is stiff: a boot, a hand, a helmet.
    const float Stiff = 0.35f;
    const int Rounds = 30;

    /// <param name="nearest">the bone of each corner by itself</param> <param name="tall">the model's height</param>
    public static List<(int Bone, float Weight)>[] Of(MeshData m, int[] nearest, float tall)
    {
        int n = m.VertexCount; var r = new List<(int, float)>[n]; var spot = new Dictionary<Vector3, int>(); var at = new int[n];
        for (int v = 0; v < n; v++) at[v] = spot.TryGetValue(m.Positions[v], out int s) ? s : spot[m.Positions[v]] = spot.Count;   // texture seams split a corner
        var next = Enumerable.Range(0, spot.Count).Select(_ => new HashSet<int>()).ToArray();
        for (int t = 0; t + 2 < m.Indices.Length; t += 3) for (int c = 0; c < 3; c++) { int a = at[m.Indices[t + c]], b = at[m.Indices[t + (c + 1) % 3]]; if (a != b) { next[a].Add(b); next[b].Add(a); } }
        var p = new Vector3[spot.Count]; foreach (var (q, s) in spot) p[s] = q;
        var bone = new int[spot.Count]; for (int v = n - 1; v >= 0; v--) bone[at[v]] = nearest[v];
        var given = new List<(int, float)>[spot.Count];
        for (int s = 0; s < given.Length; s++) if (given[s] == null) Give(Piece(s, next), p, bone, next, Stiff * tall, given);
        for (int v = 0; v < n; v++) r[v] = given[at[v]];
        return r;
    }

    static List<int> Piece(int from, HashSet<int>[] next)
    {
        var l = new List<int> { from }; var seen = new HashSet<int> { from };
        for (int i = 0; i < l.Count; i++) foreach (int j in next[l[i]]) if (seen.Add(j)) l.Add(j);
        return l;
    }

    static void Give(List<int> piece, Vector3[] p, int[] bone, HashSet<int>[] next, float stiff, List<(int, float)>[] given)
    {
        var size = piece.Select(s => p[s]).Aggregate(Vector3.Max) - piece.Select(s => p[s]).Aggregate(Vector3.Min);
        if (size.Length() < stiff) { int one = piece.GroupBy(s => bone[s]).MaxBy(g => g.Count())!.Key; foreach (int s in piece) given[s] = [(one, 1)]; return; }
        var w = piece.ToDictionary(s => s, s => new Dictionary<int, float> { [bone[s]] = 1 });
        for (int round = 0; round < Rounds; round++)
        {
            var then = new Dictionary<int, Dictionary<int, float>>();
            foreach (int s in piece)
            {
                var sum = w[s].ToDictionary(x => x.Key, x => x.Value * 0.5f); float part = next[s].Count == 0 ? 0 : 0.5f / next[s].Count;
                if (part == 0) { then[s] = w[s]; continue; }
                foreach (int o in next[s]) foreach (var (b, x) in w[o]) sum[b] = sum.GetValueOrDefault(b) + x * part;
                then[s] = sum;
            }
            w = then;
        }
        foreach (int s in piece) { var top = w[s].OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(4).ToList(); float all = top.Sum(x => x.Value); given[s] = [.. top.Select(x => (x.Key, x.Value / all))]; }
    }
}
