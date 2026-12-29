using OotModStudio.Gui.Schedule;

namespace OotModStudio.Gui;

/// Schedules tab and the "Import animation" window (self-contained: see Gui/Schedule).
/// Hooks (in MainForm's constructor): tabs.TabPages.Add(BuildSchedulesTab()); and a button that calls
/// OpenAnimationImport() (e.g. on the Characters tab, with the selected character's model path).
public sealed partial class MainForm
{
    SchedulePanel? _schedules;

    TabPage BuildSchedulesTab()
    {
        var page = new TabPage("Schedules");
        // text edits are kept between sessions (not in a test run: a window built there must not touch the real drafts)
        if (!Workspace.StudioConfig.RunningUnderTests) Dialogue.DialogueDrafts.Shared ??= new Dialogue.DialogueDrafts();
        _schedules = new SchedulePanel(_studio, () => string.IsNullOrWhiteSpace(_cfg.ModRoot) ? null : _cfg.ModRoot, s => UI(() => Log(s)), ScheduleStoreForTests ?? (Workspace.StudioConfig.RunningUnderTests ? OotModStudio.Schedule.NodeStore.Throwaway() : null));   // integration: a throwaway box in the screenshot harness (null: the user's)
        // writing into a mod whose copy of an edited table differs: asked here, instead of refused with "make them again"
        _schedules.Session.ReplaceDiffering = question =>
            MessageBox.Show(this, question, "Save to mod", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        page.Controls.Add(_schedules);
        // the working mod (the chip) is the mod the Schedules tab reads and writes: its "Editing:" line follows at once
        WorkingModChanged += _ => { if (_schedules is { IsDisposed: false } p) p.WorkingModChanged(); };
        // the text layer goes on at every install: a save to it is a change waiting, so the install check runs again
        // (its plan key has the layer's files) and the Install button lights up
        Action<string> layerSaved = root => { if (!IsDisposed && Workspace.PathsEqual.Same(root, _cfg.ModLibrary)) UI(RefreshInstallState); };
        Dialogue.TextLayer.Saved += layerSaved;
        Disposed += (_, _) => Dialogue.TextLayer.Saved -= layerSaved;
        // DLG-B3: a write from the Schedules tab waits for a swap's write (both read and write the message archives),
        // and holds installs while it writes (its own write session, WorkingModWrite.InSession)
        _schedules.WriteRefusal = () => _writes.Writing
            ? "A swap (or another write) is writing into a mod right now. Save again when it has finished: nothing was saved, and your edits are still here."
            : null;
        // DLG-C2: the Lines page reads its text again when a mod's message archive is written (a swap, a name plate)
        // and when the mods that are on change (GameTextMaybeChanged, from the install check), once nothing is being written
        _schedules.DialoguePage.WritesUnderWay = () => _writes.Writing;
        Action<Mods.ModWrite> written = w =>
        {
            if (Dialogue.DialogueStore.ArchiveLanguage(w.RomfsPath) == null || IsDisposed) return;
            UI(() => { if (_schedules is { IsDisposed: false } p) p.DialoguePage.TextChangedOutside(w.Mod.Root, w.RomfsPath); });
        };
        Mods.ModWrites.Changed += written;
        Disposed += (_, _) => Mods.ModWrites.Changed -= written;
        return page;
    }

    string? _gameTextKey;

    /// Called with the install check's mods (the ones that are on, in load order): when what the game's text is made
    /// of changed since the last call (a mod switched, installed, moved, its message archives or swap record written),
    /// the Lines page's "in the game" text is read again (DLG-C2). Cheap: the mods' kept file facts, no file is read.
    void GameTextMaybeChanged(IReadOnlyList<Mods.LibraryMod> enabled)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var m in enabled)
        {
            sb.Append(m.Folder).Append('|');
            try
            {
                foreach (var (file, length, ticks) in m.Facts.Entries)
                    if (file.Contains(System.IO.Path.DirectorySeparatorChar + "Mals" + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) sb.Append(file).Append('*').Append(length).Append('*').Append(ticks).Append('|');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            sb.Append(Dialogue.SwapTextRecord.StampOf(m.Folder)).Append('\n');
        }
        string key = sb.ToString();
        bool changed = _gameTextKey != null && key != _gameTextKey;
        _gameTextKey = key;
        if (changed && _schedules is { IsDisposed: false } p) p.DialoguePage.TextChangedOutside(null, null);
    }

    Task<int> KeepInStorage(IReadOnlyList<OotModStudio.Schedule.ImportedMove> moves) => _schedules is { IsDisposed: false } p ? p.KeepImported(moves) : Task.FromResult(0);

    /// Opens the animation import window, for a character's model (romfs path) when one is given.
    void OpenAnimationImport(string? targetModel = null, string? file = null)
    {
        var f = new AnimImportForm(_studio, () => string.IsNullOrWhiteSpace(_cfg.ModRoot) ? null : _cfg.ModRoot, s => UI(() => Log(s)), targetModel, file, catalog: _catalog) { Keep = KeepInStorage };
        f.Show(this);
    }

}
