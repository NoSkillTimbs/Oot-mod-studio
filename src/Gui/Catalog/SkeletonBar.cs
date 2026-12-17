using OotModStudio.Preview;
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
    public PoseLibrary Poses { get; init; } = new(null);
}

/// The skeleton editor's controls under a 3D preview, shown while its Skeleton switch is on, a row each: what is
/// selected; the joint (a list by body part); Move / Turn, the axis a drag keeps to, which frames an edit applies to, undo, redo and put back, poses, Save, and
/// the selected joint's exact turn and place. The same as the keys on
/// <see cref="ModelViewport"/> (G, R, X, Y, Z, Ctrl+Z, Ctrl+Y, Ctrl+S). In the import window the edits apply to every
/// frame: they are part of the import and go into the mod with it.
public sealed class SkeletonBar : CentredRows
{
    readonly ModelViewport _vp;
    readonly JointSaveHost _host;
    readonly ComboBox _joint = Combo(190, "Pick a joint…");
    readonly ToggleField _handles = new("Handles", true) { Margin = new Padding(6, 0, 4, 0) };
    readonly FlowLayoutPanel _turns = Three(), _moves = Three();
    static FlowLayoutPanel Three() => new() { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = new Padding(4, 0, 4, 0) };
    readonly NumericUpDown[] _value = new NumericUpDown[6];   // turn X Y Z in degrees, move X Y Z in centimetres
    PreviewModel? _listed; bool _listedAll;
    readonly Label _what = new() { AutoSize = true, UseMnemonic = false };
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
        _save.Tag = "primary";
        Row(_what);
        Row(Caption("Joint:"), _joint, _all, _handles);
        Row(Caption("Drag:"), _tool, _axis, _frames);
        MakeValues();
        Row(_turns, _moves);
        Row(_undo, _redo, _back, _poses, _save);
        _joint.SelectedIndexChanged += (_, _) => { if (!_quiet) PickJoint(); };
        _handles.CheckedChanged += (_, _) => Set(() => _vp.ShowHandles = _handles.Checked);
        _tool.SelectedIndexChanged += (_, _) => Set(() => _vp.Tool = (JointTool)_tool.SelectedIndex);
        _axis.SelectedIndexChanged += (_, _) => Set(() => _vp.AxisLock = _axis.SelectedIndex - 1);
        _frames.SelectedIndexChanged += (_, _) => Set(() =>
        {
            var (scope, blend) = Frames[_frames.SelectedIndex];
            _vp.JointEdits.Blend = blend; _vp.Scope = scope;
            if (scope == JointScope.ThisFrame && _vp.EditFrame is int f) _vp.JointEdits.Fade(f);   // the shown frame's edit follows the choice
            _vp.RefreshJoints();
        });
        _all.CheckedChanged += (_, _) => Set(() => _vp.AllJoints = _all.Checked);
        _undo.Click += (_, _) => { _vp.UndoJointEdit(); _vp.Focus(); };
        _redo.Click += (_, _) => { _vp.RedoJointEdit(); _vp.Focus(); };
        _back.Click += (_, _) => Drop(_back, ("The selected joints", Importing ? _vp.SelectedJoints.Count > 0 : _vp.JointEdits.Bones.Overlaps(_vp.SelectedJoints), () => _vp.ResetSelectedJoints()), ("All joints", true, () => _vp.ResetJointEdits()));
        _poses.Click += (_, _) => PoseMenu();
        _save.Click += (_, _) => SaveMenu();
        vp.JointSaveRequested += OnSave;
        vp.JointStateChanged += OnState;
        Ui.Tip(_tool, "What dragging a joint does. Move (G): the joint alone, its children stay. Turn (R): the joint and everything on it; Ctrl turns about the line of sight, the wheel twists along the limb. The red, green and blue circles turn the picked joint about X, Y or Z with either choice. Shift: fine.");
        Ui.Tip(_axis, "Keep a drag to one of the joint's own axes (X, Y, Z in the preview).");
        Ui.Tip(_frames, "Which frames an edit applies to. Auto: every frame, or only the shown one when you paused the animation. Fade: the edit comes and goes over that many frames.");
        Ui.Tip(_all, "Offer cloth, hair, face and helper joints too, not only the body's.");
        Ui.Tip(_joint, "The joint to edit, by body part. A heading picks the whole part.");
        Ui.Tip(_handles, "Show the joints in the preview (H). Without them, pick a joint here and type its values.");
        Ui.Tip(_poses, "Your saved poses, ready-made ones, and pose files. Pose files are joint edits as a text file, in the layout LoZ Photomode keeps its custom poses in.");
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
            foreach (var c in new Control[] { _frames, _redo, _poses, _save }) c.Visible = !import;
            ListJoints(); ShowValues();
            if (_handles.Checked != _vp.ShowHandles) _handles.Checked = _vp.ShowHandles;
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

