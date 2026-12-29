using OotModStudio.Catalog;
using OotModStudio.Import;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// The import screen's "Made from" choice and Materials list (the material resolver's decisions, one line per part,
/// with the same-character "flat detail maps" switches).
public sealed partial class ImportScreen
{
    /// The one made-from choice of an import screen: the material resolver and the voice swap both read <see cref="Romfs"/>.
    sealed class MadeFromChoice
    {
        public required ComboBox Pick { get; init; }
        public required Label Note { get; init; }
        /// The made-from character's model (romfs path), or null for "Nothing (made from scratch)".
        public string? Romfs => (Pick.SelectedItem as MadeFromItem)?.Romfs;
        /// The "flat detail maps" switches the mod's last build had, by part name: where the settings start.
        public Dictionary<string, bool> FlatDetail { get; } = new(StringComparer.Ordinal);
        /// Shows a character (null: nothing) without raising <see cref="Changed"/>.
        public void Select(string? romfs)
        {
            if (string.Equals(Romfs, romfs, StringComparison.OrdinalIgnoreCase)) return;
            var item = Pick.Items.OfType<MadeFromItem>().FirstOrDefault(i => string.Equals(i.Romfs, romfs, StringComparison.OrdinalIgnoreCase));
            if (item == null) Pick.Items.Add(item = new MadeFromItem(romfs, Path.GetFileName(romfs!).Split('.')[0]));
            Pick.SelectedItem = item;
            Note.Text = NoteFor(romfs);
        }
        public static string NoteFor(string? romfs) => romfs == null ? "Only what is in the file is used." : "Its textures, colour settings, transparency and voice are used.";
        const string OwnPictures = "Its cloth and voice are used; the model keeps its own pictures.", SomePictures = "Its pictures are used only on the parts made from it.";
        /// What the fit took of the character's pictures (<see cref="Import.Materials.MaterialPlan.OwnPictures"/>).
        public void ShowUse(bool? own)
        {
            if (Romfs != null && own != false) Note.Text = own == true ? OwnPictures : SomePictures;
            else if (Note.Text is OwnPictures or SomePictures) Note.Text = NoteFor(Romfs);
        }
        public event Action? Changed;
        public void RaiseChanged() => Changed?.Invoke();
    }

    sealed record MadeFromItem(string? Romfs, string Text) { public override string ToString() => Text; }

    /// Builds the Made-from control. Default: <paramref name="explicitRomfs"/> (a game-model swap: the swapped-in
    /// character), else the choice saved with this mod's previous build of the target, else the character sharing at
    /// least 60 % of its bones with the file, else Nothing.
    MadeFromChoice NewMadeFrom(List<CatalogEntry> characters, SourceModel src, string? explicitRomfs, ModTarget? mod, CatalogEntry? target)
    {
        var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 310 };
        var note = new Label { AutoSize = true, MaximumSize = new Size(320, 0), Tag = "muted", UseMnemonic = false };
        var nothing = new MadeFromItem(null, "Nothing (use only the file)");
        pick.Items.Add(nothing);
        var items = new List<MadeFromItem>();
        var which = SwapSourceList.TellApart(characters, _ => null);   // two of one name: their models tell them apart
        foreach (var e in characters)
            if (e.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs")) is { } rp) items.Add(new MadeFromItem(rp, which.TryGetValue(e, out var w) ? $"{e.DisplayName}  ({w})" : e.DisplayName));
        foreach (var it in items) pick.Items.Add(it);

        var guess = ImportPipeline.GuessMadeFrom(src, characters.Where(e => e.ModelPaths.Any(p => p.EndsWith(".zs")))
            .Select(e => (e.ModelPaths.First(p => p.EndsWith(".zs")), (IReadOnlyCollection<string>)e.BoneNameIds.Select(i => _catalog.Names[i]).ToList())));
        var choice = new MadeFromChoice { Pick = pick, Note = note };
        string? initial; string why;
        var saved = SavedBuild(mod, target);
        if (explicitRomfs != null) { initial = explicitRomfs; why = "the swapped-in character"; }
        else if (saved != null && (saved.MadeFrom != null || saved.Nothing))
        {
            initial = saved.MadeFrom; why = "as in this mod's last build";
            if (saved.FlatDetail != null) foreach (var (k, v) in saved.FlatDetail) choice.FlatDetail[k] = v;
        }
        else if (guess is { } g) { initial = g.Romfs; why = $"detected: {g.Share:P0} of its bones match by name"; }
        else { initial = null; why = "the file isn't made from a game character"; }
        var sel = items.FirstOrDefault(i => string.Equals(i.Romfs, initial, StringComparison.OrdinalIgnoreCase));
        if (sel == null && initial != null) { sel = new MadeFromItem(initial, Path.GetFileName(initial).Split('.')[0]); pick.Items.Add(sel); }
        pick.SelectedItem = (object?)sel ?? nothing;
        note.Text = char.ToUpperInvariant(why[0]) + why[1..] + ".";
        pick.SelectionChangeCommitted += (_, _) =>
        {
            note.Text = MadeFromChoice.NoteFor(choice.Romfs);
            choice.RaiseChanged();
        };
        return choice;
    }

