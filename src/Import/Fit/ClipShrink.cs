using System.Numerics;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;
using static OotModStudio.Catalog.ActorPacks;   // Doc, Merged, Put, Clone, WriteSarc

namespace OotModStudio.Import.Fit;

/// THE GEAR FIT: "drawn slimmer while the gauntlets / boots are worn" (2026-12-02, the owner's adult Ruto report). The
/// body keeps the shape it was made with whenever the gear is off; while a piece is worn the game draws a slimmer copy
/// of the body's affected part instead:
///  * the ORIGINAL faces of the affected part go into the piece's hide group (G_Glove / G_Boots, as ClipFix's hide), so
///    they disappear exactly while a gauntlet / boot is worn and come back when it isn't;
///  * a SHRUNK copy of those faces is added to a copy of that piece's own armour model, which the mod ships under the
///    wearer's model project (Model/&lt;project&gt;.&lt;fmdb&gt;_GearFit_&lt;piece&gt;.bfres.zs) and names in that armour actor's
///    ModelInfo (Pack/Actor/Armor_Adult_Gauntlet_Silver.pack.zs ...). The armour actor is drawn only while worn, so its
///    copy is too. The game's own armour meshes are kept as they are (items keep their looks); the item pickups and the
///    inventory have packs of their own and keep the game's model.
/// Why this mechanism (read from the game's packs, GearFitProbe): the player's EquipmentUserParam names a default armour
/// only for the head (HeadArmorDefaultActorName); there is no "bare hands" or "bare feet" armour whose hide list could
/// hide a copy when nothing is worn, and Armor_Adult_Normal is the tunic slot (worn with or without gauntlets). Every
/// worn gauntlet and boot is its own actor whose ModelInfo names its model; the tunics' copies already use the same
/// repointing (ImportTunics). Each gauntlet and boot has its own model (Silver and Golden differ in vertex counts and
/// parts; Iron and Hover share no shape), so there is one copy per piece, fitted to that piece.
///
/// THE SHRINK, per piece, per body vertex (bind space, radially toward the limb's bone line, as ClipCheck measures):
///  * in the piece's footprint in every pose and less than <see cref="ClearM"/> under its surface: moved in by its
///    deepest depth + 2 mm, so it ends 2 mm inside the piece;
///  * in the band just inside the open rim (the ray through it meets the piece in every pose, the rays 6 mm along the
///    limb don't): the same, faded out along the limb over <see cref="BandM"/> from the footprint's edge (a smooth step,
///    so the copy meets the unshrunk body at the rim without a step); outside the rim nothing moves;
///  * fins and ruffles through by up to <see cref="FoldMaxM"/> (70 mm) are folded flat onto the limb inside the piece
///    by the same move (never closer than 4 mm to the bone line); a body part through by more than 70 mm anywhere is
///    left whole as it is and listed "too large to fix automatically", so a part is never half folded;
///  * the gauntlets' own gloved hand replaces the hand (ClipFix), so the hand is never shrunk; faces wholly under the
///    piece are hidden (ClipFix) and need no copy.
/// Re-checked with the piece after the move (up to three passes); what still stands out is said in the list.
public static class ClipShrink
{
    public const float ClearM = 0.002f, BandM = 0.012f, FoldMaxM = 0.070f, MinRadiusM = 0.004f;
    /// The name part of a body copy's shapes in an armour copy, and of the armour copy's model name.
    public const string Tag = "_GearFit";

    public sealed class PieceFit
    {
        public required WornPiece Piece { get; init; }
        public required string Group { get; init; }
        /// The armour actor this piece is (Armor_Adult_Gauntlet_Silver ...).
        public required string Actor { get; init; }
        /// Per body mesh: vertex -> its bind position in the copy (body space).
        public Dictionary<int, Dictionary<int, Vector3>> Moved { get; } = [];
        public float MaxMm { get; set; }
        /// Deepest still through after the fit (any pose, the parts it fitted), mm.
        public float LeftMm { get; set; }
        /// Per part: through before (the parts the fit moved).
        public Dictionary<string, float> FittedParts { get; } = new(StringComparer.Ordinal);
        /// Per part: too deep to fit automatically (its depth, mm).
        public Dictionary<string, float> TooLarge { get; } = new(StringComparer.Ordinal);
        public int Vertices => Moved.Sum(kv => kv.Value.Count);
    }

