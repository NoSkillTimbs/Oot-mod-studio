using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Import.Fit;

/// THE CLIP CHECK (import-fit design F, stage 2): one check of a body against everything the game draws over it
/// (the worn tunic, gauntlets and boots, head gear, back items, the mod's own covers), in a set of poses. Pure: no
/// window, no files; the callers hand it the posed inputs (<see cref="ClipPieces"/> asks GameDrawModel for the pieces,
/// <see cref="ClipPoses"/> makes the poses) and the fix (<see cref="ClipFix"/>) reads its answer.
///
/// THE MEASURE: radial, against the limb's own bone line, per body vertex and pose. Every body vertex p belongs to
/// the bone that weighs it most; that bone's LINE runs from its joint to its main child joint (the forearm: elbow to
/// wrist; a bone with no child further than 3 cm uses the line through its vertices' centre). From the closest point
/// a on the line a ray goes out through p (the radius r_b = |p - a|) and on, 50 mm past p; the piece's triangles it
/// meets give r_out, the outermost of them.
///  * IN THE PIECE'S FOOTPRINT: the ray from the line through p meets the piece, and so do the rays 6 mm either side
///    of p along the line (a point just inside a cuff's open end is not counted as covered);
///  * THROUGH by depth = r_b - r_out (> 1 mm): the skin lies outside the piece's outer surface, so it is seen and the
///    piece sinks into it; UNDER: depth <= 0 (the piece's surface lies over the skin);
///  * a patch is HIDEABLE when every one of its points is in the footprint in every pose (hiding it shows the piece's
///    own surface there, no hole), else PARTLY VISIBLE.
/// Why not the test probe's normal-ray pairing: on fat N64 limbs it paired 3-19 points per arm (a vertex normal on a
/// faceted limb points off the cuff), so most of the forearm was never measured. The radial ray always starts on the
/// bone line inside the limb, so it measures thin limbs (Link's sleeve) and fat ones (an N64 forearm) alike, every
/// vertex. Validated by the control: adult Link through his own gauntlets, boots and tunics in the seven poses (0
/// points through; ClipCheckTests), and a synthetic limb and cuff with known 5 / 10 / 20 mm overlaps (within 1 mm).
public static class ClipCheck
{
    public const float ThroughM = 0.001f;   // deeper than 1 mm counts as through
    public const float ReachM = 0.05f;      // the ray looks 50 mm past the skin
    public const float EdgeM = 0.006f;      // the footprint test's step along the line
    const float Cell = 0.025f;

    /// Runs the check. <paramref name="bodyHidden"/>: the body's materials hidden in each piece's state (from
    /// <see cref="GameDrawPlan"/>); <paramref name="poses"/>: the body's poses with the helper rule already applied.
    public static ClipReport Run(PreviewModel body, IReadOnlyList<WornPiece> pieces, IReadOnlyList<CheckPose> poses, CancellationToken cancel = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var rep = new ClipReport { Body = body };
        var axes = Axes.Of(body);
        // per pose: body world matrices and skinned vertices (shared by every piece)
        var posed = new List<(Matrix4x4[] World, Vector3[][] P)>();
        foreach (var cp in poses)
        {
            cancel.ThrowIfCancellationRequested();
            var w = body.World(cp.Pose);
            var skin = new Matrix4x4[w.Length];
            for (int i = 0; i < w.Length; i++) skin[i] = body.Bones[i].InverseBind * w[i];
            posed.Add((w, body.Meshes.Select(me => SkinAll(me, skin)).ToArray()));
        }
        foreach (var piece in pieces)
        {
            cancel.ThrowIfCancellationRequested();
            rep.Pieces.Add(RunPiece(body, axes, piece, poses, posed, cancel));
        }
        rep.Seconds = sw.Elapsed.TotalSeconds;
        return rep;
    }

