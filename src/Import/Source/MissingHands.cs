using System.Numerics;
using OotModStudio.Import.Mesh;
using OotModStudio.Import.Rig;

namespace OotModStudio.Import.Source;

/// A figure whose hands lie in another download: a game that changes gloves for bare hands leaves the sleeve and the loose
/// fingers in one file, and what joined them in no file or in the character's next outfit. Told by the shape alone: the arm's
/// surface ends before the wrist, single fingers hang on that hand's joints, cut open where they ended in the glove, and
/// nothing is between the two. A hand is then taken from a download beside this one (<see cref="NeighbourPictures"/>) whose
/// joints are the same at the same places; it is set in as it is and the loose fingers it replaces go.
internal static class MissingHands
{
    const int K = MeshData.MaxInfluences;
    /// The same joint: this far apart at most (metres).
    const float SamePlace = 0.001f;
    /// How much of the forearm the wrist reaches into the sleeve, and how far its skin stays under the cloth there.
    const float Into = 0.10f, Under = 0.012f;
    public const string Extension = ".hands";

    /// How every line about it begins; <see cref="Asks"/>: nothing was found, the user can help.
    public const string Mark = "hands missing from this download";
    public static bool Asks(string line) => line is None or Late;
    const string Added = Mark + ": added from {0}",
                 None = Mark + ": its arms end before the wrist and only the fingers are there. Put another download of the same character, one that has its hands, in the same folder and import it again.",
                 Late = Mark + ", and none were found beside it in the time given: its arms end before the wrist and only the fingers are there. Put only the downloads of the same character in one folder and import it again.";

    // ------------------------------------------------------------------ the arm and its joints

    enum On : byte { Else, Arm, Hand, Finger }

    /// One arm of a figure: its elbow and wrist, the first joint of each finger, and what each joint of the figure is to it.
    sealed class Limb
    {
        public required int Side, Elbow, Wrist; public required On[] Is; public required char[] Finger;
        public required Dictionary<char, int> Knuckle; public required Vector3 E, W, Palm;
        public Vector3 Along => Vector3.Normalize(W - E); public float Length => Vector3.Distance(E, W); public float Reach => Vector3.Distance(W, Palm);
        /// How far down the forearm: 0 the elbow, 1 the wrist.
        public float Down(Vector3 p) => Vector3.Dot(p - E, W - E) / (W - E).LengthSquared();
    }

    static List<Limb> Limbs(SourceModel m)
    {
        var r = new List<Limb>(); int n = m.Bones.Count; var slot = m.Bones.Select(b => NameClassifier.Classify(b.Name)).ToArray(); Vector3 P(int b) => m.Bones[b].BindWorld.Translation;
        foreach (int side in new[] { 1, -1 })
            for (int hand = 0; hand < n; hand++)
            {
                if (slot[hand] is not { Part: Part.Hand, Twist: false } h || h.Side != side) continue;
                int elbow = -1; for (int b = m.Bones[hand].Parent, c = 0; b >= 0 && c++ < n; b = m.Bones[b].Parent) if (slot[b] is { Part: Part.Forearm, Twist: false }) elbow = b; else if (elbow >= 0) break;
                if (elbow < 0) continue;
                var on = new On[n]; var finger = new char[n]; var knuckle = new Dictionary<char, int>();
                for (int i = 0; i < n; i++)
                {
                    char f = '\0'; for (int b = i, c = 0; b >= 0 && c++ < n; b = m.Bones[b].Parent)
                    {
                        // (the bones inside the palm are the hand's)
                        if (f == '\0' && slot[b] is { Part: Part.Finger, Metacarpal: false, Index: > 0 } s && s.Side == side) f = s.Finger;
                        if (b == hand) { on[i] = f == '\0' ? On.Hand : On.Finger; finger[i] = f; break; }
                        if (b == elbow) { on[i] = On.Arm; break; }
                    }
                }
                for (int i = 0; i < n; i++) if (on[i] == On.Finger && (m.Bones[i].Parent < 0 || on[m.Bones[i].Parent] != On.Finger)) knuckle.TryAdd(finger[i], i);
                var row = knuckle.Where(x => x.Key != 'A').Select(x => P(x.Value)).ToList(); if (row.Count < 2 || knuckle.Count < 3) continue;
                var limb = new Limb { Side = side, Elbow = elbow, Wrist = hand, Is = on, Finger = finger, Knuckle = knuckle, E = P(elbow), W = P(hand), Palm = row.Aggregate((a, b) => a + b) / row.Count };
                if (!(limb.Length > 1e-4f) || !(limb.Reach > 1e-4f)) continue;
                r.Add(limb); break;
            }
        return r;
    }

