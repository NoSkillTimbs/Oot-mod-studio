using System.Diagnostics;
using System.Numerics;

namespace OotModStudio.Import.Mesh;

public enum BorderMode { Auto, Lock, Simplify }

/// How ReduceModel splits the target between meshes.
public enum Distribution
{
    /// Every mesh keeps the same fraction (the source's density split between face, hair, clothes is kept).
    Proportional,
    /// One global error order: triangles go where the shape needs them (flat cloth loses more, curved parts keep more).
    ErrorDriven,
    /// Error-driven, but no mesh drops below 3/4 of its proportional share (default, BalancedFloor): over-dense meshes give up the
    /// most, meshes already at game density (vanilla hair kept in a custom body) and small parts are not crushed.
    Balanced,
}

public sealed class ReduceOptions
{
    public ReduceOptions With(Action<ReduceOptions> change) { var c = (ReduceOptions)MemberwiseClone(); change(c); return c; }

    /// Open-border vertices (necklines, sleeves, hems, the mouth and eye openings, hair-card outlines) are never moved.
    /// Auto (default): borders are locked (no vertex removed) on ordinary surfaces, and simplified along the border on
    /// card-like pieces (connected parts where at least 40% of the vertices lie on a border: hair cards, lashes, frills),
    /// which otherwise could hardly be reduced. Simplify: every border may lose vertices along itself (the outline gets
    /// coarser; the vertices that stay never move). Lock: no border vertex is ever removed.
    /// Edges where two meshes of one model meet (head and body at the neck) are seams in ReduceModel / BuildModelLods,
    /// not borders, so they stay closed.
    public BorderMode Borders { get; set; } = BorderMode.Auto;
    /// ReduceModel / BuildModelLods: how the target is split between meshes.
    public Distribution Distribution { get; set; } = Distribution.Balanced;
    /// ReduceModel / BuildModelLods: the triangles every mesh keeps at least (or all it has), at every level and even when
    /// the shares above can't be held. A small part beside a body that hardly reduces was collapsed to nothing.
    public int LeastPerMesh { get; set; } = 8;
    /// Balanced: the fraction of its proportional share no mesh goes below.
    public float BalancedFloor { get; set; } = 0.75f;
    /// Auto mode: the border-vertex fraction from which a connected part counts as card-like.
    public float CardBorderFraction { get; set; } = 0.4f;
    /// UV / hard-normal seams (vertices split by attributes) collapse only along the seam, both sides at once.
    /// Off: seam vertices are locked entirely (safest, reduces less).
    public bool CollapseAlongSeams { get; set; } = true;
    /// How strongly a change of skin weights is penalised (keeps joints dense so they still bend well). 0 = geometry only.
    public float SkinWeight { get; set; } = 1f;
    /// How much of that counts at a vertex in the near level; null = all of it, everywhere. In the distant levels it always does: their
    /// triangles are long enough that a knee under them would come through.
    public Func<MeshData, int, float>? Bends { get; set; }
    /// How much more an error counts at a vertex, and how strongly a turn of the surface's own direction is penalised there
    /// (keeps the rims of nostrils and lips dense, which lie too close together for the distance alone to tell them apart).
    /// Asked with the vertex and the index of the mesh it came from; (1, 0) = as it is, null = everywhere.
    /// Beside a skin, each of a few hundred lash cards is a small part of its own and keeps its triangles before the skin does.
    public Func<MeshData, int, int, (float Counts, float Turn)>? Rims { get; set; }
    /// The ceiling (<see cref="MaxError"/>) is on what counts more too: a face's rims stop there first.
    internal bool RimsHold { get; set; }
    /// Triangles the parts with such rims keep above their share, together: held rims would take theirs from the neck.
    internal int RimsSpare { get; set; }
    /// Enough at this many triangles; the shares stay those of the count asked for.
    internal int StopAt { get; set; }
    /// How far one collapse may slide the picture, as a share of the figure (0 = as it likes): what is taken for the rims comes
    /// from the plain skin around them, where a far slide shows another part of the picture (a mouth on the neck).
    internal float PictureSlide { get; set; }
    /// Distant levels may have a few more triangles for the rims (<see cref="MeshReducer.RimsMore"/>); off to compare.
    internal bool RimsMayGrow { get; set; } = true;
    /// Weight of the constraint planes that keep seams and borders straight.
    public float SeamWeight { get; set; } = 4f;
    /// Stop early when the next collapse would move the surface by more than this fraction of the bounding-box diagonal.
    public float MaxError { get; set; } = float.MaxValue;
    /// The size MaxError is a share of, 0 = the bounding-box diagonal of what is reduced. A figure's hair, body and face
    /// details are reduced apart: each is given the whole figure's, so that one ceiling means the same distance for all.
    public float FigureSize { get; set; }
    /// ReduceModel / BuildModelLods: the shares above hold to the end. Off, they are dropped when nothing over its share can go
    /// any more, and the target is met whatever it costs: parts that can't be thinned (seams, strands) then made the one that
    /// can pay for all of them, and an arm, the legs and the face collapsed a few metres away. On, the level stops there.
    public bool KeepShares { get; set; }
    /// BuildModelLods, distant levels only: how much more an error counts at a vertex (1 = as it is), e.g. on a face.
    public Func<MeshData, int, float>? Importance { get; set; }
    /// BuildModelLods, level 0 only: the triangles of the head, by index. They keep <see cref="HeadTriangles"/> (or all they
    /// have) and the target is met by the others: reduced with the clothes, a face lost its mouth, nose and chin. They are
    /// told apart by triangle and nothing is cut, so a figure of one mesh stays closed at the neck.
    public Func<MeshData, int, bool>? Head { get; set; }
    public int HeadTriangles { get; set; }
    /// Triangles that stay as they are: no collapse touches one.
    internal Func<MeshData, int, bool>? Kept { get; set; }
    /// Weld tolerance as a fraction of the bounding-box diagonal (identical vertices are merged before reducing).
    public float WeldEpsilon { get; set; } = 1e-6f;
    /// How much small separate parts (eyes, lashes, teeth, jewellery) are protected. Collapse errors are scaled by
    /// (model size / part size)^bias, capped at 50: 0 = one absolute error for everything (small parts vanish first),
    /// 2 = roughly the same share everywhere. 1 is a balance.
    public float SmallPartBias { get; set; } = 1f;
    /// Reject collapses that turn a neighbouring triangle by more than ~78 degrees (cos 0.2).
    public float FlipThreshold { get; set; } = 0.2f;
}

public sealed record ReduceStats(int InputTriangles, int WeldedTriangles, int InputVertices, int WeldedVertices, int OutputTriangles, int OutputVertices,
    int Passes, float Error, int LockedVertices, int SeamVertices, int BorderVertices, TimeSpan Time)
{
    public override string ToString() =>
        $"{InputTriangles:N0} -> {OutputTriangles:N0} tris ({WeldedTriangles:N0} after weld), {InputVertices:N0} -> {OutputVertices:N0} verts, " +
        $"{Passes} passes, max error {Error:E2} of size, {LockedVertices:N0} locked / {SeamVertices:N0} seam / {BorderVertices:N0} border, {Time.TotalMilliseconds:F0} ms";
}

/// Quadric-error-metric simplifier (Garland-Heckbert quadrics, half-edge collapses in parallel-safe passes the way
/// meshoptimizer does it; own C# implementation). Half-edge collapses never invent vertices: every output vertex is an
/// input vertex with its original position, normal, UVs and skin weights, so skinning stays exactly as authored and the
/// LOD chain can be expressed as subsets of LOD0's vertices.
///
/// Topology rules (per position, after welding):
///   manifold      one attribute set, every edge shared by two triangles: may collapse onto any neighbour.
///   seam          two attribute sets (UV / hard-normal split, or two meshes meeting) on a simple seam line: collapses
///                 only along the seam, both sides at once, so the seam stays closed.
///   border        open edge (neckline, sleeve): collapses only along the border onto a border vertex (never moves), or locked.
///   locked        seam corners, seam ends, non-manifold edges, more than two attribute sets: never touched.
/// Double-sided geometry (back faces sharing positions) is kept as separate sheets by splitting topology on opposite normals.
/// Every collapse is costed with the quadric error plus a skin-weight change penalty and rejected if it flips a triangle.
public static class MeshReducer
{
    const byte Manifold = 0, Border = 1, Seam = 2, Locked = 3;
    const float SliverQuality = 0.05f / 3.4641f;   // |cross| = 2·area, so this is quality 0.1 in 4√3·area/Σe² terms
    static readonly bool Debug = Environment.GetEnvironmentVariable("OOT_REDUCE_DEBUG") == "1";

