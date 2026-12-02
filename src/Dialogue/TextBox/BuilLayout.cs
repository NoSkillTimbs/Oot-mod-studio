using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Dialogue.TextBox;

// The ".buil" layout ("Layout2", type Nintendo.Ui.ResModels.LayoutResData) as far as the text box preview needs it.
// Worked out from the game's 157 layouts; everything is little-endian and pointers are absolute u64 file offsets.
//
//   0x00 "BFFH", 0x08 u32 file size, 0x20 u64 -> root, 0x28 type name. "BFSI" blocks name the data ("Default") and
//   the string pool ("StringPool", zero-terminated strings at the end of the file).
//   root (always at 0xF8): "UIL\0", +0x08 u32 version 0xCE, +0x18 -> layout name, then tables. A "dict" is
//   { -> keys (u64 string pointers), -> values (u64 pointers), -> hashes (u64), u32 count, u32 8 }; an "array" is
//   { -> items, u32 count, u32 item size }.
//     +0x20 dict panes            +0x40 dict materials (one per drawn pane)   +0x60 dict pictures
//     +0x80 dict text boxes       +0xC0 dict parts (another .buil instanced)  +0xE0 dict captures
//     +0x130 array render states (the textures a material samples)            +0x140 dict animations
//     +0x160 dict fit rules (a pane stretched around a text box)              +0x180 dict text box user data
//     +0x1C8 array colours (4 floats)   +0x1E8 array -> pane styles (5 floats, the last is the pane's alpha)
//     +0x200 canvas width, height (3840 x 2160)
//   pane (0x44 bytes, stored in tree order): +0x10 scale x,y  +0x18 rotation (radians)  +0x1C translate x,y
//     (y up, relative to the parent)  +0x24 u32 style index (alpha)  +0x28 i32 parent  +0x2C size w,h
//     +0x34 u32 end of its subtree  +0x38 u32 flags  +0x3C i16 material, fit rule, user data, u16 index into
//     the dict of its kind. flags: bit 0 visible; bits 7-9 kind (0 null, 1 picture, 2 text, 3 align, 4 scissor,
//     5 capture, 6 part, 7 list); bits 12-13 horizontal origin, 14-15 vertical origin (0 left/top, 1 centre,
//     2 right/bottom).
//   material: { -> texture SRTs (12 floats: +0x10 scale, +0x18 translate, +0x20 rotation), u32 count, u32 8,
//     u32 hash, u32 render state, 4 x u32 corner colour, u32 "white" colour, u32 "black" colour } (colour = index
//     into the colour array; the drawn colour is black + (white - black) x texture, per channel).
//   render state: { -> textures, u32 count ... }, texture = { u8 wrap u, u8 wrap v (0 repeat, 1 mirror, 2 clamp),
//     ..., +8 -> name }.
//   text box: +0x00 -> font, +0x08 font size w,h, +0x10 -> text, +0x18 -> label, +0x24 u32 top colour,
//     +0x28 bottom colour, +0x40 shadow offset x,y, +0x54 shadow colours, +0x7C character spacing,
//     +0x80 line spacing.
//   animation: -> body { -> name, array targets, array curves, array u8 curve component offsets, array float
//     constants, array u8 constant offsets, u32 loops, u32 frames }.
//     target = { -> 4 bytes of 7 bits each: bits 0-9 texture slot (1023 = the pane itself), 10-18 pane index,
//     20-27 property; u16 first curve, u16 first constant, u8 curves, u8 constants, u8 value type }.
//     curve = { -> { f32 first, f32 last frame, array f32 key times }, -> { f32, f32, array f32 (value, slope) } }:
//     cubic Hermite keys with one slope per key; a broken tangent is two keys on the same frame.
//   Not understood (and not needed here): the per-material blend/combine words of a render state, the first 16
//   bytes of a pane (margins?), picture corner data, the remaining text box flags (alignment among them).

public enum BuilPaneKind { Null, Picture, Text, Align, Scissor, Capture, Part, List }

/// Animated properties (bits 20-27 of a target code). Named where the meaning was verified against pane defaults.
public static class BuilProp
{
    public const int Scale = 1, Rotate = 2, Translate = 3, Size = 4, Visible = 5, Alpha = 9;
    public const int BlackColor = 91, WhiteColor = 94;
    public const int TexScale = 62, TexRotate = 63, TexTranslate = 64;
    public const int FontSize = 224, TextColorTop = 227, TextColorBottom = 230, CharSpace = 247, LineSpace = 248;
}

