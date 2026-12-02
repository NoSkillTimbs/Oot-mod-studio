using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Right-click menus for mods, models, mod files and dump entries.
public sealed partial class MainForm
{
    static new ContextMenuStrip Menu(params (string Text, Action? Click)[] items)   // (hides the unused MainMenu-era Form.Menu)
    {
        var m = new ContextMenuStrip { Renderer = Theme.StudioLook ? new MenuLook() : new ToolStripProfessionalRenderer(MenuColorTable.ContextMenus()) { RoundedEdges = false }, ShowImageMargin = false };
        foreach (var (text, click) in items)
        {
            if (text == "-") { m.Items.Add(new ToolStripSeparator()); continue; }
            var it = new ToolStripMenuItem(text) { ForeColor = Theme.Text, Enabled = click != null };
            if (click != null) it.Click += (_, _) => click();
            m.Items.Add(it);
        }
        m.Opening += (_, _) => { m.BackColor = Theme.Surface; foreach (ToolStripItem i in m.Items) i.ForeColor = i.Enabled ? Theme.Text : Theme.Muted; };
        return m;
    }

    /// Shows a menu made for this one right-click and releases it when it closes (each used to stay alive).
    static void Popup(ContextMenuStrip menu, Control at, Point where) => menu.PopupAt(at, where);

