using OotModStudio.Import;
using OotModStudio.Import.Rig;

namespace OotModStudio.Gui;

/// The import screen's left column: the file, then three steps (1 Who, 2 Look, 3 Check) and a closed Advanced part
/// with everything that is set by itself. And the line beside Save: "Ready to save", or how many things to look at.
public sealed partial class ImportScreen
{
    internal const string AdvancedWords = "Advanced (weights, parts, materials, bones)";
    const int ColumnWidth = 320, FindingsShown = 5;

    readonly Label _fileNote = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "muted", UseMnemonic = false, Margin = new Padding(0, 10, 0, 0) };
    readonly Button _otherFile = new() { Text = "Choose another file…", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
    /// "Use Adult Ruto": the character the file looks like, when another one is picked.
    readonly Button _useGuess = new() { AutoSize = true, Tag = "accent", UseMnemonic = false, Margin = new Padding(0, 4, 0, 0), Visible = false };
    readonly FlowLayoutPanel _checkStep = NewColumn();
    readonly FlowLayoutPanel _advanced = NewColumn();
    readonly Button _advancedToggle = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 14, 0, 4) };
    /// What the file itself needs looked at, in plain words.
    readonly Label _fileProblems = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "warn", UseMnemonic = false, Visible = false, Margin = new Padding(0, 0, 0, 6) };
    readonly FlowLayoutPanel _boneRows = NewColumn();
    /// Beside Save: ready, or what there is to look at (a click goes there).
    readonly LinkLabel _status = new() { AutoSize = true, UseMnemonic = false, Padding = new Padding(0, 7, 8, 0), LinkArea = new LinkArea(0, 0) };
    /// Under the preview, beside Test animation: the frame a finding's Show stopped on.
    readonly Label _clipNow = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Padding = new Padding(8, 7, 0, 0) };
    readonly FlowLayoutPanel _play = new() { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(14, 4, 14, 4) };

    bool _checking, _allFindings;
    int _fileProblemCount, _greyParts, _findingCount;

    static FlowLayoutPanel NewColumn() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };

    internal bool AdvancedOpen
    {
        get => _advanced.Visible;
        set
        {
            _advanced.Visible = value;
            _advancedToggle.Text = (value ? "▾ " : "▸ ") + AdvancedWords;
        }
    }

    /// What kind of file it is, which decides how it is set up.
    internal static string KindNote(bool n64, string? looksLike, bool hasBones) =>
        n64 ? "A Nintendo 64 model: it's set up for that."
        : looksLike != null ? $"Made from the game's {looksLike}: its textures and materials are set up for you."
        : !hasBones ? "A model from outside the game, without a skeleton: it's attached to the nearest bones."
        : "A model from outside the game: its own colours and size are used.";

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
        var todo = plan.Source.Bones.Count == 0 ? [] : BonesToPick(plan.Mapping, _session.BoneChoice);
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
                var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(ColumnWidth), AccessibleName = $"Bone for the {part}" };
                string? now = _session.BoneChoice.GetValueOrDefault(slot.Target);
                pick.Items.Add(new BonePick(null));
                foreach (var n in now != null ? free.Union([now]) : free) pick.Items.Add(new BonePick(n));
                pick.SelectedItem = new BonePick(now);
                // a click only; after it, as the fit that follows makes these rows again
                pick.SelectionChangeCommitted += (_, _) => BeginInvoke(async () =>
                {
                    if (pick.IsDisposed) return;
                    if ((pick.SelectedItem as BonePick)?.Source is { } bone) _session.BoneChoice[slot.Target] = bone; else _session.BoneChoice.Remove(slot.Target);
                    _changedSinceBuild = true;
                    await Refit();
                });
                c.Controls.Add(pick);
            }
        }
        Theme.Apply(c);
        c.ResumeLayout(true);
        ShowStatus();
    }

    /// The file's own problems, in plain words; the rest of what the import noticed is in Advanced.
    void ShowFileProblems(ImportPlan plan, IEnumerable<string> warnings)
    {
        var lines = warnings.Select(w => w.TrimStart('⚠', ' ')).ToList();
        if (plan.Source.Bones.Count == 0) lines.Insert(0, "The file has no skeleton. The model is attached to the nearest game bones, so it may bend roughly.");
        if (_greyParts > 0) lines.Add($"{_greyParts} part{(_greyParts == 1 ? " has" : "s have")} no colour texture and will be grey. Put the textures next to the model file, or see Materials in Advanced.");
        _fileProblemCount = lines.Count;
        _fileProblems.Text = string.Join("\r\n", lines.Select(l => "⚠ " + l));
        _fileProblems.Visible = lines.Count > 0;
        ShowStatus();
    }

    /// Main body parts still without a bone.
    int BonesMissing => _session.Plan is { } p && p.Source.Bones.Count > 0
        ? BonesToPick(p.Mapping, _session.BoneChoice).Count(s => p.Mapping.UnmappedTarget.Contains(s.Target)) : 0;

    internal static string StatusText(int things, bool checking) =>
        things > 0 ? $"{things} thing{(things == 1 ? "" : "s")} to look at"
        : checking ? "Checking the animations…" : "Ready to save";

    void ShowStatus()
    {
        int things = _fileProblemCount + BonesMissing + _findingCount;
        bool show = _build.Enabled && _session.Plan != null;
        _status.Text = show ? StatusText(things, _checking) : "";
        _status.LinkArea = show && things > 0 ? new LinkArea(0, _status.Text.Length) : new LinkArea(0, 0);
    }

    /// The preview stands on a finding, not on the test animation picked: the list lets go of its pick (so any pick
    /// plays, the same one too) and the line beside it says what is shown.
    void ShowingNow(string text)
    {
        _clipPick.SelectedIndex = -1;
        _clipNow.Text = text;
    }

    void HookSteps()
    {
        _advancedToggle.Click += (_, _) => AdvancedOpen = !AdvancedOpen;
        _status.LinkClicked += (_, _) => Reveal(Part.Checks);
        _useGuess.Click += (_, _) => { if (_targetGuess != null) { _changedSinceBuild = true; _targetPick.SelectedItem = _targetGuess; } };
        _otherFile.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Title = "Choose a 3D model", Filter = ModelFileFilter };
            if (d.ShowDialog(this) == DialogResult.OK) TakeDrop(d.FileName);
        };
        Ui.Tip(_otherFile, "FBX, glTF, OBJ, DAE, PMX or Blender, and Nintendo 64 models. You can also drop a file anywhere on this window.");
    }

    // ------------------------------------------------------------------ the same file again: the choices of its last build

    string? ChoicesKey => _host.ChoicesFile != null ? _session.WatchFile : null;
    int? _rememberedTriangles;

    void RememberChoices()
    {
        if (ChoicesKey is not { } key) return;
        ImportChoices.Save(_host.ChoicesFile!, key, new ImportChoices
        {
            Triangles = _slider.Value, KeepHead = _keepHead.Checked, KeepColours = _keepColors.Checked,
            PlayAsColours = _playAsColours.Checked, N64Proportions = _n64Proportions.Checked, RealHeight = _realHeight.Checked, Voice = _voice.Checked,
            GameWeights = _weightsByUser ? _gameWeights.Checked : null,
            Parts = new(_session.PartChoice), Bones = new(_session.BoneChoice),
        }, _host.Log);
    }

    /// Before the first fit: the switches as they were for this file's last build.
    void RecallChoices()
    {
        if (ChoicesKey is not { } key || ImportChoices.Load(_host.ChoicesFile!, key) is not { } was) return;
        _keepHead.Checked = was.KeepHead; _keepColors.Checked = was.KeepColours; _playAsColours.Checked = was.PlayAsColours;
        _n64Proportions.Checked = was.N64Proportions; _realHeight.Checked = was.RealHeight; _voice.Checked = was.Voice;
        if (was.GameWeights is { } w) { _gameWeights.Checked = w; _weightsByUser = true; }
        foreach (var (k, v) in was.Parts) _session.PartChoice[k] = v;
        foreach (var (k, v) in was.Bones) _session.BoneChoice[k] = v;
        _rememberedTriangles = was.Triangles;
        _fileNote.Text += " Your settings from last time are back.";
    }
}
