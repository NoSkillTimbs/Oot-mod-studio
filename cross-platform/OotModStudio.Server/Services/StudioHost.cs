using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using OotModStudio.Catalog;
using OotModStudio.Dialogue.TextBox;
using OotModStudio.Games;
using OotModStudio.Models;
using OotModStudio.Mods;
using OotModStudio.Nup;
using OotModStudio.Platform;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;
using OotModStudio.Preview.Textures;
using OotModStudio.Restbl;
using OotModStudio.Schedule;
using OotModStudio.Sound.Audio;
using OotModStudio.Workspace;

namespace OotModStudio.Server.Services;

public sealed record ReadinessRow(string Key, string Label, string State, string Detail, string? Action = null);

public sealed record CatalogStateSnapshot(string State, int Done, int Total, string? Item, string? Error, int EntryCount);

/// Owns the long-lived Studio engine instance, GameCatalog lifecycle, preview caching, and Undo stash registry.
public sealed class StudioHost : IDisposable
{
    readonly EventBus _bus;
    readonly object _catalogLock = new();
    readonly ConcurrentDictionary<string, StashedMod> _undoTokens = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, (string ETag, GltfPreviewResult Result)> _previewCache = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, (string ETag, byte[] Glb)> _animCache = new(StringComparer.Ordinal);

    readonly object _scheduleLock = new();
    ScheduleSession? _scheduleSession;
    string _scheduleDumpKey = "";
    AudioCatalog? _audioCatalog;
    string _audioDumpKey = "";

    readonly object _nupLock = new();
    NupReader? _nupReader;
    string _nupReaderPath = "";
    NupSource? _nupModelSource;
    string _nupModelSourcePath = "";
    readonly object _modesLock = new();
    ModesConfig? _modesConfig;

    GameCatalog? _catalog;
    string _catalogDumpKey = "";
    CatalogStateSnapshot _catalogState = new("no_dump", 0, 0, null, null, 0);
    Task<GameCatalog?>? _catalogTask;

    public Studio Studio { get; }
    public StudioConfig Config => Studio.Config;

    public StudioHost(EventBus bus)
    {
        _bus = bus;
        var cfg = StudioConfig.Load();
        Import.Source.BlendConverter.BlenderExe = cfg.BlenderExe;
        Studio = new Studio(cfg);
        Studio.Log += msg => _bus.Publish("log", new { ts = DateTimeOffset.UtcNow, tone = "info", text = msg });
        Studio.Installed += () =>
        {
            _bus.Publish("mods.changed", new { reason = "installed" });
            PublishInstallState();
        };
        RefreshCatalogStateInitial();
    }

    public CatalogStateSnapshot CatalogState
    {
        get { lock (_catalogLock) return _catalogState; }
    }

    public GameCatalog? Catalog
    {
        get { lock (_catalogLock) return _catalog; }
    }

    void RefreshCatalogStateInitial()
    {
        if (string.IsNullOrWhiteSpace(Config.GameNup) && string.IsNullOrWhiteSpace(Config.GameRomfs))
        {
            SetCatalogState(new("no_dump", 0, 0, null, null, 0));
            return;
        }
        bool exists = (!string.IsNullOrWhiteSpace(Config.GameNup) && File.Exists(Config.GameNup))
                   || (!string.IsNullOrWhiteSpace(Config.GameRomfs) && Directory.Exists(Config.GameRomfs));
        if (!exists)
        {
            SetCatalogState(new("dump_missing", 0, 0, null, "Configured game dump path was not found on disk.", 0));
            return;
        }
        // Check if cached catalog is already on disk so UI gets instant readiness if present
        try
        {
            using var src = OpenCatalogSource();
            if (src != null && GameCatalog.TryLoad(GameCatalog.CachePath(src), src.CacheKey) is { } cached)
            {
                lock (_catalogLock)
                {
                    _catalog = cached;
                    _catalogDumpKey = src.CacheKey;
                }
                SetCatalogState(new("ready", cached.Entries.Count, cached.Entries.Count, null, null, cached.Entries.Count));
                return;
            }
        }
        catch
        {
            // Fall through to idle/unloaded state
        }
        SetCatalogState(new("unloaded", 0, 0, null, null, 0));
    }

