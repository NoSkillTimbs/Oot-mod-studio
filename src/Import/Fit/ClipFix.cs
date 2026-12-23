using System.Numerics;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Write;
using OotModStudio.Preview;
using static OotModStudio.Catalog.ActorPacks;   // Doc, Merged, Put, Clone, WriteSarc

namespace OotModStudio.Import.Fit;

/// The automatic correction of the clip check's findings (design F4, decisions 7 and 8), only where it is safe, in
/// this order, per hide group the game already has (the gauntlets hide G_Glove, the boots G_Boots):
///  b. HIDE: the body's faces that lie fully under every piece hiding that group, in every checked pose (under the
///     piece's surface), go into that group: the shape is split by faces into its visible part (its own name and
///     material) and its hidden part (the same material copied under a new name the group lists). The game then hides
///     them exactly when the piece is worn and shows them again when it isn't. The look doesn't change: only faces that
///     can't be seen are hidden. When the gauntlet draws its own gloved hand (the game's do), the body's hand under it
///     is hidden the same way (as the game hides Link's own hands, G_Glove): no doubled hand.
///  c. PULL: a vertex through the piece by less than 6 mm, in the piece's footprint in every pose (for every piece of
///     the group), is moved in along the limb's radius by its depth + 2 mm (at most 6 mm), so it ends under the piece
///     in every checked pose; a vertex that still isn't under every piece in every pose after the move is put back.
///     The faces that are then fully under are hidden by (b).
///  d. Anything deeper than 15 mm, or whose fix changes the look (a hideable patch standing out 6-15 mm), is left
///     as it is and listed with a plain sentence and the ways forward; Fix (the user's choice, kept as "approved" in
///     the side-file) hides a hideable patch, at the cost of the piece's surface showing where the skin stood out.
/// Items with no hide group (the hood, back items, the mod's own covers, a game tunic) are never changed here: items
/// keep their looks (a rule of the app) and the body keeps its shape.
/// With nothing to fix the model's bytes are not touched.
public static class ClipFix
{
    public const float PullMaxM = 0.006f, PullClearM = 0.002f, AutoDeepM = 0.015f;

    public sealed class Options
    {
        public bool Hide { get; init; } = true;
        /// Pull every clip shallower than 6 mm in (--clip-pull). Off: only the clips the user chose "Pull in" on
        /// ("pull|&lt;clip id&gt;" in <see cref="Approved"/>), when the fix runs at all (Hide or Pull on).
        public bool Pull { get; init; }
        public IReadOnlyCollection<string> Removed { get; init; } = [];
        public IReadOnlyCollection<string> Approved { get; init; } = [];
        public IReadOnlyCollection<string> Ignored { get; init; } = [];
    }

    /// One group's decision on the model: faces hidden and vertices moved, by mesh index of the checked body.
    public sealed class GroupFix
    {
        public required string Group { get; init; }
        public required string Short { get; init; }
        public Dictionary<int, HashSet<int>> HiddenVertices { get; } = [];   // eligible to hide (under, hand or approved)
        public Dictionary<int, Dictionary<int, Vector3>> Moved { get; } = [];   // bind-space new positions
        public int HandVertices, UnderVertices, ApprovedVertices;
        public float PullMaxMm;
    }

    public sealed class Plan
    {
        public List<GroupFix> Groups { get; } = [];
        public List<ImportAdjust.Step> Steps { get; } = [];
        public bool Any => Groups.Any(g => g.HiddenVertices.Count > 0 || g.Moved.Count > 0);
    }