    // ------------------------------------------------------------------ the joint list and its values

    sealed record Joint(string Text, int[] Bones) { public override string ToString() => Text; }

    void ListJoints()
    {
        if (!ReferenceEquals(_listed, _vp.Model) || _listedAll != _vp.AllJoints)
        {
            (_listed, _listedAll) = (_vp.Model, _vp.AllJoints);
            _joint.BeginUpdate();
            _joint.Items.Clear(); _joint.Items.Add("Pick a joint…");
            foreach (var g in _vp.OfferedJoints().GroupBy(x => x.Group))
            {
                _joint.Items.Add(new Joint(g.Key.ToUpperInvariant(), g.Select(x => x.Bone).ToArray()));
                foreach (var (_, b) in g) _joint.Items.Add(new Joint("    " + JointNames.Words(_vp.Model!.Bones[b].Name), [b]));
            }
            _joint.EndUpdate();
        }
        int at = 0;
        if (_vp.SelectedJoints.Count > 0)
            for (int i = 1; i < _joint.Items.Count && at == 0; i++)
                if (_joint.Items[i] is Joint j && j.Bones.Length == _vp.SelectedJoints.Count && (j.Bones.Length > 1 || j.Text[0] == ' ') && j.Bones.All(_vp.SelectedJoints.Contains)) at = i;
        if (_joint.SelectedIndex != at) _joint.SelectedIndex = at;
    }

    void PickJoint() => _vp.SelectJoints(_joint.SelectedItem is Joint j ? j.Bones : []);

    void MakeValues()
    {
        for (int i = 0; i < 6; i++)
        {
            int k = i;
            var name = new Label { Text = k switch { 0 => "Turn  X", 3 => "Move  X", _ => "XYZ"[k % 3].ToString() }, AutoSize = true, Padding = new Padding(4, 4, 0, 0) };
            var box = _value[k] = new NumericUpDown { Minimum = k < 3 ? -360 : -500, Maximum = k < 3 ? 360 : 500, DecimalPlaces = 1, Increment = k < 3 ? 1 : 0.5m, Width = 64, Margin = new Padding(2, 2, 0, 2), Enabled = false };
            box.AccessibleName = $"{(k < 3 ? "Turn" : "Move")} {"XYZ"[k % 3]}";
            box.ValueChanged += (_, _) => { if (!_quiet) Typed(); };
            name.DoubleClick += (_, _) => { if (box.Enabled) box.Value = 0; };
            Ui.Tip(name, "Double-click: back to 0.");
            Ui.Tip(box, k < 3 ? "The joint's turn about its own axis, in degrees." : "How far the joint is moved, in centimetres.");
            (k < 3 ? _turns : _moves).Controls.AddRange([name, box]);
        }
    }

