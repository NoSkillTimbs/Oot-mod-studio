using OotModStudio.Nup;
using OotModStudio.Restbl;
using OotModStudio.Workspace;

namespace OotModStudio.Models;

public enum ModelKind { Model, Animation, Skeleton, Other }

public enum ModelGroup { Character, Gear, Environment }

/// A file the library can read: lives either on disk or inside a NUP dump.
public sealed class ModelEntry
{
    public required string RomfsPath { get; init; }     // e.g. "Model/Npc_Hylia_WC_Malon_Child.Npc_Hylia_WC_Malon_Child.bfres.zs"
    public required IModelSource Source { get; init; }
    public required long StoredSize { get; init; }
    /// When the file was last written (UTC ticks; a dump's entries carry the dump's own time): with the size, it says
    /// whether a kept check of the file still holds (<see cref="ModelReportCache"/>).
    public long ModifiedTicks { get; init; }
    public string? DiskPath { get; init; }
    public int NupFileIndex { get; init; } = -1;

    public string FileName => Path.GetFileName(RomfsPath);
    public string Codec => FileName.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? "zs" : FileName.EndsWith(".mc", StringComparison.OrdinalIgnoreCase) ? "mc" : "raw";

    /// "Npc_Hylia_WU_Impa" from "Npc_Hylia_WU_Impa.Npc_Hylia_WU_Impa.bfres.zs": the archive/actor the resource belongs to.
    public string Actor => FileName.Split('.')[0];

    /// Second name segment: the model inside the archive, or "anim"/"Skeleton".
    public string Part
    {
        get { var p = FileName.Split('.'); return p.Length > 2 ? p[1] : ""; }
    }

    public string Category
    {
        get { var a = Actor; int u = a.IndexOf('_'); return u > 0 ? a[..u] : a; }
    }

    public ModelKind Kind => Part switch
    {
        "anim" => ModelKind.Animation,
        "Skeleton" => ModelKind.Skeleton,
        _ when FileName.Contains(".bfres", StringComparison.OrdinalIgnoreCase) => ModelKind.Model,
        _ => ModelKind.Other,
    };

    public byte[] ReadRaw() => Source.Read(this);

    static readonly string[] CharacterPrefixes = ["Player", "Npc", "Enemy", "Animal", "Horse", "Link"];
    static readonly string[] GearPrefixes = ["Item", "Weapon", "Armor", "Shield", "Equipment"];

    /// Characters (organic, skinned actors), gear (things they wear or hold) or environment (maps, props, terrain).
    public ModelGroup Group
    {
        get
        {
            string a = Actor;
            if (a.StartsWith("Dm_", StringComparison.Ordinal))
            {
                // Cutscene clips are named Dm_<Scene>_<NNNN>_<Actor>: classify by the actor they animate.
                foreach (var p in CharacterPrefixes) if (a.Contains("_" + p + "_", StringComparison.Ordinal) || a.EndsWith("_" + p, StringComparison.Ordinal)) return ModelGroup.Character;
                foreach (var p in GearPrefixes) if (a.Contains("_" + p + "_", StringComparison.Ordinal)) return ModelGroup.Gear;
                return ModelGroup.Environment;
            }
            if (a.StartsWith("Npc_Equipment", StringComparison.Ordinal)) return ModelGroup.Gear;
            foreach (var p in CharacterPrefixes) if (a.StartsWith(p, StringComparison.Ordinal)) return ModelGroup.Character;
            foreach (var p in GearPrefixes) if (a.StartsWith(p, StringComparison.Ordinal)) return ModelGroup.Gear;
            return ModelGroup.Environment;
        }
    }
}

public interface IModelSource
{
    string Description { get; }
    IReadOnlyList<ModelEntry> Entries { get; }
    byte[] Read(ModelEntry e);
}

