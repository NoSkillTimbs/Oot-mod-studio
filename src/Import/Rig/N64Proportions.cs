using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Body parts of a model on the game's skeleton, measured in the game's bind pose: each part's extent along its bone and
/// its width (side to side) and depth (front to back) at a few stations along it. Used to compare an N64 play-as model,
/// fitted onto the game's joints, with the game's own character part by part, and to reshape it toward the game's
/// proportions (<see cref="RigFitter.Options.MatchN64Proportions"/>).
public static class N64Proportions
{
    public enum Piece { Head, Torso, UpperArm, Forearm, Hand, Thigh, Shin, Foot }

    public readonly record struct Key(Piece Piece, int Side)
    {
        public override string ToString() => Side == 0 ? Piece.ToString() : $"{Piece}_{(Side > 0 ? "L" : "R")}";
        public bool IsLimb => Piece is Piece.UpperArm or Piece.Forearm or Piece.Thigh or Piece.Shin;
    }

    /// The part a game bone belongs to: its own or its nearest ancestor's body slot (helpers, hair, cloth and face
    /// bones go with the body bone above them). Null: no body bone above it.
    public static Key? PieceOfBone(PreviewModel t, int bone)
    {
        for (int b = bone, n = 0; b >= 0 && b < t.Bones.Count && n < 512; b = t.Bones[b].Parent, n++)
            if (RigSlots.ByTarget.TryGetValue(t.Bones[b].Name, out var e))
                return e.Slot.Part switch
                {
                    Part.Hips or Part.Spine or Part.Clavicle => new Key(Piece.Torso, 0),
                    Part.Neck or Part.Head or Part.Eye => new Key(Piece.Head, 0),
                    Part.UpperArm => new Key(Piece.UpperArm, e.Slot.Side),
                    Part.Forearm => new Key(Piece.Forearm, e.Slot.Side),
                    Part.Hand or Part.Finger => new Key(Piece.Hand, e.Slot.Side),
                    Part.Thigh => new Key(Piece.Thigh, e.Slot.Side),
                    Part.Calf => new Key(Piece.Shin, e.Slot.Side),
                    Part.Foot or Part.Toe => new Key(Piece.Foot, e.Slot.Side),
                    _ => null,
                };
        return null;
    }

    /// A part's frame in the game's bind pose: origin, along the bone (U), side to side (S), front to back (F), and the
    /// length between its two joints (limbs; 0 for the head, torso, hand and foot, measured by their own extent).
    public sealed record Frame(Vector3 O, Vector3 U, Vector3 S, Vector3 F, float Len)
    {
        public (float A, float S, float F) Local(Vector3 p) { var d = p - O; return (Vector3.Dot(d, U), Vector3.Dot(d, S), Vector3.Dot(d, F)); }
        public Vector3 World(float a, float s, float f) => O + a * U + s * S + f * F;
    }

    static string Sd(int side) => side > 0 ? "L" : "R";

    static Vector3 J(PreviewModel t, string name) => t.Bone(name) is int b && b >= 0 ? t.Bones[b].BindWorld.Translation : new Vector3(float.NaN);

