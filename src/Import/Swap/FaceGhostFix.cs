using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Import.Swap;

/// The parts of the face ghosting fix (Handoff/updates/face-ghosting/FINDINGS.md). Each makes one group of the
/// player's head settings read the way a swapped NPC head (Zelda on Link) has them.
[Flags]
public enum FaceGhostParts
{
    None = 0,
    /// (A) screen-space skin scattering off: ns_sanda_sss_scatter_distance 0.03 -> 0.
    SkinScatter = 1,
    /// (B) gsys_priority_hint "player" -> "npc" on the head's materials.
    PlayerHint = 2,
    /// (C) the eye layers as Zelda's: cornea translucent without depth write, eye shadow out of the "seal" pass,
    /// eyelid soft-edge fade 0.01 -> 0.002.
    EyeLayers = 4,
    /// (E) the soft-edge eyelid layer (Mt_Face_SoftEdge) hidden: removes a visible eyelid rim.
    SoftEdgeLayer = 8,
    /// The best guess (the research's "D"): everything that differs from the Zelda head, no visible layer hidden.
    Default = SkinScatter | PlayerHint | EyeLayers,
    All = Default | SoftEdgeLayer,
}

/// One value the fix changes in a model file.
public sealed record FaceGhostChange(FaceGhostParts Part, string Material, string Setting, string From, string To, int Offset, int Length)
{
    public override string ToString() => $"{Material}: {Setting} {From} -> {To}";
}

/// The fix worked out on one model file. <see cref="Recognised"/> false: the file has none of the player's face
/// settings (a model already swapped or imported), so nothing was changed.
public sealed record FaceGhostEdit(byte[] Plain, IReadOnlyList<FaceGhostChange> Changes, IReadOnlyList<string> Notes, bool Recognised);

/// What applying or removing the fix did in a mod.
public sealed class FaceGhostResult
{
    public readonly List<ModWrite> Written = [];
    public readonly List<string> Said = [];
    public readonly List<string> Refused = [];
    public readonly List<FaceGhostChange> Changes = [];
}

/// "Reduce face ghosting with DLSS": a best guess, not confirmed in game. With DLSS on, a blur trail follows adult
/// Link's face; it goes with DLSS off and when another body (Zelda) is swapped onto Link. This makes the player's
/// head materials read like a swapped NPC head's, IN PLACE: string settings are pointed at strings already in the
/// file, numbers are overwritten where they sit, the visible flag is a bit in the material. The unpacked size never
/// changes and every mesh, bone and other material stays byte-identical (checked after each edit by reloading the
/// result). Written into the user's chosen mod from the user's own game dump (never shipped), recorded under
/// &lt;mod&gt;/.backups/face-ghost-fix so Remove puts back exactly what the mod had (the game's file, or its own copy).
public static class FaceGhostFix
{
    public const string Title = "Reduce face ghosting with DLSS";
    public const string Explain = "A best guess at the blur trail around Link's face with DLSS on: his head is set up like a swapped character's head (Zelda on Link has no trail). Link's skin lighting becomes slightly harder; his eyes shine slightly differently. It may not remove the trail for everyone. If it makes no difference, remove it.";

    public const string AdultModel = "Model/Player_Adult.Player_Adult.bfres.zs";
    public const string ChildModel = "Model/Player_Child.Player_Child.bfres.zs";
    /// The child Link of the opening (same head settings as the child model).
    public const string ChildOpeningModel = "Model/Player_Child_Op.Player_Child_Op.bfres.zs";

    const string StoreFolder = "face-ghost-fix";
    const int MaterialSize = 176;

    // ------------------------------------------------------------------ parts, in plain words

    public static string Words(FaceGhostParts p) => p switch
    {
        FaceGhostParts.SkinScatter => "skin scattering off",
        FaceGhostParts.PlayerHint => "player render hint as an NPC's",
        FaceGhostParts.EyeLayers => "eye layers as Zelda's",
        FaceGhostParts.SoftEdgeLayer => "soft-edge eyelid layer hidden (changes his eyelid rims)",
        _ => string.Join(", ", Each(p).Select(Words)),
    };

    public static IEnumerable<FaceGhostParts> Each(FaceGhostParts p)
    {
        foreach (var one in new[] { FaceGhostParts.SkinScatter, FaceGhostParts.PlayerHint, FaceGhostParts.EyeLayers, FaceGhostParts.SoftEdgeLayer })
            if ((p & one) != 0) yield return one;
    }

