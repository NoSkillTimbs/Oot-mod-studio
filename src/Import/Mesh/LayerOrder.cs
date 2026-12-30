using System.Numerics;
using OotModStudio.Import.Materials;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// How much of what is seen of one part at one level lies, in the file, under another part that covers it there.
public sealed record CrossedPart(string Part, string Under, int Level, int Pixels, int Seen)
{
    public float Share => Seen == 0 ? 0 : Pixels / (float)Seen;
    public override string ToString() => $"{Part} through {Under} (level {Level + 1}, {Share:P1})";
}

/// Clothes come in layers a few millimetres apart: a shirt under a robe, a lining in a sleeve, the skin under both. Each loses
/// other corners when triangles are given up, so a lower one comes through the upper in patches. Here the reduced levels are
/// looked at from all round beside the full model, and the lower layer is pressed in where it shows and shouldn't: only its
/// corners that the full model shows from nowhere, never the outer cloth. What still comes through is left out where it lies far
/// inside, so that no movement can show it: a sleeve's opening, a hem or a slit keeps its lining.
public static class LayerOrder
{
    /// 640 pixels over a figure: 3-4 mm each on a person, a third of the smallest patch one notices close by.
    const int Size = 640, Hits = 5;
    /// Shares of the figure's height: layers this close belong together (2 cm on a person); the lower one ends this far under
    /// the upper (1.5 mm); a corner is pressed in no further than this (1.5 cm).
    const float Near = 0.012f, Gap = 0.0009f, Most = 0.009f;
    /// Fewer crossed pixels than this, over all directions, are specks: such a level stays as it is.
    public const int MinPixels = 60;
    /// Nor is less than this share of a part: an outline that lies a hair's breadth elsewhere.
    const float Least = 0.001f;
    const int Rounds = 4;
    /// From this level on only the pose at rest counts.
    const int Distant = 3;
    /// Every second pixel each way is looked at, a third of them where the figure is small in game anyway: enough samples for any
    /// patch one notices, in a fraction of the time.
    static int StepAt(int level) => level < Distant ? 2 : 3;
    /// Far inside: this share of the height along the cloth from everything that is seen of it (5 cm on a person).
    const float Inside = 0.03f;
    /// Two places on a part's picture this far apart are different places.
    const float Elsewhere = 0.02f;

