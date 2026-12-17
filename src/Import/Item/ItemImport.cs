using System.Numerics;
using OotModStudio.Import.Source;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Import.Item;

/// Where and how a 3D file sits on an item, as the user left it (saved in the build record: Rebuild repeats it, the
/// dialog reopens with it). Every control changes only the rigid placement and the one uniform scale; the model's own
/// shape and proportions are never changed.
public sealed class ItemPlacement
{
    /// The automatic first guess (long axis on the item's, grip at the item's grip, length matched); off: the file's
    /// own coordinates, read as metres.
    public bool Auto { get; set; } = true;
    /// Scale so the model is as long as the game's item (with <see cref="Auto"/>).
    public bool MatchLength { get; set; } = true;
    /// Turns the model end for end (the other end becomes the grip).
    public bool Flip { get; set; }
    /// A uniform scale on top of the length match (1 = as matched).
    public float Scale { get; set; } = 1;
    /// Moves, metres, in the item's own directions: along its length, across it, and up out of its flat side.
    public float Along { get; set; }
    public float Across { get; set; }
    public float Up { get; set; }
    /// Turns, degrees, about the grip: twist (about the length), tip up/down, tip left/right.
    public float Twist { get; set; }
    public float TipUpDown { get; set; }
    public float TipLeftRight { get; set; }
    /// Worn on the head (<see cref="Headwear"/>): seated on the crown by its rim, not laid along the item's length.
    public bool Worn { get; set; }
    /// "main": every vertex follows the item's main bone (default); "nearest": each vertex follows the nearest of the
    /// bones the game's item meshes use (for items with moving parts).
    public string Weights { get; set; } = "main";

    /// How <paramref name="src"/> starts out on an item nothing was placed on yet.
    public static ItemPlacement For(SourceModel src, string romfsPath) => new() { Worn = Headwear.Suits(romfsPath) && Headwear.Holds(src) };

    public ItemPlacement Clone() => (ItemPlacement)MemberwiseClone();
    public bool SamePlacement(ItemPlacement o) => Auto == o.Auto && MatchLength == o.MatchLength && Flip == o.Flip && Scale == o.Scale && Along == o.Along && Across == o.Across
                                                  && Up == o.Up && Twist == o.Twist && TipUpDown == o.TipUpDown && TipLeftRight == o.TipLeftRight && Worn == o.Worn && Weights == o.Weights;
}

/// The game item's shape as the placement reads it: its three directions (length, width, thickness), length, where
/// the grip (the model origin) is along it, its main bone, its bones and detail levels.
public sealed record GameItemShape(Vector3 Axis, Vector3 Side, Vector3 Normal, float Length, float GripU, float WideU, bool GripKnown,
                                   int MainBone, string MainBoneName, IReadOnlyList<string> Bones, IReadOnlyList<int> UsedBones, int Lods, Vector3[] Outline);

/// Where the placement put the model: the rigid transform (row vectors: game = source * Transform), its one scale,
/// the grip point in the file's coordinates, and the rule in words with its confidence.
public sealed record Placement(Matrix4x4 Transform, float Scale, Vector3 GripSource, string Rule, bool Confident);

/// A 3D file (anything ModelImporter reads) made into an ITEM's model (sword, shield, bow, hookshot, hammer, masks …):
/// the item's own skeleton from the game's file, the imported meshes weighted rigidly to its main bone, placed on the
/// item (grip at the origin, long axis on the item's), then built like a character import (material resolver, colour
/// pipeline, shading data, detail levels as many as the game's item has, build record). No character mapper or fitter.
public static class ItemImport
{
    public const string FitWord = "item";

    // ------------------------------------------------------------------ the game's item