    static Frame Along(Vector3 a, Vector3 b, bool keepLen = true)
    {
        var u = b - a; float len = u.Length(); u /= len;
        var f = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, u) * u;
        f = f.LengthSquared() < 1e-6f ? Vector3.UnitY : Vector3.Normalize(f);
        return new Frame(a, u, Vector3.Cross(f, u), f, keepLen ? len : 0);
    }

    /// The frame of a part on the game's skeleton; null when the target lacks its joints.
    public static Frame? FrameOf(PreviewModel t, Key k)
    {
        string sd = k.Side == 0 ? "" : Sd(k.Side);
        Frame? f = k.Piece switch
        {
            Piece.Head => new Frame(J(t, "Neck"), Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ, 0),
            Piece.Torso => new Frame(J(t, "Waist"), Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ, 0),
            Piece.UpperArm => Along(J(t, $"Arm_1_{sd}"), J(t, $"Arm_2_{sd}")),
            Piece.Forearm => Along(J(t, $"Arm_2_{sd}"), J(t, $"Wrist_{sd}")),
            Piece.Hand => Along(J(t, $"Wrist_{sd}"), J(t, $"Finger_C_1_{sd}") is { X: not float.NaN } c ? c : J(t, $"Wrist_Finger_C_{sd}"), keepLen: false),
            Piece.Thigh => Along(J(t, $"Leg_1_{sd}"), J(t, $"Leg_2_{sd}")),
            Piece.Shin => Along(J(t, $"Leg_2_{sd}"), J(t, $"Ankle_{sd}")),
            // the foot: forward along the floor (heel to toe), across, and up (its "depth" is its height)
            Piece.Foot => J(t, $"Ankle_{sd}") is var a && J(t, $"Toe_{sd}") is var toe && !float.IsNaN(a.X) && !float.IsNaN(toe.X)
                ? new Frame(a, Vector3.Normalize(new Vector3(toe.X - a.X, 0, toe.Z - a.Z)), Vector3.Cross(Vector3.UnitY, Vector3.Normalize(new Vector3(toe.X - a.X, 0, toe.Z - a.Z))), Vector3.UnitY, 0)
                : null,
            _ => null,
        };
        if (f == null || float.IsNaN(f.O.X) || float.IsNaN(f.U.X) || f.U.LengthSquared() < 0.5f) return null;
        return f;
    }

    /// One station: width and depth of the points within a band around a point along the part.
    public readonly record struct Station(float T, float A, float W, float D, int N);

    /// A part's size: its extent along the frame (A0..A1, from the frame's origin) and stations along it.
    public sealed class Size
    {
        public required Key Key { get; init; }
        public required Frame Frame { get; init; }
        public int Count { get; init; }
        public float A0 { get; init; }
        public float A1 { get; init; }
        public float S0 { get; init; }
        public float S1 { get; init; }
        public float F0 { get; init; }
        public float F1 { get; init; }
        public List<Station> Stations { get; } = [];
        /// Width and depth over the middle stations (the part's typical section), the median of the stations used.
        public float MidW { get; set; }
        public float MidD { get; set; }
        public float Width => S1 - S0;
        public float Depth => F1 - F0;
        public float Length => A1 - A0;
    }

    /// Where the stations go along a part and which of them make its typical section ("mid"): fractions of the joint
    /// length for limbs; of the height over the base of the neck for the head (its typical section is the upper head,
    /// above the ears, which stick out at different heights on different models); of the part's own extent for the hand
    /// and foot. The torso's stations are at the target's own joint heights (<see cref="TorsoStations"/>).
    public static (float[] T, float Lo, float Hi) StationsOf(Piece p) => p switch
    {
        Piece.UpperArm or Piece.Forearm or Piece.Thigh or Piece.Shin => ([0.1f, 0.3f, 0.5f, 0.7f, 0.9f], 0.25f, 0.75f),
        Piece.Head => ([0.15f, 0.35f, 0.55f, 0.75f, 0.82f, 0.9f], 0.72f, 0.92f),
        _ => ([0.2f, 0.4f, 0.6f, 0.8f], 0.15f, 0.85f),
    };

    /// The torso's stations, as heights over the target's Waist joint: hips (5 cm under the hip joints), waist (Spine_1),
    /// lower chest (Spine_2), upper chest (halfway to the shoulder joints) and shoulders (the shoulder joints). Its typical
    /// section is waist to upper chest; the hips and shoulders are where the legs and arms meet it.
    public static (string Name, float A)[] TorsoStations(PreviewModel t)
    {
        float w = J(t, "Waist").Y, hip = J(t, "Leg_1_L").Y, s1 = J(t, "Spine_1").Y, s2 = J(t, "Spine_2").Y, sh = J(t, "Arm_1_L").Y;
        if (float.IsNaN(w + hip + s1 + s2 + sh)) return [];
        return [("hips", hip - 0.05f - w), ("waist", s1 - w), ("lower chest", s2 - w), ("upper chest", (s2 + sh) / 2 - w), ("shoulders", sh - w)];
    }

    /// A triangle of a model in the bind pose, tagged with the part most of its corners belong to.
    public readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, Key K);

    /// Measures the parts of a model (bind-pose triangles, each tagged with its part) on the target's skeleton. Stations
    /// cut the surface (each triangle crossing the station's plane adds its two crossing points), so a low-poly part
    /// made of a few rings of vertices measures as its surface, not as its vertices.
    public static Dictionary<Key, Size> Measure(PreviewModel target, IEnumerable<Tri> tris)
    {
        var res = new Dictionary<Key, Size>();
        foreach (var g in tris.GroupBy(x => x.K))
        {
            if (FrameOf(target, g.Key) is not { } fr) continue;
            var loc = g.Select(t => (fr.Local(t.A), fr.Local(t.B), fr.Local(t.C))).ToList();
            if (loc.Count < 2) continue;
            var pts = loc.SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }).ToList();
            var size = new Size
            {
                Key = g.Key, Frame = fr, Count = loc.Count,
                A0 = pts.Min(x => x.A), A1 = pts.Max(x => x.A), S0 = pts.Min(x => x.S), S1 = pts.Max(x => x.S), F0 = pts.Min(x => x.F), F1 = pts.Max(x => x.F),
            };
            float lo, hi;
            if (g.Key.Piece == Piece.Torso)
            {
                var st = TorsoStations(target);
                for (int i = 0; i < st.Length; i++) { var (w, d, n) = Cut(loc, st[i].A); size.Stations.Add(new Station(i, st[i].A, w, d, n)); }
                (lo, hi) = (1, 3);
            }
            else
            {
                (var ts, lo, hi) = StationsOf(g.Key.Piece);
                float a0 = fr.Len > 0 || g.Key.Piece == Piece.Head ? 0 : size.A0, span = fr.Len > 0 ? fr.Len : size.A1 - a0;
                if (span < 1e-4f) continue;
                foreach (var t in ts)
                {
                    var (w, d, n) = Cut(loc, a0 + t * span);
                    size.Stations.Add(new Station(t, a0 + t * span, w, d, n));
                }
            }
            var mid = size.Stations.Where(s => s.T >= lo && s.T <= hi && s.N >= 2).ToList();
            if (mid.Count > 0) { size.MidW = Median(mid.Select(s => s.W)); size.MidD = Median(mid.Select(s => s.D)); }
            res[g.Key] = size;
        }
        return res;
    }

    /// Width and depth of a part's surface cut by the plane at <paramref name="a"/> along its frame.
    public static (float W, float D, int N) Cut(IEnumerable<((float A, float S, float F) P, (float A, float S, float F) Q, (float A, float S, float F) R)> tris, float a)
    {
        float s0 = float.MaxValue, s1 = float.MinValue, f0 = float.MaxValue, f1 = float.MinValue; int n = 0;
        void Add(float s, float f) { s0 = MathF.Min(s0, s); s1 = MathF.Max(s1, s); f0 = MathF.Min(f0, f); f1 = MathF.Max(f1, f); }
        void Edge((float A, float S, float F) p, (float A, float S, float F) q)
        {
            if ((p.A - a) * (q.A - a) > 0 || p.A == q.A) return;
            float u = (a - p.A) / (q.A - p.A);
            Add(p.S + u * (q.S - p.S), p.F + u * (q.F - p.F));
        }
        foreach (var (p, q, r) in tris)
        {
            float lo = MathF.Min(p.A, MathF.Min(q.A, r.A)), hi = MathF.Max(p.A, MathF.Max(q.A, r.A));
            if (a < lo || a > hi) continue;
            n++; Edge(p, q); Edge(q, r); Edge(r, p);
        }
        return n == 0 ? (0, 0, 0) : (s1 - s0, f1 - f0, n);
    }

    static float Median(IEnumerable<float> xs) { var l = xs.OrderBy(x => x).ToList(); return l.Count == 0 ? 0 : l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2; }

    /// Tags triangles by part: each corner's part, the triangle going to the part of most of its corners (the first
    /// corner's on a three-way split). Null parts are left out.
    public static List<Tri> Tag(Vector3[] pos, uint[] idx, Key?[] partOf)
    {
        var res = new List<Tri>(idx.Length / 3);
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            var a = partOf[idx[i]]; var b = partOf[idx[i + 1]]; var c = partOf[idx[i + 2]];
            var k = a == b || a == c ? a : b == c ? b : a;
            if (k is { } kk) res.Add(new Tri(pos[idx[i]], pos[idx[i + 1]], pos[idx[i + 2]], kk));
        }
        return res;
    }

    /// The target character's triangles by part, in its bind pose (each vertex by its strongest bone). With
    /// <paramref name="include"/>, only the meshes it accepts (by mesh name).
    public static List<Tri> TargetTris(PreviewModel target, Func<string, bool>? include = null)
    {
        var res = new List<Tri>();
        var cache = new Dictionary<int, Key?>();
        foreach (var m in target.Meshes)
        {
            if (include != null && !include(m.Name)) continue;
            var parts = new Key?[m.Positions.Length];
            for (int v = 0; v < m.Positions.Length; v++)
            {
                int best = -1; float bw = 0;
                for (int k = 0; k < m.Influences; k++) if (m.Weights[v * m.Influences + k] > bw) { bw = m.Weights[v * m.Influences + k]; best = m.Bones[v * m.Influences + k]; }
                if (best < 0) continue;
                if (!cache.TryGetValue(best, out var key)) cache[best] = key = PieceOfBone(target, best);
                parts[v] = key;
            }
            res.AddRange(Tag(m.Positions, m.Indices, parts));
        }
        return res;
    }

    public static string Describe(Size s) =>
        $"{s.Key,-11} n={s.Count,6} along {s.A0 * 100,6:F1}..{s.A1 * 100,6:F1} (len {s.Length * 100,5:F1}) width {s.Width * 100,5:F1} depth {s.Depth * 100,5:F1} | mid W {s.MidW * 100,5:F1} D {s.MidD * 100,5:F1} | " +
        string.Join(" ", s.Stations.Select(st => $"t{st.T:0.00}:{st.W * 100:F1}x{st.D * 100:F1}"));

    // ================================================================== the reference: the target's own parts

    /// The target character's triangles to compare a model with: every part with what it wears (sleeves, gauntlets,
    /// boots: the silhouette the player sees), except that the head is only the meshes that are mostly head (face, eyes,
    /// hair): Link's cap is part of his tunic's meshes and is left out, so the head is matched to his head and hair and
    /// head gear (which hides or replaces the cap) sits on it as on his.
    public static List<Tri> ReferenceTris(PreviewModel target)
    {
        var res = new List<Tri>();
        var cache = new Dictionary<int, Key?>();
        foreach (var m in target.Meshes)
        {
            var parts = new Key?[m.Positions.Length];
            int head = 0, all = 0;
            for (int v = 0; v < m.Positions.Length; v++)
            {
                int best = -1; float bw = 0;
                for (int k = 0; k < m.Influences; k++) if (m.Weights[v * m.Influences + k] > bw) { bw = m.Weights[v * m.Influences + k]; best = m.Bones[v * m.Influences + k]; }
                if (best < 0) continue;
                if (!cache.TryGetValue(best, out var key)) cache[best] = key = PieceOfBone(target, best);
                parts[v] = key;
                if (key is { } kk) { all++; if (kk.Piece == Piece.Head) head++; }
            }
            bool headMesh = all > 0 && head * 2 >= all;
            res.AddRange(Tag(m.Positions, m.Indices, parts).Where(tr => tr.K.Piece != Piece.Head || headMesh));
        }
        return res;
    }

    // ================================================================== the rule

    /// How far one part is reshaped: factors along its bone and across it (side to side, front to back), as asked
    /// (Raw: the target's size over the model's) and as applied (after the strength and the limits).
    public sealed record Factor(Key Key, float Along, float W, float D, float RawAlong, float RawW, float RawD)
    {
        /// Torso only: width and depth factors at its stations (<see cref="TorsoStations"/>), the first and last 1.
        public (float W, float D, float RawW, float RawD)[]? Stations { get; init; }
        /// The part is far from the target's (a factor beyond <see cref="Foreign"/>): a design, not a fit, so it's left as
        /// it is. A foreign head leaves the whole model as it is (not a Link-shaped model: e.g. a play-as of another character).
        public bool Skipped { get; init; }
    }

    /// Beyond this factor (or under its inverse) a part isn't reshaped: the model is meant to differ there.
    public const float Foreign = 1.6f;
    static bool IsForeign(params float[] raw) => raw.Any(r => r > Foreign || r < 1 / Foreign);

    /// The limits of the reshaping (see <see cref="RigFitter.Options"/>).
    public sealed record Limits(float Strength, float SectionMin = 0.8f, float SectionMax = 1.2f, float HeadMin = 0.85f, float HeadMax = 1.35f,
                                float EndMin = 0.85f, float EndMax = 1.15f, float FaceStretch = 0.2f);

    static float Ratio(float want, float have) => want > 1e-3f && have > 1e-3f ? want / have : 1;

    /// The factors that take each part of a model (its triangles, tagged by part, on the target's skeleton) toward the
    /// target's part: limbs across only (their joints are the game's), the hand and foot also along (from the wrist /
    /// ankle; the foot's height is kept so it stays on the floor), the head along (its height over the base of the neck,
    /// to the target's head and hair) and across (its upper head, above the ears), the torso across at its stations.
    /// Strength 0 = no change, 1 = the target's sizes, each within the limits; the head's height over its width (as seen
    /// from the front, "face stretch") is kept within 1 +- <see cref="Limits.FaceStretch"/> by splitting the difference.
    public static List<Factor> Factors(PreviewModel target, IEnumerable<Tri> model, Limits lim, List<Tri>? reference = null)
    {
        var want = Measure(target, reference ?? ReferenceTris(target));
        var have = Measure(target, model);
        float s = Math.Clamp(lim.Strength, 0, 1);
        float Go(float raw, float min, float max) => Math.Clamp(1 + s * (raw - 1), min, max);
        var res = new List<Factor>();
        foreach (var (k, h) in have.OrderBy(x => x.Key.Piece).ThenBy(x => x.Key.Side))
        {
            if (!want.TryGetValue(k, out var w)) continue;
            float ra = 1, rw = Ratio(w.MidW, h.MidW), rd = Ratio(w.MidD, h.MidD);
            switch (k.Piece)
            {
                case Piece.Head: ra = Ratio(w.A1, h.A1); break;
                case Piece.Hand: ra = Ratio(w.A1, h.A1); break;
                case Piece.Foot: ra = Ratio(w.Length, h.Length); rd = 1; break;
            }
            if (k.Piece == Piece.Torso)
            {
                var st = new (float W, float D, float RawW, float RawD)[h.Stations.Count];
                for (int i = 0; i < st.Length; i++)
                {
                    bool inner = i > 0 && i < st.Length - 1 && i < w.Stations.Count && h.Stations[i].N >= 2 && w.Stations[i].N >= 2;
                    float sw = inner ? Ratio(w.Stations[i].W, h.Stations[i].W) : 1, sdp = inner ? Ratio(w.Stations[i].D, h.Stations[i].D) : 1;
                    st[i] = (Go(sw, lim.SectionMin, lim.SectionMax), Go(sdp, lim.SectionMin, lim.SectionMax), sw, sdp);
                }
                res.Add(new Factor(k, 1, Go(rw, lim.SectionMin, lim.SectionMax), Go(rd, lim.SectionMin, lim.SectionMax), 1, rw, rd) { Stations = st });
                continue;
            }
            if (IsForeign(ra, rw, rd)) { res.Add(new Factor(k, 1, 1, 1, ra, rw, rd) { Skipped = true }); continue; }
            float fa = k.Piece == Piece.Head ? Go(ra, lim.HeadMin, lim.HeadMax) : k.Piece is Piece.Hand or Piece.Foot ? Go(ra, lim.EndMin, lim.EndMax) : 1;
            float fw = Go(rw, lim.SectionMin, lim.SectionMax), fd = k.Piece == Piece.Foot ? 1 : Go(rd, lim.SectionMin, lim.SectionMax);
            if (k.Piece == Piece.Head && fw > 0)
            {
                // the face: its height over its width within the limit, the difference split between the two
                float r = fa / fw, hiR = 1 + lim.FaceStretch, loR = 1 / hiR;
                if (r > hiR || r < loR)
                {
                    float kk = MathF.Sqrt(r / (r > hiR ? hiR : loR));
                    fa /= kk; fw *= kk;
                }
            }
            res.Add(new Factor(k, fa, fw, fd, ra, rw, rd));
        }
        return res;
    }

    static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }

    /// Within this distance of another part's vertex (a seam: the rings where two N64 limbs meet), a vertex isn't moved
    /// (fading in over it), so the seams of two parts that meet stay where they are and keep meeting.
    public const float SeamFade = 0.025f;

    /// Reshapes an N64 model's parts toward the target's (<see cref="Factors"/>), each about its own pivot in its own
    /// frame: limbs across, fading to none at both joints; the hand and foot from the wrist / ankle; the head about the
    /// base of the neck (all of its height, its width and depth fading in above the neck); the torso across at its
    /// stations, none at the hips and shoulders. Every vertex near a seam stays (<see cref="SeamFade"/>). Vertices are
    /// assigned to parts by their strongest source bone (<paramref name="partOf"/>). Returns the factors applied.
    public static List<Factor> Apply(PreviewModel target, List<MeshData> meshes, Func<int, int, Key?> partOf, Limits lim, bool skipHead)
    {
        var parts = meshes.Select((m, mi) => Enumerable.Range(0, m.VertexCount).Select(v => partOf(mi, v)).ToArray()).ToList();
        var tris = meshes.SelectMany((m, mi) => Tag(m.Positions, m.Indices, parts[mi])).ToList();
        var factors = Factors(target, tris, lim).Where(f => !(skipHead && f.Key.Piece == Piece.Head)).ToList();
        if (lim.Strength <= 0 || factors.Any(f => f.Key.Piece == Piece.Head && f.Skipped)) return factors;
        var by = factors.ToDictionary(f => f.Key);
        var have = Measure(target, tris);
        // seams: each vertex's distance to the nearest vertex of another part (before anything moves)
        var all = new List<(Vector3 P, Key K)>();
        for (int mi = 0; mi < meshes.Count; mi++) for (int v = 0; v < meshes[mi].VertexCount; v++) if (parts[mi][v] is { } k) all.Add((meshes[mi].Positions[v], k));
        float Seam(Vector3 p, Key k)
        {
            float best = float.MaxValue;
            foreach (var (q, kq) in all) if (kq != k) { float d = Vector3.DistanceSquared(p, q); if (d < best) best = d; }
            return best == float.MaxValue ? 1 : Smooth(0, SeamFade, MathF.Sqrt(best));
        }
        var torsoSt = TorsoStations(target);
        foreach (var (mi, m) in meshes.Select((m, i) => (i, m)))
        {
            for (int v = 0; v < m.VertexCount; v++)
            {
                if (parts[mi][v] is not { } k || !by.TryGetValue(k, out var f) || !have.TryGetValue(k, out var h)) continue;
                var fr = h.Frame;
                var p = m.Positions[v];
                var (a, sd, fd) = fr.Local(p);
                float ka = 1, kw = 1, kd = 1, fc = 0;
                switch (k.Piece)
                {
                    case Piece.UpperArm or Piece.Forearm or Piece.Thigh or Piece.Shin:
                    {
                        float t = Math.Clamp(a / fr.Len, 0, 1), b = Smooth(0, 0.3f, t) * Smooth(0, 0.3f, 1 - t);
                        kw = 1 + (f.W - 1) * b; kd = 1 + (f.D - 1) * b;
                        break;
                    }
                    case Piece.Hand:
                    {
                        float b = Smooth(0, 0.35f, h.A1 > 1e-4f ? a / h.A1 : 0);
                        ka = 1 + (f.Along - 1) * b; kw = 1 + (f.W - 1) * b; kd = 1 + (f.D - 1) * b;
                        break;
                    }
                    case Piece.Foot:
                    {
                        // under the ankle ring (the foot's top meets the shin): fades in toward the sole
                        float drop = -fd, depth = MathF.Max(1e-3f, -h.F0);
                        float b = Smooth(0.15f, 0.5f, drop / depth);
                        ka = 1 + (f.Along - 1) * b; kw = 1 + (f.W - 1) * b;
                        break;
                    }
                    case Piece.Head:
                    {
                        if (a <= 0) break;
                        float t = h.A1 > 1e-4f ? a / h.A1 : 0, b = Smooth(0.1f, 0.35f, t);
                        ka = f.Along; kw = 1 + (f.W - 1) * b; kd = 1 + (f.D - 1) * b; fc = (h.F0 + h.F1) / 2;
                        break;
                    }
                    case Piece.Torso when f.Stations is { } st && st.Length == torsoSt.Length && st.Length > 1:
                    {
                        int i = 0; while (i < st.Length - 2 && a > torsoSt[i + 1].A) i++;
                        float u = Math.Clamp((a - torsoSt[i].A) / MathF.Max(1e-4f, torsoSt[i + 1].A - torsoSt[i].A), 0, 1);
                        u = Smooth(0, 1, u);
                        kw = st[i].W + (st[i + 1].W - st[i].W) * u; kd = st[i].D + (st[i + 1].D - st[i].D) * u;
                        break;
                    }
                }
                if (ka == 1 && kw == 1 && kd == 1) continue;
                float fade = Seam(p, k);
                if (fade <= 0) continue;
                var q = fr.World(a * ka, sd * kw, fc + (fd - fc) * kd);
                m.Positions[v] = p + (q - p) * fade;
                if (v < m.Normals.Length)
                {
                    // normals of a stretched surface: the inverse of the stretch, in the part's frame
                    var n = m.Normals[v];
                    float na = Vector3.Dot(n, fr.U), ns = Vector3.Dot(n, fr.S), nf = Vector3.Dot(n, fr.F);
                    float ea = 1 + (ka - 1) * fade, es = 1 + (kw - 1) * fade, ef = 1 + (kd - 1) * fade;
                    var nn = na / ea * fr.U + ns / es * fr.S + nf / ef * fr.F;
                    if (nn.LengthSquared() > 1e-12f) m.Normals[v] = Vector3.Normalize(nn);
                }
            }
        }
        return factors;
    }

    /// One line per part for the import's notes.
    public static string Describe(List<Factor> fs) =>
        string.Join("; ", fs.Where(f => f.Key.Side >= 0 && !f.Skipped).Select(f => f.Key.Piece switch
        {
            Piece.Head => $"head height x{f.Along:0.00} (x{f.RawAlong:0.00} to the game's), width x{f.W:0.00} (x{f.RawW:0.00}), depth x{f.D:0.00} (x{f.RawD:0.00}), face {(f.Along / f.W - 1) * 100:+0;-0}% longer",
            Piece.Torso => $"torso width x{string.Join("/", (f.Stations ?? []).Skip(1).SkipLast(1).Select(x => x.W.ToString("0.00")))} depth x{string.Join("/", (f.Stations ?? []).Skip(1).SkipLast(1).Select(x => x.D.ToString("0.00")))} (waist/chest)",
            Piece.Hand or Piece.Foot => $"{f.Key.Piece.ToString().ToLowerInvariant()} length x{f.Along:0.00} width x{f.W:0.00}{(f.Key.Piece == Piece.Hand ? $" depth x{f.D:0.00}" : "")}",
            _ => $"{f.Key.Piece.ToString().ToLowerInvariant()} width x{f.W:0.00} depth x{f.D:0.00}",
        })) + (fs.Any(f => f.Skipped) ? $"; left as they are (too far from the game's to be a fit): {string.Join(", ", fs.Where(f => f.Skipped).Select(f => f.Key))}" : "");
}