    // ------------------------------------------------------------------ what the skin does there

    /// What moves each corner most, seen from one arm.
    static On[] Corners(MeshData x, Limb a)
    {
        var r = new On[x.VertexCount]; if (x.Weights.Length < x.VertexCount * K) return r; Span<float> sum = stackalloc float[4];
        for (int v = 0; v < r.Length; v++)
        {
            sum.Clear(); for (int k = v * K; k < (v + 1) * K; k++) if (x.Weights[k] > 0 && x.BoneIndices[k] is >= 0 and var b && b < a.Is.Length) sum[(int)a.Is[b]] += x.Weights[k];
            int top = 0; for (int i = 1; i < 4; i++) if (sum[i] > sum[top]) top = i; r[v] = (On)top;
        }
        return r;
    }

    /// Whether the triangle passes the place this far from one point to the other, within reach of the line between them.
    static bool Crosses(Vector3 a, Vector3 b, Vector3 c, Vector3 from, Vector3 to, float at, float reach)
    {
        var way = Vector3.Normalize(to - from); var p = Vector3.Lerp(from, to, at); float x = Vector3.Dot(a - p, way), y = Vector3.Dot(b - p, way), z = Vector3.Dot(c - p, way);
        bool Near(Vector3 s, Vector3 t, float u, float v) => u * v <= 0 && u != v && Vector3.Distance(Vector3.Lerp(s, t, u / (u - v)), p) < reach;
        return Near(a, b, x, y) || Near(b, c, y, z) || Near(c, a, z, x);
    }
    /// The places looked at between the wrist and the knuckles, and along the forearm.
    static readonly float[] Palm = [0.3f, 0.45f, 0.6f], Fore = [0.25f, 0.4f, 0.55f];

    /// One piece of a surface near a hand: triangles that hang together by the places of their corners.
    sealed class Piece { public readonly List<(int Mesh, int Triangle)> Tris = []; public char Finger; public bool Closed; }

