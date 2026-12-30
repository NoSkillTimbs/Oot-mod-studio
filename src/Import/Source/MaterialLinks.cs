using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace OotModStudio.Import.Source;

/// Which picture a material wears, read from the files a rip keeps beside the model, for models whose converter left the
/// links out. Three kinds are known:
///  * a ".material" file per material that names its pictures, each with what it is for ("diffuse", "normal");
///  * a ".tmd2" beside an .fbx of the same name: a table of picture numbers per material ("name 5.dds");
///  * a whole body in one file with numbered materials beside the same body in pieces (.psk), which have the real names.
/// Every reader answers null for a file that isn't as expected: nothing is guessed from a damaged one.
internal static class MaterialLinks
{
    // ------------------------------------------------------------------ ".material" files

    /// The first picture <paramref name="file"/> names as a colour, of the ones that are there (names without extension, lower case).
    public static string? Colour(string file, IEnumerable<string> pictures) => Named(file, pictures, "diffuse");

    /// The first picture <paramref name="file"/> names for this <paramref name="kind"/> ("diffuse", "transparency").
    public static string? Named(string file, IEnumerable<string> pictures, string kind)
    {
        if (new FileInfo(file).Length > 1 << 20) return null;
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(file)).ToLowerInvariant();
        (int At, string Name)? best = null;
        foreach (var p in pictures)
        {
            // the name, whole (a zero after it), and what it is for right behind it
            for (int i = text.IndexOf(p + "\0", StringComparison.Ordinal); i >= 0; i = text.IndexOf(p + "\0", i + 1, StringComparison.Ordinal))
            {
                int use = i + p.Length; while (use < text.Length && text[use] == '\0') use++;
                if (string.CompareOrdinal(text, use, kind, 0, kind.Length) != 0) continue;
                // "a_b_abd" also ends in "b_abd": the longer name is the one written
                if (best == null || i < best.Value.At) best = (i, p);
                break;
            }
        }
        return best?.Name;
    }

    // ------------------------------------------------------------------ ".tmd2"

    /// The slots of a material in a .tmd2: the picture of its colours and of its normals.
    const int ColourSlot = 0, NormalSlot = 4;

    /// A .tmd2 unpacked; null when the file is something else.
    internal static byte[]? Tmd2Data(string file)
    {
        var b = File.ReadAllBytes(file);
        if (b.Length < 32 || !b.AsSpan(0, 8).SequenceEqual("PZZEtmd2"u8)) return null;
        int size = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8));
        if (size is < 256 or > 512 << 20) return null;
        var d = new byte[size];
        using (var z = new ZLibStream(new MemoryStream(b, 24, b.Length - 24), CompressionMode.Decompress)) z.ReadExactly(d);
        return d;
    }

    /// Per material, in the model's order: the numbers of its colour and normal pictures, and for hair the colour its game draws it in (as seen on screen).
    public static List<(int Colour, int Normal, Vector3? Hair)>? Tmd2(string file)
    {
        try
        {
            if (Tmd2Data(file) is not { } d) return null;
            int At(int p) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p));
            // the header: where the pictures' table starts, the materials' slots, and what follows them (12 bytes each)
            int slots = At(0x58), end = At(0xA8);
            if (slots <= 0 || end <= slots || end > d.Length || (end - slots) % 12 != 0) return null;
            var rows = new List<(int Slot, int Picture)>();
            for (int p = slots; p < end; p += 12) rows.Add((d[p + 11], BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 4))));
            static Dictionary<int, int> Set(IEnumerable<(int Slot, int Picture)> of) { var s = new Dictionary<int, int>(); foreach (var (slot, picture) in of) s[slot] = picture; return s; }
            // every material says which rows are its own: a face and its lids share theirs
            var list = Records(d).Select(r => r.First + r.Count <= rows.Count ? Set(rows.Skip(r.First).Take(r.Count)) : []).ToList();
            if (list.Count == 0)
                foreach (var row in rows)
                {
                    if (row.Slot == 0 || list.Count == 0) list.Add([]);
                    list[^1][row.Slot] = row.Picture;
                }
            var hair = HairColours(d);
            return list.Select((m, i) => (m.GetValueOrDefault(ColourSlot, -1), m.GetValueOrDefault(NormalSlot, -1), hair.TryGetValue(i, out var c) ? c : (Vector3?)null)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return null; }
    }

    /// The materials' records of a .tmd2: where each one starts, and its first row of pictures and how many it has. Empty when
    /// the file has none where they should be.
    static List<(int At, int First, int Count)> Records(byte[] d)
    {
        int table = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x38)), values = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x3C)), count = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x78));
        if (count is <= 0 or > 256 || table <= 0 || values < table + 20 * count || values > d.Length) return [];
        return [.. Enumerable.Range(0, count).Select(i => table + 20 * i).Select(p => (p, (int)BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 8)), (int)BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 10))))];
    }

    /// The hair shaders of a .tmd2 ("BHG1", "BHA1") paint in two colours of their own, one in the light and one out of it;
    /// their picture holds only what is left in the shadow. In between is the hair's colour.
    static Dictionary<int, Vector3> HairColours(byte[] d)
    {
        var of = new Dictionary<int, Vector3>();
        int values = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x3C)), all = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x7C)); var records = Records(d);
        if (all is <= 0 or > 65536 || (long)values + 8L * all > d.Length) return of;
        for (int i = 0; i < records.Count; i++)
        {
            int m = records[i].At, first = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(m + 12)), own = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(m + 14));
            if (d[m + 4] != 'B' || d[m + 5] != 'H' || own < 15 || first + own > all) continue;
            float Value(int k) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(values + 8 * (first + k) + 4));
            Vector3 Colour(int k) => new(Value(k), Value(k + 1), Value(k + 2));
            var c = (Colour(9) + Colour(12)) / 2;
            if (new[] { c.X, c.Y, c.Z }.All(v => v is >= 0 and <= 1.5f) && c != Vector3.Zero) of[i] = Vector3.Min(c, Vector3.One);
        }
        return of;
    }

    // ------------------------------------------------------------------ the same body in pieces

    /// The real name of each numbered material: the one whose piece beside the model lies at the same places of its
    /// picture. <paramref name="parts"/>: the texture coordinates each material of the model uses. Null where no piece
    /// fits clearly better than the others. Two materials that wear one picture (<paramref name="picture"/>) are no rivals:
    /// either says what the part wears.
    /// <param name="tiles">gets the materials that hold several pictures side by side (<see cref="Tile"/>); null: not asked for</param>
    /// <param name="next">the first number free for their materials</param>
    /// <param name="stated">the names the model itself gives; null: only numbers. A merger of parts may have dealt them out in the wrong
    /// order (the face named as the mouth): one is corrected where the piece of that name lies elsewhere and another's, with another
    /// picture, lies right there. The merged whole beside a piece is no witness: it is what mixed them up</param>
    public static Dictionary<int, string> PieceNames(string modelFile, IReadOnlyDictionary<int, List<Vector2>> parts, Func<string, string?>? picture = null, List<Tile>? tiles = null, int next = 0, IReadOnlyDictionary<int, string>? stated = null)
    {
        var names = new Dictionary<int, string>();
        var pieces = new Dictionary<string, HashSet<(int, int)>>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(modelFile)!, "*.psk").Order(StringComparer.OrdinalIgnoreCase).Take(200))
        {
            if (Path.GetFileNameWithoutExtension(f).Equals(Path.GetFileNameWithoutExtension(modelFile), StringComparison.OrdinalIgnoreCase)) continue;
            if (PskPlaces(f) is not { } own || stated != null && own.Count > stated.Count) continue;
            foreach (var (n, set) in own)
                if (!Numbered(n)) { if (pieces.TryGetValue(n, out var have)) have.UnionWith(set); else pieces[n] = set; }
        }
        if (pieces.Count == 0) return names;
        var wears = pieces.Keys.ToDictionary(n => n, n => picture?.Invoke(n), StringComparer.Ordinal);
        // a converter may have turned the picture over: the way more of the body fits
        Dictionary<int, string> Fit(bool turned, out int fits)
        {
            var got = new Dictionary<int, string>(); fits = 0;
            foreach (var (m, uv) in parts)
            {
                var own = uv.Select(v => Place(v.X, turned ? 1 - v.Y : v.Y)).ToHashSet();
                if (own.Count < 8) continue;
                var order = pieces.Select(p => (p.Key, Same: own.Count(p.Value.Contains))).OrderByDescending(p => p.Same).ThenBy(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
                var (name, same) = order[0]; int rival = order.Skip(1).Where(p => (wears[p.Key] == null || wears[p.Key] != wears[name]) && !(p.Same == same && p.Key.StartsWith(name + "_", StringComparison.Ordinal)) && Whole(p.Key) != Whole(name)).Select(p => p.Same).FirstOrDefault();
                // a good part of it at the same places and three times as much as anything else; nearly all of it, and a torn version
                // with another picture fits it far less; or a few places nothing else has at all
                if (!(same >= own.Count * 0.25f && same >= rival * 3 || same >= own.Count * 0.9f && same >= rival * 1.5f || same >= 4 && same >= own.Count * 0.1f && rival == 0)) continue;
                got[m] = name; fits += same;
            }
            return got;
        }
        var plain = Fit(false, out int a); var over = Fit(true, out int c);
        var found = c > a ? over : plain;
        if (stated != null)
        {
            float On(int m, string piece) { var own = parts[m].Select(v => Place(v.X, c > a ? 1 - v.Y : v.Y)).ToHashSet(); return own.Count(pieces[piece].Contains) / (float)Math.Max(1, own.Count); }
            foreach (var m in found.Keys.Where(m => !Numbered(stated[m]) && !(pieces.ContainsKey(stated[m]) && found[m] != stated[m] && (wears[found[m]] == null || wears[found[m]] != wears[stated[m]]) && On(m, stated[m]) < 0.25f && On(m, found[m]) > 0.5f)).ToList()) found.Remove(m);
            // a part whose name went to another has a wrong one too, though its own piece isn't told apart so clearly
            // (teeth, whose places the merger changed): the one name left over without a picture is its
            if (picture != null && parts.Keys.Where(m => !Numbered(stated[m]) && !found.ContainsKey(m) && pieces.ContainsKey(stated[m]) && found.ContainsValue(stated[m]) && On(m, stated[m]) < 0.25f).ToList() is [var lone]
                && pieces.Keys.Where(n => wears[n] == null && !found.ContainsValue(n) && !stated.Any(s => parts.ContainsKey(s.Key) && !found.ContainsKey(s.Key) && s.Value == n)).ToList() is [var free]) found[lone] = free;
            // the looser ways below are for parts nothing is known of
            parts = parts.Where(p => found.ContainsKey(p.Key) || Numbered(stated[p.Key])).ToDictionary(p => p.Key, p => p.Value); if (parts.Count == 0) return found;
        }
        if (found.Count > 0) { Faint(found, pieces, wears, parts, c > a); if (tiles != null) SideBySide(found, pieces, parts, c > a, tiles, next); }
        // one part left, and one material whose picture isn't there: it is that one (teeth, whose picture all characters share)
        if (picture != null && found.Count > 0 && parts.Keys.Where(m => !found.ContainsKey(m)).ToList() is [var left] && pieces.Keys.Where(n => wears[n] == null && !found.ContainsValue(n)).ToList() is [var last]) found[left] = last;
        return found;
    }

    /// A material's name without what tells a torn or see-through version of the same clothes from it ("InnerBreak00_trs01" and
    /// "Inner00"): their pictures are laid out alike, and either is better than none.
    static string Whole(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"(?<=[a-z0-9])(Break|Broken|Damage)|_trs\d*|\d+$|(?<=\d)\d*(?=_trs)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).TrimEnd('_', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9');

    /// A part of a material that holds several pictures side by side: the <paramref name="K"/>th of <paramref name="Of"/>, and the
    /// number its own material gets in the names (<see cref="PieceNames"/>); the first keeps the material's.
    public readonly record struct Tile(int Material, int Of, int K, int Named);

    /// Places a hair's breadth off (rounded otherwise in the piece's file) or in a repeat of the picture count too: enough for a
    /// part most of which is in no piece, when the best has ten times as much of it as any other picture.
    static void Faint(Dictionary<int, string> found, Dictionary<string, HashSet<(int, int)>> pieces, Dictionary<string, string?> wears, IReadOnlyDictionary<int, List<Vector2>> parts, bool turned)
    {
        var left = parts.Where(p => !found.ContainsKey(p.Key)).ToList(); if (left.Count == 0) return;
        var near = pieces.ToDictionary(p => p.Key, p => Near(p.Value), StringComparer.Ordinal);
        foreach (var (m, uv) in left)
        {
            var own = uv.Select(v => Wrap(Place(v.X, turned ? 1 - v.Y : v.Y))).ToHashSet();
            var order = near.Select(p => (p.Key, Same: own.Count(p.Value.Contains))).OrderByDescending(p => p.Same).ThenBy(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
            var (name, same) = order[0]; if (same < 20 || same < own.Count * 0.1f || wears[name] == null) continue;
            if (order.Skip(1).Where(p => wears[p.Key] != wears[name] && !p.Key.StartsWith(name + "_", StringComparison.Ordinal)).All(p => p.Same * 10 <= same)) found[m] = name;
        }
    }

    /// A merger of parts lays their pictures side by side in one, which the rip may lack: stretched back, each tile's places are
    /// a piece's own (Kilik's trousers and the cloth behind them).
    static void SideBySide(Dictionary<int, string> found, Dictionary<string, HashSet<(int, int)>> pieces, IReadOnlyDictionary<int, List<Vector2>> parts, bool turned, List<Tile> tiles, int next)
    {
        Dictionary<string, HashSet<(int, int)>>? near = null;
        foreach (var (m, uv) in parts.OrderBy(p => p.Key))
        {
            if (found.ContainsKey(m) || uv.Count < 64 || uv.Any(v => v.X is < -0.001f or > 1.001f)) continue;
            near ??= pieces.ToDictionary(p => p.Key, p => Near(p.Value), StringComparer.Ordinal);
            for (int of = 2; of <= 4; of++)
            {
                var names = Enumerable.Range(0, of).Select(k =>
                {
                    var own = uv.Where(v => TileOf(v.X, of) == k).Select(v => Wrap(Place(v.X * of - k, turned ? 1 - v.Y : v.Y))).ToHashSet(); if (own.Count < 32) return null;
                    var order = near.Select(p => (p.Key, Same: own.Count(p.Value.Contains))).OrderByDescending(p => p.Same).ThenBy(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal).Take(2).ToList();
                    return order[0].Same >= own.Count * 0.7f && (order.Count < 2 || order[1].Same * 2 <= order[0].Same) ? order[0].Key : null;
                }).ToList();
                if (names.Contains(null)) continue;
                for (int k = 0; k < of; k++) { int at = k == 0 ? m : next++; found[at] = names[k]!; tiles.Add(new(m, of, k, at)); }
                break;
            }
        }
    }

    static int TileOf(float u, int of) => Math.Clamp((int)(u * of), 0, of - 1);
    static (int, int) Wrap((int U, int V) p) => (p.U & 2047, p.V & 2047);
    static HashSet<(int, int)> Near(HashSet<(int U, int V)> places) { var res = new HashSet<(int, int)>(places.Count * 9); foreach (var (u, v) in places) for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) res.Add(Wrap((u + x, v + y))); return res; }

    /// Gives every tile a part of its own, its picture stretched back over it.
    public static void Untile(SourceModel src, IReadOnlyList<Tile> tiles)
    {
        foreach (var of in tiles.GroupBy(t => t.Material))
            foreach (var m in src.Meshes.Where(m => m.Material == of.Key && m.Uv0.Length == m.VertexCount).ToList())
            {
                int n = of.First().Of, at = src.Meshes.IndexOf(m); var parts = new List<MeshData>();
                var byTile = Enumerable.Range(0, m.TriangleCount).GroupBy(t => TileOf((m.Uv0[m.Indices[3 * t]].X + m.Uv0[m.Indices[3 * t + 1]].X + m.Uv0[m.Indices[3 * t + 2]].X) / 3, n)).ToDictionary(g => g.Key, g => g.ToList());
                foreach (var tile in of)
                {
                    if (!byTile.TryGetValue(tile.K, out var tris)) continue;
                    var verts = tris.SelectMany(t => new[] { (int)m.Indices[3 * t], (int)m.Indices[3 * t + 1], (int)m.Indices[3 * t + 2] }).Distinct().Order().ToArray();
                    var now = verts.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => (uint)x.i);
                    var part = Mesh.MeshReducer.Subset(m, verts, [.. tris.SelectMany(t => new[] { now[(int)m.Indices[3 * t]], now[(int)m.Indices[3 * t + 1]], now[(int)m.Indices[3 * t + 2]] })]);
                    part.Name = tile.K == 0 ? m.Name : $"{m.Name}_{tile.K + 1}"; part.Material = tile.Named;
                    for (int v = 0; v < part.VertexCount; v++) part.Uv0[v].X = part.Uv0[v].X * n - tile.K;
                    parts.Add(part);
                }
                src.Meshes.RemoveAt(at); src.Meshes.InsertRange(at, parts);
            }
    }

    /// A name a converter made up: it says nothing about the material.
    public static bool Numbered(string material) => System.Text.RegularExpressions.Regex.IsMatch(material, @"^(dummy_)?mat(erial)?[_ .]?\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static (int, int) Place(float u, float v) => ((int)MathF.Round(u * 2048), (int)MathF.Round(v * 2048));

    /// The texture coordinates each named material of a .psk uses.
    static Dictionary<string, HashSet<(int, int)>>? PskPlaces(string file)
    {
        try
        {
            var b = File.ReadAllBytes(file);
            var names = new List<string>(); var points = new List<(int Mat, (int, int) At)>();
            for (int p = 0; p + 32 <= b.Length;)
            {
                string id = Encoding.ASCII.GetString(b, p, 8);
                int size = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p + 24)), count = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p + 28));
                p += 32;
                if (size < 0 || count < 0 || (long)size * count > b.Length - p) return null;
                if (id == "VTXW0000" && size >= 13)
                    for (int i = 0, q = p; i < count; i++, q += size)
                        points.Add((b[q + 12], Place(BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(q + 4)), BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(q + 8)))));
                else if (id == "MATT0000" && size >= 64)
                    for (int i = 0; i < count; i++) names.Add(Encoding.Latin1.GetString(b, p + i * size, 64).Split('\0')[0]);
                p += size * count;
            }
            return points.Where(x => x.Mat < names.Count).GroupBy(x => names[x.Mat], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(x => x.At).ToHashSet(), StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