    /// The armour actors the fit can give a copy (a mod's earlier copy is taken back when nothing is to fit).
    public static readonly string[] Actors = ["Armor_Adult_Gauntlet_Silver", "Armor_Adult_Gauntlet_Gold", "Armor_Adult_HeavyBoot", "Armor_Adult_HoverBoot"];

    /// The list's words for what the fit did (each clip's outcome), and its steps for the side-file.
    public static void Say(ClipReport report, IReadOnlyList<PieceFit> fits, List<ImportAdjust.Step> steps)
    {
        var body = report.Body;
        foreach (var f in fits)
        {
            var pr = report.Pieces.First(p => ReferenceEquals(p.Piece, f.Piece));
            string words = f.Piece.Kind == PieceKind.Gauntlets ? "gauntlets" : "boots";
            foreach (var c in pr.Clips.Where(c => c.Verdict is not (ClipVerdict.HandReplaced or ClipVerdict.Ignored or ClipVerdict.Hidden)))
            {
                if (f.TooLarge.TryGetValue(c.Part, out float mm))
                {
                    c.Verdict = ClipVerdict.TooDeep;
                    c.Outcome = $"too large to fix automatically ({mm:0} mm, {(mm > FoldMaxM * 1000 ? $"over {FoldMaxM * 1000:0} mm" : "a slimmer copy would still stand out of the piece there")}): the {c.Part.ToLowerInvariant()} is left as it is while the {f.Piece.Name} are worn; adjust it in Blender (or with the Adjust tools when they exist)";
                }
                else if (f.FittedParts.ContainsKey(c.Part))
                {
                    c.Verdict = ClipVerdict.Slimmer;
                    c.Outcome = $"fixed: drawn slimmer while the {words} are worn (moved in up to {f.MaxMm:0} mm{(c.MaxMm > 15 ? ", fins folded flat inside" : "")}; unchanged without them)"
                              + (f.LeftMm > ClipCheck.ThroughM * 1000 ? $"; still {f.LeftMm:0} mm through the {f.Piece.Name} at the rim in some poses" : "");
                }
            }
            if (f.Vertices > 0)
                steps.Add(new ImportAdjust.Step
                {
                    Id = $"fit|{f.Piece.Name}", What = $"draw a slimmer copy of the skin through the {f.Piece.Name} while they are worn (the {f.Group} faces hidden, a copy in their own model)",
                    Where = string.Join(", ", f.FittedParts.Keys.Order(StringComparer.Ordinal)), Mm = f.MaxMm,
                    Vertices = f.Moved.ToDictionary(kv => body.Meshes[kv.Key].Name, kv => kv.Value.Count),
                });
        }
    }

    public static string? ActorOf(WornPiece p) => p.Name switch
    {
        "Silver Gauntlets" => GameDrawModel.GauntletActor(Gauntlets.Silver), "Golden Gauntlets" => GameDrawModel.GauntletActor(Gauntlets.Golden),
        "Iron Boots" => GameDrawModel.BootActor(Boots.Iron), "Hover Boots" => GameDrawModel.BootActor(Boots.Hover), _ => null,
    };

