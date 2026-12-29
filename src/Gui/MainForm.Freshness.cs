using OotModStudio.Mods;
using OotModStudio.Preview.Render;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Gui;

/// What is on screen follows what is on disk, by itself: after any change (a write into a mod from any tab, a mod's
/// folder changed outside, a mod switched, moved, deleted or put back, another working mod) and whenever a tab comes
/// into view. One place asks one question, <see cref="FreshenShown"/>: is the model, its textures or the list in view
/// made from files that have changed since? Only then is it read again, keeping the camera and the animation; when
/// nothing changed, nothing is loaded or drawn. Hidden tabs do nothing until they are shown.
public sealed partial class MainForm
{
    Action? _freshenSoon;
    bool _freshening, _freshenAgain;
    int _changes;              // writes and folder changes seen (any thread)
    int _schedulesSeen;        // the changes Schedules had when it was last in view
    int _marksVersion = -1;    // the load order the Models list's marks were made from
    int _listVersion = -1;     // the one the list was last filled from (it can fill before the tab is first seen)

    /// Tests and measurements: how many times something in view was read again.
    internal int Freshened;

    /// Called once the tabs exist (InitTabRefresh).
    void InitFreshness(HeadlessTabs tabs)
    {
        if (_freshenSoon != null) return;
        _freshenSoon = Ui.Debounce(this, 350, () => _ = FreshenShown());   // writes come in bursts
        void Changed() { Interlocked.Increment(ref _changes); if (IsHandleCreated) OnWindowThread(() => _freshenSoon?.Invoke()); }
        Action<ModWrite> write = _ => Changed();
        Action<string> folder = _ => Changed();
        ModWrites.Changed += write;
        ModFacts.Changed += folder;
        Disposed += (_, _) => { ModWrites.Changed -= write; ModFacts.Changed -= folder; };
        WorkingModChanged += _ => _freshenSoon?.Invoke();
        tabs.SelectedIndexChanged += (_, _) => _freshenSoon?.Invoke();
        if (_filesInner != null) _filesInner.SelectedIndexChanged += (_, _) => _freshenSoon?.Invoke();
    }

    /// Reads again what is in view and no longer as its files are. On the window's thread.
    internal async Task FreshenShown()
    {
        if (IsDisposed || Life.IsCancellationRequested) return;
        if (_freshening) { _freshenAgain = true; return; }
        // a mod half written, or a drag under way: once it has ended
        if (_writes.Writing || MouseButtons != MouseButtons.None) { _freshenSoon?.Invoke(); return; }
        _freshening = true;
        try
        {
            string tab = CurrentTabName;
            if (tab != "Schedules") _schedulesLeft = true;
            switch (tab)
            {
                case "Models": await FreshenModels(); break;
                case "Mods": await FreshenMods(); break;
                case "Model files": await FreshenModelFile(); break;
                case "Workshop": await FreshenWorkshopFile(); break;
                case "Schedules": FreshenSchedules(); break;
            }
            foreach (var live in _viewports.ToList()) if (live.Viewport is { IsDisposed: false, Visible: true }) await FreshenTextures(live);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log("Couldn't bring what is shown up to date: " + e.Message); }
        finally
        {
            _freshening = false;
            if (_freshenAgain) { _freshenAgain = false; _freshenSoon?.Invoke(); }
        }
    }

    // ------------------------------------------------------------------ Models

    async Task FreshenModels()
    {
        if (_catalog == null) return;
        _ = Winners;   // made on this thread, read on the pool
        int version = await Task.Run(() => Winners.Version);
        if (IsDisposed) return;
        if (_marksVersion != version)
        {
            bool first = _marksVersion < 0 && _listVersion == version;
            _marksVersion = version;
            if (!first)
            {
                // the gold "modded" marks, the sources "in your mods" and the replaced animations
                Freshened++;
                FillModelsList();
                if (_charsView is { Swap: not null } cv) FillSwapSources(cv);
                if (_itemsView is { Swap: not null } iv) FillItemSwapSources(iv);
                Sets.RaiseChanged();
            }
        }
        if (_modelsTab.Shown is not { Selected: { } e, Viewport: { } vp } v || v.SwapPreviewing || v.ShownKey == null) return;
        if (!vp.JointEdits.IsEmpty) return;   // joint edits not saved yet belong to the model on screen
        string key = (await ResolveCatalogModel(e, v.ShowMods.Checked)).Key;
        if (IsDisposed || v.Selected != e || v.SwapPreviewing || v.ShownKey == key) return;
        Freshened++;
        await ReloadShown(v);
    }