/// A romfs (or any folder holding Model files). Paths are made romfs-relative so they match RESTBL names.
public sealed class FolderSource : IModelSource
{
    public string Root { get; }
    public string Description => Root;
    public IReadOnlyList<ModelEntry> Entries { get; }
    public string? LayoutWarning { get; }

    public FolderSource(string folder)
    {
        Root = Path.GetFullPath(folder);
        // Work out where romfs starts so "Model/x.bfres.zs" style names come out right.
        string romfs = Root;
        string prefix = "";
        if (Path.GetFileName(Root).Equals("Model", StringComparison.OrdinalIgnoreCase)) { romfs = Path.GetDirectoryName(Root)!; }
        else if (Directory.Exists(Path.Combine(Root, "romfs"))) romfs = Path.Combine(Root, "romfs");

        var list = new List<ModelEntry>();
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(f);
            if (!name.Contains(".bfres", StringComparison.OrdinalIgnoreCase)) continue;
            string rel = Path.GetRelativePath(romfs, f).Replace('\\', '/');
            if (rel.StartsWith("../", StringComparison.Ordinal)) rel = Path.GetRelativePath(Root, f).Replace('\\', '/');
            if (!rel.Contains('/'))
            {
                // A loose bfres sitting at the romfs root: the game only loads these from Model/.
                prefix = "Model/";
                rel = prefix + rel;
            }
            var fi = new FileInfo(f);
            list.Add(new ModelEntry { RomfsPath = rel, Source = this, StoredSize = fi.Length, ModifiedTicks = fi.LastWriteTimeUtc.Ticks, DiskPath = f });
        }
        list.Sort((a, b) => string.CompareOrdinal(a.RomfsPath, b.RomfsPath));
        Entries = list;
        if (prefix.Length > 0)
            LayoutWarning = $"{Root} holds .bfres files directly. The game loads them from romfs/Model/, so they are listed as Model/<file>. " +
                            "Put them in <mod>/romfs/Model/ before building a RESTBL or installing the mod.";
    }

    public byte[] Read(ModelEntry e) => File.ReadAllBytes(e.DiskPath!);
}

/// The romfs inside a game dump (a .nup read without extracting, or a romfs folder). Base is layered under updates (newest wins).
public sealed class NupSource : IModelSource, IDisposable
{
    public NupReader Reader { get; }
    public string Description => Reader.FilePath;
    public IReadOnlyList<ModelEntry> Entries { get; }
    readonly object _lock = new();

    public NupSource(string nupPath, bool modelsOnly = true) : this(new NupReader(nupPath), modelsOnly) { }

    public NupSource(NupReader reader, bool modelsOnly)
    {
        Reader = reader;
        long ticks = reader.IsFolder ? 0 : File.GetLastWriteTimeUtc(Reader.FilePath).Ticks;
        var layered = new Dictionary<string, ModelEntry>(StringComparer.Ordinal);
        foreach (var p in Reader.Packages.Where(p => p.HasRomFs && p.Kind is 0 or 1).OrderBy(p => p.Kind).ThenBy(p => p.Version))
        {
            uint dir = p.RomFsDir;
            string pre = "";
            if (modelsOnly) { if (Reader.ResolveDir(p.RomFsDir, "Model") is { } m) { dir = m; pre = "Model"; } else continue; }
            foreach (var (idx, rel) in Reader.GatherFiles(dir, pre))
                layered[rel] = new ModelEntry { RomfsPath = rel, Source = this, StoredSize = (long)Reader.Files[idx].Size, ModifiedTicks = Reader.IsFolder ? Reader.Files[idx].ModifiedTicks : ticks, NupFileIndex = idx };
        }
        Entries = layered.Values.OrderBy(e => e.RomfsPath, StringComparer.Ordinal).ToList();
    }

    public byte[] Read(ModelEntry e) { lock (_lock) return Reader.ReadFile(e.NupFileIndex); }

    public void Dispose() => Reader.Dispose();
}

