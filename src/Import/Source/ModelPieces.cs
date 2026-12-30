using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Source;

/// A character kept as several files: the body in one, its face and hair (or its armour, chest and legs) in others beside
/// it, all skinned to one skeleton. Where the opened file shows a body without a head, or only a small part of its skeleton
/// has skin, the missing pieces are read too and set on the joints both files have. The shape is not touched.
public static partial class ModelPieces
{
    /// What a piece's file is named for that isn't the figure's: weapons, effects, toys, spare eyes, a whole second body.
    [GeneratedRegex(@"^(wep|weapons?|wpn|sword|shield|objects?|obj|props?|doll|eff(ect)?s?|vfx|handlines?|shadow|col(lision)?|cos|costume|all|anim|mot(ion)?|lod|sub|parts?|item|stage|cam(era)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotAPiece();
    [GeneratedRegex(@"^(upper|inner|body|chest|torso)$", RegexOptions.IgnoreCase)] private static partial Regex Trunk();
    [GeneratedRegex(@"^(lower|nude|arms?|feet|foot|legs?|shoes?|shoulders?|hands?|hips?|pants)$", RegexOptions.IgnoreCase)] private static partial Regex Limb();
    [GeneratedRegex(@"^(hair|face|head|mask|neck|eyes?|hat|helmet|extra|acc|accessor(y|ies)|glasses|necklace|cape|tail)$", RegexOptions.IgnoreCase)] private static partial Regex Top();
    [GeneratedRegex(@"[A-Za-z]+|\d+")] private static partial Regex Runs();
    static readonly string[] Types = [".fbx", ".gltf", ".glb", ".dae", ".psk", ".smd", ".obj"];

    /// One piece the figure can be made up of: what it is ("face", "arm gauntlet"), which of several (0 = the plain one).
    public sealed record Piece(string File, string What, int Number);

    /// The files beside <paramref name="file"/> that carry its character's number ("pl017_face00_00" beside
    /// "pl017_cos00_00", "arm_r011_Gauntlet" beside "r_all_011"): one of each kind, the plain one first.
    public static List<Piece> Beside(string file)
    {
        file = Path.GetFullPath(file); string stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
        if (!Types.Contains(ext.ToLowerInvariant())) return [];
        try { return Pick(stem, Id(stem), Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*" + ext)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// The character's other files of the same kind, for a piece that turns out to hold no more than spare parts ("face00": two
    /// eyeballs, the head is in "face01").
    static List<string> Others(string file, Piece piece)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(file))!; var left = Directory.EnumerateFiles(dir, "*" + Path.GetExtension(file)).ToList(); var found = new List<string>();
        string stem = Path.GetFileNameWithoutExtension(file); if (Id(stem) is not { } id) return found;
        for (var p = piece; p != null && found.Count < 6; p = Pick(stem, id, left).Find(x => x.What == piece.What)) { if (p != piece) found.Add(p.File); left.Remove(p.File); }
        return found;
    }

    /// Two eyeballs and nothing else: a face has far more skin than that.
    static bool OnlyEyes(SourceModel m)
    {
        const int K = MeshData.MaxInfluences; float eyes = 0, all = 0;
        foreach (var x in m.Meshes) for (int i = 0; i < x.Weights.Length && i < x.VertexCount * K; i++)
            if (x.Weights[i] > 0 && x.BoneIndices[i] is >= 0 and var b && b < m.Bones.Count) { all += x.Weights[i]; if (Regex.IsMatch(m.Bones[b].Name, "^(pupil|iris|eye(ball)?)(_|$)", RegexOptions.IgnoreCase)) eyes += x.Weights[i]; }
        return all > 0 && eyes > 0.95f * all;
    }

    /// How far a file is from being the character itself, by the first word of its name beside its number: 0 the body or a
    /// whole figure, 1 a piece of the trunk, 2 of the limbs, 3 of the head, or something worn.
    public static int Rank(string file)
    {
        string stem = Path.GetFileNameWithoutExtension(file); if (Id(stem) is not { } id) return 0;
        string word = Kind(stem, id).What.Split(' ')[0];
        return Top().IsMatch(word) ? 3 : Limb().IsMatch(word) ? 2 : Trunk().IsMatch(word) ? 1 : 0;
    }

    /// A character without a number: its name and one word for the piece ("sol_body", "sol_head_high"). Of several heads the
    /// plain one, then the fine one, then its variants ("_high_sp"), the coarse one last.
    static (string Who, string What, int Number)? Named(string stem)
    {
        var t = stem.Split('_'); if (Id(stem) != null || t.Length < 2 || t[0].Length < 2 || !t[0].All(char.IsAsciiLetter)) return null;
        if (!Trunk().IsMatch(t[1]) && !Limb().IsMatch(t[1]) && !Top().IsMatch(t[1]) || t.Skip(2).Any(w => NotAPiece().IsMatch(w) || Regex.IsMatch(w, "^(dmg|damaged?|broken)", RegexOptions.IgnoreCase))) return null;
        bool Is(string w) => t.Skip(2).Contains(w, StringComparer.OrdinalIgnoreCase);
        return (t[0], t[1].ToLowerInvariant(), Is("low") ? 100 : 2 * (t.Length - 2) - (Is("high") ? 1 : 0));
    }

    internal static List<Piece> Pick(string stem, string? id, IEnumerable<string> files)
    {
        if (id == null)
            return Named(stem) is not { } me ? [] : [.. files.Select(f => (File: f, Is: Named(Path.GetFileNameWithoutExtension(f)))).Where(x => x.Is is { } i && i.Who.Equals(me.Who, StringComparison.OrdinalIgnoreCase) && i.What != me.What)
                .Select(x => new Piece(x.File, x.Is!.Value.What, x.Is.Value.Number)).GroupBy(p => p.What).Select(g => g.OrderBy(p => p.Number).ThenBy(p => p.File.Length).ThenBy(p => p.File, StringComparer.OrdinalIgnoreCase).First()).OrderBy(p => p.What, StringComparer.Ordinal)];
        var own = Kind(stem, id); var all = new List<Piece>();
        foreach (var f in files)
        {
            string s = Path.GetFileNameWithoutExtension(f); if (s.Equals(stem, StringComparison.OrdinalIgnoreCase)) continue;
            if (!s.Split('_', '-', ' ', '.').Any(t => Same(t, id)) || Kind(s, id) is not { What.Length: > 0 } k || k.What == own.What || k.What.Split(' ').Any(w => NotAPiece().IsMatch(w))) continue;
            all.Add(new(f, k.What, k.Number));
        }
        // "_m_" beside "_f_": the pieces of the same figure
        var sex = stem.Split('_').Where(t => t is "m" or "f").ToHashSet(); bool Other(string f) => sex.Count > 0 && Path.GetFileNameWithoutExtension(f).Split('_').Any(t => t is "m" or "f" && !sex.Contains(t));
        // the look with the body's own number ("hair03" for "cos03"), else the plain one
        return [.. all.GroupBy(p => p.What).Select(g => g.OrderBy(p => Other(p.File)).ThenByDescending(p => p.Number == own.Number).ThenBy(p => p.Number).ThenBy(p => p.File.Length).ThenBy(p => p.File, StringComparer.OrdinalIgnoreCase).First())
                      .OrderBy(p => p.What, StringComparer.Ordinal)];
    }

    /// The part of the name that tells the character: letters and two digits or more ("pl017"), or the digits alone ("011").
    internal static string? Id(string stem)
    {
        var t = stem.Split('_', '-', ' ', '.').Where(x => x.Count(char.IsDigit) >= 2).ToList();
        return t.Find(x => Regex.IsMatch(x, @"^[A-Za-z]{1,3}\d{2,}$")) ?? t.Find(x => Regex.IsMatch(x, @"^[0-9A-Fa-f]{3,4}$"));
    }
    static bool Same(string token, string id) => token.Equals(id, StringComparison.OrdinalIgnoreCase)
        || char.IsDigit(id[0]) && token.Length == id.Length + 1 && char.IsLetter(token[0]) && token.EndsWith(id, StringComparison.OrdinalIgnoreCase);

    static (string What, int Number) Kind(string stem, string id)
    {
        var words = new List<string>(); int number = -1;
        foreach (var t in stem.Split('_', '-', ' ', '.').Where(t => !Same(t, id)))
            foreach (Match m in Runs().Matches(t))
                if (char.IsDigit(m.Value[0])) { if (number < 0) number = int.TryParse(m.Value, out int v) ? v : 0; }
                else if (m.Length == 1) { if (words.Count > 1) number = Math.Max(number, char.ToLowerInvariant(m.Value[0]) - 'a' + 1); }   // "Hair_B": another one of it
                else if (m.Value.Equals("true", StringComparison.OrdinalIgnoreCase)) number = Math.Max(number, 50);   // "hair_TRUE": another look of it
                else if (!words.Contains(m.Value.ToLowerInvariant())) words.Add(m.Value.ToLowerInvariant());
        return (string.Join(' ', words), Math.Max(0, number));
    }

    /// The files that name this model's materials for it (<see cref="MaterialLinks.PieceNames"/>): the pieces in the other format.
    public static IEnumerable<string> NamesBeside(string file)
    {
        file = Path.GetFullPath(file); if (Id(Path.GetFileNameWithoutExtension(file)) is not { } id) return [];
        return Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.psk").Where(f => Path.GetFileNameWithoutExtension(f).Split('_', '-', ' ', '.').Any(t => Same(t, id)));
    }

    /// What the model lacks: its head (nothing above the head joint), or most of itself (its skin covers little of the
    /// height its joints stand at).
    internal enum Lack { Nothing, Head, Most }
    internal static Lack Missing(SourceModel m)
    {
        if (m.FromN64 || m.AutoRigged || m.Bones.Count < (Rank(m.File) > 0 ? 1 : 15) || m.Meshes.Count == 0) return Lack.Nothing;
        return Rank(m.File) > 0 ? Lack.Most : ByShape(m);
    }
    static Lack ByShape(SourceModel m)
    {
        int head = Crown(m); if (head < 0) return Lack.Nothing;
        float top = m.Bones[head].BindWorld.Translation.Y, floor = Span(m).Low, tall = top - floor; if (!(tall > 1e-4f)) return Lack.Nothing;
        float lo = m.Meshes.SelectMany(x => x.Positions).Min(p => p.Y), hi = m.Meshes.SelectMany(x => x.Positions).Max(p => p.Y);
        if (hi - lo < 0.5f * tall) return Lack.Most;
        return hi < top + 0.04f * tall ? Lack.Head : Lack.Nothing;
    }
    /// A figure whose head carries skin but no face: no part of it is named so and no joint of a mouth, a lid or a brow has skin.
    static bool Faceless(SourceModel m)
    {
        const int K = MeshData.MaxInfluences; int head = m.FromN64 || m.AutoRigged ? -1 : Head(m); if (head < 0) return false;
        var on = new bool[m.Bones.Count]; for (int i = 0; i < on.Length; i++) for (int b = i, c = 0; b >= 0 && c++ <= on.Length; b = m.Bones[b].Parent) if (b == head) { on[i] = true; break; }
        foreach (var x in m.Meshes)
        {
            float here = 0, all = 0; bool named = Regex.IsMatch(m.ObjectOf(x.Name), "face|mouth|kao", RegexOptions.IgnoreCase)
                // (a merged body tells its parts apart by their materials alone; a few triangles are a mouth that got the name)
                || x.TriangleCount >= 500 && x.Material >= 0 && x.Material < m.Materials.Count && Regex.IsMatch(m.Materials[x.Material].Name, "(?<![a-z])face(?![a-z]|_?(mask|wear))", RegexOptions.IgnoreCase);
            for (int i = 0; i < x.Weights.Length && i < x.VertexCount * K; i++)
            {
                if (!(x.Weights[i] > 0) || x.BoneIndices[i] is not (>= 0 and var b) || b >= on.Length) continue;
                all += x.Weights[i]; if (!on[b]) continue;
                here += x.Weights[i]; if (Regex.IsMatch(m.Bones[b].Name, "(?<![a-z])(jaw|mouth|lips?|eyelid|(eye)?brow)", RegexOptions.IgnoreCase)) return false;
            }
            if (named && here > 0.5f * all) return false;
        }
        return true;
    }
    /// The top of the head lies under something (a hood, a helmet, hair): seen from inside the head, most of the way up is shut.
    internal static bool Covered(SourceModel m)
    {
        int head = Head(m); if (head < 0) return false;
        var (low, high) = Span(m); float tall = high - low; if (!(tall > 1e-4f)) return false;
        var from = m.Bones[head].BindWorld.Translation + new Vector3(0, 0.03f * tall, 0); float reach = 0.2f * tall;
        const int Rings = 4, Round = 12; int shut = 0;
        for (int r = 0; r < Rings; r++)
            for (int a = 0; a < Round; a++)
            {
                // from a third of the way up to nearly straight up
                float up = (0.35f + 0.6f * r / (Rings - 1)) * MathF.PI / 2, turn = (a + 0.5f * (r % 2)) * MathF.Tau / Round;
                var way = new Vector3(MathF.Cos(up) * MathF.Cos(turn), MathF.Sin(up), MathF.Cos(up) * MathF.Sin(turn));
                if (m.Meshes.Any(x => Hits(x, from, way, reach))) shut++;
            }
        return shut > Rings * Round / 2;
    }
    static bool Hits(MeshData m, Vector3 from, Vector3 way, float reach)
    {
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            Vector3 a = m.Positions[m.Indices[t]], e1 = m.Positions[m.Indices[t + 1]] - a, e2 = m.Positions[m.Indices[t + 2]] - a, p = Vector3.Cross(way, e2);
            float det = Vector3.Dot(e1, p); if (MathF.Abs(det) < 1e-12f) continue;
            var s = from - a; float u = Vector3.Dot(s, p) / det; if (u is < 0 or > 1) continue;
            var q = Vector3.Cross(s, e1); float v = Vector3.Dot(way, q) / det; if (v < 0 || u + v > 1) continue;
            float d = Vector3.Dot(e2, q) / det; if (d > 0 && d < reach) return true;
        }
        return false;
    }
    static int Head(SourceModel m)
    {
        int at = -1;
        for (int i = 0; i < m.Bones.Count; i++) if (Rig.BoneMapper.IsHead(m.Bones[i].Name) && (at < 0 || Depth(m, i) < Depth(m, at))) at = i;
        return at;
    }
    /// The head joint; of a body told apart from its head by the file's name, else the one its neck holds the head by ("G_Head_Attach").
    static int Crown(SourceModel m)
    {
        if (Head(m) is >= 0 and var head) return head; string stem = Path.GetFileNameWithoutExtension(m.File); if (Named(stem) == null && !Words(stem).Any(w => Trunked(Bare(w)))) return -1;
        return m.Bones.FindIndex(b => b.Parent >= 0 && Regex.IsMatch(b.Name, "(^|_)head(_|$)", RegexOptions.IgnoreCase) && Rig.NameClassifier.Classify(m.Bones[b.Parent].Name) is { Part: Rig.Part.Neck });
    }
    static int Depth(SourceModel m, int b) { int d = 0; for (; b >= 0 && d <= m.Bones.Count; b = m.Bones[b].Parent) d++; return d; }

    /// Adds the missing pieces to a model just read. <paramref name="read"/> reads one of them.
    internal static void Join(SourceModel m, string file, Func<string, SourceModel> read) => Search(m, file, read, JoinNamed(m, file, read));

    /// The pieces beside the file that are named like it; returns the files that were joined.
    static List<string> JoinNamed(SourceModel m, string file, Func<string, SourceModel> read)
    {
        var used = new List<string>();
        var lack = Missing(m); var beside = lack == Lack.Nothing && !Faceless(m) ? [] : Beside(file);
        // a hood or a helmet covers the head and the face under it is a file of its own; a head that lies open (only a mask or a
        // collar on it) lacks its hair too
        bool face = lack == Lack.Nothing; if (face) { bool covered = beside.Count > 0 && Covered(m); beside.RemoveAll(p => p.What != "face" && (covered || p.What != "hair")); lack = Lack.Head; }
        if (beside.Count == 0) return used;
        var added = new List<string>();
        var waiting = new List<(string File, SourceModel Model)>(); bool named = !face && lack == Lack.Head && Named(Path.GetFileNameWithoutExtension(file)) != null; var why = new Dictionary<string, string>();
        foreach (var p in beside)
        {
            SourceModel? Try(string f) { try { return read(f); } catch (Exception e) when (e is InvalidDataException or IOException) { return null; } }
            var (from, piece) = (p.File, Try(p.File));
            // a face that is none (or can't be read): the next of the character's faces
            if (p.What == "face" && lack == Lack.Head && (piece == null || OnlyEyes(piece)))
                foreach (var f in Others(file, p)) if (Try(f) is { } next && !OnlyEyes(next)) { (from, piece) = (f, next); break; }
            if (piece != null) waiting.Add((from, piece));
        }
        // a file whose skin lies nowhere near its joints (written at a tenth of its size) is no use: the pieces make the figure
        if (lack == Lack.Most && waiting.Count > 2 && Astray(m) && waiting.Where(p => !Astray(p.Model)).ToList() is { Count: > 2 } good)
        {
            var (first, body) = good.MaxBy(p => p.Model.Bones.Count);
            m.Bones.Clear(); m.Bones.AddRange(body.Bones); m.Meshes.Clear(); m.Meshes.AddRange(body.Meshes); m.Materials.Clear(); m.Materials.AddRange(body.Materials);
            m.PartObject.Clear(); foreach (var (k, v) in body.PartObject) m.PartObject[k] = v;
            m.Warnings.Clear(); m.Warnings.Add("the file's own parts are far smaller than its skeleton, so they aren't used"); added.Add(Path.GetFileName(first)); used.Add(first); waiting = good; waiting.RemoveAll(p => p.File == first);
        }
        // a glove may share no joint with the chest, but with the arm that does
        for (bool more = true; more;)
        {
            more = false;
            foreach (var p in waiting.ToList()) if (named ? (why[p.File] = AddFile(m, p.Model) ?? "") == "" : Add(m, p.Model, lack)) { added.Add(Path.GetFileName(p.File)); used.Add(p.File); waiting.Remove(p); more = true; }
        }
        if (added.Count > 0) m.Warnings.Add($"{(face ? "the file's head has no face" : lack == Lack.Head ? "the file holds a body without a head" : "the file holds only a part of the body")}: joined with {string.Join(", ", added)}");
        if (named) foreach (var p in waiting.Where(p => Top().IsMatch(Named(Path.GetFileNameWithoutExtension(p.File))?.What ?? ""))) m.Warnings.Add($"{Path.GetFileName(p.File)} beside the file isn't joined: {why[p.File]}");
        return used;
    }

    /// Sets a piece on a figure that lacks its head (or most of itself): on the joints both have, else by the place its head
    /// stands at. Null when it is joined, else why it can't be.
    public static string? AddFile(SourceModel figure, SourceModel piece)
    {
        if (!piece.Meshes.Any(x => x.Weights.Any(w => w > 0))) return "it has no part with skin on joints";
        var lack = Missing(figure); if (Add(figure, piece, lack == Lack.Most ? Lack.Most : Lack.Head)) return null;
        // (a figure that has got its head still takes the hair that goes on it)
        return Crown(figure) < 0 ? "the figure's head joint wasn't found" : ByPlace(figure, piece);
    }

    /// A head that shares no joint name with the body, made to stand on it: its head joint is at the body's (within 0.5% of the
    /// height), so it hangs from that one. Every joint keeps its own place.
    static string? ByPlace(SourceModel m, SourceModel piece)
    {
        var skin = Skin(piece); float near = 0.005f * MathF.Max(Tall(m), Tall(piece)); Vector3 P(SourceModel s, int b) => s.Bones[b].BindWorld.Translation;
        var at = new Dictionary<string, int>(StringComparer.Ordinal); for (int i = 0; i < m.Bones.Count; i++) at.TryAdd(m.Bones[i].Name, i);
        if (Enumerable.Range(0, skin.Length).Any(b => skin[b] > 0 && at.ContainsKey(piece.Bones[b].Name))) return "the joints both have stand elsewhere, or it is there already";
        // the figure's head joint, else one beside or under it; of the piece the joint named so, else the one most of its skin hangs under
        int head = Crown(m), top = Head(piece), most = Array.IndexOf(skin, skin.Max()); bool Under(int b) { for (int c = 0; b >= 0 && c++ <= m.Bones.Count; b = m.Bones[b].Parent) if (b == head) return true; return false; }
        var on = Enumerable.Range(0, m.Bones.Count).Where(b => b == head || Under(b) || m.Bones[b].Parent == m.Bones[head].Parent && m.Bones[head].Parent >= 0).OrderByDescending(b => b == head).ToList();
        var its = Enumerable.Range(0, piece.Bones.Count).Where(b => Rig.BoneMapper.IsHead(piece.Bones[b].Name) || b == most).OrderByDescending(b => b == top).ToList();
        var (from, to) = its.SelectMany(i => on.Select(o => (From: i, On: o))).FirstOrDefault(x => Vector3.Distance(P(piece, x.From), P(m, x.On)) <= near, (From: -1, On: -1));
        if (from < 0) return $"its head doesn't stand where the figure's is ({Vector3.Distance(P(piece, top < 0 ? most : top), P(m, head)) * 100:0} cm apart)";
        // what is above that joint and has no skin (the file's own top nodes) is the figure's joint
        var map = new int[piece.Bones.Count]; var above = new HashSet<int>(); for (int b = piece.Bones[from].Parent; b >= 0 && above.Add(b); b = piece.Bones[b].Parent) { }
        string stem = Path.GetFileNameWithoutExtension(piece.File);
        for (int b = 0; b < map.Length; b++)
        {
            var bone = piece.Bones[b]; if (above.Contains(b) && skin[b] <= 0) { map[b] = to; continue; }
            string name = at.ContainsKey(bone.Name) ? $"{stem}_{bone.Name}" : bone.Name; map[b] = m.Bones.Count; at.TryAdd(name, map[b]);
            m.Bones.Add(new SourceBone { Name = name, Parent = bone.Parent >= 0 && bone.Parent < b ? map[bone.Parent] : to, BindWorld = bone.BindWorld });
        }
        Put(m, piece, map, default); return null;
    }

    /// How much skin each joint moves.
    static float[] Skin(SourceModel s)
    {
        const int K = MeshData.MaxInfluences; var skin = new float[s.Bones.Count];
        foreach (var x in s.Meshes) for (int i = 0; i < x.Weights.Length && i < x.VertexCount * K; i++) if (x.Weights[i] > 0 && x.BoneIndices[i] is >= 0 and var b && b < skin.Length) skin[b] += x.Weights[i];
        return skin;
    }

    /// Most of the skin lies far from the joints that move it.
    internal static bool Astray(SourceModel m)
    {
        const int K = MeshData.MaxInfluences; double sum = 0, all = 0; float tall = Tall(m); if (m.Bones.Count == 0 || !(tall > 1e-4f)) return false;
        foreach (var x in m.Meshes)
            for (int i = 0; i < x.Weights.Length && i < x.VertexCount * K; i++)
                if (x.Weights[i] > 0 && x.BoneIndices[i] is >= 0 and var b && b < m.Bones.Count) { sum += x.Weights[i] * Vector3.Distance(x.Positions[i / K], m.Bones[b].BindWorld.Translation); all += x.Weights[i]; }
        return all > 0 && sum / all > 0.4 * tall;
    }

    /// From where to where the joints stand, without the few that lie far off (a weapon's, a camera's).
    static (float Low, float High) Span(SourceModel m)
    {
        var y = m.Bones.Select(b => b.BindWorld.Translation.Y).Order().ToList(); int off = Math.Min(Math.Max(1, y.Count / 20), (y.Count - 1) / 2); return (y[off], y[^(off + 1)]);
    }
    static float Tall(SourceModel m) => Span(m) is var (low, high) ? high - low : 0;

    internal static bool Add(SourceModel m, SourceModel piece, Lack lack)
    {
        const int K = MeshData.MaxInfluences;
        var at = new Dictionary<string, int>(StringComparer.Ordinal); for (int i = 0; i < m.Bones.Count; i++) at.TryAdd(m.Bones[i].Name, i);
        var skin = Skin(piece); float all = skin.Sum(); if (!(all > 0)) return false;
        var shared = Enumerable.Range(0, skin.Length).Where(b => skin[b] > 0 && at.ContainsKey(piece.Bones[b].Name)).ToList(); Vector3 P(SourceModel s, int b) => s.Bones[b].BindWorld.Translation;
        var used = new HashSet<int>(); foreach (var x in m.Meshes) for (int i = 0; i < x.Weights.Length && i < x.VertexCount * K; i++) if (x.Weights[i] > 0) used.Add(x.BoneIndices[i]);
        if (shared.Where(b => used.Contains(at[piece.Bones[b].Name])).ToList() is { Count: > 0 } both) shared = both; else if (lack == Lack.Most) shared = [];
        // no joint with skin in common (the thighs beside the hip): the joints above them say whether both stand in one place
        bool above = shared.Count == 0 && lack == Lack.Most;
        if (above) shared = Enumerable.Range(0, skin.Length).Where(b => at.ContainsKey(piece.Bones[b].Name) && P(piece, b).Length() > 1e-3f).ToList();
        if (shared.Count == 0) return false;
        int head = Head(m); bool OnHead(int b) { for (int c = 0; b >= 0 && c++ <= m.Bones.Count; b = m.Bones[b].Parent) if (b == head) return true; return false; }
        // a head's pieces hang from the head; anything else on such a file is another outfit's
        if (lack == Lack.Head && !(shared.Where(b => OnHead(at[piece.Bones[b].Name])).Sum(b => skin[b]) > 0.5f * shared.Sum(b => skin[b]))) return false;
        // a piece made about its own neck is moved to where the figure's is: by the joint that holds most of it
        int by = shared.MaxBy(b => skin[b]);
        var move = above ? default : P(m, at[piece.Bones[by].Name]) - P(piece, by); float tall = MathF.Max(Tall(m), Tall(piece));
        if (shared.Count(b => Vector3.Distance(P(piece, b) + move, P(m, at[piece.Bones[b].Name])) < 0.03f * tall) * 2 <= shared.Count) return false;
        if (move.Length() < 1e-3f * tall) move = default;
        // the same skin again (a file that already holds this piece)
        float cell = MathF.Max(1e-5f, 5e-4f * tall); (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X / cell), (int)MathF.Round(p.Y / cell), (int)MathF.Round(p.Z / cell));
        var have = m.Meshes.SelectMany(x => x.Positions).Select(Key).ToHashSet(); int total = piece.Meshes.Sum(x => x.VertexCount);
        if (piece.Meshes.Sum(x => x.Positions.Count(p => have.Contains(Key(p + move)))) > 0.5f * total) return false;

        // a joint without skin rests where the file's last pose left it: the piece that uses it knows where it belongs
        for (int b = 0; b < skin.Length; b++) if (skin[b] > 0 && at.TryGetValue(piece.Bones[b].Name, out int o) && !used.Contains(o)) m.Bones[o].BindWorld = piece.Bones[b].BindWorld * Matrix4x4.CreateTranslation(move);
        string stem = Path.GetFileNameWithoutExtension(piece.File); var to = new int[piece.Bones.Count];
        for (int b = 0; b < to.Length; b++)
        {
            if (at.TryGetValue(piece.Bones[b].Name, out int o)) { to[b] = o; continue; }
            // the piece's own top node, named like its file: the figure has one
            if (piece.Bones[b].Parent < 0 && skin[b] <= 0 && piece.Bones[b].Name == stem && m.Bones.FindIndex(x => x.Parent < 0) is >= 0 and var top) { to[b] = top; continue; }
            var bone = piece.Bones[b]; to[b] = m.Bones.Count; at[bone.Name] = m.Bones.Count;
            m.Bones.Add(new SourceBone { Name = bone.Name, Parent = bone.Parent >= 0 && bone.Parent < b ? to[bone.Parent] : -1, BindWorld = bone.BindWorld * Matrix4x4.CreateTranslation(move) });
        }
        Put(m, piece, to, move); return true;
    }

    /// The piece's parts and materials go to the figure; <paramref name="to"/>: the figure's joint for each of the piece's.
    static void Put(SourceModel m, SourceModel piece, int[] to, Vector3 move)
    {
        string stem = Path.GetFileNameWithoutExtension(piece.File);
        int first = m.Materials.Count; var names = m.Materials.Select(x => x.Name).ToHashSet(StringComparer.Ordinal); var meshes = m.Meshes.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var x in piece.Materials) { if (!names.Add(x.Name)) names.Add(x.Name = $"{stem}_{x.Name}"); m.Materials.Add(x); }
        foreach (var x in piece.Meshes)
        {
            string was = x.Name, owner = piece.ObjectOf(was); if (!meshes.Add(x.Name)) { x.Name = $"{stem}_{was}"; meshes.Add(x.Name); }
            x.Material += first; if (move != default) for (int v = 0; v < x.Positions.Length; v++) x.Positions[v] += move;
            for (int i = 0; i < x.BoneIndices.Length; i++) x.BoneIndices[i] = x.BoneIndices[i] is >= 0 and var b && b < to.Length ? to[b] : 0;
            m.Meshes.Add(x); if (owner != was || x.Name != was) m.PartObject[x.Name] = owner == was ? x.Name : $"{stem}_{owner}";
        }
    }
}
