using System.Numerics;
using System.Text.Json;

namespace OotModStudio.Import.Source.N64;

/// What a ModLoader64 play-as mod says about its model outside the .zobj: the mod's package.json
/// ("zzplayas" -> "OOT" -> "colors"). The mod's script writes those colours over the game's tunic colour table while
/// the model is worn (ootscript: 0x800F7AD8 + tunic * 3), and the game draws Link with the worn tunic's colour as the
/// environment colour: every part whose combiner multiplies by ENVIRONMENT takes it. A model made for a recoloured
/// Kokiri tunic (an N64 import: FF1600, a red jacket) is that colour in the game it was made for, not Kokiri green.
public static class PlayAsMod
{
    public const string PackageFile = "package.json";

    /// The vanilla tunic colours (z_player_lib.c sTunicColors).
    public static readonly Vector3 KokiriGreen = new(30 / 255f, 105 / 255f, 27 / 255f);
    public static readonly Vector3 GoronRed = new(100 / 255f, 20 / 255f, 0);
    public static readonly Vector3 ZoraBlue = new(0, 60 / 255f, 100 / 255f);

    /// The import option's words (off by default): the tunic colours a play-as mod's package.json sets, instead of the
    /// game's green / red / blue.
    public const string OptionWords = "Use the play-as mod's own tunic colours";

    /// The colour of each tunic for an import: the game's own, or the mod's where it sets one and the option is on.
    public static (Vector3 Kokiri, Vector3 Goron, Vector3 Zora) Tunics(TunicColours? mod, bool playAsColours) =>
        playAsColours && mod != null ? (mod.Kokiri ?? KokiriGreen, mod.Goron ?? GoronRed, mod.Zora ?? ZoraBlue) : (KokiriGreen, GoronRed, ZoraBlue);

    /// The tunic colours a mod sets (null: that tunic keeps the game's colour) and the file that says so.
    public sealed record TunicColours(Vector3? Kokiri, Vector3? Goron, Vector3? Zora, string From);

    /// The name a pak's package.json gets beside a model unpacked from it ("&lt;model file&gt;.package.json": several
    /// paks unpack into folders of their own, but a mod's source copy may hold other .json files).
    public static string PackageBeside(string zobj) => zobj + "." + PackageFile;

    /// The package.json that goes with a model file: "&lt;file&gt;.package.json" or package.json in its folder, else
    /// the same beside the original a mod's source copy was made from (<see cref="FileIdentification.OriginOf"/>).
    public static string? FindPackage(string zobj)
    {
        try
        {
            zobj = Path.GetFullPath(zobj);
            foreach (var model in new[] { zobj, FileIdentification.OriginOf(zobj) })
            {
                if (model == null) continue;
                if (File.Exists(PackageBeside(model))) return PackageBeside(model);
                if (Path.GetDirectoryName(model) is { } dir && File.Exists(Path.Combine(dir, PackageFile))) return Path.Combine(dir, PackageFile);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    /// The tunic colours of the mod a model file belongs to. Null: no package.json with it, it isn't a play-as mod's,
    /// or it sets no colour.
    public static TunicColours? Read(string zobj)
    {
        if (FindPackage(zobj) is not { } package) return null;
        try { return Parse(File.ReadAllText(package), package); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// Reads "zzplayas"."OOT"."colors" ({"kokiri": "FF1600", "goron": "", ...}). Null when the text isn't a play-as
    /// package or no colour is set.
    public static TunicColours? Parse(string json, string from)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("zzplayas", out var zz) || zz.ValueKind != JsonValueKind.Object) return null;
            if (!zz.TryGetProperty("OOT", out var oot) || oot.ValueKind != JsonValueKind.Object) return null;
            if (!oot.TryGetProperty("colors", out var c) || c.ValueKind != JsonValueKind.Object) return null;
            Vector3? Colour(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Hex(v.GetString()) : null;
            var t = new TunicColours(Colour("kokiri"), Colour("goron"), Colour("zora"), from);
            return t.Kokiri == null && t.Goron == null && t.Zora == null ? null : t;
        }
        catch (JsonException) { return null; }
    }

    /// "RRGGBB" (with or without #) as a colour; null for anything else (the scripts skip an empty string).
    public static Vector3? Hex(string? text)
    {
        string s = (text ?? "").Trim().TrimStart('#');
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return null;
        return new Vector3(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..], 16)) / 255f;
    }

    public static string Hex(Vector3 c) => $"{(int)MathF.Round(c.X * 255):X2}{(int)MathF.Round(c.Y * 255):X2}{(int)MathF.Round(c.Z * 255):X2}";
}
