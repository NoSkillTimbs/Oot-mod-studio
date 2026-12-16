using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Materials;
using OotModStudio.Preview;

namespace OotModStudio.Import.Face;

/// What the face transplant did, with the numbers that say whether it worked.
public sealed class FaceTransplantResult
{
    public bool Done { get; set; }
    public string? Donor { get; set; }
    public List<string> Log { get; } = [];
    /// Open edges touching the weld between the donor face and the import's head (0 = no gap).
    public int SeamOpenEdges { get; set; } = -1;
    /// Eye / nose shape change after taking out each feature's own size change: 95th percentile and worst edge-length
    /// change (fraction) and angle change (degrees).
    public (float EdgeP95, float EdgeMax, float AngleP95, float AngleMax) Eye { get; set; }
    public (float EdgeP95, float EdgeMax, float AngleP95, float AngleMax) Nose { get; set; }
    /// The furthest a face bone moved from where the plain import put it, and the worst change of a lid / lip / nose /
    /// chin bone's depth under the face surface against the donor's own (scaled): bones that stay on the face.
    public float BoneMoveMax { get; set; }
    public float BoneDepthMax { get; set; }
    /// Where each face bone was placed (model space), for the check against the written skeleton.
    public Dictionary<string, Vector3> Placed { get; } = new(StringComparer.Ordinal);
    /// Donor skin triangles turned over by the border fit (0 = no folds).
    public int Folded { get; set; } = -1;
    /// The import kept its own eyes (else the donor's, tinted to the import's iris).
    public bool KeptOwnEyes { get; set; }
    public IEnumerable<string> Lines() => Log;
}

/// Game-face transplant (test version). An imported face (an anime face, a fighting-game face) does not
/// follow the game's facial clips (blink, talk, expressions): its face bones are not the game's, or it has none. Here
/// the import's face is replaced by a game character's face, fitted onto it, so the game's own face rig drives it:
///  1. donor: the candidate game faces (same face rig as the target) are measured like the import (eye height, eyes to
///     mouth, nose length, face width, chin, eye size, all in eye gaps) and the closest is taken, unless one is named;
///  2. landmarks on both faces from their meshes (<see cref="FaceLandmarks"/>; the import's bone names are not used);
///  3. a thin-plate warp from the donor's landmarks to the import's moves the donor face, its eyes, lids, lashes, brows,
///     teeth AND its face bones together, so the bones sit on the new face where the donor's sat on its own (an imported face
///     failure: bones in Link's layout 10 cm behind her face). Near the outline the donor skin is pulled onto the
///     import's own surface (not near the eyes, nose or mouth), so the seam has no step; eye and nose shape change is
///     measured and reported;
///  4. the import's face region (and its eyes, brows, teeth and other small parts inside it) is cut out, and the donor
///     face's border is welded to the hole's border with a strip of triangles: no open edges at the seam. Normals over
///     the donor skin, the strip and the hole's rim are worked out again;
///  5. the donor's skin, lips, brows, lashes and iris are repainted toward the import's own colours;
///  6. the donor keeps its own jaw (Chin), teeth and tongue rig: its teeth weights go with it, so talk clips open the
///     mouth as they open the donor's (what made Dio's mouth work: his CHIN bone is the game's jaw).
/// It runs on a prepared import (<see cref="ImportPipeline.Prepare"/>) before the build: it edits the fitted parts and
/// materials, and places the face bones in <see cref="ImportPlan.JointOverrides"/>.
public static class FaceTransplant
{
    /// Game faces offered as donors (all with the game's shared face rig: Face_Root, Eyelid_*, Eyebrow_*, Lip_*,
    /// Chin, Chin_Point, Nose, Teeth_*, Tongue_A, Eyeball_*). Missing ones are skipped.
    public static readonly string[] Candidates =
    [
        "Player_Adult", "Npc_Hylia_WU_Zelda_Adult", "Npc_Hylia_WN_Malon_Adult", "Npc_Zora_ZU_Ruto_Adult", "Npc_Gerudo_GEU_Ganondorf_Adult",
    ];

    /// The eye and nose shape change allowed (after each feature's own scale is taken out): 95th percentile of the edge
    /// length change, and of the angle change. Beyond it the result is reported as distorted.
    public const float EdgeLimit = 0.20f, AngleLimit = 12f;

    /// The target's own face is taken unless another donor's proportions are closer by more than this.
    public const float OwnFaceMargin = 0.35f;

    static readonly Regex FacePartName = new("Eyebrow|Eyelash|Eyelid|Eye_|EyeShadow|Teeth|Tongue", RegexOptions.IgnoreCase);
    static readonly Regex NotFacePart = new("Hair|Hood|Cap|Hat|Helm|Forehead|Ear", RegexOptions.IgnoreCase);

    // ======================================================================================= the donor face

    sealed class Donor
    {
        public required string Romfs;
        public required SourceModel Src;
        public required FaceSurface Surf;           // over all the donor's parts
        public required int SkinPart;
        public required List<(int Part, int Tri)> SkinTris;
        public required FaceLandmarks Lm;
        public List<int> Whole = [];                // parts taken whole (eyes, lids, lashes, brows, teeth)
        public float RigMatch;
        public float Distance;
        public float MouthRatio => (Lm.MouthL.X - Lm.MouthR.X) / 2 / Lm.Gap;
    }

    static bool[] Subtree(IReadOnlyList<(string Name, int Parent)> bones, int root)
    {
        var r = new bool[bones.Count];
        if (root < 0) return r;
        for (int i = 0; i < bones.Count; i++)
            for (int b = i, n = 0; b >= 0 && n < bones.Count; b = bones[b].Parent, n++) if (b == root) { r[i] = true; break; }
        return r;
    }

    static float Share(MeshData m, int v, bool[] set)
    {
        float s = 0;
        for (int k = 0; k < MeshData.MaxInfluences; k++) { int b = m.BoneIndices[v * 8 + k]; float w = m.Weights[v * 8 + k]; if (w > 0 && b >= 0 && b < set.Length && set[b]) s += w; }
        return s;
    }

    static Donor? LoadDonor(Studio studio, string romfs, List<string> log)
    {
        SourceModel src;
        try { src = Source.GameModelSource.Load(studio, romfs); } catch (Exception e) { log.Add($"  {romfs}: not read ({e.Message})"); return null; }
        var bones = src.Bones.Select(b => (b.Name, b.Parent)).ToList();
        var face = Subtree(bones, src.Bones.FindIndex(b => b.Name == "Face_Root"));
        string Mat(MeshData m) => m.Material >= 0 && m.Material < src.Materials.Count ? src.Materials[m.Material].Name : "";
        int skin = -1;
        for (int i = 0; i < src.Meshes.Count; i++)
            if (Mat(src.Meshes[i]) == "Mt_Face" && (skin < 0 || src.Meshes[i].VertexCount > src.Meshes[skin].VertexCount)) skin = i;
        if (skin < 0) { log.Add($"  {romfs}: no Mt_Face skin part"); return null; }
        int eyeL = src.Bones.FindIndex(b => b.Name == "Eyeball_L"), eyeR = src.Bones.FindIndex(b => b.Name == "Eyeball_R");
        var surf = new FaceSurface(src.Meshes);
        // the eye parts: vertices carried by Eyeball_L / Eyeball_R (Eye_Inner, the iris ball)
        var el = new HashSet<int>(); var er = new HashSet<int>();
        int eyePart = src.Meshes.FindIndex(m => Regex.IsMatch(m.Name, "Eye_Inner", RegexOptions.IgnoreCase));
        if (eyePart >= 0)
        {
            var m = src.Meshes[eyePart];
            for (int v = 0; v < m.VertexCount; v++)
            {
                int b = m.BoneIndices[v * 8];
                if (b == eyeL || (eyeL < 0 && m.Positions[v].X > 0)) el.Add(surf.Id[eyePart][v]);
                else if (b == eyeR || (eyeR < 0 && m.Positions[v].X < 0)) er.Add(surf.Id[eyePart][v]);
            }
        }
        var skinTris = Enumerable.Range(0, src.Meshes[skin].TriangleCount).Select(t => (skin, t)).ToList();
        // its rig's lips: the mouth line between Lip_Up and Lip_Down, the corners at the outermost Lip_* bone
        Vector3? B(string n) => src.Bones.FindIndex(b => b.Name == n) is var i and >= 0 ? src.Bones[i].BindWorld.Translation : null;
        float? mouthY = B("Lip_Up") is { } u && B("Lip_Down") is { } d ? (u.Y + d.Y) / 2 : null;
        var lipX = src.Bones.Where(b => b.Name.StartsWith("Lip_", StringComparison.Ordinal) && b.Name.EndsWith("_L", StringComparison.Ordinal)).Select(b => b.BindWorld.Translation.X).DefaultIfEmpty(0).Max();
        var lm = FaceLandmarks.Find(surf, skinTris.Select(t => surf.Welded(t.Item1, t.Item2)).ToList(), el, er,
                                    new FaceLandmarks.Hints(mouthY, lipX > 0 ? lipX : null), 0.45f, log);
        if (lm == null) { log.Add($"  {romfs}: its face couldn't be read"); return null; }
        var dn = new Donor { Romfs = romfs, Src = src, Surf = surf, SkinPart = skin, SkinTris = skinTris, Lm = lm };
        // whole parts: face parts (by their face bones or their names) inside the face region
        for (int i = 0; i < src.Meshes.Count; i++)
        {
            if (i == skin) continue;
            var m = src.Meshes[i];
            if (NotFacePart.IsMatch(m.Name) && !FacePartName.IsMatch(m.Name)) continue;
            float faceW = 0; int inside = 0;
            for (int v = 0; v < m.VertexCount; v++) { faceW += Share(m, v, face); if (lm.Inside(m.Positions[v], 1.05f, 0.8f * lm.Gap)) inside++; }
            bool byRig = faceW >= 0.5f * m.VertexCount, byName = FacePartName.IsMatch(m.Name);
            if ((byRig || byName) && inside >= 0.8f * m.VertexCount) dn.Whole.Add(i);
        }
        return dn;
    }