    public static GameItemShape ReadGame(byte[] gamePlain)
    {
        var shapes = BfresBuilder.ReadShapes(gamePlain);
        var res = ResLoader.Load(gamePlain);
        var bones = res.Models[0].Skeleton.Bones.Select(b => b.Name ?? "").ToList();
        var pts = new List<Vector3>();
        var use = new Dictionary<int, double>();
        int lods = 1;
        foreach (var s in shapes)
        {
            var m = s.Mesh.Mesh;
            if (s.Mesh.Lods.Count == 0) continue;
            lods = Math.Max(lods, s.Mesh.Lods.Count);
            var lod0 = s.Mesh.Lods[0];
            var seen = new HashSet<uint>(lod0);
            foreach (var v in seen) if (v < m.Positions.Length) pts.Add(m.Positions[v]);
            int K = m.BoneIndices.Length / Math.Max(1, m.VertexCount);
            if (K == 0) continue;
            foreach (var v in seen)
                for (int k = 0; k < K; k++)
                {
                    int i = (int)v * K + k;
                    if (i >= m.Weights.Length || m.Weights[i] <= 0) continue;
                    use[m.BoneIndices[i]] = use.GetValueOrDefault(m.BoneIndices[i]) + m.Weights[i];
                }
        }
        int main = use.Count > 0 ? use.MaxBy(kv => kv.Value).Key : 0;
        var used = use.Where(kv => kv.Value > 0).Select(kv => kv.Key).Order().ToList();
        if (pts.Count == 0) pts.Add(Vector3.Zero);
        var (ax, side, normal) = Axes(pts, null);
        var prof = Profile(pts, ax);
        float gripT = prof.Length > 1e-6f ? (0 - prof.Min) / prof.Length : 0.5f;   // the origin, along the length
        // the end the wide part (guard, hammer head, shield centre) is nearer to is the far end from the grip...
        // told from the game's own file: u = 0 at the end nearer the grip
        bool fromMin = gripT <= 0.5f;
        float gripU = fromMin ? gripT : 1 - gripT;
        float wideU = fromMin ? prof.WideT : 1 - prof.WideT;
        if (!fromMin) { ax = -ax; side = -side; }   // the length points from the grip end to the far end
        bool known = Math.Abs(prof.WideT - 0.5f) > 0.12f;
        return new(ax, side, Vector3.Normalize(Vector3.Cross(ax, side)), prof.Length, gripU, wideU, known, main, main < bones.Count ? bones[main] : "", bones, used, lods, [.. pts]);
    }

    // ------------------------------------------------------------------ placement

    /// The automatic placement, then the user's adjustments. The rule (said in <see cref="Placement.Rule"/>):
    ///  1. the file's long axis (its longest principal direction) goes on the item's long axis, its flat side on the
    ///     item's flat side;
    ///  2. which end is the grip: both models' widest cross-section (a sword's guard, a hammer's head) is found along
    ///     the length; the handle is the shorter side of it. On the game's item the grip end is the one its origin is
    ///     nearer. Confident when the widest part is clearly off-centre in both (more than 12% of the length);
    ///     otherwise the file's own direction nearest the item's is kept and the rule says so (use Flip);
    ///  3. the grip point: as far from the handle end, in proportion to the handle (handle end → widest part), as the
    ///     game's grip is on its item; it goes to the origin;
    ///  4. one uniform scale makes the length the game item's.
    public static Placement Place(IReadOnlyList<Vector3> source, GameItemShape game, ItemPlacement p)
    {
        Matrix4x4 m0; float scale; Vector3 grip; string rule; bool confident;
        if (!p.Auto || source.Count == 0)
        {
            scale = p.Scale; grip = Vector3.Zero; confident = true;
            m0 = Matrix4x4.CreateScale(scale);
            rule = "placed as in the file (its own coordinates, read as metres), no automatic placement";
        }
        else if (p.Worn)
        {
            (m0, scale, grip) = Headwear.Seat(source); confident = true;
            if (p.Scale != 1) { var seat = Vector3.Transform(grip, m0); m0 *= Matrix4x4.CreateTranslation(-seat) * Matrix4x4.CreateScale(p.Scale) * Matrix4x4.CreateTranslation(seat); scale *= p.Scale; }
            rule = $"worn on the head: its rim sits round the crown, a little wider than the hair (scale ×{scale:0.###})";
        }
        else
        {
            var (a1, a2, a3) = Axes(source, game);
            var prof = Profile(source, a1);
            // u = 0 at the handle end: the handle is the shorter side of the widest cross-section
            bool sourceKnown = Math.Abs(prof.WideT - 0.5f) > 0.12f;
            bool handleAtMin = sourceKnown ? prof.WideT < 0.5f : Vector3.Dot(a1, game.Axis) >= 0;
            if (p.Flip) handleAtMin = !handleAtMin;
            if (!handleAtMin) { a1 = -a1; a2 = -a2; }   // a proper turn: never a mirror image
            float wideU = handleAtMin ? prof.WideT : 1 - prof.WideT;
            confident = sourceKnown && game.GripKnown;
            float gripU = game.GripKnown && game.WideU > 0.05f && sourceKnown ? Math.Clamp(game.GripU / game.WideU * wideU, 0, 1) : game.GripU;
            float tFromMin = handleAtMin ? gripU : 1 - gripU;   // along the original (unflipped) profile
            grip = prof.Centre + prof.OriginalAxis * (prof.Min + tFromMin * prof.Length - Vector3.Dot(prof.Centre, prof.OriginalAxis));
            scale = (p.MatchLength && prof.Length > 1e-6f ? game.Length / prof.Length : 1) * p.Scale;
            // rotation taking the file's (a1, a2, a3) onto the item's (axis, side, normal)
            var from = Basis(a1, a2, Vector3.Normalize(Vector3.Cross(a1, a2)));
            var to = Basis(game.Axis, game.Side, game.Normal);
            var rot = Matrix4x4.Transpose(from) * to;   // row vectors: v * from^T gives (a1,a2,a3) coordinates
            m0 = Matrix4x4.CreateTranslation(-grip) * Matrix4x4.CreateScale(scale) * rot;
            rule = $"long axis on the item's; the grip is {(sourceKnown ? "on the shorter side of the widest part (the handle)" : "at the end nearest the game item's grip (the ends look alike)")}"
                   + $", {gripU * 100:F0}% along from that end; length {(p.MatchLength ? "matched to the game's item" : "as in the file")} (scale ×{scale:0.###})"
                   + (confident ? "" : "; not sure which end is the handle: use Flip if it is the wrong way round");
        }
        // the user's turns about the grip (the origin), in the item's own directions, then the moves
        var turn = Matrix4x4.CreateFromAxisAngle(game.Axis, Deg(p.Twist)) * Matrix4x4.CreateFromAxisAngle(game.Side, Deg(p.TipUpDown)) * Matrix4x4.CreateFromAxisAngle(game.Normal, Deg(p.TipLeftRight));
        var move = Matrix4x4.CreateTranslation(game.Axis * p.Along + game.Side * p.Across + game.Normal * p.Up);
        return new(m0 * turn * move, scale, grip, rule, confident);

        static float Deg(float d) => d * MathF.PI / 180;
    }

