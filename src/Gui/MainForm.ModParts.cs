using OotModStudio.Import;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// Mods tab, under Files: the parts of the model the preview shows (its picker, ModModelPicker), with a tick box
/// each. For a 3D import, unticking leaves a part out of the model (a hat, an embroidery); the change is applied by
/// rebuilding that model from its saved source with its saved choices, so it stays the same build otherwise. For a
/// swap's model with a build record, unticking makes the same swap again without the part (<see cref="RebuildRoute"/>).
/// For a swap made before swaps kept a record and a model that came in made (a mod package), the parts are listed
/// only, with the reason (<see cref="ModPartsSource"/>).
public sealed partial class MainForm
{
    bool _partsExpanded = true;   // open from the start (a click folds it)

    /// The Details' Parts panel of the mod shown, and the model it lists (null: none built).
    sealed class PartsPanel
    {
        public required LibraryMod Mod;
        public required FoldingList Fold;
        public required CheckedListBox List;
        public required Label Note;
        public required Button Apply;
        public string? Path;          // the model listed (or being read)
        public ModPartsView? View;    // what is listed
        public int Ticket;            // newer picks win: a read finishing late shows nothing
        public bool Filling;          // the list is being filled (its ticks are the view's, not the user's)
        public Action<ModPartsView>? Fill;
    }

    PartsPanel? _parts;

    /// Tests: what the Rebuild button runs (null: <see cref="RebuildModel"/>).
    [ThreadStatic] internal static Func<LibraryMod, string, BuildSettings?, IReadOnlyCollection<string>, Task<bool>>? RebuildForTests;

    /// The Parts panel for a mod's details: hidden until the preview names the model it shows, then that model's parts.
    Control? ModPartsPanel(LibraryMod m)
    {
        var list = new CheckedListBox { CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        // the same folding header + list as the preview's Parts and the clip lists
        var panel = new FoldingList(list, _partsExpanded) { Padding = new Padding(0, 2, 0, 2), Visible = false };
        var apply = new Button { Text = "Rebuild", AutoSize = true, Enabled = false, Dock = DockStyle.Right, Margin = new Padding(0) };
        Ui.Tip(apply, "Rebuilds the model from its saved source without the unticked parts");
        // under the list: the explanation (or why the parts can't be left out), and the Rebuild button on the right
        var note = new Label { Height = 20, Tag = "muted", AutoEllipsis = true, UseMnemonic = false, Text = ModPartsSource.RebuildNote };
        var row = new Panel { Height = 34, Padding = new Padding(0, 4, 0, 2) };
        row.Controls.Add(apply);
        var p = new PartsPanel { Mod = m, Fold = panel, List = list, Note = note, Apply = apply };

        int Count() => list.Items.Count;
        bool Changed() => p.View is { CanRebuild: true } v && v.Parts.Where((r, i) => i < Count() && list.GetItemChecked(i) != r.Kept).Any();
        panel.Caption = open => $"Parts ({Enumerable.Range(0, Count()).Count(list.GetItemChecked)} of {Count()} included){(open ? "" : "  — click to show")}";
        panel.BodyHeight = open => open ? FoldingList.Rows(Count(), 1, 10, list.ItemHeight, 6) : 0;
        panel.AddBelow(note);
        panel.AddBelow(row);
        void Layout() { if (panel.IsDisposed) return; panel.Relayout(); apply.Enabled = Changed(); }
        panel.OpenChanged += () => _partsExpanded = panel.Open;   // folded or open stays so for the next mod
        // a model that can't be rebuilt: its ticks stay as they are (the list is read only)
        list.ItemCheck += (_, e) =>
        {
            if (!p.Filling && p.View is not { CanRebuild: true }) { e.NewValue = e.CurrentValue; return; }
            BeginInvoke(Layout);
        };
        apply.Click += async (_, _) =>
        {
            if (p.View is not { CanRebuild: true, Build: { } build } view || !Changed()) return;
            apply.Enabled = false;
            var chosen = view.Parts.Where((r, i) => i < Count() && !list.GetItemChecked(i)).Select(r => r.Name).ToList();
            Log($"{m.Name}: rebuilding {Describe.Path(view.RomfsPath)} {(chosen.Count == 0 ? "with every part" : "without " + string.Join(", ", chosen))}");
            bool done = RebuildForTests is { } seam ? await seam(m, view.RomfsPath, build, chosen) : await RebuildModel(m, view.RomfsPath, build, chosen);
            _studio.Library.Reload();
            RefreshMods();
            if (done && _studio.Library.Mods.FirstOrDefault(x => x.Name == m.Name) is { } now)
            {
                ShowModDetails(now);
                _ = PreviewMod(now);
                if (now.Enabled) Log("  the mod is on: install it (Ctrl+I) to see it in game.");
            }
        };
        p.Fill = view =>
        {
            p.View = view;
            p.Filling = true;
            try
            {
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var part in view.Parts) list.Items.Add(part.Name, part.Kept);
                list.EndUpdate();
            }
            finally { p.Filling = false; }
            list.CheckOnClick = view.CanRebuild;
            Ui.Tip(list, view.CanRebuild ? "Untick a part to leave it out of the model" : view.Note);
            Ui.Tip(apply, view.Origin == ModPartsOrigin.Import ? "Rebuilds the model from its saved source without the unticked parts" : "Makes the swap again without the unticked parts");
            note.Text = view.Note;
            // the reason why it can't be done is a sentence: two lines, not cut off
            note.AutoEllipsis = view.CanRebuild;
            note.Height = view.CanRebuild ? 20 : 2 * TextRenderer.MeasureText("Ag", note.Font).Height + 4;
            apply.Visible = view.CanRebuild;
            panel.Visible = view.Parts.Count > 0 || view.Note.StartsWith(ModPartsSource.UnreadableNote, StringComparison.Ordinal);   // an unreadable file says so
            Layout();
        };

        panel.Dock = DockStyle.Bottom;
        _parts = p;
        Layout();
        SyncModParts(m);   // the preview already shows one of this mod's models (the details built again)
        return panel;
    }

