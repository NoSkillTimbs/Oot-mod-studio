using System.Diagnostics;
using System.Xml;

namespace OotModStudio.Toolbox;

/// Switch Toolbox is a .NET Framework 4.8 WinForms/OpenGL editor, so it runs as its own process.
/// The bridge finds it, points it at the game romfs (for OoT's external BFRES string table),
/// opens files in it, and watches for saves so the rest of the studio can react.
public sealed class ToolboxBridge : IDisposable
{
    public string ExePath { get; }
    public string Dir => Path.GetDirectoryName(ExePath)!;
    readonly List<FileSystemWatcher> _watchers = [];
    readonly Dictionary<string, DateTime> _lastEvent = new(StringComparer.OrdinalIgnoreCase);

    /// Raised (on a thread-pool thread, debounced) when a watched file is written.
    public event Action<string>? FileSaved;

    public ToolboxBridge(string exePath)
    {
        ExePath = Path.GetFullPath(exePath);
        IsRunning = () => { try { return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExePath)).Length > 0; } catch { return true; } };
        _onWrite = w => MarkSelfWrite(w.File);
        Mods.ModWrites.Changed += _onWrite;
    }

    readonly Action<Mods.ModWrite> _onWrite;
    readonly Dictionary<string, DateTime> _selfWrites = new(StringComparer.OrdinalIgnoreCase);

    /// Whether Switch Toolbox is open (any copy of its exe). A change in a watched folder counts as a Toolbox save
    /// only while it is: the studio's own writes (swaps, imports, dropped files) used to start a recompress and a
    /// reinstall of every mod. Replaceable for tests.
    public Func<bool> IsRunning { get; set; }

    /// A file the studio itself writes (every write through ModWrites is marked): its change is not a Toolbox save.
    public void MarkSelfWrite(string path)
    {
        lock (_selfWrites) { _selfWrites[Path.GetFullPath(path)] = DateTime.UtcNow; _selfWrites[Path.GetFullPath(path) + ".writing"] = DateTime.UtcNow; }   // and ModWrites' temp file beside it
    }

    bool IsSelfWrite(string path)
    {
        lock (_selfWrites) return _selfWrites.TryGetValue(Path.GetFullPath(path), out var t) && DateTime.UtcNow - t < TimeSpan.FromSeconds(10);
    }

    public static string? Find(string? hint = null)
    {
        if (!string.IsNullOrEmpty(hint) && File.Exists(hint)) return hint;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; dir != null && i < 8; i++, dir = dir.Parent)
        {
            foreach (var cand in new[] { Path.Combine(dir.FullName, "Toolbox.exe"), Path.Combine(dir.FullName, "SwitchToolbox", "Toolbox.exe") })
                if (File.Exists(cand)) return cand;
        }
        return null;
    }

    /// OoT BFRES files keep their names in romfs/Shader/ExternalBinaryString.bfres.(zs|mc).
    public static string? ExternalStringTable(string? romfs)
    {
        if (string.IsNullOrEmpty(romfs)) return null;
        foreach (var n in new[] { "ExternalBinaryString.bfres.mc", "ExternalBinaryString.bfres.zs" })
        {
            var p = Path.Combine(romfs, "Shader", n);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public string? ConfiguredRomfs
    {
        get
        {
            var doc = LoadPaths(out _);
            return doc?.SelectSingleNode("//TotkGamePath")?.InnerText.Trim() is { Length: > 0 } s ? s : null;
        }
    }

    XmlDocument? LoadPaths(out string file)
    {
        file = Path.Combine(Dir, "config_paths.xml");
        if (!File.Exists(file)) return null;
        var doc = new XmlDocument();
        doc.Load(file);
        return doc;
    }

    /// Writes the romfs path into Toolbox's config_paths.xml (TotkGamePath is the slot its MeshCodec/external string
    /// loader falls back to), so files opened from a mod folder still resolve their names. Returns true if changed.
    public bool SetGameRomfs(string romfs)
    {
        var doc = LoadPaths(out var file);
        if (doc == null) return false;
        var node = doc.SelectSingleNode("//TotkGamePath");
        if (node == null)
        {
            var paths = doc.SelectSingleNode("//PATHS") ?? doc.DocumentElement!.AppendChild(doc.CreateElement("PATHS"))!;
            node = paths.AppendChild(doc.CreateElement("TotkGamePath"))!;
        }
        if (string.Equals(node.InnerText.Trim(), romfs, StringComparison.OrdinalIgnoreCase)) return false;
        File.Copy(file, file + ".bak", overwrite: true);
        node.InnerText = romfs;
        doc.Save(file);
        return true;
    }

    public Process Open(params string[] files)
    {
        var psi = new ProcessStartInfo(ExePath) { WorkingDirectory = Dir, UseShellExecute = false };
        foreach (var f in files) psi.ArgumentList.Add(Path.GetFullPath(f));
        return Process.Start(psi) ?? throw new InvalidOperationException("Switch Toolbox did not start");
    }

    public void Watch(string folder)
    {
        if (!Directory.Exists(folder) || _watchers.Any(w => w.Path.Equals(folder, StringComparison.OrdinalIgnoreCase))) return;
        var w = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        w.Changed += (_, e) => Raise(e.FullPath);
        w.Created += (_, e) => Raise(e.FullPath);
        w.Renamed += (_, e) => Raise(e.FullPath);
        w.EnableRaisingEvents = true;
        _watchers.Add(w);
    }

    public void Unwatch()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }

    void Raise(string path)
    {
        if (!path.Contains(".bfres", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".bntx", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".bntx.zs", StringComparison.OrdinalIgnoreCase)) return;
        DateTime stamp;
        lock (_lastEvent) { stamp = DateTime.UtcNow; _lastEvent[path] = stamp; }
        // Toolbox writes in several steps; wait until the file has been quiet for a moment.
        Task.Delay(1500).ContinueWith(_ =>
        {
            lock (_lastEvent) { if (_lastEvent[path] != stamp) return; }
            if (IsSelfWrite(path) || !IsRunning()) return;   // the studio's own write, or Toolbox isn't open
            FileSaved?.Invoke(path);
        });
    }

    public void Dispose() { Mods.ModWrites.Changed -= _onWrite; Unwatch(); }
}