    // ======================================================================================= apply

    public static FaceTransplantResult Apply(Studio studio, ImportPlan plan, string? forceDonor)
    {
        var res = new FaceTransplantResult();
        var log = res.Log;
        var fit = plan.Fitted; var target = plan.Target;
        var tBones = target.Bones.Select(b => (b.Name, b.Parent)).ToList();
        int headBone = target.Bone("Head");
        if (headBone < 0 || target.Bone("Face_Root") < 0) { log.Add("face transplant: the target has no Head / Face_Root"); return res; }
        var underHead = Subtree(tBones, headBone);
        var tFace = Subtree(tBones, target.Bone("Face_Root"));

        // ---- 1. the import's head: parts with vertices carried by the head (bone names of the import aren't read)
        var partIx = new List<int>(); var isHead = new List<bool[]>();
        for (int k = 0; k < fit.Meshes.Count; k++)
        {
            var m = fit.Meshes[k];
            if (!plan.Included(m)) continue;
            var h = new bool[m.VertexCount]; bool any = false;
            for (int v = 0; v < m.VertexCount; v++) if (Share(m, v, underHead) >= 0.5f) { h[v] = true; any = true; }
            if (any) { partIx.Add(k); isHead.Add(h); }
        }
        if (partIx.Count == 0) { log.Add("face transplant: no part of the import is carried by the head"); return res; }
        var parts = partIx.Select(k => fit.Meshes[k]).ToList();
        var surf = new FaceSurface(parts);
        var headTris = surf.Triangles((p, t) => isHead[p][parts[p].Indices[t * 3]] && isHead[p][parts[p].Indices[t * 3 + 1]] && isHead[p][parts[p].Indices[t * 3 + 2]]).ToList();
        // big pieces of the head exported apart (a face mask and the skull it sits in) are welded where their open
        // borders meet within 1.5 mm, before anything is cut: one surface, one closed hole border, no crack
        {
            var p0 = surf.Pieces(headTris, out int n0);
            var lo0 = Enumerable.Repeat(new Vector3(1e9f), n0).ToArray(); var hi0 = Enumerable.Repeat(new Vector3(-1e9f), n0).ToArray(); var cnt0 = new int[n0];
            for (int i = 0; i < p0.Length; i++) if (p0[i] >= 0) { lo0[p0[i]] = Vector3.Min(lo0[p0[i]], surf.Pos[i]); hi0[p0[i]] = Vector3.Max(hi0[p0[i]], surf.Pos[i]); cnt0[p0[i]]++; }
            bool Big(int k) => cnt0[k] >= 200 && (hi0[k] - lo0[k]).Length() > 0.06f;
            var bigTris = headTris.Where(t => Big(p0[surf.Welded(t.Part, t.Tri).A])).ToList();
            if (Enumerable.Range(0, n0).Count(Big) > 1)
            {
                int nw = surf.WeldSeams(bigTris, p0, 0.0015f);
                log.Add($"head: {Enumerable.Range(0, n0).Count(Big)} big pieces; welded {nw} vertex pair(s) where their borders meet");
            }
        }
        var piece = surf.Pieces(headTris, out int nPieces);
        var pieceIds = Enumerable.Range(0, nPieces).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < piece.Length; i++) if (piece[i] >= 0) pieceIds[piece[i]].Add(i);
        var joints = Check.SwapCheck.BuildJoints(plan);
        Vector3 J(PreviewModel t, IReadOnlyDictionary<string, Vector3> d, string n) => d.TryGetValue(n, out var p) ? p : t.Bone(n) is var i and >= 0 ? t.Bones[i].BindWorld.Translation : Vector3.Zero;
        var headPos = J(target, joints, "Head");

        // ---- eyes: two mirrored, roundish pieces in front of the head (eyeballs, eye discs), the largest such pair
        var lo = pieceIds.Select(l => l.Select(i => surf.Pos[i]).Aggregate(new Vector3(1e9f), Vector3.Min)).ToArray();
        var hi = pieceIds.Select(l => l.Select(i => surf.Pos[i]).Aggregate(new Vector3(-1e9f), Vector3.Max)).ToArray();
        Vector3 Mid(int k) => (lo[k] + hi[k]) / 2;
        (int L, int R)? eyes = null; float bestArea = 0;
        for (int a = 0; a < nPieces; a++)
        {
            var ea = hi[a] - lo[a]; var ca = Mid(a);
            if (pieceIds[a].Count < 8 || ca.X <= 0 || ca.Z < headPos.Z + 0.02f || ca.Y < headPos.Y - 0.02f) continue;
            if (MathF.Max(ea.X, ea.Y) / MathF.Max(1e-5f, MathF.Min(ea.X, ea.Y)) > 2.2f || MathF.Max(ea.X, ea.Y) < 0.006f || MathF.Max(ea.X, ea.Y) > 0.07f) continue;
            for (int b = 0; b < nPieces; b++)
            {
                if (b == a || pieceIds[b].Count < 8) continue;
                var eb = hi[b] - lo[b]; var cb = Mid(b);
                float gap = ca.X - cb.X;
                if (cb.X >= 0 || gap < 0.03f || gap > 0.16f) continue;
                if (MathF.Abs(ca.X + cb.X) > 0.3f * gap || MathF.Abs(ca.Y - cb.Y) > 0.2f * gap || MathF.Abs(ca.Z - cb.Z) > 0.25f * gap) continue;
                float ra = ea.X * ea.Y, rb = eb.X * eb.Y;
                if (rb < 0.5f * ra || rb > 2f * ra) continue;
                if (ra + rb > bestArea) { bestArea = ra + rb; eyes = (a, b); }
            }
        }
        // every piece sitting within an eye's box belongs to that eye (iris, highlight, white, as separate pieces)
        var eyePieces = new HashSet<int>(); var eyeL = new List<int>(); var eyeR = new List<int>();
        if (eyes is { } ep)
            for (int k = 0; k < nPieces; k++)
                foreach (var (e, list) in new[] { (ep.L, eyeL), (ep.R, eyeR) })
                {
                    var pad = (hi[e] - lo[e]) * 0.2f; var c = Mid(k);
                    if (k == e || (c.X >= lo[e].X - pad.X && c.X <= hi[e].X + pad.X && c.Y >= lo[e].Y - pad.Y && c.Y <= hi[e].Y + pad.Y && c.Z >= lo[e].Z - pad.Z - 0.01f && (hi[k] - lo[k]).Length() < 1.3f * (hi[e] - lo[e]).Length()))
                    { eyePieces.Add(k); list.AddRange(pieceIds[k]); }
                }
        // the skin: the piece with the most surface under and around the eyes, and any other piece with a good share of
        // it (a face mask and the head it sits in, exported apart and not welded)
        var near = new int[nPieces];
        var eyeMid = eyes is { } e2 ? (Mid(e2.L) + Mid(e2.R)) / 2 : headPos + new Vector3(0, 0.06f, 0.08f);
        float g0 = eyes is { } e3 ? Mid(e3.L).X - Mid(e3.R).X : 0.08f;
        for (int k = 0; k < nPieces; k++)
            if (!eyePieces.Contains(k))
                near[k] = pieceIds[k].Count(i => { var p = surf.Pos[i]; return p.Y < eyeMid.Y && p.Y > eyeMid.Y - 3 * g0 && MathF.Abs(p.X - eyeMid.X) < 1.5f * g0 && p.Z > eyeMid.Z - g0; });
        int skin = nPieces == 0 ? -1 : Enumerable.Range(0, nPieces).MaxBy(k => near[k]);
        if (skin < 0 || near[skin] == 0) { log.Add("face transplant: no skin found in front of the head"); return res; }
        var skinSet = Enumerable.Range(0, nPieces).Where(k => near[k] >= 0.15f * near[skin]).ToHashSet();
        if (skinSet.Count > 1) log.Add($"skin: {skinSet.Count} pieces (not welded to each other) make the face");
        var skinTris = headTris.Where(t => skinSet.Contains(piece[surf.Welded(t.Part, t.Tri).A])).ToList();
        // a face mask and the head it sits in, exported apart: their borders are welded where they meet (within a
        // twentieth of the eye gap), so the cut's hole has one closed border and the head no crack
        if (skinSet.Count > 1)
        {
            int nw = surf.WeldSeams(skinTris, piece, 0.05f * g0);
            log.Add($"skin: welded {nw} vertex pair(s) where its pieces meet");
        }
        var skinWelded = skinTris.Select(t => surf.Welded(t.Part, t.Tri)).ToList();
        var lmI = FaceLandmarks.Find(surf, skinWelded, eyeL, eyeR, null, 0.45f, log);
        if (lmI == null) { log.Add("face transplant: the import's face couldn't be read from its mesh"); return res; }

