using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Render;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Gui;

public sealed partial class MainForm
{
    ModelViewport? _modViewport;

    // ------------------------------------------------------------------ textures
    // One texture library per place textures are read from: the game alone, one mod over the game (Mods, Models,
    // Workshop: that mod as it is), or the enabled mods in load order over the game (Characters, Items: what the game
    // would load). Each preview keeps the library of what it shows, so showing a mod's model in one tab never
    // empties another tab's textures. All of them (and the import's and the animation import window's) share one
    // memory budget by RAM, TextureBudget.Shared: clamp(RAM/16, 128-512 MB).
    const string GameScope = "", LoadOrderScope = "<load order>";
    readonly Dictionary<string, TextureLibrary> _textureLibraries = new(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<string> _textureLru = new();

    /// The game's own textures.
    TextureLibrary Textures => TexturesFor(GameScope);

    TextureLibrary TexturesFor(string scope)
    {
        if (_textureLibraries.TryGetValue(scope, out var lib)) { _textureLru.Remove(scope); _textureLru.AddFirst(scope); return lib; }
        lib = scope == LoadOrderScope ? CreateTextureLibrary(rel => Winners.Winner(rel, workshopFirst: true)?.File)   // the working mod counts as installed, as for the model
            : scope.Length > 0 ? CreateTextureLibrary(ModFileIn(scope))
            : GameTextureLibrary(_studio);
        lib.MaxSize = PreviewTextureMaxSize;
        _textureLibraries[scope] = lib; _textureLru.AddFirst(scope);
        // a few are kept; a preview still showing an older one keeps its own reference until it shows something else
        while (_textureLru.Count > 4) { _textureLibraries.Remove(_textureLru.Last!.Value); _textureLru.RemoveLast(); }
        return lib;
    }

    /// The game's textures for every preview of a dump (the window's game scope, the animation import window): one
    /// library per opened dump, so a texture is decoded once for all of them.
    internal static TextureLibrary GameTextureLibrary(Studio studio)
    {
        UseTextureDiskCache();
        return studio.Vanilla is { } v
            ? GameLibraries.GetValue(v, store => new TextureLibrary(rel => store.Read(rel), (d, p) => studio.Game.Decompress(d, p)) { MaxSize = PreviewTextureMaxSize })
            : new TextureLibrary(rel => studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p)) { MaxSize = PreviewTextureMaxSize };
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VanillaStore, TextureLibrary> GameLibraries = new();

    /// Decoded preview textures are kept on disk between sessions (%LOCALAPPDATA%\OotModStudio\texcache, at most 1 GB).
    static void UseTextureDiskCache()
    {
        if (TextureDiskCache.Folder == null) TextureDiskCache.UseFolder(Path.Combine(Workspace.AppPaths.Local, "texcache"));
    }

    // ------------------------------------------------------------------ light 3D
    /// The longest side a preview texture keeps: 1024 px in light 3D mode, else as stored.
    static int PreviewTextureMaxSize => ModelViewport.Light ? PreviewBudget.LightMaxTextureSize : 0;

    /// Light 3D (no MSAA, textures at most 1024 px, 30 fps): the setting when there is one (StudioConfig.Light3D), else
    /// on for PCs with little memory or a weak GPU (PreviewBudget.LightByDefault).
    static bool WantsLight3D(bool? setting) => setting ?? PreviewBudget.LightByDefault(PreviewBudget.Ram, GlSupport.Renderer);

    /// Applies the light 3D setting now (Settings calls this after changing StudioConfig.Light3D): texture sizes and
    /// the frame rate change at once; MSAA changes for previews made after (each preview's context keeps its own).
    internal void ApplyLight3D()
    {
        bool light = WantsLight3D(_cfg.Light3D);
        if (light == ModelViewport.Light) return;
        ModelViewport.Light = light;
        foreach (var lib in _textureLibraries.Values) lib.MaxSize = PreviewTextureMaxSize;
        GameTextureLibrary(_studio).MaxSize = PreviewTextureMaxSize;
        foreach (var v in _viewports) v.Viewport.ClearTextureCache();
        Log(light ? "3D previews: light mode (no smoothing, textures up to 1024 px, 30 frames a second)." : "3D previews: full quality.");
    }

    /// The place a preview's textures are read from: the load order, a mod's romfs folder, or the game alone.
    static string ScopeOf(string? modRomfs, bool loadOrder) =>
        loadOrder ? LoadOrderScope : modRomfs == null ? GameScope : Path.GetFullPath(modRomfs).TrimEnd('\\', '/');

    /// A mod's own copy of a romfs path, when its romfs folder has one.
    static Func<string, string?> ModFileIn(string? modRomfs) => rel =>
        modRomfs != null && Path.Combine(modRomfs, rel.Replace('/', Path.DirectorySeparatorChar)) is var f && File.Exists(f) ? f : null;

    /// Textures from a mod's file when <paramref name="modFile"/> names one for the romfs path, else the game's.
    TextureLibrary CreateTextureLibrary(Func<string, string?> modFile)
    {
        UseTextureDiskCache();
        return new(rel => modFile(rel) is { } f ? File.ReadAllBytes(f) : _studio.Vanilla?.Read(rel), (data, path) => _studio.Game.Decompress(data, path))
            { StampOf = rel => modFile(rel) is { } f ? LoadOrderFiles.StampOf(f) : "" };
    }
    // (missing optional textures are summarised once per model in ShowInViewport)

    /// Forgets decoded textures, so files changed on disk are read again: every live preview gets a fresh library
    /// of the place it reads from and draws again.
    void ClearTextureCache()
    {
        foreach (var lib in _textureLibraries.Values) lib.Clear();   // their textures leave the shared budget now
        _textureLibraries.Clear(); _textureLru.Clear();
        Winners.Invalidate();
        foreach (var v in _viewports)
        {
            if (v.Viewport.Textures is TextureLibrary) v.Viewport.Textures = TexturesFor(v.Scope);
            v.Viewport.Invalidate();
        }
    }

    /// Shows a model: decodes its textures in parallel first (so drawing never stalls), then hands it to the viewport.
    /// <paramref name="modRomfs"/>: a mod whose textures come before the game's; <paramref name="loadOrderTextures"/>:
    /// the enabled mods' in load order instead. When <paramref name="stillWanted"/> says the tab moved on while the
    /// textures loaded, nothing is shown. <paramref name="of"/>: the character, item or file it is the model of (null: only
    /// looked at, as a swap's source): joint edits are saved into that one and no other.
    async Task ShowInViewport(ModelViewport vp, PreviewModel? model, string? modRomfs, Func<bool>? stillWanted = null, bool loadOrderTextures = false, object? of = null)
    {
        string scope = ScopeOf(modRomfs, loadOrderTextures);
        var textures = TexturesFor(scope);
        Dictionary<string, string> stamps = [];
        if (model != null)
        {
            var names = model.Materials.Select(m => m.Albedo).OfType<string>().Distinct().ToList();
            var drawn = model.Materials.SelectMany(PreviewPictures.Colours).Distinct().ToList();
            var all = drawn.Concat(model.Materials.SelectMany(PreviewPictures.Maps)).Distinct().ToList();   // (the maps are read while it shows)
            _status.Text = $"Loading {names.Count} texture(s)…";
            stamps = await Task.Run(() => textures.Freshen(all));   // files written since they were last read
            try { await textures.PrefetchAsync(drawn); } catch (Exception e) { Log("Texture loading stopped: " + e.Message); }
            var missing = names.Where(n => textures.GetError(n) != null).ToList();
            if (missing.Count > 0) Log($"{model.Name}: {missing.Count} of {names.Count} textures aren't in the game files ({string.Join(", ", missing.Take(3))}{(missing.Count > 3 ? ", …" : "")}); those parts use a flat colour.");
            _status.Text = "";
            if (stillWanted != null && !stillWanted()) return;
            if (vp.IsDisposed) return;
        }
        if (_viewports.Find(x => x.Viewport == vp) is { } entry) {
            entry.Scope = scope; entry.Of = of;
            bool moved = entry.TexturesMoved(stamps);
            if (moved && ReferenceEquals(vp.Textures, textures)) vp.ClearTextureCache();
        }
        if (!ReferenceEquals(vp.Textures, textures)) vp.Textures = textures;
        vp.Model = model;
        vp.HiddenBones.Clear();
        if (model != null) foreach (var b in model.DefaultHidden) vp.HiddenBones.Add(b);
        FillPreviewParts(vp, model);
        vp.Invalidate();
    }

    /// Creates a viewport inside a preview frame's oval stage. Returns null (and keeps the placeholder) if OpenGL 3.3 isn't available.
    ModelViewport? CreateViewport(PreviewFrame frame)
    {
        if (NoViewportsForTests) return null;   // integration: the screenshot harness keeps the placeholder (GL needs the main thread)
        // GL is probed once, before the first viewport: a PC without OpenGL 3.3 keeps the placeholder instead of an
        // error dialog when the viewport's window is made (MSAA is dropped first when only that fails)
        if (!GlSupport.Probed)
        {
            bool ok = GlSupport.EnsureProbed();
            ModelViewport.Light = WantsLight3D(_cfg.Light3D);
            if (!ok) Log($"3D preview unavailable (OpenGL 3.3 needed): {GlSupport.Failure}");
            else if (GlSupport.Samples == 0) Log("3D preview: this graphics driver offers OpenGL 3.3 without anti-aliasing; previews draw without it.");
            if (ModelViewport.Light && ok) Log($"3D previews: light mode ({(_cfg.Light3D == true ? "chosen in Settings" : "this PC's memory or graphics")}): no smoothing, textures up to 1024 px, 30 frames a second.");
        }
        if (!GlSupport.Available) return null;
        try
        {
            var vp = new ModelViewport { Dock = DockStyle.Fill, Background = ViewportBackground.Vignette, MapsFollow = true, FollowTravel = true };
            StyleViewport(vp);
            frame.Stage.Controls.Clear();
            frame.Stage.Controls.Add(vp);
            frame.DrawsOval = false;
            Action restyle = () => StyleViewport(vp);
            Theme.Changed += restyle;
            var entry = new LiveViewport(vp);
            _viewports.Add(entry);
            // a closed screen's viewport is no longer kept alive, styled or switched
            vp.Disposed += (_, _) => { Theme.Changed -= restyle; _viewports.Remove(entry); };
            AddPreviewToggles(frame, entry);
            return vp;
        }
        catch (Exception e)
        {
            Log("3D preview unavailable (OpenGL 3.3 needed): " + e.Message);
            return null;
        }
    }

    /// Previews are lit with the maps: as picked, else unless this PC draws the light 3D previews.
    bool PreviewMapsOn => _cfg.PreviewMaps ?? !ModelViewport.Light;

    /// The dropdowns and switches along the bottom of the preview, a centred row per group: how it is viewed, what the game
    /// draws on it, and the skeleton's tools while the skeleton shows. The view switches are shared by all previews.
    void AddPreviewToggles(PreviewFrame frame, LiveViewport live)
    {
        var vp = live.Viewport;
        var textured = new ToggleField("Textured", _cfg.PreviewTextured);
        var skeleton = new ToggleField("Skeleton", _cfg.PreviewSkeleton);
        var wire = new ToggleField("Wireframe", false);
        var show = new PreviewMapsPicker(vp);
        live.Shows = show;
        show.SetMaps(PreviewMapsOn ? PreviewMaps.All : PreviewMaps.None);
        show.Enabled = _cfg.PreviewTextured;
        vp.Textured = _cfg.PreviewTextured; vp.ShowSkeleton = _cfg.PreviewSkeleton;
        live.Textured = textured; live.Skeleton = skeleton;
        // one setting for every preview: each one's viewport follows, and so does each one's own switch
        textured.CheckedChanged += (_, _) => { _cfg.PreviewTextured = textured.Checked; _cfg.Save(); foreach (var v in _viewports) { v.Viewport.Textured = textured.Checked; if (v.Textured != null) v.Textured.Checked = textured.Checked; if (v.Shows != null) v.Shows.Enabled = textured.Checked; } };
        // with or without maps is kept; looking at one map is for now. Each preview follows, as with the switches
        show.Picked += (_, _) =>
        {
            if (vp.Maps is PreviewMaps.All or PreviewMaps.None) { _cfg.PreviewMaps = vp.Maps == PreviewMaps.All; _cfg.Save(); }
            foreach (var v in _viewports) v.Shows?.SetMaps(vp.Maps);
        };
        skeleton.CheckedChanged += (_, _) => { _cfg.PreviewSkeleton = skeleton.Checked; _cfg.Save(); foreach (var v in _viewports) { v.Viewport.ShowSkeleton = skeleton.Checked; if (v.Skeleton != null) v.Skeleton.Checked = skeleton.Checked; } };
        wire.CheckedChanged += (_, _) => vp.Wireframe = wire.Checked;
        // the "as in game" switches (detail level, worn tunic, gear): they read the shown model's place
        // as the preview's textures do (the load order's winner, the shown mod over the game, or the game), plain
        var gameBar = new PreviewGameBar(vp, rel => PreviewPlainFile(live.Scope, rel));
        live.GameBar = gameBar;
        foreach (var t in new[] { textured, gameBar.Colours, wire, skeleton }) t.Margin = new Padding(3, 0, 3, 0);
        var rows = new CentredRows { Padding = new Padding(0, 2, 0, 2) };
        rows.Row(textured, show, gameBar.Colours, wire, skeleton);
        rows.Row(gameBar);
        // the skeleton editor's controls, while the skeleton shows (SkeletonBar; saving: MainForm.JointSave.cs)
        rows.SetAside(new SkeletonBar(vp, JointSaves(vp)));   // a box at the right of the rows, which move left for it
        var under = new PreviewRows(rows);
        frame.Controls.Add(under);
        under.BringToFront();
        vp.MouseFirst = frame;   // its top and bottom edge resize it
        // The camera hints move to a tooltip on the preview itself.
        frame.Hints = "";
        Ui.Tip(vp, "Drag: rotate  ·  Right-drag: pan  ·  Wheel: zoom  ·  Double-click or F: frame  ·  Top or bottom edge: drag to resize, double-click to reset");
        Theme.Apply(under);
    }

    /// A romfs file as a preview's place has it (<paramref name="scope"/>: the load order, a mod's romfs folder, or the
    /// game), decompressed; null when neither the place nor the game has it.
    byte[]? PreviewPlainFile(string scope, string rel)
    {
        try
        {
            var f = scope == LoadOrderScope ? Winners.Winner(rel, workshopFirst: true)?.File : scope == GameScope ? null : ModFileIn(scope)(rel);
            var b = f != null ? File.ReadAllBytes(f) : _studio.Vanilla?.Read(rel);
            return b is { Length: > 4 } && b[0] == 0x28 && b[1] == 0xB5 ? _studio.Game.Decompress(b, rel) : b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// A preview made by <see cref="CreateViewport"/> that is still open (every tab's, and the import screen's):
    /// its display switches and the place its textures are read from.
    sealed class LiveViewport(ModelViewport viewport)
    {
        public ModelViewport Viewport { get; } = viewport;
        public ToggleField? Textured, Skeleton;
        public PreviewMapsPicker? Shows;
        public PreviewGameBar? GameBar;
        public string Scope = GameScope;
        /// What the shown model is the model of (ShowInViewport).
        public object? Of;
        /// What each texture's file was when this preview last took it (TextureLibrary.Freshen).
        readonly Dictionary<string, string> _textures = new(StringComparer.Ordinal);
        /// Takes the files as they are now; true when one shown before is another file now.
        public bool TexturesMoved(Dictionary<string, string> now)
        {
            bool moved = false;
            foreach (var (name, stamp) in now) { moved |= _textures.TryGetValue(name, out var was) && was != stamp; _textures[name] = stamp; }
            return moved;
        }
    }
    readonly List<LiveViewport> _viewports = [];

    internal static void StyleViewport(ModelViewport vp)
    {
        // the stage is black in every scheme (the model reads best on it)
        vp.VignetteCenter = Color.FromArgb(28, 28, 28);
        vp.VignetteEdge = Color.Black;
        vp.VignetteRim = Color.FromArgb(235, Theme.StageRim);
        vp.VignetteFeather = 0.022f;
        vp.VignetteOutside = Theme.Back;
        // a liquid-glass rounded rectangle filling the preview (PreviewFrame/Glass draw the same)
        vp.GlassFrame = true;
        vp.GlassRadius = 18f * vp.DeviceDpi / 96f;
        vp.GlassWidth = 10f * vp.DeviceDpi / 96f;
        if (vp.Parent?.Parent is PreviewFrame f) f.PerformLayout();
        vp.Invalidate();
    }

    /// Loads a model file (vanilla or from a mod) for preview. Runs the slow part off the UI thread.
    async Task<PreviewModel?> LoadPreviewModel(string? diskPath, string romfsPath, byte[]? raw = null)
    {
        try
        {
            return await Task.Run(() =>
            {
                if (!_studio.EnsureExternalStrings()) throw new InvalidOperationException("Set the game dump in Settings so OoT model names can be read.");
                raw ??= File.ReadAllBytes(diskPath!);
                var plain = raw.Length > 4 && raw[0] == 0x28 && raw[1] == 0xB5 ? _studio.Game.Decompress(raw, romfsPath) : raw;
                return PreviewModelLoader.Load(plain, Path.GetFileName(romfsPath));
            });
        }
        catch (Exception e) { Log($"Preview of {romfsPath} failed: {e.Message}"); return null; }
    }

    // ------------------------------------------------------------------ the Mods tab's preview: one of the mod's models
    // The picker (ModModelPicker) lists every model the selected mod changes or adds, from the file names alone; only
    // the one shown is loaded. Loaded models go in the previews' shared cache (_modelCache, by size: RAM/32, 64-256 MB),
    // their textures in the mod's texture library (the shared texture budget); the viewport drops the previous model's
    // GPU buffers and textures when another is shown (ModelViewport.Model). The pick is kept per mod for the session.

    readonly Dictionary<string, string> _modModelPicks = new(StringComparer.OrdinalIgnoreCase);   // mod name -> romfs path
    LibraryMod? _modPickerMod;               // the mod whose models the picker lists
    string? _modShownFor;                    // the mod the shown model belongs to
    ModModelChoice? _modShown;               // the model the preview shows (or is loading)
    string? _modShownStats;                  // "12,345 triangles · 98 bones · 12 materials", once loaded
    int _modListTicket, _modModelTicket;     // newer requests win: an older one finishing late shows nothing
    Task? _modModelLoad;                     // the load in flight: a quick run of picks waits for it, then loads only the last

    /// The line the preview's caption gives the shown model: "Showing Young Link's body (Dampe) · 12,345 triangles · …"
    /// (the picker says which of how many).
    internal static string ShownModelLine(ModModelChoice shown, string? stats) => $"Showing {shown.Name}" + (stats != null ? " · " + stats : "");

    /// Tests: how a mod's files are listed for the preview (null: <see cref="LibraryMod.Files"/>). Read on the window's
    /// thread, run on the pool.
    [ThreadStatic] internal static Func<LibraryMod, List<(string RomfsPath, string FullPath)>>? ModFilesForTests;

    async Task PreviewMod(LibraryMod? m)
    {
        int ticket = ++_modListTicket;
        if (m == null) { _modPickerMod = null; _modModelPicker.Show([], -1); return; }
        // every model the mod changes or adds (names only); the first shown: the one picked before, else the player's
        // body, else the model the game draws for the mod: the one its actor packs point at (a model swap leaves the
        // character's own model file alone), else its first model with a mesh (not an animation set's skeleton)
        // Files() walks the mod's whole folder (romfs/, exefs/ and its build records) every time: on a pool thread,
        // so a big mod doesn't hold the window up on each click; a selection that moved on meanwhile wins
        var walk = ModFilesForTests ?? (x => x.Files());
        var (files, stamp) = await Task.Run(() => (walk(m), ModFilesStamp(m)));
        if (ticket != _modListTicket || _selectedMod?.Name != m.Name || IsDisposed) return;
        var choices = ModModelChoices.For(files.Select(f => f.RomfsPath));
        string? remembered = _modModelPicks.GetValueOrDefault(m.Name);
        string? main = remembered == null && ModModelChoices.NeedsPackModel(choices)
            ? await Task.Run(() => Catalog.ModModels.MainModel(_studio, m.Folder, files.Select(f => f.RomfsPath)))
            : null;
        if (ticket != _modListTicket || _selectedMod?.Name != m.Name) return;   // selection moved on while the packs were read
        _modPickerMod = m; _modShownStamp = stamp;
        _modModelPicker.Show(choices, ModModelChoices.DefaultIndex(choices, remembered, main, m.Info.TargetCharacter));
        await ShowModModel(m, _modModelPicker.Current);
    }

    /// Shows one of the mod's models (null: none) and names it in the caption. Off the UI thread: reading and
    /// decoding the model (LoadPreviewModel) and its textures (ShowInViewport).
    async Task ShowModModel(LibraryMod m, ModModelChoice? choice)
    {
        int ticket = ++_modModelTicket;
        bool Wanted() => ticket == _modModelTicket && _selectedMod?.Name == m.Name && !IsDisposed;
        bool same = _modShownFor == m.Name && choice != null && _modShown?.RomfsPath == choice.RomfsPath;   // read again: seen from the same place
        _modShownFor = m.Name; _modShown = choice; _modShownStats = null;
        ShowModPreview(m);
        _modViewport ??= CreateViewport(_modPreview);
        // the picker sits over the display switches (made with the viewport, docked after it otherwise)
        if (_modViewport != null && _modPreview.Controls.GetChildIndex(_modModelPicker, false) > 0) _modModelPicker.BringToFront();
        if (_modViewport == null) return;
        if (choice == null) { _modViewport.Model = null; return; }
        // a model still loading: this pick waits for it, and loads only if nothing was picked since
        if (_modModelLoad is { IsCompleted: false } busy) { try { await busy; } catch { } if (!Wanted()) return; }
        string full = m.Facts.Files.FirstOrDefault(f => string.Equals(f.RomfsPath, choice.RomfsPath, StringComparison.OrdinalIgnoreCase)).FullPath
                      ?? Path.Combine(m.Romfs, choice.RomfsPath.Replace('/', Path.DirectorySeparatorChar));
        string key = "mods|" + LoadOrderFiles.StampOf(full);   // a rebuilt model (new time or size) is read again
        if (!_modelCache.TryGet(key, out var model))
        {
            var load = LoadPreviewModel(full, choice.RomfsPath);
            _modModelLoad = load;
            model = (await load)!;
            if (model != null) _modelCache.Add(key, model);   // the least recently shown go first once past the budget
        }
        if (!Wanted()) return;   // another model or mod was picked while this one loaded
        _modViewport.KeepView = same && _modViewport.Model != null;
        try { await ShowInViewport(_modViewport, model, m.Romfs, Wanted); }
        finally { _modViewport.KeepView = false; }
        if (!Wanted()) return;
        if (model != null) { _modShownStats = $"{model.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles · {model.Bones.Count} bones · {model.Materials.Count} materials"; ShowModPreview(m); }
    }
}
