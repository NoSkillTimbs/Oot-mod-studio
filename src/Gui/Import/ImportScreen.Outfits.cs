using OotModStudio.Import;
using OotModStudio.Import.Build;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// The import window's "Tunics": what Link shows in the Goron and Zora tunics when the model has other outfits or colours
/// (<see cref="Outfits"/>). Each tunic has a list of what was found beside the file and a button that shows the pick
/// fitted in the preview. Only for an import onto Adult Link: the game gives no one else tunics.
public sealed partial class ImportScreen
{
    sealed record OutfitPick(string Name, TunicLook? Look, bool Browse = false) { public override string ToString() => Name; }

    const string PlainWords = "Same as this model", BrowseWords = "Choose another file…", ShowWords = "Show large", BackWords = "Back to the model";
    readonly FlowLayoutPanel _outfits = NewColumn();
    readonly Label _outfitNote = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "good", UseMnemonic = false, Margin = new Padding(0, 0, 0, 4) };
    readonly Dictionary<string, (ComboBox Pick, Button Show, PictureBox Picture)> _tunicRows = new(StringComparer.Ordinal);
    List<Outfits.Found> _outfitsFound = [];
    /// The outfit the preview stands on, and what it was made from: shown again without fitting it again.
    (string Tunic, PreviewModel Model)? _outfitShown;
    readonly Dictionary<TunicLook, Made> _outfitsMade = [];
    sealed record Made(ImportPlan For, ImportPlan Plan, PreviewModel Model);
    readonly Latest _outfitFits = new();

    bool HasTunics => !_swap && _session.FromFile && Target?.Id == "Player_Adult";

    void BuildOutfits()
    {
        var cards = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 0, 0, 2), BackColor = Color.Transparent };
        _outfits.Controls.AddRange([NewHeading("Tunics"), _outfitNote, cards]);
        foreach (var tunic in Outfits.Tunics)
        {
            const int Half = (ColumnWidth - 8) / 2;
            var picture = new PictureBox { Size = new Size(Half, 150), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent, Visible = false, AccessibleName = $"What Link shows in the {tunic} tunic", Margin = new Padding(0, 0, 0, 4) };
            var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Half, AccessibleName = $"{tunic} tunic", Margin = new Padding(0, 0, 0, 4) };
            var show = new Button { Text = ShowWords, Width = Half, Height = pick.Height + 4, Enabled = false, AccessibleName = $"Show the {tunic} tunic", Margin = Padding.Empty };
            Ui.Tip(show, "Fits this outfit to Link and shows it in the preview.");
            var card = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 0, _tunicRows.Count == 0 ? 8 : 0, 0), BackColor = Color.Transparent };
            card.Controls.AddRange([new Label { Text = $"{tunic} tunic", AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(0, 4, 0, 4) }, picture, pick, show]);
            cards.Controls.Add(card);
            _tunicRows[tunic] = (pick, show, picture);
            picture.Disposed += (_, _) => { picture.Image?.Dispose(); picture.Image = null; };
            pick.SelectionChangeCommitted += (_, _) => BeginInvoke(() => Wear(tunic, pick.SelectedItem as OutfitPick));
            show.Click += async (_, _) => await ShowOutfit(tunic);
        }
        ShowOutfits();
        if (!_swap && _session.FromFile) Shown += async (_, _) => await FindOutfits();
    }

    /// Looks beside the user's own file (the mod's copy knows where that is), not beside the copy.
    internal async Task FindOutfits()
    {
        string file = _session.IsCopy ? _session.WatchFile! : FileIdentification.OriginOf(_session.SourceFile) is { } o && File.Exists(o) ? o : _session.SourceFile;
        string? archive = Outfits.ArchiveOf(_session.SourceFile);
        var found = await Task.Run(() => Outfits.Beside(file, archive));
        if (IsDisposed) return;
        _outfitsFound = found;
        if (found.Count > 0) _host.Log($"Other outfits of {_name}: {string.Join(", ", found)}");
        ShowOutfits();
    }

    /// The lists as the session has them.
    void ShowOutfits()
    {
        _outfits.Visible = HasTunics;
        if (_tunicRows.Count == 0) return;
        var names = _outfitsFound.Select(f => f.Name).ToList();
        _outfitNote.Visible = names.Count > 0;
        _outfitNote.Text = names.Count == 0 ? "" : $"This model has {(names.Count == 1 ? "another outfit" : $"{names.Count} other outfits")}: {string.Join(", ", names.Take(5))}{(names.Count > 5 ? "…" : "")}. Pick what Link shows in each tunic.";
        var worn = _session.Settings.Tunics;
        foreach (var (tunic, (pick, show, _)) in _tunicRows)
        {
            var now = worn.GetValueOrDefault(tunic);
            var items = new List<OutfitPick> { new(PlainWords, null) };
            items.AddRange(_outfitsFound.Select(f => new OutfitPick(f.Name, f.Look)));
            foreach (var other in worn.Values.Distinct().Where(w => items.All(i => i.Look != w))) items.Add(new(LookName(other), other));   // picked by hand, or in an earlier save
            items.Add(new(BrowseWords, null, Browse: true));
            pick.BeginUpdate();
            pick.Items.Clear(); pick.Items.AddRange([.. items]);
            pick.SelectedItem = items.First(i => !i.Browse && i.Look == now);
            pick.EndUpdate();
            show.Enabled = now != null;
            show.Text = _outfitShown?.Tunic == tunic ? BackWords : ShowWords;
        }
    }

    static string LookName(TunicLook l) => (l.File.Length == 0 ? "" : Path.GetFileNameWithoutExtension(l.File)) + (l.Colours is { } c ? $" {c}" : "");

    void Wear(string tunic, OutfitPick? pick)
    {
        if (IsDisposed || pick == null) return;
        var look = pick.Look;
        if (pick.Browse)
        {
            using var d = new OpenFileDialog { Title = $"Choose the model for the {tunic} tunic", Filter = OutfitFilter };
            if (d.ShowDialog(this) != DialogResult.OK) { ShowOutfits(); return; }
            look = new(d.FileName);
        }
        WearIn(tunic, look);
    }

    static string OutfitFilter { get { string all = FileIdentification.ModelPatterns + ";" + string.Join(";", FileIdentification.ArchiveExtensions.Select(e => "*" + e)); return $"3D models and archives|{all}|All files|*.*"; } }

    /// A tunic shows <paramref name="look"/> from the next save on (null: the model itself).
    internal void WearIn(string tunic, TunicLook? look)
    {
        _session.Change(s =>
        {
            var d = new Dictionary<string, TunicLook>(s.Tunics, StringComparer.Ordinal);
            if (look != null) d[tunic] = look; else d.Remove(tunic);
            return s with { Tunics = d };
        });
        bool was = _outfitShown != null;
        ShowUndo(); ShowOutfits(); ShowStatus();
        if (was) _ = ShowMine();
        _ = PictureTunics();
    }

    async Task ShowMine()
    {
        _outfitFits.Drop();
        if (_outfitShown != null) await Compare(false);
        ShowOutfits();
    }

    Made? MadeOf(TunicLook look, ImportPlan plan) => _outfitsMade.TryGetValue(look, out var m) && ReferenceEquals(m.For, plan) ? m : null;

    Task _dressing = Task.CompletedTask;

    /// The outfit fitted as the save fits it, one after the other; kept as long as the model's own fit stands.
    async Task<(Made? Made, string? Why)> Dressed(TunicLook look, ImportPlan plan)
    {
        var before = _dressing; var done = new TaskCompletionSource(); _dressing = done.Task;
        try
        {
            await before;
            if (IsDisposed || !ReferenceEquals(_session.Plan, plan)) return (null, "the model was fitted again");
            if (MadeOf(look, plan) is { } had) return (had, null);
            var settings = _session.Settings; string root = _intoMod?.Root ?? ""; int id = -1 - _outfitsMade.Count;
            var (p, model) = await Task.Run(() => { var (p, b) = ImportPipeline.Dress(_studio, plan, settings, look, root); return (p, b.Preview(id)); });
            foreach (var old in _outfitsMade.Where(x => !ReferenceEquals(x.Value.For, _session.Plan)).Select(x => x.Key).ToList()) _outfitsMade.Remove(old);
            return (_outfitsMade[look] = new(plan, p, model), null);
        }
        catch (Exception ex) { _host.Log($"Couldn't fit {LookName(look)}: {ex.Message}"); return (null, ex.Message); }
        finally { done.SetResult(); }
    }

    readonly Latest _tunicPictures = new();
    readonly Dictionary<string, PreviewModel> _pictured = new(StringComparer.Ordinal);

    /// The small picture above each tunic's list: the pick as Link wears it, or the model itself. Drawn when the window has
    /// nothing else to do; a newer pick or fit replaces what is under way.
    async Task PictureTunics()
    {
        if (_vp == null || !HasTunics || _session.Plan is not { } plan || _session.Preview is not { } own) return;
        int ticket = _tunicPictures.Begin();
        foreach (var (tunic, (_, _, picture)) in _tunicRows)
        {
            picture.Visible = true;
            var look = _session.Settings.Tunics.GetValueOrDefault(tunic);
            var (shown, worn) = (own, plan);
            if (look != null)
            {
                var d = await Dressed(look, plan);
                if (IsDisposed || !_tunicPictures.IsCurrent(ticket)) return;
                if (d.Made == null) { picture.Image?.Dispose(); picture.Image = null; _pictured.Remove(tunic); continue; }
                (shown, worn) = (d.Made.Model, d.Made.Plan);
            }
            if (_pictured.TryGetValue(tunic, out var was) && ReferenceEquals(was, shown)) continue;
            await Task.Delay(30);   // between two pictures the window answers
            if (IsDisposed || !_tunicPictures.IsCurrent(ticket)) return;
            try
            {
                var image = RenderShot.Picture(shown, picture.Width * 2, picture.Height * 2, new ImportTextures(worn.Materials, _host.GameTextures));
                picture.Image?.Dispose(); picture.Image = image; _pictured[tunic] = shown;
            }
            catch (Exception ex) { _host.Log($"{tunic} tunic: couldn't draw its picture: {ex.Message}"); return; }
        }
    }

    /// The preview shows a tunic's outfit fitted as the save fits it, in the test animation that plays; again: the model.
    internal async Task ShowOutfit(string tunic)
    {
        if (_outfitShown?.Tunic == tunic) { await ShowMine(); return; }
        if (_vp == null || _saving || _session.Plan is not { } plan || _session.Settings.Tunics.GetValueOrDefault(tunic) is not { } look) return;
        int ticket = _outfitFits.Begin();
        var show = _tunicRows[tunic].Show;
        if (MadeOf(look, plan) is not { } made)
        {
            show.Enabled = false; show.Text = "…";
            _clipNow.Text = $"Fitting {LookName(look)}…";
            var fitted = await Dressed(look, plan);
            if (IsDisposed || !_outfitFits.IsCurrent(ticket)) return;
            if (fitted.Made == null)
            {
                _clipNow.Text = $"Couldn't show {LookName(look)}: {fitted.Why}";
                ShowOutfits();
                return;
            }
            made = fitted.Made; _clipNow.Text = "";
        }
        if (!ReferenceEquals(_session.Plan, plan)) { ShowOutfits(); return; }
        _vp.SetHighlight(null);
        var view = View();
        ShowingMine();
        _outfitShown = (tunic, made.Model); _vp.HostShowsOther = true;
        ShowOutfits();
        await _host.ShowInViewport(_vp, made.Model);
        if (IsDisposed || !ReferenceEquals(_outfitShown?.Model, made.Model)) return;
        _vp.Textures = new ImportTextures(made.Plan.Materials, _host.GameTextures);
        PutView(view);
        ShowTestFrame();
        _vp.Invalidate();
        _clipNow.Text = $"{tunic} tunic: {LookName(look)}";
    }

    /// Looks from an earlier save whose files are gone (an unpacked archive) are left out; those inside a mod get their whole path.
    static ImportSettings WithFiles(ImportSettings s, string? modRoot) => s.Tunics.Count == 0 ? s : s with
    {
        Tunics = s.Tunics.ToDictionary(t => t.Key, t => modRoot == null ? t.Value : Outfits.In(t.Value, modRoot, "")).Where(t => t.Value.File.Length == 0 || File.Exists(t.Value.File)).ToDictionary(StringComparer.Ordinal),
    };
}