        // ---- 2. the donor: the closest face of the candidates (or the one named)
        var cands = new List<string>();
        if (forceDonor != null) cands.Add(forceDonor.StartsWith("Model/", StringComparison.Ordinal) ? forceDonor : $"Model/{forceDonor}.{forceDonor}.bfres.zs");
        else foreach (var c in Candidates.Prepend(plan.TargetName).Distinct()) { var rp = $"Model/{c}.{c}.bfres.zs"; if (studio.Vanilla?.Exists(rp) == true) cands.Add(rp); }
        log.Add($"import face: {lmI.Describe()}");
        Donor? dn = null; var allDonors = new List<Donor>();
        foreach (var rp in cands)
        {
            var d = LoadDonor(studio, rp, log);
            if (d == null) continue;
            // its rig must be the target's: the face bones its parts use exist in the target
            var used = new HashSet<int>();
            foreach (int pi in d.Whole.Append(d.SkinPart)) { var m = d.Src.Meshes[pi]; for (int i = 0; i < m.BoneIndices.Length; i++) if (m.Weights[i] > 0) used.Add(m.BoneIndices[i]); }
            d.RigMatch = used.Count == 0 ? 0 : used.Count(b => target.Bone(d.Src.Bones[b].Name) >= 0) / (float)used.Count;
            var mi = lmI.Measures(); var md = d.Lm.Measures();
            d.Distance = MathF.Sqrt(mi.Keys.Sum(k => (mi[k] - md[k]) * (mi[k] - md[k])));
            log.Add($"  donor {Path.GetFileName(rp).Split('.')[0]}: distance {d.Distance:F3}, rig match {d.RigMatch:P0}; {d.Lm.Describe()}");
            allDonors.Add(d);
            if (d.RigMatch < 0.85f && forceDonor == null) continue;
            if (dn == null || d.Distance < dn.Distance) dn = d;
        }
        if (dn == null) { log.Add("face transplant: no donor face fits the target's rig"); return res; }
        // the target's own face unless another is clearly closer: its materials, rig and clips are made for each other
        if (forceDonor == null && allDonors.FirstOrDefault(x => x.Romfs == $"Model/{plan.TargetName}.{plan.TargetName}.bfres.zs") is { } ownFace && ownFace != dn && (ownFace.Distance <= dn.Distance + OwnFaceMargin || dn.RigMatch < 1f))
        { log.Add($"  {plan.TargetName}'s own face taken (within {OwnFaceMargin} of the closest, {dn.Distance:F3}, or the closest isn't on the target's rig: {dn.RigMatch:P0})"); dn = ownFace; }
        res.Donor = Path.GetFileName(dn.Romfs).Split('.')[0];
        log.Add($"donor: {res.Donor} ({(forceDonor != null ? "named" : "closest proportions")}, distance {dn.Distance:F3})");
        // read the import's mouth again with the donor's mouth width when its own corners can't be seen
        lmI = FaceLandmarks.Find(surf, skinWelded, eyeL, eyeR, null, dn.MouthRatio, log)!;
        var lmD = dn.Lm; float g = lmI.Gap, gd = lmD.Gap;
        // each eye's corners and lids: the donor's eye shape, put on the import's eye at the import's eye width (a
        // similarity: the four extremes of an eyeball and of an eye card don't mean the same lid line, and matching
        // them one by one stretched the donor's eyes out of shape)
        {
            float minRho = float.MaxValue; var edgePts = new List<Vector3>();
            foreach (var l in FaceSurface.Loops(FaceSurface.OpenEdges(skinWelded)))
            {
                var c = l.Aggregate(Vector3.Zero, (a, i) => a + surf.Pos[i]) / l.Count;
                bool opening = Math.Min(Vector3.Distance(c, lmI.EyeL), Vector3.Distance(c, lmI.EyeR)) < 0.45f * g || Vector3.Distance(c, lmI.MouthC) < 0.5f * g;
                // only a long edge is the skin's own edge; small loops inside the face (a painted-on decal piece, a
                // mouth line) are cut out with the face
                if (opening || FaceSurface.Length(surf.Pos, l) < 2.5f * g) continue;
                foreach (int i in l) if (surf.Pos[i].Z >= lmI.ZPlane) edgePts.Add(surf.Pos[i]);
            }
            // an edge above the eyes (a face that ends under the bangs) lowers only the region's top
            float topWas = lmI.Top;
            while (lmI.Top > lmI.EyeY + 0.45f * g && edgePts.Any(q => q.Y > lmI.EyeY && lmI.Rho(q) < 1.03f)) lmI.Top -= 0.02f * g;
            if (lmI.Top < topWas) { lmD.Top -= (topWas - lmI.Top) * gd / g; log.Add($"region: top lowered {(topWas - lmI.Top) / g:F2} eye gaps to stay under the skin's own edge above the eyes"); }
            foreach (var q in edgePts) minRho = Math.Min(minRho, lmI.Rho(q));
            if (minRho < 1.03f) lmI.PlaceOutline(surf, skinWelded.SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().ToList());
            if (minRho < 1.03f)
            {
                float sc = Math.Max(0.5f, minRho / 1.03f);
                lmI.Shrink(sc); lmD.Shrink(sc);   // the donor's patch is cut to the same share of its face
                lmI.PlaceOutline(surf, skinWelded.SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().ToList());
                log.Add($"region: shrunk to {sc:P0} to stay inside the skin's own edge");
            }
        }

