using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Source.N64;

/// A ModLoader64 mod archive (.pak, made by its "MLPublish"): the mod's folder packed as one file. Layout (big endian):
/// <c>"ModLoader64\0"</c>, a count word (byte 0x0F = format version, 3 in every pak seen), then one 16-byte entry per
/// file: 4-char kind ("DEFL" = zlib-compressed, "UNCO" = stored), name offset, data start, data end. Names are UTF-8
/// paths ending in 0xFF, packed after the entry table; the data follows; a signature block ("MLPublish", "MLVerify")
/// ends the file. The play-as models inside are N64 .zobj files, read by <see cref="ZobjReader"/>.
public sealed class Ml64Pak
{
    public const string Magic = "ModLoader64";

    /// One file in the pak. <see cref="Path"/> is the path as packed, '/'-separated, starting with the mod's folder.
    public sealed record Entry(string Path, bool Compressed, int Start, int End)
    {
        /// The path without the mod's own top folder ("Adult_Model/skin.zobj" → "skin.zobj").
        public string Inner => Path.IndexOf('/') is int i and >= 0 ? Path[(i + 1)..] : Path;
        public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();
    }

    public string File { get; }
    public IReadOnlyList<Entry> Entries { get; }
    readonly byte[] _data;

    Ml64Pak(string file, byte[] data, List<Entry> entries) { File = file; _data = data; Entries = entries; }

