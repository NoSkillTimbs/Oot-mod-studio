using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using OotModStudio.Mods;

namespace OotModStudio.Gameplay;

/// One installed build of one model in one game. Pictures belong to exactly one of these.
public sealed record PictureInstance(string ModelId, string ModelName, string ModelHash, string TargetName, string TargetPath);

/// A picture on disk. <see cref="Kept"/>: the user kept it; <see cref="Findings"/>: what still needs it.
public sealed record KeptPicture(string File, string Path, DateTime Taken, bool Kept, IReadOnlyList<string> Findings);

/// The pictures on disk: &lt;root&gt;/&lt;model&gt;/&lt;instance&gt;/. Each instance's folder has an index of the pictures the
/// app made there; only those are ever deleted, and links are not followed. There is no way to ask for pictures
/// across instances, so one model's pictures can't be shown or compared with another's.
public sealed class GameplayPictures(string root, long limit = 200L * 1024 * 1024)
{
    const string IndexName = "index.json", ModelName = "model.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    readonly object _gate = new();

    public string Root { get; } = System.IO.Path.GetFullPath(root);

    sealed class Entry { public string File { get; set; } = ""; public DateTime Taken { get; set; } public bool Kept { get; set; } public List<string> Findings { get; set; } = []; }
    sealed class Index { public PictureInstance? Instance { get; set; } public List<Entry> Pictures { get; set; } = []; }
    sealed class Model { public string Id { get; set; } = ""; }