        // ---- 3. placement: one similarity (scale + move) for the donor's whole face AND its face bones, so the bones
        // keep the game's own layout relative to each other and the game's clips (and the bake, which sizes face motion
        // by the face's spans) move it as they move the game's face. Scale: the eye gaps; move: the eyes onto the eyes.
        // Only the skin's outer band is bent afterwards, to meet the import's head (4c).
        // the eye gaps give the scale when they agree with the face's height (eyes to chin); a face whose eyes sit far
        // wider than the donor's (an anime face) is scaled by its eyes, nose, mouth and chin together instead, and then
        // takes the donor's eyes (its lids are made for them), tinted to the import's own iris colour
        float sEye = g / gd, sTall = (lmI.EyeY - lmI.ChinBottom.Y) / Math.Max(1e-5f, lmD.EyeY - lmD.ChinBottom.Y);
        bool keepEyes = eyePieces.Count > 0 && sEye / sTall is > 0.87f and < 1.15f;
        float simScale; Vector3 simMove;
        if (keepEyes || eyePieces.Count == 0 && sEye / sTall is > 0.87f and < 1.15f)
        { simScale = sEye; simMove = (lmI.EyeL + lmI.EyeR) / 2 - (lmD.EyeL + lmD.EyeR) / 2 * simScale; }
        else
        {
            var ds = new[] { lmD.EyeL, lmD.EyeR, lmD.NoseTip, lmD.MouthC, lmD.ChinBottom }; var is_ = new[] { lmI.EyeL, lmI.EyeR, lmI.NoseTip, lmI.MouthC, lmI.ChinBottom };
            var dm = ds.Aggregate(Vector3.Zero, (a, b) => a + b) / ds.Length; var im = is_.Aggregate(Vector3.Zero, (a, b) => a + b) / is_.Length;
            float num = 0, den = 0; for (int k = 0; k < ds.Length; k++) { num += Vector3.Dot(ds[k] - dm, is_[k] - im); den += (ds[k] - dm).LengthSquared(); }
            simScale = num / Math.Max(1e-9f, den); simMove = im - dm * simScale;
        }
        res.KeptOwnEyes = keepEyes;
        log.Add($"scale: eye gaps {sEye:F3}, eyes-to-chin {sTall:F3} ({sEye / sTall:F2}); {(keepEyes ? "the eye gaps (the import keeps its own eyes)" : "fitted to eyes, nose, mouth and chin (the donor's eyes, tinted)")}");
        Vector3 W(Vector3 p) => p * simScale + simMove;
        log.Add($"placement: scale {simScale:F3}, move ({simMove.X * 100:F1}, {simMove.Y * 100:F1}, {simMove.Z * 100:F1}) cm; landmark misses after it: mouth {Vector3.Distance(W(lmD.MouthC), lmI.MouthC) * 1000:F0} mm, nose {Vector3.Distance(W(lmD.NoseTip), lmI.NoseTip) * 1000:F0} mm, chin {Vector3.Distance(W(lmD.ChinBottom), lmI.ChinBottom) * 1000:F0} mm");

        // ---- 4b. the donor patch: its skin inside its region (a little smaller, so its border falls inside the hole)
        const float DonorScale = 0.95f;
        var dSurf = dn.Surf; var dSkin = dn.Src.Meshes[dn.SkinPart];
        var patch = dn.SkinTris.Where(t => { var (a, b, c) = dSurf.Welded(t.Part, t.Tri); return lmD.Inside(dSurf.Pos[a], DonorScale) && lmD.Inside(dSurf.Pos[b], DonorScale) && lmD.Inside(dSurf.Pos[c], DonorScale); }).ToList();
        {
            var pp = dSurf.Pieces(patch, out int np); var cnt = new int[np];
            foreach (var t in patch) cnt[pp[dSurf.Welded(t.Part, t.Tri).A]]++;
            int main = Enumerable.Range(0, np).MaxBy(k => cnt[k]);
            patch = patch.Where(t => pp[dSurf.Welded(t.Part, t.Tri).A] == main).ToList();
        }
        var pWelded = patch.Select(t => dSurf.Welded(t.Part, t.Tri)).ToList();
        var dLoops = FaceSurface.Loops(FaceSurface.OpenEdges(pWelded));
        var border = dLoops.MaxBy(l => l.Average(i => lmD.Rho(dSurf.Pos[i])) * FaceSurface.Length(dSurf.Pos, l))!;
        var borderSet = border.ToHashSet();
        log.Add($"donor patch: {patch.Count:N0} skin triangles, border {border.Count} vertices, {dLoops.Count - 1} inner opening(s) (eyes, mouth), whole parts: {string.Join(", ", dn.Whole.Select(i => dn.Src.Meshes[i].Name))}");

        // ---- 4a. cut the import's face: skin inside the region, and small parts (eyes, brows, teeth...) inside it
        var dropTri = new HashSet<(int, int)>();
        // (deep inside the outline the cut reaches further back: the mouth's pocket and the eye sockets go with the face)
        // the cut follows the placed donor's border (seen from the front), so the hole is the donor patch's shape and
        // the weld between them only has to close the depth between the two surfaces
        var poly = border.Select(id => W(dSurf.Pos[id])).Select(q => new Vector2(q.X, q.Y)).ToArray();
        var polyC = poly.Aggregate(Vector2.Zero, (a, b) => a + b) / poly.Length;
        bool InPoly(Vector3 p, float sc)
            {
            var q = polyC + (new Vector2(p.X, p.Y) - polyC) / sc; bool inside = false;
            for (int a = 0, b = poly.Length - 1; a < poly.Length; b = a++)
                if ((poly[a].Y > q.Y) != (poly[b].Y > q.Y) && q.X < (poly[b].X - poly[a].X) * (q.Y - poly[a].Y) / (poly[b].Y - poly[a].Y) + poly[a].X) inside = !inside;
            return inside;
            }
        bool Cut(Vector3 p) => (InPoly(p, 1f) && p.Z >= lmI.ZPlane) || (InPoly(p, 0.8f) && p.Z >= lmI.ZPlane - 0.8f * lmI.Gap);
        foreach (var t in skinTris) { var (a, b, c) = surf.Welded(t.Part, t.Tri); if (Cut(surf.Pos[a]) && Cut(surf.Pos[b]) && Cut(surf.Pos[c])) dropTri.Add(t); }
        // the import keeps its own eyes (its eye colours and texture); with no eye parts the donor's eyes come instead
        var dropPiece = keepEyes ? new HashSet<int>() : new HashSet<int>(eyePieces);
        if (keepEyes) dn.Whole.RemoveAll(i => Regex.IsMatch(dn.Src.Meshes[i].Name, "Eye_Inner|Eye_Outer", RegexOptions.IgnoreCase));
        for (int k = 0; k < nPieces; k++)
            if (!skinSet.Contains(k) && !(keepEyes && eyePieces.Contains(k)) && pieceIds[k].Count(i => Cut(surf.Pos[i])) >= 0.8f * pieceIds[k].Count) dropPiece.Add(k);
        foreach (var t in headTris) if (dropPiece.Contains(piece[surf.Welded(t.Part, t.Tri).A])) dropTri.Add(t);
        {
            int tidied = surf.CleanCut(skinTris, dropTri);
            if (tidied > 0) log.Add($"cut: {tidied} ragged-edge triangle(s) taken too, so the hole's border is one clean line");
        }
        // leftover islands of skin inside the hole
        var keptSkin = skinTris.Where(t => !dropTri.Contains(t)).ToList();
        var kp = surf.Pieces(keptSkin, out int nk);
        var kCount = new int[nk]; foreach (var t in keptSkin) kCount[kp[surf.Welded(t.Part, t.Tri).A]]++;
        int mainK = Enumerable.Range(0, nk).MaxBy(k => kCount[k]);
        foreach (var t in keptSkin)
        {
            int k = kp[surf.Welded(t.Part, t.Tri).A];
            if (k != mainK && kCount[k] < 0.05f * keptSkin.Count && lmI.Rho(surf.Pos[surf.Welded(t.Part, t.Tri).A]) < 1.15f) dropTri.Add(t);
        }
        keptSkin = skinTris.Where(t => !dropTri.Contains(t)).ToList();
        log.Add($"cut: {skinTris.Count - keptSkin.Count:N0} face triangles of the import's skin and {dropPiece.Count} small part piece(s) inside the face ({dropTri.Count:N0} triangles in all)");
        var openBefore = FaceSurface.OpenEdges(skinWelded).Select(e => (Math.Min(e.From, e.To), Math.Max(e.From, e.To))).ToHashSet();
        var newOpen = FaceSurface.OpenEdges(keptSkin.Select(t => surf.Welded(t.Part, t.Tri)))
            .Where(e => !openBefore.Contains((Math.Min(e.From, e.To), Math.Max(e.From, e.To)))).ToList();
        var holeLoops = FaceSurface.Loops(newOpen).OrderByDescending(l => FaceSurface.Length(surf.Pos, l)).ToList();
        if (holeLoops.Count == 0) { log.Add("face transplant: the cut left no hole"); return res; }
        // the hole's border can break where it crosses a seam between two skin parts that meet without being welded
        // (a face mask and the skull): the broken chains are joined end to end across gaps under a tenth of an eye gap
        var hole = new List<int>(holeLoops[0]);
        {
            bool Closed(List<int> l) => l.Count > 2 && newOpen.Any(e => (e.From == l[^1] && e.To == l[0]) || (e.To == l[^1] && e.From == l[0]));
            var rest = holeLoops.Skip(1).Where(l => !Closed(l)).ToList();
            int joined = 0;
            while (!Closed(hole) && Vector3.Distance(surf.Pos[hole[0]], surf.Pos[hole[^1]]) > 1e-4f && rest.Count > 0)
            {
                var tail = surf.Pos[hole[^1]];
                var bestL = rest.MinBy(l => Math.Min(Vector3.Distance(tail, surf.Pos[l[0]]), Vector3.Distance(tail, surf.Pos[l[^1]])))!;
                float d0 = Vector3.Distance(tail, surf.Pos[bestL[0]]), d1 = Vector3.Distance(tail, surf.Pos[bestL[^1]]);
                if (Math.Min(d0, d1) > 0.1f * g || Math.Min(d0, d1) > Vector3.Distance(tail, surf.Pos[hole[0]]) && Vector3.Distance(tail, surf.Pos[hole[0]]) < 0.1f * g) break;
                if (d1 < d0) bestL.Reverse();
                hole.AddRange(bestL); rest.Remove(bestL); joined++;
            }
            if (joined > 0) log.Add($"  the hole's border was in {joined + 1} pieces (a seam between unwelded skin parts); joined end to end");
        }
        if (Environment.GetEnvironmentVariable("FACETX_DEBUG") == "1")
            foreach (var l in holeLoops) log.Add($"  debug loop {l.Count} v, closed {(l.Count > 2 && newOpen.Any(e => (e.From == l[^1] && e.To == l[0]) || (e.To == l[^1] && e.From == l[0])))}, rho {l.Average(i => lmI.Rho(surf.Pos[i])):F2}, z {l.Average(i => surf.Pos[i].Z):F3} (plane {lmI.ZPlane:F3}), y {l.Average(i => surf.Pos[i].Y):F3}, parts {string.Join("/", l.Select(i => surf.Rep[i].Part).Distinct())}");
        if (Environment.GetEnvironmentVariable("FACETX_DEBUG") == "1")
        {
            var oldOpen = FaceSurface.OpenEdges(skinWelded);
            foreach (var l in holeLoops.Take(3))
                foreach (int end in new[] { l[0], l[^1] })
                {
                    var p = surf.Pos[end];
                    int deg = newOpen.Count(e => e.From == end || e.To == end), oldDeg = oldOpen.Count(e => e.From == end || e.To == end);
                    int keptT = keptSkin.Count(t => { var w = surf.Welded(t.Part, t.Tri); return w.A == end || w.B == end || w.C == end; });
                    int allT = headTris.Count(t => { var w = surf.Welded(t.Part, t.Tri); return w.A == end || w.B == end || w.C == end; });
                    log.Add($"  debug end rho {lmI.Rho(p):F2} z-plane {p.Z - lmI.ZPlane:F3} newDeg {deg} oldDeg {oldDeg} keptTris {keptT} headTris {allT} skinTris {skinTris.Count(t => { var w = surf.Welded(t.Part, t.Tri); return w.A == end || w.B == end || w.C == end; })}");
                }
        }
        if (holeLoops.Count > 1) log.Add($"  note: {holeLoops.Count - 1} other new open loop(s) of {holeLoops.Skip(1).Sum(l => l.Count)} vertices left by the cut");
        var patchIds = pWelded.SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().ToList();
        var newPos = new Dictionary<int, Vector3>();
        foreach (int id in patchIds) newPos[id] = W(dSurf.Pos[id]);

        // ---- 4c. the weld: a strip of triangles from the hole's border to the donor's border
        // host: the import part with most of the hole's border
        int host = hole.GroupBy(i => surf.Rep[i].Part).MaxBy(gr => gr.Count())!.Key;
        var hm = parts[host];
        var holeHost = hole.Select(i => surf.Rep[i].Part == host ? surf.Rep[i].Vertex : -1).ToArray();
        var grow = new Grow(hm);
        int NearestHostHole(Vector3 p) { int bi = -1; float bd = float.MaxValue; for (int k = 0; k < hole.Count; k++) if (holeHost[k] >= 0 && Vector3.DistanceSquared(surf.Pos[hole[k]], p) is var d && d < bd) { bd = d; bi = holeHost[k]; } return bi; }
        var holeV = hole.Select((id, k) => holeHost[k] >= 0 ? holeHost[k] : grow.Add(NearestHostHole(surf.Pos[id]), surf.Pos[id])).ToArray();
        var holeP = hole.Select(id => surf.Pos[id]).ToArray();
        var bP = border.Select(id => newPos[id]).ToArray();
        // both loops run the same way round the face, starting at the same angle
        Vector2 C = new(lmI.MidX, lmI.CentreY);
        float Ang(Vector3 p) => MathF.Atan2(p.Y - C.Y, p.X - C.X);
        static float Signed(IReadOnlyList<Vector3> l) { float s = 0; for (int i = 0; i < l.Count; i++) { var a = l[i]; var b = l[(i + 1) % l.Count]; s += a.X * b.Y - b.X * a.Y; } return s; }
        int[] Order(Vector3[] pts) { var ix = Enumerable.Range(0, pts.Length).ToList(); if (Signed(pts.Select(p => p - new Vector3(C, 0)).ToList()) < 0) ix.Reverse(); int s = ix.MinBy(i => MathF.Abs(Ang(pts[i]) + MathF.PI / 2)); int at = ix.IndexOf(s); return ix.Skip(at).Concat(ix.Take(at)).ToArray(); }
        var oh = Order(holeP); var ob = Order(bP);
        float[] Cum(Vector3[] pts, int[] o) { var c = new float[o.Length + 1]; for (int i = 0; i < o.Length; i++) c[i + 1] = c[i] + Vector3.Distance(pts[o[i]], pts[o[(i + 1) % o.Length]]); for (int i = 0; i <= o.Length; i++) c[i] /= c[o.Length]; return c; }
        var ch = Cum(holeP, oh); var cbd = Cum(bP, ob);
        // the donor's border goes onto the hole's border, each vertex at the same share of the way round, so the strip
        // between them has no width (nothing to fold, no gap)
        Vector3 OnHole(float f)
        {
            int bs = Array.BinarySearch(ch, f); int k = Math.Clamp(bs >= 0 ? bs : ~bs - 1, 0, oh.Length - 1);
            float seg = ch[k + 1] - ch[k], t = seg > 1e-9f ? (f - ch[k]) / seg : 0;
            return Vector3.Lerp(holeP[oh[k]], holeP[oh[(k + 1) % oh.Length]], Math.Clamp(t, 0, 1));
        }
        var borderWas = bP.ToArray();
        for (int k = 0; k < ob.Length; k++) { var q = OnHole(cbd[k]); bP[ob[k]] = q; newPos[border[ob[k]]] = q; }
        var bV = bP.Select(p => grow.Add(NearestHostHole(p), p)).ToArray();
        // the band inside the border follows the border's move, fading out toward the eyes, nose and mouth (which stay
        // as placed), then is laid onto the import's own surface where it still floats off it
        var conform = new ClosestSurface(skinTris.Select(t => surf.Welded(t.Part, t.Tri)).Select(w => (surf.Pos[w.A], surf.Pos[w.B], surf.Pos[w.C])));
        float hw = (lmD.MouthL.X - lmD.MouthR.X) / 2;
        float Smooth(float a, float b2, float x) { float t = Math.Clamp((x - a) / (b2 - a), 0, 1); return t * t * (3 - 2 * t); }
        float Mask(Vector3 p)
        {
            float eye = 1 - Smooth(0.45f * gd, 0.7f * gd, Math.Min(Vector3.Distance(p, lmD.EyeL), Vector3.Distance(p, lmD.EyeR)));
            float nose = 1 - Smooth(0.35f * gd, 0.55f * gd, Vector3.Distance(p, lmD.NoseTip));
            float ex = (p.X - lmD.MidX) / (hw + 0.2f * gd), ey = (p.Y - lmD.MouthC.Y) / (0.3f * gd);
            float mouth = 1 - Smooth(1, 1.3f, MathF.Sqrt(ex * ex + ey * ey));
            return Math.Max(eye, Math.Max(nose, mouth));
        }
        var disp = border.Select((id, k) => (P: W(dSurf.Pos[id]), D: newPos[id] - W(dSurf.Pos[id]))).ToArray();
        int pocket = 0, pocketPulled = 0;
        foreach (int id in patchIds)
        {
            if (borderSet.Contains(id)) continue;
            var p0 = dSurf.Pos[id]; var w0 = W(p0);
            float rho = lmD.Rho(p0) / DonorScale, m = Mask(p0);
            bool inPocket = rho < 0.85f && p0.Z < lmD.MouthC.Z - 0.15f * gd && MathF.Abs(p0.X - lmD.MidX) < hw + 0.1f * gd && MathF.Abs(p0.Y - lmD.MouthC.Y) < 0.4f * gd;
            if (inPocket) { pocket++; continue; }
            float wb = Smooth(0.3f, 1f, rho) * (1 - m);
            if (wb > 0)
            {
                Vector3 sum = Vector3.Zero; float ws = 0;
                foreach (var (bp, bd) in disp) { float ww = 1 / (Vector3.DistanceSquared(bp, w0) + 0.09f * g * g); sum += ww * bd; ws += ww; }
                w0 += wb * sum / ws;
            }
            float wc = Smooth(0.6f, 0.97f, rho) * (1 - m);
            if (wc > 0 && conform.Closest(w0, 0.3f * g) is { } q) w0 = Vector3.Lerp(w0, q, wc);
            newPos[id] = w0;
        }
        // folds the bend made are smoothed out: a vertex of a turned-over triangle (not on the border, not in the mouth
        // pocket) goes to the middle of its neighbours, a few rounds
        bool Turned((int A, int B, int C) t) => Vector3.Dot(Vector3.Cross(newPos[t.B] - newPos[t.A], newPos[t.C] - newPos[t.A]), Vector3.Cross(W(dSurf.Pos[t.B]) - W(dSurf.Pos[t.A]), W(dSurf.Pos[t.C]) - W(dSurf.Pos[t.A]))) < 0;
        {
            var ring = new Dictionary<int, HashSet<int>>();
            foreach (var t in pWelded) foreach (var (x, y) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A), (t.B, t.A), (t.C, t.B), (t.A, t.C) }) { if (!ring.TryGetValue(x, out var r)) ring[x] = r = []; r.Add(y); }
            int folds0 = pWelded.Count(Turned);
            var keep = new Dictionary<int, Vector3>(newPos);
            for (int round = 0; round < 40; round++)
            {
                var bad = pWelded.Where(Turned).SelectMany(t => new[] { t.A, t.B, t.C }).Where(i => !borderSet.Contains(i) && Mask(dSurf.Pos[i]) < 0.3f).ToHashSet();
                if (bad.Count == 0) break;
                // grow by one ring so the fix has room
                foreach (int i in bad.ToList()) foreach (int j in ring[i]) if (!borderSet.Contains(j) && Mask(dSurf.Pos[j]) < 0.3f) bad.Add(j);   // the eyes, nose and mouth keep their shape
                foreach (int i in bad) newPos[i] = ring[i].Aggregate(Vector3.Zero, (acc, j) => acc + newPos[j]) / ring[i].Count;
            }
            int folds1 = pWelded.Count(Turned);
            if (folds1 > folds0) { foreach (var kv in keep) newPos[kv.Key] = kv.Value; }   // smoothing made it worse: undone
            log.Add($"folds: {folds0} donor triangle(s) turned over by the bend, {folds1} after smoothing{(folds1 > folds0 ? " (worse: undone)" : "")}");
        }
        // folds: donor skin triangles the border fit turned over (against the placed face)
        res.Folded = pWelded.Count(t => Vector3.Dot(Vector3.Cross(newPos[t.B] - newPos[t.A], newPos[t.C] - newPos[t.A]), Vector3.Cross(W(dSurf.Pos[t.B]) - W(dSurf.Pos[t.A]), W(dSurf.Pos[t.C]) - W(dSurf.Pos[t.A]))) < 0);
        log.Add($"border fit: donor border moved onto the hole by up to {borderWas.Zip(bP).Max(x => Vector3.Distance(x.First, x.Second)) * 1000:F0} mm; band bent toward it; folded donor triangles {res.Folded}; mouth pocket vertices {pocket}, pulled {pocketPulled} (must be 0)");
        var strip = new List<(int A, int B, int C, Vector3 PA, Vector3 PB, Vector3 PC)>();
        {
            int i = 0, j = 0, nh = oh.Length, nb = ob.Length;
            while (i < nh || j < nb)
            {
                int hi0 = oh[i % nh], hi1 = oh[(i + 1) % nh], bj0 = ob[j % nb], bj1 = ob[(j + 1) % nb];
                if (j >= nb || (i < nh && ch[i + 1] <= cbd[j + 1]))
                { strip.Add((holeV[hi0], holeV[hi1], bV[bj0], holeP[hi0], holeP[hi1], bP[bj0])); i++; }
                else
                { strip.Add((holeV[hi0], bV[bj1], bV[bj0], holeP[hi0], bP[bj1], bP[bj0])); j++; }
            }
        }
        // facing: outward like the skin around the hole
        var skinN = FaceSurface.Normals(surf.Pos.Count, surf.Pos, keptSkin.Select(t => surf.Welded(t.Part, t.Tri)));
        var outward = hole.Aggregate(Vector3.Zero, (a, id) => a + skinN[id]);
        // one way for the whole strip (it runs one way round): the way most of its triangles face out
        var stripIdx = new List<uint>();
        int flipped = 0;
        foreach (var s in strip)
        {
            var n = Vector3.Cross(s.PB - s.PA, s.PC - s.PA);
            if (n.Length() < 1e-3f * g * g) continue;   // (nearly) no width: nothing to fold
            var nearN = skinN[hole[oh.MinBy(h => Vector3.DistanceSquared(holeP[h], s.PA))]];
            if (Vector3.Dot(n, nearN.LengthSquared() > 0 ? nearN : outward) < 0) flipped++;
        }
        bool flipAll = flipped * 2 > strip.Count;
        foreach (var s in strip) stripIdx.AddRange(flipAll ? [(uint)s.A, (uint)s.C, (uint)s.B] : [(uint)s.A, (uint)s.B, (uint)s.C]);
        log.Add($"weld: hole border {hole.Count} vertices, donor border {border.Count}, strip {strip.Count} triangles (in part {hm.Name}); {Math.Min(flipped, strip.Count - flipped)} of them face against the skin around (folds)");