    static PieceResult RunPiece(PreviewModel body, Axes axes, WornPiece piece, IReadOnlyList<CheckPose> poses, List<(Matrix4x4[] World, Vector3[][] P)> posed, CancellationToken cancel)
    {
        int nm = body.Meshes.Count;
        var r = new PieceResult(piece, body, poses.Count);
        var inner = Inner(body, piece);
        for (int k = 0; k < nm; k++)
        {
            int n = body.Meshes[k].Positions.Length;
            r.Depth[k] = new float[n]; Array.Fill(r.Depth[k], float.NegativeInfinity);
            r.InFootAll[k] = new bool[n]; r.UnderAll[k] = new bool[n]; r.WorstPose[k] = new int[n];
            r.ThroughPoses[k] = new ulong[n];
            r.CentreAll[k] = new bool[n]; r.CentreDepth[k] = new float[n]; Array.Fill(r.CentreDepth[k], float.NegativeInfinity);
            if (inner[k]) { Array.Fill(r.InFootAll[k], true); Array.Fill(r.UnderAll[k], true); Array.Fill(r.CentreAll[k], true); }
            Array.Fill(r.WorstPose[k], -1);
        }
        for (int pi = 0; pi < poses.Count; pi++)
        {
            cancel.ThrowIfCancellationRequested();
            var (world, P) = posed[pi];
            var tris = PieceTriangles(piece, body, world, axes);
            if (tris.Count == 0) { for (int k = 0; k < nm; k++) if (inner[k]) { Array.Fill(r.InFootAll[k], false); Array.Fill(r.UnderAll[k], false); Array.Fill(r.CentreAll[k], false); } continue; }
            var grid = new Grid(tris.Select(x => (x.A, x.B, x.C)).ToList(), tris.Select(x => x.Line).ToArray());
            var lo = grid.Min - new Vector3(ReachM + 0.03f); var hi = grid.Max + new Vector3(ReachM + 0.03f);
            for (int k = 0; k < nm; k++)
            {
                if (!inner[k]) continue;
                var me = body.Meshes[k];
                var pk = P[k];
                int kk = k, pose = pi;
                // each vertex writes only its own slots; the grid is read-only: vertices in parallel
                Parallel.For(0, pk.Length, new ParallelOptions { CancellationToken = cancel }, v =>
                {
                    var p = pk[v];
                    if (p.X < lo.X || p.Y < lo.Y || p.Z < lo.Z || p.X > hi.X || p.Y > hi.Y || p.Z > hi.Z) { r.InFootAll[kk][v] = false; r.UnderAll[kk][v] = false; r.CentreAll[kk][v] = false; return; }
                    int b = axes.BoneOf(me, v);
                    if (b < 0) { r.InFootAll[kk][v] = false; r.UnderAll[kk][v] = false; r.CentreAll[kk][v] = false; return; }
                    var (a0, a1) = axes.Line(b, world);
                    var m = Measure(grid, p, a0, a1, b, axes, out float? centre);
                    if (centre is { } cd) { if (cd > r.CentreDepth[kk][v]) r.CentreDepth[kk][v] = cd; } else r.CentreAll[kk][v] = false;
                    if (m is not { } d) { r.InFootAll[kk][v] = false; r.UnderAll[kk][v] = false; return; }
                    if (d > 0) r.UnderAll[kk][v] = false;
                    if (d > r.Depth[kk][v]) { r.Depth[kk][v] = d; r.WorstPose[kk][v] = pose; }
                    if (d > ThroughM && pose < 64) r.ThroughPoses[kk][v] |= 1UL << pose;
                });
            }
        }
        // the piece's own hands (the game's gauntlets carry a gloved hand): the body's hand under them is replaced
        r.Hand = piece.Kind == PieceKind.Gauntlets ? HandOf(body, piece) : null;
        r.HiddenHand = r.Hand == null ? null : PalmOf(body, r.Hand);
        r.Clips.AddRange(Patches(body, r, poses));
        return r;
    }

    /// The depth (m, + = through) at p against the piece, or null when p is not in the piece's footprint.
    /// <paramref name="centre"/>: the depth by the ray through p alone (null: it meets nothing): set for a point in the
    /// band just inside a cuff's open end too, where the rays beside it leave the piece (the gear fit's falloff band).
    static float? Measure(Grid g, Vector3 p, Vector3 a0, Vector3 a1, int line, Axes axes, out float? centre)
    {
        centre = null;
        var ax = a1 - a0; float len2 = ax.LengthSquared();
        Vector3 u = len2 > 1e-10f ? ax / MathF.Sqrt(len2) : Vector3.UnitY;
        float t = len2 > 1e-10f ? Math.Clamp(Vector3.Dot(p - a0, ax) / len2, -0.25f, 1.25f) : 0;
        var a = a0 + ax * t;
        var rv = p - a; float rb = rv.Length();
        if (rb < 1e-4f) return null;
        var dir = rv / rb;
        // the ray and the two beside it along the line
        float? outer = g.Outer(a, dir, rb + ReachM, line, axes);
        if (outer is not { } ro) return null;
        centre = rb - ro;
        if (g.Outer(a + u * EdgeM, dir, rb + ReachM, line, axes) == null || g.Outer(a - u * EdgeM, dir, rb + ReachM, line, axes) == null) return null;
        return rb - ro;
    }

