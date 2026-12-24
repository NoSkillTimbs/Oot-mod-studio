using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Textures;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Import.Swap;

/// Colours of the game's own characters: eyes, hair, skin and outfit parts. Eyes are shader parameters,
/// hair is pictures and parameters, skin and clothes are pictures. A change never touches a game texture: the model is
/// pointed at copies named after it. Imports and models that can't be traced to a game model are refused.
public static partial class ModelColours
{
    public const string FileName = ".colours.json", Eyes = "eyes", Hair = "hair", Skin = "skin";

    // ------------------------------------------------------------------ the choice

    /// What the user picked: a shift per group, the skin tone, and a shift per outfit part (by its plain name).
    public sealed class Choice
    {
        public Shift Eyes { get; set; } = Shift.None;
        public Shift Hair { get; set; } = Shift.None;
        public Shift Skin { get; set; } = Shift.None;
        public int Tone { get; set; }
        public Dictionary<string, Shift> Parts { get; set; } = new(StringComparer.Ordinal);

        public bool IsNeutral => Eyes.IsNone && Hair.IsNone && Skin.IsNone && Tone == 0 && Parts.Values.All(s => s.IsNone);
        public Choice Copy() => new() { Eyes = Eyes, Hair = Hair, Skin = Skin, Tone = Tone, Parts = new(Parts, StringComparer.Ordinal) };
        /// The shift of a group or part key (skin: its hue, saturation, brightness; the tone is apart).
        public Shift Of(string key) => key == ModelColours.Eyes ? Eyes : key == ModelColours.Hair ? Hair : key == ModelColours.Skin ? Skin : Parts.GetValueOrDefault(key, Shift.None);
        public void Set(string key, Shift s)
        {
            s = s.Clamped();
            if (key == ModelColours.Eyes) Eyes = s; else if (key == ModelColours.Hair) Hair = s; else if (key == ModelColours.Skin) Skin = s;
            else if (s.IsNone) Parts.Remove(key); else Parts[key] = s;
        }
        public bool Same(Choice o) => Eyes == o.Eyes && Hair == o.Hair && Skin == o.Skin && Tone == o.Tone
            && Parts.Keys.Concat(o.Parts.Keys).All(k => Parts.GetValueOrDefault(k, Shift.None) == o.Parts.GetValueOrDefault(k, Shift.None));
    }

    // ------------------------------------------------------------------ what a model has

    public enum Kind { None, Eye, Hair, Brow, Skin, Part }

    public sealed record Surface(int Material, string Name, Kind Kind, string? Texture, string? Part);

    static readonly Regex PartSuffix = new(@"(_AlphaMask|_SoftEdge|_Far|_test|_\d+)+$");

    /// A material's outfit part in plain words ("Mt_Cloth_Velvet" is "Cloth Velvet", its alpha-masked twin with it).
    public static string PartName(string material) =>
        PartSuffix.Replace(material.StartsWith("Mt_", StringComparison.Ordinal) ? material[3..] : material, "").Replace('_', ' ');

    static Kind KindOf(PreviewMaterial m, bool skinShader)
    {
        string n = m.Name.ToLowerInvariant().Replace("_", "");
        bool Has(params string[] words) => words.Any(n.Contains);
        if (Has("eyelid")) return Kind.Skin;
        if (Has("brow", "lash")) return Kind.Brow;
        if (Has("hair", "beard", "mustache")) return Kind.Hair;
        if (Has("eyeshadow", "eyeouter", "cornea", "teeth", "mouth", "tongue")) return Kind.None;
        if (EyeLayers.IsEyeName(m.Name)) return Kind.Eye;
        if (skinShader || m.Textures.Values.Any(t => t.Contains("Skin_LUT", StringComparison.Ordinal)) || Has("face", "skin", "hand")) return Kind.Skin;
        return m.Albedo != null && m.ConstantAlbedo == null ? Kind.Part : Kind.None;
    }

    /// Each material of a model, sorted into the groups the sliders work on.
    public static List<Surface> Surfaces(byte[] plain, PreviewModel model)
    {
        var mats = ResLoader.Load(plain).Models[0].Materials;
        var list = new List<Surface>();
        for (int i = 0; i < mats.Count; i++)
        {
            var sa = mats[i].ShaderAssign;
            bool scatter = false;
            if (sa != null)
                for (int q = 0; q < sa.ShaderOptions.Count; q++)
                    if (sa.ShaderOptionDict.GetKey(q) == "ns_soft_diffuse_scatter_color_select" && sa.ShaderOptions[q] == "1500") scatter = true;
            var pm = model.Materials[i];
            var kind = KindOf(pm, scatter);
            list.Add(new(i, pm.Name, kind, pm.Albedo, kind == Kind.Part ? PartName(pm.Name) : null));
        }
        return list;
    }

    // ------------------------------------------------------------------ animations that drive a group

    static readonly string[] HairParams = ["ns_param_color0", "ns_param_color1", "ns_param_color2"];