    /// Reduces one mesh to about <paramref name="targetTriangles"/> (welds duplicates and drops degenerate triangles first).
    public static MeshData Reduce(MeshData m, int targetTriangles, ReduceOptions? o = null, IProgress<double>? p = null) =>
        Reduce(m, targetTriangles, o, p, out _);

    public static MeshData Reduce(MeshData m, int targetTriangles, ReduceOptions? o, IProgress<double>? p, out ReduceStats stats)
    {
        var (mesh, _) = ReduceTracked(m, null, targetTriangles, o ?? new ReduceOptions(), p, out stats);
        return mesh;
    }

    public static List<MeshData> ReduceModel(IReadOnlyList<MeshData> meshes, int targetTriangles, ReduceOptions? o, IProgress<double>? p, out ReduceStats stats)
    {
        var all = Concat(meshes.ToList(), out var firsts);
        var group = GroupOf(meshes, firsts);
        var (red, src) = ReduceTracked(all, group, targetTriangles, o ?? new ReduceOptions(), p, out stats);
        return SplitGroups(red, src.Select(s => group[s]).ToArray(), meshes, out _);
    }

    /// How many more triangles a distant level may have for the rims of a face (<see cref="ReduceOptions.Rims"/>).
    internal const float RimsMore = 0.06f;
    /// <see cref="ReduceOptions.PictureSlide"/> of a level made for its rims, before it is widened: about 4 mm on a person.
    internal const float PictureSlide = 0.002f;

    /// Welds identical vertices (position, normal, UVs, colours, weights within tolerance) and removes degenerate and duplicate triangles.
    public static MeshData Clean(MeshData m, float weldEpsilon = 1e-6f) => Weld(m, null, weldEpsilon, out _);

    /// LOD chains for a whole model, reduced together per level (see <c>ReduceModel</c>).
    /// LOD0 is reduced from the source; each further LOD from the previous one.
    public static List<LodMesh> BuildModelLods(IReadOnlyList<MeshData> meshes, int lod0Triangles, IReadOnlyList<float> ratios, ReduceOptions? o = null, IProgress<double>? p = null, bool sharedVertices = false)
    {
        o ??= new ReduceOptions();
        int n = Math.Max(1, ratios.Count);
        IProgress<double>? Part(double from, double to) => p == null ? null : new SyncProgressD(x => p.Report(from + (to - from) * x));
        var all = Concat(meshes.ToList(), out var firsts);
        var group0 = GroupOf(meshes, firsts);
        var near = o.With(b => b.Importance = null);
        var (start, startGroup, startSrc) = (all, group0, (int[]?)null);
        if (o.Head is { } head && o.HeadTriangles > 0 && lod0Triangles < all.TriangleCount)
        {
            // a head over its own number comes down to it first, with the rest untouched; then the rest, with the head untouched
            int on = 0; for (int t = 0; t < all.TriangleCount; t++) if (head(all, t)) on++;
            if (on > o.HeadTriangles)
            {
                (start, startSrc) = ReduceTracked(all, group0, all.TriangleCount - on + o.HeadTriangles, near.With(b => b.Kept = (m, t) => !head(m, t)), null, out _);
                startGroup = startSrc.Select(s => group0[s]).ToArray();
            }
            near = near.With(b => b.Kept = head);
        }
        var (lod0, src0) = ReduceTracked(start, startGroup, lod0Triangles, near, Part(0, n == 1 ? 1 : 0.7), out _);
        if (startSrc != null) src0 = src0.Select(s => startSrc[s]).ToArray();
        var g0 = src0.Select(s => group0[s]).ToArray();
        // levels in combined space: mesh, group per vertex, index of the same vertex in combined LOD0
        var levels = new List<(MeshData Mesh, int[] Group, int[] ToLod0)> { (lod0, g0, Enumerable.Range(0, lod0.VertexCount).ToArray()) };
        // Distant LODs: open borders may be simplified along themselves too (a neckline a few pixels tall doesn't need
        // every vertex), otherwise long locked borders stop the chain well above the vanilla LOD sizes. Every part keeps
        // its share and the surface moves no further than a ceiling: a level that can't be had for that has more triangles.
        var far = o.With(b => { if (o.Borders == BorderMode.Auto) b.Borders = BorderMode.Simplify; b.KeepShares = true; b.Bends = null; });
        // what each mesh has at level 0: the shares are of that, or a mesh would lose a quarter more at every level
        var whole = new int[meshes.Count];
        for (int t = 0; t < lod0.TriangleCount; t++) whole[g0[lod0.Indices[t * 3]]]++;
        (MeshData Mesh, int[] Group, int[] ToLod0) Further((MeshData Mesh, int[] Group, int[] ToLod0) from, int target, int i, bool hold, int spare, IProgress<double>? step, float wide = 1, int stop = 0)
        {
            var (lod, src) = ReduceTracked(from.Mesh, from.Group, target, far.With(b => { b.MaxError = Math.Min(o.MaxError, wide * Budget.SurfaceCeiling(i, ratios[i])); b.RimsHold = hold; b.RimsSpare = spare; b.StopAt = stop; b.PictureSlide = stop > 0 ? PictureSlide * wide * wide : 0; }), step, out _, far.KeepShares ? whole : null);
            return (lod, src.Select(s => from.Group[s]).ToArray(), src.Select(s => from.ToLod0[s]).ToArray());
        }
        for (int i = 1; i < n; i++)
        {
            var prev = levels[^1];
            int target = Math.Max(4, (int)(lod0.TriangleCount * ratios[i]));
            if (target >= prev.Mesh.TriangleCount) { levels.Add(prev); continue; }
            levels.Add(Further(prev, target, i, false, 0, Part(0.7 + 0.3 * (i - 1) / (n - 1), 0.7 + 0.3 * i / (n - 1))));
        }
        // A face's lips and nostrils are finer than the ceiling allows for: where it stops a level, their rims stop first, for at most
        // RimsMore more triangles than the level has without that; past it, the rest is taken as before.
        if (o.Rims != null && o.RimsMayGrow)
        {
            var plain = levels.ToArray();
            for (int i = 1; i < n; i++)
            {
                var from = levels[i - 1]; int most = Math.Min((int)(plain[i].Mesh.TriangleCount * (1 + (double)RimsMore)), from.Mesh.TriangleCount), target = Math.Max(4, (int)(lod0.TriangleCount * ratios[i]));
                if (ReferenceEquals(plain[i].Mesh, plain[i - 1].Mesh)) { levels[i] = from.Mesh.TriangleCount <= most ? from : plain[i]; continue; }
                int spare = Math.Max(0, most - plain[i].Mesh.TriangleCount);
                var held = Further(from, plain[i].Mesh.TriangleCount <= target * 1.01 ? Math.Max(target, most) : target, i, true, spare, null, 1, 1);
                // still too many: the rims give what is over. Where that isn't enough, the limits widen step by step, and last the
                // parts' shares shrink towards those the level has without this
                float wide = 1; int shares = most;
                for (int k = 0; k < 40 && held.Mesh.TriangleCount > most; k++)
                {
                    int was = held.Mesh.TriangleCount; spare = Math.Max(0, spare - (was - most));
                    held = Further(held, shares, i, false, spare, null, wide, most);
                    if ((was - held.Mesh.TriangleCount) * 4 <= was - most) { if (spare > 0) spare = 0; else if (wide < 1.7f) wide *= 1.2f; else shares = Math.Max(target, (int)(shares * .9f)); }
                }
                levels[i] = held.Mesh.TriangleCount <= most ? held : plain[i];
            }
        }
        // per mesh: LOD0 piece (with its combined -> local map), then each level's piece
        var lod0Parts = SplitGroups(lod0, g0, meshes, out var lod0Local);
        // each mesh's pieces only read the levels: the meshes are done in parallel, kept in their order
        var built = new LodMesh[meshes.Count];
        Parallel.For(0, meshes.Count, mi =>
        {
            var pieces = new List<MeshData>();
            var piecesToLod0 = new List<int[]>();
            foreach (var lv in levels)
            {
                var parts = SplitGroups(lv.Mesh, lv.Group, meshes, out var local, only: mi);
                pieces.Add(parts[mi]);
                var inv = new int[parts[mi].VertexCount];
                for (int v = 0; v < lv.Mesh.VertexCount; v++) if (lv.Group[v] == mi && local[v] >= 0) inv[local[v]] = lod0Local[lv.ToLod0[v]];
                piecesToLod0.Add(inv);
            }
            LodMesh lm;
            if (sharedVertices)
            {
                lm = new LodMesh { Mesh = lod0Parts[mi] };
                for (int k = 0; k < pieces.Count; k++) lm.Lods.Add(pieces[k].Indices.Select(x => (uint)piecesToLod0[k][x]).ToArray());
                lm.Ranges.Add((0, lod0Parts[mi].VertexCount));
            }
            else
            {
                var cat = Concat(pieces, out var f);
                lm = new LodMesh { Mesh = cat };
                for (int k = 0; k < pieces.Count; k++)
                {
                    uint b = (uint)f[k];
                    lm.Lods.Add(pieces[k].Indices.Select(x => x + b).ToArray());
                    lm.Ranges.Add((f[k], pieces[k].VertexCount));
                }
            }
            lm.Mesh.Name = meshes[mi].Name; lm.Mesh.Material = meshes[mi].Material;
            built[mi] = lm;
        });
        p?.Report(1);
        return [.. built];
    }