    /// "scatter,hint,eyes,softedge" (also "default", "all"); throws on a word it doesn't know.
    public static FaceGhostParts Parse(string csv)
    {
        var res = FaceGhostParts.None;
        foreach (var w in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            res |= w.ToLowerInvariant() switch
            {
                "scatter" or "sss" or "a" => FaceGhostParts.SkinScatter,
                "hint" or "b" => FaceGhostParts.PlayerHint,
                "eyes" or "c" => FaceGhostParts.EyeLayers,
                "softedge" or "e" => FaceGhostParts.SoftEdgeLayer,
                "default" or "d" => FaceGhostParts.Default,
                "all" => FaceGhostParts.All,
                _ => throw new ArgumentException($"“{w}” is not a part (scatter, hint, eyes, softedge)."),
            };
        return res;
    }

    public static string Csv(FaceGhostParts p) => string.Join(",", Each(p).Select(x => x switch
    {
        FaceGhostParts.SkinScatter => "scatter", FaceGhostParts.PlayerHint => "hint", FaceGhostParts.EyeLayers => "eyes", _ => "softedge",
    }));

    // ------------------------------------------------------------------ the rules

    /// The head's materials (B applies to these only; the child model's body also says "player").
    static bool IsHead(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"^Mt_(Angin_Acs.*|Eye.*|Face.*|Hairs?|Skin)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static bool IsCornea(string name) => name.Equals("Mt_Eye_Outer", StringComparison.OrdinalIgnoreCase);
    static bool IsEyeShadow(string name) => name.StartsWith("Mt_EyeShadow", StringComparison.OrdinalIgnoreCase);
    static bool IsSoftEdgeLid(string name) => name.Equals("Mt_Face_SoftEdge", StringComparison.OrdinalIgnoreCase);

    abstract record Op(FaceGhostParts Part, int Material, string Setting, string From, string To);
    sealed record StringOp(FaceGhostParts Part, int Material, string Setting, string From, string To) : Op(Part, Material, Setting, From, To);
    sealed record FloatOp(FaceGhostParts Part, int Material, string Setting, float FromValue, float ToValue) : Op(Part, Material, Setting, F(FromValue), F(ToValue));
    sealed record VisibleOp(FaceGhostParts Part, int Material) : Op(Part, Material, "visible", "on", "off");

    static string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// Every change the rules would make on this model (all parts): only values that are still the player's.
    static List<Op> Rules(Model mdl)
    {
        var ops = new List<Op>();
        for (int i = 0; i < mdl.Materials.Count; i++)
        {
            var m = mdl.Materials[i];
            string n = m.Name ?? "";
            if (Param(m, "ns_sanda_sss_scatter_distance") is { } sss && sss > 0) ops.Add(new FloatOp(FaceGhostParts.SkinScatter, i, "ns_sanda_sss_scatter_distance", sss, 0f));
            if (IsHead(n) && Str(m, "gsys_priority_hint") == "player") ops.Add(new StringOp(FaceGhostParts.PlayerHint, i, "gsys_priority_hint", "player", "npc"));
            if (IsCornea(n))
            {
                if (Str(m, "gsys_render_state_mode") == "custom") ops.Add(new StringOp(FaceGhostParts.EyeLayers, i, "gsys_render_state_mode", "custom", "translucent"));
                if (Str(m, "gsys_depth_test_write") == "true") ops.Add(new StringOp(FaceGhostParts.EyeLayers, i, "gsys_depth_test_write", "true", "false"));
            }
            if (IsEyeShadow(n))
            {
                if (Str(m, "gsys_pass") == "seal") ops.Add(new StringOp(FaceGhostParts.EyeLayers, i, "gsys_pass", "seal", "no_setting"));
                if (Str(m, "gsys_color_blend_alpha_dst_func") == "zero") ops.Add(new StringOp(FaceGhostParts.EyeLayers, i, "gsys_color_blend_alpha_dst_func", "zero", "one"));
            }
            if (IsSoftEdgeLid(n))
            {
                if (Param(m, "p_softedge_blend_dist") is { } d && Math.Abs(d - 0.01f) < 1e-6f) ops.Add(new FloatOp(FaceGhostParts.EyeLayers, i, "p_softedge_blend_dist", d, 0.002f));
                if (m.Flags.HasFlag(MaterialFlags.Visible)) ops.Add(new VisibleOp(FaceGhostParts.SoftEdgeLayer, i));
            }
        }
        return ops;
    }

    static string? Str(Material m, string name)
    {
        var ri = (m.RenderInfos ?? []).FirstOrDefault(r => r.Name == name && r.Type == RenderInfoType.String);
        if (ri == null) return null;
        try { var v = ri.GetValueStrings(); return v is { Length: 1 } ? v[0] : null; } catch { return null; }
    }

    static float? Param(Material m, string name)
    {
        var p = (m.ShaderParams ?? []).FirstOrDefault(x => x.Name == name);
        var d = m.ShaderParamData;
        if (p == null || d == null || p.Type != ShaderParamType.Float || p.DataOffset + 4 > d.Length) return null;
        return BitConverter.ToSingle(d, p.DataOffset);
    }

    // ------------------------------------------------------------------ the edit on one file

    /// Works the fix out on one unpacked model file and checks the result. Never throws for a model it doesn't
    /// recognise: <see cref="FaceGhostEdit.Recognised"/> is false and the bytes are the input's.
    public static FaceGhostEdit Edit(byte[] plain, FaceGhostParts parts)
    {
        var res = ResLoader.Load(plain);
        if (res.Models.Count == 0) return new FaceGhostEdit(plain, [], ["The file holds no model."], false);
        var mdl = res.Models[0];
        var all = Rules(mdl);
        if (all.Count == 0) return new FaceGhostEdit(plain, [], ["This model doesn't have the player's face settings (it may be a swapped or imported model), so nothing was changed."], false);

        var img = new BfresImage(plain);
        var pool = img.StringPool();
        int fmdl = img.Ptr(0x28), mats = img.Ptr(fmdl + 56);
        if (img.U16(fmdl + 108) != mdl.Materials.Count) throw new InvalidDataException($"The model's material table holds {img.U16(fmdl + 108)} materials, the reader {mdl.Materials.Count}.");
        var b = plain.ToArray();
        var changes = new List<FaceGhostChange>();
        var notes = new List<string>();
        foreach (var op in all.Where(o => (o.Part & parts) != 0))
        {
            var m = mdl.Materials[op.Material];
            int at = mats + op.Material * MaterialSize;
            switch (op)
            {
                case StringOp s:
                {
                    var strs = new List<(string Name, string Value)>();
                    foreach (var ri in m.RenderInfos) if (ri.Type == RenderInfoType.String) foreach (var v in ri.GetValueStrings()) strs.Add((ri.Name, v));
                    int j = strs.FindIndex(x => x.Name == s.Setting);
                    int slot = img.Ptr(at + 64) + j * 8;
                    if (j < 0 || !img.Pointers.ContainsKey(slot) || img.InlineString(img.U64(slot)) != s.From)
                        throw new InvalidDataException($"{m.Name}.{s.Setting}: the file's layout isn't the one this fix knows.");
                    if (!pool.TryGetValue(s.To, out int to)) { notes.Add($"{m.Name}: {s.Setting} left as “{s.From}” (this file has no “{s.To}” to point at)."); continue; }
                    BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(slot), (ulong)to);
                    changes.Add(new FaceGhostChange(s.Part, m.Name, s.Setting, s.From, s.To, slot, 8));
                    break;
                }
                case FloatOp f:
                {
                    int block = ParamBlock(img, plain, mdl, op.Material, at);
                    var p = m.ShaderParams.First(x => x.Name == f.Setting);
                    int pos = block + p.DataOffset;
                    if (BitConverter.ToSingle(plain, pos) != f.FromValue) throw new InvalidDataException($"{m.Name}.{f.Setting}: the value isn't where this fix expects it.");
                    BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(pos), f.ToValue);
                    changes.Add(new FaceGhostChange(f.Part, m.Name, f.Setting, f.From, f.To, pos, 4));
                    break;
                }
                case VisibleOp:
                {
                    uint flags = img.U32(at + 4);
                    if ((flags & 1) == 0) throw new InvalidDataException($"{m.Name}: the visible flag isn't where this fix expects it.");
                    BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at + 4), flags & ~1u);
                    changes.Add(new FaceGhostChange(op.Part, m.Name, "visible", "on", "off", at + 4, 4));
                    break;
                }
            }
        }
        if (changes.Count > 0) Verify(plain, b, changes, parts);
        return new FaceGhostEdit(changes.Count > 0 ? b : plain, changes, notes, true);
    }

    /// Where a material's shader parameter block sits: the target of one of the material's own pointers whose bytes
    /// are the block (else the one copy in the file, else the first copy in the material's range).
    static int ParamBlock(BfresImage img, byte[] plain, Model mdl, int mi, int at)
    {
        var data = mdl.Materials[mi].ShaderParamData ?? throw new InvalidDataException("The material has no parameter block.");
        bool Is(int o) => o > 0 && o + data.Length <= plain.Length && plain.AsSpan(o, data.Length).SequenceEqual(data);
        for (int f = 0; f < MaterialSize; f += 8)
            if (img.Pointers.ContainsKey(at + f) && Is(img.Ptr(at + f))) return img.Ptr(at + f);
        int found = -1, count = 0;
        for (int o = 0; o + data.Length <= img.CpuEnd; o++) if (Is(o) && count++ == 0) found = o;
        if (count == 1) return found;
        int lo = img.Ptr(at + 64), hi = mi + 1 < mdl.Materials.Count ? img.Ptr(at + MaterialSize + 64) : img.CpuEnd;
        for (int o = lo; o + data.Length <= hi; o++) if (Is(o)) return o;
        throw new InvalidDataException($"{mdl.Materials[mi].Name}: its parameter block couldn't be found.");
    }

    /// The edited file reloads, has the same size, differs from the original only inside the planned changes, and
    /// each changed value reads back as its new value.
    static void Verify(byte[] before, byte[] after, List<FaceGhostChange> changes, FaceGhostParts parts)
    {
        if (before.Length != after.Length) throw new InvalidDataException("The edit changed the file's size.");
        var spans = changes.Select(c => (c.Offset, End: c.Offset + c.Length)).ToList();
        for (int i = 0; i < before.Length; i++)
            if (before[i] != after[i] && !spans.Any(s => i >= s.Offset && i < s.End)) throw new InvalidDataException($"The edit changed byte 0x{i:X}, outside the fix.");
        var mdl = ResLoader.Load(after).Models[0];
        foreach (var c in changes)
        {
            var m = mdl.Materials.First(x => x.Name == c.Material);
            string? now = c.Setting == "visible" ? (m.Flags.HasFlag(MaterialFlags.Visible) ? "on" : "off")
                : Param(m, c.Setting) is { } v ? F(v) : Str(m, c.Setting);
            if (now != c.To) throw new InvalidDataException($"{c.Material}.{c.Setting} reads “{now}” after the edit, not “{c.To}”.");
        }
        // nothing else the rules look at moved: the same rules on the result find only what wasn't asked for
        var left = Rules(mdl).Where(o => (o.Part & parts) != 0).Select(o => (mdl.Materials[o.Material].Name, o.Setting)).ToHashSet();
        foreach (var c in changes) if (left.Contains((c.Material, c.Setting))) throw new InvalidDataException($"{c.Material}.{c.Setting} still reads as the player's after the edit.");
    }

    // ------------------------------------------------------------------ descriptions (tests, checks)

    /// Every material as text, by name: flags, render infos, shader options, samplers, textures, parameter values.
    public static Dictionary<string, List<string>> DescribeMaterials(byte[] plain)
    {
        var mdl = ResLoader.Load(plain).Models[0];
        var res = new Dictionary<string, List<string>>();
        foreach (var m in mdl.Materials)
        {
            var l = new List<string> { "flags " + m.Flags };
            foreach (var ri in m.RenderInfos ?? [])
                l.Add($"ri {ri.Name} = " + (ri.Type == RenderInfoType.String ? string.Join("|", ri.GetValueStrings()) : ri.Type == RenderInfoType.Int32 ? string.Join("|", ri.GetValueInt32s()) : string.Join("|", ri.GetValueSingles())));
            if (m.ShaderAssign is { } sa)
            {
                for (int q = 0; q < sa.ShaderOptions.Count; q++) l.Add($"opt {sa.ShaderOptionDict.GetKey(q)} = {sa.ShaderOptions[q]}");
                for (int q = 0; q < sa.SamplerAssigns.Count; q++) l.Add($"samp {sa.SamplerAssignDict.GetKey(q)} = {sa.SamplerAssigns[q]}");
            }
            foreach (var t in m.TextureRefs ?? []) l.Add("tex " + t);
            var d = m.ShaderParamData ?? [];
            foreach (var p in (m.ShaderParams ?? []).OrderBy(p => p.DataOffset))
                l.Add($"par {p.Name} = {(p.DataOffset + 4 <= d.Length ? F(BitConverter.ToSingle(d, p.DataOffset)) : "-")}");
            res[m.Name] = l;
        }
        return res;
    }

    /// Every shape and bone as text (what the fix must never change).
    public static string DescribeBody(byte[] plain)
    {
        var mdl = ResLoader.Load(plain).Models[0];
        var sb = new System.Text.StringBuilder();
        foreach (var s in mdl.Shapes) sb.AppendLine($"{s.Name} mat={s.MaterialIndex} vb={s.VertexBufferIndex} skin={s.VertexSkinCount} meshes={s.Meshes.Count} bone={s.BoneIndex}");
        foreach (var bn in mdl.Skeleton.Bones) sb.AppendLine($"{bn.Name} {bn.ParentIndex} {bn.Position} {bn.Rotation} {bn.Scale} {bn.Flags}");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ in a mod

    /// The model files the player is drawn with in the mod: the swapped-in body's own model when the mod holds a
    /// player swap, else Link's (adult; child: the child model and the opening's child Link).
    public static List<string> FilesFor(Studio studio, string modRoot, bool child)
    {
        string player = child ? "Player_Child" : "Player_Adult";
        if (SwapFacts.Player(studio, modRoot, player) is { } swap) return [swap.NewModel];
        return child ? [ChildModel, ChildOpeningModel] : [AdultModel];
    }

    public sealed class Entry
    {
        public string RomfsPath { get; set; } = "";
        public string Parts { get; set; } = "";
        /// The mod had its own copy before the fix: kept at <see cref="Before"/> (relative to the store).
        public bool HadOwn { get; set; }
        public string? Before { get; set; }
        /// SHA-256 of the file the fix wrote (Remove leaves a file that changed since alone).
        public string Written { get; set; } = "";
    }

    public sealed class Record
    {
        public List<Entry> Files { get; set; } = [];
    }

    static string Store(string modRoot) => Path.Combine(modRoot, Backups.FolderName, StoreFolder);
    static string RecordFile(string modRoot) => Path.Combine(Store(modRoot), "record.json");

    /// What the fix has written into the mod (null: nothing).
    public static Record? Read(string modRoot)
    {
        string f = RecordFile(modRoot);
        if (!File.Exists(f)) return null;
        var r = JsonSerializer.Deserialize<Record>(File.ReadAllText(f));
        return r is { Files.Count: > 0 } ? r : null;
    }

    static void Save(string modRoot, Record r)
    {
        string f = RecordFile(modRoot);
        if (r.Files.Count == 0) { if (File.Exists(f)) File.Delete(f); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
    }

    static byte[] Unpack(Studio studio, byte[] raw, string rel) => Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, rel) : raw;

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    /// Applies <paramref name="parts"/> to the player's model files in the session's mod. A file the fix already
    /// wrote is worked out again from what it had before (so changing the parts never stacks); a file the mod has
    /// changed since is taken as the new starting point.
    public static FaceGhostResult Apply(Studio studio, ModWriteSession session, bool child, FaceGhostParts parts)
    {
        var mod = session.Mod ?? throw new InvalidOperationException("The face ghosting fix writes into one mod.");
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game's string table couldn't be read: is the game dump set in Settings?");
        var res = new FaceGhostResult();
        if (parts == FaceGhostParts.None) { res.Said.Add("No part was chosen, so nothing was changed."); return res; }
        var rec = Read(mod.Root) ?? new Record();
        foreach (var rel in FilesFor(studio, mod.Root, child))
        {
            string file = mod.FileFor(rel);
            byte[]? current = File.Exists(file) ? File.ReadAllBytes(file) : null;
            var entry = rec.Files.FirstOrDefault(e => e.RomfsPath.Equals(rel, StringComparison.OrdinalIgnoreCase));
            if (entry != null && (current == null || Sha(current) != entry.Written)) { rec.Files.Remove(entry); entry = null; }   // changed since: start over from it
            byte[]? startRaw = entry == null ? current : entry.HadOwn ? File.ReadAllBytes(Path.Combine(Store(mod.Root), entry.Before!)) : null;
            byte[]? plain = startRaw != null ? Unpack(studio, startRaw, rel) : ModdedRomfs.ReadGame(studio, rel)?.Plain;
            if (plain == null) { res.Refused.Add($"{rel}: not in the game dump or the mod."); continue; }
            var edit = Edit(plain, parts);
            res.Said.AddRange(edit.Notes.Select(n => $"{Path.GetFileName(rel)}: {n}"));
            if (!edit.Recognised)
            {
                if (entry == null) res.Refused.Add($"{Path.GetFileName(rel)}: {edit.Notes.FirstOrDefault()}");
                continue;
            }
            if (entry != null && entry.Parts == Csv(parts)) { res.Said.Add($"{Path.GetFileName(rel)}: already has the fix ({Words(parts)}); nothing more to change."); continue; }
            if (edit.Changes.Count == 0 && entry != null)
            {
                // the new parts change nothing here: the file goes back to what the mod had before the fix
                var back = entry.HadOwn ? session.WriteRaw(rel, File.ReadAllBytes(Path.Combine(Store(mod.Root), entry.Before!))) : session.Remove(rel);
                if (back != null) res.Written.Add(back);
                rec.Files.Remove(entry);
                res.Said.Add($"{Path.GetFileName(rel)}: {Words(parts)} changes nothing here, so the file is back to what the mod had.");
                continue;
            }
            if (edit.Changes.Count == 0 && entry == null) { res.Said.Add($"{Path.GetFileName(rel)}: already reads like an NPC head for {Words(parts)}; nothing to change."); continue; }

            if (entry == null)
            {
                entry = new Entry { RomfsPath = rel, HadOwn = current != null };
                if (current != null)
                {
                    entry.Before = Path.Combine("before", rel.Replace('/', Path.DirectorySeparatorChar));
                    string keep = Path.Combine(Store(mod.Root), entry.Before);
                    Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
                    File.WriteAllBytes(keep, current);
                }
                rec.Files.Add(entry);
            }
            var w = session.Write(rel, edit.Plain);
            byte[] written = File.ReadAllBytes(w.File);
            if (!Unpack(studio, written, rel).AsSpan().SequenceEqual(edit.Plain)) throw new InvalidDataException($"{rel}: the packed file doesn't unpack to the edited model.");
            entry.Parts = Csv(parts);
            entry.Written = Sha(written);
            res.Written.Add(w);
            res.Changes.AddRange(edit.Changes);
            res.Said.Add($"{Path.GetFileName(rel)}: {edit.Changes.Count} setting(s) changed ({Words(parts)}).");
        }
        Save(mod.Root, rec);
        return res;
    }

    /// Takes the fix out of the session's mod: each file it wrote goes back to exactly what the mod had before (its
    /// own copy, or none, so the game's is used). A file the mod changed since the fix is left as it is.
    public static FaceGhostResult Remove(Studio studio, ModWriteSession session)
    {
        var mod = session.Mod ?? throw new InvalidOperationException("The face ghosting fix writes into one mod.");
        var res = new FaceGhostResult();
        var rec = Read(mod.Root);
        if (rec == null) { res.Said.Add($"“{mod.Name}” doesn't have the face ghosting fix."); return res; }
        foreach (var e in rec.Files.ToList())
        {
            string file = mod.FileFor(e.RomfsPath);
            if (!File.Exists(file) || Sha(File.ReadAllBytes(file)) != e.Written)
                res.Said.Add($"{Path.GetFileName(e.RomfsPath)}: changed since the fix was applied, so it was left as it is.");
            else if (e.HadOwn)
            {
                res.Written.Add(session.WriteRaw(e.RomfsPath, File.ReadAllBytes(Path.Combine(Store(mod.Root), e.Before!))));
                res.Said.Add($"{Path.GetFileName(e.RomfsPath)}: back to the mod's own copy.");
            }
            else
            {
                if (session.Remove(e.RomfsPath) is { } w) res.Written.Add(w);
                res.Said.Add($"{Path.GetFileName(e.RomfsPath)}: removed from the mod (the game's own is used again).");
            }
            rec.Files.Remove(e);
            if (e.Before != null) try { File.Delete(Path.Combine(Store(mod.Root), e.Before)); } catch (IOException) { }
        }
        Save(mod.Root, rec);
        return res;
    }

    /// The fix, child and adult both, in one sentence for the status line.
    public static string Summary(FaceGhostResult r, string modName) =>
        r.Refused.Count > 0 && r.Written.Count == 0 ? $"“{modName}”: {r.Refused[0]}"
        : r.Written.Count == 0 ? $"“{modName}”: {r.Said.LastOrDefault() ?? "nothing to change."}"
        : $"“{modName}”: {string.Join(" ", r.Said)}";
}
