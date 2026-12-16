using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// What a save of joint edits writes: the animation on screen, every animation of its set, or the model's own shape.
public enum JointSaveKind { Animation, AnimationSet, Model }

/// What the skeleton editor's bar needs from the window: the names its Save menu shows and the save itself.
public sealed class JointSaveHost
{
    /// The animation on screen (null: none plays).
    public required Func<string?> Clip { get; init; }
    /// The mod a save goes into (null: none is picked).
    public required Func<string?> Mod { get; init; }
    public required Func<JointSaveKind, Task> Save { get; init; }
    public required Action<string> Say { get; init; }
}

/// The skeleton editor's controls under a 3D preview, shown while its Skeleton switch is on: Move / Turn, the axis a drag
/// keeps to, which frames an edit applies to, undo, redo and put back, pose files, and Save. The same as the keys on
/// <see cref="ModelViewport"/> (G, R, X, Y, Z, Ctrl+Z, Ctrl+Y, Ctrl+S). In the import window only moves are offered: they
/// are part of the import and go into the mod with it.
public sealed class SkeletonBar : FlowLayoutPanel
{
    readonly ModelViewport _vp;
    readonly JointSaveHost _host;
    readonly Label _what = new() { AutoSize = true, Padding = new Padding(0, 6, 6, 0), UseMnemonic = false };
    readonly ComboBox _tool = Combo(82, "Move", "Turn");
    readonly ComboBox _axis = Combo(98, "Any way", "X only", "Y only", "Z only");
    readonly ComboBox _frames = Combo(168, "Auto: paused = this frame", "Every frame", "This frame only", "This frame, fade 5", "This frame, fade 10", "This frame, fade 20");
    readonly ToggleField _all = new("All joints", false) { Margin = new Padding(6, 0, 4, 0) };
    readonly Button _undo = Btn("Undo"), _redo = Btn("Redo"), _back = Btn("Put back ▾"), _poses = Btn("Poses ▾"), _save = Btn("Save ▾");
    static readonly (JointScope Scope, int Blend)[] Frames = [(JointScope.Auto, 0), (JointScope.EveryFrame, 0), (JointScope.ThisFrame, 0), (JointScope.ThisFrame, 5), (JointScope.ThisFrame, 10), (JointScope.ThisFrame, 20)];
    bool _quiet, _saving;

    /// The line the bar shows (tests).
    public string Shown => _what.Text;
    public bool CanSave => _save.Enabled && !Importing;
    bool Importing => _vp.JointEditHost != null;

    public SkeletonBar(ModelViewport vp, JointSaveHost host)
    {
        _vp = vp; _host = host;
        AutoSize = true; WrapContents = true; FlowDirection = FlowDirection.LeftToRight; BackColor = Color.Transparent; Margin = new Padding(6, 0, 6, 0);
        _save.Tag = "primary";
        Controls.AddRange([_what, _tool, _axis, _frames, _all, _undo, _redo, _back, _poses, _save]);
        _tool.SelectedIndexChanged += (_, _) => Set(() => _vp.Tool = (JointTool)_tool.SelectedIndex);
        _axis.SelectedIndexChanged += (_, _) => Set(() => _vp.AxisLock = _axis.SelectedIndex - 1);
        _frames.SelectedIndexChanged += (_, _) => Set(() =>
        {
            var (scope, blend) = Frames[_frames.SelectedIndex];
            _vp.JointEdits.Blend = blend; _vp.Scope = scope;
            _vp.RefreshJoints();
        });
        _all.CheckedChanged += (_, _) => Set(() => _vp.AllJoints = _all.Checked);
        _undo.Click += (_, _) => { _vp.UndoJointEdit(); _vp.Focus(); };
        _redo.Click += (_, _) => { _vp.RedoJointEdit(); _vp.Focus(); };
        _back.Click += (_, _) => Drop(_back, ("The selected joints", !Importing && _vp.JointEdits.Bones.Overlaps(_vp.SelectedJoints), () => _vp.ResetSelectedJoints()), ("All joints", true, () => _vp.ResetJointEdits()));
        _poses.Click += (_, _) => Drop(_poses, ("Save the pose to a file…", !_vp.JointEdits.IsEmpty, SavePose), ("Load a pose file…", _vp.Model != null, LoadPose));
        _save.Click += (_, _) => SaveMenu();
        vp.JointSaveRequested += OnSave;
        vp.JointStateChanged += OnState;
        Ui.Tip(_tool, "What dragging a joint does. Move (G): the joint alone, its children stay. Turn (R): the joint and everything on it; Ctrl turns about the line of sight, the wheel twists along the limb. Shift: fine.");
        Ui.Tip(_axis, "Keep a drag to one of the joint's own axes (X, Y, Z in the preview).");
        Ui.Tip(_frames, "Which frames an edit applies to. Auto: every frame, or only the shown one when you paused the animation. Fade: the edit comes and goes over that many frames.");
        Ui.Tip(_all, "Offer cloth, hair, face and helper joints too, not only the body's.");
        Ui.Tip(_poses, "Joint edits as a text file, in the layout LoZ Photomode keeps its custom poses in.");
        Ui.Tip(_save, "Write the joint edits into your working mod (Ctrl+S in the preview). The previous files are backed up.");
        Theme.Apply(this);
        Action restyle = () => Theme.Apply(this);
        Theme.Changed += restyle;
        Disposed += (_, _) => { Theme.Changed -= restyle; vp.JointSaveRequested -= OnSave; vp.JointStateChanged -= OnState; };
        Sync();
    }

    void OnSave(object? s, EventArgs e) { if (CanSave) SaveMenu(); else if (!Importing) _host.Say("No joint has been edited yet: drag one in the preview first."); }
    void OnState(object? s, EventArgs e) => Sync();