    /// Saves a picture. <paramref name="finding"/>: what it is kept for; null: the user asked. Null when it couldn't
    /// be written (nothing is written over an index that can't be read).
    public KeptPicture? Keep(PictureInstance of, GameFrame frame, string? finding = null)
    {
        lock (_gate)
        {
            try
            {
                string dir = FolderOf(of, make: true)!;
                var index = Read(dir) ?? (System.IO.File.Exists(System.IO.Path.Combine(dir, IndexName)) ? null : new Index { Instance = of });
                if (index == null || (index.Instance != null && !SameInstance(index.Instance, of))) return null;
                var now = DateTime.UtcNow;
                string name = now.ToString("yyyyMMdd-HHmmss-fff");
                string file = name + ".png";
                for (int n = 2; System.IO.File.Exists(System.IO.Path.Combine(dir, file)); n++) file = $"{name}-{n}.png";
                var entry = new Entry { File = file, Taken = now, Kept = finding == null };
                if (finding != null) entry.Findings.Add(finding);
                // listed first: a crash between the two leaves a line without a file, never a file nothing will delete
                index.Pictures.Add(entry);
                Write(dir, index);
                try { Save(System.IO.Path.Combine(dir, file), frame); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
                {
                    // (Image.Save throws ArgumentNullException when Windows has no encoder to give) nothing half made stays
                    Remove(dir, index, entry);
                    Store(dir, index);
                    return null;
                }
                Trim();
                return Public(dir, entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException) { return null; }
        }
    }

    /// One instance's pictures, oldest first.
    public IReadOnlyList<KeptPicture> For(PictureInstance of)
    {
        lock (_gate)
        {
            if (FolderOf(of, make: false) is not { } dir || Read(dir) is not { } index) return [];
            return index.Pictures.Where(p => Safe(dir, p.File) is { } f && System.IO.File.Exists(f)).OrderBy(p => p.Taken).Select(p => Public(dir, p)).ToList();
        }
    }

    /// The instances that have pictures (not the pictures themselves).
    public IReadOnlyList<PictureInstance> Instances()
    {
        lock (_gate) return Folders().Select(d => Read(d)).Where(i => i is { Instance: not null, Pictures.Count: > 0 }).Select(i => i!.Instance!).ToList();
    }

    /// Another finding needs a picture that is already there.
    public void Need(PictureInstance of, string file, string finding) => Edit(of, i =>
    {
        foreach (var p in i.Pictures.Where(p => p.File == file && !p.Findings.Contains(finding))) p.Findings.Add(finding);
    });

    /// The finding is done with: its pictures go, unless another finding or the user still keeps one.
    public void DeleteFor(string finding)
    {
        lock (_gate)
            foreach (var dir in Folders().ToList())
                if (Read(dir) is { } index && index.Pictures.Any(p => p.Findings.Contains(finding)))
                {
                    foreach (var p in index.Pictures.ToList())
                        if (p.Findings.Remove(finding) && p.Findings.Count == 0 && !p.Kept) Remove(dir, index, p);
                    Store(dir, index);
                }
    }

    /// Deletes one picture of an instance.
    public void Delete(PictureInstance of, string file) => Edit(of, i =>
    {
        foreach (var p in i.Pictures.Where(p => p.File == file).ToList()) Remove(FolderOf(of, make: false)!, i, p);
    });

    /// Deletes all the pictures of one instance.
    public void DeleteInstance(PictureInstance of) => Edit(of, i =>
    {
        foreach (var p in i.Pictures.ToList()) Remove(FolderOf(of, make: false)!, i, p);
    });

    /// This build of the model is in the game now: pictures of its earlier builds there are deleted.
    public void Replaced(PictureInstance now)
    {
        lock (_gate)
            foreach (var old in Instances())
                if (old.ModelId == now.ModelId && old.TargetPath.Equals(now.TargetPath, StringComparison.OrdinalIgnoreCase) && old.ModelHash != now.ModelHash)
                    DeleteInstance(old);
    }

    static bool SameInstance(PictureInstance a, PictureInstance b) =>
        a.ModelId == b.ModelId && a.ModelHash == b.ModelHash && a.TargetPath.Equals(b.TargetPath, StringComparison.OrdinalIgnoreCase);

    void Edit(PictureInstance of, Action<Index> change)
    {
        lock (_gate)
        {
            if (FolderOf(of, make: false) is not { } dir || Read(dir) is not { } index) return;
            change(index);
            Store(dir, index);
        }
    }

    static bool IsLink(FileSystemInfo f) => f.Exists && f.Attributes.HasFlag(FileAttributes.ReparsePoint);

    static KeptPicture Public(string dir, Entry p) => new(p.File, System.IO.Path.Combine(dir, p.File), p.Taken, p.Kept, p.Findings.ToList());

    /// The path of a listed picture; null for anything that isn't a plain file name in that folder, or is a link.
    static string? Safe(string dir, string file)
    {
        if (file != System.IO.Path.GetFileName(file) || !file.EndsWith(".png", StringComparison.Ordinal)) return null;
        string full = System.IO.Path.Combine(dir, file);
        return IsLink(new FileInfo(full)) ? null : full;
    }

    static void Remove(string dir, Index index, Entry p)
    {
        try { if (Safe(dir, p.File) is { } f) System.IO.File.Delete(f); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // still listed: tried again next time
        index.Pictures.Remove(p);
    }

    /// Writes the index, or removes it and the folders when nothing is listed any more (folders only when empty).
    void Store(string dir, Index index)
    {
        try
        {
            if (index.Pictures.Count > 0) { Write(dir, index); return; }
            System.IO.File.Delete(System.IO.Path.Combine(dir, IndexName));
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            string model = System.IO.Path.GetDirectoryName(dir)!;
            if (Directory.Exists(model) && Directory.EnumerateFileSystemEntries(model).All(f => System.IO.Path.GetFileName(f) == ModelName))
            {
                System.IO.File.Delete(System.IO.Path.Combine(model, ModelName));
                Directory.Delete(model);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Write(string dir, Index index) => System.IO.File.WriteAllText(System.IO.Path.Combine(dir, IndexName), JsonSerializer.Serialize(index, Json));

    static T? ReadJson<T>(string file) where T : class
    {
        try
        {
            var f = new FileInfo(file);
            return f.Exists && !IsLink(f) ? JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static Index? Read(string dir) => ReadJson<Index>(System.IO.Path.Combine(dir, IndexName));

    static IEnumerable<string> Real(string dir)
    {
        var d = new DirectoryInfo(dir);
        if (!d.Exists || IsLink(d)) return [];
        try { return d.GetDirectories().Where(s => !IsLink(s)).Select(s => s.FullName).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// Every instance folder.
    IEnumerable<string> Folders() => Real(Root).SelectMany(Real);

    /// An instance's folder. A model's folder is named after it; a second model with the same name gets " (2)".
    string? FolderOf(PictureInstance of, bool make)
    {
        foreach (var model in Real(Root))
        {
            if (ReadJson<Model>(System.IO.Path.Combine(model, ModelName))?.Id != of.ModelId) continue;
            return Instance(model);
        }
        if (!make) return null;
        Directory.CreateDirectory(Root);
        string name = SafeName(of.ModelName), dir = System.IO.Path.Combine(Root, name);
        for (int n = 2; Directory.Exists(dir) || System.IO.File.Exists(dir); n++) dir = System.IO.Path.Combine(Root, $"{name} ({n})");
        Directory.CreateDirectory(dir);
        System.IO.File.WriteAllText(System.IO.Path.Combine(dir, ModelName), JsonSerializer.Serialize(new Model { Id = of.ModelId }, Json));
        return Instance(dir);

        string? Instance(string model)
        {
            var id = System.IO.Hashing.XxHash64.HashToUInt64(System.Text.Encoding.UTF8.GetBytes(of.ModelHash + "|" + of.TargetPath.ToLowerInvariant()));
            string at = System.IO.Path.Combine(model, $"{SafeName(of.TargetName)} {(uint)id:x8}");
            if (IsLink(new DirectoryInfo(at))) return null;
            if (Directory.Exists(at)) return at;
            if (!make) return null;
            Directory.CreateDirectory(at);
            return at;
        }
    }

    static string SafeName(string name)
    {
        string safe = ModLibrary.SafeName(name).Trim().TrimEnd('.');
        if (safe.Length > 60) safe = safe[..60].Trim();
        string stem = safe.Split('.')[0].ToUpperInvariant();
        bool device = stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        return safe.Length == 0 || device ? "Model " + safe : safe;
    }

    /// Tests: a picture that can't be saved.
    internal Action? Saving;

    void Save(string file, GameFrame f)
    {
        Saving?.Invoke();
        var pin = GCHandle.Alloc(f.Bgra, GCHandleType.Pinned);
        try
        {
            using var picture = new Bitmap(f.Width, f.Height, f.Width * 4, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
            picture.Save(file, ImageFormat.Png);
        }
        finally { pin.Free(); }
    }

    /// The safety limit: all pictures together stay under it, the oldest going first.
    void Trim()
    {
        var all = Folders().Select(d => (Dir: d, Index: Read(d))).Where(x => x.Index != null)
            .SelectMany(x => x.Index!.Pictures.Select(p => (x.Dir, Index: x.Index!, Picture: p, Size: Safe(x.Dir, p.File) is { } f && System.IO.File.Exists(f) ? new FileInfo(f).Length : 0L)))
            .OrderBy(x => x.Picture.Taken).ToList();
        long total = all.Sum(x => x.Size);
        foreach (var x in all)
        {
            if (total <= limit) break;
            Remove(x.Dir, x.Index, x.Picture);
            Store(x.Dir, x.Index);
            total -= x.Size;
        }
    }
}