/// Several sources shown as one list (Models tab). Entries keep their own source for reading.
public sealed class MultiSource : IModelSource
{
    readonly List<IModelSource> _sources = [];
    List<ModelEntry> _entries = [];
    public IReadOnlyList<IModelSource> Sources => _sources;
    public string Description => $"{_sources.Count} source(s)";
    public IReadOnlyList<ModelEntry> Entries => _entries;
    public void Add(IModelSource s) { _sources.Add(s); Rebuild(); }
    public void Remove(IModelSource s) { _sources.Remove(s); Rebuild(); }
    void Rebuild() => _entries = _sources.SelectMany(s => s.Entries).OrderBy(e => e.RomfsPath, StringComparer.Ordinal).ToList();
    public byte[] Read(ModelEntry e) => e.Source.Read(e);
}

public sealed class ModelReport
{
    public required ModelEntry Entry { get; init; }
    public BfresInfo? Bfres { get; set; }
    public MeshCodecInfo? MeshCodec { get; set; }
    public VanillaState? State { get; set; }
    public uint? VanillaRestbl { get; set; }
    public uint? RequiredRestbl { get; set; }
    public uint DictionaryId { get; set; }
    public int PlainSize { get; set; }
    public string? Error { get; set; }
    /// Restored from <see cref="ModelReportCache"/>: the list's columns only (the file's BFRES summary isn't kept).
    public bool FromCache { get; init; }

    /// Only changed files get a RESTBL entry (the generator skips files whose checksum is vanilla), and the
    /// calculator's estimate includes a safety margin, so vanilla files are never flagged.
    public bool NeedsRestbl => State != VanillaState.Vanilla && RequiredRestbl is > 0 && (VanillaRestbl == null || RequiredRestbl > VanillaRestbl);
}

public static class ModelAnalyzer
{
    public static ModelReport Analyze(ModelEntry e, GameData? game, int version)
    {
        var r = new ModelReport { Entry = e };
        try
        {
            var raw = e.ReadRaw();
            byte[] plain = raw;
            if (e.Codec == "zs")
            {
                r.DictionaryId = GameData.FrameDictionaryId(raw);
                plain = game?.Decompress(raw, e.RomfsPath) ?? throw new InvalidOperationException("No game data loaded, so .zs files can't be decompressed.");
            }
            r.PlainSize = plain.Length;
            if (BfresInfo.IsBfres(plain)) r.Bfres = BfresInfo.Parse(plain);
            else if (MeshCodecInfo.IsMcpk(plain)) r.MeshCodec = MeshCodecInfo.Parse(plain);
            if (game != null)
            {
                r.State = game.Compare(e.RomfsPath, plain, version);
                r.VanillaRestbl = game.VanillaSize(e.RomfsPath, version);
                uint req = game.RequiredSize(e.RomfsPath, plain);
                r.RequiredRestbl = req == 0 ? null : req;
            }
        }
        catch (Exception ex) { r.Error = ex.Message; }
        return r;
    }

    /// Checks every entry: as many at once as the disk they are on takes (<see cref="Throttle.Disk"/>: one at a time
    /// on a hard disk), below the window's priority. It used to use every core whatever the disk, at every start.
    public static List<ModelReport> AnalyzeAll(IEnumerable<ModelEntry> entries, GameData? game, int version, IProgress<(int, int)>? progress = null, CancellationToken ct = default)
    {
        var arr = entries.ToArray();
        var res = new ModelReport[arr.Length];
        if (arr.Length == 0) return [];
        int done = 0;
        string? where = arr[0].DiskPath ?? arr[0].Source.Description;
        using (Throttle.Lowered())
            Parallel.For(0, arr.Length, Throttle.DiskOptions(where, ct), i =>
            {
                res[i] = Analyze(arr[i], game, version);
                progress?.Report((Interlocked.Increment(ref done), arr.Length));
            });
        return res.ToList();
    }
}