    /// The fit of every gauntlet and boot of <paramref name="report"/> (after ClipFix.Decide, whose hidden vertices and
    /// hands are left out). <paramref name="recheck"/>: one piece against a body with vertices moved.
    public static List<PieceFit> Decide(ClipReport report, ClipFix.Plan hide, Func<PreviewModel, WornPiece, PieceResult> recheck, IReadOnlyCollection<string> removed)
    {
        var res = new List<PieceFit>();
        var body = report.Body;
        var axes = ClipCheck.Axes.Of(body);
        var bind = body.Bones.Select(b => b.BindWorld).ToArray();
        foreach (var pr in report.Pieces.Where(p => p.Piece.HideGroup is "G_Glove" or "G_Boots" && p.Piece.Kind is PieceKind.Gauntlets or PieceKind.Boots))
        {
            if (ActorOf(pr.Piece) is not { } actor || removed.Contains($"fit|{pr.Piece.Name}")) continue;
            var g = hide.Groups.FirstOrDefault(x => x.Group == pr.Piece.HideGroup);
            var fit = new PieceFit { Piece = pr.Piece, Group = pr.Piece.HideGroup!, Actor = actor };
            // parts too deep anywhere are left whole
            foreach (var c in pr.Clips.Where(c => c.Verdict is not (ClipVerdict.HandReplaced or ClipVerdict.Ignored or ClipVerdict.Hidden)))
                if (c.MaxMm > FoldMaxM * 1000) fit.TooLarge[c.Part] = c.MaxMm;
            bool Skip(int k, int v) =>
                (pr.Hand != null && pr.Hand[k][v]) || (g != null && g.HiddenVertices.TryGetValue(k, out var hs) && hs.Contains(v) && pr.UnderAll[k][v])
                || fit.TooLarge.ContainsKey(ClipCheck.PartName(body, ClipCheck.Dominant(body.Meshes[k], v)));
            // the footprint's extent along each line (bind space), for the band's fade
            var foot = new Dictionary<int, List<float>>();
            var want = new Dictionary<(int K, int V), float>();
            for (int k = 0; k < body.Meshes.Count; k++)
                for (int v = 0; v < body.Meshes[k].Positions.Length; v++)
                    if (pr.InFootAll[k][v] && !Skip(k, v))
                    {
                        int b = axes.BoneOf(body.Meshes[k], v); if (b < 0) continue;
                        (foot.TryGetValue(b, out var l) ? l : foot[b] = []).Add(Along(body.Meshes[k].Positions[v], axes, b, bind));
                        if (pr.Depth[k][v] > -ClearM) want[(k, v)] = pr.Depth[k][v] + ClearM;
                    }
            foreach (var l in foot.Values) l.Sort();
            for (int k = 0; k < body.Meshes.Count; k++)
                for (int v = 0; v < body.Meshes[k].Positions.Length; v++)
                {
                    if (pr.InFootAll[k][v] || !pr.CentreAll[k][v] || !(pr.CentreDepth[k][v] > -ClearM) || Skip(k, v)) continue;
                    int b = axes.BoneOf(body.Meshes[k], v);
                    if (b < 0 || !foot.TryGetValue(b, out var l) || l.Count == 0) continue;
                    float t = Along(body.Meshes[k].Positions[v], axes, b, bind);
                    float d = Nearest(l, t);
                    float f = 1 - SmoothStep(d / BandM);
                    if (f > 0.01f) want[(k, v)] = (pr.CentreDepth[k][v] + ClearM) * f;
                }
            // move, re-check, move again what is still through (three passes at most)
            var current = new Dictionary<(int K, int V), Vector3>();
            void Apply(IEnumerable<KeyValuePair<(int K, int V), float>> amounts)
            {
                foreach (var ((k, v), s) in amounts)
                {
                    if (s <= 0.0002f) continue;
                    var from = current.TryGetValue((k, v), out var c) ? c : body.Meshes[k].Positions[v];
                    int b = axes.BoneOf(body.Meshes[k], v); if (b < 0) continue;
                    var (a0, a1) = axes.Line(b, bind);
                    var ax = a1 - a0; float t = ax.LengthSquared() > 1e-10f ? Math.Clamp(Vector3.Dot(from - a0, ax) / ax.LengthSquared(), -0.25f, 1.25f) : 0;
                    var rv = from - (a0 + ax * t); float rb = rv.Length();
                    float done = Vector3.Distance(from, body.Meshes[k].Positions[v]);
                    float move = MathF.Min(MathF.Min(s, FoldMaxM + ClearM - done), rb - MinRadiusM);
                    if (move <= 0.0002f) continue;
                    current[(k, v)] = from - rv / rb * move;
                }
            }
            Apply(want);
            PieceResult? again = null;
            for (int pass = 0; pass < 3 && current.Count > 0; pass++)
            {
                again = recheck(With(body, current), pr.Piece);
                var more = new Dictionary<(int K, int V), float>();
                foreach (var (k, v) in current.Keys)
                    if (again.InFootAll[k][v] && again.Depth[k][v] > -ClearM / 2) more[(k, v)] = again.Depth[k][v] + ClearM;
                if (more.Count == 0) break;
                Apply(more);
                again = null;
            }
            if (current.Count == 0) { res.Add(fit); continue; }
            again ??= recheck(With(body, current), pr.Piece);
            // a part still through by more than 15 mm after the fit isn't one a slimmer copy cures (the piece is too
            // small or too short there): its vertices go back, and it is listed too large, never left half folded
            var bad = again.Clips.Where(c => c.Verdict != ClipVerdict.HandReplaced && c.MaxMm > ClipFix.AutoDeepM * 1000).Select(c => c.Part).ToHashSet(StringComparer.Ordinal);
            if (bad.Count > 0)
            {
                foreach (var part in bad) fit.TooLarge[part] = pr.Clips.Where(c => c.Part == part).Select(c => c.MaxMm).DefaultIfEmpty(again.Clips.Where(c => c.Part == part).Max(c => c.MaxMm)).Max();
                foreach (var key in current.Keys.Where(x => bad.Contains(ClipCheck.PartName(body, ClipCheck.Dominant(body.Meshes[x.K], x.V)))).ToList()) current.Remove(key);
                if (current.Count == 0) { res.Add(fit); continue; }
                again = recheck(With(body, current), pr.Piece);
            }
            foreach (var ((k, v), p) in current)
            {
                (fit.Moved.TryGetValue(k, out var m) ? m : fit.Moved[k] = [])[v] = p;
                fit.MaxMm = MathF.Max(fit.MaxMm, Vector3.Distance(p, body.Meshes[k].Positions[v]) * 1000);
            }
            foreach (var c in pr.Clips.Where(c => !fit.TooLarge.ContainsKey(c.Part) && c.Verdict is not (ClipVerdict.HandReplaced or ClipVerdict.Ignored)))
                if (c.Patch.Any(x => current.ContainsKey(x))) fit.FittedParts[c.Part] = c.MaxMm;
            foreach (var c in again.Clips.Where(c => c.Verdict != ClipVerdict.HandReplaced && !fit.TooLarge.ContainsKey(c.Part)))
                fit.LeftMm = MathF.Max(fit.LeftMm, c.MaxMm);
            res.Add(fit);
        }
        return res;
    }