    void CopyText(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException) { Toast(Tone.Warn, "The clipboard is in use by another program; copy again in a moment."); }
    }

    // ------------------------------------------------------------------ mods
    /// The mod menu: Work on this mod first; moves stay within the mod's group; Delete and Clear have Undo.
    ContextMenuStrip ModMenuNew(LibraryMod m)
    {
        var group = Shell2.ModOrder.Group(_studio.Library, m.IsImported);
        int i = group.FindIndex(x => x.Name == m.Name), n = group.Count;
        bool working = WorkingMod is { } wm && PathsEqual.Same(wm.Root, m.Folder);
        var items = new List<(string Text, Action? Click)>
        {
            // the working mod's line is a heading, not a button (it says what is true)
            (working ? "✎ You're working on this mod" : "Work on this mod", working ? null : () => { SetWorkingMod(m.Folder); UpdateWorkingMarks(); ShowModDetails(m); }),
            (m.Enabled ? "Turn off" : "Turn on", () => SetModEnabled(m, !m.Enabled)),
            ("-", null),
        };
        // only the moves that can happen (no greyed-out items without a reason)
        foreach (var (text, to) in GroupMoves(i, n)) items.Add((text, async () => await MoveModTo(m, to)));
        items.AddRange(new (string, Action?)[] {
            (m.IsImported ? "Count it as one of your mods" : "Count it as imported", async () =>
            {
                m.Info.Imported = !m.IsImported; m.SaveInfo();
                Log($"{m.Name} moved to {(m.IsImported ? "Imported" : "Your mods")}.");
                _selectedMod = m;
                RefreshMods();   // regroups the load order (your mods first)
                if (m.Enabled) await DeployNow();
            }),
            ("-", null),
            ("Rename…", () => RenameMod(m)),
            ("Edit in Workshop", () => { WorkOnWithNotice(m.Folder); SyncTargetCombos(); ShowTab("Files", "Workshop"); }),
            ("Open folder", () => System.Diagnostics.Process.Start("explorer.exe", m.Folder)),
            ("Export .zip…", async () => await ExportModZip(m)),
            ("Export as playable mod…", () => ExportPlayableDialog.ShowFor(this, _studio, m)),
            ("-", null),
            (FitLongHairText, async () => await FitLongHair(m)),
            (FaceGhostText, () => ShowFaceGhostFix(m)),
            ("-", null),
            ("Clear (empty it, with Undo)", async () => await ClearModInstant(m)),
            ("Delete (with Undo)", async () => await DeleteModInstant(m)) });
        return Menu([.. items]);
    }

    /// The moves a mod at group index <paramref name="i"/> of <paramref name="n"/> can make, with the group index each
    /// lands at; a move that can't happen (at the top or bottom) is left out.
    internal static List<(string Text, int To)> GroupMoves(int i, int n)
    {
        var moves = new List<(string Text, int To)>();
        if (i > 0) { moves.Add(("Move to top", 0)); moves.Add(("Move up", i - 1)); }
        if (i < n - 1) { moves.Add(("Move down", i + 1)); moves.Add(("Move to bottom", n - 1)); }
        return moves;
    }

    void SetModEnabled(LibraryMod m, bool on) => _ = SwitchMod(m, on);

    void RenameMod(LibraryMod m)
    {
        string? name = Prompt("Rename mod", "New name:", m.Info.Name);
        if (string.IsNullOrWhiteSpace(name) || name == m.Info.Name) return;
        try
        {
            bool wasEditing = m.Folder.Equals(_cfg.ModRoot, StringComparison.OrdinalIgnoreCase);
            var renamed = _studio.Library.Rename(m, name);
            if (wasEditing) SetWorkingMod(renamed.Folder);   // the chip and the rows' "✎ working" follow the new name
            _selectedMod = renamed;
            Log($"Renamed {m.Name} to {renamed.Name}");
            RefreshMods();
            SyncTargetCombos();
            if (renamed.Enabled) _ = DeployNow();   // the emulator folder follows the new name
        }
        catch (Exception e) { Toast(Tone.Bad, $"Couldn't rename {m.Info.Name}: {e.Message}"); }
    }

    /// Puts a backup back, says so with Undo (the version it replaced is kept as a backup too, and Undo restores
    /// it), and installs when the mod is on.
    /// The mod a file of the Workshop's list is in (null: none found; the session then covers every mod).
    ModTarget? ModOfFile(string file) => ModWrites.TargetOf(_studio, file);

    /// In a write session: the restore waits for an install that is copying, holds the install countdown
    /// while it writes, and is announced (ModWrites.Changed) like every other write.
    /// (async void: it is started from a menu or a toast link, like an event handler.)
    async void RestoreBackup(string file, BackupVersion v)
    {
        string name = Path.GetFileName(file);
        string? failure;
        BackupVersion? replaced;
        using (var writing = await OpenModWriteAsync(ModOfFile(file), $"the restore of {name}"))
        {
            (failure, replaced) = RestoreBackupFile(file, v, writing);
            if (failure == null) writing.Commit(); else writing.Fail();
        }
        if (IsDisposed) return;
        if (failure != null) { Toast(Tone.Bad, $"Couldn't restore {name}: {failure}"); return; }
        RefreshModFiles(); RefreshMods();
        bool on = ModFolders.ModOf(_studio.Library, file) is { Enabled: true };
        ToastAction[] undo = replaced is { } back ? [new ToastAction("Undo", () => RestoreBackup(file, back))] : [];
        Toast(Tone.Good, $"Restored {name} from the backup of {v.When:g}" + (on ? " · installing" : ". The version it replaced is backed up too."), undo);
        if (on) _ = DeployNow();
    }

    /// Restores <paramref name="v"/> over <paramref name="file"/>. Returns why it couldn't (null: done) and the backup
    /// of the version it replaced (for Undo; null when there was no file to replace). Written through
    /// <paramref name="session"/>; with none, in a session of its own for the file's mod.
    internal static (string? Failure, BackupVersion? Replaced) RestoreBackupFile(string file, BackupVersion v, ModWriteSession? session = null)
    {
        if (!File.Exists(v.File)) return ($"the backup of {v.When:g} isn't there any more", null);
        try
        {
            using var own = session == null ? ModWrites.Open(null, ModWrites.TargetOf(null, file), $"the restore of {Path.GetFileName(file)}") : null;
            // the version it replaces is backed up first (the write's Backup): Undo puts that one back
            var written = (session ?? own!).Restore(file, v);
            own?.Commit();
            return (null, VersionAt(file, written.Backup));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (e.Message, null); }
    }

    /// The backup of <paramref name="file"/> kept at <paramref name="backup"/> (a path Backups.Save returned), or null.
    static BackupVersion? VersionAt(string file, string? backup) =>
        backup == null ? null : Backups.Versions(file).FirstOrDefault(x => string.Equals(Path.GetFullPath(x.File), Path.GetFullPath(backup), StringComparison.OrdinalIgnoreCase));

    void ChooseBackup(string file)
    {
        var versions = Backups.Versions(file);
        if (versions.Count == 0) { Toast(Tone.Info, $"{Path.GetFileName(file)} has no backups yet."); return; }
        using var d = BackupsDialog(Path.GetFileName(file), versions, out var list);
        if (d.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0) RestoreBackup(file, versions[list.SelectedIndex]);
    }

    /// The Backups window: the versions newest first, [Restore] [Cancel] in a footer that can't be cut off. A
    /// FooterDialog (AutoScaleMode.Dpi, sized from L), so it scales at 150% and on a monitor change. Double-click or
    /// Enter restores the selected version.
    internal static FooterDialog BackupsDialog(string fileName, IReadOnlyList<BackupVersion> versions, out ListBox list)
    {
        var d = new FooterDialog { Text = $"Backups of {fileName}" };
        var note = new Label { Text = "Newest first. Restoring keeps the current version as a backup too.", AutoSize = false, UseMnemonic = false, Tag = "muted" };
        var box = list = new ListBox { BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, Margin = Padding.Empty };
        foreach (var v in versions) box.Items.Add($"{v.When:yyyy-MM-dd  HH:mm:ss}     {v.Size:N0} bytes");
        if (box.Items.Count > 0) box.SelectedIndex = 0;
        d.Body.Controls.Add(note);
        d.Body.Controls.Add(box);
        const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        int NoteHeight(int w) => TextRenderer.MeasureText(note.Text, d.Font, new Size(Math.Max(1, w), 0), wrap).Height;
        // ItemHeight is the 13 px default until the list has a handle: the font's line height is the floor
        int Rows(int n) => n * Math.Max(box.ItemHeight, TextRenderer.MeasureText("Ag", box.Font).Height) + 2 * SystemInformation.BorderSize.Height + 2;
        // as wide as 34 lines of text; as tall as the note and up to 12 versions (the window clamps it, the list scrolls)
        d.MeasureBody = width => width == int.MaxValue
            ? new Size(34 * Metrics.L(d), 0)
            : new Size(width, NoteHeight(width) + Metrics.S(d) + Rows(Math.Clamp(versions.Count, 3, 12)));
        d.Body.Layout += (_, _) =>
        {
            var pad = d.Body.Padding;
            int s = Metrics.S(d), w = Math.Max(1, d.Body.ClientSize.Width - pad.Horizontal);
            note.Bounds = new Rectangle(pad.Left, pad.Top, w, NoteHeight(w));
            int top = note.Bottom + s;
            box.Bounds = new Rectangle(pad.Left, top, w, Math.Max(Rows(3), d.Body.ClientSize.Height - pad.Bottom - top));
        };
        var restore = d.AddButton("Restore", () => d.DialogResult = DialogResult.OK, primary: true);
        var cancel = d.AddButton("Cancel", () => d.DialogResult = DialogResult.Cancel);
        d.AcceptButton = restore;
        d.CancelButton = cancel;
        box.DoubleClick += (_, _) => { if (box.SelectedIndex >= 0) d.DialogResult = DialogResult.OK; };
        return d;
    }

    async void RevertToOriginal(string file)
    {
        if (_studio.Mod is not { } mod) return;
        string rel = Path.GetRelativePath(mod.Romfs, file).Replace('\\', '/');
        string name = Path.GetFileName(file);
        var original = _studio.Vanilla?.Read(rel);
        if (original == null)
        {
            // without the game dump every file looked like "not a game file"
            if (_studio.Vanilla == null) NeedSetup(SetupItem.GameDump, $"Set your game dump first: the original {name} is read from it.");
            else Toast(Tone.Warn, $"{rel} isn't one of the game's files, so there's no original to go back to.", new ToastAction("Remove from mod", () => RemoveFromMod(file)));
            return;
        }
        if (Confirm.Ask(this, "Revert to original", $"Replace the mod's {name} with the game's original? The current version is kept as a backup.", "Revert to original") == null) return;
        // through ModWrites: backed up first, written whole or not at all, and the install pill hears of it. It
        // waits for an install that is copying the mods
        string? mine;
        using (var writing = await OpenModWriteAsync(ModWrites.For(_studio, mod.Root), $"the revert of {name}"))
        {
            try
            {
                mine = Backups.Save(file);   // the version Undo puts back (ModWrites finds this same copy)
                writing.WriteRaw(rel, original);
                writing.Commit();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { writing.Fail(); Toast(Tone.Bad, $"Couldn't revert {name}: {e.Message}"); return; }
        }
        if (IsDisposed) return;
        RefreshModFiles(); RefreshMods();
        Toast(Tone.Good, $"Reverted {name} to the game's original. Your version is in its backups.", VersionAt(file, mine) is { } back ? [new ToastAction("Undo", () => RestoreBackup(file, back))] : []);
    }

    /// Moves a mod file to the Recycle Bin after asking (a backup is kept first, so Undo can put it back).
    /// In a write session: the removal waits for an install that is copying, holds the install countdown,
    /// and is announced (ModWrites.Changed). One file is removed or not: the session is committed either way.
    async void RemoveFromMod(string file)
    {
        string name = Path.GetFileName(file);
        if (Confirm.Ask(this, "Remove from mod", $"Move {name} to the Recycle Bin? A backup is kept first. After the next install the game no longer gets this mod's {name}: it uses the game's own copy (or another mod's), if there is one.", "Move to the Recycle Bin") == null) return;
        string? kept;
        using (var writing = await OpenModWriteAsync(ModOfFile(file), $"the removal of {name}"))
        {
            try
            {
                try { kept = Backups.Save(file); }   // also restorable from the file's Backups… list, not only the Recycle Bin
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Toast(Tone.Bad, $"Couldn't back up {name}, so it wasn't removed: {e.Message}"); return; }
                try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
                catch (OperationCanceledException) { Toast(Tone.Info, $"Kept {name} (remove cancelled)."); return; }
                catch (Exception e) { Toast(Tone.Bad, $"Couldn't remove {name}: {e.Message}"); return; }
                if (writing.Mod != null || ModOfFile(file) != null) writing.Touched(file, kept);   // heard like a write
            }
            finally { writing.Commit(); }
        }
        if (IsDisposed) return;
        RefreshModFiles(); RefreshMods();
        // nothing is installed here: the emulator keeps the mod's copy until the next install
        ToastAction install = new("Install", () => _ = InstallClicked());
        Toast(Tone.Good, $"Removed {name} from the mod (it's in the Recycle Bin). Install so the game stops using it.", VersionAt(file, kept) is { } back ? [new ToastAction("Undo", () => RestoreBackup(file, back)), install] : [install]);
    }

    // ------------------------------------------------------------------ models, mod files, dump
    void WireContextMenus()
    {
        _models.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = _models.HitTest(e.Location).Item;
            if (hit != null && !_models.SelectedIndices.Contains(hit.Index)) { _models.SelectedIndices.Clear(); _models.SelectedIndices.Add(hit.Index); }
            var sel = Selected();
            if (sel.Count == 0) return;
            var first = sel[0];
            Menu(("Edit in Switch Toolbox", () => EditSelected()),
                 ($"Add {(sel.Count == 1 ? "to mod" : $"{sel.Count} files to mod")}", () => AddSelectedToMod()),
                 ("View original in Toolbox", () => ViewVanilla()),
                 ("-", null),
                 ("Export decompressed…", () => ExportDecompressed()),
                 (ExportGlbText, sel.Count == 1 && first.Kind == Models.ModelKind.Model && IsExportableModel(first.RomfsPath) ? async () => await ExportModelEntry(first) : null),
                 ("Copy game path", () => CopyText(string.Join(Environment.NewLine, sel.Select(x => x.RomfsPath)))),
                 ("Show in folder", first.DiskPath != null ? () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{first.DiskPath}\"") : null))
                .PopupAt(_models, e.Location);
        };

        _modFiles.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || _modFiles.GetItemAt(e.X, e.Y) is not { Tag: string file } item) return;
            item.Selected = true;
            int backups = Backups.Versions(file).Count;   // read once (each call lists the backups folder)
            Menu(("Edit in Switch Toolbox", () => EditModFileInToolbox()),
                 ("Show in folder", () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"")),
                 (ExportGlbText, _studio.Mod is { } wm && IsExportableModel(file) ? async () => await ExportToBlender(Path.GetRelativePath(wm.Romfs, file).Replace('\\', '/'), () => File.ReadAllBytes(file), wm.Romfs) : null),
                 ("-", null),
                 ("Restore previous version", backups > 0 ? () => RestoreBackup(file, Backups.Versions(file)[0]) : null),
                 ($"Backups… ({backups})", backups > 0 ? () => ChooseBackup(file) : null),
                 ("Revert to game original", () => RevertToOriginal(file)),
                 ("-", null),
                 ("Remove from mod…", () => RemoveFromMod(file)))
                .PopupAt(_modFiles, e.Location);
        };

        _nupTree.NodeMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.Node == null) return;
            _nupTree.SelectedNode = e.Node;
            var path = e.Node.Tag is (int, bool, int, string p) ? p : "";
            Popup(Menu(("Extract…", async () => await NupExtractSelected()), ("Copy path", () => CopyText(path))), _nupTree, e.Location);
        };
        _nupResults.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            int i = _nupResults.IndexFromPoint(e.Location);
            if (i < 0) return;
            _nupResults.SelectedIndex = i;
            var hit = (SearchHit)_nupResults.Items[i];
            // the same selection the Extract button reads (MainForm.DumpSelection)
            Popup(Menu(("Extract…", async () => await NupExtractSelected()), ("Copy path", () => CopyText(hit.Path))), _nupResults, e.Location);
        };
    }
}

