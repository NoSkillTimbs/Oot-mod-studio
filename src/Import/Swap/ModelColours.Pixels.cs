using System.Numerics;

namespace OotModStudio.Import.Swap;

public static partial class ModelColours
{
    /// A slider set: hue turned in degrees, saturation and brightness in percent of the picture's own.
    public readonly record struct Shift(int Hue, int Saturation, int Brightness)
    {
        public static readonly Shift None = new(0, 100, 100);
        public bool IsNone => Hue == 0 && Saturation == 100 && Brightness == 100;
        public Shift Clamped() => new(Math.Clamp(Hue, -180, 180), Math.Clamp(Saturation, 0, 200), Math.Clamp(Brightness, 0, 200));
    }

    /// One colour (sRGB, 0..1) shifted. Brightening bends toward 1 instead of clipping, so shading and highlights stay.
    static Vector3 Shifted(Vector3 c, Shift s)
    {
        float max = Math.Max(c.X, Math.Max(c.Y, c.Z)), d = max - Math.Min(c.X, Math.Min(c.Y, c.Z));
        float h = d <= 0 ? 0 : max == c.X ? (c.Y - c.Z) / d : max == c.Y ? 2 + (c.Z - c.X) / d : 4 + (c.X - c.Y) / d;
        float sat = Math.Clamp((max <= 0 ? 0 : d / max) * s.Saturation / 100f, 0, 1), k = s.Brightness / 100f;
        float v = k <= 1 ? max * k : max * k / (1 + (k - 1) * max);
        h = (h + s.Hue / 60f + 12) % 6;
        float C(float n) { float x = (n + h) % 6; return v - v * sat * Math.Max(0, Math.Min(x, Math.Min(4 - x, 1))); }
        return new(C(5), C(3), C(1));
    }

