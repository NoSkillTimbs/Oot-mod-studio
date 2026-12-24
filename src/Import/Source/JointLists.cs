using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Source;

/// A game's model gives every part a short list of the joints it uses, and its corners count in that list. A converter that
/// took those numbers for the skeleton's own bound the feet to an eye and the sleeve to the other hand. Where the game's
/// file lies beside the model (.tmd2), its lists put each corner back on its joint.
internal static class JointLists
{
    /// What the game's file says: its joints in order, the lists its corners count in, and which part uses which where there is one each.
    public sealed record Lists(IReadOnlyList<string> Joints, IReadOnlyList<int[]> All, IReadOnlyDictionary<string, int[]> Parts);

    public static Lists? Read(string file, IEnumerable<string> bones)
    {
        try { return MaterialLinks.Tmd2Data(file) is { } d ? Parse(d, bones.ToHashSet(StringComparer.Ordinal)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return null; }
    }

    /// <param name="bones">the model's own joints: they tell where the joints' names begin</param>
    internal static Lists? Parse(byte[] d, IReadOnlySet<string> bones)
    {
        int At(int p) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p));
        // the header: the names (the parts', then the joints'), where the lists start, how many there are of each
        int names = At(0x40), parts = At(0x68), spans = At(0xA0), entries = At(0xA4), all = At(0xB4), count = At(0xB0), joints = At(0xB8);
        if (parts is <= 0 or > 4096 || joints is <= 0 or > 4096 || all is <= 0 or > 1 << 20 || names <= 0 || names >= d.Length || spans <= 0 || entries <= 0) return null;
        if (count is <= 0 or > 4096 || spans + count * 8L > d.Length || entries + all * 4L > d.Length) return null;
        var words = new List<string>();
        for (int p = names; p < d.Length && words.Count < parts + joints;)
        {
            int end = Array.IndexOf(d, (byte)0, p); if (end < 0) end = d.Length;
            words.Add(Encoding.UTF8.GetString(d, p, end - p)); p = end + 1;
        }
        // a model of one part doesn't name it: the joints' names come at once
        int Known(int skip) => words.Skip(skip).Take(joints).Count(bones.Contains);
        int before = words.Count >= parts + joints && Known(parts) > Known(0) ? parts : 0; if (words.Count < before + joints) return null;
        var of = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var lists = new List<int[]>();
        for (int i = 0; i < count; i++)
        {
            int size = At(spans + i * 8), first = At(spans + i * 8 + 4); if (size < 0 || first < 0 || first + (long)size > all) return null;
            var list = new int[size]; for (int k = 0; k < size; k++) if ((list[k] = At(entries + (first + k) * 4)) < 0 || list[k] >= joints) return null;
            lists.Add(list); if (count == parts && before > 0) of.TryAdd(words[i], list);
        }
        return new(words.GetRange(before, joints), lists, of);
    }

    /// Puts the corners back on their joints, where that brings the skin nearer to them. Returns how many parts were wrong.
    public static int Apply(SourceModel m, Lists lists)
    {
        const int K = MeshData.MaxInfluences; int wrong = 0;
        var own = new Dictionary<string, int>(StringComparer.Ordinal); for (int i = 0; i < m.Bones.Count; i++) own.TryAdd(m.Bones[i].Name, i);
        var number = new int[m.Bones.Count]; Array.Fill(number, -1); for (int i = 0; i < lists.Joints.Count; i++) if (own.TryGetValue(lists.Joints[i], out int b) && number[b] < 0) number[b] = i;
        var turned = new List<(MeshData Mesh, int[] Bones)>(); double before = 0, after = 0;
        foreach (var x in m.Meshes)
        {
            string name = m.ObjectOf(x.Name); IReadOnlyList<int[]> may = lists.Parts.TryGetValue(name, out var its) || lists.Parts.TryGetValue(Regex.Replace(name, @"_\d+$", ""), out its) ? [its] : lists.All;
            var to = (int[])x.BoneIndices.Clone(); bool any = false;
            // a converter lays parts of several lists together in one mesh: each connected piece has its own
            foreach (var piece in may.Count > 1 ? Pieces(x) : [Enumerable.Range(0, x.VertexCount).ToArray()])
            {
                // where the file doesn't say whose list it is: the one that brings the skin nearest to its joints
                (int[] List, double Was, double Now)? best = null;
                foreach (var list in may) if (Through(x, piece, list) is { } t && (best == null || t.Now < best.Value.Now)) best = (list, t.Was, t.Now);
                if (best is not { } b) continue;
                before += b.Was; after += b.Now; any = true;
                foreach (int v in piece) for (int i = v * K; i < v * K + K; i++) if (x.Weights[i] > 0) to[i] = own[lists.Joints[b.List[number[x.BoneIndices[i]]]]];
            }
            if (any) turned.Add((x, to));
        }
        (double Was, double Now)? Through(MeshData x, int[] piece, int[] list)
        {
            double was = 0, now = 0;
            foreach (int v in piece)
                for (int i = v * K; i < v * K + K; i++)
                {
                    if (!(x.Weights[i] > 0)) continue;
                    int b = x.BoneIndices[i], n = b >= 0 && b < number.Length ? number[b] : -1;
                    if (n < 0 || n >= list.Length || !own.TryGetValue(lists.Joints[list[n]], out int o)) return null;
                    was += x.Weights[i] * Vector3.Distance(x.Positions[v], m.Bones[b].BindWorld.Translation); now += x.Weights[i] * Vector3.Distance(x.Positions[v], m.Bones[o].BindWorld.Translation);
                }
            return (was, now);
        }
        // read right already: its corners would only go astray
        if (turned.Count == 0 || !(after < 0.75 * before)) return 0;
        foreach (var (x, to) in turned) { if (!x.BoneIndices.Where((b, i) => x.Weights[i] > 0 && b != to[i]).Any()) continue; x.BoneIndices = to; wrong++; }
        return wrong;
    }

    /// The corners of a mesh by connected piece.
    static List<int[]> Pieces(MeshData x)
    {
        var up = Enumerable.Range(0, x.VertexCount).ToArray();
        int Top(int v) { while (up[v] != v) v = up[v] = up[up[v]]; return v; }
        for (int i = 0; i + 2 < x.Indices.Length; i += 3) { int a = Top((int)x.Indices[i]); up[Top((int)x.Indices[i + 1])] = a; up[Top((int)x.Indices[i + 2])] = Top(a); }
        return [.. Enumerable.Range(0, up.Length).GroupBy(Top).Select(g => g.ToArray())];
    }
}