    /// True for a file that starts with the ModLoader64 pak magic (any extension: the check is the bytes).
    public static bool IsPak(string file)
    {
        try
        {
            if (!System.IO.File.Exists(file)) return false;
            using var f = System.IO.File.OpenRead(file);
            var head = new byte[12];
            return f.Read(head, 0, 12) == 12 && IsPak(head);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static bool IsPak(ReadOnlySpan<byte> head) => head.Length >= 12 && Encoding.ASCII.GetString(head[..11]) == Magic && head[11] == 0;

    public static Ml64Pak Open(string file) => Parse(System.IO.File.ReadAllBytes(file), Path.GetFullPath(file));

    public static Ml64Pak Parse(byte[] d, string file = "")
    {
        string name = Path.GetFileName(file);
        if (!IsPak(d)) throw new InvalidDataException($"{name} is not a ModLoader64 pak (no \"ModLoader64\" header).");
        if (d.Length < 32) throw new InvalidDataException($"{name}: the pak is empty.");
        // the entry table runs up to where the first name starts; the count word agrees in every pak seen, but the
        // table's own end is what the reader needs
        int firstName = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(20));
        if (firstName < 32 || firstName > d.Length || (firstName - 16) % 16 != 0) throw new InvalidDataException($"{name}: the pak's file table is damaged.");
        int count = (firstName - 16) / 16;
        var entries = new List<Entry>(count);
        for (int k = 0; k < count; k++)
        {
            int o = 16 + 16 * k;
            string kind = Encoding.ASCII.GetString(d, o, 4);
            int nameAt = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(o + 4));
            int start = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(o + 8));
            int end = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(o + 12));
            if (kind is not ("DEFL" or "UNCO")) throw new InvalidDataException($"{name}: file {k + 1} is stored as \"{kind}\", which this reader doesn't know.");
            if (nameAt < firstName || nameAt >= d.Length || start < nameAt || end < start || end > d.Length)
                throw new InvalidDataException($"{name}: file {k + 1}'s place in the pak is out of range.");
            int nameEnd = Array.IndexOf(d, (byte)0xFF, nameAt, start - nameAt);
            if (nameEnd < 0) nameEnd = start;
            string path = Encoding.UTF8.GetString(d, nameAt, nameEnd - nameAt).Replace('\\', '/');
            entries.Add(new Entry(path, kind == "DEFL", start, end));
        }
        return new Ml64Pak(file, d, entries);
    }

    /// The bytes of one file, unpacked.
    public byte[] Read(Entry e)
    {
        var raw = _data.AsSpan(e.Start, e.End - e.Start).ToArray();
        if (!e.Compressed) return raw;
        using var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
        using var o = new MemoryStream(raw.Length * 3);
        z.CopyTo(o);
        return o.ToArray();
    }

    /// The files as ModLoader64 unpacks them: one per path, the last copy of a path packed more than once (it unpacks
    /// in order, so later copies overwrite; some paks hold their folder several times over), in first-seen order.
    public IReadOnlyList<Entry> Files
    {
        get
        {
            var last = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var e in Entries) { if (!last.ContainsKey(e.Path)) order.Add(e.Path); last[e.Path] = e; }
            return order.Select(p => last[p]).ToList();
        }
    }

    /// How many entries are earlier copies of a path packed again (not unpacked by ModLoader64).
    public int Duplicates => Entries.Count - Files.Count;

    /// The models the import can read: the N64 object files (.zobj). Emote .bin files are animations, sounds
    /// .ogg, the rest is the mod's script.
    public IReadOnlyList<Entry> Models => Files.Where(e => e.Extension == ".zobj").ToList();

    /// The pictures packed in the pak (the mod's icon and menu tiles, sometimes textures).
    public IReadOnlyList<Entry> Images => Files.Where(e => Materials.ImageFiles.Extensions.Contains(e.Extension)).ToList();

    /// A short description of a model entry for a list: its path in the pak and, when its play-as header says so,
    /// which Link it replaces ("adult", "child") and its size.
    public string Describe(Entry e)
    {
        string what = e.Inner;
        try
        {
            var bytes = Read(e);
            if (IsEquipment(bytes)) return $"{what} (equipment, {bytes.Length / 1024:N0} KB: {EquipmentNotReadable})";
            var pa = ZobjReader.ReadPlayAs(bytes);
            string age = pa?.Age switch { N64Skeleton.LinkAge.Adult => "adult Link", N64Skeleton.LinkAge.Child => "child Link", _ => "" };
            return age.Length > 0 ? $"{what} ({age}, {bytes.Length / 1024:N0} KB)" : $"{what} ({bytes.Length / 1024:N0} KB)";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return $"{what} (unreadable: {ex.Message})"; }
    }

    /// A ModLoader64 equipment object (a sword or shield with an "EQUIPMANIFEST"), not a play-as model.
    public static bool IsEquipment(byte[] zobj) => zobj.AsSpan().IndexOf("EQUIPMANIFEST"u8) >= 0;

    /// What `pak list` and the import say of an equipment object (<see cref="IsEquipment"/>).
    public const string EquipmentNotReadable = "the import can't read equipment models yet";

    /// The model entry <paramref name="wanted"/> names: its full path, its path inside the mod's folder, or its file
    /// name when only one model has that name (case-insensitive). Null when nothing matches.
    public Entry? FindModel(string wanted)
    {
        wanted = wanted.Replace('\\', '/');
        var models = Models;
        return models.FirstOrDefault(e => e.Path.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            ?? models.FirstOrDefault(e => e.Inner.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            ?? (models.Where(e => Path.GetFileName(e.Path).Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);
    }

    /// The name a model gets once unpacked: "<pak> - <model>.zobj", with its folders inside the pak when two models
    /// share a file name ("Flonne - Tunic2 FlonnePlayas.zobj").
    public string ExtractedName(Entry e)
    {
        string pak = Path.GetFileNameWithoutExtension(File);
        string inner = Files.Count(x => x.Extension == e.Extension && Path.GetFileName(x.Path).Equals(Path.GetFileName(e.Path), StringComparison.OrdinalIgnoreCase)) > 1
            ? e.Inner.Replace('/', ' ')
            : Path.GetFileName(e.Path);
        string stem = Path.GetFileNameWithoutExtension(inner);
        string name = stem.StartsWith(pak, StringComparison.OrdinalIgnoreCase) ? inner : $"{pak} - {inner}";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    /// Unpacks one entry into <paramref name="folder"/> (created) under <see cref="ExtractedName"/>; an identical file
    /// already there is kept. Returns its path.
    public string Extract(Entry e, string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, ExtractedName(e));
        var bytes = Read(e);
        if (!(System.IO.File.Exists(path) && new FileInfo(path).Length == bytes.Length && System.IO.File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)))
        {
            string tmp = path + ".part";
            System.IO.File.WriteAllBytes(tmp, bytes);
            System.IO.File.Move(tmp, path, true);
        }
        // a model takes the mod's package.json with it (PlayAsMod: the tunic colours the mod sets), under a name of
        // its own beside it; a pak without one leaves no stale copy
        if (e.Extension == ".zobj")
        {
            string beside = PlayAsMod.PackageBeside(path);
            string top = e.Path.IndexOf('/') is int i and >= 0 ? e.Path[..(i + 1)] : "";
            var package = Files.FirstOrDefault(x => x.Path.Equals(top + PlayAsMod.PackageFile, StringComparison.OrdinalIgnoreCase));
            if (package != null) System.IO.File.WriteAllBytes(beside, Read(package));
            else if (System.IO.File.Exists(beside)) System.IO.File.Delete(beside);
        }
        return path;
    }

    /// The folder a pak's files are unpacked into: one per pak content, under the studio's local data.
    public static string CacheFolder(string pakFile)
    {
        var fi = new FileInfo(pakFile);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")))[..12];
        return Path.Combine(FolderForTests ?? Path.Combine(AppPaths.Local, "pak_cache"), $"{Path.GetFileNameWithoutExtension(pakFile)}-{key}");
    }

    /// A test run's own folder for unpacked paks (the tests' module initializer sets it; null: %LOCALAPPDATA%\OotModStudio\pak_cache).
    internal static string? FolderForTests;

    /// Unpacks the model to import from a pak: <paramref name="entry"/> when given (see <see cref="FindModel"/>),
    /// else the only one. With several and none named, the first is taken and <paramref name="note"/> lists them all.
    public static string ExtractModel(string pakFile, string? entry, out string? note)
    {
        note = null;
        var pak = Open(pakFile);
        var models = pak.Models;
        if (models.Count == 0)
            throw new InvalidDataException($"{Path.GetFileName(pakFile)} holds no model (.zobj) to import" +
                (pak.Entries.Any(e => e.Extension == ".bin") ? "; its .bin files are emote animations." : "."));
        Entry pick;
        if (entry != null)
            pick = pak.FindModel(entry) ?? throw new ArgumentException($"{Path.GetFileName(pakFile)} has no model \"{entry}\". Its models: {string.Join(", ", models.Select(m => m.Inner))}");
        else
        {
            pick = models[0];
            if (models.Count > 1) note = $"{Path.GetFileName(pakFile)} holds {models.Count} models; importing {pick.Inner}. The others: {string.Join(", ", models.Skip(1).Select(m => m.Inner))}";
        }
        return pak.Extract(pick, CacheFolder(pakFile));
    }

    /// Writes a pak (the layout MLPublish writes, without its signature block): for tests and round trips.
    public static byte[] Build(IEnumerable<(string Path, byte[] Data, bool Compress)> files)
    {
        var list = files.ToList();
        var names = list.Select(f => Encoding.UTF8.GetBytes(f.Path).Append((byte)0xFF).ToArray()).ToList();
        var blobs = list.Select(f =>
        {
            if (!f.Compress) return f.Data;
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(f.Data);
            return ms.ToArray();
        }).ToList();
        int table = 16 + 16 * list.Count;
        int dataAt = table + names.Sum(n => n.Length);
        var o = new byte[dataAt + blobs.Sum(b => b.Length)];
        Encoding.ASCII.GetBytes(Magic).CopyTo(o, 0);
        BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(12), (uint)list.Count << 8 | 3);
        int nameAt = table, at = dataAt;
        for (int k = 0; k < list.Count; k++)
        {
            int e = 16 + 16 * k;
            Encoding.ASCII.GetBytes(list[k].Compress ? "DEFL" : "UNCO").CopyTo(o, e);
            BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(e + 4), (uint)nameAt);
            BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(e + 8), (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(e + 12), (uint)(at + blobs[k].Length));
            names[k].CopyTo(o, nameAt); nameAt += names[k].Length;
            blobs[k].CopyTo(o, at); at += blobs[k].Length;
        }
        return o;
    }
}
