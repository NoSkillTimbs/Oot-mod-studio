using OotModStudio.Import;
using OotModStudio.Import.Rig;

namespace OotModStudio.Gui;

/// The import window's side column: whether it is ready and what to look at, the options most files need, then the parts,
/// the rest of the options and what the app did, folded. The controls only show <see cref="ImportSession.Settings"/> and
/// ask for changes (<see cref="Choose"/>); what a change makes out of date is the session's rule, so every switch leads
/// to the same steps.
public sealed partial class ImportScreen
{
    internal const string AdvancedWords = "More options";
    internal const string DetailsWords = "What the app did";
    const int FindingsShown = 4;

    readonly Label _fileNote = NewNote(), _remembered = NewNote("Your settings from last time are back.");
    /// "This file looks like Malon, but it replaces Adult Link", with "Use Malon".
    readonly FlowLayoutPanel _otherWho = NewColumn();
    readonly Label _otherWhoText = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "warn", UseMnemonic = false };
    readonly Button _useGuess = new() { AutoSize = true, Tag = "accent", UseMnemonic = false, Margin = new Padding(0, 4, 0, 8) };
    readonly FlowLayoutPanel _checkStep = NewColumn(), _advanced = NewColumn(), _details = NewColumn(), _boneRows = NewColumn();
    readonly SideSection _moreOptions, _whatItDid;
    /// What the file itself needs looked at, in plain words.
    readonly Label _fileProblems = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "warn", UseMnemonic = false, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    /// Under the preview, beside the test animation: the frame a finding's Show stopped on.
    readonly Label _clipNow = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(8, 0, 0, 0) };
    readonly CentredRows _play = new() { Dock = DockStyle.Bottom, Padding = new Padding(14, 4, 14, 8) };

    bool _checking, _allFindings, _voiceOffered;
    int _fileProblemCount, _greyParts, _findingCount;

    void BuildSide(bool n64)
    {
        _otherWho.Controls.AddRange([_otherWhoText, _useGuess]);
        _remembered.Visible = _otherWho.Visible = false;
        _checkStep.Controls.AddRange([_otherWho, _fileProblems, _boneRows]);
        _advanced.Controls.AddRange([NewHeading(MadeFromWords), _madeFrom.Pick, _madeFrom.Note, NewHeading("Exact detail"), _slider, _triLabel,
            NewHeading("Weights and colours"), _gameWeights, _gameWeightsHelp, _keepColors, _fileShading, _hardShadows, _watch, _rebuildOnSave]);
        _details.Controls.AddRange([_fileNote, NewHeading("Materials"), _materials, NewHeading("Bones"), _rigText, NewHeading("Notes about the file"), _issuesText]);
        Side.Controls.AddRange([Headline, _remembered, _checkStep, NewRule(), NewHeading("Quality"), _tierPick, _realHeight, _keepHead, _playAsColours, _n64Proportions, _voice,
            _outfits, _parts, _moreOptions, _whatItDid]);
        // everything in the column shows the card behind it (Theme.Apply keeps a see-through one so)
        foreach (Control c in new Control[] { _realHeight, _keepHead, _playAsColours, _n64Proportions, _voice, _gameWeights, _keepColors, _fileShading, _hardShadows, _watch, _rebuildOnSave }) c.BackColor = Color.Transparent;
        _playAsColours.Visible = _n64Proportions.Visible = n64;
        _realHeight.Visible = !n64;
        BuildOutfits();
    }

    internal bool AdvancedOpen { get => _moreOptions.Open; set => _moreOptions.Open = value; }
    internal bool DetailsOpen { get => _whatItDid.Open; set => _whatItDid.Open = value; }

    /// What kind of file it is, which decides how it is set up.
    internal static string KindNote(bool n64, string? looksLike, bool hasBones) =>
        n64 ? "A Nintendo 64 model: it's set up for that."
        : looksLike != null ? $"Made from the game's {looksLike}: its textures and materials are set up for you."
        : !hasBones ? "A model from outside the game, without a skeleton: it's attached to the nearest bones."
        : "A model from outside the game: its own colours and size are used.";

    // ------------------------------------------------------------------ the choices

    /// A choice the user made: the session takes it (or refuses, while a save runs), and what it makes out of date is made again.
    async Task Choose(Func<ImportSettings, ImportSettings> edit)
    {
        var was = _session.Settings;
        if (!_session.Change(edit)) { ShowChoices(); return; }
        await Make(ImportSettings.Needed(was, _session.Settings));
    }

    async Task Make(Redo redo)
    {
        ShowUndo(); ShowStatus();
        if (redo == Redo.Fit) await Refit();
        else if (redo == Redo.Skeleton) { await RebuildBuilt(); await RunChecks(); }
    }

    async Task UndoLast()
    {
        if (!_session.CanUndo) return;
        var redo = _session.Undo();
        _host.Log("Last change undone.");
        ShowChoices();
        await Make(redo);
    }

    void ShowUndo() => _undo.Enabled = _session.CanUndo && !_saving;

    /// Every control as the session has it. Setting them raises nothing.
    void ShowChoices()
    {
        var s = _session.Settings;
        _targetPick.Selected = _catalog.Entries.FirstOrDefault(e => e.ModelPaths.Contains(s.Target, StringComparer.OrdinalIgnoreCase) && _targetPick.Has(e)) ?? _targetPick.Selected;
        _madeFrom.Select(s.MadeFrom);
        _keepHead.Checked = s.KeepHead; _keepColors.Checked = s.KeepColours; _fileShading.Checked = s.FileShading; _playAsColours.Checked = s.PlayAsColours;
        _n64Proportions.Checked = s.N64Proportions is > 0; _realHeight.Checked = s.Size == SizeRule.RealHeight; _voice.Checked = s.Voice;
        MarkSize();
        _gameWeights.Checked = _session.GameWeights; _hardShadows.Checked = _session.HardShadows;
        ShowTargetNote(); ShowGameWeightsHelp(); ShowOutfits();
        if (_session.Plan is { } plan) { FillParts(plan); ShowQuality(plan); }
        ShowUndo(); ShowStatus();
    }

    void HookChoices()
    {
        void On(ToggleField t, Func<ImportSettings, bool, ImportSettings> set) => t.CheckedChanged += async (_, _) => await Choose(s => set(s, t.Checked));   // clicks only
        On(_keepHead, (s, on) => s with { KeepHead = on });
        On(_keepColors, (s, on) => s with { KeepColours = on });
        On(_fileShading, (s, on) => s with { FileShading = on });
        On(_hardShadows, (s, on) => s with { HardShadows = on });   // likewise
        On(_playAsColours, (s, on) => s with { PlayAsColours = on });
        On(_n64Proportions, (s, on) => s with { N64Proportions = on ? RigFitter.Options.DefaultN64Proportions : null });
        On(_realHeight, (s, on) => s with { Size = on ? SizeRule.RealHeight : SizeRule.ExactHeight, SizeChosen = true });
        On(_voice, (s, on) => s with { Voice = on });
        On(_gameWeights, (s, on) => s with { GameWeights = on });   // from then on the switch is the user's
        _madeFrom.Changed += async () => await Choose(s => s with { MadeFrom = _madeFrom.Romfs, FlatDetail = new Dictionary<string, bool>() });
        _targetPick.Picked += async e => { CloseFlyout(); ShowTargetNote(); await Choose(s => s with { Target = RomfsOf(e) }); };
        _useGuess.Click += (_, _) => { if (_targetGuess != null) _targetPick.Pick(_targetGuess); };
        _tierPick.SelectionChangeCommitted += async (_, _) =>
        {
            string? name = _session.Plan is { } at && _tierPick.SelectedIndex >= 0 && _tierPick.SelectedIndex < at.Tiers.Count() ? at.Tiers.ElementAt(_tierPick.SelectedIndex).Name : null;
            await Choose(s => s with { Quality = name, Triangles = 0 });
            if (_session.Plan is { } plan) ShowQuality(plan);
        };
        _slider.ValueChanged += (_, _) => ShowTris();
        _slider.Scroll += async (_, _) => { _tierPick.SelectedIndex = -1; await Choose(s => s with { Quality = null, Triangles = _slider.Value }); };
        _partsList.ItemCheck += (_, ev) =>
        {
            if (_fillingParts || _session.Plan == null || ev.Index < 0 || ev.Index >= _partNames.Count) return;
            string part = _partNames[ev.Index]; bool on = ev.NewValue == CheckState.Checked;
            BeginInvoke(async () =>
            {
                if (_session.Plan is not { } plan || !_session.SetPart(part, on)) { ShowChoices(); return; }
                SayParts();
                ShowQuality(plan);   // the slider's top is the parts kept
                await Make(Redo.Skeleton);
            });
        };
        _undo.Click += async (_, _) => await UndoLast();
    }

    /// The parts' fold counts what is taken, and opens onto a list as tall as its rows.
    void SayParts()
    {
        _parts.Title = $"Parts ({_partsList.CheckedItems.Count} of {_partsList.Items.Count})";
        _partsList.Width = Px(ColumnWidth);
        _partsList.Height = Math.Clamp(_partsList.Items.Count, 1, 40) * _partsList.ItemHeight + 6;
    }

    void ChooseFile()
    {
        if (_saving) return;
        using var d = new OpenFileDialog { Title = "Choose a 3D model", Filter = ModelFileFilter };
        if (d.ShowDialog(this) == DialogResult.OK) TakeDrop(d.FileName);
    }

    /// The presets and the slider for a plan, standing on what the settings ask for.
    void ShowQuality(ImportPlan plan)
    {
        var s = _session.Settings; var tiers = plan.Tiers;
        _tierPick.Items.Clear();
        foreach (var t in tiers) _tierPick.Items.Add($"{t.Name} — {t.Triangles:N0}");
        int at = s.Quality != null ? tiers.ToList().FindIndex(t => t.Name == s.Quality) : s.Triangles > 0 ? -1 : 0;
        _tierPick.SelectedIndex = Math.Min(at < 0 && s.Triangles == 0 ? 0 : at, _tierPick.Items.Count - 1);
        // between a tenth of the game's count and the source
        int min = Math.Max(500, Math.Min(plan.SourceTriangles, plan.Budget.VanillaTriangles / 10)), max = Math.Max(min + 1, plan.SourceTriangles);
        _slider.Maximum = Math.Max(_slider.Minimum + 1, max); _slider.Minimum = min; _slider.Maximum = max;
        _slider.Value = Math.Clamp(s.TrianglesFor(plan), min, max);
        ShowTris();
    }

    // ------------------------------------------------------------------ bones the user picks

    /// The main body parts nothing in the file moves yet, and the ones the user picked a bone for.
    internal static List<RigSlots.Entry> BonesToPick(RigMapping map, IReadOnlyDictionary<string, string> picked) =>
        RigSlots.All.Where(s => s.CoreWeight >= 1 && (picked.ContainsKey(s.Target) || map.UnmappedTarget.Contains(s.Target))).ToList();

    sealed record BonePick(string? Source) { public override string ToString() => Source ?? "Leave it"; }

    /// One row per main body part without a bone: pick the file's bone for it, and the model is fitted again.
    void ShowBoneRows(ImportPlan plan)
    {
        var c = _boneRows;
        c.SuspendLayout();
        foreach (var x in c.Controls.Cast<Control>().ToList()) x.Dispose();
        var picked = _session.Settings.Bones;
        var todo = plan.Source.Bones.Count == 0 ? [] : BonesToPick(plan.Mapping, picked);
        if (todo.Count > 0)
        {
            c.Controls.Add(new Label { Text = "Pick the bone in your file that moves each of these:", AutoSize = true, MaximumSize = new Size(Px(ColumnWidth), 0), UseMnemonic = false });
            // the bones that move no main body part yet
            var free = plan.Mapping.Matches.Where(m => m.TargetName == null || !RigSlots.ByTarget.ContainsKey(m.TargetName)).Select(m => m.SourceName)
                .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var slot in todo)
            {
                string part = slot.Slot.Describe();
                c.Controls.Add(new Label { Text = char.ToUpperInvariant(part[0]) + part[1..], AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(0, Px(4), 0, 0) });
                var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(ColumnWidth - 20), AccessibleName = $"Bone for the {part}" };
                string? now = picked.GetValueOrDefault(slot.Target);
                pick.Items.Add(new BonePick(null));
                foreach (var n in now != null ? free.Union([now]) : free) pick.Items.Add(new BonePick(n));
                pick.SelectedItem = new BonePick(now);
                // a click only; after it, as the fit that follows makes these rows again
                pick.SelectionChangeCommitted += (_, _) => BeginInvoke(async () =>
                {
                    if (!pick.IsDisposed && _session.SetBone(slot.Target, (pick.SelectedItem as BonePick)?.Source)) await Make(Redo.Fit);
                });
                c.Controls.Add(pick);
            }
        }
        Theme.Apply(c);
        c.ResumeLayout(true);
        ShowStatus();
    }

    // ------------------------------------------------------------------ what there is to look at

    /// The file's own problems, in plain words; the rest of what the import noticed is under "What the app did".
    void ShowFileProblems(ImportPlan plan, IEnumerable<string> warnings)
    {
        var lines = warnings.Select(w => w.TrimStart('⚠', ' ')).ToList();
        if (plan.Source.Bones.Count == 0) lines.Insert(0, "The file has no skeleton. The model is attached to the nearest game bones, so it may bend roughly.");
        if (BodyParts.Missing(plan) is { } missing) lines.Insert(0, missing);
        if (_greyParts > 0) lines.Add($"{_greyParts} part{(_greyParts == 1 ? " has" : "s have")} no colour texture and will be grey. Put the textures next to the model file, or see Materials under \"{DetailsWords}\".");
        _fileProblemCount = lines.Count;
        _fileProblems.Text = string.Join("\r\n", lines.Select(l => "⚠ " + l));
        _fileProblems.Visible = lines.Count > 0;
        ShowStatus();
    }

    /// Main body parts still without a bone.
    int BonesMissing => _session.Plan is { } p && p.Source.Bones.Count > 0
        ? BonesToPick(p.Mapping, _session.Settings.Bones).Count(s => p.Mapping.UnmappedTarget.Contains(s.Target)) : 0;

    internal static string StatusText(int things, bool checking, bool saved = false) =>
        things > 0 ? $"{things} thing{(things == 1 ? "" : "s")} to look at"
        : checking ? "Checking how it moves…" : saved ? "Saved" : "Ready to save";

    void ShowStatus()
    {
        int things = (WrongTarget ? 1 : 0) + _fileProblemCount + BonesMissing + _findingCount;
        if (_session.Plan == null || _unfitted || _builtFailed) { ShowHeadline(Problem.Visible ? "Couldn't prepare the model" : "Preparing your model…", Problem.Visible ? "warn" : "muted"); return; }
        ShowHeadline(StatusText(things, _checking, _session.Saved != null && !_session.Unsaved), things > 0 ? "warn" : _checking ? "muted" : "good");
    }

    /// The test animation plays or stands still (Space in the preview does the same).
    void TogglePlay()
    {
        if (_test == null) return;
        if (_anim.Enabled) PauseTestClip();
        else { _vp?.SetHighlight(null); _clipNow.Text = ""; _from = Math.Max(0, _pausedAt); _pausedAt = -1; _clock.Restart(); _anim.Start(); ShowPlaying(); }
    }

    void ShowPlaying() { _pause.Text = _anim.Enabled || _test == null ? "Pause" : "Play"; _pause.Enabled = _test != null; }

    /// The preview stands on a finding, not on the test animation picked: the list lets go of its pick (so any pick
    /// plays, the same one too) and the line beside it says what is shown.
    void ShowingNow(string text)
    {
        _clipPick.SelectedIndex = -1;
        _clipNow.Text = text;
    }

    // ------------------------------------------------------------------ the same file again: the settings of its last save

    string? ChoicesKey => _host.ChoicesFile != null ? _session.WatchFile : null;

    void RememberSettings()
    {
        if (ChoicesKey is { } key && _session.Saved is { } saved) ImportMemory.Save(_host.ChoicesFile!, key, _session.Settings.Target, saved, _host.Log);
    }

    /// The mod's own record of this file on this character: it is opened again for changes. Null: it is new to the mod.
    BuildSettings? SavedHere() => _session.FromFile && SavedBuild(_intoMod, Target) is { Source: { } source, Item: null } rec
        && new[] { _session.SourceFile, _session.WatchFile }.Any(f => f != null && string.Equals(Path.GetFileName(f), Path.GetFileName(source), StringComparison.OrdinalIgnoreCase)) ? rec : null;

    /// The settings this file was last saved with: kept per file, else the mod's own record of it. Null: never saved.
    ImportSettings? Remembered(string target)
    {
        if (ChoicesKey is { } key && ImportMemory.Load(_host.ChoicesFile!, key) is { } was)
            return WithOutfits(was.Target.Equals(target, StringComparison.OrdinalIgnoreCase) ? was : was with { Target = target, Corrections = new Dictionary<string, System.Numerics.Vector3>() });
        if (_session.FromFile && SavedBuild(_intoMod, Target) is { Source: { } source, Item: null } rec && Workspace.PathsEqual.Same(source, _session.SourceFile)) return WithFiles(ImportSettings.FromRecord(target, rec), _intoMod!.Root);
        return null;

        // an outfit whose own file is gone (it was in an archive that was dropped): the mod's copy of it
        ImportSettings WithOutfits(ImportSettings s)
        {
            var here = WithFiles(s, null);
            if (here.Tunics.Count == s.Tunics.Count || SavedBuild(_intoMod, Target)?.Tunics is not { } kept) return here;
            var all = WithFiles(s with { Tunics = kept }, _intoMod!.Root).Tunics.Where(t => s.Tunics.ContainsKey(t.Key)).ToDictionary(StringComparer.Ordinal);
            foreach (var (t, l) in here.Tunics) all[t] = l;
            return here with { Tunics = all };
        }
    }
}