    /// Which body meshes are checked against a piece: drawn in the piece's state (not hidden), not the writer's
    /// empty placeholders, and (a mod's own cover) only the skin it covers.
    static bool[] Inner(PreviewModel body, WornPiece piece)
    {
        var res = new bool[body.Meshes.Count];
        for (int k = 0; k < res.Length; k++)
        {
            var me = body.Meshes[k];
            if (!me.Visible || !Drawn(me)) continue;
            if (me.Material >= 0 && me.Material < body.Materials.Count && piece.BodyHidden.Contains(body.Materials[me.Material].Name)) continue;
            if (piece.InnerMeshes != null && !piece.InnerMeshes.Contains(k)) continue;
            if (piece.OwnMeshes != null && piece.OwnMeshes.Contains(k)) continue;
            res[k] = true;
        }
        return res;
    }

    /// The piece's drawn triangles in the pose (world space), each with the body's bone line it follows (the line of
    /// the body bone of the same name as the piece bone weighing its first corner most; a hung item: its attach bone's).
    static List<(Vector3 A, Vector3 B, Vector3 C, int Line)> PieceTriangles(WornPiece piece, PreviewModel body, Matrix4x4[] bodyWorld, Axes axes)
    {
        var m = piece.Model;
        var res = new List<(Vector3, Vector3, Vector3, int)>();
        int attachLine = -1;
        Matrix4x4[]? skin = null; Matrix4x4 rigid = Matrix4x4.Identity;
        if (piece.OwnMeshes != null)
        {
            skin = new Matrix4x4[bodyWorld.Length];
            for (int i = 0; i < skin.Length; i++) skin[i] = body.Bones[i].InverseBind * bodyWorld[i];
        }
        else if (piece.BoundByBoneName) skin = BoneBind.Skin(m, body, bodyWorld);
        else
        {
            int b = piece.AttachBone != null ? body.Bone(piece.AttachBone) : -1;
            if (b < 0) return res;
            rigid = piece.AttachOffset * bodyWorld[b];
            attachLine = axes.LineOfBone(b);
        }
        // a piece bone the body lacks follows its nearest ancestor the body has
        var bodyBone = new int[m.Bones.Count];
        for (int i = 0; i < bodyBone.Length; i++)
        {
            int j = piece.OwnMeshes != null ? i : -1;
            for (int p = i; j < 0 && p >= 0; p = m.Bones[p].Parent) j = body.Bone(m.Bones[p].Name);
            bodyBone[i] = j;
        }
        for (int k = 0; k < m.Meshes.Count; k++)
        {
            var me = m.Meshes[k];
            if (piece.OwnMeshes != null ? !piece.OwnMeshes.Contains(k) : !me.Visible || (me.Material >= 0 && me.Material < m.Materials.Count && piece.Hidden.Contains(m.Materials[me.Material].Name))) continue;
            var pos = skin != null ? SkinAll(me, skin) : me.Positions.Select(p => Vector3.Transform(p, rigid)).ToArray();
            var idx = me.Indices;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                var a = pos[idx[t]]; var b = pos[idx[t + 1]]; var c = pos[idx[t + 2]];
                if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f) continue;
                int line = attachLine;
                if (line < 0) { int pb = Dominant(me, (int)idx[t]); line = pb >= 0 && pb < bodyBone.Length && bodyBone[pb] >= 0 ? axes.LineOfBone(bodyBone[pb]) : -1; }
                res.Add((a, b, c, line));
            }
        }
        return res;
    }

    /// A mesh that draws something: at least one LOD0 triangle with an area (the writer's empty stand-ins, kept for a
    /// game part's name, draw nothing).
    internal static bool Drawn(PreviewMesh me)
    {
        var idx = me.Indices;
        for (int t = 0; t + 2 < idx.Length; t += 3)
            if (Vector3.Cross(me.Positions[idx[t + 1]] - me.Positions[idx[t]], me.Positions[idx[t + 2]] - me.Positions[idx[t]]).LengthSquared() > 1e-14f) return true;
        return false;
    }

    internal static Vector3[] SkinAll(PreviewMesh me, Matrix4x4[] skin)
    {
        var res = new Vector3[me.Positions.Length];
        for (int v = 0; v < res.Length; v++)
        {
            Vector3 acc = default; float ws = 0;
            for (int i = 0; i < me.Influences; i++)
            {
                float w = me.Weights[v * me.Influences + i];
                if (w <= 0) continue;
                int b = me.Bones[v * me.Influences + i];
                if (b < 0 || b >= skin.Length) continue;
                acc += Vector3.Transform(me.Positions[v], skin[b]) * w; ws += w;
            }
            res[v] = ws > 0 ? acc / ws : me.Positions[v];
        }
        return res;
    }

    /// The bone weighing a vertex most, or -1.
    internal static int Dominant(PreviewMesh me, int v)
    {
        int bb = -1; float bw = 0;
        for (int i = 0; i < me.Influences; i++) { float w = me.Weights[v * me.Influences + i]; if (w > bw) { bw = w; bb = me.Bones[v * me.Influences + i]; } }
        return bb;
    }

    /// The body's vertices the gauntlet's own gloved hand replaces: those weighed most to a hand bone (the wrist or a
    /// bone under it), when the piece itself draws vertices on the wrist or under it. Null: the piece has no hand.
    static bool[][]? HandOf(PreviewModel body, WornPiece piece)
    {
        var m = piece.Model;
        int pieceHand = 0;
        foreach (var me in m.Meshes)
            for (int v = 0; v < me.Positions.Length; v++)
                if (Dominant(me, v) is int b and >= 0 && b < m.Bones.Count && IsHandBone(m, b)) pieceHand++;
        if (pieceHand < 30) return null;
        var res = new bool[body.Meshes.Count][];
        for (int k = 0; k < res.Length; k++)
        {
            var me = body.Meshes[k];
            res[k] = new bool[me.Positions.Length];
            if (!Drawn(me)) continue;
            for (int v = 0; v < me.Positions.Length; v++) res[k][v] = Dominant(me, v) is int b and >= 0 && b < body.Bones.Count && IsHandBone(body, b);
        }
        return res;
    }

    /// The part of the hand the gauntlets hide: the hand without its fingers. The game hides Link's glove (G_Glove) but
    /// not his skin (Mt_Hand): his fingers show out of the gauntlets' glove, fingertips through it. Hiding the model's
    /// whole hand left most imports wearing gauntlets with no fingers at all.
    static bool[][] PalmOf(PreviewModel body, bool[][] hand)
    {
        var res = new bool[hand.Length][];
        for (int k = 0; k < hand.Length; k++)
        {
            var me = body.Meshes[k];
            res[k] = new bool[hand[k].Length];
            for (int v = 0; v < hand[k].Length; v++) res[k][v] = hand[k][v] && !IsFinger(body, Dominant(me, v));
        }
        return res;
    }

    /// A finger bone (Finger_A_1_L…) or one under it: past the knuckles, where the gauntlets' glove ends.
    internal static bool IsFinger(PreviewModel m, int b)
    {
        for (int p = b; p >= 0; p = m.Bones[p].Parent)
        {
            string n = m.Bones[p].Name;
            if (n.StartsWith("Finger_", StringComparison.Ordinal)) return true;
            if (n.StartsWith("Wrist_", StringComparison.Ordinal)) return false;
        }
        return false;
    }

    internal static bool IsHandBone(PreviewModel m, int b)
    {
        for (int p = b; p >= 0; p = m.Bones[p].Parent) if (m.Bones[p].Name.StartsWith("Wrist_", StringComparison.Ordinal)) return true;
        return false;
    }

    /// One row per body part and piece: the vertices through by more than 1 mm in any pose.
    static IEnumerable<Clip> Patches(PreviewModel body, PieceResult r, IReadOnlyList<CheckPose> poses)
    {
        var byPart = new Dictionary<string, List<(int K, int V)>>(StringComparer.Ordinal);
        for (int k = 0; k < body.Meshes.Count; k++)
            for (int v = 0; v < r.Depth[k].Length; v++)
                if (r.Depth[k][v] > ThroughM && !(r.Hand != null && r.Hand[k][v]))   // the doubled hand is its own row (ClipFix), not a clip
                {
                    string part = PartName(body, Dominant(body.Meshes[k], v));
                    if (!byPart.TryGetValue(part, out var l)) byPart[part] = l = [];
                    l.Add((k, v));
                }
        foreach (var (part, list) in byPart.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            float max = 0, sum = 0, area = 0; int worst = -1; ulong posesMask = 0; bool hideable = true;
            foreach (var (k, v) in list)
            {
                float d = r.Depth[k][v], a = VertexArea(body.Meshes[k], v);
                if (d > max) { max = d; worst = r.WorstPose[k][v]; }
                sum += d * a; area += a; posesMask |= r.ThroughPoses[k][v];
                if (!r.InFootAll[k][v]) hideable = false;
            }
            var names = Enumerable.Range(0, Math.Min(64, poses.Count)).Where(i => (posesMask & (1UL << i)) != 0).Select(i => poses[i].Words).Distinct().ToList();
            yield return new Clip
            {
                Part = part, Piece = r.Piece.Name, PieceKind = r.Piece.Kind, MaxMm = max * 1000, MeanMm = area > 0 ? sum / area * 1000 : max * 1000,
                WorstPose = worst >= 0 ? poses[worst].Words : "", Poses = names, Vertices = list.Count, Hideable = hideable,
                Patch = list,
            };
        }
    }

    static float VertexArea(PreviewMesh me, int v)
    {
        // a third of the area of the LOD0 triangles using it (computed lazily per mesh)
        var a = _areas.GetValue(me, m =>
        {
            var res = new float[m.Positions.Length];
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint i0 = m.Indices[t], i1 = m.Indices[t + 1], i2 = m.Indices[t + 2];
                float ar = Vector3.Cross(m.Positions[i1] - m.Positions[i0], m.Positions[i2] - m.Positions[i0]).Length() / 6;
                res[i0] += ar; res[i1] += ar; res[i2] += ar;
            }
            return res;
        });
        return v < a.Length ? Math.Max(a[v], 1e-9f) : 1e-9f;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PreviewMesh, float[]> _areas = new();

    /// "Left forearm", "Right foot", "Body" ... from a bone's name (its own or its nearest named ancestor's).
    public static string PartName(PreviewModel m, int b)
    {
        for (int p = b; p >= 0 && p < m.Bones.Count; p = m.Bones[p].Parent)
        {
            string n = m.Bones[p].Name;
            string side = n.EndsWith("_L", StringComparison.Ordinal) || n.Contains("_L_", StringComparison.Ordinal) ? "Left " : n.EndsWith("_R", StringComparison.Ordinal) || n.Contains("_R_", StringComparison.Ordinal) ? "Right " : "";
            string? what = n.StartsWith("Wrist", StringComparison.Ordinal) ? "hand"
                : n.StartsWith("Arm_2", StringComparison.Ordinal) ? "forearm"
                : n.StartsWith("Arm_1", StringComparison.Ordinal) ? "upper arm"
                : n.StartsWith("Clavicle", StringComparison.Ordinal) ? "shoulder"
                : n.StartsWith("Ankle", StringComparison.Ordinal) || n.StartsWith("Toe", StringComparison.Ordinal) ? "foot"
                : n.StartsWith("Leg_2", StringComparison.Ordinal) ? "lower leg"
                : n.StartsWith("Leg_1", StringComparison.Ordinal) ? "thigh"
                : n.StartsWith("Head", StringComparison.Ordinal) || n.StartsWith("Neck", StringComparison.Ordinal) ? "head"
                : n.StartsWith("Spine", StringComparison.Ordinal) || n.StartsWith("Waist", StringComparison.Ordinal) ? "body"
                : null;
            if (what != null) { var s = side + what; return char.ToUpperInvariant(s[0]) + s[1..]; }
        }
        return "Body";
    }

    // ------------------------------------------------------------------ bone lines

    /// Each bone's line in its own space: the joint to its main child joint, or through its vertices' centre.
    internal sealed class Axes
    {
        readonly Vector3[] _end;          // bone-local end of the line (the start is the joint)
        readonly int[] _lineBone;          // the bone whose line a vertex of this bone uses
        Axes(Vector3[] end, int[] lineBone) { _end = end; _lineBone = lineBone; }

        public int BoneOf(PreviewMesh me, int v) { int b = Dominant(me, v); return b >= 0 && b < _lineBone.Length ? _lineBone[b] : -1; }
        public int LineOfBone(int b) => b >= 0 && b < _lineBone.Length ? _lineBone[b] : -1;
        int[] _lineParent = [];
        /// A piece triangle counts for a body point when it follows the point's own limb segment or the one next to it
        /// (a cuff over the wrist joint, a boot over the ankle): never another limb (a hand hanging beside the hip).
        public bool SameLimb(int line, int other) =>
            other >= 0 && other == line;

        public (Vector3 A, Vector3 B) Line(int b, Matrix4x4[] world) => (world[b].Translation, Vector3.Transform(_end[b], world[b]));

        public static Axes Of(PreviewModel m)
        {
            int n = m.Bones.Count;
            var bind = m.Bones.Select(b => b.BindWorld).ToArray();
            var count = new int[n]; var sum = new Vector3[n];
            foreach (var me in m.Meshes)
                for (int v = 0; v < me.Positions.Length; v++)
                    if (Dominant(me, v) is int b and >= 0 && b < n) { count[b]++; sum[b] += me.Positions[v]; }
            var sub = (int[])count.Clone();
            for (int i = n - 1; i >= 0; i--) { int p = m.Bones[i].Parent; if (p >= 0 && p < i) sub[p] += sub[i]; }
            var end = new Vector3[n]; var hasLine = new bool[n];
            for (int b = 0; b < n; b++)
            {
                var o = bind[b].Translation;
                int best = -1;
                for (int c = 0; c < n; c++)
                    if (m.Bones[c].Parent == b && Vector3.Distance(bind[c].Translation, o) >= 0.03f && (best < 0 || sub[c] > sub[best])) best = c;
                Vector3 target;
                if (best >= 0) { target = bind[best].Translation; hasLine[b] = true; }
                else if (count[b] > 0 && Vector3.Distance(sum[b] / count[b], o) > 0.01f) target = o + 2 * (sum[b] / count[b] - o);
                else target = o;
                Matrix4x4.Invert(bind[b], out var inv);
                end[b] = Vector3.Transform(target, inv);
            }
            // a bone with no child line: a helper or finger lying on its parent's line (within 3 cm) uses that line;
            // else one with vertices of its own (a head, a hat) its own line through their centre; else its ancestor's
            var lineBone = new int[n];
            for (int b = 0; b < n; b++)
            {
                if (hasLine[b]) { lineBone[b] = b; continue; }
                int p = m.Bones[b].Parent;
                while (p >= 0 && !hasLine[p]) p = m.Bones[p].Parent;
                bool onParent = false;
                if (p >= 0)
                {
                    var a0 = bind[p].Translation; var a1 = Vector3.Transform(end[p], bind[p]); var ax = a1 - a0;
                    float t = ax.LengthSquared() > 1e-10f ? Math.Clamp(Vector3.Dot(bind[b].Translation - a0, ax) / ax.LengthSquared(), 0, 1) : 0;
                    onParent = Vector3.Distance(a0 + ax * t, bind[b].Translation) < 0.03f;
                }
                lineBone[b] = onParent || count[b] < 20 ? (p >= 0 ? p : b) : b;
            }
            var lineParent = new int[n];
            for (int b = 0; b < n; b++) { int p = m.Bones[b].Parent; lineParent[b] = p >= 0 ? lineBone[p] : -1; while (p >= 0 && lineParent[b] == lineBone[b]) { p = m.Bones[p].Parent; lineParent[b] = p >= 0 ? lineBone[p] : -1; } }
            return new Axes(end, lineBone) { _lineParent = lineParent };
        }
    }

    // ------------------------------------------------------------------ ray grid

    sealed class Grid
    {
        readonly List<(Vector3 A, Vector3 B, Vector3 C)> _t;
        readonly int[] _line;
        readonly Dictionary<(int, int, int), List<int>> _cells = [];
        public Vector3 Min { get; } = new(float.MaxValue);
        public Vector3 Max { get; } = new(float.MinValue);

        public Grid(List<(Vector3 A, Vector3 B, Vector3 C)> tris, int[] lines)
        {
            _line = lines;
            _t = tris;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int i = 0; i < tris.Count; i++)
            {
                var (a, b, c) = tris[i];
                var tl = Vector3.Min(a, Vector3.Min(b, c)); var th = Vector3.Max(a, Vector3.Max(b, c));
                lo = Vector3.Min(lo, tl); hi = Vector3.Max(hi, th);
                var (x0, y0, z0) = Key(tl); var (x1, y1, z1) = Key(th);
                for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                {
                    if (!_cells.TryGetValue((x, y, z), out var l)) _cells[(x, y, z)] = l = [];
                    l.Add(i);
                }
            }
            Min = lo; Max = hi;
        }

        static (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));

        /// The largest t in (0, maxT] where the ray o + t·d meets a triangle, or null. Walks the cells the ray passes
        /// through (3D DDA); a triangle is in every cell its box overlaps, so no hit is missed. Read-only: thread-safe.
        public float? Outer(Vector3 o, Vector3 d, float maxT, int line, Axes axes)
        {
            float best = -1;
            int x = (int)MathF.Floor(o.X / Cell), y = (int)MathF.Floor(o.Y / Cell), z = (int)MathF.Floor(o.Z / Cell);
            int sx = d.X > 0 ? 1 : -1, sy = d.Y > 0 ? 1 : -1, sz = d.Z > 0 ? 1 : -1;
            float Next(float p, float dir, int c, int s) => MathF.Abs(dir) < 1e-9f ? float.MaxValue : (((c + (s > 0 ? 1 : 0)) * Cell) - p) / dir;
            float tx = Next(o.X, d.X, x, sx), ty = Next(o.Y, d.Y, y, sy), tz = Next(o.Z, d.Z, z, sz);
            float dx = MathF.Abs(d.X) < 1e-9f ? float.MaxValue : Cell / MathF.Abs(d.X), dy = MathF.Abs(d.Y) < 1e-9f ? float.MaxValue : Cell / MathF.Abs(d.Y), dz = MathF.Abs(d.Z) < 1e-9f ? float.MaxValue : Cell / MathF.Abs(d.Z);
            float tc = 0;
            while (tc <= maxT)
            {
                if (_cells.TryGetValue((x, y, z), out var l))
                    foreach (int i in l)
                    {
                        if (!axes.SameLimb(line, _line[i])) continue;
                        var (a, b, c) = _t[i];
                        if (Hit(o, d, a, b, c) is { } t && t > 1e-5f && t <= maxT && t > best) best = t;
                    }
                if (tx <= ty && tx <= tz) { tc = tx; tx += dx; x += sx; }
                else if (ty <= tz) { tc = ty; ty += dy; y += sy; }
                else { tc = tz; tz += dz; z += sz; }
            }
            return best > 0 ? best : null;
        }
        static float? Hit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
        {
            var e1 = b - a; var e2 = c - a;
            var pv = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, pv);
            if (MathF.Abs(det) < 1e-12f) return null;
            float inv = 1 / det;
            var tv = o - a; float u = Vector3.Dot(tv, pv) * inv;
            if (u < -1e-5f || u > 1 + 1e-5f) return null;
            var qv = Vector3.Cross(tv, e1); float v = Vector3.Dot(d, qv) * inv;
            if (v < -1e-5f || u + v > 1 + 1e-5f) return null;
            return Vector3.Dot(e2, qv) * inv;
        }
    }
}