    /// How this mod last built the target character (its build record), or null. A swap's record is not an import's
    /// choices (its FlatDetail holds the swap's "swap:" switches), so it is never offered here.
    static BuildSettings? SavedBuild(ModTarget? mod, CatalogEntry? target)
    {
        if (mod == null || target?.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs")) is not { } rp) return null;
        try { return BuildRecords.ForMod(mod.Root).TryGetValue(rp, out var e) && !OotModStudio.Import.Swap.SwapBuild.IsSwap(e.Build) ? e.Build : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    static FlowLayoutPanel NewMaterialsPanel() =>
        new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent };   // as tall as its lines: the page scrolls

    /// The Materials list: one line per part (base colour from…, borrowed material, transparency, grey fallbacks
    /// flagged) and, for same-character edits, a "Use flat detail maps" switch per part.
    void ShowMaterials(ImportPlan plan)
    {
        var panel = _materials;
        _madeFrom.ShowUse(plan.Materials.OwnPictures);
        panel.SuspendLayout();
        foreach (Control c in panel.Controls.Cast<Control>().ToList()) c.Dispose();
        panel.Controls.Clear();
        var lines = plan.Materials.Lines(plan.Fitted.Meshes).ToList();
        _greyParts = Enumerable.Range(0, lines.Count).Count(i => plan.Materials.For(i).IsGreyFallback && !plan.LeftOut.Contains(plan.Source.ObjectOf(plan.Fitted.Meshes[i].Name)));
        for (int i = 0; i < lines.Count; i++)
        {
            var r = plan.Materials.For(i);
            string part = plan.Fitted.Meshes[i].Name;
            var line = new Label
            {
                // made after the screen was scaled: sized at its scale (Px)
                Text = (r.IsGreyFallback ? "⚠ " : "") + lines[i], AutoSize = true, MaximumSize = new Size(Px(300), 0), UseMnemonic = false,
                Margin = new Padding(Px(2), Px(4), Px(2), 0), Tag = r.IsGreyFallback ? "warn" : null, Cursor = Cursors.Hand,
            };
            line.Click += async (_, _) => await OpenPart(_openPart == part ? null : part, plan);
            panel.Controls.Add(line);
            if (_openPart == part) panel.Controls.Add(PartRow(plan, i));
            if (plan.Materials.SameCharacter && plan.Materials.DetailSwitches.TryGetValue(part, out var sw))
            {
                var t = new ToggleField(sw.ReUv ? "Use flat detail maps (re-UV'd)" : "Use flat detail maps", sw.Flat) { Margin = new Padding(Px(14), 0, 0, Px(2)) };
                t.CheckedChanged += async (_, _) => await Choose(s => s with { FlatDetail = new Dictionary<string, bool>(s.FlatDetail, StringComparer.Ordinal) { [part] = t.Checked } });
                panel.Controls.Add(t);
            }
        }
        if (lines.Count == 0) panel.Controls.Add(new Label { Text = "No parts.", AutoSize = true, Tag = "muted" });
        Theme.Apply(panel);
        panel.ResumeLayout();
    }
}