        // rewrite the import's head parts: the cut triangles out, the strip into the host
        var newIdx = new List<uint>[parts.Count];
        for (int p = 0; p < parts.Count; p++)
        {
            newIdx[p] = [];
            for (int t = 0; t < parts[p].TriangleCount; t++)
                if (!dropTri.Contains((p, t))) newIdx[p].AddRange([parts[p].Indices[t * 3], parts[p].Indices[t * 3 + 1], parts[p].Indices[t * 3 + 2]]);
        }
        newIdx[host].AddRange(stripIdx);

        // ---- 5. colours: the import's, and the donor's own
        var gameTex = Source.GameModelSource.GameTextures(studio);
        RgbaImage? Game(string n) => gameTex.Get(n) is { } d ? new RgbaImage(d.Width, d.Height, d.Rgba) : null;
        var iSample = new FaceTransplantColour.Sampler(parts, fit.Materials, Game);
        bool Cheek(Vector3 p, FaceLandmarks l) { float dx = MathF.Abs(p.X - l.MidX) / l.Gap; return dx > 0.35f && dx < 0.9f && p.Y < l.EyeY - 0.35f * l.Gap && p.Y > l.MouthC.Y; }
        var iCheek = skinWelded.SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().Where(i => Cheek(surf.Pos[i], lmI)).Select(i => surf.Rep[i]).ToList();
        iSample.ChooseV(iCheek);
        var iSkin = FaceTransplantColour.Median(iCheek.Select(iSample.At));
        var iLip = FaceTransplantColour.Median(skinWelded.SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().Where(i => Vector2.Distance(new(surf.Pos[i].X, surf.Pos[i].Y), new(lmI.MouthC.X, lmI.MouthC.Y)) < 0.12f * g).Select(i => iSample.At(surf.Rep[i])));
        if (iSkin is { } sk && (iLip == null || Vector3.Distance(iLip.Value, sk) < 0.04f)) iLip = sk * new Vector3(0.95f, 0.8f, 0.78f);
        var eyeSamples = eyeL.Concat(eyeR).Where(i => surf.Pos[i].Z > (lmI.EyeL.Z + lmI.EyeR.Z) / 2 - 0.15f * g).Select(i => iSample.At(surf.Rep[i])).ToList();
        // the iris: coloured samples that are neither the white, the pupil nor a bright highlight
        var iIris = eyePieces.Count > 0 ? FaceTransplantColour.Median(eyeSamples.Where(c => FaceTransplantColour.Saturation(c) > 0.2f && MathF.Max(c.X, MathF.Max(c.Y, c.Z)) is > 0.12f and < 0.92f)) ?? FaceTransplantColour.Vivid(eyeSamples) : null;
        // the white of the eye: the import's, else plain white (a donor's own tinted white - Ganondorf's red - would stay)
        var iWhite = (eyePieces.Count > 0 ? FaceTransplantColour.Sclera(eyeSamples) : null) ?? new Vector3(0.93f, 0.92f, 0.9f);
        // hair / brows: the biggest other piece of the head above the eyes
        int hairK = Enumerable.Range(0, nPieces).Where(k => !skinSet.Contains(k) && !eyePieces.Contains(k) && Mid(k).Y > lmI.EyeY).DefaultIfEmpty(-1).MaxBy(k => k < 0 ? 0 : pieceIds[k].Count);
        var iHair = hairK >= 0 ? FaceTransplantColour.Median(pieceIds[hairK].Take(4000).Select(i => iSample.At(surf.Rep[i]))) : null;

