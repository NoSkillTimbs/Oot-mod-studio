using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Fit;

/// The worn gauntlets and boots on an import's own skeleton (an import's gauntlets stretched in game). The game
/// draws an armour model bound bone for bone to the wearer by name (each armour bone takes the wearer bone's place,
/// GameDrawScene): a vertex goes through its armour bone's inverse bind (Link's rest) and then the wearer's bone. Where
/// the import's forearm, wrist and fingers rest elsewhere than Link's, each bone carries its share of the vertex to a
/// different place, so a vertex weighted between the forearm and the wrist (or two finger joints) is pulled apart.
///
/// The fit: each bone's rest map M_b (inverse bind · where the game puts the bone on the wearer; the piece's own helper
/// bones ride their parent as the game draws them) and the piece's bone weights smoothed over the piece (vertices at
/// the same place welded, neighbours by edge, <see cref="SmoothPasses"/> passes), so the change from one joint's map to
/// the next is spread along the piece instead of tearing the faces on the weights' edge (a bone's rest map differs
/// from its neighbour's when the import's forearm is shorter than Link's, or its fingers sit elsewhere). Each vertex
/// goes where the smoothed weights put it, stored as v' = target · inv(Σ w_b M_b) with the piece's own weights w_b, so
/// the game draws it there at rest and bends it with the same weights as before. Measured on an import: the
/// Golden Gauntlets' worst edge stretch 362% -> 81% (mean 3.5% -> 3.1%), the Iron Boots' 119% -> 60%. Nothing moves
/// on a body that rests like Link's.
public static class ArmourRebind
{
    /// Moves smaller than this (m) leave the armour as it is.
    public const float DeadZone = 0.002f;
    /// How many times each vertex's move is averaged with its neighbours'.
    public const int SmoothPasses = 200;
    /// Vertices closer than this (m) are one point for the smoothing.
    public const float WeldM = 0.0005f;

    /// The armour's bytes with its vertices fitted to <paramref name="wearer"/> (see the class notes), or null when no
    /// vertex moves more than <see cref="DeadZone"/> (or the file can't be written that way: why in <paramref name="notes"/>).
    public static byte[]? Fit(byte[] armourPlain, PreviewModel wearer, ICollection<string> notes, out float maxCm)
    {
        maxCm = 0;
        var armour = PreviewModelLoader.Load(armourPlain);
        var moves = Moves(armour, wearer);
        float worst = 0;
        foreach (var (_, to, was) in moves.Values) worst = MathF.Max(worst, Vector3.Distance(to, was));
        maxCm = worst * 100;
        if (worst < DeadZone) return null;
        return Swap.GearSize.MovedCopy(armourPlain, armour, (m, v, was) => moves.TryGetValue((m, v), out var x) ? x.Stored : was, null, null, notes, "gear rebind");
    }