public readonly record struct BuilColor(float R, float G, float B, float A)
{
    public static readonly BuilColor White = new(1, 1, 1, 1);
    public static readonly BuilColor Clear = new(0, 0, 0, 0);
}

public sealed class BuilTexSrt { public float ScaleX = 1, ScaleY = 1, TransX, TransY, Rotation; }

public sealed record BuilTexture(string Name, int WrapU, int WrapV);

public sealed class BuilMaterial
{
    public string Name = "";
    public int RenderState;
    public BuilColor White = BuilColor.White, Black = BuilColor.Clear;
    public BuilColor[] Corners = [BuilColor.White, BuilColor.White, BuilColor.White, BuilColor.White];
    public BuilTexSrt[] Srt = [];
    public BuilTexture[] Textures = [];
}

public sealed class BuilText
{
    public string Font = "", Text = "", Label = "";
    public float SizeW, SizeH, CharSpace, LineSpace, ShadowX, ShadowY;
    public BuilColor Top = BuilColor.White, Bottom = BuilColor.White, ShadowTop, ShadowBottom;
    public uint Flags;
    /// User data of the text box ("LetterAnimOn" = 64 on the dialogue text, "MultiPageOn", "RubyOff").
    public Dictionary<string, float> UserData = new(StringComparer.Ordinal);
}

public sealed class BuilPart
{
    public string Layout = "";
    /// Animations the part starts with, by name, and the frame they start at.
    public List<(string Animation, float Frame)> Start = [];
}

/// "This pane is as wide as that text box plus margins" (the name plate).
public sealed record BuilFit(string Target, float Left, float Right);

public sealed class BuilPane
{
    public int Index, Parent, SubtreeEnd;
    public string Name = "";
    public BuilPaneKind Kind;
    public uint Flags;
    public bool Visible;
    public float X, Y, ScaleX = 1, ScaleY = 1, Rotation, Width, Height, Alpha = 1;
    /// 0 left/top, 1 centre, 2 right/bottom.
    public int OriginX = 1, OriginY = 1;
    public BuilMaterial? Material;
    public BuilText? Text;
    public BuilPart? Part;
    public BuilFit? Fit;
    public override string ToString() => $"{Index} {Name} ({Kind})";
}

public sealed class BuilCurve
{
    public float[] Times = [], Values = [], Slopes = [];

    public float Eval(float f)
    {
        int n = Times.Length;
        if (n == 0) return 0;
        if (f <= Times[0]) return Values[f < Times[0] ? 0 : LastAt(0)];
        int i = 0;
        for (int k = 1; k < n && Times[k] <= f; k++) i = k;
        if (i >= n - 1) return Values[n - 1];
        float h = Times[i + 1] - Times[i];
        if (h <= 0) return Values[i + 1];
        float s = (f - Times[i]) / h, s2 = s * s, s3 = s2 * s;
        return (2 * s3 - 3 * s2 + 1) * Values[i] + (s3 - 2 * s2 + s) * h * Slopes[i] + (-2 * s3 + 3 * s2) * Values[i + 1] + (s3 - s2) * h * Slopes[i + 1];
    }

    int LastAt(int i) { while (i + 1 < Times.Length && Times[i + 1] == Times[i]) i++; return i; }
}

public sealed class BuilTarget
{
    public int Pane, Slot, Property, ValueType;
    /// Byte offset of each animated component inside the property value (0 = x / r, 4 = y / g ...).
    public int[] Offsets = [];
    /// The curve of each component; null where the component is a constant.
    public BuilCurve?[] Curves = [];
    public float[] Constants = [];
    public bool PaneLevel => Slot == 1023;
    public float Eval(int component, float frame) => Curves[component] is { } c ? c.Eval(frame) : Constants[component];
}

public sealed class BuilAnimation
{
    public string Name = "";
    public int Frames;
    public bool Loop;
    public List<BuilTarget> Targets = [];
}

