using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Rig;

/// The eyebrows of a face: pieces of their own lying on the forehead. Many engines draw them over everything, so a file may have them
/// at any depth; the game draws what is in front, and its clips move them straight over a forehead that is round.
public static class BrowFit
{
    const int K = MeshData.MaxInfluences;
    /// So far in front of the skin a brow is drawn whole.
    const float Clear = 0.0005f;
    static readonly Regex Name = new("brow|(?<![a-z])[lr]?mayu(ge)?(?![a-z])", RegexOptions.IgnoreCase);

    /// The brows of a model and the skin they lie on, told once at rest.
    internal sealed class Brows
    {
        readonly record struct Tri(int M, int A, int B, int C);
        readonly record struct Spot(Tri T, Vector3 At, float Area, int Piece, bool Back);
        static readonly Vector3[] Places = [new(.9f, .05f, .05f), new(.05f, .9f, .05f), new(.05f, .05f, .9f), new(1 / 3f, 1 / 3f, 1 / 3f)];
        readonly PreviewModel _to; readonly IReadOnlyList<MeshData> _parts; readonly int _head; readonly Matrix4x4[] _bind, _back; readonly float _size;
        readonly List<Spot> _spots = []; readonly List<Tri> _skin = [], _other = []; readonly bool[][] _used; readonly List<Vector3[]> _rest;
        readonly List<HashSet<(int M, int V)>> _pieces = [];
        /// The model has eyebrows of their own.
        public bool Any => _spots.Count > 0;
        public bool OnSkin => _skin.Count > 0;
        public int Triangles { get; }
        /// From the outer end of one to the outer end of the other.
        public float Wide => _size;

        public Brows(PreviewModel to, IReadOnlyList<MeshData> parts, Func<int, string> material)
        {
            _to = to; _parts = parts; _head = to.Bone("Head"); _rest = [.. parts.Select(p => p.Positions)]; _used = [.. parts.Select(p => new bool[p.VertexCount])]; _bind = to.World(Pose.Bind(to)); _back = [.. _bind.Select(w => Matrix4x4.Invert(w, out var i) ? i : Matrix4x4.Identity)];
            if (_head < 0) return;
            int root = to.Bone("Face_Root"); var face = new bool[to.Bones.Count]; var brow = new bool[face.Length];
            for (int b = 0; b < face.Length; b++) { brow[b] = to.Bones[b].Name.Contains("Eyebrow", StringComparison.Ordinal); for (int a = b; a >= 0; a = to.Bones[a].Parent) if (a == root || a == _head) { face[b] = true; break; } }
            var tris = new List<(Tri T, int Piece)>(); var isBrow = new List<bool>();
            for (int i = 0; i < parts.Count; i++)
            {
                var m = parts[i]; bool named = Name.IsMatch(m.Name) || Name.IsMatch(material(i)); var piece = Pieces(m); int n = piece.Length == 0 ? 0 : piece.Max() + 1; var on = new float[n]; var up = new float[n]; var count = new int[n];
                for (int v = 0; v < piece.Length; v++) { count[piece[v]]++; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0) { if (face[m.BoneIndices[k]]) on[piece[v]] += m.Weights[k]; if (brow[m.BoneIndices[k]]) up[piece[v]] += m.Weights[k]; } }
                int at = isBrow.Count; for (int p = 0; p < n; p++) isBrow.Add(on[p] > 0.5f * count[p] && (named || up[p] > 0.35f * count[p]));
                for (int t = 0; t + 2 < m.Indices.Length; t += 3) if (piece[m.Indices[t]] is var p && on[p] > 0.5f * count[p]) tris.Add((new(i, (int)m.Indices[t], (int)m.Indices[t + 1], (int)m.Indices[t + 2]), at + p));
            }
            Vector3 lo = new(9e9f), hi = new(-9e9f);
            foreach (var g in tris.Where(t => isBrow[t.Piece]).GroupBy(t => t.Piece))
            {
                // the back of a brow modelled all round lies in the skin and is never seen; a card wound the other way has no front
                float Facing(Tri t) { var (a, b, c) = Of(t, _rest); return (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); }
                bool round = g.Sum(x => MathF.Max(0, Facing(x.T))) > 0.3f * g.Sum(x => MathF.Abs(Facing(x.T)));
                foreach (var (t, _) in g)
                {
                    Triangles++; Vector3 a = _rest[t.M][t.A], b = _rest[t.M][t.B], c = _rest[t.M][t.C]; lo = Vector3.Min(lo, Vector3.Min(a, Vector3.Min(b, c))); hi = Vector3.Max(hi, Vector3.Max(a, Vector3.Max(b, c)));
                    float area = MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2; if (area > 1e-10f) foreach (var p in Places) _spots.Add(new(t, p, area, _pieces.Count, round && Facing(t) < 0));
                }
                _pieces.Add([.. g.SelectMany(x => new[] { (x.T.M, x.T.A), (x.T.M, x.T.B), (x.T.M, x.T.C) })]);
            }
            if (_spots.Count == 0) return;
            _size = hi.X - lo.X; var room = new Vector3(0.4f * _size); lo -= room; hi += room;
            var near = tris.Where(t => !isBrow[t.Piece] && Of(t.T, _rest) is var (a, b, c) && Vector3.Max(a, Vector3.Max(b, c)) is var h && Vector3.Min(a, Vector3.Min(b, c)) is var l && h.X > lo.X && l.X < hi.X && h.Y > lo.Y && l.Y < hi.Y && h.Z > lo.Z).ToList();
            // the skin is what a brow lies on: the piece nearest to most of it, before or behind
            var votes = new Dictionary<int, float>(); var grid = new Grid(_rest, [.. near.Select(t => t.T)]); float all = 0;
            foreach (var s in _spots)
            {
                var p = In(s, _rest); (float D, int Piece) best = (float.MaxValue, -1);
                foreach (int i in grid.At(p)) if (Ahead(_rest, near[i].T, p) is { } z && MathF.Abs(z - p.Z) < best.D) best = (MathF.Abs(z - p.Z), near[i].Piece);
                if (best.Piece >= 0) { votes[best.Piece] = votes.GetValueOrDefault(best.Piece) + s.Area; all += s.Area; }
            }
            foreach (var (t, p) in near) if (votes.GetValueOrDefault(p) > 0.3f * all) _skin.Add(t); else _other.Add(t);
            foreach (var t in _spots.Select(s => s.T).Concat(_skin).Concat(_other)) _used[t.M][t.A] = _used[t.M][t.B] = _used[t.M][t.C] = true;
        }

