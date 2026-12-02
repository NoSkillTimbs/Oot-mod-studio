using OotModStudio.Import.Materials;
using OotModStudio.Import.Write;
using Syroot.NintenTools.NSW.Bntx.GFX;

namespace OotModStudio.Import.Source;

/// A texture file (.dds, or any image the import reads) made into a game texture, <c>Tex/&lt;name&gt;.bntx.zs</c>:
/// decoded by <see cref="ImageFiles"/> (DDS BC1-BC5/BC7 and uncompressed), encoded BC7 with mipmaps. When the name is a
/// game texture, the new one takes that texture's colour space (sRGB or linear) and channel layout (a normal map's
/// X/Y in R and A, say), so the game's shaders read it the same way.
public static class TextureFileImport
{
    /// Files dropped or passed to the CLI as a texture to add: DDS, plus the usual image types.
    public static bool IsTextureFile(string path) => FileIdentification.IsImageFile(path);

    /// The texture built from a file. <see cref="Plain"/> is the .bntx before packing; <see cref="RomfsPath"/> is where it goes.
    public sealed record Result(string Name, string RomfsPath, byte[] Plain, int Width, int Height, bool Srgb, string? GameFormat, List<string> Notes);

    /// The texture name for a file: its name without extensions ("Malon_Alb.bntx.dds" → "Malon_Alb").
    public static string NameFor(string file)
    {
        string n = Path.GetFileName(file);
        n = Path.GetFileNameWithoutExtension(n);
        if (n.EndsWith(".bntx", StringComparison.OrdinalIgnoreCase)) n = n[..^5];
        return n;
    }

    /// Whether a texture of this name is colour (sRGB) when there is no game texture to go by: maps of data (normals,
    /// roughness, masks, AO) are linear.
    public static bool GuessSrgb(string name) => ColourPipeline.IsSrgb(ColourPipeline.UseFromName(name, out _));

    /// Builds the texture. <paramref name="gamePlain"/> reads a romfs file from the game, unpacked (null: no game to compare with).
    public static Result Build(string file, string? name = null, Func<string, byte[]?>? gamePlain = null)
    {
        var img = ImageFiles.Load(file, out var error) ?? throw new InvalidDataException($"Couldn't read {Path.GetFileName(file)}: {error}");
        var r = Build(img, name ?? NameFor(file), gamePlain);
        // a DDS says its own colour space (DX10 *_SRGB formats): said when it isn't the one the texture is written in
        if (Path.GetExtension(file).Equals(".dds", StringComparison.OrdinalIgnoreCase) && ImageFiles.DdsColourSpace(File.ReadAllBytes(file)) is { } dds)
        {
            if (dds.Srgb is { } ds && ds != r.Srgb)
                r.Notes.Add($"the DDS file is {dds.Format} ({(ds ? "sRGB colour" : "linear data")}) but {r.Name} is written as {(r.Srgb ? "sRGB colour" : "linear data")} (the game's texture / its name decides); its bytes are kept as they are");
            if (dds.Mips > 1) r.Notes.Add($"the DDS file's own {dds.Mips - 1} smaller level(s) are not used: the app makes them again in linear light");
        }
        return r;
    }