    /// Decides the fix on <paramref name="report"/> (sets each clip's verdict and outcome), re-checking moved vertices
    /// with <paramref name="recheck"/> (the pieces of a group on a body with those vertices moved; null: no pull).
    public static Plan Decide(ClipReport report, IReadOnlyList<CheckPose> poses, Options opt, Func<PreviewModel, IReadOnlyList<WornPiece>, ClipReport>? recheck)
    {
        var plan = new Plan();
        var body = report.Body;
        foreach (var grp in report.Pieces.Where(p => p.Piece.HideGroup is "G_Glove" or "G_Boots").GroupBy(p => p.Piece.HideGroup!))
        {
            var prs = grp.ToList();
            var g = new GroupFix { Group = grp.Key, Short = grp.Key == "G_Glove" ? "Glove" : "Boots" };
            string words = grp.Key == "G_Glove" ? "the gauntlets" : "the boots";
            // (c) pull: through by less than 6 mm, in every piece's footprint in every pose; every such vertex with
            // --clip-pull, else only those of the clips the user chose "Pull in" on (it changes the model slightly when
            // the gear is off, so it is never automatic: integration pass 3)
            var pullChosen = opt.Hide || opt.Pull ? prs.SelectMany(p => p.Clips).Where(c => opt.Approved.Contains(PullId(c.Id))).SelectMany(c => c.Patch).ToHashSet() : [];
            if ((opt.Pull || pullChosen.Count > 0) && recheck != null && !opt.Removed.Contains($"pull|{g.Group}"))
            {
                var axes = ClipCheck.Axes.Of(body);
                var bind = body.Bones.Select(b => b.BindWorld).ToArray();
                var moved = new Dictionary<int, Dictionary<int, Vector3>>();
                for (int k = 0; k < body.Meshes.Count; k++)
                    for (int v = 0; v < body.Meshes[k].Positions.Length; v++)
                    {
                        float d = prs.Max(p => p.Depth[k][v]);
                        if (!(d > ClipCheck.ThroughM) || d >= PullMaxM || !prs.All(p => p.InFootAll[k][v])) continue;
                        if (!opt.Pull && !pullChosen.Contains((k, v))) continue;
                        if (prs.Any(p => p.Hand != null && p.Hand[k][v])) continue;   // the hand is hidden whole
                        int b = axes.BoneOf(body.Meshes[k], v); if (b < 0) continue;
                        var (a0, a1) = axes.Line(b, bind);
                        var pos = body.Meshes[k].Positions[v];
                        var ax = a1 - a0; float t = ax.LengthSquared() > 1e-10f ? Math.Clamp(Vector3.Dot(pos - a0, ax) / ax.LengthSquared(), -0.25f, 1.25f) : 0;
                        var rv = pos - (a0 + ax * t); float rb = rv.Length();
                        float pull = MathF.Min(PullMaxM, d + PullClearM);
                        if (rb <= pull + 0.002f) continue;
                        (moved.TryGetValue(k, out var m) ? m : moved[k] = [])[v] = pos - rv / rb * pull;
                    }
                if (moved.Count > 0)
                {
                    var test = WithMoved(body, moved);
                    var again = recheck(test, prs.Select(p => p.Piece).ToList());
                    foreach (var (k, vs) in moved)
                        foreach (var (v, np) in vs)
                            if (again.Pieces.All(p => p.UnderAll[k][v]))
                            {
                                (g.Moved.TryGetValue(k, out var mm) ? mm : g.Moved[k] = [])[v] = np;
                                g.PullMaxMm = MathF.Max(g.PullMaxMm, Vector3.Distance(np, body.Meshes[k].Positions[v]) * 1000);
                            }
                }
            }
            // (b) hide: under every piece in every pose (or moved under), the hand under a gauntlet's own hand, approved patches
            bool hide = opt.Hide && !opt.Removed.Contains($"hide|{g.Group}");
            bool hand = opt.Hide && !opt.Removed.Contains($"hand|{g.Group}") && prs.All(p => p.Hand != null);
            var approved = prs.SelectMany(p => p.Clips).Where(c => opt.Approved.Contains(c.Id) && c.Hideable && c.MaxMm <= AutoDeepM * 1000 && !opt.Removed.Contains("fix|" + c.Id)).ToList();
            var approvedV = approved.SelectMany(c => c.Patch).ToHashSet();
            for (int k = 0; k < body.Meshes.Count; k++)
                for (int v = 0; v < body.Meshes[k].Positions.Length; v++)
                {
                    bool isHand = hand && prs.All(p => p.HiddenHand![k][v]);
                    bool under = hide && prs.All(p => p.UnderAll[k][v]) && prs.Any(p => p.Depth[k][v] > float.NegativeInfinity);
                    bool movedUnder = hide && g.Moved.TryGetValue(k, out var mv) && mv.ContainsKey(v);
                    bool appr = approvedV.Contains((k, v)) && prs.All(p => p.InFootAll[k][v]);
                    if (!(isHand || under || movedUnder || appr)) continue;
                    (g.HiddenVertices.TryGetValue(k, out var hs) ? hs : g.HiddenVertices[k] = []).Add(v);
                    if (isHand) g.HandVertices++; else if (appr && !under && !movedUnder) g.ApprovedVertices++; else g.UnderVertices++;
                }
            // only meaningful hides: a mesh whose eligible vertices close no face is dropped later by the writer's count
            plan.Groups.Add(g);

            // verdicts
            var faces = HiddenFaceVertices(body, g);
            foreach (var pr in prs)
                foreach (var c in pr.Clips)
                {
                    if (opt.Ignored.Contains(c.Id)) { c.Verdict = ClipVerdict.Ignored; c.Outcome = "ignored (your choice)"; continue; }
                    var left = c.Patch.Where(x => !faces.Contains(x) && !(g.Moved.TryGetValue(x.K, out var m) && m.ContainsKey(x.V))).ToList();
                    if (left.Count == 0)
                    {
                        bool pulled = c.Patch.Any(x => g.Moved.TryGetValue(x.K, out var m) && m.ContainsKey(x.V));
                        bool wasApproved = approved.Contains(c);
                        c.Verdict = wasApproved ? ClipVerdict.Hidden : pulled ? ClipVerdict.Pulled : ClipVerdict.Hidden;
                        c.Outcome = wasApproved ? $"hidden under {Piece(c)} (your fix: the piece's surface shows where the skin stood out)"
                                  : pulled ? $"fixed: pulled in up to {g.PullMaxMm:0.#} mm and hidden under {Piece(c)}"
                                  : $"fixed: hidden under {Piece(c)}";
                        continue;
                    }
                    float leftMm = left.Max(x => pr.Depth[x.K][x.V]) * 1000;
                    string part = left.Count < c.Patch.Count ? $"partly fixed ({c.Patch.Count - left.Count} of {c.Patch.Count} points hidden or pulled in); " : "";
                    c.Pullable = leftMm < PullMaxM * 1000 && !opt.Pull && !opt.Approved.Contains(PullId(c.Id));
                    string pullWords = c.Pullable ? $"; or press Pull in to move that skin in by up to 6 mm so {Piece(c)} covers it (this changes the model slightly when the gear is off)" : "";
                    if (leftMm > AutoDeepM * 1000) { c.Verdict = ClipVerdict.TooDeep; c.Outcome = $"{part}{leftMm:0} mm: too deep to fix automatically (over 15 mm): adjust the model with the Adjust tools when they exist, or in Blender"; }
                    else if (c.Hideable && !approved.Contains(c)) { c.Verdict = ClipVerdict.UserFixable; c.Outcome = $"{part}hiding it would change the look (the skin stands out {leftMm:0} mm past {Piece(c)}): press Fix to hide it under {Piece(c)}{pullWords}, or fix it in Blender"; }
                    else if (c.Pullable) { c.Verdict = ClipVerdict.LeftVisible; c.Outcome = $"{part}{leftMm:0.#} mm through {Piece(c)}: press Pull in to move that skin in by up to 6 mm so {Piece(c)} covers it (this changes the model slightly when the gear is off), or fix it in Blender"; }
                    else { c.Verdict = ClipVerdict.LeftVisible; c.Outcome = c.Hideable ? $"{part}the rest stands out {leftMm:0} mm at the edge of {Piece(c)}, in faces that also show outside it: Adjust tools or Blender" : $"{part}partly outside {Piece(c)} in some poses, so it can't be hidden without a hole; left as it is ({leftMm:0} mm): Adjust tools or Blender"; }
                }
            if (prs.All(p => p.Hand != null) && hand)
                foreach (var side in new[] { "Left", "Right" })
                {
                    var any = g.HiddenVertices.SelectMany(kv => kv.Value.Select(v => (kv.Key, v))).Where(x => prs[0].HiddenHand![x.Key][x.v] && ClipCheck.PartName(body, ClipCheck.Dominant(body.Meshes[x.Key], x.v)).StartsWith(side, StringComparison.Ordinal)).Take(1).Any();
                    if (!any) continue;
                    foreach (var pr in prs)
                        pr.Clips.Add(new Clip
                        {
                            Part = $"{side} hand", Piece = pr.Piece.Name, PieceKind = pr.Piece.Kind, Hideable = true, Verdict = ClipVerdict.HandReplaced,
                            Outcome = $"the {pr.Piece.Name} draw their own gloved hand, so the model's {side.ToLowerInvariant()} hand is hidden while they are worn (as the game hides Link's own hands)",
                            Words = $"Two hands: the {pr.Piece.Name}' glove and the model's own {side.ToLowerInvariant()} hand",
                        });
                }
            if (g.UnderVertices > 0) plan.Steps.Add(new ImportAdjust.Step { Id = $"hide|{g.Group}", What = $"hide the skin that lies wholly under {words} in every checked pose ({g.Group}: hidden only while they are worn)", Where = Where(body, g, ClipVerdict.Hidden) });
            if (g.HandVertices > 0) plan.Steps.Add(new ImportAdjust.Step { Id = $"hand|{g.Group}", What = $"hide the model's hands under the gauntlets' own gloved hands ({g.Group})", Where = "hands" });
            if (g.Moved.Count > 0) plan.Steps.Add(new ImportAdjust.Step { Id = $"pull|{g.Group}", What = $"pull skin under {words} in along the limb", Where = Where(body, g, ClipVerdict.Pulled), Mm = g.PullMaxMm, Vertices = g.Moved.ToDictionary(kv => body.Meshes[kv.Key].Name, kv => kv.Value.Count) });
            foreach (var c in approved) plan.Steps.Add(new ImportAdjust.Step { Id = "fix|" + c.Id, What = $"hide {c.Part.ToLowerInvariant()} under the {c.Piece} (your fix)", Where = c.Part, Mm = c.MaxMm, Automatic = false });
        }
        // everything else: listed, never changed
        foreach (var pr in report.Pieces.Where(p => p.Piece.HideGroup is not ("G_Glove" or "G_Boots")))
            foreach (var c in pr.Clips)
            {
                if (opt.Ignored.Contains(c.Id)) { c.Verdict = ClipVerdict.Ignored; c.Outcome = "ignored (your choice)"; continue; }
                c.Verdict = c.MaxMm > AutoDeepM * 1000 ? ClipVerdict.TooDeep : ClipVerdict.LeftVisible;
                c.Outcome = c.Verdict == ClipVerdict.TooDeep ? "too deep to fix automatically (over 15 mm): the Adjust tools when they exist, or Blender"
                    : pr.Piece.Kind is PieceKind.BackItem or PieceKind.HeadGear ? "not changed automatically (items keep their looks): move the attach point in the Position panel, or the Adjust tools / Blender"
                    : "not changed automatically: the Adjust tools when they exist, or Blender";
            }
        return plan;
    }

