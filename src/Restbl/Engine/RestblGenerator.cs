using System.Text.RegularExpressions;
using OotModStudio.Restbl;
using RSTBSharp;

// Adapted from BladesawStudios/RSTBTool's RestblCalculator.Core (AGPL-3.0): see Game.cs and Sarc.cs.
namespace RestblCalculator.Core;

/// Works out (and writes) a mod's size table. The files are read by <see cref="RestblScan"/>, the same for an install.
public sealed partial class RestblGenerator(GameData data)
{
    public Game Game => data.Game;
    public IReadOnlyList<int> Versions => data.Versions;
    public int Latest => data.Latest;

    public static string VersionName(int version) => $"{version / 100}.{version / 10 % 10}.{version % 10}";

    public string TableName(int version) => data.Game.TableName(version);

    /// The game version in a file's name ("….Product.111.…"), or null.
    public static int? FileVersion(string path) => ProductVersion().Match(Path.GetFileName(path)) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    /// The version of the one size table the mod has, else the newest.
    public int DefaultVersion(string romfs)
    {
        string dir = Path.Combine(romfs, "System", "Resource");
        var own = !Directory.Exists(dir) ? [] : Directory.GetFiles(dir, "ResourceSizeTable.Product.*.rsizetable.zs").Select(FileVersion).OfType<int>().Where(v => Versions.Contains(v)).ToArray();
        return own.Length == 1 ? own[0] : Latest;
    }

    public IReadOnlyList<ModResult> GenerateAll(IReadOnlyList<string> mods, int? version, bool write = true) => [.. mods.Select(mod =>
    {
        try
        {
            if (mods.Count > 1 && Game.Detect(mod) is { } other && other != Game.Id) return new ModResult(mod, null, $"This looks like a {NameOf(other)} mod, so it was left alone.", null);
            return new ModResult(mod, Generate(mod, version ?? DefaultVersion(Game.FindRoots(mod).Main), write), null, null);
        }
        catch (Exception e) { return new ModResult(mod, null, null, e.Message); }
    })];

    static string NameOf(string id) => id == "totk" ? "Tears of the Kingdom" : id == "botw" ? "Breath of the Wild" : id;

    public RestblResult Generate(string mod, int version, bool write = true, IProgress<(int Done, int Total)>? progress = null)
    {
        var r = RestblScan.Generate(data, version, mod, null, out _, progress);
        if (Game.Detect(mod) is { } other && other != Game.Id)
            r = r with { Warnings = [$"This looks like a {NameOf(other)} mod, but the table is for {Game.Name}.", .. r.Warnings] };
        if (!write || !r.Changed) return r;
        var table = ResourceSizeTable.FromBinary(data.Table(version).ToBinary());
        foreach (var e in r.Entries)
            if (e.Removed) table.Remove(e.Name);
            else if (!table.TryGetSize(e.Name, out var now) || now < e.Size) table.SetSize(e.Name, e.Size);
        string file = Path.Combine(r.Romfs, "System", "Resource", TableName(version));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, Game.CompressTable(table.ToBinary()));
        return r with { Written = file };
    }

    [GeneratedRegex(@"\.Product\.(\d{3})\.")]
    private static partial Regex ProductVersion();
}