    /// The groups (eyes, hair) whose colour a material animation of one of <paramref name="names"/> sets, with the
    /// animation's file: the game would put its own colour back, so these aren't offered.
    public static Dictionary<string, string> Driven(Studio studio, IEnumerable<string> names, IReadOnlyList<Surface> surfaces)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = names.Distinct().ToList();
        var kinds = surfaces.ToLookup(s => s.Name, s => s.Kind);
        foreach (var rel in studio.Vanilla?.Paths.Where(p => p.StartsWith("Model/", StringComparison.Ordinal) && p.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)) ?? [])
        {
            string file = rel["Model/".Length..^".anim.bfres.zs".Length];
            if (!list.Any(n => file == n || file.EndsWith("_" + n, StringComparison.Ordinal))) continue;
            if (ModdedRomfs.ReadGame(studio, rel)?.Plain is not { } b) continue;
            foreach (var p in AnimationArchive.Load(b).Material.Where(c => c.HasShaderParams).SelectMany(c => c.ShaderParams))
            {
                if (p.Param == EyeLayers.LookParam && kinds[p.Material].Contains(Kind.Eye)) res.TryAdd(Eyes, file);
                if (HairParams.Contains(p.Param) && kinds[p.Material].Any(k => k is Kind.Hair or Kind.Brow)) res.TryAdd(Hair, file);
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ is it a game model?

    /// A model the sliders may work on: its file (the key the choice is kept under), the game model it shows, its
    /// tunic copies, and whether a swap made it.
    public sealed record Native(string Path, string Source, string Target, IReadOnlyList<string> Copies, bool Swapped);

    /// Whether the model at <paramref name="path"/> (as <paramref name="modRoot"/> has it, null: the game's) comes from
    /// the game's files; null with the reason when it doesn't, or that can't be told.
    public static Native? Trace(Studio studio, string? modRoot, string path, out string why)
    {
        why = "";
        bool Own(string p) => modRoot != null && ModdedRomfs.Override(modRoot, p) != null;
        bool SameAsGame(string p) => !Own(p) || ModdedRomfs.ReadGame(studio, p)?.Plain is { } g && ModdedRomfs.Read(studio, p, modRoot)!.Plain.AsSpan().SequenceEqual(g);
        bool InGame(string p) => studio.Vanilla?.Exists(p) == true;

        var kept = modRoot == null ? null : Load(modRoot).GetValueOrDefault(path);
        var builds = modRoot == null ? [] : BuildRecords.ForMod(modRoot);
        var entry = builds.GetValueOrDefault(path);
        if (entry?.Build is { } b)
        {
            if (!SwapBuild.IsSwap(b) || SwapBuild.IsItem(b) || b.Source is not { } src) { why = "This model was made by an import, so its colours aren't changed here."; return null; }
            if (!InGame(src) || !SameAsGame(src)) { why = "The model swapped in here isn't the game's own, so its colours aren't changed."; return null; }
            var copies = entry.Files.Where(f => f != path && f.StartsWith("Model/", StringComparison.Ordinal) && f.Contains(".bfres", StringComparison.Ordinal) && Own(f)).ToList();
            return new(path, src, SwapBuild.TargetOf(path) ?? Fmdb(path), copies, true);
        }
        if (entry != null) { why = "This model was made by an import, so its colours aren't changed here."; return null; }
        if (InGame(path) && (SameAsGame(path) || kept?.Source == path)) return new(path, path, Fmdb(path), [], false);
        why = "This mod's model can't be traced to a game model, so its colours aren't changed.";
        return null;
    }

    /// "Model/A.B.bfres.zs" -> "B".
    static string Fmdb(string path) => System.IO.Path.GetFileName(path).Split('.')[1];

    // ------------------------------------------------------------------ the kept choices

    /// What a mod keeps for one coloured model.
    public sealed class Record
    {
        public string Source { get; set; } = "";
        public Choice Choice { get; set; } = new();
        /// "model file|material|slot" -> the texture the game's model names there.
        public Dictionary<string, string> Textures { get; set; } = new(StringComparer.Ordinal);
        /// "model file|material|parameter" -> the game's four numbers.
        public Dictionary<string, float[]> Params { get; set; } = new(StringComparer.Ordinal);
        /// The texture copies written for this model.
        public List<string> Copies { get; set; } = [];
        /// The mod had no file of this model before (a character without a swap): taken out again with the colours.
        public bool Added { get; set; }
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// The mod's kept colours (none without the file). A file that can't be read throws, so nothing is ever written
    /// over it: every other character's colours are in it too.
    public static Dictionary<string, Record> Load(string modRoot)
    {
        string f = System.IO.Path.Combine(modRoot, FileName);
        if (!File.Exists(f)) return [];
        try
        {
            if (JsonSerializer.Deserialize<Dictionary<string, Record>>(File.ReadAllText(f), Json) is { } all
                && all.Values.All(r => r is { Choice: not null, Textures: not null, Params: not null, Copies: not null })) return all;
            throw new JsonException("it holds no list of colours");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidDataException($"The colours file of this mod can't be read, so it was left as it is. Fix or delete {f} first. ({e.Message})", e);
        }
    }

    static void Save(string modRoot, string path, Record? record)
    {
        string f = System.IO.Path.Combine(modRoot, FileName);
        var all = Load(modRoot);
        if (record == null) all.Remove(path); else all[path] = record;
        if (all.Count == 0) { File.Delete(f); return; }
        Directory.CreateDirectory(modRoot);
        File.WriteAllText(f + ".tmp", JsonSerializer.Serialize(all, Json));
        File.Move(f + ".tmp", f, overwrite: true);
    }

    // ------------------------------------------------------------------ one model, read for painting

    /// A character's model with what painting it needs, read once: its groups, the game's pictures and parameters and
    /// the masks, so a slider only repaints.
    public sealed class Sheet
    {
        public required byte[] Plain { get; init; }
        public required PreviewModel Model { get; init; }
        public required List<Surface> Surfaces { get; init; }
        /// The game's texture at each material and slot (the model may already point at copies).
        public required Dictionary<(int Material, int Slot), string> Slots { get; init; }
        /// The game's colour parameters, by material and name.
        public required Dictionary<(int Material, string Param), Vector4> Params { get; init; }
        public required Dictionary<string, (DecodedTexture Picture, uint Format, int Mips)> Pictures { get; init; }
        public Dictionary<string, byte[]> HairWeights { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, byte[]> SkinWeights { get; } = new(StringComparer.Ordinal);
        public SkinColour OwnSkin { get; set; }
        /// The game model's name (Npc_Hylia_WU_Zelda_Adult), for the parts' plain names.
        public string Character { get; set; } = "";
        /// Groups left out because the game animates them (group -> animation file).
        public Dictionary<string, string> Driven { get; init; } = new(StringComparer.Ordinal);

        /// The group or part a surface belongs to, when the sliders work on it.
        public string? KeyOf(Surface s) => s.Kind switch
        {
            Kind.Eye => Driven.ContainsKey(Eyes) || !Params.ContainsKey((s.Material, EyeLayers.LookParam)) ? null : Eyes,
            Kind.Hair or Kind.Brow => Driven.ContainsKey(Hair) || !Responds(s) ? null : Hair,
            Kind.Skin => s.Texture != null && Pictures.ContainsKey(s.Texture) ? Skin : null,
            Kind.Part => s.Texture != null && Pictures.ContainsKey(s.Texture) ? s.Part : null,
            _ => null,
        };

        /// Whether the hair sliders change anything of a hair or brow surface: a grey brow picture is shared and not
        /// repainted, and a white, black or missing colour stays as it is.
        bool Responds(Surface x)
        {
            var probe = new Shift(120, 150, 70);
            if (HairParams.Any(p => Params.TryGetValue((x.Material, p), out var v) && ShiftedParam(v, probe) != v)) return true;
            return x.Texture != null && Pictures.TryGetValue(x.Texture, out var pic) && (x.Kind == Kind.Hair || PlayerTunics.MeanSaturation(pic.Picture.Rgba) >= 0.08);
        }

        bool Colours(Kind kind, string word = "") => Surfaces.Any(x => x.Kind == kind && x.Name.Contains(word, StringComparison.OrdinalIgnoreCase) && KeyOf(x) == Hair);

        /// The hair group's words: only what the sliders change.
        string HairWords()
        {
            var words = new List<string>();
            if (Colours(Kind.Hair)) words.Add("hair");
            if (Colours(Kind.Brow, "brow")) words.Add("brows");
            if (Colours(Kind.Brow, "lash")) words.Add("lashes");
            if (words.Count == 0) words.Add("brows and lashes");
            string all = words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];
            return char.ToUpperInvariant(all[0]) + all[1..];
        }

        /// What to say with the hair group when eyebrows stay as they are. Every game face has its eyebrows painted
        /// into the skin picture, under any brow hairs; the hair sliders leave that paint alone.
        public string? HairNote()
        {
            bool Named(Surface x, string word) => x.Name.Contains(word, StringComparison.OrdinalIgnoreCase);
            bool brows = Surfaces.Any(x => x.Kind == Kind.Brow && Named(x, "brow"));
            if (Surfaces.Any(x => x.Kind == Kind.Skin && Named(x, "face")) && (brows || OwnSkin.Human)) return "Eyebrows painted on the face keep their colour.";
            return brows && !Colours(Kind.Brow, "brow") ? "The eyebrows keep their colour." : null;
        }

        /// What the panel lists: eyes, hair, skin, then each outfit part.
        public List<(string Key, string Words)> Groups()
        {
            var keys = Surfaces.Select(KeyOf).OfType<string>().Distinct().ToList();
            var res = new List<(string, string)>();
            if (keys.Contains(Eyes)) res.Add((Eyes, "Eyes"));
            if (keys.Contains(Hair)) res.Add((Hair, HairWords()));
            if (keys.Contains(Skin)) res.Add((Skin, "Skin"));
            res.AddRange(keys.Where(k => k is not (Eyes or Hair or Skin)).Select(k => (k, PartWords(Character, k))));
            return res;
        }

        /// True when a part's pictures are nearly grey, so the saturation slider has nothing to work on.
        public bool IsGrey(string key)
        {
            var textures = Surfaces.Where(s => KeyOf(s) == key && s.Texture != null && Pictures.ContainsKey(s.Texture)).Select(s => s.Texture!).Distinct().ToList();
            if (key is Eyes or Skin or Hair || textures.Count == 0) return false;
            return textures.All(t => PlayerTunics.MeanSaturation(Pictures[t].Picture.Rgba) < 0.08);
        }
    }

    static int[] TextureSlots(PreviewModel m, int material) => Enumerable.Range(0, m.Materials[material].Textures.Count).ToArray();

    /// Reads <paramref name="plain"/> for painting. <paramref name="kept"/> (the model may already point at copies):
    /// the game's textures and parameters are taken from it. <paramref name="read"/> reads a texture file (plain).
    public static Sheet Read(byte[] plain, string file, Record? kept, Func<string, byte[]?> read, Dictionary<string, string>? driven = null)
    {
        var res = ResLoader.Load(plain).Models[0];
        var model = PreviewModelLoader.Load(plain, file);
        var slots = new Dictionary<(int, int), string>();
        var pars = new Dictionary<(int, string), Vector4>();
        for (int i = 0; i < res.Materials.Count; i++)
        {
            var m = res.Materials[i];
            var refs = m.TextureRefs?.ToList() ?? [];
            for (int k = 0; k < refs.Count; k++)
            {
                string name = refs[k];
                if (kept != null && kept.Copies.Contains(name) && kept.Textures.TryGetValue($"{file}|{m.Name}|{k}", out var orig)) name = orig;
                slots[(i, k)] = name;
            }
            foreach (var p in m.ShaderParams ?? [])
            {
                if (p.Name != EyeLayers.LookParam && !HairParams.Contains(p.Name) || m.ShaderParamData is not { } d || p.DataOffset + 16 > d.Length) continue;
                var v = kept != null && kept.Params.TryGetValue($"{file}|{m.Name}|{p.Name}", out var f) ? new Vector4(f[0], f[1], f[2], f[3])
                    : new Vector4(BitConverter.ToSingle(d, p.DataOffset), BitConverter.ToSingle(d, p.DataOffset + 4), BitConverter.ToSingle(d, p.DataOffset + 8), BitConverter.ToSingle(d, p.DataOffset + 12));
                pars[(i, p.Name)] = v;
            }
            // the preview model names what the game's model does
            var pm = model.Materials[i];
            for (int k = 0; k < refs.Count; k++)
                foreach (var key in pm.Textures.Where(t => t.Value == refs[k]).Select(t => t.Key).ToList()) pm.Textures[key] = slots[(i, k)];
            if (pm.EyeLook is { } look && pars.TryGetValue((i, EyeLayers.LookParam), out var iris)) pm.EyeLook = look with { Iris = iris };
        }
        var surfaces = Surfaces(plain, model);
        var pictures = new Dictionary<string, (DecodedTexture, uint, int)>(StringComparer.Ordinal);
        foreach (var s in surfaces.Where(s => s.Kind is Kind.Hair or Kind.Brow or Kind.Skin or Kind.Part && s.Texture != null))
            if (!pictures.ContainsKey(s.Texture!) && read(s.Texture!) is { } bytes)
            {
                var tex = TextureDecoder.ParseBntx(bytes).Textures[0];
                if (TextureDecoder.Decode(tex) is { } d) pictures[s.Texture!] = (d, (uint)tex.Format, (int)tex.MipCount);
            }
        var sheet = new Sheet { Plain = plain, Model = model, Surfaces = surfaces, Slots = slots, Params = pars, Pictures = pictures, Driven = driven ?? new(StringComparer.Ordinal) };
        Masks(sheet);
        return sheet;
    }

    /// Where skin ends and painted hair or cloth begins in the skin pictures.
    static void Masks(Sheet s)
    {
        var skin = s.Surfaces.Where(x => x.Kind == Kind.Skin && x.Texture != null && s.Pictures.ContainsKey(x.Texture)).ToList();
        if (skin.Count == 0) return;
        bool IsFace(Surface x) => x.Name.Contains("Face", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("Eyelid", StringComparison.OrdinalIgnoreCase);
        var reference = skin.Where(x => !IsFace(x)).ToList();
        if (reference.Count == 0) reference = skin;
        // the Zora (Skin_LUT_B) and Goron (Skin_LUT_C) skin shading marks skin that isn't a human colour
        bool other = s.Slots.Values.Any(t => t.Contains("Skin_LUT_B", StringComparison.Ordinal) || t.Contains("Skin_LUT_C", StringComparison.Ordinal));
        s.OwnSkin = Middle(reference.Select(x => x.Texture!).Distinct().Select(t => s.Pictures[t].Picture.Rgba).ToList()) with { Other = other };
        var own = Lab(s.OwnSkin.R, s.OwnSkin.G, s.OwnSkin.Bl);

        // the painted hair's colour: the face picture at the top of the head, else the hair's own picture
        Vector3? hair = null;
        // (a Goron's mane is its own mesh, and its rocky face read as hair: that part of the face didn't follow the tone)
        var hairs = s.Surfaces.Where(x => x.Kind == Kind.Hair).ToList();
        if (hairs.Count > 0 && s.OwnSkin.Human)
        {
            var top = new List<byte[]>();
            foreach (var f in skin.Where(IsFace))
                foreach (var mesh in s.Model.Meshes.Where(m => m.Material == f.Material && m.Uv0.Length == m.Positions.Length && m.Positions.Length > 0))
                {
                    var pic = s.Pictures[f.Texture!].Picture;
                    float lo = mesh.Positions.Min(p => p.Y), hi = mesh.Positions.Max(p => p.Y);
                    for (int i = 0; i < mesh.Positions.Length; i++)
                        if (mesh.Positions[i].Y > lo + (hi - lo) * 0.85f)
                        {
                            int x = (int)((mesh.Uv0[i].X - MathF.Floor(mesh.Uv0[i].X)) * (pic.Width - 1)), y = (int)((mesh.Uv0[i].Y - MathF.Floor(mesh.Uv0[i].Y)) * (pic.Height - 1));
                            top.Add(pic.Rgba.AsSpan((y * pic.Width + x) * 4, 4).ToArray());
                        }
                }
            var sample = top.Count > 0 ? Middle(top) : s.OwnSkin;
            var lab = Lab(sample.R, sample.G, sample.Bl);
            if (Vector3.Distance(lab, own) < 15)
            {
                var pics = hairs.Where(h => h.Texture != null && s.Pictures.ContainsKey(h.Texture)).Select(h => s.Pictures[h.Texture!].Picture.Rgba).ToList();
                if (pics.Count > 0) { var m = Middle(pics); lab = Lab(m.R, m.G, m.Bl); }
            }
            if (Vector3.Distance(lab, own) >= 15) hair = lab;
        }
        foreach (var x in skin.DistinctBy(x => x.Texture))
        {
            var pic = s.Pictures[x.Texture!].Picture;
            byte[]? hw = hair is { } hc && skin.Any(f => f.Texture == x.Texture && IsFace(f)) ? HairWeight(pic.Rgba, pic.Width, pic.Height, own, hc) : null;
            if (hw != null)
            {
                ClearBelowChin(s, x.Texture!, hw, pic.Width, pic.Height);
                s.HairWeights[x.Texture!] = hw;
            }
            s.SkinWeights[x.Texture!] = SkinWeight(pic.Rgba, pic.Width, pic.Height, own, s.OwnSkin.Human, hw);
        }
    }

    /// No painted hair below the chin: a neck's baked shade is near a brown hair colour, and adult Link's neck then
    /// stayed behind the skin tone (and turned with the hair). The chin is taken as far under the eyes as most of the
    /// way up to the top of the head.
    static void ClearBelowChin(Sheet s, string texture, byte[] hair, int w, int h)
    {
        var eyes = s.Model.Meshes.Where(m => s.Surfaces[m.Material].Kind == Kind.Eye).SelectMany(m => m.Positions).ToList();
        var meshes = s.Model.Meshes.Where(m => s.Surfaces[m.Material] is { Kind: Kind.Skin } f && f.Texture == texture && m.Uv0.Length == m.Positions.Length && m.Positions.Length > 0).ToList();
        if (eyes.Count == 0 || meshes.Count == 0) return;
        float eye = eyes.Average(p => p.Y), chin = eye - (meshes.Max(m => m.Positions.Max(p => p.Y)) - eye) * 0.8f;
        var above = new bool[w * h];
        var below = new bool[w * h];
        foreach (var m in meshes)
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
            {
                int i0 = (int)m.Indices[i], i1 = (int)m.Indices[i + 1], i2 = (int)m.Indices[i + 2];
                var shift = new Vector2(MathF.Floor(m.Uv0[i0].X), MathF.Floor(m.Uv0[i0].Y));
                Vector2 P(int v) => (m.Uv0[v] - shift) * new Vector2(w, h);
                Fill(Math.Max(m.Positions[i0].Y, Math.Max(m.Positions[i1].Y, m.Positions[i2].Y)) < chin ? below : above, w, h, P(i0), P(i1), P(i2));
            }
        for (int i = 0; i < hair.Length; i++) if (below[i] && !above[i]) hair[i] = 0;
    }

    /// The pixels a triangle covers (and a pixel around it, for the filtering at its edges), repeating over the picture.
    static void Fill(bool[] on, int w, int h, Vector2 a, Vector2 b, Vector2 c)
    {
        static float Edge(Vector2 p, Vector2 q, Vector2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        float area = Edge(a, b, c);
        if (Math.Abs(area) < 1e-6f) return;
        var lo = Vector2.Min(a, Vector2.Min(b, c)) - Vector2.One; var hi = Vector2.Max(a, Vector2.Max(b, c)) + Vector2.One;
        if (hi.X - lo.X > 2 * w || hi.Y - lo.Y > 2 * h) return;
        for (int y = (int)MathF.Floor(lo.Y); y <= (int)hi.Y; y++)
            for (int x = (int)MathF.Floor(lo.X); x <= (int)hi.X; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float s = Math.Sign(area);
                if (Edge(a, b, p) * s / (b - a).Length() < -1 || Edge(b, c, p) * s / (c - b).Length() < -1 || Edge(c, a, p) * s / (a - c).Length() < -1) continue;
                on[((y % h + h) % h) * w + (x % w + w) % w] = true;
            }
    }

    // ------------------------------------------------------------------ what a choice does

    /// One copy to make: the game's texture and what is painted on it.
    public sealed record Copy(string From, string Name, Paint Paint);

    public sealed record Work(List<Copy> Copies, Dictionary<(int Material, int Slot), string> Slots, Dictionary<(int Material, string Param), Vector4> Params);

    /// Which textures to copy and paint, which material slots point at them, and the parameters' new numbers.
    public static Work Plan(Sheet s, Choice c, string fmdb)
    {
        var copies = new List<Copy>();
        var slots = new Dictionary<(int, int), string>();
        var pars = new Dictionary<(int, string), Vector4>();
        var names = new Dictionary<(string Texture, Paint Paint), string>();
        var gain = ToneGain(s.OwnSkin, c.Tone);
        foreach (var x in s.Surfaces)
        {
            var key = s.KeyOf(x);
            if (key == null) continue;
            var shift = c.Of(key);
            if (x.Kind == Kind.Eye) { if (!shift.IsNone) pars[(x.Material, EyeLayers.LookParam)] = ShiftedEyes(s.Params[(x.Material, EyeLayers.LookParam)], shift); continue; }
            Paint paint;
            if (x.Kind == Kind.Skin)
                paint = new Paint(c.Hair.IsNone || s.Driven.ContainsKey(Hair) || !s.HairWeights.TryGetValue(x.Texture!, out var hw) ? Shift.None : c.Hair,
                                  s.HairWeights.GetValueOrDefault(x.Texture!), s.SkinWeights.GetValueOrDefault(x.Texture!), gain, c.Skin);
            else paint = new Paint(shift);
            if (x.Kind is Kind.Hair or Kind.Brow)
                foreach (var p in HairParams)
                    if (s.Params.TryGetValue((x.Material, p), out var v) && ShiftedParam(v, shift) is var now && now != v) pars[(x.Material, p)] = now;
            // a grey brow or lash picture is coloured by the parameters alone, and every character shares it
            if (x.Kind == Kind.Brow && x.Texture != null && s.Pictures.TryGetValue(x.Texture, out var bp) && PlayerTunics.MeanSaturation(bp.Picture.Rgba) < 0.08) continue;
            if (paint.IsNone || x.Texture == null || !s.Pictures.ContainsKey(x.Texture)) continue;
            if (!names.TryGetValue((x.Texture, paint), out var name))
            {
                int n = copies.Count(k => k.From == x.Texture);
                string stem = x.Texture.EndsWith("_Alb", StringComparison.Ordinal) ? x.Texture[..^4] : x.Texture.Replace('.', '_');
                names[(x.Texture, paint)] = name = $"{fmdb}_{stem.Replace("CmnTex_Chara_", "").Replace("CmnTex_", "")}_Col{(n > 0 ? (n + 1).ToString() : "")}_Alb";
                copies.Add(new(x.Texture, name, paint));
            }
            foreach (var k in s.Slots.Where(k => k.Key.Material == x.Material && k.Value == x.Texture)) slots[k.Key] = name;
        }
        return new(copies, slots, pars);
    }

    /// A copy's texture file: the original's size, format (ASTC, which the app can't write, as BC7) and mip levels.
    static byte[] Build(Sheet s, Copy copy)
    {
        var (pic, format, mips) = s.Pictures[copy.From];
        bool cut = s.Surfaces.Any(x => x.Texture == copy.From && s.Model.Materials[x.Material].AlphaTest && x.Kind != Kind.Skin);
        float cutoff = s.Surfaces.Where(x => x.Texture == copy.From).Select(x => s.Model.Materials[x.Material].AlphaRef).FirstOrDefault(0.5f);
        return BntxBuilder.Build(copy.Name, pic.Width, pic.Height, Pixels(pic.Rgba, copy.Paint),
            format == (uint)BntxBuilder.Format.Bc1Srgb ? BntxBuilder.Format.Bc1Srgb : BntxBuilder.Format.Bc7Srgb, mips > 1,
            alpha: cut ? AlphaUse.CutOut : AlphaUse.Data, cutoff: cutoff);
    }

    // ------------------------------------------------------------------ writing the model

    /// The model with each slot naming <paramref name="names"/>[slot], one material at a time (two materials sharing a
    /// picture may need different copies).
    internal static byte[] SetTextures(byte[] plain, IReadOnlyDictionary<(int Material, int Slot), string> names)
    {
        foreach (var group in names.GroupBy(n => n.Value))
        {
            var img = new BfresImage(plain);
            var res = ResLoader.Load(plain).Models[0];
            int mats = img.Ptr(img.Ptr(0x28) + 56);
            var targets = new List<int>();
            string? from = null;
            foreach (var ((mat, slot), _) in group)
            {
                var refs = res.Materials[mat].TextureRefs.ToList();
                if (refs[slot] == group.Key) continue;
                int at = mats + mat * 176;
                int array = Enumerable.Range(0, 22).Where(f => img.Pointers.ContainsKey(at + f * 8)).Select(f => img.Ptr(at + f * 8))
                    .FirstOrDefault(a => a > 0 && a + refs.Count * 8 <= img.CpuEnd && Enumerable.Range(0, refs.Count).All(k => img.InlineString(img.U64(a + k * 8)) == refs[k]));
                if (array == 0) throw new InvalidDataException($"{res.Materials[mat].Name}: its texture names couldn't be found in the file.");
                from ??= refs[slot];
                // slots of one copy name one original (Plan makes a copy per original)
                if (refs[slot] != from) throw new InvalidDataException($"{group.Key} would replace two textures.");
                targets.Add(array + slot * 8);
            }
            if (targets.Count == 0) continue;
            var pool = img.StringPool();
            if (!pool.TryGetValue(group.Key, out int newAt))
            {
                ulong old = img.U64(targets[0]);
                var users = img.Pointers.Keys.Where(p => img.U64(p) == old).ToList();
                var renamed = BfresNames.Rename(plain, BfresNames.FileName(plain)!, null, new Dictionary<string, string> { [from!] = group.Key });
                var now = new BfresImage(renamed);
                ulong added = now.U64(users[0]);
                foreach (var p in users) System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(renamed.AsSpan(p), targets.Contains(p) ? added : old);
                plain = renamed;
            }
            else
            {
                plain = (byte[])plain.Clone();
                foreach (var p in targets) System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(plain.AsSpan(p), (ulong)newAt);
            }
        }
        return plain;
    }

    /// The model with the parameters' numbers written in place.
    internal static byte[] SetParams(byte[] plain, IReadOnlyDictionary<(int Material, string Param), Vector4> values)
    {
        if (values.Count == 0) return plain;
        var o = (byte[])plain.Clone();
        var img = new BfresImage(plain);
        var res = ResLoader.Load(plain).Models[0];
        int mats = img.Ptr(img.Ptr(0x28) + 56);
        foreach (var group in values.GroupBy(v => v.Key.Material))
        {
            var m = res.Materials[group.Key];
            var data = m.ShaderParamData;
            int at = mats + group.Key * 176;
            bool Is(int b) => b > 0 && b + data.Length <= plain.Length && plain.AsSpan(b, data.Length).SequenceEqual(data);
            int block = Enumerable.Range(0, 22).Where(f => img.Pointers.ContainsKey(at + f * 8)).Select(f => img.Ptr(at + f * 8)).FirstOrDefault(Is);
            if (block == 0) for (int b = img.Ptr(at + 64); b + data.Length <= img.CpuEnd; b++) if (Is(b)) { block = b; break; }
            if (block == 0) throw new InvalidDataException($"{m.Name}: its parameters couldn't be found in the file.");
            foreach (var ((_, name), v) in group)
            {
                int where = block + m.ShaderParams.First(p => p.Name == name).DataOffset;
                System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>([v.X, v.Y, v.Z, v.W]).CopyTo(o.AsSpan(where));
            }
        }
        return o;
    }

    /// The model <paramref name="s"/> was read from with <paramref name="work"/> on it (and the game's textures and
    /// numbers back wherever the work says nothing).
    static byte[] Apply(Sheet s, Work work, Record record, string file)
    {
        var now = ResLoader.Load(s.Plain).Models[0];
        var slots = new Dictionary<(int, int), string>();
        foreach (var ((mat, slot), game) in s.Slots)
        {
            string want = work.Slots.GetValueOrDefault((mat, slot), game);
            if (now.Materials[mat].TextureRefs[slot].ToString() != want) slots[(mat, slot)] = want;
            if (want != game) record.Textures[$"{file}|{now.Materials[mat].Name}|{slot}"] = game;
        }
        var pars = new Dictionary<(int, string), Vector4>();
        foreach (var (key, game) in s.Params)
        {
            var want = work.Params.GetValueOrDefault(key, game);
            var p = now.Materials[key.Material].ShaderParams.First(x => x.Name == key.Param);
            var d = now.Materials[key.Material].ShaderParamData;
            var have = new Vector4(BitConverter.ToSingle(d, p.DataOffset), BitConverter.ToSingle(d, p.DataOffset + 4), BitConverter.ToSingle(d, p.DataOffset + 8), BitConverter.ToSingle(d, p.DataOffset + 12));
            if (have != want) pars[key] = want;
            if (want != game) record.Params[$"{file}|{now.Materials[key.Material].Name}|{key.Param}"] = [game.X, game.Y, game.Z, game.W];
        }
        return SetTextures(SetParams(s.Plain, pars), slots);
    }

    /// What a save did.
    public sealed class Result
    {
        public List<ModWrite> Written { get; } = [];
        public List<ModWrite> Removed { get; } = [];
        /// Added bytes on disk, by group or part.
        public Dictionary<string, long> Added { get; } = new(StringComparer.Ordinal);
        public double Seconds { get; set; }
        public List<string> Notes { get; } = [];
    }

    /// The names of the characters whose animations play on this model.
    public static IEnumerable<string> Names(Native n) => [Fmdb(n.Source), n.Target];

    /// The model's painting sheet as <paramref name="modRoot"/> has it (null: the game's).
    public static Sheet Open(Studio studio, string? modRoot, Native n)
    {
        var plain = ModdedRomfs.Read(studio, n.Path, modRoot)!.Plain;
        var sheet = Read(plain, n.Path, modRoot == null ? null : Load(modRoot).GetValueOrDefault(n.Path),
            t => ModdedRomfs.Read(studio, ResourcePaths.Texture(t), modRoot)?.Plain);
        foreach (var (k, v) in Driven(studio, Names(n), sheet.Surfaces)) sheet.Driven[k] = v;
        sheet.Character = Fmdb(n.Source);
        return sheet;
    }

    /// Writes <paramref name="choice"/> on the model and its tunic copies into the mod and keeps it beside them; a
    /// neutral choice takes the colours back out. Call inside a write session for the mod.
    public static Result Write(Studio studio, ModTarget target, Native n, Choice choice)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var res = new Result();
        var old = Load(target.Root).GetValueOrDefault(n.Path);
        if (choice.IsNeutral && old == null) return res;
        var record = new Record { Source = n.Source, Choice = choice.Copy(), Added = old?.Added ?? ModdedRomfs.Override(target.Root, n.Path) == null };
        Func<string, byte[]?> read = t => ModdedRomfs.Read(studio, ResourcePaths.Texture(t), target.Root)?.Plain;
        var main = Open(studio, target.Root, n);
        var made = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { n.Path }.Concat(n.Copies))
        {
            var sheet = file == n.Path ? main : Read(ModdedRomfs.Read(studio, file, target.Root)!.Plain, file, old, read, main.Driven);
            var work = Plan(sheet, file == n.Path ? choice : ForTunic(choice), Fmdb(n.Path));
            if (file != n.Path) work = work with { Slots = work.Slots.Where(k => sheet.Slots[k.Key] == main.Slots.GetValueOrDefault(k.Key)).ToDictionary(k => k.Key, k => k.Value) };
            foreach (var copy in work.Copies.Where(c => work.Slots.ContainsValue(c.Name)))
            {
                record.Copies.Add(copy.Name);
                if (!made.Add(copy.Name)) continue;
                res.Written.Add(ModWrites.Write(studio, target, ResourcePaths.Texture(copy.Name), Build(sheet, copy)));
                var key = sheet.Surfaces.Where(x => x.Texture == copy.From).Select(sheet.KeyOf).OfType<string>().FirstOrDefault() ?? Skin;
                res.Added[key] = res.Added.GetValueOrDefault(key) + new FileInfo(target.FileFor(ResourcePaths.Texture(copy.Name))).Length;
            }
            var bytes = Apply(sheet, work, record, file);
            if (file == n.Path && record.Added && choice.IsNeutral) { if (ModWrites.Remove(target, file) is { } gone) res.Removed.Add(gone); }
            else if (!bytes.AsSpan().SequenceEqual(ModdedRomfs.Read(studio, file, target.Root)!.Plain)) res.Written.Add(ModWrites.Write(studio, target, file, bytes));
        }
        record.Copies = record.Copies.Distinct().ToList();
        foreach (var stale in old?.Copies.Except(record.Copies) ?? [])
            if (ModWrites.Remove(target, ResourcePaths.Texture(stale)) is { } gone) res.Removed.Add(gone);
        Save(target.Root, n.Path, choice.IsNeutral ? null : record);
        foreach (var (k, v) in main.Driven) res.Notes.Add($"{(k == Eyes ? "Eyes" : "Hair")}: left as the game has them ({v} animates their colour).");
        res.Seconds = clock.Elapsed.TotalSeconds;
        return res;
    }

    /// A Goron or Zora copy takes eyes, hair and skin; its clothes keep the tunic's colour.
    static Choice ForTunic(Choice c) { var t = c.Copy(); t.Parts.Clear(); return t; }

    // ------------------------------------------------------------------ a re-swap

    /// A model a swap is about to write (<paramref name="file"/>; <paramref name="main"/> is the swap's own model, the
    /// file itself or what it is a tunic copy of), with the colours the mod keeps for it painted on; the same bytes
    /// when it keeps none. The texture copies are written here.
    public static byte[] Repaint(Studio studio, ModTarget target, string main, string source, string file, byte[] plain, ICollection<ModWrite> written)
    {
        if (Load(target.Root).GetValueOrDefault(main) is not { } kept || kept.Source != source || kept.Choice.IsNeutral) return plain;
        Func<string, byte[]?> read = t => ModdedRomfs.Read(studio, ResourcePaths.Texture(t), target.Root)?.Plain;
        var sheet = Read(plain, file, null, read);
        foreach (var (k, v) in Driven(studio, [Fmdb(source), SwapBuild.TargetOf(main) ?? Fmdb(main)], sheet.Surfaces)) sheet.Driven[k] = v;
        // a tunic copy's own pictures (the tunic's colour) aren't painted over
        bool tunic = file != main;
        var work = Plan(sheet, tunic ? ForTunic(kept.Choice) : kept.Choice, Fmdb(main));
        if (tunic)
        {
            var own = kept.Textures.Where(t => t.Key.StartsWith(main + "|", StringComparison.Ordinal)).ToDictionary(t => t.Key[main.Length..], t => t.Value);
            var mats = ResLoader.Load(plain).Models[0].Materials;
            work = work with { Slots = work.Slots.Where(k => own.GetValueOrDefault($"|{mats[k.Key.Material].Name}|{k.Key.Slot}") == sheet.Slots[k.Key]).ToDictionary(k => k.Key, k => k.Value) };
        }
        foreach (var copy in work.Copies.Where(c => work.Slots.ContainsValue(c.Name)))
        {
            if (!kept.Copies.Contains(copy.Name)) kept.Copies.Add(copy.Name);
            var bytes = Build(sheet, copy);
            string path = ResourcePaths.Texture(copy.Name);
            if (ModdedRomfs.Override(target.Root, path) != null && ModdedRomfs.Read(studio, path, target.Root)!.Plain.AsSpan().SequenceEqual(bytes)) continue;
            written.Add(ModWrites.Write(studio, target, path, bytes));
        }
        var result = Apply(sheet, work, kept, file);
        Save(target.Root, main, kept);
        return result;
    }
}