    static float Along(Vector3 p, ClipCheck.Axes axes, int b, Matrix4x4[] bind)
    {
        var (a0, a1) = axes.Line(b, bind);
        var ax = a1 - a0; float len = ax.Length();
        return len > 1e-5f ? Vector3.Dot(p - a0, ax / len) : 0;
    }

    static float Nearest(List<float> sorted, float t)
    {
        int i = sorted.BinarySearch(t); if (i >= 0) return 0;
        i = ~i;
        float d = float.MaxValue;
        if (i < sorted.Count) d = sorted[i] - t;
        if (i > 0) d = MathF.Min(d, t - sorted[i - 1]);
        return d;
    }

    static float SmoothStep(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    /// A copy of <paramref name="m"/> with vertices moved (bind positions).
    public static PreviewModel With(PreviewModel m, IReadOnlyDictionary<(int K, int V), Vector3> moved)
    {
        var c = new PreviewModel { Name = m.Name };
        c.Bones.AddRange(m.Bones); foreach (var kv in m.BoneIndex) c.BoneIndex[kv.Key] = kv.Value; c.Materials.AddRange(m.Materials);
        var byMesh = moved.GroupBy(x => x.Key.K).ToDictionary(g => g.Key, g => g.ToList());
        for (int k = 0; k < m.Meshes.Count; k++)
        {
            var me = m.Meshes[k];
            if (!byMesh.TryGetValue(k, out var mv)) { c.Meshes.Add(me); continue; }
            var pos = (Vector3[])me.Positions.Clone();
            foreach (var ((_, v), p) in mv) pos[v] = p;
            c.Meshes.Add(new PreviewMesh { Name = me.Name, Material = me.Material, Positions = pos, Normals = me.Normals, Uv0 = me.Uv0, Indices = me.Indices, Lods = me.Lods, Colours = me.Colours, Influences = me.Influences, Bones = me.Bones, Weights = me.Weights, Visible = me.Visible });
        }
        return c;
    }

    /// The vertices whose faces go into each group because a copy replaces them while the piece is worn (any piece of
    /// the group moved them): ClipFix.Write hides every face with a corner in this set.
    public static Dictionary<string, Dictionary<int, HashSet<int>>> Replaced(IEnumerable<PieceFit> fits)
    {
        var res = new Dictionary<string, Dictionary<int, HashSet<int>>>(StringComparer.Ordinal);
        foreach (var f in fits)
        {
            if (!res.TryGetValue(f.Group, out var g)) res[f.Group] = g = [];
            foreach (var (k, vs) in f.Moved) (g.TryGetValue(k, out var s) ? s : g[k] = []).UnionWith(vs.Keys);
        }
        return res;
    }

    // ------------------------------------------------------------------ the armour copies

    /// "Model/&lt;project&gt;.&lt;fmdb&gt;_GearFit_Gauntlet_Silver.bfres.zs" for a wearer's model path.
    public static (string Project, string Fmdb, string Path) CopyName(string wearerModel, string actor)
    {
        var parts = Path.GetFileName(wearerModel).Split('.');
        string project = parts[0], fmdb = (parts.Length > 2 ? parts[1] : parts[0]) + Tag + "_" + actor.Replace("Armor_Adult_", "", StringComparison.Ordinal);
        return (project, fmdb, ResourcePaths.Model(project, fmdb));
    }

    /// True for a shape a gear fit added to an armour model (the body's slimmer copy): not part of the piece.
    public static bool IsCopyShape(string name) => name.Contains(Tag + "__", StringComparison.Ordinal) || name.EndsWith(Tag, StringComparison.Ordinal);

    /// The piece's armour model with the body's slimmer copy added: the game's armour model (<paramref name="armour"/>)
    /// as it is, plus, per touched body shape, the faces <paramref name="copyFaces"/> names (per LOD), their vertices at
    /// <paramref name="fit"/>'s positions, expressed in the armour's bind space so that, bound to the wearer by bone
    /// name as the game binds armour, they sit where the body's would; each with a copy of an armour material that
    /// reads the body's textures. Null when nothing is to be copied.
    public static byte[]? WriteCopy(byte[] armour, (string Project, string Fmdb, string Path) name, byte[] bodyPlain, PreviewModel body, PieceFit fit,
                                    IReadOnlyDictionary<int, List<List<uint>>> copyFaces, ICollection<string> notes, IReadOnlyList<Matrix4x4[]>? poseWorlds = null)
    {
        if (copyFaces.Count == 0) return null;
        var tpl = new BfresBuilder.Template(armour);
        var btpl = new BfresBuilder.Template(bodyPlain);
        var shapes = BfresBuilder.ReadShapes(bodyPlain).ToDictionary(s => s.Name, StringComparer.Ordinal);
        var req = new BuildRequest { TemplateBfres = armour, RomfsPath = name.Path, KeepPartNames = true };
        var mats = new MaterialPlan();
        var entries = new Dictionary<string, int>(StringComparer.Ordinal);
        // armour bone for each body bone: the bone itself, else its nearest ancestor the armour draws with
        var armourBone = new int[body.Bones.Count]; var followed = new int[body.Bones.Count];
        for (int b = 0; b < body.Bones.Count; b++)
        {
            armourBone[b] = -1; followed[b] = -1;
            for (int p = b; p >= 0; p = body.Bones[p].Parent)
            {
                int a = Array.IndexOf(tpl.BoneNames, body.Bones[p].Name);
                if (a >= 0 && tpl.SmoothIndexFor(a, out int used) >= 0 && used == a) { armourBone[b] = a; followed[b] = p; break; }
            }
        }
        // a bone above every bone the piece draws with (the upper arm over a gauntlet): its main line down that does
        for (int b = 0; b < body.Bones.Count; b++)
        {
            if (armourBone[b] >= 0) continue;
            var queue = new Queue<int>(); queue.Enqueue(b);
            while (queue.Count > 0 && armourBone[b] < 0)
            {
                int c = queue.Dequeue();
                for (int d = 0; d < body.Bones.Count; d++)
                    if (body.Bones[d].Parent == c)
                    {
                        int a = Array.IndexOf(tpl.BoneNames, body.Bones[d].Name);
                        if (a >= 0 && tpl.SmoothIndexFor(a, out int used) >= 0 && used == a) { armourBone[b] = a; followed[b] = d; break; }
                        queue.Enqueue(d);
                    }
            }
        }
        float worst = 0;
        foreach (var (k, lods) in copyFaces.OrderBy(kv => body.Meshes[kv.Key].Name, StringComparer.Ordinal))
        {
            string shapeName = body.Meshes[k].Name;
            if (!shapes.TryGetValue(shapeName, out var sm)) { notes.Add($"gear fit: {shapeName} isn't a shape of the written model; not copied"); continue; }
            var src = sm.Mesh.Mesh;
            if (src.Positions.Length != body.Meshes[k].Positions.Length) { notes.Add($"gear fit: {shapeName}: the vertex count differs from the checked model; not copied"); continue; }
            // the vertices the copy uses, renumbered
            var order = Order(lods);
            var map = new Dictionary<uint, uint>();
            for (int j = 0; j < order.Length; j++) map[(uint)order[j]] = (uint)j;
            int n = order.Length;
            if (n == 0) continue;
            var md = new MeshData
            {
                Name = (shapeName.IndexOf("__", StringComparison.Ordinal) is int us && us > 0 ? shapeName[..us] : shapeName) + Tag,
                Positions = new Vector3[n], Normals = new Vector3[n], Uv0 = new Vector2[n],
                Tangents = src.Tangents != null ? new Vector4[n] : null, Uv1 = src.Uv1 != null ? new Vector2[n] : null, Colors = src.Colors != null ? new Vector4[n] : null,
                BoneIndices = new int[n * MeshData.MaxInfluences], Weights = new float[n * MeshData.MaxInfluences],
            };
            foreach (var (ename, vals) in src.Extra) md.Extra[ename] = order.Select(v => vals[v]).ToArray();
            foreach (var (an, o) in src.Origins) md.Origins[an] = o;
            fit.Moved.TryGetValue(k, out var moved);
            for (int j = 0; j < n; j++)
            {
                int v = order[j];
                var pos = moved != null && moved.TryGetValue(v, out var mp) ? mp : src.Positions[v];
                // M = sum w_i * (armour inverse bind of a_i * the wearer bone's world at the body's bind, armour scale)
                Matrix4x4 M = default; float ws = 0;
                for (int i = 0; i < MeshData.MaxInfluences; i++)
                {
                    float w = src.Weights[v * MeshData.MaxInfluences + i];
                    int b = src.BoneIndices[v * MeshData.MaxInfluences + i];
                    if (w <= 0 || b < 0 || b >= armourBone.Length || armourBone[b] < 0) continue;
                    int a = armourBone[b];
                    Matrix4x4.Decompose(btpl.BindWorld[followed[b]], out _, out var r, out var t);
                    var world = Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);   // the game's RotTrans (armour scale 1)
                    M += (tpl.InvBind[a] * world) * w; ws += w;
                    md.BoneIndices[j * MeshData.MaxInfluences + i] = a; md.Weights[j * MeshData.MaxInfluences + i] = w;
                }
                // the slots without a weight point at the vertex's first bone (a weightless slot still names a bone)
                int first = -1;
                for (int i = 0; i < MeshData.MaxInfluences && first < 0; i++) if (md.Weights[j * MeshData.MaxInfluences + i] > 0) first = md.BoneIndices[j * MeshData.MaxInfluences + i];
                for (int i = 0; i < MeshData.MaxInfluences; i++) if (!(md.Weights[j * MeshData.MaxInfluences + i] > 0)) md.BoneIndices[j * MeshData.MaxInfluences + i] = Math.Max(first, 0);
                if (ws <= 0 || !Matrix4x4.Invert(M * (1 / ws), out var inv)) { inv = Matrix4x4.Identity; worst = float.PositiveInfinity; }
                md.Positions[j] = Vector3.Transform(pos, inv);
                // the wearer's bind and the piece's differ (adult Ruto's arms rest 45° from Link's), so a vertex weighed to
                // two bones can't sit exactly where the body's does in every pose: the place that is nearest over the
                // checked poses and the bind pose together (least squares), instead of exact at the bind pose alone
                if (poseWorlds is { Count: > 0 } && ws > 0)
                {
                    var A = new Matrix4x4(); Vector3 rhs = default;
                    foreach (var pw in poseWorlds.Prepend(null))
                    {
                        Matrix4x4 Mp = default; Vector3 target = default; float tw = 0;
                        for (int i = 0; i < MeshData.MaxInfluences; i++)
                        {
                            float w = src.Weights[v * MeshData.MaxInfluences + i];
                            int b = src.BoneIndices[v * MeshData.MaxInfluences + i];
                            if (w <= 0 || b < 0 || b >= armourBone.Length || armourBone[b] < 0 || b >= body.Bones.Count) continue;
                            var bw = pw == null ? body.Bones[followed[b]].BindWorld : pw[followed[b]];
                            Matrix4x4.Decompose(bw, out _, out var r, out var t);
                            Mp += (tpl.InvBind[armourBone[b]] * (Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t))) * w;
                            var own = pw == null ? body.Bones[b].BindWorld : pw[b];
                            target += Vector3.Transform(pos, body.Bones[b].InverseBind * own) * w; tw += w;
                        }
                        Mp *= 1 / tw; target /= tw;
                        var R = new Matrix4x4(Mp.M11, Mp.M12, Mp.M13, 0, Mp.M21, Mp.M22, Mp.M23, 0, Mp.M31, Mp.M32, Mp.M33, 0, 0, 0, 0, 0);
                        A += R * Matrix4x4.Transpose(R);
                        rhs += Vector3.TransformNormal(target - Mp.Translation, Matrix4x4.Transpose(R));
                    }
                    A.M44 = 1;
                    if (Matrix4x4.Invert(A, out var Ai)) md.Positions[j] = Vector3.TransformNormal(rhs, Ai);
                }
                md.Normals[j] = Vector3.Normalize(Vector3.TransformNormal(src.Normals[v], inv));
                if (md.Tangents != null) { var tv = src.Tangents![v]; var t3 = Vector3.TransformNormal(new Vector3(tv.X, tv.Y, tv.Z), inv); md.Tangents[j] = new Vector4(t3.LengthSquared() > 0 ? Vector3.Normalize(t3) : t3, tv.W); }
                md.Uv0[j] = src.Uv0[v];
                if (md.Uv1 != null) md.Uv1[j] = src.Uv1![v];
                if (md.Colors != null) md.Colors[j] = src.Colors![v];
            }
            md.Material = MatEntry(sm.Material);
            var lm = new LodMesh { Mesh = md };
            var lod0 = lods[0].Select(i => map[i]).ToArray();
            foreach (var l in lods) lm.Lods.Add(l.Count > 0 ? l.Select(i => map[i]).ToArray() : [lod0[0], lod0[0], lod0[0]]);
            md.Indices = lm.Lods[0];
            req.Meshes.Add(lm);
        }
        if (req.Meshes.Count == 0) return null;
        req.Materials = mats;
        var built = new BfresBuilder().Build(req);
        foreach (var w in built.Warnings) notes.Add("gear fit: " + w);
        if (float.IsInfinity(worst)) notes.Add($"gear fit: {fit.Piece.Name}: some vertices have no bone the piece moves; they keep their bind place");
        return Swap.BfresNames.Rename(built.Bfres, $"{name.Project}.{name.Fmdb}", name.Fmdb);