    void SetCatalogState(CatalogStateSnapshot next)
    {
        lock (_catalogLock) _catalogState = next;
        _bus.Publish("catalog.state", new
        {
            state = next.State,
            done = next.Done,
            total = next.Total,
            item = next.Item,
            error = next.Error,
            entryCount = next.EntryCount,
        });
    }

    CatalogSource? OpenCatalogSource()
    {
        string? zsFallback = string.IsNullOrWhiteSpace(Config.DataRoot) ? null : Path.Combine(Config.DataRoot, "oot", "ZsDic.pack.zs");
        if (!string.IsNullOrWhiteSpace(Config.GameNup) && File.Exists(Config.GameNup))
            return CatalogSource.FromNup(Config.GameNup, zsFallback);
        if (!string.IsNullOrWhiteSpace(Config.GameRomfs) && Directory.Exists(Config.GameRomfs))
        {
            string modelDir = Path.Combine(Config.GameRomfs, "Model");
            if (Directory.Exists(modelDir))
                return CatalogSource.FromFolders(modelDir, Config.GameRomfs, zsFallback);
        }
        return null;
    }

    public Task<GameCatalog?> EnsureCatalogLoadedAsync(CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            using var probe = OpenCatalogSource();
            if (probe == null)
            {
                bool configured = !string.IsNullOrWhiteSpace(Config.GameNup) || !string.IsNullOrWhiteSpace(Config.GameRomfs);
                SetCatalogState(new(configured ? "dump_missing" : "no_dump", 0, 0, null, null, 0));
                return Task.FromResult<GameCatalog?>(null);
            }

            if (_catalog != null && _catalogDumpKey == probe.CacheKey)
                return Task.FromResult<GameCatalog?>(_catalog);

            if (_catalogTask != null && !_catalogTask.IsCompleted)
                return _catalogTask;

            string expectedKey = probe.CacheKey;
            SetCatalogState(new("loading", 0, 0, "Opening game dump...", null, 0));

            _catalogTask = Task.Run<GameCatalog?>(() =>
            {
                try
                {
                    using var src = OpenCatalogSource();
                    if (src == null)
                    {
                        SetCatalogState(new("dump_missing", 0, 0, null, "Game dump not found.", 0));
                        return null;
                    }
                    int lastReported = -1;
                    var progress = new Progress<(int done, int total, string item)>(p =>
                    {
                        if (p.done == p.total || p.done - lastReported >= 25 || lastReported < 0)
                        {
                            lastReported = p.done;
                            SetCatalogState(new("loading", p.done, p.total, p.item, null, 0));
                        }
                    });
                    var cat = GameCatalog.LoadOrBuild(src, progress, ct);
                    lock (_catalogLock)
                    {
                        _catalog = cat;
                        _catalogDumpKey = expectedKey;
                    }
                    SetCatalogState(new("ready", cat.Entries.Count, cat.Entries.Count, null, null, cat.Entries.Count));
                    return cat;
                }
                catch (Exception ex)
                {
                    SetCatalogState(new("failed", 0, 0, null, ex.Message, 0));
                    return null;
                }
            }, ct);
            return _catalogTask;
        }
    }

    public void OnConfigChanged(bool dumpChanged, bool libraryChanged)
    {
        if (dumpChanged)
        {
            Studio.ResetVanilla();
            ResetNupCaches();
            _previewCache.Clear();
            _animCache.Clear();
            lock (_catalogLock)
            {
                _catalog = null;
                _catalogDumpKey = "";
                _catalogTask = null;
            }
            RefreshCatalogStateInitial();
        }
        if (libraryChanged)
        {
            Studio.ResetLibrary();
            _previewCache.Clear();
            _animCache.Clear();
        }
        Import.Source.BlendConverter.BlenderExe = Config.BlenderExe;
        _bus.Publish("config.changed", new { dumpChanged, libraryChanged });
        if (libraryChanged) _bus.Publish("mods.changed", new { reason = "library_changed" });
        PublishInstallState();
    }

    public List<ReadinessRow> BuildReadiness()
    {
        var rows = new List<ReadinessRow>();

        bool hasDump = (!string.IsNullOrWhiteSpace(Config.GameNup) && File.Exists(Config.GameNup))
                    || (!string.IsNullOrWhiteSpace(Config.GameRomfs) && Directory.Exists(Config.GameRomfs));
        string dumpDetail = hasDump
            ? (Config.GameNup ?? Config.GameRomfs ?? "")
            : (string.IsNullOrWhiteSpace(Config.GameNup) && string.IsNullOrWhiteSpace(Config.GameRomfs)
                ? "Point to your OoT Remake .nup dump or extracted romfs folder."
                : "Configured game dump path does not exist.");
        rows.Add(new("GameDump", "Game dump", hasDump ? "ready" : "missing", dumpDetail, hasDump ? null : "pick_dump"));

        bool hasGame = Studio.HasGame;
        rows.Add(new("SizeTable", "Size table (RESTBL)", hasGame ? "ready" : "missing",
            hasGame ? "Ready (built from game dump / RESTBL data)." : "Needs game dump or RESTBL Calculator Data folder.",
            hasGame ? null : "pick_dump"));

        bool hasLib = !string.IsNullOrWhiteSpace(Config.ModLibrary) && Directory.Exists(Config.ModLibrary);
        rows.Add(new("Library", "Mod library", hasLib ? "ready" : "warning",
            Config.ModLibrary ?? Studio.Library.Root, hasLib ? null : "pick_library"));

        int enabledTargets = Config.Targets.Count(t => t.Enabled);
        string targetState = enabledTargets > 0 ? "ready" : Config.Targets.Count > 0 ? "warning" : "missing";
        string targetDetail = enabledTargets > 0
            ? $"{enabledTargets} target(s) enabled ({string.Join(", ", Config.Targets.Where(t => t.Enabled).Select(t => t.Name))})"
            : Config.Targets.Count > 0
                ? $"{Config.Targets.Count} emulator(s) detected — switch one on in Settings."
                : "No emulator target configured yet.";
        rows.Add(new("Emulator", "Emulator target", targetState, targetDetail, enabledTargets > 0 ? null : "detect_targets"));

        if (OperatingSystem.IsWindows())
        {
            bool hasTb = !string.IsNullOrWhiteSpace(Config.ToolboxExe) && File.Exists(Config.ToolboxExe);
            rows.Add(new("Toolbox", "Switch Toolbox (optional)", hasTb ? "ready" : "optional",
                hasTb ? Config.ToolboxExe! : "Optional external BFRES editor."));
        }

        return rows;
    }

    public object ComputeInstallStatus()
    {
        var enabledTargets = Config.Targets.Where(t => t.Enabled).ToList();
        if (enabledTargets.Count == 0)
        {
            return new
            {
                state = "no_target",
                changes = 0,
                detail = "No emulator target enabled.",
                waiting = Array.Empty<string>(),
                clashes = Array.Empty<object>(),
                installing = Studio.Installing,
            };
        }

        var plan = Studio.PlanDeploy();
        var game = Studio.HasGame ? Studio.Game : null;
        int version = game != null ? Studio.Version : 0;
        var diffs = Deployer.DiffAll(plan, enabledTargets, game, version);
        int changes = 0;
        var waiting = new List<string>();
        foreach (var (target, diff, failed) in diffs)
        {
            if (failed != null)
            {
                waiting.Add($"{target.Name}: {failed.Message}");
                continue;
            }
            if (diff == null) continue;
            int copies = diff.Actions.Count(a => a.Step is InstallStep.CopyFile or InstallStep.CopyPatch);
            int removals = diff.Actions.Count(a => a.Step is InstallStep.DeleteFile or InstallStep.RemoveFolder or InstallStep.DeletePatch or InstallStep.RemovePatchFolder);
            bool needsSizeTable = diff.Actions.Any(a => a.Step == InstallStep.SizeTable);
            int n = diff.Actions.Count;
            changes += n;
            if (n > 0) waiting.Add($"{target.Name}: {copies} to copy, {removals} to remove{(needsSizeTable ? ", RESTBL update" : "")}");
        }

        var clashes = plan.Decisions.Decided
            .Where(d => d.NeedsAttention || d.Losses.Count > 0)
            .Select(d => new
            {
                resource = d.Resource,
                what = d.What,
                kind = d.Kind.ToString(),
                outcome = d.Outcome.ToString(),
                winner = d.Winner?.Name,
                mods = d.Mods.Select(m => m.Name).ToList(),
                reason = d.Reason,
                warning = d.Warning,
                losses = d.Losses.Select(l => new { mod = l.Mod, what = l.What, to = l.To }).ToList(),
            })
            .ToList();

        string state = Studio.Installing ? "installing" : changes > 0 ? "pending" : "up_to_date";
        string detail = state switch
        {
            "installing" => "Installing mods...",
            "pending" => $"{changes} change(s) ready to install.",
            _ => "Installed mods are up to date.",
        };

        return new
        {
            state,
            changes,
            detail,
            waiting,
            clashes,
            installing = Studio.Installing,
        };
    }

    public void PublishInstallState()
    {
        try
        {
            _bus.Publish("install.state", ComputeInstallStatus());
        }
        catch
        {
            // Ignore transient read errors during shutdown
        }
    }

    public string RegisterUndo(StashedMod stashed)
    {
        string token = Guid.NewGuid().ToString("N")[..12];
        _undoTokens[token] = stashed;
        return token;
    }

    public bool TryTakeUndo(string token, out StashedMod? stashed) => _undoTokens.TryRemove(token, out stashed);

    // ------------------------------------------------------------------ Preview resolution

    public (PreviewModel Model, ITextureSource Textures, IReadOnlySet<string>? HiddenMaterials, string CacheKey) LoadPreviewContext(
        string romfsPath,
        string scope,
        string? modName,
        string? tunic,
        string? gauntlets,
        string? boots,
        int detail)
    {
        if (!Studio.EnsureExternalStrings())
            throw new InvalidOperationException("Game dump is required to resolve OoT BFRES names (Shader/ExternalBinaryString.bfres.zs).");

        var van = Studio.Vanilla ?? throw new InvalidOperationException("Game dump is not configured.");
        var readRaw = BuildScopedReader(scope, modName, out string scopeKey);
        byte[]? raw = readRaw(romfsPath);
        if (raw == null) throw new FileNotFoundException($"Model not found in {scope}: {romfsPath}", romfsPath);

        byte[] plain = Studio.Game.Decompress(raw, romfsPath);
        var model = PreviewModelLoader.Load(plain, Preview.Export.GltfExporter.ModelName(romfsPath));
        var tex = new TextureLibrary(readRaw, (d, p) => Studio.Game.Decompress(d, p));

        IReadOnlySet<string>? hiddenMaterials = null;
        if (!string.IsNullOrWhiteSpace(tunic) || !string.IsNullOrWhiteSpace(gauntlets) || !string.IsNullOrWhiteSpace(boots))
        {
            try
            {
                string actorName = Preview.Export.GltfExporter.ModelName(romfsPath);
                var state = new GameDrawState(
                    Tunic: Enum.TryParse<Tunic>(tunic, true, out var tu) ? tu : Tunic.Kokiri,
                    Gauntlets: Enum.TryParse<Gauntlets>(gauntlets, true, out var ga) ? ga : Gauntlets.None,
                    Boots: Enum.TryParse<Boots>(boots, true, out var bo) ? bo : Boots.None,
                    Detail: detail switch { 1 => DetailLevel.Middle, >= 2 => DetailLevel.Far, _ => DetailLevel.Near });
                var docs = new PackActorDocs(rel => readRaw(rel) is { } b ? Studio.Game.Decompress(b, rel) : null);
                var plan = GameDrawModel.Resolve(docs, actorName, state);
                hiddenMaterials = plan.Wearer.HiddenMaterials;
            }
            catch
            {
                // Actor pack may not exist for non-player models; ignore gracefully.
            }
        }

        string key = $"{Studio.DumpKey}|{scopeKey}|{romfsPath}|{tunic}|{gauntlets}|{boots}|{detail}";
        return (model, tex, hiddenMaterials, key);
    }

    public (string ETag, GltfPreviewResult Result) GetOrBuildPreviewGlb(
        string romfsPath,
        string scope,
        string? modName,
        string? tunic,
        string? gauntlets,
        string? boots,
        int detail,
        int maxTexSize)
    {
        var (model, tex, hiddenMaterials, baseKey) = LoadPreviewContext(romfsPath, scope, modName, tunic, gauntlets, boots, detail);
        string fullKey = $"pbr-v2|{baseKey}|max={maxTexSize}";
        if (_previewCache.TryGetValue(fullKey, out var hit)) return hit;

        var built = GltfPreviewBuilder.BuildGlb(model, tex, detail, maxTexSize, hiddenMaterials);
        string etag = "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullKey)))[..16].ToLowerInvariant() + "\"";
        if (_previewCache.Count > 24) _previewCache.Clear();
        _previewCache[fullKey] = (etag, built);
        return (etag, built);
    }

    public (DecodedTexture Texture, bool IsRedMask) DecodePreviewTexture(string texName, string scope, string? modName)
    {
        var readRaw = BuildScopedReader(scope, modName, out _);
        string rel = texName.StartsWith("Tex/", StringComparison.OrdinalIgnoreCase) ? texName : $"Tex/{texName}.bntx.zs";
        byte[]? raw = readRaw(rel) ?? readRaw($"Tex/{texName}.bntx");
        if (raw == null) throw new FileNotFoundException($"Texture not found: {rel}", rel);
        byte[] plain = GameData.IsZstd(raw) ? Studio.Game.Decompress(raw, rel) : raw;
        var decoded = TextureDecoder.DecodeBntx(plain).FirstOrDefault()
            ?? throw new InvalidDataException($"Could not decode BNTX texture {texName}.");
        return (decoded, EyeLayers.IsRedMask(decoded));
    }

    public void ClearPreviewCaches()
    {
        _previewCache.Clear();
        _animCache.Clear();
    }

    public AudioCatalog GetAudioCatalog()
    {
        string key = Studio.DumpKey;
        if (_audioCatalog != null && _audioDumpKey == key) return _audioCatalog;
        var cat = AudioCatalog.For(Studio);
        _audioCatalog = cat;
        _audioDumpKey = key;
        return cat;
    }

    public async Task<ScheduleSession> GetScheduleSessionAsync(bool forceRefresh = false)
    {
        ScheduleSession session;
        lock (_scheduleLock)
        {
            string key = Studio.DumpKey;
            if (forceRefresh || _scheduleSession == null || _scheduleDumpKey != key)
            {
                _scheduleSession = new ScheduleSession(Studio, () => string.IsNullOrWhiteSpace(Config.ModRoot) ? null : ModWrites.For(Studio, Config.ModRoot));
                _scheduleDumpKey = key;
            }
            session = _scheduleSession;
        }
        if (!session.Loaded) await session.Load();
        else if (session.ModChanged) await session.FollowMod();
        return session;
    }

    public Task<TextBoxAssets> GetTextBoxAssetsAsync(CancellationToken ct = default) =>
        TextBoxAssets.LoadAsync(Studio, cancel: ct);

    public (string ETag, byte[] Glb) GetOrBuildPreviewAnimationGlb(
        string romfsPath,
        string setPath,
        string clipName,
        string scope,
        string? modName,
        bool withModel,
        CancellationToken ct)
    {
        if (!Studio.EnsureExternalStrings())
            throw new InvalidOperationException("Game dump is required to resolve OoT BFRES names.");

        var readRaw = BuildScopedReader(scope, modName, out string scopeKey);
        string cacheKey = $"{Studio.DumpKey}|{scopeKey}|{romfsPath}|{setPath}|{clipName}|m={withModel}";
        if (_animCache.TryGetValue(cacheKey, out var hit)) return hit;

        byte[] modelRaw = readRaw(romfsPath) ?? throw new FileNotFoundException($"Model not found: {romfsPath}", romfsPath);
        byte[] modelPlain = Studio.Game.Decompress(modelRaw, romfsPath);
        var model = PreviewModelLoader.Load(modelPlain, Preview.Export.GltfExporter.ModelName(romfsPath));

        byte[] setRaw = readRaw(setPath) ?? throw new FileNotFoundException($"Animation set not found: {setPath}", setPath);
        byte[] setPlain = GameData.IsZstd(setRaw) ? Studio.Game.Decompress(setRaw, setPath) : setRaw;
        string setName = Export.Anim.AnimExport.SetName(setPath);
        var archive = Preview.Animation.AnimationArchive.Load(setPlain, setName);
        var clip = archive.FindSkeletal(clipName)
            ?? throw new FileNotFoundException($"Animation clip '{clipName}' not found in {setPath}.", clipName);

        var binding = Preview.Animation.ClipBinding.Same(clip, model);
        var tex = withModel ? new TextureLibrary(readRaw, (d, p) => Studio.Game.Decompress(d, p)) : null;
        byte[] glb = AnimPreviewBuilder.BuildAnimationGlb(model, tex, archive, clip, binding, setName, withModel, ct);
        string etag = "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey)))[..16].ToLowerInvariant() + "\"";
        if (_animCache.Count > 64) _animCache.Clear();
        _animCache[cacheKey] = (etag, glb);
        return (etag, glb);
    }

    internal Func<string, byte[]?> BuildScopedReader(string scope, string? modName, out string scopeKey)
    {
        var van = Studio.Vanilla;
        if (scope.Equals("mod", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(modName))
        {
            var mod = Studio.Library.Get(modName);
            scopeKey = $"mod:{mod.Name}:{ModFacts.GenerationOf(mod.Folder)}";
            return rel =>
            {
                string f = Path.Combine(mod.Romfs, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(f)) return File.ReadAllBytes(f);
                return van?.Read(rel);
            };
        }
        if (scope.Equals("loadorder", StringComparison.OrdinalIgnoreCase))
        {
            var enabled = Studio.Library.Mods.Where(m => m.Enabled).ToList();
            scopeKey = "lo:" + string.Join(",", enabled.Select(m => $"{m.Name}:{ModFacts.GenerationOf(m.Folder)}"));
            return rel =>
            {
                foreach (var mod in enabled)
                {
                    string f = Path.Combine(mod.Romfs, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(f)) return File.ReadAllBytes(f);
                }
                return van?.Read(rel);
            };
        }
        scopeKey = "game";
        return rel => van?.Read(rel);
    }

    public NupReader? GetNupReader()
    {
        string? nup = Config.GameNup;
        if (string.IsNullOrWhiteSpace(nup) || !File.Exists(nup)) return null;
        string full = Path.GetFullPath(nup);
        lock (_nupLock)
        {
            if (_nupReader != null && _nupReaderPath.Equals(full, StringComparison.OrdinalIgnoreCase))
                return _nupReader;
            _nupReader?.Dispose();
            _nupReader = new NupReader(full);
            _nupReaderPath = full;
            return _nupReader;
        }
    }

    public NupSource? GetNupModelSource()
    {
        string? nup = Config.GameNup;
        if (string.IsNullOrWhiteSpace(nup) || !File.Exists(nup)) return null;
        string full = Path.GetFullPath(nup);
        lock (_nupLock)
        {
            if (_nupModelSource != null && _nupModelSourcePath.Equals(full, StringComparison.OrdinalIgnoreCase))
                return _nupModelSource;
            _nupModelSource?.Dispose();
            _nupModelSource = new NupSource(full, modelsOnly: true);
            _nupModelSourcePath = full;
            return _nupModelSource;
        }
    }

    public void ResetNupCaches()
    {
        lock (_nupLock)
        {
            _nupReader?.Dispose();
            _nupReader = null;
            _nupReaderPath = "";
            _nupModelSource?.Dispose();
            _nupModelSource = null;
            _nupModelSourcePath = "";
        }
    }

    public ModesConfig GetModesConfig()
    {
        lock (_modesLock)
        {
            _modesConfig ??= ModesConfig.Load();
            return _modesConfig;
        }
    }

    public GameMode SetCurrentMode(string modeId)
    {
        var mode = GameModes.Get(modeId) ?? throw new ArgumentException($"Unknown game mode '{modeId}'.");
        lock (_modesLock)
        {
            var cfg = _modesConfig ??= ModesConfig.Load();
            cfg.CurrentMode = mode.Id;
            cfg.Save();
        }
        _bus.Publish("mode.changed", new
        {
            currentMode = mode.Id,
            title = mode.Title,
            game = mode.Game.ToString(),
            platform = mode.Platform.ToString(),
        });
        return mode;
    }

    public void Dispose()
    {
        ResetNupCaches();
        try
        {
            using var _ = ModWrites.GateFor(Studio).EnterInstall();
        }
        catch { }
        Studio.Dispose();
    }
}