public sealed class BuilLayout
{
    public string Name = "";
    public float CanvasWidth, CanvasHeight;
    public List<BuilPane> Panes = [];
    public Dictionary<string, BuilAnimation> Animations = new(StringComparer.Ordinal);
    public List<BuilColor> Colors = [];
    public BuilPane? Find(string name) => Panes.FirstOrDefault(p => p.Name == name);
    public IEnumerable<string> TextureNames => Panes.Where(p => p.Material != null).SelectMany(p => p.Material!.Textures).Select(t => t.Name).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal);

    public static bool IsBuil(ReadOnlySpan<byte> d) => d.Length > 0x130 && d[0] == 'B' && d[1] == 'F' && d[2] == 'F' && d[3] == 'H';

    /// Reads a layout. A damaged or cut-off file is an <see cref="InvalidDataException"/>; the reader never reads
    /// outside the file and gives up on one whose counts would keep it busy without end.
    public static BuilLayout Parse(byte[] data)
    {
        try { return new Reader(data).Read(); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or KeyNotFoundException or InvalidCastException or NullReferenceException)
        {
            throw new InvalidDataException("the layout is damaged (" + e.Message + ")", e);
        }
    }

    sealed class Reader(byte[] d)
    {
        int Ptr(long at)
        {
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(Span(at, 8));
            if (v > (ulong)d.Length) throw new InvalidDataException($"pointer 0x{v:X} at 0x{at:X} is outside the file");
            return (int)v;
        }
        int _work;                  // reads so far: plausible-looking counts in a damaged file must not multiply without end

        ReadOnlySpan<byte> Span(long at, int n)
        {
            if (++_work > 40_000_000) throw new InvalidDataException("the layout's tables never end");
            if (at < 0 || at + n > d.Length) throw new InvalidDataException($"read of {n} bytes at 0x{at:X} is outside the file");
            return d.AsSpan((int)at, n);
        }
        uint U32(long at) => BinaryPrimitives.ReadUInt32LittleEndian(Span(at, 4));
        int I32(long at) => BinaryPrimitives.ReadInt32LittleEndian(Span(at, 4));
        short I16(long at) => BinaryPrimitives.ReadInt16LittleEndian(Span(at, 2));
        ushort U16(long at) => BinaryPrimitives.ReadUInt16LittleEndian(Span(at, 2));
        float F32(long at) => BinaryPrimitives.ReadSingleLittleEndian(Span(at, 4));
        string Str(long ptrAt)
        {
            int p = Ptr(ptrAt);
            if (p == 0) return "";
            int e = p;
            while (e < d.Length && d[e] != 0) e++;
            return Encoding.UTF8.GetString(d, p, e - p);
        }
        int Count(long at, int max = 1 << 16)
        {
            uint c = U32(at);
            if (c > max) throw new InvalidDataException($"count {c} at 0x{at:X} is not plausible");
            return (int)c;
        }
        /// (key, value offset) of every entry of the dict at <paramref name="at"/>.
        List<(string Key, int Value)> Dict(long at)
        {
            int keys = Ptr(at), values = Ptr(at + 8), n = Count(at + 24);
            var list = new List<(string, int)>(n);
            for (int i = 0; i < n; i++) list.Add((Str(keys + 8L * i), Ptr(values + 8L * i)));
            return list;
        }
        BuilColor Color(int index) => index >= 0 && index < _colors.Count ? _colors[index] : BuilColor.White;

        readonly List<BuilColor> _colors = [];

        public BuilLayout Read()
        {
            if (!IsBuil(d)) throw new InvalidDataException("not a .buil layout (no BFFH magic)");
            int root = Ptr(0x20);
            if (root == 0 || U32(root) != 0x004C4955) throw new InvalidDataException("no UIL root");
            if (U32(root + 8) != 0xCE) throw new InvalidDataException($"layout version 0x{U32(root + 8):X} is not the one this reader knows (0xCE)");
            var l = new BuilLayout { Name = Str(root + 0x18), CanvasWidth = F32(root + 0x200), CanvasHeight = F32(root + 0x204) };

            int colPtr = Ptr(root + 0x1C8), colN = Count(root + 0x1D0);
            for (int i = 0; i < colN; i++) _colors.Add(new BuilColor(F32(colPtr + 16L * i), F32(colPtr + 16L * i + 4), F32(colPtr + 16L * i + 8), F32(colPtr + 16L * i + 12)));
            l.Colors = _colors;
            int stylePtr = Ptr(root + 0x1E8), styleN = Count(root + 0x1F0);
            var alphas = new float[styleN];
            for (int i = 0; i < styleN; i++) alphas[i] = F32(Ptr(stylePtr + 8L * i) + 16);

            // render states: the textures of each
            int rsPtr = Ptr(root + 0x130), rsN = Count(root + 0x138);
            var states = new BuilTexture[rsN][];
            for (int i = 0; i < rsN; i++)
            {
                int e = Ptr(rsPtr + 8L * i), tp = Ptr(e), tn = Count(e + 8, 16);
                states[i] = new BuilTexture[tn];
                for (int j = 0; j < tn; j++)
                {
                    int t = Ptr(tp + 8L * j);
                    states[i][j] = new BuilTexture(Str(t + 8), d[t], d[t + 1]);
                }
            }

            var materials = new List<BuilMaterial>();
            foreach (var (key, m) in Dict(root + 0x40))
            {
                var mat = new BuilMaterial { Name = key, RenderState = I32(m + 0x14), White = Color(I32(m + 0x28)), Black = Color(I32(m + 0x2C)) };
                for (int c = 0; c < 4; c++) mat.Corners[c] = Color(I32(m + 0x18 + 4 * c));
                int sp = Ptr(m), sn = Count(m + 8, 16);
                mat.Srt = new BuilTexSrt[sn];
                for (int j = 0; j < sn; j++)
                {
                    int s = Ptr(sp + 8L * j);
                    mat.Srt[j] = new BuilTexSrt { ScaleX = F32(s + 0x10), ScaleY = F32(s + 0x14), TransX = F32(s + 0x18), TransY = F32(s + 0x1C), Rotation = F32(s + 0x20) };
                }
                if (mat.RenderState >= 0 && mat.RenderState < rsN) mat.Textures = states[mat.RenderState];
                materials.Add(mat);
            }

            var texts = new List<BuilText>();
            foreach (var (_, t) in Dict(root + 0x80))
                texts.Add(new BuilText
                {
                    Font = Str(t), SizeW = F32(t + 0x08), SizeH = F32(t + 0x0C), Text = Str(t + 0x10), Label = Str(t + 0x18),
                    Top = Color(I32(t + 0x24)), Bottom = Color(I32(t + 0x28)), ShadowX = F32(t + 0x40), ShadowY = F32(t + 0x44),
                    ShadowTop = Color(I32(t + 0x54)), ShadowBottom = Color(I32(t + 0x58)), Flags = U32(t + 0x60),
                    CharSpace = F32(t + 0x7C), LineSpace = F32(t + 0x80),
                });

            var parts = new List<BuilPart>();
            foreach (var (_, p) in Dict(root + 0xC0))
            {
                var part = new BuilPart { Layout = Str(p) };
                int ap = Ptr(p + 0x28), an = Count(p + 0x30, 64);
                for (int j = 0; j < an; j++)
                {
                    int a = Ptr(ap + 8L * j);
                    part.Start.Add((Str(a), F32(a + 8)));
                }
                parts.Add(part);
            }

            var fits = new List<BuilFit>();
            foreach (var (_, f) in Dict(root + 0x160))
            {
                int tp = Ptr(f), tn = Count(f + 8, 16);
                fits.Add(new BuilFit(tn > 0 ? Str(tp) : "", F32(f + 0x20), F32(f + 0x24)));
            }

            var userData = new List<Dictionary<string, float>>();
            foreach (var (_, u) in Dict(root + 0x180))
            {
                var map = new Dictionary<string, float>(StringComparer.Ordinal);
                int ap = Ptr(u), an = Count(u + 8, 64);
                for (int j = 0; j < an; j++)
                {
                    int e = Ptr(ap + 8L * j), type = I32(e + 8), data = Ptr(e + 0x10);
                    map[Str(e)] = type == 1 ? F32(data) : I32(data);
                }
                userData.Add(map);
            }

            var panes = Dict(root + 0x20);
            foreach (var (name, p) in panes)
            {
                uint fl = U32(p + 0x38);
                int style = I32(p + 0x24);
                var pane = new BuilPane
                {
                    Index = l.Panes.Count, Name = name, Flags = fl, Visible = (fl & 1) != 0, Kind = (BuilPaneKind)((fl >> 7) & 7),
                    ScaleX = F32(p + 0x10), ScaleY = F32(p + 0x14), Rotation = F32(p + 0x18), X = F32(p + 0x1C), Y = F32(p + 0x20),
                    Parent = I32(p + 0x28), Width = F32(p + 0x2C), Height = F32(p + 0x30), SubtreeEnd = I32(p + 0x34),
                    OriginX = (int)((fl >> 12) & 3), OriginY = (int)((fl >> 14) & 3),
                    Alpha = style >= 0 && style < alphas.Length ? alphas[style] : 1,
                };
                int mat = I16(p + 0x3C), fit = I16(p + 0x3E), ud = I16(p + 0x40), kindIndex = U16(p + 0x42);
                if (mat >= 0 && mat < materials.Count) pane.Material = materials[mat];
                if (fit >= 0 && fit < fits.Count) pane.Fit = fits[fit];
                if (pane.Kind == BuilPaneKind.Text && kindIndex < texts.Count)
                {
                    pane.Text = texts[kindIndex];
                    if (ud >= 0 && ud < userData.Count) pane.Text.UserData = userData[ud];
                }
                if (pane.Kind == BuilPaneKind.Part && kindIndex < parts.Count) pane.Part = parts[kindIndex];
                l.Panes.Add(pane);
            }

            foreach (var (name, a) in Dict(root + 0x140)) l.Animations[name] = Animation(name, Ptr(a), l.Panes.Count);
            return l;
        }

        BuilAnimation Animation(string name, int body, int paneCount)
        {
            var anim = new BuilAnimation { Name = name, Loop = U32(body + 0x58) != 0, Frames = Count(body + 0x5C, 1 << 20) };
            int tp = Ptr(body + 8), tn = Count(body + 0x10);
            int cp = Ptr(body + 0x18), cn = Count(body + 0x20);
            int offPtr = Ptr(body + 0x28);
            int constPtr = Ptr(body + 0x38), constN = Count(body + 0x40);
            int constOffPtr = Ptr(body + 0x48);
            for (int t = 0; t < tn; t++)
            {
                int tt = Ptr(tp + 8L * t), cs = Ptr(tt);
                var b = Span(cs, 4);
                int code = b[0] | b[1] << 7 | b[2] << 14 | b[3] << 21;
                int curveStart = U16(tt + 8), constStart = U16(tt + 10), curves = d[tt + 12], consts = d[tt + 13];
                var target = new BuilTarget { Slot = code & 0x3FF, Pane = (code >> 10) & 0x1FF, Property = code >> 20, ValueType = d[tt + 14] };
                if (target.Pane >= paneCount) throw new InvalidDataException($"animation {name}: target pane {target.Pane} does not exist");
                int n = curves + consts;
                target.Offsets = new int[n]; target.Curves = new BuilCurve?[n]; target.Constants = new float[n];
                for (int j = 0; j < curves; j++)
                {
                    if (curveStart + j >= cn) throw new InvalidDataException($"animation {name}: curve {curveStart + j} does not exist");
                    int cu = Ptr(cp + 8L * (curveStart + j)), th = Ptr(cu), vh = Ptr(cu + 8);
                    int timePtr = Ptr(th + 8), keys = Count(th + 0x10), valPtr = Ptr(vh + 8), vals = Count(vh + 0x10);
                    if (vals < keys * 2) throw new InvalidDataException($"animation {name}: curve with {keys} keys and {vals} values");
                    var c = new BuilCurve { Times = new float[keys], Values = new float[keys], Slopes = new float[keys] };
                    for (int k = 0; k < keys; k++)
                    {
                        c.Times[k] = F32(timePtr + 4L * k);
                        c.Values[k] = F32(valPtr + 8L * k);
                        c.Slopes[k] = F32(valPtr + 8L * k + 4);
                    }
                    target.Offsets[j] = d[offPtr + curveStart + j];
                    target.Curves[j] = c;
                }
                for (int j = 0; j < consts; j++)
                {
                    if (constStart + j >= constN) throw new InvalidDataException($"animation {name}: constant {constStart + j} does not exist");
                    target.Offsets[curves + j] = d[constOffPtr + constStart + j];
                    target.Constants[curves + j] = F32(constPtr + 4L * (constStart + j));
                }
                anim.Targets.Add(target);
            }
            return anim;
        }
    }
}