    static Matrix4x4 Basis(Vector3 x, Vector3 y, Vector3 z) => new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);

    internal sealed record AxisProfile(Vector3 OriginalAxis, Vector3 Centre, float Min, float Length, float WideT);

    /// The extent along <paramref name="axis"/> and where (0..1 from the low end) the cross-section is widest.
    internal static AxisProfile Profile(IReadOnlyList<Vector3> pts, Vector3 axis)
    {
        var c = Vector3.Zero; foreach (var q in pts) c += q; c /= Math.Max(1, pts.Count);
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var q in pts) { float t = Vector3.Dot(q, axis); lo = Math.Min(lo, t); hi = Math.Max(hi, t); }
        float len = Math.Max(0, hi - lo);
        const int N = 24;
        var width = new float[N];
        foreach (var q in pts)
        {
            float t = Vector3.Dot(q, axis);
            int b = len > 1e-9f ? Math.Clamp((int)((t - lo) / len * N), 0, N - 1) : 0;
            var d = q - c; d -= axis * Vector3.Dot(d, axis);
            width[b] = Math.Max(width[b], d.Length());
        }
        int wide = Array.IndexOf(width, width.Max());
        return new(axis, c, lo, len, (wide + 0.5f) / N);
    }

    /// The principal directions (longest first), each sign chosen nearest <paramref name="toward"/>'s (or +).
    internal static (Vector3 A1, Vector3 A2, Vector3 A3) Axes(IReadOnlyList<Vector3> pts, GameItemShape? toward)
    {
        var c = Vector3.Zero; foreach (var q in pts) c += q; c /= Math.Max(1, pts.Count);
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var q in pts) { var d = q - c; xx += d.X * d.X; xy += d.X * d.Y; xz += d.X * d.Z; yy += d.Y * d.Y; yz += d.Y * d.Z; zz += d.Z * d.Z; }
        var (vals, vecs) = Jacobi(new[,] { { xx, xy, xz }, { xy, yy, yz }, { xz, yz, zz } });
        var order = Enumerable.Range(0, 3).OrderByDescending(i => vals[i]).ToArray();
        Vector3 V(int i) => Vector3.Normalize(new Vector3((float)vecs[0, order[i]], (float)vecs[1, order[i]], (float)vecs[2, order[i]]));
        Vector3 a1 = V(0), a2 = V(1);
        // near-equal spreads (a round shield): any direction in that plane will do; take the one nearest the world axes
        if (toward != null)
        {
            if (Vector3.Dot(a1, toward.Axis) < 0) a1 = -a1;
            if (Vector3.Dot(a2, toward.Side) < 0) a2 = -a2;
        }
        else
        {
            if (a1.X + a1.Y + a1.Z < 0) a1 = -a1;
            if (a2.X + a2.Y + a2.Z < 0) a2 = -a2;
        }
        return (a1, a2, Vector3.Normalize(Vector3.Cross(a1, a2)));
    }

    static (double[] Values, double[,] Vectors) Jacobi(double[,] a)
    {
        var v = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 50; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (off < 1e-14) break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-18) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double cs = 1 / Math.Sqrt(t * t + 1), sn = t * cs;
                    for (int k = 0; k < 3; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = cs * akp - sn * akq; a[k, q] = sn * akp + cs * akq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = cs * apk - sn * aqk; a[q, k] = sn * apk + cs * aqk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = cs * vkp - sn * vkq; v[k, q] = sn * vkp + cs * vkq;
                    }
                }
        }
        return ([a[0, 0], a[1, 1], a[2, 2]], v);
    }

    public static IEnumerable<Vector3> Points(SourceModel src, ItemPlacement? p = null) => (p is { Worn: true } ? Headwear.Parts(src) : src.Meshes).SelectMany(m => m.Positions);

    // ------------------------------------------------------------------ the rigid fit

    /// The file's meshes placed on the item and weighted rigidly: every vertex 100% to the item's main bone, or with
    /// "nearest", to the nearest bone of those the game's item meshes use.
    public static FittedModel RigidFit(SourceModel src, PreviewModel target, string targetName, GameItemShape game, ItemPlacement p, out Placement placed)
    {
        var meshes = p.Worn ? Headwear.Parts(src) : src.Meshes;
        placed = Place(Points(src, p).ToList(), game, p);
        var fit = new FittedModel { TargetModel = targetName, Scale = placed.Scale };
        fit.Materials.AddRange(src.Materials);
        var m = placed.Transform;
        var turnOnly = m; turnOnly.Translation = Vector3.Zero;
        const int K = MeshData.MaxInfluences;
        var boneAt = game.UsedBones.Where(b => b < target.Bones.Count).Select(b => (b, target.Bones[b].BindWorld.Translation)).ToList();
        bool nearest = p.Weights == "nearest" && boneAt.Count > 1;
        foreach (var s in meshes)
        {
            var d = new MeshData { Name = s.Name, Material = s.Material, Indices = (uint[])s.Indices.Clone(), Uv0 = (Vector2[])s.Uv0.Clone() };
            d.Positions = s.Positions.Select(q => Vector3.Transform(q, m)).ToArray();
            d.Normals = s.Normals.Length == s.Positions.Length ? s.Normals.Select(n => SafeNormal(Vector3.TransformNormal(n, turnOnly))).ToArray() : [];
            if (s.Tangents is { } tg && tg.Length == s.Positions.Length)
                d.Tangents = tg.Select(t => { var v = SafeNormal(Vector3.TransformNormal(new Vector3(t.X, t.Y, t.Z), turnOnly)); return new Vector4(v, t.W); }).ToArray();
            d.CopyOptionalFrom(s);
            d.BoneIndices = new int[d.VertexCount * K];
            d.Weights = new float[d.VertexCount * K];
            for (int v = 0; v < d.VertexCount; v++)
            {
                int b = game.MainBone;
                if (nearest) b = boneAt.MinBy(x => Vector3.DistanceSquared(x.Translation, d.Positions[v])).b;
                d.BoneIndices[v * K] = b; d.Weights[v * K] = 1;
            }
            fit.Meshes.Add(d);
        }
        fit.Notes.Add($"placement: {placed.Rule}");
        if (meshes.Count < src.Meshes.Count) fit.Notes.Add($"left out, the hat's wearer and not the hat: {string.Join(", ", src.Meshes.Except(meshes).Select(x => x.Name))}");
        fit.Notes.Add(nearest
            ? $"weights: each vertex follows the nearest of the item's {boneAt.Count} bones its own meshes use (for moving parts)"
            : $"weights: every vertex follows the item's main bone {game.MainBoneName} (rigid; moving parts such as a hookshot's chain and tip, a bow's string or a shield's straps move as one piece)");
        if (!placed.Confident) fit.Warnings.Add("Not sure which end of the model is the handle (the two ends look alike). Check the preview and use Flip if it's the wrong way round.");
        return fit;

        static Vector3 SafeNormal(Vector3 n) => n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
    }

    // ------------------------------------------------------------------ prepare + build

    public sealed record Result(ImportOutput Output, ImportPlan Plan, Placement Placed, List<SwapNote> Check, string? PairedLine);

    /// The plan (placed, weighted, materials decided) for the preview and the build.
    public static ImportPlan Prepare(Studio studio, SourceModel? loaded, string sourceFile, string romfsPath, ItemPlacement p, bool keepColours,
                                     IProgress<(double, string)>? progress, out Placement placed)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Set the game dump in Settings first; game model names live there.");
        var raw = studio.Vanilla?.Read(romfsPath) ?? throw new FileNotFoundException($"{romfsPath} isn't in the game dump.");
        var game = ReadGame(studio.Game.Decompress(raw, romfsPath));
        Placement? got = null;
        var plan = ImportPipeline.Prepare(studio, loaded, sourceFile, romfsPath, progress, madeFrom: null, keepFileColors: keepColours,
            rigidFit: (src, target, _) => RigidFit(src, target, Path.GetFileName(romfsPath).Split('.')[0], game, p, out got), item: p.Clone());
        placed = got!;
        return plan;
    }

    /// The item's model built into <paramref name="modRomfs"/> (with its textures and build record), checked against
    /// the game's item. <paramref name="sheath"/>: the item's sheath actor, said in one line (it stays the game's own).
    public static Result Build(Studio studio, SourceModel? loaded, string sourceFile, string romfsPath, ItemPlacement p, bool keepColours, string modRomfs,
                               IProgress<(double, string)>? progress = null, string? sheath = null)
    {
        var plan = Prepare(studio, loaded, sourceFile, romfsPath, p, keepColours, progress == null ? null : new SyncProgress<(double, string)>(x => progress.Report((x.Item1 * 0.4, x.Item2))), out var placed);
        return Build(studio, plan, placed, modRomfs, progress, sheath);
    }

    public static Result Build(Studio studio, ImportPlan plan, Placement placed, string modRomfs, IProgress<(double, string)>? progress = null, string? sheath = null)
    {
        int tris = Triangles(plan);
        var output = ImportPipeline.Build(studio, plan, tris, modRomfs, keepGameHead: false,
            progress == null ? null : new SyncProgress<(double, string)>(x => progress.Report((0.4 + x.Item1 * 0.6, x.Item2))), physics: false);
        // textures count when the game has them or this build wrote them into the mod
        bool TextureThere(string t) => studio.Vanilla?.Exists(t) == true || File.Exists(Path.Combine(modRomfs, t.Replace('/', Path.DirectorySeparatorChar)));
        var check = ItemSwap.Check(plan.TemplatePlain, studio.Game.Decompress(File.ReadAllBytes(output.ModelFile), plan.RomfsPath), TextureThere);
        string? paired = sheath != null
            ? $"The sheath ({sheath}) stays the game's own; add a second file for it to replace it too."
            : null;
        return new(output, plan, placed, check, paired);
    }

    /// All triangles at every level when the model is light enough for the item (within the game's hard limit for
    /// it); otherwise reduced to the recommended count. The levels are as many as the game's item has.
    public static int Triangles(ImportPlan plan)
    {
        int src = plan.SourceTriangles;
        return src <= plan.Budget.HardMaxTriangles ? src : Math.Max(1, plan.Budget.RecommendedTriangles);
    }

    /// The placement a mod's record keeps for <paramref name="romfsPath"/> (null: none, or not an item import).
    public static ItemPlacement? Recorded(string modFolder, string romfsPath) =>
        BuildRecords.ForMod(modFolder).GetValueOrDefault(romfsPath)?.Build?.Item?.Clone();
}
