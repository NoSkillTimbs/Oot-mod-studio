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
        /// Same-character "flat detail maps" switches the user set (or a saved build set), by part name.
        public Dictionary<string, bool> FlatDetail { get; } = new(StringComparer.Ordinal);
        public event Action? Changed;
        public void RaiseChanged() => Changed?.Invoke();
    }

    sealed record MadeFromItem(string? Romfs, string Text) { public override string ToString() => Text; }

    /// Builds the Made-from control. Default: <paramref name="explicitRomfs"/> (a game-model swap: the swapped-in
    /// character), else the choice saved with this mod's previous build of the target, else the character sharing at
    /// least 60 % of its bones with the file, else Nothing.
    MadeFromChoice NewMadeFrom(List<CatalogEntry> characters, SourceModel src, string? explicitRomfs, ModTarget? mod, CatalogEntry? target)
    {
        var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
        var note = new Label { AutoSize = true, MaximumSize = new Size(320, 0), Tag = "muted", UseMnemonic = false };
        var nothing = new MadeFromItem(null, "Nothing (use only the file)");
        pick.Items.Add(nothing);
        var items = new List<MadeFromItem>();
        foreach (var e in characters)
            if (e.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs")) is { } rp) items.Add(new MadeFromItem(rp, $"{e.DisplayName}  ({e.Id})"));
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
            note.Text = choice.Romfs == null ? "Only what is in the file is used." : "Its textures, colour settings, transparency and voice are used.";
            choice.FlatDetail.Clear();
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
        new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Width = 320, Height = 170, BorderStyle = BorderStyle.FixedSingle };

    /// The Materials list: one line per part (base colour from…, borrowed material, transparency, grey fallbacks
    /// flagged) and, for same-character edits, a "Use flat detail maps" switch per part.
    void ShowMaterials(ImportPlan plan)
    {
        var panel = _materials;
        panel.SuspendLayout();
        foreach (Control c in panel.Controls.Cast<Control>().ToList()) c.Dispose();
        panel.Controls.Clear();
        var lines = plan.Materials.Lines(plan.Fitted.Meshes).ToList();
        _greyParts = Enumerable.Range(0, lines.Count).Count(i => plan.Materials.For(i).IsGreyFallback && !plan.LeftOut.Contains(plan.Source.ObjectOf(plan.Fitted.Meshes[i].Name)));
        for (int i = 0; i < lines.Count; i++)
        {
            var r = plan.Materials.For(i);
            panel.Controls.Add(new Label
            {
                // made after the screen was scaled: sized at its scale (Px)
                Text = (r.IsGreyFallback ? "⚠ " : "") + lines[i], AutoSize = true, MaximumSize = new Size(Px(300), 0), UseMnemonic = false,
                Margin = new Padding(Px(2), Px(4), Px(2), 0), Tag = r.IsGreyFallback ? "warn" : null,
            });
            string part = plan.Fitted.Meshes[i].Name;
            if (plan.Materials.SameCharacter && plan.Materials.DetailSwitches.TryGetValue(part, out var sw))
            {
                var t = new ToggleField(sw.ReUv ? "Use flat detail maps (re-UV'd)" : "Use flat detail maps", sw.Flat) { Margin = new Padding(Px(14), 0, 0, Px(2)) };
                t.CheckedChanged += (_, _) => { _madeFrom.FlatDetail[part] = t.Checked; _madeFrom.RaiseChanged(); };
                panel.Controls.Add(t);
            }
        }
        if (lines.Count == 0) panel.Controls.Add(new Label { Text = "No parts.", AutoSize = true, Tag = "muted" });
        Theme.Apply(panel);
        panel.ResumeLayout();
    }
}
