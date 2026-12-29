using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// A part's share of what is seen of it that the game leaves out, at one level of detail of a written model.
public sealed record LostPart(string Part, int Level, float Share)
{
    public override string ToString() => $"{Part} (level {Level + 1}, {Share:P0})";
}

/// The game draws hair and clothes of most materials from the front only, and other games' files are made for ones that
/// draw both sides: strands and robes without a back, triangles wound against their own normals. Every import's parts
/// are looked at from all round and closed here, whichever way the import is made (<see cref="Build.BuiltModel"/>), and the
/// written model is looked at again (<see cref="Lost"/>).
public static class OpenSurfaces
{
    /// More than this share of a hair part missing is repaired: strands stand against the sky, where a gap shows at once.
    public const float HairLimit = 0.02f;
    /// The same for every other part (the game's own characters reach 2.5%).
    public const float Limit = 0.03f;
    /// A picture fine enough for a head of hair on a whole figure; fewer missing pixels than this over all directions are specks.
    const int Size = 320, MinPixels = 60;
    /// So small a share of a part covered by its neighbour's other side isn't noticed near by.
    const float Unseen = 0.002f;
    /// What was done: the parts, how many had triangles turned, how many got their other side.
    public sealed record Result(IReadOnlyList<MeshData> Parts, IReadOnlyList<string> Turned, IReadOnlyList<string> BothSides)
    {
        /// The same in short, for the import window.
        public string? Words => Turned.Union(BothSides).Count() is > 0 and var n ? $"Holes closed on parts of the model: {n}." : null;
        /// One line for the log; null: nothing was wrong.
        public string? Said => Turned.Count + BothSides.Count == 0 ? null
            : "surfaces: " + string.Join("; ", new[]
            {
                Turned.Count > 0 ? $"triangles facing the wrong way turned on {string.Join(", ", Turned)}" : null,
                BothSides.Count > 0 ? $"both sides drawn on {string.Join(", ", BothSides)}" : null,
            }.OfType<string>());
    }

    public static float LimitOf(string part, string? material) => ImportPipeline.IsHair(part, material) ? HairLimit : Limit;

    /// The pixels really missing: what is seen there instead lies further back. A coat with its lining close behind, or an outline
    /// drawn as a shell turned inside out, misses nothing. Hair misses every one: its strands lie close over each other and
    /// the scalp, and their other side can only cover hair with hair.
    static int Missing(SeeThroughPart p, string? material) => ImportPipeline.IsHair(p.Name, material) ? p.HolePixels : p.Deep;
    /// The pixels where the part's other side would only cover what is rightly seen: a lining through its coat. Not on hair,
    /// where both are the same strands.
    static int Covers(SeeThroughPart p, string? material) => ImportPipeline.IsHair(p.Name, material) ? 0 : p.NearOwn + p.NearOther;
    /// Worth repairing. Not a face: it is a mask, open to the inside of the head, and only seen from there from below.
    static bool Open(SeeThroughPart p, string? material) => (material == null || Materials.MaterialResolver.RoleOf(material) != Materials.MaterialResolver.Role.Face) && Missing(p, material) is var n && n >= MinPixels && n > LimitOf(p.Name, material) * p.Pixels;

    /// Closes the parts the game would leave pieces of out: triangles against their own normals are turned; what is still
    /// open is drawn from both sides, by its material where it is a copy of the game's, else with a second set of triangles.
    /// Parts the user chose a surface for stay as chosen.
    public static Result Close(ImportPlan plan, PreviewModel skeleton, IReadOnlyList<MeshData> parts)
    {
        plan.DrawBothSides([]);
        if (Rig.RigFitter.IsGameModel(plan.Source)) return new Result(parts, [], []);   // a game character's model is the game's own business
        bool In(int i) => i < plan.Materials.PartMaterial.Length && plan.Included(plan.Fitted.Meshes[i]);
        var (r, byMaterial, doubled) = Close(parts, [.. parts.Select((_, i) => In(i) ? plan.Materials.PartMaterial[i] : -1)], m => plan.Materials.Materials[m].Borrowed,
            m => !plan.Materials.Materials[m].UseGameMaterial && !plan.Chosen(plan.Materials.Materials[m].Parts), i => plan.Chosen([parts[i].Name]),
            of => FittedPreview.Build(plan.Fitted, skeleton, plan.TargetName, 0, plan.Materials, plan.Included, of));
        plan.DrawBothSides(byMaterial); plan.Doubled.UnionWith(doubled);
        return r;
    }