    static readonly Vector3[] Directions = MakeDirections();
    static Vector3[] MakeDirections()
    {
        var d = new List<Vector3> { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
        for (int i = 0; i < 8; i++) d.Add(Vector3.Normalize(new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
        return [.. d];
    }

    /// More directions, for what is seen of the full model at all: into a sleeve one looks from few of them.
    static readonly Vector3[] Around = [.. Enumerable.Range(0, 80).Select(i => { float y = 1 - (i + 0.5f) / 40, a = i * 2.3999632f, r = MathF.Sqrt(1 - y * y); return new Vector3(r * MathF.Cos(a), y, r * MathF.Sin(a)); })];

    /// The triangles of all parts at one level. A layer: the pieces of a part that hang together.
    sealed class Scene
    {
        public required Vector3[] Points; public required int[] Layer; public required int[] Part; public required int[] Corners; public required bool[] Both; public required Vector2[] Uv;   // Both: by part
    }

    /// The nearest surfaces the game draws at each pixel, nearest first: how near, and which triangle.
    sealed class Picture(int hits)
    {
        /// Whether anything lies at a pixel: only there are the lists below this picture's (clearing them all took most of the time).
        public readonly bool[] Any = new bool[Size * Size];
        public Vector3[] Flat = []; public readonly float[] Z = new float[Size * Size * hits]; public readonly int[] Triangle = new int[Size * Size * hits];
        public int Hits => hits;

        /// How much each corner of the triangle counts at a pixel.
        public Vector3 Share(Scene s, int t, int x, int y)
        {
            Vector3 a = Flat[s.Corners[t * 3]], b = Flat[s.Corners[t * 3 + 1]], c = Flat[s.Corners[t * 3 + 2]]; float px = x + 0.5f, py = y + 0.5f;
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            float wa = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area, wb = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
            return new(wa, wb, 1 - wa - wb);
        }
        public Vector2 Uv(Scene s, int t, int x, int y) { var w = Share(s, t, x, y); return s.Uv[s.Corners[t * 3]] * w.X + s.Uv[s.Corners[t * 3 + 1]] * w.Y + s.Uv[s.Corners[t * 3 + 2]] * w.Z; }
    }

    /// Presses crossed layers back in the reduced levels. <paramref name="file"/>: the parts at full detail, in the order of
    /// <paramref name="lods"/>, whose corners are all corners of theirs. <paramref name="hair"/>: strands, seen from both sides
    /// and free to cross each other. <paramref name="leave"/>: parts that are never moved (a face, which moves of itself).
    /// <paramref name="bent"/>: the figure is looked at in this pose too (<see cref="Bent"/>). Returns what crossed before and still does.
    public static (List<CrossedPart> Before, List<CrossedPart> After) Keep(IReadOnlyList<MeshData> file, IReadOnlyList<LodMesh> lods, Func<int, bool> hair, Func<int, bool> leave, Matrix4x4[]? bent = null)
    {
        var (before, after) = (new List<CrossedPart>(), new List<CrossedPart>());
        if (file.Count == 0 || file.All(m => m.TriangleCount == 0)) return (before, after);
        var both = Enumerable.Range(0, file.Count).Select(hair).ToArray();
        var full = Whole(file, both);
        var view = new View(full.Points);
        var whole = new Picture[Directions.Length]; var wholeBent = new Picture[bent == null ? 0 : Directions.Length];
        Parallel.For(0, whole.Length, d => whole[d] = Draw(full, Directions[d], view));
        Scene? wholeFigureBent = bent == null ? null : new Scene { Points = Posed(file, bent), Layer = full.Layer, Part = full.Part, Corners = full.Corners, Both = both, Uv = full.Uv };
        Parallel.For(0, wholeBent.Length, d => wholeBent[d] = Draw(wholeFigureBent!, Directions[d], view));
        // the corners the full model shows from somewhere: these stay
        var shown = new HashSet<(int, Vector3)>(); var layer = new Dictionary<(int, Vector3), int>(); 
        var open = new bool[full.Corners.Length / 3];
        foreach (var s in wholeFigureBent == null ? [full] : new[] { full, wholeFigureBent })
            Parallel.For(0, Around.Length, d =>
            {
                if (!Paper.TryTake(out var paper)) paper = new Picture(Hits);
                var p = Draw(s, Around[d], view, paper, 2);
                for (int y = 0; y < Size; y += 2) for (int x = 0; x < Size; x += 2) if (p.Any[y * Size + x]) open[p.Triangle[(y * Size + x) * Hits]] = true;
                Paper.Add(paper);
            });
        foreach (var p in whole.Concat(wholeBent)) for (int i = 0; i < p.Any.Length; i++) if (p.Any[i]) open[p.Triangle[i]] = true;
        for (int c = 0; c < full.Corners.Length; c++) if (open[c / 3]) { int v = full.Corners[c]; shown.Add((full.Part[v], full.Points[v])); }
        for (int v = 0; v < full.Points.Length; v++) layer[(full.Part[v], full.Points[v])] = full.Layer[v];

        var depth = new Lazy<Dictionary<(int, Vector3), float>>(() => Depths(full, shown));
        string[] names = [.. file.Select(m => m.Name)];
        // each level has corners of its own, so they don't wait for each other; a model whole from near by isn't touched for its
        // distant levels, a few pixels tall in game
        var found = new (IEnumerable<CrossedPart> Before, IEnumerable<CrossedPart> After)[lods.Max(l => l.Lods.Count)];
        var went = new Dictionary<(int, Vector3), Vector3>();   // the nearest level's moved corners
        if (found.Length > 0) Level(0);
        if (found.Length == 0 || found[0].Before?.Any() != true) { Paper.Clear(); return ([], []); }
        Parallel.For(1, found.Length, Level);
        foreach (var (b, a) in found) { before.AddRange(b ?? []); after.AddRange(a ?? []); }
        Paper.Clear();
        return (before, after);

        void Level(int level)
        {
            var fullBent = level < Distant ? wholeFigureBent : null;
            // this level's own corners, put in one list; from[i]: whose they are
            var points = new List<Vector3>(); var layers = new List<int>(); var part = new List<int>(); var corners = new List<int>(); var from = new List<int>(); var uv = new List<Vector2>();
            var start = new int[lods.Count];
            for (int m = 0; m < lods.Count; m++)
            {
                start[m] = corners.Count;
                if (level >= lods[m].Lods.Count) continue;
                var place = new Dictionary<uint, int>();
                foreach (uint c in lods[m].Lods[level])
                {
                    if (!place.TryGetValue(c, out int at))
                    {
                        place[c] = at = points.Count; var p = lods[m].Mesh.Positions[c];
                        points.Add(p); part.Add(m); from.Add((int)c); uv.Add(c < lods[m].Mesh.Uv0.Length ? lods[m].Mesh.Uv0[c] : default); layers.Add(layer.GetValueOrDefault((m, p), -1));
                    }
                    corners.Add(at);
                }
            }
            if (corners.Count == 0) return;
            var scene = new Scene { Points = [.. points], Layer = [.. layers], Part = [.. part], Corners = [.. corners], Both = both, Uv = [.. uv] };
            var stays = Enumerable.Range(0, points.Count).Select(v => leave(part[v]) || layers[v] < 0 || shown.Contains((part[v], points[v]))).ToArray();
            // corners in one place move as one, or a seam would open
            var place1 = new Dictionary<Vector3, int>(); var same = new int[points.Count];
            for (int v = 0; v < same.Length; v++) same[v] = place1.TryGetValue(points[v], out int f) ? f : place1[points[v]] = v;
            for (int v = 0; v < same.Length; v++) if (stays[v]) stays[same[v]] = true;
            for (int v = 0; v < same.Length; v++) stays[v] = stays[same[v]];
            var turn = bent == null || fullBent == null ? [] : Enumerable.Range(0, points.Count).Select(v => Blend(lods[part[v]].Mesh, from[v], bent)).ToArray();
            var first = Look();
            found[level] = (first.All, []);
            if (!first.All.Any()) return;
            // first at rest, then bent as well; what makes either worse than it was is undone, whatever it mends
            var best = scene.Points; var (rest, now) = (first, first); int rounds = Rounds;
            if (level > 0)
            {
                // most corners are the nearest level's too: where they went there is where they go here, and one more step will do
                Vector3[] like = [.. points.Select((p, v) => stays[v] ? p : went.GetValueOrDefault((part[same[v]], p), p))];
                for (int v = 0; v < like.Length; v++) like[v] = like[same[v]];
                scene.Points = like; now = Look(); rounds = 1;
                if (Better(now, rest)) (best, rest) = (like, now); else now = rest;
            }
            foreach (bool bend in fullBent == null ? [false] : new[] { false, true })
            {
                float reach = 1;   // half as far, once, where a whole step does harm
                for (int round = 0; round < rounds && (bend ? now.Bent : now.Rest) is { Crossed.Count: > 0 } ask; round++)
                {
                    var by = new Vector3[points.Count];
                    for (int v = 0; v < by.Length; v++) if (ask.Press[v].LengthSquared() > by[same[v]].LengthSquared()) by[same[v]] = bend ? Back(v, ask.Press[v]) : ask.Press[v];
                    bool moved = false; var next = (Vector3[])best.Clone(); float most = view.Tall * Most;
                    for (int v = 0; v < by.Length; v++)
                    {
                        if (same[v] != v || stays[v] || by[v] == Vector3.Zero) continue;
                        var to = best[v] + by[v] * reach - points[v]; float far = to.Length();
                        if (far > most) to *= most / far;
                        next[v] = points[v] + to; moved |= next[v] != best[v];
                    }
                    if (!moved) break;
                    for (int v = 0; v < by.Length; v++) next[v] = next[same[v]];
                    scene.Points = next; now = Look();
                    if (!Better(now, rest)) { now = rest; if (reach < 1) break; reach = 0.5f; continue; }
                    bool little = now.Wrong > rest.Wrong * 0.93f; (best, rest) = (next, now);
                    if (little) break;
                }
            }
            scene.Points = best;
            if (level == 0) for (int v = 0; v < best.Length; v++) if (best[v] != points[v]) went[(part[v], points[v])] = best[v];
            for (int v = 0; v < best.Length; v++) if (best[v] != points[v]) lods[part[v]].Mesh.Positions[from[v]] = best[v];
            if (rest.Rest.Crossed.Count + (rest.Bent?.Crossed.Count ?? 0) > 0)
            {
                var gone = rest.Rest.Triangles.Concat(rest.Bent?.Triangles ?? []).Where(t => Enumerable.Range(0, 3).All(k => scene.Corners[t * 3 + k] is var v && !stays[v] && depth.Value.GetValueOrDefault((part[v], points[v])) > view.Tall * Inside)).ToHashSet();
                var had = scene.Corners; var left = new HashSet<int>();
                // all at once, else part by part: one that opens a hole keeps the others from nothing
                if (gone.Count > 0 && !Without(gone)) foreach (var of in gone.GroupBy(t => part[had[t * 3]]).Where(g => g.Count() < gone.Count).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(4)) Without(of);
                foreach (var of in left.GroupBy(t => part[had[t * 3]])) { var drop = of.Select(t => t - start[of.Key] / 3).ToHashSet(); lods[of.Key].Lods[level] = [.. lods[of.Key].Lods[level].Where((_, i) => !drop.Contains(i / 3))]; }

                bool Without(IEnumerable<int> more)
                {
                    var all = left.Union(more).ToHashSet(); scene.Corners = [.. had.Where((_, i) => !all.Contains(i / 3))];
                    if (scene.Corners.Length == 0 || Look() is var seen && !Better(seen, rest)) return false;
                    (rest, left) = (seen, all); return true;
                }
            }
            found[level].After = rest.All;

            // the bent pose may cost the other half of what it gains: nobody in the game stands with the arms stretched out for long
            static bool Better(Seen a, Seen b) => a.Wrong < b.Wrong && a.Rest.Wrong - b.Rest.Wrong <= ((b.Bent?.Wrong ?? 0) - (a.Bent?.Wrong ?? 0)) / 2;
            // a push in the bent pose, turned back to where the corner lies at rest
            Vector3 Back(int v, Vector3 push) => Vector3.TransformNormal(push, Matrix4x4.Transpose(turn[v])) is var back && back.Length() is > 1e-9f and var l ? back * (push.Length() / l) : Vector3.Zero;
            Seen Look()
            {
                var at = Compare(full, whole, scene, view, names, level, hair, leave, stays);
                if (fullBent == null) return new(at, null);
                var posed = new Scene { Points = [.. scene.Points.Select((p, v) => Vector3.Transform(p, turn[v]))], Layer = scene.Layer, Part = scene.Part, Corners = scene.Corners, Both = both, Uv = scene.Uv };
                return new(at, Compare(fullBent, wholeBent, posed, view, names, level, hair, leave, stays));
            }
        }
    }

    /// One pose with every big joint bent, as in a walk with the hands before the chest: the arms down and folded, one leg before the
    /// other. Sleeves lie flat then, and the lining of one wall comes through the other. How each bone moves the surface at rest; null
    /// for a skeleton without these joints.
    public static Matrix4x4[]? Bent(PreviewModel skeleton)
    {
        var by = new Dictionary<int, Matrix4x4>();
        foreach (var (bone, next, to, degrees) in new[]
        {
            ("Arm_1_L", "Arm_2_L", -Vector3.UnitY, 65f), ("Arm_1_R", "Arm_2_R", -Vector3.UnitY, 65f), ("Arm_2_L", "Wrist_L", Vector3.UnitZ, 100f), ("Arm_2_R", "Wrist_R", Vector3.UnitZ, 100f),
            ("Leg_1_L", "Leg_2_L", Vector3.UnitZ, 35f), ("Leg_1_R", "Leg_2_R", -Vector3.UnitZ, 25f), ("Leg_2_L", "Ankle_L", -Vector3.UnitZ, 45f), ("Leg_2_R", "Ankle_R", -Vector3.UnitZ, 45f),
        })
        {
            int b = skeleton.Bone(bone), n = skeleton.Bone(next);
            if (b < 0 || n < 0) return null;
            var joint = skeleton.Bones[b].BindWorld.Translation; var axis = Vector3.Cross(skeleton.Bones[n].BindWorld.Translation - joint, to);
            if (axis.Length() < 1e-6f) continue;
            by[b] = Matrix4x4.CreateTranslation(-joint) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(joint);
        }
        var all = new Matrix4x4?[skeleton.Bones.Count];
        Matrix4x4 Of(int b) => b < 0 ? Matrix4x4.Identity : all[b] ??= by.GetValueOrDefault(b, Matrix4x4.Identity) * Of(skeleton.Bones[b].Parent);
        return [.. Enumerable.Range(0, all.Length).Select(Of)];
    }

    static Matrix4x4 Blend(MeshData m, int v, Matrix4x4[] bones)
    {
        const int K = MeshData.MaxInfluences; var sum = default(Matrix4x4); float all = 0;
        for (int k = 0; k < K && v * K + k < m.Weights.Length; k++)
            if (m.Weights[v * K + k] is > 0 and var w && m.BoneIndices[v * K + k] is >= 0 and var b && b < bones.Length) { sum += bones[b] * w; all += w; }
        return all > 0 ? sum * (1 / all) : Matrix4x4.Identity;
    }

    static Vector3[] Posed(IReadOnlyList<MeshData> file, Matrix4x4[] bones) => [.. file.SelectMany(m => Enumerable.Range(0, m.VertexCount).Select(v => Vector3.Transform(m.Positions[v], Blend(m, v, bones))))];

    /// The crossed layers of a written model, every level, against the full parts it was made from: read from the file's bytes, as
    /// the game does.
    public static List<CrossedPart> Crossed(byte[] plainBfres, string name, IReadOnlyList<MeshData> file, Func<int, bool> hair, Func<int, bool> leave)
    {
        var model = PreviewModelLoader.Load(plainBfres, name);
        var both = Enumerable.Range(0, file.Count).Select(hair).ToArray();
        var full = Whole(file, both); full.Layer = full.Part;
        var view = new View(full.Points);
        var whole = new Picture[Directions.Length];
        Parallel.For(0, Directions.Length, d => whole[d] = Draw(full, Directions[d], view));
        int PartOf(string shape) => Enumerable.Range(0, file.Count).Where(i => shape == file[i].Name || shape.StartsWith(file[i].Name + "__", StringComparison.Ordinal)).DefaultIfEmpty(-1).MaxBy(i => i < 0 ? -1 : file[i].Name.Length);
        var ours = model.Meshes.Select(m => (Mesh: m, Part: PartOf(m.Name))).Where(m => m.Part >= 0).ToList();
        var list = new List<CrossedPart>();
        for (int level = 0; level < ours.Select(m => m.Mesh.LodCount).DefaultIfEmpty().Max(); level++)
        {
            var points = new List<Vector3>(); var part = new List<int>(); var corners = new List<int>(); var uv = new List<Vector2>();
            foreach (var (m, p) in ours)
            {
                corners.AddRange(m.IndicesAt(level).Select(c => points.Count + (int)c));
                points.AddRange(m.Positions); uv.AddRange(m.Uv0); part.AddRange(Enumerable.Repeat(p, m.Positions.Length));
            }
            var scene = new Scene { Points = [.. points], Layer = [.. part], Part = [.. part], Corners = [.. corners], Both = both, Uv = [.. uv] };
            list.AddRange(Compare(full, whole, scene, view, [.. file.Select(m => m.Name)], level, hair, leave).Crossed);
        }
        return list;
    }

    /// <paramref name="Wrong"/>: pixels that show another place than the full model does about there, or nothing where it has cloth.
    sealed record Found(List<CrossedPart> Crossed, Vector3[] Press, List<int> Triangles, int Wrong);
    sealed record Seen(Found Rest, Found? Bent) { public int Wrong => Rest.Wrong + (Bent?.Wrong ?? 0); public IEnumerable<CrossedPart> All => Bent == null ? Rest.Crossed : Rest.Crossed.Concat(Bent.Crossed); }

    /// Where a lower layer is seen though the full model has an upper one over it, and by how much each corner of the
    /// triangles seen there has to go in; and those triangles.
    static Found Compare(Scene full, Picture[] whole, Scene now, View view, string[] names, int level, Func<int, bool> hair, Func<int, bool> leave, bool[]? stays = null)
    {
        int n = names.Length, step = StepAt(level); float near = view.Tall * Near, gap = view.Tall * Gap;
        var press = new Vector3[now.Points.Length]; var most = new Dictionary<int, float>(); int[] corners = now.Corners; var crossed = new Dictionary<(int, int), int>(); int wrong = 0; var seen = new int[n]; var key = new object();
        Parallel.For(0, Directions.Length, d =>
        {
            if (!Paper.TryTake(out var paper)) paper = new Picture(Hits);
            var p = Draw(now, Directions[d], view, paper, step); var w = whole[d]; int astray = 0; var see = new int[n]; var cross = new Dictionary<(int, int), int>(); var by = new Dictionary<int, float>();
            int LayerAt(Picture of, Scene s, int hit) => of.Triangle[hit] is var t && t < 0 ? int.MinValue : s.Layer[s.Corners[t * 3]];
            for (int y = step; y < Size - 1; y += step)
                for (int x = step; x < Size - 1; x += step)
                {
                    if (!p.Any[y * Size + x])
                    {
                        bool hole = w.Any[y * Size + x];
                        for (int dy = -1; dy <= 1 && hole; dy++) for (int dx = -1; dx <= 1 && hole; dx++) hole = w.Any[(y + dy) * Size + x + dx];
                        if (hole) astray++;
                        continue;
                    }
                    int at = (y * Size + x) * Hits, t = p.Triangle[at];
                    int part = now.Part[now.Corners[t * 3]], low = now.Layer[now.Corners[t * 3]]; see[part] += step * step;
                    if (!w.Any[y * Size + x] || leave(part)) continue;
                    // nearly every pixel: the same place of the same part
                    var mine = p.Uv(now, t, x, y); int first = w.Triangle[y * Size + x];
                    if (full.Part[full.Corners[first * 3]] == part && Vector2.Distance(mine, w.Uv(full, first, x, y)) < Elsewhere) continue;
                    if (About(w, part, mine, x, y)) continue;
                    astray++;
                    int up = LayerAt(w, full, y * Size + x), upper = full.Part[full.Corners[w.Triangle[y * Size + x] * 3]];
                    if (hair(part) && hair(upper)) continue;
                    bool there = false; float over = 0;
                    if (up == low)
                    {
                        // a sleeve and its lining hang together: which of the two is seen tells the place on their picture
                        var top = w.Uv(full, w.Triangle[y * Size + x], x, y); float off = Vector2.Distance(mine, top);
                        if (off < Elsewhere) continue;
                        for (int k = 1; k < Hits && !there; k++)
                            there = LayerAt(p, now, at + k) == up && (over = p.Z[at] - p.Z[at + k]) <= near && Vector2.Distance(top, p.Uv(now, p.Triangle[at + k], x, y)) < off / 4;
                    }
                    else
                    {
                        // well inside the upper layer: its edge may lie a pixel elsewhere
                        bool inside = true;
                        for (int dy = -1; dy <= 1 && inside; dy++) for (int dx = -1; dx <= 1 && inside; dx++) inside = LayerAt(w, full, (y + dy) * Size + x + dx) is var l && l != low && l != int.MinValue;
                        if (!inside) continue;
                        for (int k = 1; k < Hits && !there; k++) if (LayerAt(p, now, at + k) == up && (over = p.Z[at] - p.Z[at + k]) <= near) there = true;
                    }
                    if (!there) continue;
                    cross[(part, upper)] = cross.GetValueOrDefault((part, upper)) + 1;
                    Vector3 a = now.Points[now.Corners[t * 3]], b = now.Points[now.Corners[t * 3 + 1]], c = now.Points[now.Corners[t * 3 + 2]];
                    float slant = MathF.Abs(Vector3.Dot(Vector3.Normalize(Vector3.Cross(b - a, c - a)), Directions[d]));
                    // the corners that may move carry those that stay
                    var weight = p.Share(now, t, x, y); float free = 0;
                    for (int k = 0; k < 3; k++) if (stays == null || !stays[now.Corners[t * 3 + k]]) free += weight[k];
                    float need = (over + gap) * slant / MathF.Max(free, 0.2f);
                    if (need > by.GetValueOrDefault(t)) by[t] = need;
                }
            Paper.Add(paper);
            lock (key)
            {
                wrong += astray * step * step;
                for (int m = 0; m < n; m++) seen[m] += see[m];
                foreach (var (k, v) in cross) crossed[k] = crossed.GetValueOrDefault(k) + v * step * step;
                foreach (var (t, v) in by) if (v > most.GetValueOrDefault(t)) most[t] = v;
            }
        });
        // away from the cloth above: against the triangle that shows, as far as the farthest of them asks
        foreach (var (t, v) in most.OrderBy(m => m.Value).ThenBy(m => m.Key))
        {
            var into = -Vector3.Normalize(Vector3.Cross(now.Points[corners[t * 3 + 1]] - now.Points[corners[t * 3]], now.Points[corners[t * 3 + 2]] - now.Points[corners[t * 3]]));
            for (int k = 0; k < 3; k++)
            {
                ref var p = ref press[corners[t * 3 + k]]; var sum = p + into * v; float far = sum.Length();
                p = far > 1e-9f ? sum * (MathF.Max(v, p.Length()) / far) : into * v;
            }
        }
        return new([.. crossed.Where(c => c.Value >= MinPixels && c.Value >= seen[c.Key.Item1] * Least).OrderByDescending(c => c.Value).ThenBy(c => c.Key).Select(c => new CrossedPart(names[c.Key.Item1], names[c.Key.Item2], level, c.Value, seen[c.Key.Item1]))], press, [.. most.Keys.Order()], wrong);

        // whether the full model shows this place of the part within two pixels
        bool About(Picture w, int part, Vector2 uv, int x, int y)
        {
            for (int r = 0; r <= 2; r++)
                for (int b = Math.Max(0, y - r); b <= Math.Min(Size - 1, y + r); b++)
                    for (int a = Math.Max(0, x - r); a <= Math.Min(Size - 1, x + r); a += Math.Abs(b - y) == r || r == 0 ? 1 : 2 * r)
                        if (w.Any[b * Size + a] && w.Triangle[b * Size + a] is var t && full.Part[full.Corners[t * 3]] == part && Vector2.Distance(uv, w.Uv(full, t, a, b)) < Elsewhere) return true;
            return false;
        }
    }

    /// Pictures used again: one is 16 MB.
    static readonly System.Collections.Concurrent.ConcurrentBag<Picture> Paper = [];

    /// How far each corner of the full model lies from what is seen of its part, along the surface.
    static Dictionary<(int, Vector3), float> Depths(Scene s, HashSet<(int, Vector3)> shown)
    {
        var id = new Dictionary<(int, Vector3), int>(); var at = new int[s.Points.Length];
        for (int v = 0; v < at.Length; v++) { var k = (s.Part[v], s.Points[v]); if (!id.TryGetValue(k, out at[v])) at[v] = id[k] = id.Count; }
        var next = new List<(int To, float Far)>[id.Count];
        for (int i = 0; i < next.Length; i++) next[i] = [];
        for (int t = 0; t < s.Corners.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = s.Corners[t + k], b = s.Corners[t + (k + 1) % 3]; float far = Vector3.Distance(s.Points[a], s.Points[b]);
                next[at[a]].Add((at[b], far)); next[at[b]].Add((at[a], far));
            }
        var depth = new float[id.Count]; Array.Fill(depth, float.MaxValue); var queue = new PriorityQueue<int, float>();
        foreach (var k in shown) { depth[id[k]] = 0; queue.Enqueue(id[k], 0); }
        while (queue.TryDequeue(out int v, out float d))
        {
            if (d > depth[v]) continue;
            foreach (var (to, far) in next[v]) if (d + far < depth[to]) { depth[to] = d + far; queue.Enqueue(to, d + far); }
        }
        return id.ToDictionary(k => k.Key, k => depth[k.Value]);
    }

    static Scene Whole(IReadOnlyList<MeshData> file, bool[] both)
    {
        int count = file.Sum(m => m.VertexCount), at = 0, layers = 0;
        var s = new Scene { Points = new Vector3[count], Layer = new int[count], Part = new int[count], Corners = new int[file.Sum(m => m.TriangleCount) * 3], Both = both, Uv = new Vector2[count] };
        int c = 0;
        for (int m = 0; m < file.Count; m++)
        {
            var x = file[m]; int[] root = [.. Enumerable.Range(0, x.VertexCount)]; var first = new Dictionary<Vector3, int>();
            int Root(int v) { while (root[v] != v) v = root[v] = root[root[v]]; return v; }
            for (int v = 0; v < x.VertexCount; v++) if (!first.TryAdd(x.Positions[v], v)) root[Root(v)] = Root(first[x.Positions[v]]);
            for (int t = 0; t < x.TriangleCount; t++)
                for (int k = 0; k < 3; k++) { int v = (int)x.Indices[t * 3 + k]; root[Root(v)] = Root((int)x.Indices[t * 3]); s.Corners[c++] = at + v; }
            for (int v = 0; v < x.VertexCount; v++) (s.Points[at + v], s.Part[at + v], s.Layer[at + v], s.Uv[at + v]) = (x.Positions[v], m, layers + Root(v), v < x.Uv0.Length ? x.Uv0[v] : default);
            at += x.VertexCount; layers += x.VertexCount;
        }
        return s;
    }

    /// The same frame for every picture of a figure.
    sealed class View
    {
        public readonly Vector3 Middle; public readonly float Scale, Tall;
        public View(Vector3[] points)
        {
            var (lo, hi) = (points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));
            Middle = (lo + hi) / 2; Tall = MathF.Max(hi.Y - lo.Y, 1e-6f); Scale = Size / (MathF.Max(Vector3.Distance(lo, hi), 1e-6f) * 0.8f);
        }
    }

    static Picture Draw(Scene s, Vector3 toViewer, View view, Picture? paper = null, int step = 1)
    {
        var right = Vector3.Normalize(Vector3.Cross(MathF.Abs(toViewer.Y) > 0.99f ? -Vector3.UnitZ : Vector3.UnitY, toViewer)); var up = Vector3.Cross(toViewer, right);
        var pic = paper ?? new Picture(1); int Hits = pic.Hits;   // the full model: only what is seen of it
        if (pic.Flat.Length < s.Points.Length) pic.Flat = new Vector3[s.Points.Length];
        var p = pic.Flat;
        for (int v = 0; v < s.Points.Length; v++) { var q = s.Points[v] - view.Middle; p[v] = new(Vector3.Dot(q, right) * view.Scale + Size / 2f, Vector3.Dot(q, up) * view.Scale + Size / 2f, Vector3.Dot(q, toViewer)); }
        var (zs, ts) = (pic.Z, pic.Triangle); var any = pic.Any; Array.Clear(any); if (paper == null) Array.Fill(ts, -1);
        for (int t = 0; t * 3 < s.Corners.Length; t++)
        {
            Vector3 a = p[s.Corners[t * 3]], b = p[s.Corners[t * 3 + 1]], c = p[s.Corners[t * 3 + 2]];
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (MathF.Abs(area) < 1e-9f || area < 0 && !s.Both[s.Part[s.Corners[t * 3]]]) continue;   // counter-clockwise = the front
            int y0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f)), y1 = Math.Min(Size - 1, (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - 0.5f));
            float left = MathF.Min(a.X, MathF.Min(b.X, c.X)), end = MathF.Max(a.X, MathF.Max(b.X, c.X));
            // the corners' shares are straight lines along a row: where all are positive is one span
            float da = (b.Y - c.Y) / area, db = (c.Y - a.Y) / area, dc = -da - db, slope = da * a.Z + db * b.Z + dc * c.Z;
            for (int y = (y0 + step - 1) / step * step; y <= y1; y += step)
            {
                float py = y + 0.5f, wa = (b.X * (c.Y - py) - (b.Y - py) * c.X) / area, wb = (c.X * (a.Y - py) - (c.Y - py) * a.X) / area, wc = 1 - wa - wb;   // at x = 0
                float from = left, to = end;
                if (!Span(wa, da, ref from, ref to) || !Span(wb, db, ref from, ref to) || !Span(wc, dc, ref from, ref to)) continue;
                int x0 = Math.Max(0, (int)MathF.Ceiling(from - 0.5f)), x1 = Math.Min(Size - 1, (int)MathF.Floor(to - 0.5f));
                float start = wa * a.Z + wb * b.Z + wc * c.Z;
                for (int x = (x0 + step - 1) / step * step; x <= x1; x += step)
                {
                    float z = start + slope * (x + 0.5f); int at = (y * Size + x) * Hits, k = 0;
                    if (!any[y * Size + x])
                    {
                        any[y * Size + x] = true; (zs[at], ts[at]) = (z, t);
                        for (int n = 1; n < Hits; n++) (zs[at + n], ts[at + n]) = (float.MinValue, -1);
                        continue;
                    }
                    if (zs[at + Hits - 1] >= z) continue;
                    while (zs[at + k] >= z) k++;
                    for (int n = Hits - 1; n > k; n--) (zs[at + n], ts[at + n]) = (zs[at + n - 1], ts[at + n - 1]);
                    (zs[at + k], ts[at + k]) = (z, t);
                }
            }
        }
        return pic;

        static bool Span(float w, float d, ref float from, ref float to)
        {
            const float Edge = -1e-5f;
            if (MathF.Abs(d) < 1e-9f) return w >= Edge;
            float x = (Edge - w) / d;
            if (d > 0) from = MathF.Max(from, x); else to = MathF.Min(to, x);
            return from <= to;
        }
    }
}