    /// The Parts panel follows the model the preview shows (called whenever the preview's caption is set).
    void SyncModParts(LibraryMod m)
    {
        if (_parts is not { } p || p.Fold.IsDisposed || p.Mod.Name != m.Name || _modShownFor != m.Name) return;
        string? path = _modShown?.RomfsPath;
        if (path == null) { p.Path = null; p.View = null; p.Ticket++; p.Fold.Visible = false; return; }
        if (string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) return;   // listed, or being read
        p.Path = path;
        int ticket = ++p.Ticket;
        p.Fold.Visible = false;   // not the previous model's parts under this one
        string file = m.Facts.Files.FirstOrDefault(f => string.Equals(f.RomfsPath, path, StringComparison.OrdinalIgnoreCase)).FullPath
                      ?? Path.Combine(m.Romfs, path.Replace('/', Path.DirectorySeparatorChar));
        _ = ReadModParts(p, ticket, m.Folder, file, path);
    }

    /// Reads the list off the window's thread (a model file may have to be decoded) and shows it if still wanted.
    async Task ReadModParts(PartsPanel p, int ticket, string folder, string file, string path)
    {
        ModPartsView view;
        try
        {
            view = await Task.Run(() => ModPartsSource.For(folder, file, path, (f, rel) =>
            {
                _studio.EnsureExternalStrings();   // the game's names for the model's meshes
                return _studio.ReadPlain(f, rel);
            }));
        }
        catch (Exception e) { Log($"Parts of {path}: {e.Message}"); return; }
        if (ticket != p.Ticket || p.Fold.IsDisposed || _parts != p || IsDisposed) return;
        p.Fill?.Invoke(view);
    }
}