    // ------------------------------------------------------------------ Mods

    /// The files the Mods preview and details are made from, as they are now.
    static string ModFilesStamp(LibraryMod m)
    {
        var h = new HashCode();
        foreach (var (file, length, ticks) in m.Facts.Entries) { h.Add(file, StringComparer.OrdinalIgnoreCase); h.Add(length); h.Add(ticks); }
        return m.Name + "|" + m.Facts.Entries.Count + "|" + h.ToHashCode();
    }

    string? _modShownStamp;   // ModFilesStamp of what PreviewMod showed last

    async Task FreshenMods()
    {
        if (_selectedMod is not { } m || _modPickerMod == null || _modShownStamp == null) return;
        string now = await Task.Run(() => ModFilesStamp(m));
        if (IsDisposed || _selectedMod?.Name != m.Name || now == _modShownStamp) return;
        Freshened++;
        await PreviewMod(m);
        // the details (its parts, what it changes) too, unless something is being typed there
        if (_selectedMod?.Name == m.Name && !_modDetails.ContainsFocus) ShowModDetails(_selectedMod);
    }

    // ------------------------------------------------------------------ Files

    string? _modelFileStamp, _workshopFileStamp;   // the file each preview was read from, as it was

    async Task FreshenModelFile()
    {
        if (_modelViewport is not { } vp || !vp.JointEdits.IsEmpty || Selected().FirstOrDefault() is not { DiskPath: { } file } || _modelFileStamp == null) return;
        if (LoadOrderFiles.StampOf(file) == _modelFileStamp) return;
        Freshened++;
        await PreviewSelectedModel();
    }

    async Task FreshenWorkshopFile()
    {
        if (_workshopViewport == null || _modFiles.SelectedItems.Count == 0 || _modFiles.SelectedItems[0].Tag is not string file || _workshopFileStamp == null) return;
        if (LoadOrderFiles.StampOf(file) == _workshopFileStamp) return;
        Freshened++;
        await PreviewWorkshopFile();
    }

    // ------------------------------------------------------------------ Schedules

    /// Mods changed while another tab was in view: the schedules and the in-game text are read again (unsaved edits
    /// are kept). Its own writes happen in view, and it shows those itself.
    void FreshenSchedules()
    {
        int now = Volatile.Read(ref _changes);
        if (_schedules is not { IsDisposed: false, Session.Loaded: true }) return;   // reads everything when first shown
        bool changed = _schedulesSeen != now, left = _schedulesLeft;
        _schedulesSeen = now; _schedulesLeft = false;
        if (!changed || !left) return;
        Freshened++;
        RefreshSchedulesTab();
    }

    bool _schedulesLeft;   // another tab was in view since

    // ------------------------------------------------------------------ textures

    /// A preview's textures whose files changed (or are there now, or gone) are read again and drawn.
    async Task FreshenTextures(LiveViewport live)
    {
        var vp = live.Viewport;
        if (vp.Textures is not TextureLibrary lib || lib.StampOf == null || vp.Model == null) return;
        var names = vp.TextureNames();
        if (names.Count == 0) return;
        var now = await Task.Run(() => lib.Freshen(names));
        if (IsDisposed || vp.IsDisposed || !ReferenceEquals(vp.Textures, lib) || !live.TexturesMoved(now)) return;
        Freshened++;
        try { await lib.PrefetchAsync(names); } catch (Exception e) { Log("Texture loading stopped: " + e.Message); }
        if (!vp.IsDisposed && ReferenceEquals(vp.Textures, lib)) vp.ClearTextureCache();   // also draws again
    }
}