        (Vector3, Vector3, Vector3) Of(Tri t, List<Vector3[]> at) => (at[t.M][t.A], at[t.M][t.B], at[t.M][t.C]);
        static Vector3 In(Spot s, List<Vector3[]> at) => at[s.T.M][s.T.A] * s.At.X + at[s.T.M][s.T.B] * s.At.Y + at[s.T.M][s.T.C] * s.At.Z;

        static float? Ahead(List<Vector3[]> at, Tri t, Vector3 p)
        {
            Vector3 a = at[t.M][t.A], b = at[t.M][t.B], c = at[t.M][t.C]; float d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); if (MathF.Abs(d) < 1e-12f) return null;
            float u = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / d, w = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / d;
            return u >= 0 && w >= 0 && u + w <= 1 ? a.Z + u * (b.Z - a.Z) + w * (c.Z - a.Z) : null;
        }

        List<Vector3[]> At(Pose pose)
        {
            var now = _to.World(pose); Matrix4x4.Invert(now[_head], out var hi); var move = now.Select((w, b) => _back[b] * w * hi * _bind[_head]).ToArray();
            return [.. _parts.Select((m, i) => m.Positions.Select((p, v) =>
            {
                if (!_used[i][v]) return p;
                var o = Vector3.Zero; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0) o += m.Weights[k] * Vector3.Transform(p, move[m.BoneIndices[k]]); return o;
            }).ToArray())];
        }

        /// How much of the brows is behind the skin, how much behind anything else (hair), and how deep in the skin, in a pose (null: at rest).
        public (float Skin, float Other, float Deep) Hidden(Pose? pose)
        {
            var at = pose == null ? _rest : At(pose); var skin = new Grid(at, _skin); var other = new Grid(at, _other); float s = 0, o = 0, all = 0, deep = 0;
            foreach (var x in _spots.Where(x => !x.Back))
            {
                var p = In(x, at); all += x.Area; float d = skin.At(p).Max(i => Ahead(at, _skin[i], p) - p.Z) ?? 0;
                if (d > 1e-5f) { s += x.Area; deep = MathF.Max(deep, d); } else if (other.At(p).Any(i => Ahead(at, _other[i], p) > p.Z + 1e-5f)) o += x.Area;
            }
            return all == 0 ? (0, 0, 0) : (s / all, o / all, deep);
        }

        /// How far each brow bone has to come forward so that the brows, moved by <paramref name="by"/> (per bone, along the axes of the
        /// rest pose), lie no deeper in the skin than at rest: they ride over a round forehead. Null: nothing to do for such a face.
        public Action<Vector3[], float[]>? Ride()
        {
            if (_spots.Count == 0 || _skin.Count == 0) return null;
            var brow = _to.Bones.Select(b => b.Name.Contains("Eyebrow", StringComparison.Ordinal)).ToArray(); var grid = new Grid(_rest, _skin);
            Dictionary<int, float> On(Tri t, Vector3 at)
            {
                var on = new Dictionary<int, float>(); var m = _parts[t.M];
                foreach (var (v, s) in new[] { (t.A, at.X), (t.B, at.Y), (t.C, at.Z) }) for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0 && brow[m.BoneIndices[k]]) on[m.BoneIndices[k]] = on.GetValueOrDefault(m.BoneIndices[k]) + s * m.Weights[k];
                return on;
            }
            var along = _skin.Select(t => On(t, new(1 / 3f)).Values.Sum()).ToArray();
            // the skin's height in a fine net, for it is asked in every frame of hundreds of clips
            const int N = 160; Vector3 lo = new(9e9f), hi = new(-9e9f); foreach (var s in _spots) { var p = In(s, _rest); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            lo -= new Vector3(0.3f * _size); hi += new Vector3(0.3f * _size); float dx = (hi.X - lo.X) / (N - 1), dy = (hi.Y - lo.Y) / (N - 1); var net = new (float Z, float Along)?[N * N];
            for (int i = 0; i < net.Length; i++) { var p = new Vector3(lo.X + i % N * dx, lo.Y + i / N * dy, 0); foreach (int t in grid.At(p)) if (Ahead(_rest, _skin[t], p) is { } z && !(net[i]?.Z >= z)) net[i] = (z, along[t]); }
            (float Z, float Along)? Skin(float x, float y)
            {
                x = (x - lo.X) / dx; y = (y - lo.Y) / dy; int i = (int)x, j = (int)y; if (x < 0 || y < 0 || i >= N - 1 || j >= N - 1) return null; x -= i; y -= j; i += j * N;
                if (net[i] is not { } a || net[i + 1] is not { } b || net[i + N] is not { } c || net[i + N + 1] is not { } d) return null;
                float Mix(float a, float b, float c, float d) => (a * (1 - x) + b * x) * (1 - y) + (c * (1 - x) + d * x) * y; return (Mix(a.Z, b.Z, c.Z, d.Z), Mix(a.Along, b.Along, c.Along, d.Along));
            }
            int step = Math.Max(1, _spots.Count / 400);
            var spots = _spots.Where((_, i) => i % step == 0).Select(s => (P: In(s, _rest), On: On(s.T, s.At).ToArray())).Select(s => (s.P, s.On, All: s.On.Sum(o => o.Value))).Where(s => s.All > 0.3f)
                .Select(s => (s.P, s.On, s.All, Deep: MathF.Max(0, Skin(s.P.X, s.P.Y)?.Z + Clear - s.P.Z ?? 0))).ToArray(); float most = 0.5f * _size;
            // skin that mostly goes along with its brows keeps them; brought forward, it would come through what is worn over it
            return spots.Length == 0 || spots.Average(s => Skin(s.P.X, s.P.Y)?.Along ?? 0) > 0.8f ? null : (by, forward) =>
            {
                Array.Clear(forward);
                foreach (var (p, on, all, deep) in spots)
                {
                    var o = Vector3.Zero; foreach (var (b, w) in on) o += w * by[b]; if (o.LengthSquared() < 1e-10f || Skin(p.X + o.X, p.Y + o.Y) is not { } there) continue;
                    // skin the brow bones carry too goes along
                    float w1 = MathF.Min(there.Along, 0.7f); if (w1 > 0 && Skin(p.X + (1 - w1) * o.X, p.Y + (1 - w1) * o.Y) is { } under) there = under;
                    float need = MathF.Min(most, (there.Z + w1 * o.Z + Clear - p.Z - o.Z - deep) / MathF.Max(0.3f, all - w1)); if (need <= 0) continue;
                    foreach (var (b, w) in on) if (w > 0.25f * all) forward[b] = MathF.Max(forward[b], need);
                }
            };
        }

        /// Triangles sorted into squares as seen from the front.
        sealed class Grid
        {
            const int N = 32; readonly List<int>?[] _in = new List<int>?[N * N]; readonly Vector3 _lo = new(9e9f), _size;
            public Grid(List<Vector3[]> at, List<Tri> tris)
            {
                var hi = new Vector3(-9e9f); foreach (var (m, a, b, c) in tris) foreach (int v in new[] { a, b, c }) { _lo = Vector3.Min(_lo, at[m][v]); hi = Vector3.Max(hi, at[m][v]); }
                _size = Vector3.Max(hi - _lo, new(1e-6f)) / N;
                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i]; Vector3 a = at[t.M][t.A], b = at[t.M][t.B], c = at[t.M][t.C], l = Vector3.Min(a, Vector3.Min(b, c)), h = Vector3.Max(a, Vector3.Max(b, c));
                    for (int x = X(l.X); x <= X(h.X); x++) for (int y = Y(l.Y); y <= Y(h.Y); y++) (_in[y * N + x] ??= []).Add(i);
                }
            }
            int X(float x) => Math.Clamp((int)((x - _lo.X) / _size.X), 0, N - 1); int Y(float y) => Math.Clamp((int)((y - _lo.Y) / _size.Y), 0, N - 1);
            public List<int> At(Vector3 p) => _in[Y(p.Y) * N + X(p.X)] ?? [];
        }
    }

    /// Per vertex its piece: what hangs together, corners at one place counted as one.
    static int[] Pieces(MeshData m)
    {
        var up = Enumerable.Range(0, m.VertexCount).ToArray(); int Top(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        var at = new Dictionary<Vector3, int>(); for (int v = 0; v < up.Length; v++) if (!at.TryAdd(m.Positions[v], v)) up[v] = at[m.Positions[v]];
        for (int t = 0; t + 2 < m.Indices.Length; t += 3) { int a = Top((int)m.Indices[t]); up[Top((int)m.Indices[t + 1])] = a; up[Top((int)m.Indices[t + 2])] = a; }
        var no = new Dictionary<int, int>(); return [.. Enumerable.Range(0, up.Length).Select(v => { int r = Top(v); if (!no.TryGetValue(r, out int n)) no[r] = n = no.Count; return n; })];
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PreviewModel, Lazy<Action<Vector3[], float[]>?>> Rides = [];

    /// <see cref="Brows.Ride"/> of a written model, worked out once: dozens of clip sets are fitted to it.
    internal static Action<Vector3[], float[]>? RideOf(PreviewModel m) => Rides.GetValue(m, x => new(() => Of(x).Ride())).Value;

    /// A written model's parts at a detail level, for <see cref="Brows"/>.
    internal static Brows Of(PreviewModel m, int level = 0, Func<string, bool>? brow = null) => new(m, [.. m.Meshes.Select(x =>
    {
        int n = x.Positions.Length; var bones = new int[n * K]; var w = new float[n * K];
        for (int v = 0; v < n; v++) for (int k = 0; k < Math.Min(K, x.Influences); k++) { bones[v * K + k] = x.Bones[v * x.Influences + k]; w[v * K + k] = x.Weights[v * x.Influences + k]; }
        return new MeshData { Name = x.Name, Material = x.Material, Positions = x.Positions, Normals = x.Normals, Indices = x.IndicesAt(level), BoneIndices = bones, Weights = w };
    })], i => brow?.Invoke(m.Meshes[i].Name) == true ? "brow" : m.Materials[m.Meshes[i].Material].Name);

    /// Whether the source has eyebrows of their own and the written model shows none of them: left out, or all inside the skin.
    /// Brows under hair or far behind a mask count as shown, for the source wears them so; one painted on the face's picture isn't told.
    public static bool Lost(SourceModel src, PreviewModel written)
    {
        var parts = src.Meshes.Where(p => Name.IsMatch(p.Name) || p.Material >= 0 && p.Material < src.Materials.Count && Name.IsMatch(src.Materials[p.Material].Name)).Select(p => p.Name).ToList(); if (parts.Count == 0) return false;
        var brows = Of(written, 0, n => parts.Any(p => n == p || n.StartsWith(p + "__", StringComparison.Ordinal))); return !brows.Any || brows.Hidden(null) is var h && h.Skin > 0.95f && h.Deep < 0.1f * brows.Wide;
    }
}