public enum PieceKind { Tunic, Gauntlets, Boots, HeadGear, BackItem, ModCover }

/// Something the game draws over the body, as the check sees it.
public sealed class WornPiece
{
    /// Plain words: "Golden Gauntlets", "Iron Boots", "Bunny Hood", "the stowed Hylian Shield", "the mod's own arm cover".
    public required string Name { get; init; }
    public required PieceKind Kind { get; init; }
    /// The piece's model (for a mod's own cover: the body itself, with <see cref="OwnMeshes"/>).
    public required PreviewModel Model { get; init; }
    /// The piece's own materials hidden in its state.
    public IReadOnlySet<string> Hidden { get; init; } = new HashSet<string>();
    /// The body's materials the game hides while this piece is worn (GameDrawPlan.Wearer.HiddenMaterials).
    public IReadOnlySet<string> BodyHidden { get; init; } = new HashSet<string>();
    /// Posed by copying the wearer's bones of the same names (armour); false: hung rigidly on <see cref="AttachBone"/>.
    public bool BoundByBoneName { get; init; } = true;
    public string? AttachBone { get; init; }
    /// Applied before the attach bone's world matrix (row vectors).
    public Matrix4x4 AttachOffset { get; init; } = Matrix4x4.Identity;
    /// The body's material group this piece hides (the game's: G_Glove, G_Boots, G_Body), or null.
    public string? HideGroup { get; init; }
    /// A mod's own cover: the body's meshes that are the cover, and the meshes it covers.
    public IReadOnlySet<int>? OwnMeshes { get; init; }
    public IReadOnlySet<int>? InnerMeshes { get; init; }
}