        var dSample = new FaceTransplantColour.Sampler(dn.Src.Meshes, dn.Src.Materials, Game);
        var dSkinIds = dn.SkinTris.Select(t => dSurf.Welded(t.Part, t.Tri)).SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().ToList();
        var dCheek = dSkinIds.Where(i => Cheek(dSurf.Pos[i], lmD)).Select(i => dSurf.Rep[i]).ToList();
        dSample.ChooseV(dCheek);
        var dSkinC = FaceTransplantColour.Median(dCheek.Select(dSample.At));
        var dLip = FaceTransplantColour.Median(dSkinIds.Where(i => Vector2.Distance(new(dSurf.Pos[i].X, dSurf.Pos[i].Y), new(lmD.MouthC.X, lmD.MouthC.Y)) < 0.12f * gd).Select(i => dSample.At(dSurf.Rep[i])));
        log.Add($"colours (import -> from donor): skin {FaceTransplantColour.Hex(iSkin)} <- {FaceTransplantColour.Hex(dSkinC)}, lips {FaceTransplantColour.Hex(iLip)} <- {FaceTransplantColour.Hex(dLip)}, iris {FaceTransplantColour.Hex(iIris)}, white {FaceTransplantColour.Hex(iWhite)}, hair/brows {FaceTransplantColour.Hex(iHair)}; import V {(iSample.FlipV ? "flipped" : "as is")}");

        // donor materials, repainted
        var matMap = new Dictionary<int, int>();
        int MatFor(int dm)
        {
            if (matMap.TryGetValue(dm, out int at)) return at;
            var sm = dn.Src.Materials[dm];
            var copy = new SourceMaterial { Name = sm.Name, BaseColor = sm.BaseColor, FileTransparency = sm.FileTransparency, FileCutoff = sm.FileCutoff, GameTexture = sm.GameTexture };
            var img = sm.GameTexture != null ? Game(sm.GameTexture) : null;
            List<(Vector3, Vector3)>? refs = null;
            string n = sm.Name;
            if (img != null)
            {
                if (Regex.IsMatch(n, "Teeth|Tongue|Eye_Outer|EyeShadow|Eye_Shadow|brow|lash", RegexOptions.IgnoreCase)) refs = null;   // only the skin's albedo is repainted
                else if (Regex.IsMatch(n, "Eye_Inner|Iris", RegexOptions.IgnoreCase))
                {
                    var px = Pixels(img);
                    refs = [(new Vector3(0.04f), new Vector3(0.04f))];
                    if (iIris is { } ii && FaceTransplantColour.Vivid(px) is { } di) refs.Add((di, ii));
                    if (FaceTransplantColour.Sclera(px) is { } dw) refs.Add((dw, iWhite));
                }
                else if (Regex.IsMatch(n, "Eyebrow|Eyelash", RegexOptions.IgnoreCase))
                { if (iHair is { } h && FaceTransplantColour.Opaque(img) is { } db) refs = [(db, Regex.IsMatch(n, "lash", RegexOptions.IgnoreCase) ? h * 0.6f : h)]; }
                else if (iSkin is { } s && dSkinC is { } ds)
                { refs = [(ds, s)]; if (iLip is { } il && dLip is { } dl && Vector3.Distance(dl, ds) > 0.03f) refs.Add((dl, il)); }
            }
            if (refs != null && img != null)
            {
                var rp = FaceTransplantColour.Repaint(img, refs);
                copy.GameTexture = null; copy.EmbeddedAlbedo = (rp.W, rp.H, rp.Rgba);
            }
            matMap[dm] = at = fit.Materials.Count;
            fit.Materials.Add(copy);
            return at;
        }