    public static Result Build(RgbaImage img, string name, Func<string, byte[]?>? gamePlain = null)
    {
        string rp = $"Tex/{name}.bntx.zs";
        var notes = new List<string>();
        var use = ColourPipeline.UseFromName(name, out bool known);
        bool guessed = !known;
        bool srgb = ColourPipeline.IsSrgb(use);
        byte[] chans = [BntxBuilder.R, BntxBuilder.G, BntxBuilder.B, BntxBuilder.A];
        string? gameFormat = null;
        byte[] rgba = img.Rgba;
        if (gamePlain?.Invoke(rp) is { } game)
        {
            try
            {
                var tex = Preview.Textures.TextureDecoder.ParseBntx(game).Textures[0];
                uint fmt = (uint)tex.Format;
                gameFormat = Preview.Textures.TextureDecoder.FormatName(fmt);
                srgb = (fmt & 0xFF) == 0x06;   // nn::gfx: the low byte 06 is the sRGB variant
                // the game's colour space wins; the name keeps saying which linear kind (normals are renormalised)
                if (srgb != ColourPipeline.IsSrgb(use)) use = srgb ? TextureUse.Colour : TextureUse.Data;
                guessed = false;
                if (tex.Width != img.W || tex.Height != img.H) notes.Add($"the game's {name} is {tex.Width}x{tex.Height}; this one is {img.W}x{img.H} (fine: UVs don't depend on the size)");
                byte[] sel = [Sel(tex.ChannelRed), Sel(tex.ChannelGreen), Sel(tex.ChannelBlue), Sel(tex.ChannelAlpha)];
                if (!sel.SequenceEqual(chans))
                {
                    // store each colour where the game's selector reads it from, then keep the game's selectors
                    rgba = Unselect(img.Rgba, sel, out var unused);
                    chans = sel;
                    notes.Add($"laid out like the game's {name} (channels {string.Join(",", sel.Select(ChanName))}){(unused.Length > 0 ? $"; its {string.Join("/", unused)} is not read by the game" : "")}");
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
            { notes.Add($"the game's {name} couldn't be read ({e.Message}); written as {(srgb ? "colour (sRGB)" : "linear data")}"); }
        }
        else if (gamePlain != null)
            notes.Add($"{name} is not one of the game's textures: nothing uses it until a material names it");
        var layout = chans;
        // a texture file has no material: what its alpha means isn't known, so it is kept as data (colour untouched)
        var prepared = ColourPipeline.Prepare(new TextureRequest(name, img, use, AlphaUse.Data)
        {
            Channels = chans, UseGuessed = guessed, AlphaKnown = false,
            // the mips are made from the image as the shader reads it, then each level is laid out like the game's
            Store = ReferenceEquals(rgba, img.Rgba) ? null : px => Unselect(px, layout, out _),
        });
        notes.Add(prepared.Note);
        notes.AddRange(prepared.Lossy);
        return new Result(name, rp, prepared.Bntx, img.W, img.H, srgb, gameFormat, notes);
    }

    static byte Sel(ChannelType c) => c switch
    {
        ChannelType.Zero => BntxBuilder.Zero, ChannelType.One => BntxBuilder.One, ChannelType.Red => BntxBuilder.R,
        ChannelType.Green => BntxBuilder.G, ChannelType.Blue => BntxBuilder.B, _ => BntxBuilder.A,
    };

    static string ChanName(byte c) => c switch { 0 => "0", 1 => "1", 2 => "R", 3 => "G", 4 => "B", _ => "A" };

    /// The stored pixels that, read through <paramref name="sel"/>, give <paramref name="rgba"/>. Channels no selector
    /// reads are filled with 255 (and named in <paramref name="dropped"/> when the image had something there).
    internal static byte[] Unselect(byte[] rgba, byte[] sel, out string[] dropped)
    {
        var o = new byte[rgba.Length];
        var src = new int[4] { -1, -1, -1, -1 };   // stored channel -> output channel it comes from
        for (int i = 0; i < 4; i++) if (sel[i] >= BntxBuilder.R && src[sel[i] - BntxBuilder.R] < 0) src[sel[i] - BntxBuilder.R] = i;
        var lost = new List<string>();
        string[] names = ["red", "green", "blue", "alpha"];
        for (int i = 0; i < 4; i++)
        {
            if (Array.IndexOf(src, i) >= 0) continue;
            if (sel[i] is BntxBuilder.Zero or BntxBuilder.One && Varies(rgba, i)) lost.Add(names[i]);
        }
        for (int p = 0; p < rgba.Length; p += 4)
            for (int c = 0; c < 4; c++) o[p + c] = src[c] >= 0 ? rgba[p + src[c]] : (byte)255;
        dropped = [.. lost];
        return o;

        static bool Varies(byte[] px, int c)
        {
            byte first = px[c];
            int step = 4 * Math.Max(1, px.Length / 4 / 65536);   // up to 65536 texels looked at
            for (int p = c; p < px.Length; p += step) if (px[p] != first) return true;
            return false;
        }
    }
}
