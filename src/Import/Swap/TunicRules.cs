using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Swap;

/// What of a character's look the Goron and Zora tunics (and the Kokiri tint) leave alone or colour their own way,
/// on top of <see cref="PlayerTunics.Select"/>'s general choice:
///  * metal (buckles, brooches, crowns, armour plates) keeps its colours where the character's rule says so
///    (<see cref="Rule.KeepMetal"/>: chosen per character, so the looks already approved stay as they were):
///    a texture only metal materials use is not clothing; where metal shares a clothing texture, the metal's part of it
///    is kept (<see cref="KeepMask"/>);
///  * per character (<see cref="For"/>, by the game model's name), chosen: parts that keep their colours
///    (by material, or her neutral greys and blacks), a Kokiri look forced on or off, and fixed colours per tunic for
///    parts told apart by their own hue (<see cref="Paint"/>).
public static class TunicRules
{
    /// A colour for the pixels of one hue band of the character's own texture, in one tunic.
    /// <param name="Hue">the band's middle (degrees); <paramref name="Width"/> its half width; a negative width takes every pixel</param>
    public sealed record Paint(double Hue, double Width, double ToHue, double ToSaturation, double ToValue);

    public sealed record Rule
    {
        /// Her metal (materials named Metal) keeps its colours.
        public bool KeepMetal { get; init; }
        /// Materials (regex on the name) whose part of a shared texture keeps its colours.
        public Regex? KeepMaterials { get; init; }
        /// With <see cref="KeepMaterials"/>: only the parts of those materials mostly moved by these bones (regex) keep their colours.
        public Regex? KeepBones { get; init; }
        /// Textures (regex on the name) that keep their colours whole.
        public Regex? KeepTextures { get; init; }
        /// Her greys, whites and blacks keep their colours (only coloured cloth takes the tunic's).
        public bool KeepNeutral { get; init; }
        /// Hue bands (middle, half width; saturated pixels) that keep their colours.
        public (double Hue, double Width)[] KeepBands { get; init; } = [];
        /// Only pixels of this hue band (middle, half width; saturated) take a tunic's colour; the rest keep theirs.
        public (double Hue, double Width)? OnlyBand { get; init; }
        /// The Kokiri tint: forced on (true) or off (false); null: the general choice.
        public bool? Kokiri { get; init; }
        /// Fixed colours per tunic ("Kokiri", "Goron", "Zora"), first match wins; pixels in no band keep the general recolour.
        public IReadOnlyDictionary<string, Paint[]> Paints { get; init; } = new Dictionary<string, Paint[]>(StringComparer.Ordinal);
    }

    /// Metal materials (<see cref="Rule.KeepMetal"/>).
    public static readonly Regex Metal = new("Metal", RegexOptions.IgnoreCase);