    void Set(Action a) { if (_quiet) return; a(); _vp.Focus(); }

    /// Shows the viewport's state.
    public void Sync()
    {
        if (IsDisposed) return;
        _quiet = true;
        try
        {
            Visible = _vp.ShowSkeleton;   // (set even when it reads the same: a control under a hidden parent always reads false)
            bool import = Importing;
            foreach (var c in new Control[] { _tool, _frames, _redo, _poses, _save }) c.Visible = !import;
            Pick(_tool, (int)_vp.Tool); Pick(_axis, _vp.AxisLock + 1);
            if (Frames[Math.Max(0, _frames.SelectedIndex)].Scope != _vp.Scope) Pick(_frames, Array.FindIndex(Frames, f => f.Scope == _vp.Scope));
            if (_all.Checked != _vp.AllJoints) _all.Checked = _vp.AllJoints;
            bool edits = !_vp.JointEdits.IsEmpty;
            On(_undo, _vp.CanUndoJoints); On(_redo, _vp.CanRedoJoints);
            On(_back, edits || _vp.JointEditHost?.CanUndo == true);
            On(_save, edits && !_saving);
            var t = Line();
            if (_what.Text != t) _what.Text = t;
        }
        finally { _quiet = false; }
        static void Pick(ComboBox b, int i) { if (i >= 0 && b.SelectedIndex != i) b.SelectedIndex = i; }
        static void On(Control c, bool on) { if (c.Enabled != on) c.Enabled = on; }
    }

    string Line()
    {
        string sel = _vp.SelectedJoints.Count switch
        {
            0 => "Click a joint",
            1 when _vp.Model is { } m && _vp.SelectedJoints.First() is var i && i < m.Bones.Count => JointNames.Words(m.Bones[i].Name),
            var n => $"{n} joints",
        };
        if (Importing) return $"Skeleton: {sel}. Moved joints go into the mod with “Save to…”.";
        int edited = _vp.JointEdits.Bones.Count;
        return $"Skeleton: {sel}" + (edited > 0 ? $"  ·  {edited} edited, not saved" : "") + (_vp.EditFrame is int f ? $"  ·  frame {f}" : "");
    }

    void SaveMenu()
    {
        string? clip = _host.Clip(), mod = _host.Mod();
        bool all = _vp.JointEdits.AllEdits.Count > 0;
        string into = mod == null ? "Pick a working mod first" : $"Into “{mod}”";
        Drop(_save, (into, false, () => { }),
            (clip == null ? "This animation (play one first)" : $"This animation: {clip}", mod != null && clip != null, () => Save(JointSaveKind.Animation)),
            ("Every animation in this set" + (all ? "" : " (needs an edit for every frame)"), mod != null && clip != null && all, () => Save(JointSaveKind.AnimationSet)),
            ("The model's shape" + (all ? "" : " (needs an edit for every frame)"), mod != null && all, () => Save(JointSaveKind.Model)));
    }

    async void Save(JointSaveKind kind)
    {
        if (_saving) return;
        _saving = true; Sync();
        try { await _host.Save(kind); }
        catch (Exception e) { _host.Say($"The joint edits weren't saved: {e.Message}"); }
        finally { _saving = false; Sync(); }
    }

    void SavePose()
    {
        if (_vp.Model is not { } m) return;
        using var d = new SaveFileDialog { Title = "Save the pose", Filter = "Pose file|*.txt", FileName = "Custom pose.txt", OverwritePrompt = true };
        if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
        try { File.WriteAllText(d.FileName, JointPoses.Write(Path.GetFileNameWithoutExtension(d.FileName), m, _vp.JointEdits.At(_vp.ClipState?.Invoke().Frame))); _host.Say($"Pose saved to {Path.GetFileName(d.FileName)}."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _host.Say($"The pose wasn't saved: {e.Message}"); }
    }

    void LoadPose()
    {
        using var d = new OpenFileDialog { Title = "Load a pose", Filter = "Pose files|*.txt|All files|*.*" };
        if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
        List<JointPoses.Saved> poses;
        try { poses = JointPoses.Read(File.ReadAllText(d.FileName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _host.Say($"The pose file couldn't be read: {e.Message}"); return; }
        if (poses.Count == 0) { _host.Say($"{Path.GetFileName(d.FileName)} has no poses in it."); return; }
        if (poses.Count == 1) Put(poses[0]);
        else Drop(_poses, poses.Take(40).Select(p => (p.Name, true, (Action)(() => Put(p)))).ToArray());
    }

    void Put(JointPoses.Saved pose)
    {
        if (_vp.Model is not { } m) return;
        int n = JointPoses.Put(pose, m, _vp.JointEdits, _vp.EditFrame);
        _vp.RefreshJoints();
        _host.Say(n == 0 ? $"“{pose.Name}” names no joint of this model." : $"“{pose.Name}”: {n} of {pose.Joints.Count} joints set." + (pose.Base != null ? $" It was made on the game pose “{pose.Base}”, which isn't in the file." : ""));
    }

    void Drop(Control under, params (string Text, bool On, Action Do)[] items)
    {
        var menu = new ContextMenuStrip();
        foreach (var (text, on, act) in items) menu.Items.Add(new ToolStripMenuItem(text.Replace("&", "&&"), null, (_, _) => act()) { Enabled = on });
        menu.Closed += (_, _) => { if (IsHandleCreated) BeginInvoke(menu.Dispose); };
        if (under.IsHandleCreated) menu.Show(under, new Point(0, under.Height)); else menu.Dispose();
    }

    static Button Btn(string text) => new() { Text = text, AutoSize = true, Height = 26, Margin = new Padding(2, 1, 2, 1) };
    static ComboBox Combo(int width, params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(3, 2, 3, 2) };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }
}
