using System.Text.RegularExpressions;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Import.Swap;

/// The Goron and Zora tunics for a character on the adult player: copies of her player model whose clothes use
/// recoloured copies of her clothing textures, the way the Playable Malon mod makes them
/// (Player_Malon_Adult_Goron: Mt_Cloth_..._Alb -> Mt_Cloth_..._Goron_Alb, every other texture shared).
///
/// The colour: each clothing texture's hues gather around the hue of Link's own tunic
/// (Tex/Mt_Angin_Armor_Adult_&lt;Tunic&gt;_Alb): her main cloth colour becomes the tunic's and her other colours keep
/// <see cref="Spread"/> of their distance from it, so the whole outfit reads as that tunic while trims and patterns
/// stay apart. Lightness and saturation are kept; greys stay grey.
///
/// What takes the colour (<see cref="Select"/>, the user's <see cref="TunicChoice"/>). Skin never does as clothing: a
/// material that reads the skin lookup texture is skin whatever its name (Dampé's Mt_Body).
///  * her clothing: the albedo textures of her non-body materials. Shared game textures (CmnTex_…, and names with a
///    ".N" variant suffix: Hylian Woman 2's CmnTex_Chara_Mt_Cloth_Npc_Hylia_WN_001_Alb.1) count too; their copies get a
///    name of the swap's own (<see cref="NewName"/>), so a shared game texture is never overwritten. By default the
///    torso/skirt only: textures only shoes or trousers use stay hers unless the user names those materials;
///  * her accent, when she has almost no clothing (under <see cref="LittleClothing"/> of her surface, adult Ruto): the
///    saturated, not skin-toned markings of her body and fin albedos (<see cref="FindAccent"/>, <see cref="AccentMask"/>),
///    turned to the tunic's hue with a soft edge, her pale base skin left as it is. A tunic whose hue is within
///    <see cref="MinApart"/> of her own accent goes that far past it (<see cref="AccentTarget"/>), so the Kokiri (her own),
///    Goron and Zora looks always tell apart;
///  * her irises, when the user asks (<see cref="TunicChoice.Eyes"/>);
///  * in the Kokiri tunic only with <see cref="TunicChoice.KokiriTint"/> (the player model's own textures renamed to
///    Kokiri copies); else she keeps her own look there.
public static class PlayerTunics
{
    /// How much of each colour's distance from her main cloth colour is kept (0: one colour, 1: a plain hue turn).
    public const double Spread = 0.15;
    /// Below this share of her surface in clothing she has "almost no clothing" (the accent takes the colour).
    public const double LittleClothing = 0.15;
    /// How far (degrees) a tunic's accent hue stays from her own accent hue.
    public const double MinApart = 30;
    /// The accent's hue band: full weight within this many degrees of her accent hue, none past <see cref="BandZero"/>.
    public const double BandFull = 35, BandZero = 60;

    public enum Part { Clothing, Accent, Eyes }

