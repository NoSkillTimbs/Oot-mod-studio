using OotModStudio.Preview;
using OotModStudio.Gui.Shell2;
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

/// The skeleton editor's controls: one framed box (title, what is selected) at the right of the rows under a 3D preview
/// (CentredRows.SetAside; under the rows when the free space at the right is too small), shown while its Skeleton switch is
/// on. At its top, always in sight: undo, redo, put back, poses, Save. Under them, scrolling when the box is short, three
/// columns. Joint: the joint (a list by body part), all joints, handles. Drag: Move / Turn, the axis a drag keeps to, which
/// frames an edit applies to. Exact values: the selected joint's turn and place. The same as the keys on
/// <see cref="ModelViewport"/> (G, R, X, Y, Z, Ctrl+Z, Ctrl+Y, Ctrl+S). In the import window the edits apply to every
/// frame: they are part of the import and go into the mod with it.
public sealed class SkeletonBar : AsideBox
{
    readonly ModelViewport _vp;
    readonly JointSaveHost _host;
    readonly ComboBox _joint = Combo(190, "Pick a joint…");
    readonly ToggleField _handles = new("Handles", true) { Margin = new Padding(6, 0, 4, 0) };
    readonly Label[] _name = new Label[6], _unit = new Label[6];   // beside each exact-value box
    readonly Label _title = new() { Text = "Skeleton", AutoSize = true, UseMnemonic = false, BackColor = Color.Transparent };
    readonly Label _capFrames = Cap("Frames");
    readonly List<(Control[] Cells, int After)>[] _cols = [[], [], []];   // each column's rows, top to bottom (After: the gap under)
    Font? _bold;
    readonly NumericUpDown[] _value = new NumericUpDown[6];   // turn X Y Z in degrees, move X Y Z in centimetres
    PreviewModel? _listed; bool _listedAll;
    readonly Label _what = new() { AutoSize = false, UseMnemonic = false, Tag = "muted", AutoEllipsis = true, BackColor = Color.Transparent };
    readonly ComboBox _tool = Combo(82, "Move", "Turn");
    readonly ComboBox _axis = Combo(98, "Any way", "X only", "Y only", "Z only");
    readonly ComboBox _frames = Combo(168, "Auto: paused = this frame", "Every frame", "This frame only", "This frame, fade 5", "This frame, fade 10", "This frame, fade 20");
    readonly ToggleField _all = new("All joints", false) { Margin = new Padding(6, 0, 4, 0) };
    readonly Button _undo = Btn("Undo"), _redo = Btn("Redo"), _back = Btn("Put back ▾"), _poses = Btn("Poses ▾"), _save = Btn("Save ▾");
    static readonly (JointScope Scope, int Blend)[] Frames = [(JointScope.Auto, 0), (JointScope.EveryFrame, 0), (JointScope.ThisFrame, 0), (JointScope.ThisFrame, 5), (JointScope.ThisFrame, 10), (JointScope.ThisFrame, 20)];
    bool _quiet, _saving;
    /// Everything under the buttons.
    readonly Panel _rest = new() { AutoScroll = true, BackColor = Color.Transparent };

    /// The line the bar shows (tests).
    public string Shown => "Skeleton: " + _what.Text;
    public bool CanSave => _save.Enabled && !Importing;
    bool Importing => _vp.JointEditHost != null;
    /// The window saves the edits with everything else: the box has no Save of its own.
    public bool SavedWithWindow { get => _withWindow; init { _withWindow = value; _save.Visible = !value; Lay(); } }
    bool _withWindow;

    public SkeletonBar(ModelViewport vp, JointSaveHost host)
    {
        _vp = vp; _host = host;
        _save.Tag = "primary";
        Tag = "card"; Visible = false;
        _all.BackColor = _handles.BackColor = Color.Transparent;   // over the card, not the window
        Controls.AddRange([_undo, _redo, _back, _poses, _save, _rest]);
        MakeValues();
        _rest.Controls.AddRange([_title, _what, _joint, _all, _handles, _tool, _axis, _frames, _capFrames]);
        // column 1: the joint; 2: how a drag works; 3: the exact numbers
        var capTool = Head("Tool"); var capAxis = Cap("Axis"); var capTurn = Head("Turn"); var capMove = Head("Move");
        _rest.Controls.AddRange([capTool, capAxis]);
        _cols[0].AddRange([([Head("Joint")], 2), ([_joint], 4), ([_all], 0), ([_handles], 4)]);
        _cols[1].AddRange([([capTool], 2), ([_tool], 6), ([capAxis], 2), ([_axis], 6), ([_capFrames], 2), ([_frames], 8)]);
        _cols[2].AddRange([([capTurn], 2), .. Values(0), ([capMove], 2), .. Values(3)]);
        Theme.Apply(this);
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
        Lay();
        Action restyle = () => { Theme.Apply(this); Lay(); Invalidate(); };
        Theme.Changed += restyle;
        Disposed += (_, _) => { _bold?.Dispose(); Theme.Changed -= restyle; vp.JointSaveRequested -= OnSave; vp.JointStateChanged -= OnState; };
        Sync();
    }

