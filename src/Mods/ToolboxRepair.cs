using OotModStudio.Restbl;

namespace OotModStudio.Mods;

/// A model saved by Switch Toolbox is arranged in a way the game draws wrongly (stretched, streaky triangles; what
/// differs: Import.Write.BfresRelayout). Every place a model file enters a mod runs it through here: a Toolbox file is
/// rebuilt on the game's own file as template (same meshes, bones and materials), anything else is passed on untouched,
/// byte for byte. Each place shows the one line this returns, in plain words.
public static class ToolboxRepair
{
    public const string RepairedLine = "This file was saved by Switch Toolbox, which the game draws wrongly (stretched, streaky triangles). Repaired — the model itself is the same.";

    public static string FailedLine(string reason) =>
        $"This file was saved by Switch Toolbox, which the game draws wrongly (stretched, streaky triangles), and it couldn't be repaired ({reason}). " +
        "Open the game's original in Switch Toolbox, make the change again and save, or use “Use my own 3D model…”.";

    /// The finding for a model saved this way, before it is repaired: on a package being imported, or (install) on a
    /// library mod whose installed copy is repaired.
    public static string FoundLine(bool install) =>
        $"This model was saved by Switch Toolbox in a way the game draws wrongly (stretched, streaky triangles). It will be repaired when you {(install ? "install" : "import")}; the model itself doesn't change.";

    /// The install's line for the library mods' Toolbox models it repaired in the installed copies.
    public static string InstalledLine(IReadOnlyList<string> repaired) =>
        $"{repaired.Count} model(s) saved by Switch Toolbox, which the game draws wrongly (stretched, streaky triangles), were repaired in the installed copy " +
        $"({string.Join(", ", repaired.Take(4))}{(repaired.Count > 4 ? ", …" : "")}); the mods' own files are unchanged.";

    /// True for the two lines above (callers that list notes show these even when they list only problems).
    public static bool IsRepairLine(string text) => text.StartsWith("This file was saved by Switch Toolbox", StringComparison.Ordinal);

    /// Raised on every call of <see cref="RepairPlain"/> with the romfs path (tests check each entry point uses it).
    internal static event Action<string>? Ran;

    /// A decompressed BFRES in Switch Toolbox's arrangement: the "mesh codec resave" byte of the v10 header is set.
    public static bool IsToolboxArranged(byte[] plain) =>
        plain.Length > 240 && plain[0] == (byte)'F' && plain[1] == (byte)'R' && plain[2] == (byte)'E' && plain[3] == (byte)'S' && plain[239] == 1;

    /// Model files (not animation archives) are the ones looked at.
    public static bool IsModelPath(string romfsPath) =>
        romfsPath.Contains(".bfres", StringComparison.OrdinalIgnoreCase) && !romfsPath.Contains(".anim.", StringComparison.OrdinalIgnoreCase);

    /// <param name="Line">null when the file wasn't a Toolbox file (nothing to say).</param>
    public sealed record Outcome(bool WasToolbox, bool Repaired, byte[] Plain, string? Line, IReadOnlyList<string> Warnings);

    /// The default rebuild: the foreign file's meshes laid out the game's way, on the game's file as template.
    internal static byte[] Rebuild(byte[] gamePlain, byte[] foreignPlain, string romfsPath, List<string> warnings)
    {
        var req = Import.Write.BfresRelayout.Request(gamePlain, foreignPlain, romfsPath, warnings);
        var built = new Import.Write.BfresBuilder().Build(req);
        warnings.AddRange(built.Warnings);
        return built.Bfres;
    }

    /// <paramref name="plain"/> (decompressed) in, the bytes to keep out: the same array when it isn't a Toolbox file
    /// (or when the repair failed: the line then says so). <paramref name="gamePlain"/> gives the game's original
    /// (decompressed), null when there is none.
    public static Outcome RepairPlain(byte[] plain, string romfsPath, Func<byte[]?> gamePlain, Func<byte[], byte[], string, List<string>, byte[]>? rebuild = null)
    {
        Ran?.Invoke(romfsPath);
        if (!IsModelPath(romfsPath) || !IsToolboxArranged(plain)) return new(false, false, plain, null, []);
        var warnings = new List<string>();
        try
        {
            var game = gamePlain() ?? throw new InvalidOperationException("the game's own copy of this model wasn't found to rebuild it on");
            var fixedPlain = (rebuild ?? Rebuild)(game, plain, romfsPath, warnings);
            if (IsToolboxArranged(fixedPlain)) throw new InvalidOperationException("the rebuilt file is still in Switch Toolbox's arrangement");
            return new(true, true, fixedPlain, RepairedLine, warnings);
        }
        catch (Exception e) { return new(true, false, plain, FailedLine(Reason(e)), warnings); }
    }

    static string Reason(Exception e) => e.Message.TrimEnd('.');

    static bool IsZstd(byte[] d) => d.Length > 4 && d[0] == 0x28 && d[1] == 0xB5 && d[2] == 0x2F && d[3] == 0xFD;

    /// A file as stored (compressed or not) in, as stored out: a repaired file is compressed again when it came
    /// compressed (with the game's dictionary). A file that isn't a Toolbox file comes back as the same array.
    public static (byte[] Raw, Outcome Result) RepairRaw(byte[] raw, string romfsPath, GameData game, VanillaStore? vanilla,
        Func<byte[], byte[], string, List<string>, byte[]>? rebuild = null)
    {
        if (!IsModelPath(romfsPath)) { Ran?.Invoke(romfsPath); return (raw, new(false, false, raw, null, [])); }
        bool zs = IsZstd(raw);
        byte[] plain;
        try { plain = zs ? game.Decompress(raw, romfsPath) : raw; }
        catch { Ran?.Invoke(romfsPath); return (raw, new(false, false, raw, null, [])); }   // not readable: left to the other checks
        var r = RepairPlain(plain, romfsPath, () => vanilla?.Read(romfsPath) is { } v ? game.Decompress(v, romfsPath) : null, rebuild);
        if (!r.Repaired) return (raw, r with { Plain = raw });
        return (zs ? game.Compress(r.Plain, romfsPath) : r.Plain, r);
    }

    /// A file in a mod repaired where it is (the previous copy backed up first). Null line: nothing to do.
    public static Outcome RepairFile(string file, string romfsPath, Studio studio)
    {
        if (!IsModelPath(romfsPath) || !File.Exists(file)) { Ran?.Invoke(romfsPath); return new(false, false, [], null, []); }
        var raw = File.ReadAllBytes(file);
        if (!studio.HasGame) return RepairPlain(IsZstd(raw) ? [] : raw, romfsPath, () => null);
        studio.EnsureExternalStrings();
        var (bytes, r) = RepairRaw(raw, romfsPath, studio.Game, studio.Vanilla);
        if (r.Repaired)
        {
            Backups.Save(file);
            File.WriteAllBytes(file, bytes);
        }
        return r;
    }

    /// The romfs path of a file inside a mod's romfs folder ("Model/x.bfres.zs"), or of a loose file by its name.
    public static string RomfsPathOf(string file, string? romfs)
    {
        if (romfs != null)
        {
            var full = Path.GetFullPath(file); var root = Path.GetFullPath(romfs).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return full[root.Length..].Replace('\\', '/');
        }
        return "Model/" + Path.GetFileName(file);
    }
}