    /// One look: the Goron or Zora tunic (Armor_Adult_&lt;Variant&gt;), or the Kokiri tint (Armor "", the player model itself).
    /// <param name="Textures">source texture name -> the copy's name</param>
    public sealed record Tunic(string Armor, string Variant, string Fmdb, Dictionary<string, string> Textures)
    {
        /// How each source texture is recoloured (missing: as clothing).
        public IReadOnlyDictionary<string, Part> Parts { get; init; } = new Dictionary<string, Part>(StringComparer.Ordinal);
        /// Her accent, measured over all her accent textures together (null: none).
        public AccentKey? Accent { get; init; }
        /// The user's hue for this tunic (null: Link's tunic texture's).
        public double? Hue { get; init; }
        /// Source texture -> the name the player model uses for it, where the Kokiri tint renamed it.
        public IReadOnlyDictionary<string, string> InModel { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// Her accent: its hue (degrees), the saturation ramp the mask rises over, and its share of her body/fin pixels.
    public sealed record AccentKey(double Hue, double SatLow, double SatHigh, double Share);

    /// What takes the tunic colour, and why (a note for the plan).
    public sealed record Selection(List<string> Clothing, List<string> Accent, List<string> Eyes, AccentKey? Key, string Why);

    /// Materials that are skin, face, hair, eyes or teeth (never recoloured as clothing).
    static readonly Regex BodyMaterial = new("Eye|Face|Skin|Hair|Teeth|Brow|Lash|Mouth|Tongue|Nail", RegexOptions.IgnoreCase);
    /// A shared texture named for a body part (never clothing).
    static readonly Regex BodyTexture = new("Eye|Face|Skin|Hair|Teeth|Brow|Lash|Mouth|Tongue|Nail", RegexOptions.IgnoreCase);
    /// Shoes, boots, trousers, socks, gloves: by default not recoloured.
    static readonly Regex LegsAndFeet = new("Shoe|Boot|Pants|Trouser|Sock|Legging|Glove", RegexOptions.IgnoreCase);
    /// Body materials whose albedo is never an accent (face, eyes, hair, mouth).
    static readonly Regex NotAccent = new("Eye|Face|Hair|Teeth|Brow|Lash|Mouth|Tongue|Nail", RegexOptions.IgnoreCase);
    static readonly Regex EyeMaterial = new("Eye_Inner|Eye_Side_Inner|Iris", RegexOptions.IgnoreCase);
    /// An albedo texture name: "…_Alb", or with a variant suffix "…_Alb.1".
    static readonly Regex AlbName = new(@"_Alb(\.\d+)?$");

    public static bool IsAlbedo(string texture) => AlbName.IsMatch(texture);

    /// A skin material: it reads the game's skin lookup texture (CmnTex_Chara_Skin_LUT_*: the skin shader's scattering
    /// table), whatever it is named (Dampé's Mt_Body). Skin never takes the tunic's colour as clothing.
    static bool IsSkin(List<string> textures) => textures.Any(t => t.Contains("Skin_LUT", StringComparison.Ordinal));

    /// Skin, face, hair, eyes or teeth: by name, or skin by its lookup texture.
    static bool IsBody((string Name, List<string> Textures) m) => BodyMaterial.IsMatch(m.Name) || IsSkin(m.Textures);

    static List<(string Name, List<string> Textures)> Materials(byte[] plainModel) =>
        Preview.ResLoader.Load(plainModel).Models[0].Materials.Select(m => (m.Name, m.TextureRefs?.ToList() ?? [])).ToList();

    /// The albedo textures her clothes use (and nothing of her body does), by the names the model gives: shared
    /// (CmnTex) ones and ".N" variants included, shoes and trousers included (<see cref="Select"/> picks among them).
    public static List<string> ClothingAlbedos(byte[] plainModel)
    {
        var mats = Materials(plainModel);
        var body = mats.Where(IsBody).SelectMany(m => m.Textures).ToHashSet(StringComparer.Ordinal);
        return mats.Where(m => !IsBody(m)).SelectMany(m => m.Textures).Where(IsAlbedo).Where(t => !body.Contains(t))
                   .Where(t => !t.Contains("CmnTex", StringComparison.Ordinal) || !BodyTexture.IsMatch(t)).Distinct().ToList();
    }

    /// What takes the tunic colour under <paramref name="choice"/>. <paramref name="texture"/> reads a texture file
    /// (plain BNTX) by name, for the accent; <paramref name="preview"/> is the model as the preview reads it (loaded when
    /// null), for the clothing's share of her surface.
    public static Selection Select(byte[] plainModel, TunicChoice choice, Preview.PreviewModel? preview, Func<string, byte[]?>? texture = null)
    {
        if (choice.Off) return new([], [], [], null, "Goron and Zora tunics: off (the user's choice): all three tunics show her own look.");
        var mats = Materials(plainModel);
        var candidates = ClothingAlbedos(plainModel);
        List<string> clothing;
        if (choice.Materials is { } named)
        {
            var set = named.ToHashSet(StringComparer.Ordinal);
            clothing = mats.Where(m => set.Contains(m.Name) && !IsSkin(m.Textures)).SelectMany(m => m.Textures).Where(IsAlbedo).Distinct().ToList();
        }
        else
        {
            // shoes and trousers stay hers: a texture only such materials use, or named for them
            var users = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (m, ts) in mats) foreach (var t in ts) (users.TryGetValue(t, out var l) ? l : users[t] = []).Add(m);
            clothing = candidates.Where(t => !LegsAndFeet.IsMatch(t) && !users[t].All(m => LegsAndFeet.IsMatch(m))).ToList();
        }
        var why = new List<string>();
        var left = candidates.Except(clothing).ToList();
        why.Add(clothing.Count > 0 ? $"her clothing ({string.Join(", ", clothing)})" : "no clothing of hers");
        if (left.Count > 0 && choice.Materials == null) why.Add($"kept as they are: {string.Join(", ", left)} (shoes/trousers: name their materials to include them)");

        // the accent: when asked, or when she has almost no clothing
        double share = ClothingShare(preview ?? Preview.PreviewModelLoader.Load(plainModel), mats, candidates);
        bool accentOn = choice.Accent ?? share < LittleClothing;
        var accent = new List<string>();
        AccentKey? key = null;
        if (accentOn && texture != null)
        {
            var maybe = mats.Where(m => IsBody(m) && !NotAccent.IsMatch(m.Name)).SelectMany(m => m.Textures).Where(IsAlbedo)
                            .Where(t => !clothing.Contains(t)).Distinct().ToList();
            var images = new List<byte[]>();
            foreach (var t in maybe)
                if (texture(t) is { } b) try { images.Add(Image(b).Rgba); accent.Add(t); } catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) { }
            key = images.Count > 0 ? FindAccent(images) : null;
            if (key == null) { why.Add($"no accent on her body ({(maybe.Count == 0 ? "no skin albedo" : "no saturated, not skin-toned markings")})"); accent.Clear(); }
            else why.Add($"her accent (clothing covers {share:P0} of her surface{(choice.Accent == true ? "; asked for" : "")}): the markings of hue {key.Hue:0} on {string.Join(", ", accent)} ({key.Share:P0} of those pixels)");
        }
        var eyes = new List<string>();
        if (choice.Eyes)
        {
            eyes = mats.Where(m => EyeMaterial.IsMatch(m.Name)).SelectMany(m => m.Textures).Where(IsAlbedo)
                       .Where(t => !t.Contains("Sclera", StringComparison.OrdinalIgnoreCase) && !clothing.Contains(t) && !accent.Contains(t)).Distinct().ToList();
            why.Add(eyes.Count > 0 ? $"her irises ({string.Join(", ", eyes)})" : "no iris texture found");
        }
        return new(clothing, accent, eyes, key, "Goron and Zora tunics take: " + string.Join("; ", why) + ".");
    }