/// One pose of the body (helper rule applied), with the words the report uses ("in the sword slash").
public sealed record CheckPose(string Name, string Words, Pose Pose);

/// Slimmer: the gear fit (<see cref="ClipShrink"/>) draws a slimmer copy while the piece is worn.
public enum ClipVerdict { Open, Hidden, Pulled, HandReplaced, UserFixable, TooDeep, LeftVisible, Ignored, Slimmer }

/// One row of the list: a body part through a piece.
public sealed class Clip
{
    public required string Part { get; init; }
    public required string Piece { get; init; }
    public PieceKind PieceKind { get; init; }
    public float MaxMm { get; init; }
    /// Area-weighted mean depth of the patch's vertices through (each at its worst pose).
    public float MeanMm { get; init; }
    public string WorstPose { get; init; } = "";
    public IReadOnlyList<string> Poses { get; init; } = [];
    public int Vertices { get; init; }
    /// Every point of the patch lies in the piece's footprint in every pose.
    public bool Hideable { get; init; }
    /// Shallow enough (under 6 mm) to pull in, and not pulled: the import screen offers "Pull in" on its row.
    public bool Pullable { get; set; }
    /// (body mesh, vertex) of every point through.
    public IReadOnlyList<(int K, int V)> Patch { get; init; } = [];
    public ClipVerdict Verdict { get; set; }
    /// What the fix did, in plain words ("hidden under the gauntlet (fixed)").
    public string Outcome { get; set; } = "";
    /// Stable id for Ignore and the side-file: "Golden Gauntlets|Left forearm".
    public string Id => $"{Piece}|{Part}";