    static readonly Dictionary<string, Rule> ByModel = new(StringComparer.Ordinal)
    {
        // Navi: her glow (body) takes the tunic's colour strongly, her wings keep theirs; Kokiri glows green
        ["Npc_Navi"] = new()
        {
            KeepTextures = new("Wings"), Kokiri = true,
            Paints = new Dictionary<string, Paint[]>
            {
                ["Kokiri"] = [new(0, -1, 120, 0.75, 1)], ["Goron"] = [new(0, -1, 0, 0.8, 1)], ["Zora"] = [new(0, -1, 215, 0.8, 1)],
            },
        },
        // Talon: his own look as Kokiri; Goron a white shirt with red overalls, Zora a light blue shirt with purple overalls
        ["Npc_Hylia_MU_Talon"] = new()
        {
            Kokiri = false,
            Paints = new Dictionary<string, Paint[]>
            {
                ["Goron"] = [new(15, 45, 0, 0.03, 0.95), new(215, 60, 0, 0.8, 0.7)],
                ["Zora"] = [new(15, 45, 200, 0.35, 0.95), new(215, 60, 275, 0.6, 0.6)],
            },
        },
        // Malon: her bandana (satin), apron (leather) and brooch (metal) keep their colours
        ["Npc_Hylia_WN_Malon_Adult"] = new() { KeepMetal = true, KeepMaterials = new("Satin|Leather") },
        ["Npc_Hylia_WC_Malon_Child"] = new() { KeepMetal = true, KeepMaterials = new("Satin|Leather") },
        // Zelda: her metal and her apron (Apron_Parts: velvet, Apron_Under: cloth; the parts below the waist) keep their colours
        ["Npc_Hylia_WU_Zelda_Adult"] = new() { KeepMetal = true, KeepMaterials = new("^Mt_Cloth(_Velvet)?$"), KeepBones = new("Skirt|Leg|Waist|Skl_Root|Hip|Knee|Calf") },
        // the scarecrow: only his vest takes the colour
        ["Npc_U_Pierre"] = new() { OnlyBand = (225, 40) },
        // Hylian 067: her black skirt and her grey-blue collar and hem; Hylian 001: his grey shirt
        ["Npc_Hylia_WN_008"] = new() { KeepNeutral = true, KeepBands = [(240, 30)] },
        ["Npc_Hylia_MN_003"] = new() { KeepNeutral = true },
    };

    /// The rule for a game model (its name, e.g. Npc_Hylia_MU_Talon); null: the general choice only.
    public static Rule? For(string modelName) => ByModel.GetValueOrDefault(modelName);

    /// Textures that are not clothing whatever their name: those only metal (or the rule's kept materials) use, and the rule's kept textures.
    public static bool KeptWhole(string texture, IEnumerable<string> users, Rule? rule) =>
        rule != null && (users.All(m => rule.KeepMetal && Metal.IsMatch(m) || rule.KeepMaterials?.IsMatch(m) == true) || rule.KeepTextures?.IsMatch(texture) == true);