    static byte B(float v) => (byte)Math.Clamp(MathF.Round(v * 255), 0, 255);
    static float Lin(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    static float Srgb(float l) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f;

    /// CIE L*a*b* of an sRGB colour.
    internal static Vector3 Lab(byte r, byte g, byte b)
    {
        float lr = Lin(r / 255f), lg = Lin(g / 255f), lb = Lin(b / 255f);
        static float F(float t) => t > 0.008856f ? MathF.Cbrt(t) : 7.787f * t + 16f / 116;
        float x = F((0.4124f * lr + 0.3576f * lg + 0.1805f * lb) / 0.95047f), y = F(0.2126f * lr + 0.7152f * lg + 0.0722f * lb),
              z = F((0.0193f * lr + 0.1192f * lg + 0.9505f * lb) / 1.08883f);
        return new(116 * y - 16, 500 * (x - y), 200 * (y - z));
    }

    static Vector3 LinearFromLab(Vector3 lab)
    {
        float y = (lab.X + 16) / 116, x = y + lab.Y / 500, z = y - lab.Z / 200;
        static float F(float t) => t * t * t > 0.008856f ? t * t * t : (t - 16f / 116) / 7.787f;
        float X = F(x) * 0.95047f, Y = F(y), Z = F(z) * 1.08883f;
        return new(Math.Max(0, 3.2406f * X - 1.5372f * Y - 0.4986f * Z), Math.Max(0, -0.9689f * X + 1.8758f * Y + 0.0415f * Z), Math.Max(0, 0.0557f * X - 0.2040f * Y + 1.0570f * Z));
    }

    /// The ends of the skin tone slider, a little past the lightest (Zelda) and darkest (Ganondorf) human skin the game ships.
    static readonly (byte R, byte G, byte B) Lightest = (222, 190, 166), Darkest = (78, 52, 32);

    /// A character's own skin colour (mean of its skin, sRGB), and whether it is a human one.
    /// <param name="Other">a Zora's or a Goron's, by the skin shading it uses</param>
    public readonly record struct SkinColour(byte R, byte G, byte Bl, bool Other = false)
    {
        public bool Human { get { var l = Lab(R, G, Bl); float h = MathF.Atan2(l.Z, l.Y) * 180 / MathF.PI; return !Other && h is > 25 and < 85 && l.Y > 0; } }
    }

    /// The linear-light gain per channel that takes the character's own skin to the tone <paramref name="tone"/>
    /// (-100 darkest .. 100 lightest, 0 its own). Human skin moves along skin colours; other skin only gets lighter or darker.
    internal static Vector3 ToneGain(SkinColour own, int tone)
    {
        if (tone == 0) return Vector3.One;
        var from = Lab(own.R, own.G, own.Bl);
        var (r, g, b) = tone > 0 ? Lightest : Darkest;
        var end = Lab(r, g, b);
        float t = Math.Abs(tone) / 100f;
        // never the wrong way: a skin already past the end keeps going a little
        if (tone > 0 && end.X <= from.X) end.X = from.X + 6;
        if (tone < 0 && end.X >= from.X) end.X = from.X - 10;
        var a = LinearFromLab(from);
        if (!own.Human)
        {
            // one factor on every channel: the colour stays, only its lightness moves
            float light = from.X + (end.X - from.X) * t;
            return new Vector3(LinearFromLab(new(light, 0, 0)).Y / Math.Max(1e-4f, LinearFromLab(new(from.X, 0, 0)).Y));
        }
        var z = LinearFromLab(Vector3.Lerp(from, end, t));
        return new(z.X / Math.Max(1e-4f, a.X), z.Y / Math.Max(1e-4f, a.Y), z.Z / Math.Max(1e-4f, a.Z));
    }

    /// Everything done to one picture, always from the game's own pixels (never a picture already shifted).
    /// <param name="Own">applied where <paramref name="Weight"/> says (null: everywhere): a hair or outfit shift</param>
    /// <param name="Skin">the skin tone and shift, where <paramref name="SkinWeight"/> says</param>
    public sealed record Paint(Shift Own, byte[]? Weight = null, byte[]? SkinWeight = null, Vector3? Gain = null, Shift? Skin = null)
    {
        public bool IsNone => Own.IsNone && (Gain == null || Gain == Vector3.One) && (Skin == null || Skin.Value.IsNone);
    }

    /// The painted copy of <paramref name="rgba"/> (a new array; alpha kept).
    public static byte[] Pixels(byte[] rgba, Paint p)
    {
        var o = (byte[])rgba.Clone();
        var gain = p.Gain ?? Vector3.One;
        var skin = p.Skin ?? Shift.None;
        bool hasSkin = gain != Vector3.One || !skin.IsNone;
        static float Scaled(float x, float g) => g <= 1 ? x * g : x * g / (1 + (g - 1) * x);
        Parallel.For(0, rgba.Length / 4, i =>
        {
            int q = i * 4;
            var c = new Vector3(rgba[q], rgba[q + 1], rgba[q + 2]) / 255f;
            var res = c;
            if (hasSkin && (p.SkinWeight?[i] ?? 255) is var sw and > 0)
            {
                var s = c;
                if (gain != Vector3.One) s = new(Srgb(Scaled(Lin(c.X), gain.X)), Srgb(Scaled(Lin(c.Y), gain.Y)), Srgb(Scaled(Lin(c.Z), gain.Z)));
                if (!skin.IsNone) s = Shifted(s, skin);
                res = Vector3.Lerp(res, s, sw / 255f);
            }
            if (!p.Own.IsNone && (p.Weight?[i] ?? 255) is var w and > 0) res = Vector3.Lerp(res, Shifted(c, p.Own), w / 255f);
            if (res != c) { o[q] = B(res.X); o[q + 1] = B(res.Y); o[q + 2] = B(res.Z); }
        });
        return o;
    }

    /// Connected areas of <paramref name="on"/> smaller than <paramref name="share"/> of the picture cleared.
    static void KeepLarge(bool[] on, int w, int h, double share)
    {
        var seen = new bool[on.Length];
        var stack = new Stack<int>();
        var area = new List<int>();
        for (int at = 0; at < on.Length; at++)
        {
            if (!on[at] || seen[at]) continue;
            area.Clear(); stack.Push(at); seen[at] = true;
            while (stack.Count > 0)
            {
                int i = stack.Pop(); area.Add(i);
                void Go(int j) { if (on[j] && !seen[j]) { seen[j] = true; stack.Push(j); } }
                if (i % w > 0) Go(i - 1); if (i % w < w - 1) Go(i + 1); if (i >= w) Go(i - w); if (i < w * (h - 1)) Go(i + w);
            }
            if (area.Count < share * on.Length) foreach (var i in area) on[i] = false;
        }
    }

    /// How much of each pixel of a face picture is painted hair rather than skin (0..255): nearer the hair colour than
    /// the skin's, in areas big enough to be hair (lips and marks are small).
    internal static byte[] HairWeight(byte[] rgba, int w, int h, Vector3 skin, Vector3 hair)
    {
        var soft = new float[w * h];
        var on = new bool[w * h];
        Parallel.For(0, w * h, i =>
        {
            var c = Lab(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);
            float ds = Vector3.Distance(c, skin), dh = Vector3.Distance(c, hair);
            soft[i] = Math.Clamp((ds - dh) / Math.Max(1e-3f, ds + dh) * 2 + 0.5f, 0, 1);
            on[i] = soft[i] > 0.5f;
        });
        KeepLarge(on, w, h, 0.008);
        var res = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                // the soft edge only beside a kept area
                bool near = on[i] || x > 1 && on[i - 2] || x < w - 2 && on[i + 2] || y > 1 && on[i - 2 * w] || y < h - 2 && on[i + 2 * w];
                if (near) res[i] = (byte)MathF.Round(soft[i] * 255);
            }
        return res;
    }