    static int[] GroupOf(IReadOnlyList<MeshData> meshes, int[] firsts)
    {
        var g = new int[meshes.Sum(m => m.VertexCount)];
        for (int i = 0; i < meshes.Count; i++) Array.Fill(g, i, firsts[i], meshes[i].VertexCount);
        return g;
    }

    /// Splits a combined mesh back into the original meshes by vertex group. local[v] = index of combined vertex v in its piece.
    static List<MeshData> SplitGroups(MeshData m, int[] group, IReadOnlyList<MeshData> originals, out int[] local, int only = -1)
    {
        int n = originals.Count;
        local = new int[m.VertexCount]; Array.Fill(local, -1);
        var verts = new List<int>[n]; var idx = new List<uint>[n];
        for (int i = 0; i < n; i++) { verts[i] = []; idx[i] = []; }
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int g = group[m.Indices[t * 3]];
            if (only >= 0 && g != only) continue;
            for (int k = 0; k < 3; k++)
            {
                int v = (int)m.Indices[t * 3 + k];
                if (local[v] < 0) { local[v] = verts[g].Count; verts[g].Add(v); }
                idx[g].Add((uint)local[v]);
            }
        }
        var res = new List<MeshData>(n);
        for (int i = 0; i < n; i++)
        {
            var part = only >= 0 && i != only ? new MeshData { Name = originals[i].Name } : Subset(m, verts[i].ToArray(), idx[i].ToArray());
            part.Name = originals[i].Name; part.Material = originals[i].Material;
            // a part keeps only the optional data it really had: the placeholder values used while the parts were
            // merged for reduction are dropped again
            var o = originals[i];
            if (o.Uv1 == null) { part.Uv1 = null; part.Origins.Remove("_u1"); } else if (o.Origins.TryGetValue("_u1", out var ou)) part.Origins["_u1"] = ou;
            if (o.Colors == null) { part.Colors = null; part.Origins.Remove("_c0"); } else if (o.Origins.TryGetValue("_c0", out var oc)) part.Origins["_c0"] = oc;
            foreach (var k in part.Extra.Keys.ToList())
                if (!o.Extra.ContainsKey(k)) { part.Extra.Remove(k); part.Origins.Remove(k); }
                else if (o.Origins.TryGetValue(k, out var ox)) part.Origins[k] = ox;
            res.Add(part);
        }
        return res;
    }

    /// Splits a mesh into pieces of at most <paramref name="maxVertices"/> vertices (65,535 for 16-bit indices), keeping
    /// triangles in order. Vertices on the cut are duplicated.
    public static List<MeshData> Split(MeshData m, int maxVertices = 65535)
    {
        if (m.VertexCount <= maxVertices) return [m];
        var parts = new List<MeshData>();
        var map = new Dictionary<uint, int>();
        var tris = new List<uint>();
        var order = new List<int>();
        void Flush()
        {
            if (tris.Count == 0) return;
            var part = Subset(m, order.ToArray(), tris.Select(x => (uint)map[x]).ToArray());
            part.Name = $"{m.Name}_{parts.Count}";
            parts.Add(part);
            map.Clear(); tris.Clear(); order.Clear();
        }
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int add = 0;
            for (int k = 0; k < 3; k++) if (!map.ContainsKey(m.Indices[t * 3 + k])) add++;
            if (order.Count + add > maxVertices) Flush();
            for (int k = 0; k < 3; k++)
            {
                uint v = m.Indices[t * 3 + k];
                if (!map.ContainsKey(v)) { map[v] = order.Count; order.Add((int)v); }
                tris.Add(v);
            }
        }
        Flush();
        return parts;
    }

    // ------------------------------------------------------------------------------------------------ core

    /// Reduces and returns, per output vertex, the index of the input vertex it is (output vertices are always input vertices).
    /// <paramref name="whole"/>: the triangles per mesh the shares are measured on, null = those of the input.
    internal static (MeshData Mesh, int[] SourceVertex) ReduceTracked(MeshData input, int[]? group, int targetTriangles, ReduceOptions o, IProgress<double>? progress, out ReduceStats stats, int[]? whole = null)
    {
        var sw = Stopwatch.StartNew();
        var m = Weld(input, group, o.WeldEpsilon, out int[] weldSource);
        if (Debug) Console.Error.WriteLine($"    weld {sw.ElapsedMilliseconds} ms");
        int nv = m.VertexCount;
        var P = m.Positions;
        int[] ib = m.Indices.Select(x => (int)x).ToArray();
        int triCount = ib.Length / 3;
        targetTriangles = Math.Max(1, targetTriangles);
        int startTris = triCount;

        var (min, max) = Bounds(P);
        float diag = Math.Max(1e-12f, Vector3.Distance(min, max));
        double slide = Math.Pow(o.PictureSlide * (o.FigureSize > 0 ? o.FigureSize : diag), 2);
        double maxErr = o.MaxError >= float.MaxValue / 2 ? double.MaxValue : (double)o.MaxError * o.MaxError * (o.FigureSize > 0 ? o.FigureSize * o.FigureSize : diag * diag);

        // ---- topology: position reps (split on opposite normals so double-sided sheets stay separate), wedge rings, kinds
        int[] remap = PositionRemap(m, diag * Math.Max(o.WeldEpsilon, 1e-7f));
        int[] wedge = new int[nv];
        {
            var last = new int[nv]; Array.Fill(last, -1);
            for (int v = 0; v < nv; v++) wedge[v] = v;
            for (int v = 0; v < nv; v++)
            {
                int r = remap[v];
                if (r == v) continue;
                // insert v into r's ring right after r
                wedge[v] = wedge[r]; wedge[r] = v;
            }
        }
        if (Debug) Console.Error.WriteLine($"    remap {sw.ElapsedMilliseconds} ms");
        var kind = Classify(ib, remap, wedge, nv, o, out int nLocked, out int nSeam, out int nBorder);
        if (Debug) Console.Error.WriteLine($"    classify {sw.ElapsedMilliseconds} ms");

        // ---- quadrics (per position rep), normalised by accumulated weight at evaluation
        var Q = new Quadric[nv];
        for (int t = 0; t < triCount; t++)
        {
            int a = ib[t * 3], b = ib[t * 3 + 1], c = ib[t * 3 + 2];
            var q = Quadric.FromTriangle(P[a], P[b], P[c]);
            Q[remap[a]].Add(q); Q[remap[b]].Add(q); Q[remap[c]].Add(q);
        }
        AddEdgeConstraints(ib, remap, kind, P, Q, o.SeamWeight);

        // per-vertex error multiplier from the size of its connected part (a tiara, an eyelash card, the teeth)
        float[]? gmul = null;
        if (o.SmallPartBias != 0)
        {
            var uf = new int[nv];
            for (int v = 0; v < nv; v++) uf[v] = v;
            int Find(int x) { while (uf[x] != x) { uf[x] = uf[uf[x]]; x = uf[x]; } return x; }
            for (int t = 0; t < triCount; t++)
            {
                int ra = Find(remap[ib[t * 3]]), rb = Find(remap[ib[t * 3 + 1]]);
                if (ra != rb) uf[rb] = ra;
                int rc = Find(remap[ib[t * 3 + 2]]); ra = Find(ra);
                if (ra != rc) uf[rc] = ra;
            }
            var gmin = new Vector3[nv]; var gmax = new Vector3[nv];
            Array.Fill(gmin, new Vector3(float.MaxValue)); Array.Fill(gmax, new Vector3(float.MinValue));
            var comp = new int[nv];
            for (int v = 0; v < nv; v++) { int g = comp[v] = Find(remap[v]); gmin[g] = Vector3.Min(gmin[g], P[v]); gmax[g] = Vector3.Max(gmax[g], P[v]); }
            gmul = new float[nv];
            for (int v = 0; v < nv; v++)
            {
                int g = comp[v];
                gmul[v] = MathF.Min(50f, MathF.Pow(diag / Math.Max(Vector3.Distance(gmin[g], gmax[g]), diag * 1e-4f), o.SmallPartBias));
            }
        }
        float[]? counts = null;
        if (o.Importance is { } importance) { counts = new float[nv]; for (int v = 0; v < nv; v++) counts[v] = importance(m, v); }
        bool skinned = m.Weights.Length == nv * MeshData.MaxInfluences && m.BoneIndices.Length == nv * MeshData.MaxInfluences;
        (float Counts, float Turn)[]? rims = null;
        if (o.Rims is { } rim && m.Normals.Length == nv) { rims = new (float, float)[nv]; for (int v = 0; v < nv; v++) rims[v] = rim(m, v, group == null ? 0 : group[weldSource[v]]); }
        var collapse = new int[nv];
        for (int v = 0; v < nv; v++) collapse[v] = v;
        var locked = new bool[nv];
        float worst = 0;
        int passes = 0;

        var adjOffset = new int[nv + 1];
        var adjTris = new int[ib.Length];
        var candV = new List<int>(); var candT = new List<int>(); var candE = new List<float>();

        // the triangles that stay: their corners don't move, nor anything else at the same place (the other side of a seam)
        bool[]? still = null, keptTri = null;
        if (o.Kept is { } kept)
        {
            still = new bool[nv]; keptTri = new bool[triCount];
            for (int t = 0; t < triCount; t++)
                if (keptTri[t] = kept(m, t)) still[remap[ib[t * 3]]] = still[remap[ib[t * 3 + 1]]] = still[remap[ib[t * 3 + 2]]] = true;
        }

        // ReduceModel: per-mesh floors (Proportional: the full share, Balanced: half of it). A mesh at its floor is left
        // alone; when nothing else can be collapsed (floors reached, or locked) the floors are dropped, unless KeepShares.
        int[]? gW = null; int[] quota = [], trisNow = [], removedG = [];
        bool quotas = group != null && o.Distribution != Distribution.ErrorDriven;
        double share = o.Distribution == Distribution.Proportional ? 1.0 : o.BalancedFloor;
        if (quotas)
        {
            gW = new int[nv];
            for (int v = 0; v < nv; v++) gW[v] = group![weldSource[v]];
            int ng = gW.Length == 0 ? 0 : gW.Max() + 1;
            quota = new int[ng]; trisNow = new int[ng]; removedG = new int[ng];
            if (whole != null) Array.Copy(whole, quota, ng); else for (int t = 0; t < triCount; t++) quota[gW[ib[t * 3]]]++;
            int of = whole?.Sum() ?? startTris;
            // triangles that stay are nobody's to give: the shares are of the others, and of what the target leaves for them
            var fix = new int[ng];
            if (keptTri != null) for (int t = 0; t < triCount; t++) if (keptTri[t]) fix[gW[ib[t * 3]]]++;
            int fixAll = fix.Sum();
            for (int g = 0; g < ng; g++) quota[g] = Math.Max(1, fix[g] + (int)Math.Round(share * (quota[g] - fix[g]) * Math.Max(0, targetTriangles - fixAll) / Math.Max(1, of - fixAll)));
            if (rims != null && o.RimsSpare > 0)
            {
                var on = new long[ng]; for (int v = 0; v < nv; v++) if (rims[v].Counts > 1) on[gW[v]]++;
                for (int g = 0; g < ng; g++) quota[g] += (int)(o.RimsSpare * on[g] / Math.Max(1, on.Sum()));
            }
        }

        targetTriangles = Math.Max(targetTriangles, o.StopAt);

        // the least every mesh keeps, floors or not: counted exactly, triangle by triangle, since a seam between two meshes
        // takes from both
        var left = new int[group == null || nv == 0 ? 0 : weldSource.Max(s => group[s]) + 1];
        for (int t = 0; t < triCount && left.Length > 0; t++) left[group![weldSource[ib[t * 3]]]]++;
        var taken = new int[left.Length];

        // the per-pass error ceiling (1.5x the error of the candidate at the goal, like meshoptimizer) is widened when
        // a pass makes little progress (cheap candidates rejected by the flip/sliver tests block the ceiling)
        float goalScale = 1.5f;
        while (triCount > targetTriangles && passes < 400)
        {
            passes++;
            BuildAdjacency(ib, triCount, nv, adjOffset, ref adjTris);
            if (quotas)
            {
                Array.Clear(trisNow); Array.Clear(removedG);
                for (int t = 0; t < triCount; t++) trisNow[gW![ib[t * 3]]]++;
            }

            // ---- candidates: one per edge, cheaper direction
            // (the triangles are read in chunks on all cores, nothing written but each chunk's own lists; the lists are
            // then joined in triangle order, so the candidates and their order are what one loop over them gave)
            candV.Clear(); candT.Clear(); candE.Clear();
            const int CandChunk = 8192;
            int nChunks = (triCount + CandChunk - 1) / CandChunk;
            var chunkV = new List<int>[nChunks]; var chunkT = new List<int>[nChunks]; var chunkE = new List<float>[nChunks];
            Parallel.For(0, nChunks, ci =>
            {
                var cV = chunkV[ci] = new List<int>(); var cT = chunkT[ci] = new List<int>(); var cE = chunkE[ci] = new List<float>();
                int tEnd = Math.Min(triCount, (ci + 1) * CandChunk);
                for (int t = ci * CandChunk; t < tEnd; t++)
                for (int e = 0; e < 3; e++)
                {
                    int i0 = ib[t * 3 + e], i1 = ib[t * 3 + (e + 1) % 3];
                    int r0 = remap[i0], r1 = remap[i1];
                    if (r0 == r1) continue;
                    byte k0 = kind[r0], k1 = kind[r1];
                    // each interior edge appears twice (once per side): take it from the side where r0 < r1; border edges have no twin
                    if (r0 > r1 && !(k0 == Border && k1 == Border)) continue;
                    if (quotas && trisNow[gW![i0]] <= quota[gW[i0]]) continue;
                    bool c01 = !(still != null && still[r0]) && CanCollapse(i0, i1, k0, k1, remap, wedge, adjOffset, adjTris, ib);
                    bool c10 = !(still != null && still[r1]) && CanCollapse(i1, i0, k1, k0, remap, wedge, adjOffset, adjTris, ib);
                    if (!c01 && !c10) continue;
                    double e01 = c01 ? Cost(i0, i1) : double.MaxValue, e10 = c10 ? Cost(i1, i0) : double.MaxValue;
                    if (e01 <= e10) { cV.Add(i0); cT.Add(i1); cE.Add((float)e01); }
                    else { cV.Add(i1); cT.Add(i0); cE.Add((float)e10); }
                }
            });
            for (int ci = 0; ci < nChunks; ci++) { candV.AddRange(chunkV[ci]); candT.AddRange(chunkT[ci]); candE.AddRange(chunkE[ci]); }
            if (candV.Count == 0) { if (quotas && !o.KeepShares) { quotas = false; continue; } break; }
            var order = Enumerable.Range(0, candV.Count).ToArray();
            var keys = candE.ToArray();
            Array.Sort(keys, order);

            int triGoal = triCount - targetTriangles;
            int edgeGoal = triGoal;
            float errorGoal = edgeGoal < keys.Length ? Math.Max(keys[edgeGoal] * goalScale, keys[0]) : float.MaxValue;
            Array.Clear(locked);
            int removed = 0, applied = 0;
            for (int oi = 0; oi < order.Length; oi++)
            {
                int c = order[oi];
                float err = keys[oi];
                // what counts more goes later, but may move no less far for it: the ceiling is on the error itself
                if (err > maxErr && rims == null) break;
                if (err > errorGoal && applied > 0) break;
                if (removed >= triGoal) break;
                int v = candV[c], t = candT[c];
                if (rims != null && !(o.RimsHold && rims[v].Counts > 1)) err = (float)Cost(v, t, false);
                if (err > maxErr) continue;
                int rv = remap[v], rt = remap[t];
                if (locked[rv] || locked[rt]) continue;
                if (quotas && removedG[gW![v]] >= trisNow[gW[v]] - quota[gW[v]]) continue;
                if (Flips(v, t)) continue;
                if (slide > 0 && m.Uv0.Length == nv && Slides(v, t)) continue;
                if (left.Length > 0 && !Spare(v, t)) continue;
                if (quotas) removedG[gW![v]] += kind[rv] == Border ? 1 : 2;
                collapse[v] = t;
                if (kind[rv] == Seam) collapse[wedge[v]] = wedge[t];
                Q[rt].Add(Q[rv]);
                // lock the 1-ring so neighbouring collapses in this pass see final positions
                for (int w = v; ; )
                {
                    for (int a = adjOffset[w]; a < adjOffset[w + 1]; a++)
                    {
                        int tri = adjTris[a];
                        locked[remap[ib[tri * 3]]] = locked[remap[ib[tri * 3 + 1]]] = locked[remap[ib[tri * 3 + 2]]] = true;
                    }
                    w = wedge[w];
                    if (w == v) break;
                }
                locked[rt] = true;
                removed += kind[rv] == Border ? 1 : 2;
                applied++;
                worst = Math.Max(worst, err);
            }
            if (applied == 0 && goalScale < 1e6f && errorGoal < float.MaxValue) { goalScale *= 8; continue; }
            if (applied == 0) { if (quotas && !o.KeepShares) { quotas = false; continue; } break; }
            goalScale = applied * 50 < triGoal ? goalScale * 4 : 1.5f;

            // ---- apply: remap indices, drop triangles that became degenerate
            int w2 = 0;
            for (int tt = 0; tt < triCount; tt++)
            {
                int a = collapse[ib[tt * 3]], b = collapse[ib[tt * 3 + 1]], c = collapse[ib[tt * 3 + 2]];
                int ra = remap[a], rb = remap[b], rc = remap[c];
                if (ra == rb || rb == rc || ra == rc) continue;
                ib[w2 * 3] = a; ib[w2 * 3 + 1] = b; ib[w2 * 3 + 2] = c;
                w2++;
            }
            if (Debug) Console.Error.WriteLine($"    pass {passes}: {triCount:N0} -> {w2:N0} tris, {candV.Count:N0} candidates, {applied:N0} applied, goal {errorGoal:E2}, {sw.ElapsedMilliseconds} ms");
            triCount = w2;
            for (int v = 0; v < nv; v++) collapse[v] = v;
            progress?.Report(Math.Clamp((double)(startTris - triCount) / Math.Max(1, startTris - targetTriangles), 0, 1));
        }

        // ---- compact
        var used = new int[nv]; Array.Fill(used, -1);
        var src = new List<int>();
        var outIdx = new uint[triCount * 3];
        for (int i = 0; i < triCount * 3; i++)
        {
            int v = ib[i];
            if (used[v] < 0) { used[v] = src.Count; src.Add(v); }
            outIdx[i] = (uint)used[v];
        }
        // keep the original vertex order (stable, friendlier to the source's cache layout)
        var sorted = src.ToArray(); Array.Sort(sorted);
        for (int i = 0; i < sorted.Length; i++) used[sorted[i]] = i;
        for (int i = 0; i < outIdx.Length; i++) outIdx[i] = (uint)used[ib[i]];
        var result = Subset(m, sorted, outIdx);
        result.Name = input.Name;
        result.Material = input.Material;
        progress?.Report(1);
        stats = new ReduceStats(input.TriangleCount, startTris, input.VertexCount, nv, result.TriangleCount, result.VertexCount, passes,
            MathF.Sqrt(worst) / diag, nLocked, nSeam, nBorder, sw.Elapsed);
        return (result, sorted.Select(s => weldSource[s]).ToArray());

        double Cost(int v, int t, bool more = true)
        {
            int rv = remap[v];
            ref var q = ref Q[rv];
            double e = q.Eval(P[t]) / Math.Max(q.W, 1e-30);
            if (skinned && o.SkinWeight > 0)
            {
                float d = WeightDiff(m, v, t); if (o.Bends != null) d *= o.Bends(m, v);
                if (d > 0) e += o.SkinWeight * d * 0.5 * Vector3.DistanceSquared(P[v], P[t]);
            }
            if (more && rims != null) e = rims[v].Counts * (e + rims[v].Turn * (1 - Math.Clamp(Vector3.Dot(m.Normals[v], m.Normals[t]), -1, 1)) * 0.5 * Vector3.DistanceSquared(P[v], P[t]));
            if (gmul != null) e *= gmul[v];
            if (counts != null) e *= counts[v] * counts[v];
            return Math.Max(e, 0);
        }

        // takes the collapse's triangles off their meshes, unless one of them would go below the least it keeps
        bool Spare(int v, int t)
        {
            Array.Clear(taken);
            for (int w = v; ; )
            {
                for (int a = adjOffset[w]; a < adjOffset[w + 1]; a++)
                {
                    int tri = adjTris[a] * 3;
                    if (remap[ib[tri]] == remap[t] || remap[ib[tri + 1]] == remap[t] || remap[ib[tri + 2]] == remap[t]) taken[group![weldSource[ib[tri]]]]++;
                }
                w = wedge[w];
                if (w == v) break;
            }
            for (int g = 0; g < left.Length; g++) if (taken[g] > 0 && left[g] - taken[g] < o.LeastPerMesh) return false;
            for (int g = 0; g < left.Length; g++) left[g] -= taken[g];
            return true;
        }

        // does the picture slide too far where v was? On each side of a seam: the picture there before, against the nearest point after
        bool Slides(int v, int t)
        {
            for (int w = v; ; )
            {
                int to = w == v ? t : wedge[t]; Vector2 was = m.Uv0[w], end = m.Uv0[to]; float best = float.MaxValue, scale = 0; bool any = false;
                for (int a = adjOffset[w]; a < adjOffset[w + 1]; a++)
                {
                    int tri = adjTris[a] * 3, k = ib[tri] == w ? 0 : ib[tri + 1] == w ? 1 : 2; int b = ib[tri + (k + 1) % 3], c = ib[tri + (k + 2) % 3];
                    float du = MathF.Max(Vector2.DistanceSquared(was, m.Uv0[b]), Vector2.DistanceSquared(was, m.Uv0[c]));
                    if (du > 0) scale = MathF.Max(scale, MathF.Max(Vector3.DistanceSquared(P[w], P[b]), Vector3.DistanceSquared(P[w], P[c])) / du);
                    if (remap[b] == remap[t] || remap[c] == remap[t]) continue;
                    any = true; var at = Nearest(P[w], P[to], P[b], P[c]);
                    var uv = at.X * end + at.Y * m.Uv0[b] + at.Z * m.Uv0[c]; best = MathF.Min(best, Vector2.DistanceSquared(uv, was));
                }
                if (any && best * scale > slide) return true;
                w = wedge[w];
                if (w == v) return false;
            }
        }

        bool Flips(int v, int t)
        {
            int rv = remap[v], rt = remap[t];
            var pt = P[t];
            for (int w = v; ; )
            {
                for (int a = adjOffset[w]; a < adjOffset[w + 1]; a++)
                {
                    int tri = adjTris[a];
                    int i0 = ib[tri * 3], i1 = ib[tri * 3 + 1], i2 = ib[tri * 3 + 2];
                    int r0 = remap[i0], r1 = remap[i1], r2 = remap[i2];
                    if (r0 == rt || r1 == rt || r2 == rt) continue;   // removed by the collapse
                    Vector3 p0 = P[i0], p1 = P[i1], p2 = P[i2];
                    var nOld = Vector3.Cross(p1 - p0, p2 - p0);
                    if (r0 == rv) p0 = pt; else if (r1 == rv) p1 = pt; else p2 = pt;
                    var nNew = Vector3.Cross(p1 - p0, p2 - p0);
                    float lo = nOld.Length(), ln = nNew.Length();
                    if (ln <= 1e-20f) return true;                     // would become degenerate
                    if (Vector3.Dot(nOld, nNew) < o.FlipThreshold * lo * ln) return true;
                    // no new slivers: quality 4√3·area / Σ edge² (1 = equilateral)
                    float qNew = ln / ((p1 - p0).LengthSquared() + (p2 - p1).LengthSquared() + (p0 - p2).LengthSquared());
                    if (qNew < SliverQuality)
                    {
                        Vector3 o0 = P[i0], o1 = P[i1], o2 = P[i2];
                        float qOld = lo / ((o1 - o0).LengthSquared() + (o2 - o1).LengthSquared() + (o0 - o2).LengthSquared());
                        if (qNew < qOld) return true;
                    }
                }
                w = wedge[w];
                if (w == v) break;
            }
            return false;
        }
    }

    static bool CanCollapse(int v, int t, byte kv, byte kt, int[] remap, int[] wedge, int[] adjOffset, int[] adjTris, int[] ib)
    {
        switch (kv)
        {
            case Manifold: return true;
            case Seam:
            {
                if (kt != Seam) return false;
                // the matching edge must exist on the other side of the seam
                int s0 = wedge[v], s1 = wedge[t];
                if (s0 == v || s1 == t) return false;
                return HasEdge(s0, s1, adjOffset, adjTris, ib);
            }
            case Border:
            {
                if (kt != Border) return false;
                // only along an open edge: exactly one triangle around v uses position t
                int rt = remap[t], count = 0;
                for (int a = adjOffset[v]; a < adjOffset[v + 1]; a++)
                {
                    int tri = adjTris[a];
                    if (remap[ib[tri * 3]] == rt || remap[ib[tri * 3 + 1]] == rt || remap[ib[tri * 3 + 2]] == rt) count++;
                }
                return count == 1;
            }
            default: return false;
        }
    }

    static bool HasEdge(int a, int b, int[] adjOffset, int[] adjTris, int[] ib)
    {
        for (int i = adjOffset[a]; i < adjOffset[a + 1]; i++)
        {
            int tri = adjTris[i];
            if (ib[tri * 3] == b || ib[tri * 3 + 1] == b || ib[tri * 3 + 2] == b) return true;
        }
        return false;
    }

    static void BuildAdjacency(int[] ib, int triCount, int nv, int[] offset, ref int[] tris)
    {
        Array.Clear(offset);
        for (int i = 0; i < triCount * 3; i++) offset[ib[i] + 1]++;
        for (int v = 0; v < nv; v++) offset[v + 1] += offset[v];
        var fill = new int[nv];
        Array.Copy(offset, fill, nv);
        for (int i = 0; i < triCount * 3; i++) tris[fill[ib[i]]++] = i / 3;
    }

    /// The shares of a triangle's corners at its nearest point (Ericson, Real-Time Collision Detection 5.1.5)
    internal static Vector3 Nearest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a, bp = p - b, cp = p - c;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0 && d2 <= 0) return Vector3.UnitX;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0 && d4 <= d3) return Vector3.UnitY;
        float vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) { float s = d1 / (d1 - d3); return new(1 - s, s, 0); }
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0 && d5 <= d6) return Vector3.UnitZ;
        float vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) { float s = d2 / (d2 - d6); return new(1 - s, 0, s); }
        float va = d3 * d6 - d5 * d4; if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float s = (d4 - d3) / (d4 - d3 + (d5 - d6)); return new(0, 1 - s, s); }
        float all = va + vb + vc; return new(va / all, vb / all, vc / all);
    }

    static float WeightDiff(MeshData m, int a, int b)
    {
        const int K = MeshData.MaxInfluences;
        var bi = m.BoneIndices; var w = m.Weights;
        float d = 0;
        for (int i = 0; i < K; i++)
        {
            float wa = w[a * K + i];
            if (wa <= 0) continue;
            int bone = bi[a * K + i];
            float wb = 0;
            for (int j = 0; j < K; j++) if (bi[b * K + j] == bone && w[b * K + j] > 0) { wb = w[b * K + j]; break; }
            d += Math.Abs(wa - wb);
        }
        for (int j = 0; j < K; j++)
        {
            float wb = w[b * K + j];
            if (wb <= 0) continue;
            int bone = bi[b * K + j];
            bool found = false;
            for (int i = 0; i < K; i++) if (bi[a * K + i] == bone && w[a * K + i] > 0) { found = true; break; }
            if (!found) d += wb;
        }
        return d;
    }

    // ------------------------------------------------------------------------------------------------ topology

    static byte[] Classify(int[] ib, int[] remap, int[] wedge, int nv, ReduceOptions o, out int nLocked, out int nSeam, out int nBorder)
    {
        int tc = ib.Length / 3;
        // undirected position edges -> (count, attribute pair of the first side, seam flag)
        var edges = new Dictionary<long, (int Count, int A, int B, bool Seam)>(tc * 2, EdgeKey.Instance);
        for (int t = 0; t < tc; t++)
            for (int e = 0; e < 3; e++)
            {
                int i0 = ib[t * 3 + e], i1 = ib[t * 3 + (e + 1) % 3];
                int r0 = remap[i0], r1 = remap[i1];
                if (r0 == r1) continue;
                // orient by position so both sides use the same key; keep which attribute vertex sits at the low end
                int lo = Math.Min(r0, r1), hi = Math.Max(r0, r1);
                int alo = r0 < r1 ? i0 : i1, ahi = r0 < r1 ? i1 : i0;
                long key = (long)lo << 32 | (uint)hi;
                if (edges.TryGetValue(key, out var ed))
                    edges[key] = (ed.Count + 1, ed.A, ed.B, ed.Seam || ed.A != alo || ed.B != ahi);
                else edges[key] = (1, alo, ahi, false);
            }
        var border = new byte[nv]; var seam = new byte[nv]; var complex = new bool[nv];
        foreach (var (key, ed) in edges)
        {
            int lo = (int)(key >> 32), hi = (int)(key & 0xFFFFFFFF);
            if (ed.Count > 2) { complex[lo] = complex[hi] = true; continue; }
            if (ed.Count == 1) { border[lo] = (byte)Math.Min(255, border[lo] + 1); border[hi] = (byte)Math.Min(255, border[hi] + 1); }
            else if (ed.Seam) { seam[lo] = (byte)Math.Min(255, seam[lo] + 1); seam[hi] = (byte)Math.Min(255, seam[hi] + 1); }
        }
        // Auto: connected parts (over positions) whose vertices are mostly on a border are card-like
        bool[]? card = null;
        if (o.Borders == BorderMode.Auto)
        {
            var uf = new int[nv];
            for (int v = 0; v < nv; v++) uf[v] = v;
            int Find(int x) { while (uf[x] != x) { uf[x] = uf[uf[x]]; x = uf[x]; } return x; }
            for (int t = 0; t < tc; t++)
            {
                int a = Find(remap[ib[t * 3]]), b = Find(remap[ib[t * 3 + 1]]), c = Find(remap[ib[t * 3 + 2]]);
                uf[b] = a; uf[Find(c)] = a;
            }
            var total = new int[nv]; var onBorder = new int[nv];
            for (int v = 0; v < nv; v++) if (remap[v] == v) { int r = Find(v); total[r]++; if (border[v] > 0) onBorder[r]++; }
            card = new bool[nv];
            for (int v = 0; v < nv; v++) if (remap[v] == v) { int r = Find(v); card[v] = onBorder[r] >= o.CardBorderFraction * total[r]; }
        }
        var kind = new byte[nv];
        nLocked = nSeam = nBorder = 0;
        for (int v = 0; v < nv; v++)
        {
            if (remap[v] != v) continue;
            bool borderMay = o.Borders == BorderMode.Simplify || (card != null && card[v]);
            int wedges = 1;
            for (int w = wedge[v]; w != v; w = wedge[w]) wedges++;
            byte k;
            if (complex[v]) k = Locked;
            else if (wedges == 1)
                k = border[v] == 0 && seam[v] == 0 ? Manifold
                  : border[v] == 2 && seam[v] == 0 && borderMay ? Border
                  : Locked;                                           // seam end, border corner, locked border
            else if (wedges == 2 && border[v] == 0 && seam[v] == 2 && o.CollapseAlongSeams) k = Seam;
            else k = Locked;
            if (border[v] > 0) nBorder++;
            if (seam[v] > 0) nSeam++;
            if (k == Locked) nLocked++;
            kind[v] = k;
        }
        return kind;
    }

    static void AddEdgeConstraints(int[] ib, int[] remap, byte[] kind, Vector3[] P, Quadric[] Q, float weight)
    {
        // Keep seams and (unlocked) borders straight: a plane through the edge, perpendicular to its triangle.
        int tc = ib.Length / 3;
        var sides = new Dictionary<long, (int Count, int A, int B, bool Seam)>(tc / 4, EdgeKey.Instance);
        for (int t = 0; t < tc; t++)
            for (int e = 0; e < 3; e++)
            {
                int i0 = ib[t * 3 + e], i1 = ib[t * 3 + (e + 1) % 3];
                int r0 = remap[i0], r1 = remap[i1];
                if (r0 == r1 || (kind[r0] == Manifold && kind[r1] == Manifold)) continue;
                long key = (long)Math.Min(r0, r1) << 32 | (uint)Math.Max(r0, r1);
                int alo = r0 < r1 ? i0 : i1, ahi = r0 < r1 ? i1 : i0;
                if (sides.TryGetValue(key, out var s)) sides[key] = (s.Count + 1, s.A, s.B, s.Seam || s.A != alo || s.B != ahi);
                else sides[key] = (1, alo, ahi, false);
            }
        for (int t = 0; t < tc; t++)
            for (int e = 0; e < 3; e++)
            {
                int i0 = ib[t * 3 + e], i1 = ib[t * 3 + (e + 1) % 3], i2 = ib[t * 3 + (e + 2) % 3];
                int r0 = remap[i0], r1 = remap[i1];
                if (r0 == r1) continue;
                long key = (long)Math.Min(r0, r1) << 32 | (uint)Math.Max(r0, r1);
                if (!sides.TryGetValue(key, out var s)) continue;
                bool isBorder = s.Count == 1, isSeam = s.Count == 2 && s.Seam;
                if (!isBorder && !isSeam) continue;
                Vector3 p0 = P[i0], p1 = P[i1], p2 = P[i2];
                var ed = p1 - p0;
                var n = Vector3.Cross(ed, p2 - p0);
                var pn = Vector3.Cross(ed, n);
                float len = pn.Length();
                if (len <= 1e-30f) continue;
                pn /= len;
                var q = Quadric.FromPlane(pn, -Vector3.Dot(pn, p0), ed.LengthSquared() * weight, 0);
                Q[r0].Add(q); Q[r1].Add(q);
            }
    }

    /// Position reps: same (quantised) position and normals not opposite (dot > -0.5), so the two faces of double-sided
    /// geometry become separate sheets instead of non-manifold edges.
    static int[] PositionRemap(MeshData m, float eps)
    {
        int nv = m.VertexCount;
        var remap = new int[nv];
        var map = new Dictionary<(int, int, int), int>(nv);
        var next = new int[nv]; Array.Fill(next, -1);   // chain of reps sharing a cell
        bool hasN = m.Normals.Length == nv;
        float inv = 1f / eps;
        for (int v = 0; v < nv; v++)
        {
            var p = m.Positions[v];
            var key = ((int)MathF.Round(p.X * inv), (int)MathF.Round(p.Y * inv), (int)MathF.Round(p.Z * inv));
            if (!map.TryGetValue(key, out int r)) { map[key] = v; remap[v] = v; continue; }
            int found = -1;
            for (int c = r; c >= 0; c = next[c])
                if (!hasN || Vector3.Dot(m.Normals[c], m.Normals[v]) > -0.5f) { found = c; break; }
            if (found >= 0) remap[v] = found;
            else
            {
                remap[v] = v;
                int tail = r; while (next[tail] >= 0) tail = next[tail];
                next[tail] = v;
            }
        }
        return remap;
    }

    // ------------------------------------------------------------------------------------------------ weld / helpers

    static MeshData Weld(MeshData m, int[]? group, float relEps, out int[] source)
    {
        int nv = m.VertexCount;
        var (min, max) = Bounds(m.Positions);
        float diag = Math.Max(1e-12f, Vector3.Distance(min, max));
        float pq = 1f / Math.Max(diag * relEps, 1e-9f);
        bool hasN = m.Normals.Length == nv, hasU = m.Uv0.Length == nv, hasU1 = m.Uv1?.Length == nv, hasC = m.Colors?.Length == nv, hasT = m.Tangents?.Length == nv;
        var extras = m.Extra.Values.Where(x => x.Length == nv).ToList();
        bool skin = m.Weights.Length == nv * MeshData.MaxInfluences && m.BoneIndices.Length == nv * MeshData.MaxInfluences;
        var map = new Dictionary<HashKey, int>(nv);
        var newIndex = new int[nv];
        var src = new List<int>(nv);
        Span<(int B, int W)> inf = stackalloc (int, int)[MeshData.MaxInfluences];
        var k = new List<long>(40);
        for (int v = 0; v < nv; v++)
        {
            k.Clear();
            if (group != null) k.Add(group[v]);   // never weld two meshes' vertices together (ReduceModel splits by it)
            var p = m.Positions[v];
            k.Add(Q(p.X, pq)); k.Add(Q(p.Y, pq)); k.Add(Q(p.Z, pq));
            if (hasN) { var n = m.Normals[v]; k.Add(Q(n.X, 1e4f)); k.Add(Q(n.Y, 1e4f)); k.Add(Q(n.Z, 1e4f)); }
            if (hasU) { k.Add(Q(m.Uv0[v].X, 1e6f)); k.Add(Q(m.Uv0[v].Y, 1e6f)); }
            if (hasU1) { k.Add(Q(m.Uv1![v].X, 1e6f)); k.Add(Q(m.Uv1[v].Y, 1e6f)); }
            if (hasC) { var c = m.Colors![v]; k.Add(Q(c.X, 1e3f)); k.Add(Q(c.Y, 1e3f)); k.Add(Q(c.Z, 1e3f)); k.Add(Q(c.W, 1e3f)); }
            foreach (var ex in extras) { var xv = ex[v]; k.Add(Q(xv.X, 1e3f)); k.Add(Q(xv.Y, 1e3f)); k.Add(Q(xv.Z, 1e3f)); k.Add(Q(xv.W, 1e3f)); }   // bake data etc.
            // tangents are not part of the key: importers often compute them per face corner, which would split every vertex
            // into seams; they are derived data (the writer recomputes them), so welded vertices keep the first one.
            // Only the handedness (W) splits, so mirrored UV halves stay apart.
            if (hasT) k.Add(m.Tangents![v].W < 0 ? -1 : 1);
            if (skin)
            {
                // order-independent: sorted (bone, weight) pairs with weight > 0
                int c = 0;
                for (int i = 0; i < MeshData.MaxInfluences; i++)
                {
                    float w = m.Weights[v * MeshData.MaxInfluences + i];
                    if (w > 0) inf[c++] = (m.BoneIndices[v * MeshData.MaxInfluences + i], (int)MathF.Round(w * 1000));
                }
                inf[..c].Sort();
                for (int i = 0; i < c; i++) { k.Add(inf[i].B); k.Add(inf[i].W); }
            }
            var arr = k.ToArray();
            var hk = new HashKey(arr);
            if (map.TryGetValue(hk, out int e)) newIndex[v] = e;
            else { newIndex[v] = src.Count; map[hk] = src.Count; src.Add(v); }
        }
        // triangles: remap, drop degenerate (repeated vertex, same position, zero area) and exact duplicates
        var idx = new List<uint>(m.Indices.Length);
        var seen = new HashSet<(int, int, int)>();
        float areaEps = diag * diag * 1e-14f;
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            int a = newIndex[m.Indices[t]], b = newIndex[m.Indices[t + 1]], c = newIndex[m.Indices[t + 2]];
            if (a == b || b == c || a == c) continue;
            Vector3 pa = m.Positions[src[a]], pb = m.Positions[src[b]], pc = m.Positions[src[c]];
            if (Vector3.Cross(pb - pa, pc - pa).LengthSquared() <= areaEps * areaEps) continue;
            // rotate so the smallest index is first: same winding -> same key
            var key = a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b);
            if (!seen.Add(key)) continue;
            idx.Add((uint)a); idx.Add((uint)b); idx.Add((uint)c);
        }
        // drop vertices no triangle uses
        var used = new bool[src.Count];
        foreach (var i in idx) used[i] = true;
        var keep = new int[src.Count]; int nk = 0;
        var srcKept = new List<int>(src.Count);
        for (int i = 0; i < src.Count; i++) if (used[i]) { keep[i] = nk++; srcKept.Add(src[i]); } else keep[i] = -1;
        var outIdx = idx.Select(i => (uint)keep[i]).ToArray();
        source = srcKept.ToArray();
        var r = Subset(m, source, outIdx);
        return r;

        static long Q(float x, float s) => (long)MathF.Round(x * s);
    }

    /// long keys made of two vertex indices: the default long hash (lo ^ hi) collides badly for neighbouring vertices.
    sealed class EdgeKey : IEqualityComparer<long>
    {
        public static readonly EdgeKey Instance = new();
        public bool Equals(long a, long b) => a == b;
        public int GetHashCode(long x) { ulong h = (ulong)x * 0x9E3779B97F4A7C15UL; return (int)(h >> 32); }
    }

    readonly struct HashKey : IEquatable<HashKey>
    {
        readonly long[] _k; readonly int _h;
        public HashKey(long[] k)
        {
            _k = k;
            ulong h = 1469598103934665603UL;
            foreach (var x in k) { h ^= (ulong)x; h *= 1099511628211UL; h ^= h >> 29; }
            _h = (int)(h ^ (h >> 32));
        }
        public bool Equals(HashKey o) => _k.AsSpan().SequenceEqual(o._k);
        public override bool Equals(object? obj) => obj is HashKey o && Equals(o);
        public override int GetHashCode() => _h;
    }

    /// A mesh made of the given source vertices (in that order) and indices into that list.
    internal static MeshData Subset(MeshData m, int[] verts, uint[] indices)
    {
        int n = verts.Length, nv = m.VertexCount;
        const int K = MeshData.MaxInfluences;
        var r = new MeshData { Name = m.Name, Material = m.Material, Indices = indices };
        r.Positions = Pick(m.Positions);
        if (m.Normals.Length == nv) r.Normals = Pick(m.Normals);
        if (m.Uv0.Length == nv) r.Uv0 = Pick(m.Uv0);
        if (m.Tangents?.Length == nv) r.Tangents = Pick(m.Tangents);
        r.CopyOptionalFrom(m, verts);   // second UVs, colours, extras, origins
        if (m.Weights.Length == nv * K && m.BoneIndices.Length == nv * K)
        {
            r.BoneIndices = new int[n * K]; r.Weights = new float[n * K];
            for (int i = 0; i < n; i++)
            {
                Array.Copy(m.BoneIndices, verts[i] * K, r.BoneIndices, i * K, K);
                Array.Copy(m.Weights, verts[i] * K, r.Weights, i * K, K);
            }
        }
        return r;
        T[] Pick<T>(T[] a) { var o = new T[n]; for (int i = 0; i < n; i++) o[i] = a[verts[i]]; return o; }
    }

    static AttributeOrigin MergeOrigin(List<MeshData> parts, string key) =>
        parts.Select(p => p.Origins.TryGetValue(key, out var o) ? o : AttributeOrigin.Source).DefaultIfEmpty(AttributeOrigin.Source).Max();

    static MeshData Concat(List<MeshData> parts, out int[] firsts)
    {
        var first = new int[parts.Count];
        firsts = first;
        int total = 0;
        for (int i = 0; i < parts.Count; i++) { first[i] = total; total += parts[i].VertexCount; }
        var m0 = parts[0];
        const int K = MeshData.MaxInfluences;
        var r = new MeshData { Name = m0.Name, Material = m0.Material };
        // an attribute present in any part is kept; parts without it get a neutral default
        r.Positions = Cat(p => p.Positions);
        if (parts.Any(p => p.VertexCount > 0 && p.Normals.Length == p.VertexCount)) r.Normals = Cat(p => p.Normals.Length == p.VertexCount ? p.Normals : Fill(p.VertexCount, Vector3.UnitY));
        if (parts.Any(p => p.VertexCount > 0 && p.Uv0.Length == p.VertexCount)) r.Uv0 = Cat(p => p.Uv0.Length == p.VertexCount ? p.Uv0 : new Vector2[p.VertexCount]);
        // Optional attributes: a part that lacks one gets a neutral default *and the merged mesh records it*, so a
        // later step knows the data isn't real (imports fill them from the game before reduction, so this is rare).
        bool partial(Func<MeshData, bool> has) => parts.Any(p => p.VertexCount > 0 && has(p)) && parts.Any(p => p.VertexCount > 0 && !has(p));
        if (parts.Any(p => p.VertexCount > 0 && p.Uv1?.Length == p.VertexCount))
        {
            r.Uv1 = Cat(p => p.Uv1?.Length == p.VertexCount ? p.Uv1 : p.Uv0.Length == p.VertexCount ? p.Uv0 : new Vector2[p.VertexCount]);
            r.Origins["_u1"] = partial(p => p.Uv1?.Length == p.VertexCount) ? AttributeOrigin.Default : MergeOrigin(parts, "_u1");
        }
        if (parts.Any(p => p.VertexCount > 0 && p.Colors?.Length == p.VertexCount))
        {
            r.Colors = Cat(p => p.Colors?.Length == p.VertexCount ? p.Colors : Fill(p.VertexCount, Vector4.One));
            r.Origins["_c0"] = partial(p => p.Colors?.Length == p.VertexCount) ? AttributeOrigin.Default : MergeOrigin(parts, "_c0");
        }
        foreach (var key in parts.SelectMany(p => p.Extra.Keys).Distinct(StringComparer.Ordinal).ToList())
        {
            r.Extra[key] = Cat(p => p.Extra.TryGetValue(key, out var a) && a.Length == p.VertexCount ? a : new Vector4[p.VertexCount]);
            r.Origins[key] = partial(p => p.Extra.TryGetValue(key, out var a) && a.Length == p.VertexCount) ? AttributeOrigin.Default : MergeOrigin(parts, key);
        }
        if (parts.Any(p => p.VertexCount > 0 && p.Tangents?.Length == p.VertexCount)) r.Tangents = Cat(p => p.Tangents?.Length == p.VertexCount ? p.Tangents : Fill(p.VertexCount, new Vector4(1, 0, 0, 1)));
        if (parts.Any(p => p.VertexCount > 0 && p.Weights.Length == p.VertexCount * K))
        {
            r.Weights = Cat(p => p.Weights.Length == p.VertexCount * K ? p.Weights : Enumerable.Range(0, p.VertexCount * K).Select(i => i % K == 0 ? 1f : 0f).ToArray());
            r.BoneIndices = Cat(p => p.BoneIndices.Length == p.VertexCount * K ? p.BoneIndices : new int[p.VertexCount * K]);
        }
        var idx = new List<uint>();
        for (int i = 0; i < parts.Count; i++) { uint f = (uint)first[i]; idx.AddRange(parts[i].Indices.Select(x => x + f)); }
        r.Indices = idx.ToArray();
        return r;
        T[] Cat<T>(Func<MeshData, T[]> f) => parts.SelectMany(f).ToArray();
        static T[] Fill<T>(int n, T v) { var a = new T[n]; Array.Fill(a, v); return a; }
    }

    /// The bounding-box diagonal of all meshes together (ReduceOptions.FigureSize).
    public static float Diagonal(IEnumerable<MeshData> meshes)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var m in meshes.Where(m => m.VertexCount > 0)) { var (a, b) = Bounds(m.Positions); min = Vector3.Min(min, a); max = Vector3.Max(max, b); }
        return min.X > max.X ? 0 : Vector3.Distance(min, max);
    }

    static (Vector3, Vector3) Bounds(Vector3[] p)
    {
        if (p.Length == 0) return (Vector3.Zero, Vector3.One);
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var v in p) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
        return (min, max);
    }

    sealed class SyncProgressD(Action<double> a) : IProgress<double> { public void Report(double v) => a(v); }

    struct Quadric
    {
        public double A00, A01, A02, A11, A12, A22, B0, B1, B2, C, W;

        /// <param name="area">Weight counted in W, which normalises the error to a distance². Constraint planes pass 0
        /// so a satisfied constraint doesn't dilute the surface error.</param>
        public static Quadric FromPlane(Vector3 n, float d, float w, float area) => new()
        {
            A00 = w * n.X * n.X, A01 = w * n.X * n.Y, A02 = w * n.X * n.Z, A11 = w * n.Y * n.Y, A12 = w * n.Y * n.Z, A22 = w * n.Z * n.Z,
            B0 = w * n.X * d, B1 = w * n.Y * d, B2 = w * n.Z * d, C = w * (double)d * d, W = area,
        };

        public static Quadric FromTriangle(Vector3 a, Vector3 b, Vector3 c)
        {
            var n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len <= 0) return default;
            n /= len;
            return FromPlane(n, -Vector3.Dot(n, a), len * 0.5f, len * 0.5f);
        }

        public void Add(in Quadric q)
        {
            A00 += q.A00; A01 += q.A01; A02 += q.A02; A11 += q.A11; A12 += q.A12; A22 += q.A22;
            B0 += q.B0; B1 += q.B1; B2 += q.B2; C += q.C; W += q.W;
        }

        public readonly double Eval(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return A00 * x * x + 2 * A01 * x * y + 2 * A02 * x * z + A11 * y * y + 2 * A12 * y * z + A22 * z * z
                 + 2 * (B0 * x + B1 * y + B2 * z) + C;
        }
    }
}
















