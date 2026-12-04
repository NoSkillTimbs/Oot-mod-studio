using OotModStudio.Models;
using OotModStudio.Restbl;
using RestblCalculator.Core;

namespace OotModStudio.Workspace;

/// A mod folder laid out the way emulators and the RESTBL Calculator expect: &lt;mod&gt;/romfs/...
public sealed class ModWorkspace
{
    public string Root { get; }
    public string Romfs => Path.Combine(Root, "romfs");
    public string ModelDir => Path.Combine(Romfs, "Model");

    public ModWorkspace(string root)
    {
        root = Path.GetFullPath(root);
        // Accept the romfs folder itself too.
        if (Path.GetFileName(root).Equals("romfs", StringComparison.OrdinalIgnoreCase)) root = Path.GetDirectoryName(root)!;
        Root = root;
    }

    public void EnsureLayout()
    {
        RomfsDump.Refuse(Romfs);
        Directory.CreateDirectory(ModelDir);
    }

    public string PathFor(string romfsPath) => Path.Combine(Romfs, romfsPath.Replace('/', Path.DirectorySeparatorChar));

    /// Copies vanilla resources (from a folder or straight out of a NUP) into the mod at their romfs path.
    public List<string> Add(IEnumerable<ModelEntry> entries, bool overwrite = false)
    {
        EnsureLayout();
        var written = new List<string>();
        foreach (var e in entries)
        {
            string dest = PathFor(e.RomfsPath);
            if (File.Exists(dest) && !overwrite) continue;
            if (File.Exists(dest)) Mods.Backups.Save(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, e.ReadRaw());
            written.Add(dest);
        }
        return written;
    }

    /// Installs an edited file (e.g. saved from Switch Toolbox somewhere else): models into romfs/Model, textures into
    /// romfs/Tex, each packed the way the game reads it (a plain .bfres/.bntx is compressed, a .zs repacked when its
    /// dictionary is wrong). Other file types are refused: the game would never load them from romfs/Model.
    /// A model saved by Switch Toolbox is repaired on the way in (Mods.ToolboxRepair; needs <paramref name="vanilla"/>
    /// for the game's original): the line to show is added to <paramref name="said"/>.
    public string Install(string file, GameData? game, Mods.VanillaStore? vanilla = null, List<string>? said = null)
    {
        EnsureLayout();
        string name = Path.GetFileName(file);
        byte[] data = File.ReadAllBytes(file);
        bool model = name.EndsWith(".bfres", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase);
        bool texture = name.EndsWith(".bntx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bntx.zs", StringComparison.OrdinalIgnoreCase);
        if (!model && !texture) throw new InvalidOperationException($"{name} isn't a model (.bfres) or texture (.bntx); add it to the mod's romfs folder by hand, under the game's own folder for it.");
        string folder = model ? "Model" : "Tex";
        if (model && game != null)
        {
            string rp = "Model/" + (name.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? name : name + ".zs");
            var (fixedRaw, r) = Mods.ToolboxRepair.RepairRaw(data, rp, game, vanilla);
            data = fixedRaw;
            if (r.Line != null) said?.Add(r.Line);
        }
        if (!name.EndsWith(".zs", StringComparison.OrdinalIgnoreCase))
        {
            if (game == null) throw new InvalidOperationException($"Game data is needed to compress {name} into {name}.zs");
            name += ".zs";
            data = game.Compress(data, folder + "/" + name);
        }
        else if (game?.RepackIfWrongDictionary(data, folder + "/" + name) is { } repacked) data = repacked;
        string dest = Path.Combine(Path.GetDirectoryName(ModelDir)!, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        Mods.Backups.Save(dest);
        File.WriteAllBytes(dest, data);
        return dest;
    }

    /// Switch Toolbox saves .zs files with plain zstd (no dictionary). The game reads those, but recompressing
    /// with the game's own dictionary keeps files small and byte-for-byte in the vanilla format.
    public List<(string File, long Before, long After)> RecompressWithGameDictionary(GameData game)
    {
        var res = new List<(string, long, long)>();
        if (!Directory.Exists(Romfs)) return res;
        foreach (var f in Directory.EnumerateFiles(Romfs, "*.zs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(Romfs, f).Replace('\\', '/');
            if (rel.StartsWith("System/Resource/", StringComparison.Ordinal) || rel == "Pack/ZsDic.pack.zs") continue;
            var raw = File.ReadAllBytes(f);
            if (GameData.FrameDictionaryId(raw) != 0) continue;
            var plain = game.Decompress(raw, rel);
            var again = game.Compress(plain, rel);
            if (GameData.FrameDictionaryId(again) == 0) continue;
            Mods.Backups.Save(f);
            File.WriteAllBytes(f, again);
            res.Add((rel, raw.Length, again.Length));
        }
        return res;
    }

    public RestblResult BuildRestbl(GameData game, int? version = null, bool write = true, IProgress<(int Done, int Total)>? progress = null)
    {
        int v = version ?? game.Generator.DefaultVersion(Romfs);
        return game.Generator.Generate(Root, v, write, progress);
    }
}