    /// <see cref="Close(ImportPlan, PreviewModel, IReadOnlyList{MeshData})"/> on parts alone. <paramref name="material"/>: each part's
    /// (-1: left out); <paramref name="canDrawBoth"/>: the material is ours to change; <paramref name="chosen"/>: the user has a
    /// surface for the part. Returns also which parts their material must draw from both sides, and which got triangles of their own.
    internal static (Result Result, List<string> ByMaterial, List<string> Doubled) Close(IReadOnlyList<MeshData> parts, int[] material, Func<int, string?> borrowed, Func<int, bool> canDrawBoth,
        Func<int, bool> chosen, Func<IReadOnlyList<MeshData>, PreviewModel> view)
    {
        bool Ours(int i) => material[i] >= 0 && !chosen(i);
        string? Material(int i) => material[i] >= 0 ? borrowed(material[i]) : null;
        Dictionary<int, SeeThroughPart> Look(IReadOnlyList<MeshData> of) => SeeThrough.Measure(view(of), Size).ToDictionary(p => p.Mesh);
        var (byMaterial, doubled) = (new List<string>(), new List<string>());

        var now = Look(parts);
        var open = now.Values.Where(p => Ours(p.Mesh) && Open(p, Material(p.Mesh))).Select(p => p.Mesh).Order().ToList();
        if (open.Count == 0) return (new Result(parts, [], []), byMaterial, doubled);

        // 1. turned triangles: which surface is nearest doesn't depend on its winding, so the parts are judged on their own
        var list = parts.ToList(); var turned = new List<string>();
        foreach (bool pieces in new[] { false, true })
        {
            var still = open.Where(i => Open(now[i], Material(i))).ToList();
            var tries = still.ToDictionary(i => i, i => pieces ? SurfaceFix.Apply(list[i], SurfaceMode.TurnOut) : SurfaceFix.AlongNormals(list[i]));
            if (tries.All(t => ReferenceEquals(t.Value, list[t.Key]))) continue;
            var after = Look([.. list.Select((m, i) => tries.GetValueOrDefault(i, m))]);
            foreach (var (i, m) in tries)
            {
                // a whole piece turned over is a guess at its inside: only where that closes the part
                if (!after.TryGetValue(i, out var a) || Missing(a, Material(i)) >= Missing(now[i], Material(i)) || pieces && Open(a, Material(i))) continue;
                list[i] = m; now[i] = a;
                if (!turned.Contains(m.Name)) turned.Add(m.Name);
            }
        }

        // 2. what has no back at all: both sides, by the material where that is ours to change and does more good than harm on
        // every part it is on; else a back for the triangles that are missed
        var rest = open.Where(i => Open(now[i], Material(i))).ToList();
        foreach (var group in rest.GroupBy(i => material[i]))
        {
            var on = now.Values.Where(p => material[p.Mesh] == group.Key).ToList();
            if (canDrawBoth(group.Key) && Helps(on, borrowed(group.Key))) { byMaterial.AddRange(group.Select(i => list[i].Name)); continue; }
            // hair misses its near holes too, so all of it gets one
            foreach (int i in group)
            {
                bool hair = ImportPipeline.IsHair(list[i].Name, Material(i));
                list[i] = SurfaceFix.AddBacks(list[i], hair ? Enumerable.Range(0, list[i].TriangleCount).ToHashSet() : now[i].DeepTriangles); doubled.Add(list[i].Name);
            }
        }
        return (new Result(list, turned, [.. rest.Select(i => list[i].Name)]), byMaterial, doubled);
    }

    /// Drawing these parts of one material from both sides brings back more than it covers up.
    static bool Helps(IReadOnlyCollection<SeeThroughPart> on, string? material) => on.Sum(p => Missing(p, material)) > 2 * on.Sum(p => Covers(p, material));

    /// The parts of a written model that lose more than their limit of what is seen of them, at every level of detail: read
    /// from the file's bytes, as the game does. <paramref name="Helps"/> of a row: its material drawing both sides would mend it
    /// without covering its neighbours.
    public static List<(LostPart Lost, bool Helps)> Lost(byte[] plainBfres, string name, Func<string, bool>? only = null)
    {
        var model = PreviewModelLoader.Load(plainBfres, name);
        string Material(SeeThroughPart p) => model.Materials[model.Meshes[p.Mesh].Material].Name;
        var levels = Enumerable.Range(0, model.Meshes.Count == 0 ? 0 : model.Meshes.Max(m => m.LodCount)).Select(l => SeeThrough.Measure(model, Size, l)).ToList();
        // over all levels, and near by, where a lining through its coat would be seen, on its own
        var near = levels.Count == 0 ? [] : levels[0].GroupBy(Material).ToDictionary(g => g.Key, g => Helps([.. g], g.Key) || g.Sum(p => Covers(p, g.Key)) <= Unseen * g.Sum(p => p.Pixels));
        var helps = levels.SelectMany(l => l).GroupBy(Material).ToDictionary(g => g.Key, g => Helps([.. g], g.Key) && near.GetValueOrDefault(g.Key, true));
        return [.. levels.SelectMany((parts, level) => parts.Where(p => (only == null || only(p.Name)) && Open(p, Material(p)))
            .Select(p => (new LostPart(p.Name, level, Missing(p, Material(p)) / (float)p.Pixels), helps[Material(p)])))];
    }
}