        // ---- the donor's parts as import parts: bones by name onto the target's (a bone it lacks: its nearest parent the target has)
        var boneMap = new int[dn.Src.Bones.Count];
        for (int b = 0; b < boneMap.Length; b++)
        {
            int t = -1;
            for (int x = b; x >= 0 && t < 0; x = dn.Src.Bones[x].Parent) t = target.Bone(dn.Src.Bones[x].Name);
            boneMap[b] = t >= 0 ? t : headBone;
        }
        Vector3 WarpDir(Vector3 p, Vector3 d) { var a = W(p); var b = W(p + d * 0.002f); return (b - a).LengthSquared() > 1e-16f ? Vector3.Normalize(b - a) : d; }
        var added = new List<MeshData>();
        // the skin patch, compacted
        {
            var used = pWelded.SelectMany(w => new[] { w.A, w.B, w.C }).Distinct().ToList();
            var at = used.Select((id, k) => (id, k)).ToDictionary(x => x.id, x => x.k);
            var src = used.Select(id => dSurf.Rep[id].Vertex).ToArray();   // all in the skin part
            var m = Pick(dSkin, src);
            m.Name = "FaceTx_" + dSkin.Name;
            for (int k = 0; k < used.Count; k++) m.Positions[k] = newPos[used[k]];
            m.Indices = pWelded.SelectMany(w => new[] { (uint)at[w.A], (uint)at[w.B], (uint)at[w.C] }).ToArray();
            Remap(m, boneMap);
            m.Material = MatFor(dSkin.Material);
            added.Add(m);
        }
        foreach (int pi in dn.Whole)
        {
            var dm = dn.Src.Meshes[pi];
            var m = Pick(dm, Enumerable.Range(0, dm.VertexCount).ToArray());
            m.Name = "FaceTx_" + dm.Name;
            for (int v = 0; v < m.VertexCount; v++)
            {
                if (m.Normals.Length == m.VertexCount) m.Normals[v] = WarpDir(dm.Positions[v], dm.Normals[v]);
                if (m.Tangents != null) { var tg = m.Tangents[v]; var d = WarpDir(dm.Positions[v], new Vector3(tg.X, tg.Y, tg.Z)); m.Tangents[v] = new Vector4(d, tg.W); }
                m.Positions[v] = W(dm.Positions[v]);
            }
            m.Indices = (uint[])dm.Indices.Clone();
            Remap(m, boneMap);
            m.Material = MatFor(dm.Material);
            added.Add(m);
        }

        // commit the import's parts
        grow.Commit();
        for (int p = 0; p < parts.Count; p++) parts[p].Indices = newIdx[p].ToArray();

        // ---- normals over the donor skin, the strip and the hole's rim, welded across all of them
        {
            var all = parts.Append(added[0]).ToList();
            var ws = new FaceSurface(all);
            var tris = ws.Triangles().Select(t => ws.Welded(t.Part, t.Tri)).ToList();
            var n = FaceSurface.Normals(ws.Pos.Count, ws.Pos, tris);
            var seamPts = holeP.Concat(bP).ToList();
            void Set(int part, int v)
            {
                var m = all[part];
                if (m.Normals.Length != m.VertexCount) return;
                m.Normals[v] = n[ws.Id[part][v]];
                if (m.Tangents != null) { var t = m.Tangents[v]; var tv = new Vector3(t.X, t.Y, t.Z); tv -= Vector3.Dot(tv, m.Normals[v]) * m.Normals[v]; if (tv.LengthSquared() > 1e-12f) m.Tangents[v] = new Vector4(Vector3.Normalize(tv), t.W); }
            }
            for (int v = 0; v < added[0].VertexCount; v++) Set(all.Count - 1, v);
            for (int p = 0; p < parts.Count; p++)
                for (int v = 0; v < parts[p].VertexCount; v++)
                    if (p == host && v >= grow.First || seamPts.Any(q => Vector3.DistanceSquared(q, parts[p].Positions[v]) < (0.06f * g) * (0.06f * g))) Set(p, v);

            // ---- the seam check: open edges with an end on either border
            var open = FaceSurface.OpenEdges(tris);
            var seamIds = seamPts.Select(q => ws.Pos.FindIndex(x => Vector3.DistanceSquared(x, q) < 1e-12f)).Where(i => i >= 0).ToHashSet();
            // open edges the import's skin already had (by position: a seam between its unwelded parts) are not new holes
            var oldEdges = FaceSurface.OpenEdges(skinWelded).Select(e => (surf.Pos[e.From], surf.Pos[e.To])).ToList();
            bool WasOpen((int From, int To) e) => oldEdges.Any(o => (Vector3.DistanceSquared(o.Item1, ws.Pos[e.From]) < 1e-8f && Vector3.DistanceSquared(o.Item2, ws.Pos[e.To]) < 1e-8f) || (Vector3.DistanceSquared(o.Item2, ws.Pos[e.From]) < 1e-8f && Vector3.DistanceSquared(o.Item1, ws.Pos[e.To]) < 1e-8f));
            res.SeamOpenEdges = open.Count(e => (seamIds.Contains(e.From) || seamIds.Contains(e.To)) && !WasOpen(e));
            log.Add($"seam: {res.SeamOpenEdges} open edge(s) touching the weld (0 = no gap); open edges of the import's head skin: {openBefore.Count} before, the whole new head {open.Count} (the donor's own eye and mouth openings, closed by its eyes and teeth, are open edges)");
        }
        fit.Meshes.AddRange(added);