        int MatEntry(string bodyMaterial)
        {
            if (entries.TryGetValue(bodyMaterial, out int e)) return e;
            int bm = btpl.MaterialIndex(bodyMaterial);
            var bkeys = bm >= 0 ? btpl.SamplerKeys(bm) : [];
            var brefs = bm >= 0 ? btpl.Res.Models[0].Materials[bm].TextureRefs ?? [] : [];
            var bodyTex = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < bkeys.Count && i < brefs.Count; i++) bodyTex[bkeys[i]] = brefs[i];
            // the armour material whose texture slots the body's fill best (its own maps where the body has none)
            int best = -1, bestScore = int.MinValue;
            for (int m = 0; m < tpl.MaterialNames.Count; m++)
            {
                if (!tpl.Shapes.Any(s => s.MaterialIndex == m && s.Skin >= 2)) continue;
                var keys = tpl.SamplerKeys(m);
                int score = keys.Count(bodyTex.ContainsKey) * 2 - keys.Count(x => !bodyTex.ContainsKey(x))
                          - (tpl.MaterialNames[m].Contains("Alpha", StringComparison.OrdinalIgnoreCase) || tpl.MaterialNames[m].Contains("TransParent", StringComparison.OrdinalIgnoreCase) ? 10 : 0)
                          + (tpl.MaterialNames[m] is "Mt_Glove" or "Mt_Boots" or "Mt_Leather" ? 1 : 0);
                if (score > bestScore) { bestScore = score; best = m; }
            }
            if (best < 0) best = tpl.Shapes.OrderByDescending(s => s.VertexCount).First().MaterialIndex;
            var r = new ResolvedMaterial { Name = $"{bodyMaterial} gear fit", Borrowed = tpl.MaterialNames[best], BaseColour = RgbaImage.Solid(128, 128, 128), BaseFrom = BaseColourSource.Game };
            foreach (var key in tpl.SamplerKeys(best))
                r.Slots.Add(new SlotPlan { Sampler = key, Source = SlotSource.Keep, TextureName = bodyTex.GetValueOrDefault(key) });
            var missing = tpl.SamplerKeys(best).Where(x => !bodyTex.ContainsKey(x)).ToList();
            notes.Add($"gear fit: {fit.Piece.Name}: the slimmer copy of {bodyMaterial} draws with a copy of the piece's {tpl.MaterialNames[best]} reading the body's textures" + (missing.Count > 0 ? $" (its own {string.Join(", ", missing)} kept: the body has none there)" : ""));
            mats.Materials.Add(r);
            return entries[bodyMaterial] = mats.Materials.Count - 1;
        }
    }

    /// The body vertices a copy shape holds, in its order (first use in the LOD lists): copy vertex j is body vertex
    /// Order[j].
    public static int[] Order(List<List<uint>> lods)
    {
        var seen = new HashSet<uint>(); var res = new List<int>();
        foreach (var l in lods) foreach (var i in l) if (seen.Add(i)) res.Add((int)i);
        return res.ToArray();
    }

    /// The faces (per touched body mesh, per LOD) a piece's copy draws: those ClipFix.Write hides because a copy
    /// replaces them (a corner in <paramref name="replaced"/>), from the body's LOD index lists.
    public static Dictionary<int, List<List<uint>>> CopyFaces(byte[] bodyPlain, PreviewModel body, IReadOnlyDictionary<int, HashSet<int>> replaced)
    {
        var res = new Dictionary<int, List<List<uint>>>();
        var shapes = BfresBuilder.ReadShapes(bodyPlain).ToDictionary(s => s.Name, StringComparer.Ordinal);
        foreach (var (k, set) in replaced)
        {
            if (!shapes.TryGetValue(body.Meshes[k].Name, out var sm)) continue;
            var lods = sm.Mesh.Lods.Count > 0 ? sm.Mesh.Lods : [sm.Mesh.Mesh.Indices];
            var per = new List<List<uint>>();
            foreach (var idx in lods)
            {
                var l = new List<uint>();
                for (int t = 0; t + 2 < idx.Length; t += 3)
                    if (set.Contains((int)idx[t]) || set.Contains((int)idx[t + 1]) || set.Contains((int)idx[t + 2])) { l.Add(idx[t]); l.Add(idx[t + 1]); l.Add(idx[t + 2]); }
                per.Add(l);
            }
            if (per[0].Count > 0) res[k] = per;
        }
        return res;
    }

    /// The armour actor's pack with its ModelInfo naming <paramref name="name"/> (null: no change needed / no pack).
    public static byte[]? Repoint(string actor, (string Project, string Fmdb, string Path)? name, Func<string, byte[]?> read, Func<string, byte[]?> game)
    {
        string path = ResourcePaths.ActorPack(actor);
        if (read(path) is not { } plain) return null;
        var files = Containers.GameSarc.Read(plain);
        var ac = Merged(files, ResourcePaths.ActorParamMember(actor))?["Components"] as Dictionary<string, object?>;
        if (ac?.GetValueOrDefault("ModelInfoRef") is not string mr) return null;
        string member = ResourcePaths.Member(mr);
        if (Doc(files, member) is not { } doc0) return null;
        if (name is not { } nm)
        {
            // nothing to fit: a copy an earlier fit named goes back to the game's model
            if (doc0.GetValueOrDefault("FmdbName") is string f && f.Contains(Tag, StringComparison.Ordinal) && game(path) is { } gp)
            {
                var gfiles = Containers.GameSarc.Read(gp);
                if (Doc(gfiles, member) is { } gdoc) { var o = new Dictionary<string, byte[]>(files, StringComparer.Ordinal); Put(o, member, gdoc, files); return WriteSarc(plain, o); }
            }
            return null;
        }
        if (doc0.GetValueOrDefault("FmdbName") as string == nm.Fmdb && doc0.GetValueOrDefault("ModelProjectName") as string == nm.Project) return plain;   // already named: kept as it is (a rebuild that left it out lost it as a leftover)
        var doc = Clone(doc0);
        doc["FmdbName"] = nm.Fmdb; doc["ModelProjectName"] = nm.Project;
        var outFiles = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        Put(outFiles, member, doc, files);
        return WriteSarc(plain, outFiles);
    }
}