    /// Where <paramref name="texture"/> draws the rule's metal or kept materials: one value per pixel (1 kept), a few
    /// pixels wider than the parts' edges; null when nothing of it is kept.
    public static float[]? KeepMask(Preview.PreviewModel model, string texture, int w, int h, Rule? rule)
    {
        if (rule == null) return null;
        bool IsMetal(string m) => rule.KeepMetal && Metal.IsMatch(m);
        bool Kept(string m) => IsMetal(m) || rule.KeepMaterials?.IsMatch(m) == true;
        bool ByBones(string m) => !IsMetal(m) && rule.KeepBones != null;
        var boneOk = model.Bones.Select(b => rule.KeepBones?.IsMatch(b.Name) == true).ToArray();
        var map = new float[w * h];
        bool any = false;
        foreach (var mesh in model.Meshes)
        {
            if (mesh.Material < 0 || mesh.Material >= model.Materials.Count) continue;
            var mat = model.Materials[mesh.Material];
            if (mat.Albedo != texture || !Kept(mat.Name)) continue;
            any = true;
            var size = new Vector2(w, h);
            bool filter = ByBones(mat.Name);
            float Share(uint v)
            {
                float f = 0;
                for (int k = 0; k < mesh.Influences; k++) { int b = mesh.Bones[v * mesh.Influences + k]; if (b >= 0 && b < boneOk.Length && boneOk[b]) f += mesh.Weights[v * mesh.Influences + k]; }
                return f;
            }
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
                if (!filter || Share(mesh.Indices[i]) + Share(mesh.Indices[i + 1]) + Share(mesh.Indices[i + 2]) > 1.5f)
                Fill(map, w, h, mesh.Uv0[mesh.Indices[i]] * size, mesh.Uv0[mesh.Indices[i + 1]] * size, mesh.Uv0[mesh.Indices[i + 2]] * size);
        }
        if (!any) return null;
        // texture filtering reads past a part's edge: grow it by a few pixels
        for (int pass = 0; pass < 3; pass++)
        {
            var from = (float[])map.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (from[y * w + x] < 1)
                        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                            if (x + dx >= 0 && x + dx < w && y + dy >= 0 && y + dy < h && from[(y + dy) * w + x + dx] >= 1) map[y * w + x] = 1;
        }
        return map;

        static void Fill(float[] map, int w, int h, Vector2 p, Vector2 q, Vector2 r)
        {
            float d = (q.Y - r.Y) * (p.X - r.X) + (r.X - q.X) * (p.Y - r.Y);
            if (Math.Abs(d) < 1e-9f || !float.IsFinite(d)) return;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p.X, MathF.Min(q.X, r.X)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(p.X, MathF.Max(q.X, r.X))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p.Y, MathF.Min(q.Y, r.Y)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(p.Y, MathF.Max(q.Y, r.Y))));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float u = ((q.Y - r.Y) * (px - r.X) + (r.X - q.X) * (py - r.Y)) / d, v = ((r.Y - p.Y) * (px - r.X) + (p.X - r.X) * (py - r.Y)) / d;
                    if (u >= -0.001f && v >= -0.001f && 1 - u - v >= -0.001f) map[y * w + x] = 1;
                }
        }
    }

    /// <paramref name="recoloured"/> (the general recolour of <paramref name="source"/>) with the rule applied: kept
    /// pixels back to her own colours, painted bands in their fixed colours. A new array.
    public static byte[] Apply(byte[] source, byte[] recoloured, string variant, Rule? rule, float[]? keep)
    {
        var o = (byte[])recoloured.Clone();
        var paints = rule?.Paints.GetValueOrDefault(variant);
        // each band's mean value, so a painted part keeps its shading around the new colour's value
        var mean = new double[paints?.Length ?? 0];
        if (paints != null)
        {
            var n = new double[paints.Length];
            for (int i = 0; i + 3 < source.Length; i += 4)
            {
                if (source[i + 3] < 16) continue;
                PlayerTunics.ToHsv(source[i], source[i + 1], source[i + 2], out double h, out double s, out double v);
                int k = Band(paints, h, s);
                if (k >= 0) { mean[k] += v; n[k]++; }
            }
            for (int k = 0; k < mean.Length; k++) mean[k] = n[k] > 0 ? Math.Max(0.05, mean[k] / n[k]) : 1;
        }
        for (int i = 0, p = 0; i + 3 < source.Length; i += 4, p++)
        {
            PlayerTunics.ToHsv(source[i], source[i + 1], source[i + 2], out double h, out double s, out double v);
            bool outside = rule?.OnlyBand is { } ob && (s < 0.2 || Math.Abs((h - ob.Hue + 540) % 360 - 180) > ob.Width)
                           || rule != null && s >= 0.12 && rule.KeepBands.Any(kb => Math.Abs((h - kb.Hue + 540) % 360 - 180) <= kb.Width);
            if (keep != null && p < keep.Length && keep[p] > 0 || rule?.KeepNeutral == true && s < 0.2 || outside)
            { o[i] = source[i]; o[i + 1] = source[i + 1]; o[i + 2] = source[i + 2]; continue; }
            if (paints == null) continue;
            int b = Band(paints, h, s);
            if (b < 0) continue;
            var t = paints[b];
            double nv = Math.Clamp(v / mean[b] * t.ToValue, 0, 1);
            PlayerTunics.FromHsv(t.ToHue, t.ToSaturation, nv, out o[i], out o[i + 1], out o[i + 2]);
        }
        return o;
    }

    static int Band(Paint[] paints, double h, double s)
    {
        for (int k = 0; k < paints.Length; k++)
        {
            var t = paints[k];
            if (t.Width < 0) return k;
            if (s >= 0.2 && Math.Abs((h - t.Hue + 540) % 360 - 180) <= t.Width) return k;
        }
        return -1;
    }
}