        // ---- 3c. the face bones: the donor's, warped with its face
        var before = new Dictionary<string, Vector3>(joints, StringComparer.Ordinal);
        var dFace = Subtree(dn.Src.Bones.Select(b => (b.Name, b.Parent)).ToList(), dn.Src.Bones.FindIndex(b => b.Name == "Face_Root"));
        float moveMax = 0; string moveWorst = "";
        var placed = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        for (int b = 0; b < dn.Src.Bones.Count; b++)
        {
            var bn = dn.Src.Bones[b];
            // Face_Root too: the written skeleton keeps each face bone's offset from it, so it must move with the face
            if (!dFace[b] || target.Bone(bn.Name) < 0) continue;
            var p = W(bn.BindWorld.Translation);
            placed[bn.Name] = p;
        }
        // target face bones the donor lacks: kept at their offset from their parent, scaled to the new face
        float scale = simScale;
        for (int b = 0; b < target.Bones.Count; b++)
        {
            if (!tFace[b] || placed.ContainsKey(target.Bones[b].Name)) continue;
            int par = target.Bones[b].Parent; if (par < 0) continue;
            var pn = target.Bones[par].Name;
            if (!placed.TryGetValue(pn, out var pp)) continue;
            placed[target.Bones[b].Name] = pp + (J(target, before, target.Bones[b].Name) - J(target, before, pn)) * scale;
        }
        // the build seats head gear on the player's own crown by moving Head_2 and EVERYTHING under it (Face_Root and the
        // face bones too: BuiltModel.SeatHeadGear). That move is worked out here the same way (on a copy of the joints)
        // and taken off the face bones beforehand, so they are written where they were placed.
        var seatMove = Vector3.Zero;
        if (plan.OwnShape && Swap.ModelSwap.IsPlayer(plan.TargetName))
        {
            foreach (var (name, p) in placed) plan.JointOverrides[name] = p;
            var j0 = Check.SwapCheck.BuildJoints(plan); var j1 = new Dictionary<string, Vector3>(j0, StringComparer.Ordinal);
            var seat = typeof(Build.BuiltModel).GetMethod("SeatHeadGear", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (seat != null)
            {
                seat.Invoke(null, [studio, plan, j1]);
                if (j0.TryGetValue("Face_Root", out var f0) && j1.TryGetValue("Face_Root", out var f1)) seatMove = f1 - f0;
            }
            log.Add($"head-gear seat moves Head_2 and the face under it by {seatMove.Length() * 1000:F0} mm in the build: {(seat == null ? "(couldn't be worked out)" : "taken off the face bones beforehand")}");
        }
        foreach (var (name, p) in placed)
        {
            plan.JointOverrides[name] = p - seatMove; res.Placed[name] = p;
            float d = Vector3.Distance(p, J(target, before, name));
            if (d > moveMax) { moveMax = d; moveWorst = name; }
        }
        res.BoneMoveMax = moveMax;
        // do they sit on the new face as the donor's sat on its own? depth under the skin, against the donor's (scaled)
        var dSkinSurf = new ClosestSurface(dn.SkinTris.Select(t => dSurf.Welded(t.Part, t.Tri)).Select(w => (dSurf.Pos[w.A], dSurf.Pos[w.B], dSurf.Pos[w.C])));
        var newSkin = new ClosestSurface(Enumerable.Range(0, added[0].TriangleCount).Select(t => (added[0].Positions[added[0].Indices[t * 3]], added[0].Positions[added[0].Indices[t * 3 + 1]], added[0].Positions[added[0].Indices[t * 3 + 2]])));
        float depthMax = 0; string depthWorst = "";
        foreach (var name in new[] { "Eyelid_Up_Mid_L", "Eyelid_Up_Mid_R", "Eyelid_Down_Mid_L", "Eyelid_Down_Mid_R", "Lip_Up", "Lip_Down", "Chin_Point", "Nose", "Eyebrow_Mid_L", "Eyebrow_Mid_R" })
        {
            int db = dn.Src.Bones.FindIndex(b => b.Name == name);
            if (db < 0 || !placed.TryGetValue(name, out var np)) continue;
            var dp = dn.Src.Bones[db].BindWorld.Translation;
            if (dSkinSurf.Closest(dp, gd) is not { } dq || newSkin.Closest(np, g) is not { } nq) continue;
            float diff = MathF.Abs(Vector3.Distance(np, nq) - Vector3.Distance(dp, dq) * scale);
            if (diff > depthMax) { depthMax = diff; depthWorst = name; }
        }
        res.BoneDepthMax = depthMax;
        log.Add($"face bones: {placed.Count} placed on the new face (warped with it); furthest from the plain import's {moveMax * 100:F1} cm ({moveWorst}); worst change of depth under the skin against the donor's {depthMax * 1000:F1} mm ({depthWorst})");

        // ---- distortion of the eyes and the nose
        var finalOf = new Dictionary<int, Vector3>(newPos);
        Vector3 Final(int id) => finalOf[id];
        var eyeTris = new List<(Vector3, Vector3, Vector3, Vector3, Vector3, Vector3)>(); var noseTris = new List<(Vector3, Vector3, Vector3, Vector3, Vector3, Vector3)>();
        foreach (var w in pWelded)
        {
            var (a, b, c) = w; var pa = dSurf.Pos[a]; var pb = dSurf.Pos[b]; var pc = dSurf.Pos[c];
            var cen = (pa + pb + pc) / 3;
            var tri = (pa, pb, pc, Final(a), Final(b), Final(c));
            if (Math.Min(Vector3.Distance(cen, lmD.EyeL), Vector3.Distance(cen, lmD.EyeR)) < 0.45f * gd) eyeTris.Add(tri);
            if (Vector3.Distance(cen, lmD.NoseTip) < 0.3f * gd) noseTris.Add(tri);
        }
        foreach (int pi in dn.Whole)
        {
            var dm = dn.Src.Meshes[pi];
            if (!Regex.IsMatch(dm.Name, "Eyelid|Eyelash|Shadow", RegexOptions.IgnoreCase)) continue;
            for (int t = 0; t < dm.TriangleCount; t++)
            {
                var pa = dm.Positions[dm.Indices[t * 3]]; var pb = dm.Positions[dm.Indices[t * 3 + 1]]; var pc = dm.Positions[dm.Indices[t * 3 + 2]];
                eyeTris.Add((pa, pb, pc, W(pa), W(pb), W(pc)));
            }
        }
        res.Eye = Distortion(eyeTris); res.Nose = Distortion(noseTris);
        string Ok((float E, float EM, float A, float AM) d) => d.E <= EdgeLimit && d.A <= AngleLimit ? "within" : "BEYOND";
        log.Add($"shape: eyes edge change p95 {res.Eye.EdgeP95:P0} (worst {res.Eye.EdgeMax:P0}), angle p95 {res.Eye.AngleP95:F1} deg (worst {res.Eye.AngleMax:F1}) - {Ok(res.Eye)} the limit ({EdgeLimit:P0}, {AngleLimit} deg)");
        log.Add($"shape: nose edge change p95 {res.Nose.EdgeP95:P0} (worst {res.Nose.EdgeMax:P0}), angle p95 {res.Nose.AngleP95:F1} deg (worst {res.Nose.AngleMax:F1}) - {Ok(res.Nose)} the limit");

        // ---- the materials again, for the new parts
        // parts the cut emptied (the import's eyes, brows, teeth) go; then the materials are resolved again for the new parts
        int emptied = fit.Meshes.RemoveAll(m => m.Indices.Length == 0);
        if (emptied > 0) log.Add($"{emptied} part(s) of the import were wholly inside the face and are gone");
        if (plan.Reresolve != null) plan.Materials = plan.Reresolve(null);
        foreach (var m in added) { int k = fit.Meshes.IndexOf(m); if (k < plan.Materials.PartMaterial.Length) log.Add($"  part {m.Name}: {m.TriangleCount:N0} triangles, material {fit.Materials[m.Material].Name} -> borrows {plan.Materials.For(k).Borrowed}"); }
        res.Done = true;
        return res;
    }

    static float SmoothStep(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    /// Edge-length and angle change of triangles, after the set's own size change (the median edge ratio) is taken out.
    static (float, float, float, float) Distortion(List<(Vector3 A, Vector3 B, Vector3 C, Vector3 A2, Vector3 B2, Vector3 C2)> tris)
    {
        if (tris.Count == 0) return (0, 0, 0, 0);
        var ratios = new List<float>(); var angles = new List<float>();
        foreach (var t in tris)
        {
            foreach (var (p, q, p2, q2) in new[] { (t.A, t.B, t.A2, t.B2), (t.B, t.C, t.B2, t.C2), (t.C, t.A, t.C2, t.A2) })
            { float l = Vector3.Distance(p, q); if (l > 1e-7f) ratios.Add(Vector3.Distance(p2, q2) / l); }
            angles.AddRange(new[] { Angle(t.A, t.B, t.C) - Angle(t.A2, t.B2, t.C2), Angle(t.B, t.C, t.A) - Angle(t.B2, t.C2, t.A2), Angle(t.C, t.A, t.B) - Angle(t.C2, t.A2, t.B2) }.Select(MathF.Abs));
        }
        var sorted = ratios.OrderBy(x => x).ToList();
        float s = sorted[sorted.Count / 2];
        var dev = ratios.Select(r => MathF.Abs(r / s - 1)).OrderBy(x => x).ToList();
        angles.Sort();
        return (dev[(int)(dev.Count * 0.95f)], dev[^1], angles[(int)(angles.Count * 0.95f)], angles[^1]);
    }

    static float Angle(Vector3 a, Vector3 b, Vector3 c)
    {
        var u = b - a; var v = c - a;
        if (u.LengthSquared() < 1e-14f || v.LengthSquared() < 1e-14f) return 0;
        return MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(u), Vector3.Normalize(v)), -1, 1)) * 180 / MathF.PI;
    }

    static List<Vector3> Pixels(RgbaImage img)
    {
        var l = new List<Vector3>();
        for (int i = 0; i < img.W * img.H; i += 5) if (img.Rgba[i * 4 + 3] > 128) l.Add(new Vector3(img.Rgba[i * 4], img.Rgba[i * 4 + 1], img.Rgba[i * 4 + 2]) / 255f);
        return l;
    }

    /// The vertices <paramref name="verts"/> of a part as a new part (every attribute; no triangles yet).
    static MeshData Pick(MeshData m, int[] verts)
    {
        T[]? P<T>(T[]? a, int stride = 1)
        {
            if (a == null || a.Length != m.VertexCount * stride) return null;
            var r = new T[verts.Length * stride];
            for (int i = 0; i < verts.Length; i++) Array.Copy(a, verts[i] * stride, r, i * stride, stride);
            return r;
        }
        var o = new MeshData
        {
            Name = m.Name, Material = m.Material,
            Positions = P(m.Positions)!, Normals = P(m.Normals) ?? [], Tangents = P(m.Tangents), Uv0 = P(m.Uv0) ?? new Vector2[verts.Length], Uv1 = P(m.Uv1), Colors = P(m.Colors),
            BoneIndices = P(m.BoneIndices, MeshData.MaxInfluences)!, Weights = P(m.Weights, MeshData.MaxInfluences)!,
        };
        foreach (var (k, v) in m.Extra) if (P(v) is { } pv) o.Extra[k] = pv;
        foreach (var (k, v) in m.Origins) o.Origins[k] = v;
        return o;
    }

    static void Remap(MeshData m, int[] map)
    {
        for (int i = 0; i < m.BoneIndices.Length; i++)
        {
            int b = m.BoneIndices[i];
            m.BoneIndices[i] = b >= 0 && b < map.Length ? map[b] : 0;
        }
        // two donor bones that land on one target bone: one influence
        for (int v = 0; v < m.VertexCount; v++)
            for (int a = 0; a < MeshData.MaxInfluences; a++)
                for (int b = a + 1; b < MeshData.MaxInfluences; b++)
                    if (m.Weights[v * 8 + b] > 0 && m.BoneIndices[v * 8 + b] == m.BoneIndices[v * 8 + a] && m.Weights[v * 8 + a] > 0)
                    { m.Weights[v * 8 + a] += m.Weights[v * 8 + b]; m.Weights[v * 8 + b] = 0; m.BoneIndices[v * 8 + b] = 0; }
    }

    /// New vertices for a part: copies of one of its vertices (every attribute) at a new spot; written by Commit.
    sealed class Grow(MeshData m)
    {
        readonly List<(int Src, Vector3 Pos)> _add = [];
        public readonly int First = m.VertexCount;
        public int Add(int src, Vector3 pos) { _add.Add((src, pos)); return First + _add.Count - 1; }

        public void Commit()
        {
            if (_add.Count == 0) return;
            int n = First, k = _add.Count;
            T[] G<T>(T[] a, int stride = 1)
            {
                var r = new T[(n + k) * stride];
                Array.Copy(a, r, a.Length);
                for (int i = 0; i < k; i++) Array.Copy(a, _add[i].Src * stride, r, (n + i) * stride, stride);
                return r;
            }
            m.Positions = G(m.Positions);
            for (int i = 0; i < k; i++) m.Positions[n + i] = _add[i].Pos;
            if (m.Normals.Length == n) m.Normals = G(m.Normals);
            if (m.Tangents?.Length == n) m.Tangents = G(m.Tangents);
            if (m.Uv0.Length == n) m.Uv0 = G(m.Uv0);
            if (m.Uv1?.Length == n) m.Uv1 = G(m.Uv1);
            if (m.Colors?.Length == n) m.Colors = G(m.Colors);
            foreach (var key in m.Extra.Keys.ToList()) if (m.Extra[key].Length == n) m.Extra[key] = G(m.Extra[key]);
            m.BoneIndices = G(m.BoneIndices, MeshData.MaxInfluences);
            m.Weights = G(m.Weights, MeshData.MaxInfluences);
        }
    }
}