    /// The id a "Pull in" choice is kept under in the side-file's Approved list.
    public static string PullId(string clipId) => "pull|" + clipId;

    static string Piece(Clip c) => c.PieceKind == PieceKind.Gauntlets ? "the gauntlet" : c.PieceKind == PieceKind.Boots ? "the boot" : "the " + c.Piece;

    static string Where(PreviewModel body, GroupFix g, ClipVerdict _) =>
        string.Join(", ", g.HiddenVertices.Keys.Concat(g.Moved.Keys).Distinct().SelectMany(k => g.HiddenVertices.GetValueOrDefault(k, []).Select(v => ClipCheck.PartName(body, ClipCheck.Dominant(body.Meshes[k], v)))).Distinct().Order(StringComparer.Ordinal));

    /// The body's (mesh, vertex) pairs all of whose LOD0 faces end hidden (every corner eligible).
    static HashSet<(int K, int V)> HiddenFaceVertices(PreviewModel body, GroupFix g)
    {
        var res = new HashSet<(int, int)>();
        foreach (var (k, hs) in g.HiddenVertices)
        {
            var idx = body.Meshes[k].Indices;
            var anyVisible = new HashSet<int>();
            var inHidden = new HashSet<int>();
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                bool h = hs.Contains((int)idx[t]) && hs.Contains((int)idx[t + 1]) && hs.Contains((int)idx[t + 2]);
                for (int j = 0; j < 3; j++) (h ? inHidden : anyVisible).Add((int)idx[t + j]);
            }
            foreach (int v in inHidden) if (!anyVisible.Contains(v)) res.Add((k, v));
        }
        return res;
    }

    static PreviewModel WithMoved(PreviewModel m, Dictionary<int, Dictionary<int, Vector3>> moved)
    {
        var c = new PreviewModel { Name = m.Name };
        c.Bones.AddRange(m.Bones); foreach (var kv in m.BoneIndex) c.BoneIndex[kv.Key] = kv.Value; c.Materials.AddRange(m.Materials);
        for (int k = 0; k < m.Meshes.Count; k++)
        {
            var me = m.Meshes[k];
            if (!moved.TryGetValue(k, out var mv)) { c.Meshes.Add(me); continue; }
            var pos = (Vector3[])me.Positions.Clone();
            foreach (var (v, p) in mv) pos[v] = p;
            c.Meshes.Add(new PreviewMesh { Name = me.Name, Material = me.Material, Positions = pos, Normals = me.Normals, Uv0 = me.Uv0, PictureUv = me.PictureUv, Indices = me.Indices, Lods = me.Lods, Colours = me.Colours, Influences = me.Influences, Bones = me.Bones, Weights = me.Weights, Visible = me.Visible });
        }
        return c;
    }

    // ------------------------------------------------------------------ writing

    /// The model with the plan applied: each touched shape split into its visible part (its own name and material,
    /// moved vertices moved) and, per group, its hidden part "&lt;name&gt;_Under&lt;Glove|Boots&gt;" with a copy of its material.
    /// Shapes untouched are copied byte for byte. <paramref name="added"/>: (source material, group, new material) for
    /// the packs. The bytes as they are when nothing is to change.
    /// <param name="replaced">the gear fit's (<see cref="ClipShrink"/>): per group ("G_Glove"), per mesh, the vertices
    /// a slimmer copy in the piece's own model replaces while it is worn: every face with a corner there is hidden with
    /// the group too (null: none)</param>
    public static byte[] Write(byte[] plain, string romfsPath, PreviewModel body, Plan plan, List<(string Source, string Group, string Material)> added, ICollection<string> notes,
                               IReadOnlyDictionary<string, Dictionary<int, HashSet<int>>>? replaced = null)
    {
        if (!plan.Any && (replaced == null || replaced.Values.All(r => r.Count == 0))) return plain;
        var shapes = BfresBuilder.ReadShapes(plain);
        var byName = shapes.ToDictionary(s => s.Name, StringComparer.Ordinal);
        // per shape name: per group the hidden vertices, and the moved positions
        var touched = new SortedDictionary<string, (int K, Dictionary<string, HashSet<int>> Hide, Dictionary<int, Vector3> Move)>(StringComparer.Ordinal);
        var anyCorner = new Dictionary<(string Shape, string Group), HashSet<int>>();
        foreach (var (grp, per) in replaced ?? new Dictionary<string, Dictionary<int, HashSet<int>>>())
            foreach (var (k, vs) in per)
            {
                if (vs.Count == 0) continue;
                string n = body.Meshes[k].Name, gs = grp == "G_Glove" ? "Glove" : "Boots";
                if (!touched.TryGetValue(n, out var t)) touched[n] = t = (k, [], []);
                if (!t.Hide.ContainsKey(gs)) t.Hide[gs] = [];
                anyCorner[(n, gs)] = vs;
            }
        foreach (var g in plan.Groups)
        {
            foreach (var (k, hs) in g.HiddenVertices)
            {
                string n = body.Meshes[k].Name;
                if (!touched.TryGetValue(n, out var t)) touched[n] = t = (k, [], []);
                t.Hide[g.Short] = hs;
            }
            foreach (var (k, mv) in g.Moved)
            {
                string n = body.Meshes[k].Name;
                if (!touched.TryGetValue(n, out var t)) touched[n] = t = (k, [], []);
                foreach (var (v, p) in mv) t.Move[v] = p;
            }
        }
        var req = new BuildRequest { TemplateBfres = plain, RomfsPath = romfsPath, KeepPartNames = true };
        var mats = new MaterialPlan();
        var entries = new Dictionary<string, int>(StringComparer.Ordinal);
        int MatEntry(string borrowed, string? copyFor)
        {
            string key = borrowed + "|" + (copyFor ?? "");
            if (entries.TryGetValue(key, out int i)) return i;
            mats.Materials.Add(new ResolvedMaterial { Name = copyFor != null ? $"{borrowed} under {copyFor}" : borrowed, Borrowed = borrowed, BaseColour = RgbaImage.Solid(128, 128, 128), UseGameMaterial = copyFor == null, BaseFrom = BaseColourSource.Game });
            return entries[key] = mats.Materials.Count - 1;
        }
        var hiddenShapeGroup = new Dictionary<string, (string Source, string Group)>(StringComparer.Ordinal);
        foreach (var (name, (k, hide, move)) in touched)
        {
            if (!byName.TryGetValue(name, out var sm)) { notes.Add($"clip fix: {name} isn't a shape of the written model; left as it is"); continue; }
            var mesh = sm.Mesh.Mesh;
            if (mesh.VertexCount != body.Meshes[k].Positions.Length) { notes.Add($"clip fix: {name}: the vertex count differs from the checked model; left as it is"); continue; }
            var lods = sm.Mesh.Lods.Count > 0 ? sm.Mesh.Lods : [mesh.Indices];
            // faces per LOD: hidden when all three corners are in a group's set
            var visible = lods.Select(_ => new List<uint>()).ToList();
            var hid = hide.ToDictionary(kv => kv.Key, _ => lods.Select(_ => new List<uint>()).ToList());
            for (int l = 0; l < lods.Count; l++)
            {
                var idx = lods[l];
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    string? to = null;
                    foreach (var (gs, hs) in hide)
                        if ((hs.Contains((int)idx[t]) && hs.Contains((int)idx[t + 1]) && hs.Contains((int)idx[t + 2]))
                            || (anyCorner.TryGetValue((name, gs), out var rs) && (rs.Contains((int)idx[t]) || rs.Contains((int)idx[t + 1]) || rs.Contains((int)idx[t + 2])))) { to = gs; break; }
                    var list = to == null ? visible[l] : hid[to][l];
                    list.Add(idx[t]); list.Add(idx[t + 1]); list.Add(idx[t + 2]);
                }
            }
            bool anyHidden = hid.Values.Any(h => h[0].Count > 0);
            if (!anyHidden && move.Count == 0) continue;
            var moved = Copy(mesh);
            foreach (var (v, p) in move) moved.Positions[v] = p;
            req.DropTemplateShapes.Add(name);
            if (visible[0].Count > 0)
            {
                var lm = new LodMesh { Mesh = moved };
                moved.Material = MatEntry(sm.Material, null);
                foreach (var l in visible) lm.Lods.Add(Fill(l, visible[0]));
                lm.Mesh.Indices = lm.Lods[0];
                req.Meshes.Add(lm);
            }
            foreach (var (gs, h) in hid)
            {
                if (h[0].Count == 0) continue;
                var part = Copy(moved);
                part.Material = MatEntry(sm.Material, gs);
                int us = name.IndexOf("__", StringComparison.Ordinal);
                part.Name = us > 0 ? $"{name[..us]}_Under{gs}{name[us..]}" : $"{name}_Under{gs}";
                var lm = new LodMesh { Mesh = part };
                foreach (var l in h) lm.Lods.Add(Fill(l, h[0]));
                part.Indices = lm.Lods[0];
                req.Meshes.Add(lm);
                hiddenShapeGroup[part.Name] = (sm.Material, gs == "Glove" ? "G_Glove" : "G_Boots");
            }
        }
        if (req.Meshes.Count == 0) return plain;
        req.Materials = mats;
        var built = new BfresBuilder().Build(req);
        foreach (var w in built.Warnings) notes.Add("clip fix: " + w);
        foreach (var s in BfresBuilder.ReadShapes(built.Bfres))
            if (hiddenShapeGroup.TryGetValue(s.Name, out var sg) && !added.Any(a => a.Material == s.Material)) added.Add((sg.Source, sg.Group, s.Material));
        return built.Bfres;

        static uint[] Fill(List<uint> l, List<uint> lod0) => l.Count > 0 ? l.ToArray() : [lod0[0], lod0[0], lod0[0]];
    }

    /// True for a hidden part <see cref="Write"/> split off a shape ("&lt;name&gt;_UnderGlove" / "_UnderBoots", before
    /// any "__material" suffix). It is a piece of an existing part, drawn with the gear off and hidden with it on, so
    /// it is not a part of its own.
    public static bool IsUnderPart(string shapeName) =>
        System.Text.RegularExpressions.Regex.IsMatch(shapeName, @"_Under(Glove|Boots)(__|$)");

    static MeshData Copy(MeshData m) => new()
    {
        Name = m.Name, Material = m.Material, Positions = (Vector3[])m.Positions.Clone(), Normals = m.Normals, Uv0 = m.Uv0, Uv1 = m.Uv1, Colors = m.Colors,
        Tangents = m.Tangents, Indices = m.Indices, BoneIndices = m.BoneIndices, Weights = m.Weights,
        Extra = new(m.Extra, StringComparer.Ordinal), Origins = new(m.Origins, StringComparer.Ordinal),
    };

    // ------------------------------------------------------------------ the packs

    /// Puts each new material into the game's hide group of its fix (G_Glove / G_Boots) and into every group its
    /// source material is in except G_Body (under a worn tunic the body draws its gloves and boots, as Link's), in the player's and the inventory
    /// player's EquipmentUserParam; and, for a tunic armour whose model is the import's own, into that tunic's
    /// G_&lt;Tunic&gt;_Glove / _Boots (the groups the gauntlets and boots hide on a worn tunic). Returns the changed packs.
    public static Dictionary<string, byte[]> Groups(IReadOnlyList<(string Source, string Group, string Material)> added, Func<string, byte[]?> read, string wearerProject, ICollection<string> notes)
    {
        var res = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (added.Count == 0) return res;
        foreach (var actor in new[] { "Player_Adult", "PouchPlayer_Adult" })
        {
            string path = Mods.ResourcePaths.ActorPack(actor);
            if (read(path) is not { } plain) continue;
            var files = Containers.GameSarc.Read(plain);
            var outFiles = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
            int changed = 0;
            foreach (var member in files.Keys.Where(k => k.StartsWith("Component/EquipmentUserParam/", StringComparison.Ordinal)).ToList())
            {
                if (Doc(files, member) is not { } d0 || d0.GetValueOrDefault("HiddenMaterialGroupList") is not List<object?>) continue;
                var d = Clone(d0); var list = (List<object?>)d["HiddenMaterialGroupList"]!;
                foreach (var (src, group, mat) in added)
                {
                    AddTo(list, group, mat, src);
                    // a glove / boot face stays out of G_Body: under a worn tunic the body draws it and the tunic's copy
                    // hides its own (ImportTunics step 3)
                    if (group is "G_Glove" or "G_Boots")
                        foreach (var g in list.OfType<Dictionary<string, object?>>().Where(g => g.GetValueOrDefault("GroupName") as string == Swap.ImportTunics.BodyGroup))
                            (g.GetValueOrDefault("MaterialNameList") as List<object?>)?.RemoveAll(n => n as string == mat);
                }
                Put(outFiles, member, d, files); changed++;
            }
            if (changed > 0) res[path] = WriteSarc(plain, outFiles);
        }
        foreach (var (armor, variant) in new[] { ("Armor_Adult_Goron", "Goron"), ("Armor_Adult_Zora", "Zora") })
        {
            string path = Mods.ResourcePaths.ActorPack(armor);
            if (read(path) is not { } plain) continue;
            var files = Containers.GameSarc.Read(plain);
            var comps = Merged(files, Mods.ResourcePaths.ActorParamMember(armor))?.GetValueOrDefault("Components") as Dictionary<string, object?>;
            if (comps?.GetValueOrDefault("ModelInfoRef") is not string mr || Merged(files, Mods.ResourcePaths.Member(mr))?.GetValueOrDefault("ModelProjectName") as string != wearerProject) continue;
            if (comps.GetValueOrDefault("ArmorRef") is not string ar) continue;
            string member = Mods.ResourcePaths.Member(ar);
            var d = Clone(Merged(files, member) ?? new Dictionary<string, object?>(StringComparer.Ordinal));
            if (d.GetValueOrDefault("HiddenMaterialGroupList") is not List<object?> list) d["HiddenMaterialGroupList"] = list = [];
            foreach (var (_, group, mat) in added) AddTo(list, group == "G_Glove" ? $"G_{variant}_Glove" : $"G_{variant}_Boots", mat, null);
            var outFiles = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
            Put(outFiles, member, d, files);
            res[path] = WriteSarc(plain, outFiles);
        }
        notes.Add($"clip fix: {string.Join("; ", added.GroupBy(a => a.Group).Select(g => $"{g.Key} lists {string.Join(", ", g.Select(a => a.Material))}"))} (the player's, the inventory player's and the tunics' groups), so those faces hide only while the piece is worn");
        return res;
    }

    static void AddTo(List<object?> list, string group, string mat, string? alsoWhereListed)
    {
        var groups = list.OfType<Dictionary<string, object?>>().ToList();
        var g = groups.FirstOrDefault(x => x.GetValueOrDefault("GroupName") as string == group);
        if (g == null) { g = new Dictionary<string, object?>(StringComparer.Ordinal) { ["GroupName"] = group, ["MaterialNameList"] = new List<object?>() }; list.Add(g); groups.Add(g); }
        foreach (var x in groups)
        {
            var names = x.GetValueOrDefault("MaterialNameList") as List<object?> ?? [];
            bool want = ReferenceEquals(x, g) || (alsoWhereListed != null && names.OfType<string>().Contains(alsoWhereListed));
            if (want && !names.OfType<string>().Contains(mat)) names.Add(mat);
            x["MaterialNameList"] = names;
        }
    }
}