    /// "Left forearm through the Golden Gauntlets: 14 mm in the sword slash — hidden under the gauntlet (fixed)".
    public string Sentence => Words != null ? $"{Words}{(Outcome.Length > 0 ? " — " + Outcome : "")}"
        : $"{Part} through the {Piece}: {MaxMm:0} mm{(WorstPose.Length > 0 ? " " + WorstPose : "")}{(Outcome.Length > 0 ? " — " + Outcome : "")}";
    /// A row that isn't a depth (the doubled hand): its own words.
    public string? Words { get; init; }
}

public sealed class PieceResult(WornPiece piece, PreviewModel body, int poses)
{
    public WornPiece Piece { get; } = piece;
    public int PoseCount { get; } = poses;
    /// Per body mesh and vertex: the deepest depth through (m) in the poses where it was in the footprint (-inf: never).
    public float[][] Depth { get; } = new float[body.Meshes.Count][];
    /// In the footprint in every pose.
    public bool[][] InFootAll { get; } = new bool[body.Meshes.Count][];
    /// In the footprint and under the piece's surface in every pose.
    public bool[][] UnderAll { get; } = new bool[body.Meshes.Count][];
    public int[][] WorstPose { get; } = new int[body.Meshes.Count][];
    public ulong[][] ThroughPoses { get; } = new ulong[body.Meshes.Count][];
    /// The ray through the point alone meets the piece in every pose (in the footprint, or in the band just inside an
    /// open end), and its deepest depth there (m; -inf: never met).
    public bool[][] CentreAll { get; } = new bool[body.Meshes.Count][];
    public float[][] CentreDepth { get; } = new float[body.Meshes.Count][];
    /// The body's hand vertices the piece's own hand replaces (null: it has no hand).
    public bool[][]? Hand { get; internal set; }
    /// The part of <see cref="Hand"/> hidden while the gauntlets are worn: the hand without its fingers.
    public bool[][]? HiddenHand { get; internal set; }
    public List<Clip> Clips { get; } = [];
}

public sealed class ClipReport
{
    public required PreviewModel Body { get; init; }
    public List<PieceResult> Pieces { get; } = [];
    public double Seconds { get; set; }
    public IEnumerable<Clip> Clips => Pieces.SelectMany(p => p.Clips);
    /// Every point through, all pieces: per body mesh and vertex, 0..1 (full at 10 mm), for the preview's red patches.
    public float[]?[] Highlight(Func<Clip, bool>? which = null)
    {
        var res = new float[]?[Body.Meshes.Count];
        foreach (var pr in Pieces)
            foreach (var c in pr.Clips.Where(which ?? (_ => true)))
                foreach (var (k, v) in c.Patch)
                {
                    res[k] ??= new float[Body.Meshes[k].Positions.Length];
                    res[k]![v] = MathF.Max(res[k]![v], Math.Clamp(pr.Depth[k][v] / 0.01f, 0.35f, 1));
                }
        return res;
    }
}