    void OnSave(object? s, EventArgs e) { if (_withWindow) return; if (CanSave) SaveMenu(); else if (!Importing) _host.Say("No joint has been edited yet: drag one in the preview first."); }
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
            foreach (var c in new Control[] { _frames, _capFrames, _redo, _poses, _save }) c.Visible = !import && !(c == _save && _withWindow);
            ListJoints(); ShowValues();
            if (_handles.Checked != _vp.ShowHandles) _handles.Checked = _vp.ShowHandles;
            Pick(_tool, (int)_vp.Tool); Pick(_axis, _vp.AxisLock + 1);
            if (Frames[Math.Max(0, _frames.SelectedIndex)].Scope != _vp.Scope) Pick(_frames, Array.FindIndex(Frames, f => f.Scope == _vp.Scope));
            if (_all.Checked != _vp.AllJoints) _all.Checked = _vp.AllJoints;
            bool edits = !_vp.JointEdits.IsEmpty;
            On(_undo, _vp.CanUndoJoints); On(_redo, _vp.CanRedoJoints);
            On(_back, edits || _vp.JointEditHost?.CanUndo == true);
            On(_save, edits && !_saving);
            var t = Line()["Skeleton: ".Length..];
            if (_what.Text != t) _what.Text = t;
            Lay();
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
            var name = _name[k] = new Label { Text = "XYZ"[k % 3].ToString(), AutoSize = true, UseMnemonic = false, BackColor = Color.Transparent };
            _unit[k] = new Label { Text = k < 3 ? "°" : "cm", AutoSize = true, UseMnemonic = false, Tag = "muted", BackColor = Color.Transparent };
            var box = _value[k] = new NumericUpDown { Minimum = k < 3 ? -360 : -500, Maximum = k < 3 ? 360 : 500, DecimalPlaces = 1, Increment = k < 3 ? 1 : 0.5m, Width = 64, Enabled = false };
            box.AccessibleName = $"{(k < 3 ? "Turn" : "Move")} {"XYZ"[k % 3]}";
            box.ValueChanged += (_, _) => { if (!_quiet) Typed(); };
            name.DoubleClick += (_, _) => { if (box.Enabled) box.Value = 0; };
            Ui.Tip(name, "Double-click: back to 0.");
            Ui.Tip(box, k < 3 ? "The joint's turn about its own axis, in degrees." : "How far the joint is moved, in centimetres.");
            _rest.Controls.AddRange([name, box, _unit[k]]);
        }
    }

    (Control[], int)[] Values(int first) => [([_name[first], _value[first], _unit[first]], 4), ([_name[first + 1], _value[first + 1], _unit[first + 1]], 4), ([_name[first + 2], _value[first + 2], _unit[first + 2]], 10)];

    static Label Cap(string text) => new() { Text = text, AutoSize = true, UseMnemonic = false, Tag = "muted", BackColor = Color.Transparent };
    Label Head(string text) { var l = new Label { Text = text, AutoSize = true, UseMnemonic = false, Tag = "gold", BackColor = Color.Transparent }; _rest.Controls.Add(l); return l; }

    // ------------------------------------------------------------------ the box's layout

    int P(float px96) => Metrics.Px(this, px96);

    /// Hidden in the import window (its edits apply to every frame, there are no poses and nothing is saved from here).
    bool Gone(Control c) => c == _save && _withWindow || Importing && (c == _frames || c == _capFrames || c == _redo || c == _poses || c == _save);

    int _across = 3;   // how many columns stand side by side

    int Wide(int across) => across switch { 3 => P(160) + P(172) + P(140) + 2 * P(16), 2 => P(160) + P(172) + P(16), _ => P(172) } + 2 * P(12);

    Size _full;   // the box with everything in sight

    public override Size FitIn(int width)
    {
        int n = width >= Wide(3) ? 3 : width >= Wide(2) ? 2 : 1;
        if (n != _across) { _across = n; Lay(); }
        return _full;
    }

    /// The buttons at the top, on one line where they fit; returns where they end.
    int LayButtons(int pad, int width)
    {
        int x = pad, y = pad, h = Metrics.ClickH(this), gap = P(6);
        foreach (var b in new[] { _undo, _redo, _back, _poses, _save })
        {
            if (Gone(b)) continue;
            int w = TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + P(12);
            if (x > pad && x + w > width - pad) { x = pad; y += h + gap; }
            b.SetBounds(x, y, w, h);
            x += w + gap;
        }
        return y + h;
    }

    /// Lays the three columns out and works out how big the box is with all of them in sight. Done by hand: the controls' own Visible reads false while the
    /// box is hidden, so a hidden control is told by <see cref="Gone"/>; the controls that are hidden leave no gap.
    void Lay()
    {
        if (IsDisposed || _cols[0].Count == 0) return;
        int pad = P(12), colGap = P(16), cellGap = P(6);
        int[] colW = [P(160), P(172), P(140)];
        // side by side, or the last ones under the first (the rows' panel scrolls)
        if (_across < 3) colW = [_across == 1 ? P(172) : P(160), P(172), _across == 1 ? P(172) : P(160)];
        int w = Wide(_across);
        if (_bold == null || _bold.Size != Font.Size || _bold.FontFamily.Name != Font.FontFamily.Name) { var old = _bold; _title.Font = _bold = new Font(Font, FontStyle.Bold); old?.Dispose(); }
        int above = LayButtons(pad, w) + P(6);
        // (what is under the buttons is placed where it has been scrolled to)
        int down = _rest.AutoScrollPosition.Y;
        int line = Metrics.L(this);
        var tsize = _title.GetPreferredSize(Size.Empty);
        int first = P(2) + down;
        _title.Location = new Point(pad, first);
        int sx = pad + tsize.Width + P(12), sh = Importing ? 2 * line : line;
        _what.SetBounds(sx, first + Math.Max(0, (tsize.Height - line) / 2), Math.Max(P(40), w - pad - sx), sh);
        int top = first + Math.Max(tsize.Height, sh) + P(6), bottom = top;
        // twice: the natural height of each column, then again with the shorter columns' gaps stretched to match
        int[] extra = [0, 0, 0], ends = [0, 0, 0], joins = [0, 0, 0];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < 3; i++)
            {
                int x = pad + (_across == 3 ? colW.Take(i).Sum() + i * colGap : _across == 2 && i == 1 ? colW[0] + colGap : 0);
                int under = _across == 3 ? -1 : _across == 2 ? (i == 2 ? 0 : -1) : i - 1;   // the column this one stands under
                int y = under < 0 ? top : ends[under] + P(14), gap = 0, shownRows = 0; joins[i] = 0;
                foreach (var (cells, after) in _cols[i])
                {
                    var shown = cells.Where(c => !Gone(c)).ToArray();
                    if (shown.Length == 0) continue;
                    bool join = shownRows > 1 && gap >= P(6);   // not the gap under a heading, nor a caption's
                    if (join) joins[i]++;
                    y += gap + (join ? extra[i] : 0);
                    shownRows++;
                    int h;
                    if (cells.Length == 3 && cells[1] is NumericUpDown box)
                    {
                        // X, the box and its unit
                        h = box.GetPreferredSize(Size.Empty).Height;
                        int nameW = P(16), unitW = P(26);
                        cells[0].Location = new Point(x, y + (h - cells[0].GetPreferredSize(Size.Empty).Height) / 2);
                        box.SetBounds(x + nameW, y, colW[i] - nameW - unitW, h);
                        cells[2].Location = new Point(box.Right + P(4), y + (h - cells[2].GetPreferredSize(Size.Empty).Height) / 2);
                    }
                    else if (shown.Length == 1 && (shown[0] is Label or ToggleField))
                    {
                        shown[0].Location = new Point(x, y);
                        if (shown[0] is Label) shown[0].MaximumSize = new Size(colW[i], 0);   // long words go on in a second line
                        var own = shown[0].GetPreferredSize(Size.Empty); h = own.Height;
                        if (shown[0] is ToggleField) shown[0].Size = own;
                    }
                    else
                    {
                        int n = shown.Length, cw = (colW[i] - (n - 1) * cellGap) / n;
                        h = shown.Max(c => c is Button ? P(26) : c.GetPreferredSize(Size.Empty).Height);
                        for (int k = 0; k < n; k++) shown[k].SetBounds(x + k * (cw + cellGap), y, k == n - 1 ? colW[i] - k * (cw + cellGap) : cw, h);
                    }
                    y += h; gap = P(after);
                }
                ends[i] = y;
            }
            if (pass == 0)
            {
                bottom = ends.Max();
                for (int i = 0; i < 3; i++)
                {
                    extra[i] = _across == 3 && ends[i] < bottom && joins[i] > 0 ? Math.Min(P(8), (bottom - ends[i]) / joins[i]) : 0;   // a short column (the import window) is only loosened a little
                }
            }
        }
        _content = bottom - down + pad;
        _above = above;
        var full = new Size(w, above + _content + 1);
        Margin = new Padding(P(8), P(4), P(10), P(4));
        if (_full == full) { LayRest(); return; }
        bool all = Size == _full || _full.IsEmpty || Parent is not CentredRows;   // (the rows' panel gives the box less height)
        _full = full;
        if (all) Size = full; else { LayRest(); Parent?.PerformLayout(); }
    }

    int _content, _above;

    /// The part that scrolls: what the buttons leave of the box, inside its frame.
    void LayRest()
    {
        var at = new Rectangle(1, _above, Math.Max(1, Width - 2), Math.Max(1, Height - _above - 1));
        if (_rest.Bounds != at) _rest.Bounds = at;
        var min = new Size(0, _content);
        if (_rest.AutoScrollMinSize != min) _rest.AutoScrollMinSize = min;
        // it never needs one sideways: each bar only stays for the room the other one takes
        if (_rest.HorizontalScroll.Visible) { _rest.AutoScroll = false; _rest.AutoScroll = true; }
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); LayRest(); }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Lay(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Lay(); }
    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); Lay(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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

    static Button Btn(string text) => new() { Text = text, AutoSize = false, Height = 26 };
    static ComboBox Combo(int width, params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }
}