    /// The selected joint's values. The turn is shown the way nearest what the boxes say: a typed 120 stays 120.
    void ShowValues()
    {
        int b = _vp.OneJoint;
        var e = b >= 0 ? _vp.EditOf(b) : JointEdit.None;
        const float R = 180 / MathF.PI;
        var near = new System.Numerics.Vector3((float)_value[0].Value, (float)_value[1].Value, (float)_value[2].Value) / R;
        bool same = MathF.Abs(System.Numerics.Quaternion.Dot(BfresMath.FromEulerXYZ(near.X, near.Y, near.Z), e.Turn)) > 1 - 1e-6f;
        var r = !e.Turns ? default : same ? near * R : Import.Anim.FskaEncoder.ToEulerXYZ(e.Turn, near) * R;
        float[] v = [r.X, r.Y, r.Z, e.Move.X * 100, e.Move.Y * 100, e.Move.Z * 100];
        for (int i = 0; i < 6; i++)
        {
            var d = Math.Clamp(Math.Round((decimal)v[i], 1), _value[i].Minimum, _value[i].Maximum);
            if (_value[i].Value != d) _value[i].Value = d;
            if (_value[i].Enabled != b >= 0) _value[i].Enabled = b >= 0;
        }
    }

    void Typed()
    {
        if (_vp.OneJoint is not (>= 0 and var b)) return;
        const float R = MathF.PI / 180;
        float V(int i) => (float)_value[i].Value;
        var was = _vp.EditOf(b);
        // a value left alone keeps what is behind the box's one decimal
        var move = new System.Numerics.Vector3(V(3), V(4), V(5)) / 100;
        _vp.EditTo(b, new JointEdit((move - was.Move).Length() < 0.0009f ? was.Move : move, BfresMath.FromEulerXYZ(V(0) * R, V(1) * R, V(2) * R)));
    }

    string Line()
    {
        string sel = _vp.SelectedJoints.Count switch
        {
            0 => "Click a joint",
            1 when _vp.Model is { } m && _vp.SelectedJoints.First() is var i && i < m.Bones.Count => JointNames.Words(m.Bones[i].Name),
            var n => $"{n} joints",
        };
        if (Importing) return $"Skeleton: {sel}. Moved and turned joints go into the mod with “Save to…”.";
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

    void PoseMenu()
    {
        var mine = _host.Poses.All;
        bool model = _vp.Model != null;
        (string, bool, Action) Ready(string text, ReadyPose p) => (text, model, () => { if (!_vp.Put(p)) _host.Say("This model doesn't have the joints for that pose."); });
        Drop(_poses, [
            .. mine.Select(p => (p.Name, model, (Action)(() => Put(p)))),
            ("Save this pose as…", !_vp.JointEdits.IsEmpty, KeepPose),
            ("Delete a saved pose…", mine.Count > 0, () => Drop(_poses, mine.Select(p => ($"Delete “{p.Name}”", true, (Action)(() => DeletePose(p.Name)))).ToArray())),
            ("-", false, () => { }),
            Ready("T-pose", ReadyPose.T), Ready("A-pose", ReadyPose.A),
            Ready("Hands: relaxed", ReadyPose.HandsRelaxed), Ready("Hands: pointing", ReadyPose.HandsPoint), Ready("Hands: peace sign", ReadyPose.HandsPeace), Ready("Hands: fist", ReadyPose.HandsFist),
            ("-", false, () => { }),
            ("Save the pose to a file…", !_vp.JointEdits.IsEmpty, SavePose), ("Load a pose file…", model, LoadPose)]);
    }

    void KeepPose()
    {
        using var d = Shell2.TextPrompt.Build("Save this pose", "A name for the pose. One of the same name is replaced.", $"Pose {_host.Poses.All.Count + 1}", "Save", out var box);
        if (d.ShowDialog(FindForm()) == DialogResult.OK) KeepPose(box.Text);
    }

    internal void KeepPose(string name)
    {
        if (_vp.Model is not { } m || name.Trim().Length == 0) return;
        try { if (_host.Poses.Save(name.Trim(), m, _vp.JointEdits.At(_vp.ClipState?.Invoke().Frame))) _host.Say($"Pose “{name.Trim()}” saved. It's under Poses."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _host.Say($"The pose wasn't saved: {e.Message}"); }
    }

    void DeletePose(string name)
    {
        try { _host.Poses.Delete(name); _host.Say($"Pose “{name}” deleted."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _host.Say($"The pose wasn't deleted: {e.Message}"); }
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
        foreach (var (text, on, act) in items) menu.Items.Add(text == "-" ? new ToolStripSeparator() : new ToolStripMenuItem(text.Replace("&", "&&"), null, (_, _) => act()) { Enabled = on });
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