    /// Per (mesh, vertex) of <paramref name="armour"/> that blends bones: its stored position after the fit, and how far
    /// the drawn vertex moves at rest (the drawn place before -> after).
    internal static Dictionary<(int Mesh, int Vertex), (Vector3 Stored, Vector3 To, Vector3 Was)> Moves(PreviewModel armour, PreviewModel wearer)
    {
        // M_b: armour bind space -> where the game puts the bone on the wearer at rest (its own bones the wearer lacks,
        // Ph_Gauntlet_1..3, ride their parent as the game draws them: Preview.GameDraw.BoneBind)
        var world = Preview.GameDraw.BoneBind.World(armour, wearer, wearer.Bones.Select(b => b.BindWorld).ToArray());
        var m = new Matrix4x4[armour.Bones.Count];
        for (int b = 0; b < m.Length; b++) m[b] = armour.Bones[b].InverseBind * world[b];
        var res = new Dictionary<(int, int), (Vector3, Vector3, Vector3)>();
        // every vertex of every mesh in one list; vertices at the same place (seams, parts that touch) welded into one
        // node, so the smoothing below crosses UV seams and the joins between the piece's parts
        var at0 = new int[armour.Meshes.Count]; int total = 0;
        for (int k = 0; k < armour.Meshes.Count; k++) { at0[k] = total; total += armour.Meshes[k].Positions.Length; }
        var node = new int[total]; var cells = new Dictionary<(int, int, int), int>(); int nodes = 0;
        var drawn = new Vector3[total]; var blend = new Matrix4x4[total]; var ok = new bool[total]; var pos = new Vector3[total];
        for (int k = 0; k < armour.Meshes.Count; k++)
        {
            var me = armour.Meshes[k];
            int inf = Math.Max(1, me.Influences);
            for (int v = 0; v < me.Positions.Length; v++)
            {
                int g = at0[k] + v; var p = me.Positions[v]; pos[g] = p;
                var key = ((int)MathF.Round(p.X / WeldM), (int)MathF.Round(p.Y / WeldM), (int)MathF.Round(p.Z / WeldM));
                if (!cells.TryGetValue(key, out node[g])) cells[key] = node[g] = nodes++;
                // where the game draws it at rest (Σ w M), and the blend A it is drawn through
                var sum = new Matrix4x4(); float wsum = 0;
                for (int i = 0; i < inf; i++)
                {
                    int at = v * inf + i;
                    if (at >= me.Weights.Length) break;
                    float w = me.Weights[at]; int b = me.Bones[at];
                    if (w <= 0 || b < 0 || b >= m.Length) continue;
                    sum += m[b] * w; wsum += w;
                }
                if (wsum <= 0) continue;
                blend[g] = sum * (1 / wsum); drawn[g] = Vector3.Transform(p, blend[g]); ok[g] = true;
            }
        }
        // each node's bone weights, smoothed over the piece (neighbours by edge): where two joints carry their parts
        // to different places, the change from one to the other is spread over the piece instead of pulling the faces
        // on the weights' edge apart
        int nbones = m.Length;
        var wt = new float[nodes * nbones]; var cnt = new int[nodes];
        for (int k = 0; k < armour.Meshes.Count; k++)
        {
            var me = armour.Meshes[k];
            int inf = Math.Max(1, me.Influences);
            for (int v = 0; v < me.Positions.Length; v++)
            {
                int g = at0[k] + v;
                if (!ok[g]) continue;
                int q = node[g]; cnt[q]++;
                for (int i = 0; i < inf; i++)
                {
                    int at = v * inf + i;
                    if (at >= me.Weights.Length) break;
                    int b = me.Bones[at];
                    if (me.Weights[at] > 0 && b >= 0 && b < nbones) wt[q * nbones + b] += me.Weights[at];
                }
            }
        }
        for (int q = 0; q < nodes; q++)
        {
            float t = 0;
            for (int b = 0; b < nbones; b++) t += wt[q * nbones + b];
            if (t > 0) for (int b = 0; b < nbones; b++) wt[q * nbones + b] /= t;
        }
        var nb = new HashSet<int>[nodes];
        for (int q = 0; q < nodes; q++) nb[q] = [];
        for (int k = 0; k < armour.Meshes.Count; k++)
        {
            var me = armour.Meshes[k];
            for (int t = 0; t + 2 < me.Indices.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = (int)me.Indices[t + e], b = (int)me.Indices[t + (e + 1) % 3];
                    if (a >= me.Positions.Length || b >= me.Positions.Length) continue;
                    int na = node[at0[k] + a], nbb = node[at0[k] + b];
                    if (na != nbb && cnt[na] > 0 && cnt[nbb] > 0) { nb[na].Add(nbb); nb[nbb].Add(na); }
                }
        }
        var next = new float[wt.Length];
        for (int it = 0; it < SmoothPasses; it++)
        {
            for (int q = 0; q < nodes; q++)
            {
                int o = q * nbones;
                if (nb[q].Count == 0) { Array.Copy(wt, o, next, o, nbones); continue; }
                float f = 0.5f / nb[q].Count;
                for (int b = 0; b < nbones; b++) next[o + b] = wt[o + b] * 0.5f;
                foreach (int u in nb[q]) { int ou = u * nbones; for (int b = 0; b < nbones; b++) next[o + b] += wt[ou + b] * f; }
            }
            (wt, next) = (next, wt);
        }
        // where the smoothed weights put each node (a blend of the bones' rest maps)
        var smooth = new Matrix4x4[nodes];
        for (int q = 0; q < nodes; q++)
        {
            var sum = new Matrix4x4();
            for (int b = 0; b < nbones; b++) if (wt[q * nbones + b] > 1e-6f) sum += m[b] * wt[q * nbones + b];
            smooth[q] = sum;
        }
        for (int k = 0; k < armour.Meshes.Count; k++)
            for (int v = 0; v < armour.Meshes[k].Positions.Length; v++)
            {
                int g = at0[k] + v;
                if (!ok[g] || !Matrix4x4.Invert(blend[g], out var inv)) continue;
                if (cnt[node[g]] == 0) continue;
                var target = Vector3.Transform(pos[g], smooth[node[g]]);
                if (Vector3.Distance(target, drawn[g]) < 1e-5f) continue;
                var stored = Vector3.Transform(target, inv);
                if (!float.IsFinite(stored.X + stored.Y + stored.Z)) continue;
                res[(k, v)] = (stored, target, drawn[g]);
            }
        return res;
    }
}