    /// The pieces of all surfaces that hold something of the arm. <paramref name="is"/>: the corners of each part.
    static List<Piece> Pieces(SourceModel m, On[][] @is)
    {
        var id = new Dictionary<(int, int, int), int>(); var up = new List<int>(); int Top(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        float cell = 2e-5f * MathF.Max(0.1f, Size(m)); int Id(Vector3 p) { var k = ((int)MathF.Round(p.X / cell), (int)MathF.Round(p.Y / cell), (int)MathF.Round(p.Z / cell)); if (!id.TryGetValue(k, out int i)) { id[k] = i = up.Count; up.Add(i); } return i; }
        var tris = new List<(int Mesh, int Triangle, int A, int B, int C)>();
        for (int x = 0; x < m.Meshes.Count; x++)
        {
            var e = m.Meshes[x]; for (int t = 0; t < e.TriangleCount; t++)
            {
                uint a = e.Indices[t * 3], b = e.Indices[t * 3 + 1], c = e.Indices[t * 3 + 2]; if (@is[x][a] == On.Else && @is[x][b] == On.Else && @is[x][c] == On.Else) continue;
                int i = Id(e.Positions[a]), j = Id(e.Positions[b]), k = Id(e.Positions[c]); up[Top(i)] = Top(j); up[Top(j)] = Top(k); tris.Add((x, t, i, j, k));
            }
        }
        var by = new Dictionary<int, Piece>(); var edges = new Dictionary<Piece, Dictionary<(int, int), int>>();
        foreach (var t in tris)
        {
            int top = Top(t.A); if (!by.TryGetValue(top, out var p)) edges[by[top] = p = new()] = []; p.Tris.Add((t.Mesh, t.Triangle));
            foreach (var (i, j) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) }) if (i != j) { var k = (Math.Min(i, j), Math.Max(i, j)); edges[p][k] = edges[p].GetValueOrDefault(k) + 1; }
        }
        foreach (var (p, e) in edges) p.Closed = !e.Values.Contains(1);
        return [.. by.Values];
    }
    static float Size(SourceModel m) { var at = m.Bones.Select(b => b.BindWorld.Translation).ToList(); return Vector3.Distance(at.Aggregate(Vector3.Min), at.Aggregate(Vector3.Max)); }

    /// The finger a piece belongs to when it is one finger's and nothing else's; 0 otherwise.
    static char FingerOf(SourceModel m, Limb a, Piece p)
    {
        var by = new Dictionary<char, float>(); float all = 0;
        foreach (var (x, t) in p.Tris) for (int c = 0; c < 3; c++) { var e = m.Meshes[x]; int v = (int)e.Indices[t * 3 + c]; for (int k = v * K; k < (v + 1) * K; k++) if (e.Weights[k] > 0 && e.BoneIndices[k] is >= 0 and var b && b < a.Is.Length) { all += e.Weights[k]; if (a.Is[b] == On.Finger) by[a.Finger[b]] = by.GetValueOrDefault(a.Finger[b]) + e.Weights[k]; } }
        return by.Count > 0 && by.MaxBy(x => x.Value) is var top && top.Value > 0.8f * all ? top.Key : '\0';
    }

    /// An arm that lacks its hand, with the loose fingers and how far down its sleeve goes.
    sealed record Gap(Limb Arm, On[][] Is, List<Piece> Fingers);

    static Gap? Lacks(SourceModel m, Limb a)
    {
        var on = m.Meshes.Select(x => Corners(x, a)).ToArray(); var arm = new bool[Fore.Length]; bool fingers = false;
        for (int x = 0; x < on.Length; x++)
        {
            var e = m.Meshes[x]; for (int t = 0; t < e.TriangleCount; t++)
            {
                uint i = e.Indices[t * 3], j = e.Indices[t * 3 + 1], k = e.Indices[t * 3 + 2]; On u = on[x][i], v = on[x][j], w = on[x][k]; if (u == On.Else && v == On.Else && w == On.Else) continue;
                if (u == On.Finger && v == On.Finger && w == On.Finger) { fingers = true; continue; }
                Vector3 p = e.Positions[i], q = e.Positions[j], r = e.Positions[k];
                // anything at all in the palm: a hand, a mitten, a closed part of a machine
                foreach (float at in Palm) if (Crosses(p, q, r, a.W, a.Palm, at, a.Reach)) return null;
                for (int f = 0; f < Fore.Length; f++) arm[f] |= !arm[f] && Crosses(p, q, r, a.E, a.W, Fore[f], a.Length / 2);
            }
        }
        if (!fingers || arm.Contains(false)) return null;
        var loose = new List<Piece>();
        foreach (var p in Pieces(m, on)) if (FingerOf(m, a, p) is var f and not '\0') { p.Finger = f; loose.Add(p); }
        // fingers that were cut off inside a glove are open there; those of a machine or a ghost are closed all round
        return loose.Where(p => !p.Closed && p.Tris.Count >= 12).Select(p => p.Finger).Distinct().Count() >= 3 ? new(a, on, loose) : null;
    }

    /// The sides whose hand is missing (for a survey and the tests): 1 the left, -1 the right.
    internal static List<int> Sides(SourceModel m) => Suits(m) ? [.. Limbs(m).Where(a => Lacks(m, a) != null).Select(a => a.Side)] : [];
    static bool Suits(SourceModel m) => !m.FromN64 && !m.AutoRigged && m.Bones.Count >= 15 && m.Meshes.Count > 0;

    // ------------------------------------------------------------------ another download's hand

    /// The skin of one arm from the elbow down, by one material, as another download has it; its joints by name.
    internal sealed record Hand(int Side, string? Picture, string? Normal, MeshData Skin, string[] Joints);
    /// All the hands one download gives, and where its joints are (to be sure, when it is read again).
    internal sealed record Donor(string Of, Dictionary<string, Vector3> At, List<Hand> Hands);

    /// The joints both must have at the same places: the elbow, the wrist and the fingers that hang loose.
    static IEnumerable<int> Needed(Limb a) => new[] { a.Elbow, a.Wrist }.Concat(Enumerable.Range(0, a.Is.Length).Where(b => a.Is[b] == On.Finger));
    static bool Same(SourceModel m, Limb a, IReadOnlyDictionary<string, Vector3> at)
    {
        // (a bone that ends a finger and holds no skin may be left out of a file)
        var used = new HashSet<int>(m.Meshes.SelectMany(x => x.BoneIndices.Where((b, i) => x.Weights[i] > 0))) { a.Elbow, a.Wrist }; foreach (int b in a.Knuckle.Values) used.Add(b);
        return Needed(a).Where(used.Contains).All(b => at.TryGetValue(m.Bones[b].Name, out var p) && Vector3.Distance(p, m.Bones[b].BindWorld.Translation) <= SamePlace);
    }

    /// The hand of a model that has the same joints and one surface from the forearm to these fingers; empty when it has none.
    static List<Hand> From(SourceModel m, SourceModel other, Gap gap, Func<string, (string? Colours, string? Normal)> worn)
    {
        var at = new Dictionary<string, Vector3>(StringComparer.Ordinal); foreach (var b in other.Bones) at.TryAdd(b.Name, b.BindWorld.Translation);
        if (!Same(m, gap.Arm, at) || Limbs(other).Find(x => x.Side == gap.Arm.Side && other.Bones[x.Wrist].Name == m.Bones[gap.Arm.Wrist].Name) is not { } a) return [];
        var on = other.Meshes.Select(x => Corners(x, a)).ToArray(); var fingers = gap.Fingers.Select(p => p.Finger).ToHashSet(); var take = new List<Piece>(); var pieces = Pieces(other, on);
        foreach (var p in pieces)
        {
            var palm = new bool[Palm.Length]; bool arm = false; var has = new HashSet<char>();
            foreach (var (x, t) in p.Tris)
            {
                var e = other.Meshes[x]; int i = (int)e.Indices[t * 3], j = (int)e.Indices[t * 3 + 1], k = (int)e.Indices[t * 3 + 2];
                for (int f = 0; f < Palm.Length; f++) palm[f] |= !palm[f] && Crosses(e.Positions[i], e.Positions[j], e.Positions[k], a.W, a.Palm, Palm[f], a.Reach);
                arm |= !arm && Crosses(e.Positions[i], e.Positions[j], e.Positions[k], a.E, a.W, 0.9f, a.Length / 2);
                for (int v = i * K; v < (i + 1) * K; v++) if (e.Weights[v] > 0.5f && a.Is[e.BoneIndices[v]] == On.Finger) has.Add(a.Finger[e.BoneIndices[v]]);
            }
            if (arm && !palm.Contains(false) && fingers.IsSubsetOf(has)) take.Add(p);
        }
        if (take.Count == 0) return [];
        // the nails, when they are pieces of their own on the same material
        var skins = take.SelectMany(p => p.Tris).Select(t => other.Meshes[t.Mesh].Material).ToHashSet();
        take.AddRange(pieces.Where(p => !take.Contains(p) && p.Tris.All(t => skins.Contains(other.Meshes[t.Mesh].Material)) && FingerOf(other, a, p) != '\0'));
        var r = new List<Hand>();
        foreach (var part in take.SelectMany(p => p.Tris).GroupBy(t => t.Mesh))
        {
            var e = other.Meshes[part.Key]; var idx = new List<uint>();
            foreach (var (_, t) in part) if (Enumerable.Range(t * 3, 3).All(i => on[part.Key][e.Indices[i]] != On.Else && a.Down(e.Positions[e.Indices[i]]) > 0)) for (int c = 0; c < 3; c++) idx.Add(e.Indices[t * 3 + c]);
            if (idx.Count == 0) continue;
            var skin = Only(e, idx); var mat = other.Materials[e.Material]; var (colours, normal) = worn(mat.Name);
            var used = skin.BoneIndices.Where((_, i) => skin.Weights[i] > 0).Distinct().Order().ToList(); for (int i = 0; i < skin.BoneIndices.Length; i++) skin.BoneIndices[i] = skin.Weights[i] > 0 ? used.IndexOf(skin.BoneIndices[i]) : 0;
            r.Add(new(a.Side, mat.AlbedoFile != null ? Path.GetFileNameWithoutExtension(mat.AlbedoFile) : colours, mat.NormalFile != null ? Path.GetFileNameWithoutExtension(mat.NormalFile) : normal, skin, [.. used.Select(b => other.Bones[b].Name)]));
        }
        return r;
    }

    /// The triangles by their corners, with those corners alone.
    static MeshData Only(MeshData m, List<uint> indices)
    {
        var verts = indices.Distinct().Order().Select(i => (int)i).ToArray(); var to = new Dictionary<uint, uint>(verts.Length); for (int i = 0; i < verts.Length; i++) to[(uint)verts[i]] = (uint)i;
        return MeshReducer.Subset(m, verts, [.. indices.Select(i => to[i])]);
    }

    // ------------------------------------------------------------------ setting it in

    /// Gives a figure that lacks a hand the one of a download beside it, or says that it is missing.
    /// <param name="read">reads a model's shape alone</param>
    public static void Fix(SourceModel m, string file, Func<string, SourceModel> read)
    {
        if (!Suits(m)) return;
        var gaps = Limbs(m).Select(a => Lacks(m, a)).OfType<Gap>().ToList(); if (gaps.Count == 0) return;
        bool late = false; var donor = Kept(m, file, gaps) ?? Beside(m, file, gaps, read, out late);
        if (donor == null) { m.Warnings.Insert(0, late ? Late : None); return; }
        // (both are made before anything is taken out: the gaps count the file's own triangles)
        var gone = new HashSet<(int Mesh, int Triangle)>(); var made = new List<MeshData>();
        foreach (var g in gaps) Set(m, file, g, donor, made, gone);
        for (int x = m.Meshes.Count - 1; x >= 0; x--)
        {
            var e = m.Meshes[x]; if (!gone.Any(t => t.Mesh == x)) continue;
            var left = new List<uint>(); for (int t = 0; t < e.TriangleCount; t++) if (!gone.Contains((x, t))) for (int c = 0; c < 3; c++) left.Add(e.Indices[t * 3 + c]);
            if (left.Count == 0) m.Meshes.RemoveAt(x); else m.Meshes[x] = Only(e, left);
        }
        m.Meshes.AddRange(made);
        m.Warnings.Insert(0, string.Format(Added, donor.Of));
    }

    /// One of the model's own pictures.
    static string? Own(SourceModel m) => m.Materials.Select(x => x.AlbedoFile).OfType<string>().FirstOrDefault(f => NeighbourPictures.From(f) == null);

    static Donor? Kept(SourceModel m, string file, List<Gap> gaps)
    {
        foreach (var f in NeighbourPictures.KeptFiles(file, "*" + Extension))
            if (Read(f) is { } d && NeighbourPictures.From(f) is { } of && gaps.All(g => Same(m, g.Arm, d.At) && d.Hands.Any(h => h.Side == g.Arm.Side))) return d with { Of = of };
        return null;
    }

    static Donor? Beside(SourceModel m, string file, List<Gap> gaps, Func<string, SourceModel> read, out bool late)
    {
        // named in the file, whatever it is: a download without them is somebody else's and isn't read any further
        var names = gaps.SelectMany(g => new[] { g.Arm.Elbow, g.Arm.Wrist }.Concat(g.Arm.Knuckle.Values)).Select(b => m.Bones[b].Name).Distinct().ToList();
        var found = NeighbourPictures.FindModel(file, names, string.Join("|", gaps.SelectMany(g => Needed(g.Arm).Select(b => $"{g.Arm.Side} {m.Bones[b].Name} {Spot(m.Bones[b].BindWorld.Translation)}"))), (f, of) =>
        {
            SourceModel other; try { other = read(f); } catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
            var hands = gaps.Select(g => From(m, other, g, x => ModelImporter.WornBy(f, x))).ToList(); if (hands.Any(h => h.Count == 0)) return null;
            var at = new Dictionary<string, Vector3>(StringComparer.Ordinal); foreach (var b in gaps.SelectMany(g => Needed(g.Arm)).Select(b => m.Bones[b].Name)) if (other.Bones.Find(x => x.Name == b) is { } o) at[b] = o.BindWorld.Translation;
            var donor = new Donor(of, at, [.. hands.SelectMany(h => h)]);
            // a picture of its own that is nowhere: a grey hand is no use
            foreach (var h in donor.Hands) if (Skin(m, gaps, h) < 0 && (h.Picture == null || ModelImporter.PictureBeside(file, h.Picture, Own(m)) == null)) return null;
            return donor;
        }, out late);
        if (found != null && NeighbourPictures.KeepFile(file, "hands" + Extension, found.Of, Own(m)) is { } to) Write(found, to);
        return found;
    }

    /// The figure's own material for the hand: that of its loose fingers, when both wear the same picture, or lay the same
    /// places on the same spots of it. -1: the hand's picture is another.
    static int Skin(SourceModel m, List<Gap> gaps, Hand h)
    {
        var gap = gaps.Find(g => g.Arm.Side == h.Side)!; var tris = gap.Fingers.SelectMany(p => p.Tris).ToList(); int own = tris.GroupBy(t => m.Meshes[t.Mesh].Material).MaxBy(g => g.Count())!.Key;
        bool Wears(int i) => h.Picture != null && m.Materials[i].AlbedoFile is { } f && Path.GetFileNameWithoutExtension(f).Equals(h.Picture, StringComparison.OrdinalIgnoreCase);
        if (Wears(own)) return own;
        if (m.Meshes.Find(x => Wears(x.Material)) is { } part) return part.Material;
        if (h.Picture != null && m.Materials[own].AlbedoFile != null) return -1;
        var at = new Dictionary<(int, int, int), List<Vector2>>(); for (int v = 0; v < h.Skin.VertexCount; v++) { var k = Spot(h.Skin.Positions[v]); if (!at.TryGetValue(k, out var l)) at[k] = l = []; l.Add(h.Skin.Uv0[v]); }
        int same = 0, all = 0; foreach (var (x, t) in tris) for (int c = 0; c < 3; c++) { var e = m.Meshes[x]; uint v = e.Indices[t * 3 + c]; all++; if (at.TryGetValue(Spot(e.Positions[v]), out var l) && l.Any(u => Vector2.Distance(u, e.Uv0[v]) < 0.002f)) same++; }
        return same > 0.6f * all ? own : -1;
    }
    static (int, int, int) Spot(Vector3 p) => ((int)MathF.Round(p.X / 5e-4f), (int)MathF.Round(p.Y / 5e-4f), (int)MathF.Round(p.Z / 5e-4f));

    static void Set(SourceModel m, string file, Gap gap, Donor donor, List<MeshData> made, HashSet<(int Mesh, int Triangle)> gone)
    {
        var a = gap.Arm; var hands = donor.Hands.Where(h => h.Side == a.Side).ToList();
        // the sleeve: how far it goes on each side of the arm
        var loose = gap.Fingers.SelectMany(p => p.Tris).ToHashSet(); var sleeve = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        for (int x = 0; x < m.Meshes.Count; x++) { var e = m.Meshes[x]; for (int t = 0; t < e.TriangleCount; t++) if (!loose.Contains((x, t)) && Enumerable.Range(t * 3, 3).Any(i => gap.Is[x][e.Indices[i]] is On.Arm or On.Hand)) sleeve.Add((e.Positions[e.Indices[t * 3]], e.Positions[e.Indices[t * 3 + 1]], e.Positions[e.Indices[t * 3 + 2]])); }
        const int Round = 16; var ends = new float[Round]; var u = a.Along; var side = Vector3.Normalize(Vector3.Cross(u, MathF.Abs(u.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)); var front = Vector3.Cross(u, side);
        int Sector(Vector3 p) { var d = p - a.E; return (int)((MathF.Atan2(Vector3.Dot(d, side), Vector3.Dot(d, front)) / MathF.Tau + 1) * Round) % Round; }
        foreach (var (p, q, r) in sleeve) foreach (var v in new[] { p, q, r }) ends[Sector(v)] = MathF.Max(ends[Sector(v)], a.Down(v));
        // (a side the sleeve leaves open says nothing about where the others end)
        float middle = ends.Order().ElementAt(Round / 2), mouth = ends.Where(e => e > middle - 0.35f).Min(), cut = mouth - Into, far = ends.Max();
        var taken = hands.SelectMany(h => h.Skin.Positions).Select(Spot).ToHashSet();
        // the loose fingers go, and what else of them lies on the new hand; a ring stays
        gone.UnionWith(gap.Fingers.Where(p => !p.Closed || p.Tris.All(t => Enumerable.Range(0, 3).All(c => taken.Contains(Spot(m.Meshes[t.Mesh].Positions[m.Meshes[t.Mesh].Indices[t.Triangle * 3 + c]]))))).SelectMany(p => p.Tris));
        int from = gap.Fingers.SelectMany(p => p.Tris).GroupBy(t => t.Mesh).MaxBy(g => g.Count())!.Key; string name = m.Meshes[from].Name, owner = m.ObjectOf(name); var names = m.Meshes.Concat(made).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var bone = new Dictionary<string, int>(StringComparer.Ordinal); for (int b = 0; b < m.Bones.Count; b++) bone.TryAdd(m.Bones[b].Name, b);
        foreach (var h in hands)
        {
            var idx = new List<uint>(); for (int t = 0; t < h.Skin.TriangleCount; t++) if (Enumerable.Range(t * 3, 3).Any(i => a.Down(h.Skin.Positions[h.Skin.Indices[i]]) > cut)) for (int c = 0; c < 3; c++) idx.Add(h.Skin.Indices[t * 3 + c]);
            if (idx.Count == 0) continue;
            var skin = Only(h.Skin, idx);
            // under the sleeve it is out of sight: held far enough inside not to come through when the arm turns
            for (int v = 0; v < skin.VertexCount; v++)
            {
                float down = a.Down(skin.Positions[v]); if (down > far) continue;
                var mid = a.E + u * (down * a.Length); var way = skin.Positions[v] - mid; float r = way.Length(); if (r < 1e-6f) continue;
                way /= r; float room = float.MaxValue; foreach (var (p, q, s) in sleeve) if (Hit(p, q, s, mid, way) is { } d) room = MathF.Min(room, d);
                if (room < float.MaxValue && r > room - Under * a.Length) skin.Positions[v] = mid + way * MathF.Max(0.3f * r, room - Under * a.Length);
            }
            // a joint of the other file this one lacks: the nearest above it is not known here, the wrist always is
            for (int i = 0; i < skin.BoneIndices.Length; i++) skin.BoneIndices[i] = skin.Weights[i] > 0 && bone.TryGetValue(h.Joints[skin.BoneIndices[i]], out int b) ? b : a.Wrist;
            int mat = Skin(m, [gap], h);
            if (mat < 0)
            {
                string? Picture(string? n) => n == null ? null : ModelImporter.PictureBeside(file, n, Own(m));
                mat = m.Materials.FindIndex(x => x.Name == "hands"); if (mat < 0) { mat = m.Materials.Count; m.Materials.Add(new SourceMaterial { Name = "hands", AlbedoFile = Picture(h.Picture), NormalFile = Picture(h.Normal), FileTransparency = Preview.Transparency.Solid }); }
            }
            skin.Material = mat; string part = $"{name}_hand_{(a.Side > 0 ? "L" : "R")}"; for (int i = 2; !names.Add(part); i++) part = $"{name}_hand_{(a.Side > 0 ? "L" : "R")}{i}";
            skin.Name = part; made.Add(skin); m.PartObject[part] = owner;
        }
    }

    static float? Hit(Vector3 a, Vector3 b, Vector3 c, Vector3 from, Vector3 way)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(way, e2); float det = Vector3.Dot(e1, p); if (MathF.Abs(det) < 1e-14f) return null;
        var s = from - a; float u = Vector3.Dot(s, p) / det; if (u is < 0 or > 1) return null;
        var q = Vector3.Cross(s, e1); float v = Vector3.Dot(way, q) / det; if (v < 0 || u + v > 1) return null;
        float d = Vector3.Dot(e2, q) / det; return d > 0 ? d : null;
    }

    // ------------------------------------------------------------------ kept with the model

    /// The hands alone, not the download they came in: some hundred kilobytes instead of a second character.
    static readonly byte[] Head = "OMSHAND1"u8.ToArray();
    internal static void Write(Donor d, string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!); string part = file + "." + Guid.NewGuid().ToString("N")[..8];
            using (var w = new BinaryWriter(File.Create(part)))
            {
                w.Write(Head); w.Write(d.At.Count); foreach (var (n, p) in d.At) { w.Write(n); V3(p); }
                w.Write(d.Hands.Count);
                foreach (var h in d.Hands)
                {
                    var s = h.Skin; w.Write(h.Side); w.Write(h.Picture ?? ""); w.Write(h.Normal ?? ""); w.Write(h.Joints.Length); foreach (var j in h.Joints) w.Write(j);
                    w.Write(s.VertexCount); w.Write(s.Indices.Length); w.Write(s.Tangents != null); w.Write(s.Uv1 != null); w.Write(s.Colors != null);
                    for (int v = 0; v < s.VertexCount; v++)
                    {
                        V3(s.Positions[v]); V3(s.Normals[v]); w.Write(s.Uv0[v].X); w.Write(s.Uv0[v].Y); if (s.Tangents != null) V4(s.Tangents[v]); if (s.Uv1 != null) { w.Write(s.Uv1[v].X); w.Write(s.Uv1[v].Y); } if (s.Colors != null) V4(s.Colors[v]);
                        for (int k = v * K; k < (v + 1) * K; k++) { w.Write(s.BoneIndices[k]); w.Write(s.Weights[k]); }
                    }
                    foreach (var i in s.Indices) w.Write(i);
                }
                void V3(Vector3 p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
                void V4(Vector4 p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); w.Write(p.W); }
            }
            File.Move(part, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // found again next time
    }

    /// Null: not such a file, or not whole.
    internal static Donor? Read(string file)
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(file)); if (!r.ReadBytes(Head.Length).AsSpan().SequenceEqual(Head)) return null; long all = r.BaseStream.Length;
            int Count(int size) { int n = r.ReadInt32(); return n >= 0 && (long)n * size <= all ? n : throw new InvalidDataException(); }
            Vector3 V3() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); Vector4 V4() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); Vector2 V2() => new(r.ReadSingle(), r.ReadSingle());
            var at = new Dictionary<string, Vector3>(StringComparer.Ordinal); for (int n = Count(13); n > 0; n--) { var name = r.ReadString(); at[name] = V3(); }
            var hands = new List<Hand>();
            for (int n = Count(8); n > 0; n--)
            {
                int side = r.ReadInt32(); string picture = r.ReadString(), normal = r.ReadString(); var joints = new string[Count(1)]; for (int i = 0; i < joints.Length; i++) joints[i] = r.ReadString();
                int c = Count(32), t = Count(4); bool tan = r.ReadBoolean(), second = r.ReadBoolean(), colours = r.ReadBoolean();
                var s = new MeshData { Name = "hand", Positions = new Vector3[c], Normals = new Vector3[c], Uv0 = new Vector2[c], Tangents = tan ? new Vector4[c] : null, Uv1 = second ? new Vector2[c] : null, Colors = colours ? new Vector4[c] : null, BoneIndices = new int[c * K], Weights = new float[c * K], Indices = new uint[t] };
                for (int v = 0; v < c; v++)
                {
                    s.Positions[v] = V3(); s.Normals[v] = V3(); s.Uv0[v] = V2(); if (tan) s.Tangents![v] = V4(); if (second) s.Uv1![v] = V2(); if (colours) s.Colors![v] = V4();
                    for (int k = v * K; k < (v + 1) * K; k++) { s.BoneIndices[k] = r.ReadInt32(); s.Weights[k] = r.ReadSingle(); if (s.BoneIndices[k] < 0 || s.BoneIndices[k] >= Math.Max(1, joints.Length)) return null; }
                }
                for (int i = 0; i < t; i++) if ((s.Indices[i] = r.ReadUInt32()) >= c) return null;
                if (t % 3 != 0) return null;
                hands.Add(new(side, picture.Length > 0 ? picture : null, normal.Length > 0 ? normal : null, s, joints));
            }
            return new("", at, hands);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return null; }
    }
}