    /// The share of her surface (bind pose, LOD 0 triangle area) drawn with materials that use one of <paramref name="clothing"/>.
    static double ClothingShare(Preview.PreviewModel model, List<(string Name, List<string> Textures)> mats, List<string> clothing)
    {
        var set = clothing.ToHashSet(StringComparer.Ordinal);
        var dressed = mats.Where(m => m.Textures.Any(set.Contains)).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        double all = 0, cloth = 0;
        foreach (var mesh in model.Meshes)
        {
            double a = 0;
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                var p = mesh.Positions;
                a += System.Numerics.Vector3.Cross(p[mesh.Indices[i + 1]] - p[mesh.Indices[i]], p[mesh.Indices[i + 2]] - p[mesh.Indices[i]]).Length() / 2;
            }
            all += a;
            if (mesh.Material >= 0 && mesh.Material < model.Materials.Count && dressed.Contains(model.Materials[mesh.Material].Name)) cloth += a;
        }
        return all > 0 ? cloth / all : 0;
    }

    /// Each material's texture names, in order (model name first).
    public static (string Model, List<(string Material, List<string> Textures)> Materials) MaterialTextures(byte[] plainModel)
    {
        var m = Preview.ResLoader.Load(plainModel).Models[0];
        return (m.Name, m.Materials.Select(x => (x.Name, x.TextureRefs?.ToList() ?? [])).ToList());
    }

    /// A texture file's name and its first image as RGBA.
    public static (string Name, byte[] Rgba) Image(byte[] plainBntx)
    {
        var tex = TextureDecoder.ParseBntx(plainBntx).Textures[0];
        return (tex.Name, TextureDecoder.Decode(tex)!.Rgba);
    }

    /// The copy's name of <paramref name="texture"/> for a look: "&lt;stem&gt;_&lt;Variant&gt;_Alb" for her own textures (as
    /// Playable Malon names them); a shared game texture (CmnTex…, or a ".N" variant) gets the swap's own name
    /// "&lt;fmdb&gt;_&lt;stem without CmnTex_Chara_&gt;_&lt;Variant&gt;_Alb", so no other character's texture is ever overwritten.
    public static string NewName(string texture, string variant, string fmdb)
    {
        var m = AlbName.Match(texture);
        string stem = m.Success ? texture[..m.Index] : texture;
        if (!texture.Contains("CmnTex", StringComparison.Ordinal) && !(m.Success && m.Groups[1].Success)) return $"{stem}_{variant}_Alb";
        stem = Regex.Replace(stem, "CmnTex_Chara_|CmnTex_", "");
        return $"{fmdb}_{stem}_{variant}_Alb";
    }

    /// The tunics to make: one per armour, each with its texture renames (old name -> new name).
    public static List<Tunic> Plan(string fmdb, IEnumerable<string> albedos, IEnumerable<string> armors) =>
        Plan(fmdb, new Selection(albedos.ToList(), [], [], null, ""), armors, TunicChoice.Default, null);

    /// The Goron and Zora looks of <paramref name="pick"/>; from the Kokiri-tinted model when <paramref name="kokiri"/>.
    public static List<Tunic> Plan(string fmdb, Selection pick, IEnumerable<string> armors, TunicChoice choice, Tunic? kokiri) =>
        armors.Select(a => Look(fmdb, pick, a, a[(a.LastIndexOf('_') + 1)..], $"{fmdb}_{a[(a.LastIndexOf('_') + 1)..]}", choice, kokiri)).Where(t => t != null).Select(t => t!).ToList();

    /// The Kokiri tint (<see cref="TunicChoice.KokiriTint"/>): the player model's own textures that take the Kokiri colour.
    public static Tunic? Kokiri(string fmdb, Selection pick, TunicChoice choice) => choice.KokiriTint ? Look(fmdb, pick, "", "Kokiri", fmdb, choice, null) : null;

    static Tunic? Look(string fmdb, Selection pick, string armor, string variant, string tunicFmdb, TunicChoice choice, Tunic? kokiri)
    {
        var parts = new Dictionary<string, Part>(StringComparer.Ordinal);
        foreach (var t in pick.Clothing) parts.TryAdd(t, Part.Clothing);
        foreach (var t in pick.Accent) parts.TryAdd(t, Part.Accent);
        foreach (var t in pick.Eyes) parts.TryAdd(t, Part.Eyes);
        if (parts.Count == 0) return null;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in parts.Keys)
        {
            string n = NewName(t, variant, fmdb);
            // two variants of one shared texture (….1 and ….0) keep apart
            if (names.ContainsValue(n) && AlbName.Match(t).Groups[1] is { Success: true } g) n = n[..^"_Alb".Length] + "_" + g.Value[1..] + "_Alb";
            names[t] = n;
        }
        return new Tunic(armor, variant, tunicFmdb, names)
        {
            Parts = parts, Accent = pick.Key, Hue = choice.HueFor(variant),
            // the copies are made from the untinted model (ModelSwap.Maker), so no InModel names: kept for callers that rename twice
        };
    }

    /// Link's tunic colour (hue in degrees, mean saturation) from the game's tunic albedo, or a fixed one when the
    /// game has none. "Kokiri" is Link's own green (the player model's Angin_Tile_A_Alb).
    public static (double Hue, double Saturation) TunicColour(Studio studio, string variant)
    {
        // the Kokiri tunic is drawn by the player model itself (Mt_Angin: Angin_Tile_A_Alb); the others by their armour
        string name = variant is "Kokiri" or "Normal" ? "Angin_Tile_A_Alb" : $"Mt_Angin_Armor_Adult_{variant}_Alb";
        var tex = ModdedRomfs.ReadGame(studio, ResourcePaths.Texture(name))?.Plain;
        if (tex != null)
            try { var d = TextureDecoder.DecodeBntx(tex)[0]; if (MainHue(d.Rgba) is { } h) return (h, MeanSaturation(d.Rgba)); } catch { }
        return variant switch { "Zora" => (210, 0.6), "Kokiri" or "Normal" => (120, 0.6), _ => (0, 0.7) };
    }

    /// A look's copy of one of her textures (<paramref name="from"/>, plain BNTX), named <paramref name="to"/>:
    /// clothing and irises as <see cref="Recolour"/>, the accent as <see cref="RecolourAccent"/>.
    public static byte[] Make(byte[] plainBntx, Tunic t, string from, string to, (double Hue, double Saturation) colour)
    {
        double hue = t.Hue ?? colour.Hue;
        if (t.Parts.GetValueOrDefault(from, Part.Clothing) == Part.Accent && t.Accent is { } k)
        {
            var d = TextureDecoder.DecodeBntx(plainBntx)[0];
            return BntxBuilder.Build(to, d.Width, d.Height, RecolourAccent(d.Rgba, k, AccentTarget(k, hue, t.Variant)));
        }
        return Recolour(plainBntx, to, hue, colour.Saturation);
    }

    /// The player model (<paramref name="playerModel"/>) under the look's name with its textures pointing at the look's
    /// copies (only those <paramref name="textureExists"/> finds: a missing one keeps its colours).
    public static byte[] ModelCopy(byte[] playerModel, string project, Tunic t, Func<string, bool> textureExists, out int renamed)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (from, to) in t.Textures) if (textureExists(from)) map[t.InModel.GetValueOrDefault(from, from)] = to;
        renamed = map.Count;
        return BfresNames.Rename(playerModel, $"{project}.{t.Fmdb}", t.Fmdb, map);
    }

    /// A clothing texture recoloured for a tunic, as a new texture file named <paramref name="newName"/>.
    /// Her colours also get the tunic's strength: saturation scales so her mean matches Link's tunic (within
    /// 0.8x..1.8x), the way the reference mod's red is stronger than her browns.
    public static byte[] Recolour(byte[] plainBntx, string newName, double targetHue, double targetSaturation)
    {
        var d = TextureDecoder.DecodeBntx(plainBntx)[0];
        var rgba = d.Rgba.ToArray();
        double main = MainHue(rgba) ?? targetHue;
        double mean = MeanSaturation(rgba), k = mean > 0.01 ? Math.Clamp(targetSaturation / mean, 0.8, 1.8) : 1;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out double h, out double s, out double v);
            if (s < 0.04) continue;                                       // greys stay grey
            double off = (h - main + 540) % 360 - 180;                    // -180..180 from her main colour
            FromHsv((targetHue + off * Spread + 720) % 360, Math.Min(1, s * k), v, out rgba[i], out rgba[i + 1], out rgba[i + 2]);
        }
        return BntxBuilder.Build(newName, d.Width, d.Height, rgba);
    }

    // ------------------------------------------------------------------ the accent

    /// Her accent over all of <paramref name="rgbas"/> (her body and fin albedos together): the saturation that splits
    /// her pale base from her markings (Otsu), and the markings' main hue. Null when there are none (under 1% of her
    /// pixels) or they are skin-toned (hue 5..50: a human's body never takes the tunic). Alpha is not looked at:
    /// skin textures keep other data there (AlphaUse.Data).
    public static AccentKey? FindAccent(IEnumerable<byte[]> rgbas)
    {
        var px = new List<(double H, double S, double V)>();
        var hist = new int[256];
        foreach (var rgba in rgbas)
            for (int i = 0; i + 3 < rgba.Length; i += 4)
            {
                ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out double h, out double s, out double v);
                if (v < 0.08) continue;
                px.Add((h, s, v));
                hist[(int)Math.Round(s * 255)]++;
            }
        if (px.Count == 0) return null;
        double t = Math.Max(0.15, Otsu(hist) / 255.0);
        // the markings' hue: the peak of the saturated pixels' hues (5-degree bins, smoothed), then their mean near it
        var bins = new double[72];
        foreach (var p in px) if (p.S >= t) bins[(int)(p.H / 5) % 72] += p.S * p.V;
        int peak = Enumerable.Range(0, 72).MaxBy(b => Enumerable.Range(-3, 7).Sum(o => bins[(b + o + 72) % 72]));
        double centre = peak * 5 + 2.5, x = 0, y = 0;
        foreach (var p in px)
            if (p.S >= t && Apart(p.H, centre) <= 30) { double w = p.S * p.V; x += w * Math.Cos(p.H * Math.PI / 180); y += w * Math.Sin(p.H * Math.PI / 180); }
        if (Math.Abs(x) + Math.Abs(y) < 1e-9) return null;
        double hue = (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        double share = px.Count(p => p.S >= t && Apart(p.H, hue) <= BandFull) / (double)px.Count;
        if (share < 0.01 || (hue >= 5 && hue <= 50)) return null;
        return new AccentKey(hue, Math.Max(0.06, t - 0.08), t + 0.08, share);
    }

    /// Each pixel's accent weight 0..1: its saturation's place on the key's ramp times its hue's closeness to the
    /// accent hue (smooth both ways, so the edge is soft). Exactly 0 outside (those pixels are never changed).
    public static float[] AccentMask(byte[] rgba, AccentKey key)
    {
        var m = new float[rgba.Length / 4];
        for (int i = 0; i < m.Length; i++)
        {
            ToHsv(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], out double h, out double s, out _);
            double w = Smooth(key.SatLow, key.SatHigh, s) * (1 - Smooth(BandFull, BandZero, Apart(h, key.Hue)));
            m[i] = w <= 1e-4 ? 0 : (float)Math.Min(1, w);
        }
        return m;
    }

    /// The accent turned to <paramref name="targetHue"/> (each marking pixel's hue moved by the same angle, so her shading
    /// and variation stay), blended by the mask; every pixel outside the mask is left byte for byte.
    public static byte[] RecolourAccent(byte[] rgba, AccentKey key, double targetHue)
    {
        var mask = AccentMask(rgba, key);
        var o = rgba.ToArray();
        // by this texture's own marking hue: her body and fins differ (172 and 188 on Ruto), and both land on the tunic's
        double turn = targetHue - (mask.Any(m => m > 0.5f) ? MeanAccentHue(rgba, mask) : key.Hue);
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0) continue;
            int p = i * 4;
            ToHsv(rgba[p], rgba[p + 1], rgba[p + 2], out double h, out double s, out double v);
            FromHsv(((h + turn) % 360 + 360) % 360, s, v, out byte r, out byte g, out byte b);
            o[p] = Blend(rgba[p], r, mask[i]); o[p + 1] = Blend(rgba[p + 1], g, mask[i]); o[p + 2] = Blend(rgba[p + 2], b, mask[i]);
        }
        return o;
    }

    /// The hue her accent takes for a tunic of <paramref name="tunicHue"/>: the tunic's, or — for a tunic whose hue is
    /// within <see cref="MinApart"/> of her own (Zora blue on Ruto's blue) — <see cref="MinApart"/> past her own toward it,
    /// so the look still tells apart from her own. The Kokiri tint takes the green as it is.
    public static double AccentTarget(AccentKey key, double tunicHue, string variant)
    {
        if (variant == "Kokiri") return tunicHue;
        double d = (tunicHue - key.Hue + 540) % 360 - 180;
        if (Math.Abs(d) >= MinApart) return tunicHue;
        return (key.Hue + (d >= 0 ? MinApart : -MinApart) + 360) % 360;
    }

    /// The mean hue of the pixels the mask holds (over half), weighted by mask and saturation.
    public static double MeanAccentHue(byte[] rgba, float[] mask)
    {
        double x = 0, y = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] <= 0.5f) continue;
            ToHsv(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], out double h, out double s, out _);
            x += mask[i] * s * Math.Cos(h * Math.PI / 180); y += mask[i] * s * Math.Sin(h * Math.PI / 180);
        }
        return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
    }

    static byte Blend(byte a, byte b, float w) => (byte)Math.Clamp(Math.Round(a + (b - a) * w), 0, 255);
    static double Apart(double a, double b) => Math.Abs((a - b + 540) % 360 - 180);
    static double Smooth(double e0, double e1, double x) { double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }

    static int Otsu(int[] hist)
    {
        long total = hist.Sum(x => (long)x), sumAll = 0;
        for (int i = 0; i < hist.Length; i++) sumAll += (long)i * hist[i];
        long wB = 0, sumB = 0; double best = -1; int at = 0;
        for (int i = 0; i < hist.Length; i++)
        {
            wB += hist[i]; if (wB == 0) continue;
            long wF = total - wB; if (wF == 0) break;
            sumB += (long)i * hist[i];
            double mB = sumB / (double)wB, mF = (sumAll - sumB) / (double)wF, between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; at = i; }
        }
        return at;
    }

    // ------------------------------------------------------------------ colour helpers

    /// The mean saturation of the image's visible, not-dark pixels.
    public static double MeanSaturation(byte[] rgba)
    {
        double sum = 0; int n = 0;
        for (int i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 16) continue;
            ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out _, out double s, out double v);
            if (v < 0.1) continue;
            sum += s; n++;
        }
        return n > 0 ? sum / n : 0;
    }

    /// The saturation-weighted mean hue of an image (null for a grey one).
    public static double? MainHue(byte[] rgba)
    {
        double x = 0, y = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 16) continue;
            ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out double h, out double s, out double v);
            double w = s * v;
            x += w * Math.Cos(h * Math.PI / 180); y += w * Math.Sin(h * Math.PI / 180);
        }
        if (Math.Abs(x) + Math.Abs(y) < 1e-6) return null;
        return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
    }

    static void ToHsv(byte r8, byte g8, byte b8, out double h, out double s, out double v)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), c = max - min;
        v = max; s = max <= 0 ? 0 : c / max;
        if (c <= 0) h = 0;
        else if (max == r) h = 60 * (((g - b) / c + 6) % 6);
        else if (max == g) h = 60 * ((b - r) / c + 2);
        else h = 60 * ((r - g) / c + 4);
    }

    static void FromHsv(double h, double s, double v, out byte r, out byte g, out byte b)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r1, double g1, double b1) = (h / 60) switch
        {
            < 1 => (c, x, 0d), < 2 => (x, c, 0d), < 3 => (0d, c, x), < 4 => (0d, x, c), < 5 => (x, 0d, c), _ => (c, 0d, x),
        };
        r = (byte)Math.Clamp(Math.Round((r1 + m) * 255), 0, 255);
        g = (byte)Math.Clamp(Math.Round((g1 + m) * 255), 0, 255);
        b = (byte)Math.Clamp(Math.Round((b1 + m) * 255), 0, 255);
    }
}