    /// How much of each pixel of a skin picture is skin: all of it, but for large areas of another hue (cloth painted
    /// into a human's skin picture) and the painted hair. Lips, brows and marks are small and move with the skin.
    internal static byte[] SkinWeight(byte[] rgba, int w, int h, Vector3 skin, bool human, byte[]? hair)
    {
        var cloth = new bool[w * h];
        if (human)
        {
            float hue = MathF.Atan2(skin.Z, skin.Y);
            Parallel.For(0, w * h, i =>
            {
                var c = Lab(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);
                float chroma = MathF.Sqrt(c.Y * c.Y + c.Z * c.Z), off = Math.Abs(MathF.IEEERemainder(MathF.Atan2(c.Z, c.Y) - hue, MathF.Tau));
                cloth[i] = chroma > 8 && off > 0.7f && (hair == null || hair[i] < 128);
            });
            KeepLarge(cloth, w, h, 0.015);
        }
        var res = new byte[w * h];
        for (int i = 0; i < res.Length; i++) res[i] = cloth[i] ? (byte)0 : (byte)(255 - (hair?[i] ?? 0));
        return res;
    }

    /// The middle colour of a picture's pixels (per channel), dark ones left out.
    internal static SkinColour Middle(IReadOnlyList<byte[]> pictures)
    {
        var hist = new int[3, 256]; long n = 0;
        foreach (var p in pictures)
            for (int i = 0; i + 3 < p.Length; i += 4)
            {
                if (Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])) < 50) continue;
                hist[0, p[i]]++; hist[1, p[i + 1]]++; hist[2, p[i + 2]]++; n++;
            }
        byte At(int c) { long sum = 0; for (int v = 0; v < 256; v++) if ((sum += hist[c, v]) * 2 >= n) return (byte)v; return 128; }
        return new(At(0), At(1), At(2));
    }

    /// A shader colour (linear, as the game's file holds it) shifted like a picture's pixel; white and black stay.
    internal static Vector4 ShiftedParam(Vector4 v, Shift s)
    {
        if (s.IsNone || v.X <= 0 && v.Y <= 0 && v.Z <= 0 || v.X >= 0.999f && v.Y >= 0.999f && v.Z >= 0.999f) return v;
        var c = Shifted(new(Srgb(Math.Clamp(v.X, 0, 1)), Srgb(Math.Clamp(v.Y, 0, 1)), Srgb(Math.Clamp(v.Z, 0, 1))), s);
        return new(Lin(c.X), Lin(c.Y), Lin(c.Z), v.W);
    }

    /// The eyes' own colour (LookParam: hue turn, saturation, brightness, 0.5 = as the picture) with the sliders on it.
    internal static Vector4 ShiftedEyes(Vector4 own, Shift s)
    {
        if (s.IsNone) return own;
        float x = own.X + s.Hue / 360f;
        if (s.Hue != 0) x -= MathF.Floor(x);
        return new(x, Math.Clamp(own.Y * s.Saturation / 100f, 0, 1), Math.Clamp(own.Z * s.Brightness / 100f, 0, 1), own.W);
    }
}
