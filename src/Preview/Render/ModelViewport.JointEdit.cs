using System.ComponentModel;
using System.Numerics;
using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// Where joint edits made in a preview go when they apply to every frame: the import screen keeps them as part of the
/// import (ImportSession.MoveJoints): moves as the built skeleton's rest joints, turns for the animations it ships.
public interface IJointEditHost
{
    /// The all-frames edits made since the last call (by bone index, as JointOffsets keeps them). True: the host keeps
    /// them (the viewport shows a move until the host's rebuilt model arrives, and the turns on every model).
    bool TakeAllFrames(IReadOnlyDictionary<int, JointEdit> made);
    /// The turns the host keeps, by bone name: they show on the model it is editing.
    IReadOnlyDictionary<string, Quaternion> Turns { get; }
    /// The moves the host keeps, by bone name, in the parent's space: they are in its built model already.
    IReadOnlyDictionary<string, Vector3> Moves => new Dictionary<string, Vector3>();
    bool CanUndo { get; }
    bool Undo();
    /// Puts joints back: these bones, or (null) all.
    bool Reset(IReadOnlyCollection<int>? bones = null);
}

/// What a drag on a joint does.
public enum JointTool { Move, Turn }

/// Which frames an edit applies to: every frame while the clip plays and the shown one when the user paused it, or as chosen.
public enum JointScope { Auto, EveryFrame, ThisFrame }

/// The skeleton editor (turning, axis locks, redo and saving modelled on how LoZ Photomode's joint
/// editor handles, own code). With the skeleton shown: a left click on a joint selects it (Ctrl / Shift: add or remove), a
/// left drag on a joint moves the selected joints in the view plane or, with the Turn tool, turns them (Ctrl: about the
/// line of sight; the wheel twists them along the limb), the red, green and blue circles round the picked joint turn it about
/// one axis with either tool (ModelViewport.TurnRings.cs), X / Y / Z keep to one of the joint's own axes, Shift goes fine.
/// Shift- or Alt-drag on empty space draws a lasso, a plain drag orbits as before. Grabbing a joint raises
/// <see cref="JointGrabbed"/> (a playing clip pauses there). G / R pick the tool, Ctrl+Z / Ctrl+Y undo and redo, Ctrl+S
/// asks to save, H hides the handles, Esc clears the selection, Space raises <see cref="PlayToggleRequested"/>, a right click (no drag) opens
/// the joint menu.
public partial class ModelViewport
{
    /// Joints moved by hand, applied on top of every pose set (SetPose).
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public JointOffsets JointEdits { get; private set; } = new();
    readonly Dictionary<string, JointOffsets> _unsaved = new(StringComparer.Ordinal);
    string _editsOf = "";

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public JointTool Tool { get => _tool; set { _tool = value; JointsChanged(); } }
    JointTool _tool;

    /// The joint axis a drag keeps to: 0 X, 1 Y, 2 Z; -1 none.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int AxisLock { get => _axis; set { _axis = value is >= 0 and <= 2 ? value : -1; JointsChanged(); } }
    int _axis = -1;

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public JointScope Scope { get => _scope; set { _scope = value; JointsChanged(); } }
    JointScope _scope;

    /// Offer every joint (cloth, hair, face and helper joints too), not only the body's.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllJoints { get => _allJoints; set { _allJoints = value; OfferJoints(); _selected.RemoveWhere(HiddenJoint); JointsChanged(); } }
    bool _allJoints;
    bool[] _offered = [];

    /// The selection, the edits, the tool or the frames they apply to changed (the editor's bar follows).
    public event EventHandler? JointStateChanged;
    /// Ctrl+S in the preview: save the joint edits.
    public event EventHandler? JointSaveRequested;

    void JointsChanged() { Invalidate(); JointStateChanged?.Invoke(this, EventArgs.Empty); }
    void OfferJoints() => _offered = _model != null ? JointNames.Offered(_model, _allJoints) : [];

    /// The frame an edit made now applies to; null: every frame.
    [Browsable(false)]
    public int? EditFrame
    {
        get
        {
            if (JointEditHost != null && ClipState == null) return null;
            var (frame, frameOnly) = ClipState?.Invoke() ?? (null, false);
            return _scope switch { JointScope.EveryFrame => null, JointScope.ThisFrame => frame, _ => frameOnly ? frame : null };
        }
    }

    /// Shows the pose again with the edits as they are now.
    public void RefreshJoints() { if (_lastPose != null) SetPose(_lastPose); JointsChanged(); }

    /// The clip on screen: its frame (null: no clip, the rest pose) and whether a move applies to that frame only
    /// (the user paused it). Null: no clip player.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<(int? Frame, bool FrameOnly)>? ClipState { get; set; }

    /// Takes the all-frames moves as rest joints (the import screen); null: they stay a preview layer.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IJointEditHost? JointEditHost { get; set; }

    /// A joint was grabbed (pressed): a playing clip pauses on this frame.
    public event EventHandler? JointGrabbed;
    /// Space in the preview: play / pause.
    public event EventHandler? PlayToggleRequested;

    /// The selected joints (bone indices).
    [Browsable(false)] public IReadOnlyCollection<int> SelectedJoints => _selected;

    readonly HashSet<int> _selected = [];
    readonly List<PointF> _lasso = [];
    Dictionary<int, JointEdit> _taken = [];
    enum JointDrag { None, Joints, Lasso, Click, Ring }
    JointDrag _jd;
    bool _jointMoved, _lassoAdds;
    Point _downAt;
    Vector3 _anchor;
    int _grabbed;
    DateTime _wheelAt;
    ContextMenuStrip? _jointMenu;

    float PickRadius => 9f * DeviceDpi / 96f;

    /// Tells two characters with one model apart, each with edits of its own (set before the model).
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string EditsFor { get; set; } = "";

    /// Another model is shown: its own unsaved edits come back (the import's preview always starts from the built joints).
    void ForgetJointEdits()
    {
        if (JointEditHost == null && _editsOf.Length > 0)
            if (JointEdits.IsEmpty) _unsaved.Remove(_editsOf); else _unsaved[_editsOf] = JointEdits;
        _editsOf = _model == null ? "" : $"{EditsFor}{_model.Name}|{_model.Bones.Count}";
        JointEdits = JointEditHost == null && _unsaved.TryGetValue(_editsOf, out var kept) ? kept : new JointOffsets { Blend = JointEdits.Blend };
        JointEdits.UseClip("", 0);
        _taken = []; _selected.Clear(); _lasso.Clear(); _jd = JointDrag.None; LetGoOfRing();
        OfferJoints();
        HostTurns();
        JointStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// Another model (the one it is compared with) is shown, not the one the host edits: no edits on it.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HostShowsOther { get; set; }

    /// The layer starts from the turns the host keeps: its rebuilt model has the moves in it, never the turns.
    void HostTurns()
    {
        if (JointEditHost is not { } host || _model == null) return;
        JointEdits.Clear();
        if (!HostShowsOther) foreach (var (name, turn) in host.Turns) if (_model.Bone(name) is var b and >= 0) JointEdits.Turn(b, turn, null);
        _taken = new(JointEdits.AllEdits);
    }

    /// The host's edits changed without a new model (a turn undone or put back): shows them.
    public void HostEditsChanged() { HostTurns(); RefreshJoints(); }

    bool HiddenJoint(int i) => _model is { } m && i < m.Bones.Count && (HiddenBones.Contains(m.Bones[i].Name) || (i < _offered.Length && !_offered[i]));

    PointF?[] JointPoints()
    {
        var pts = new PointF?[_world.Length];
        for (int i = 0; i < pts.Length; i++) pts[i] = ToScreen(_world[i].Translation);
        return pts;
    }

    void JointMouseDown(MouseEventArgs e)
    {
        _jd = JointDrag.None; _jointMoved = false; _downAt = e.Location;
        if (e.Button != MouseButtons.Left || !_skeleton || !_handles || _model == null || _world.Length == 0) return;
        bool add = (ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
        int hit = JointPick.Nearest(JointPoints(), e.Location, PickRadius, HiddenJoint);
        if (!add && GrabRing(e.Location, hit)) return;
        if (hit >= 0)
        {
            if (add && _selected.Contains(hit)) { _selected.Remove(hit); _jd = JointDrag.Click; }
            else
            {
                if (!add && !_selected.Contains(hit)) _selected.Clear();
                _selected.Add(hit);
                _jd = JointDrag.Joints; _anchor = _world[hit].Translation; _grabbed = hit;
            }
            JointGrabbed?.Invoke(this, EventArgs.Empty);
            JointsChanged();
            return;
        }
        if ((ModifierKeys & (Keys.Shift | Keys.Alt)) != 0)
        {
            _jd = JointDrag.Lasso; _lassoAdds = (ModifierKeys & Keys.Shift) != 0;
            _lasso.Clear(); _lasso.Add(e.Location);
        }
    }

    /// True when the move was the editor's (no orbit).
    bool JointMouseMove(MouseEventArgs e, int dx, int dy)
    {
        switch (_jd)
        {
            case JointDrag.Click: return true;
            case JointDrag.Lasso:
                if (_lasso.Count == 0 || Distance(_lasso[^1], e.Location) >= 3) _lasso.Add(e.Location);
                Invalidate();
                return true;
            case JointDrag.Ring:
                float slow = (ModifierKeys & Keys.Shift) != 0 ? 0.2f : 1;
                DragRing(dx * slow, dy * slow);
                return true;
            case JointDrag.Joints:
                if (_model == null || (dx == 0 && dy == 0)) return true;
                float fine = (ModifierKeys & Keys.Shift) != 0 ? 0.2f : 1;
                if (Tool == JointTool.Turn) TurnSelected(dx * fine, dy * fine, (ModifierKeys & Keys.Control) != 0);
                else MoveSelected(dx * fine, dy * fine);
                return true;
        }
        return false;
    }

    (Vector3 Right, Vector3 Up, Vector3 Forward) ViewAxes()
    {
                // the view plane at the grabbed joint's depth: pixels -> world
                var v = Camera.View;
        return (new(v.M11, v.M21, v.M31), new(v.M12, v.M22, v.M32), -new Vector3(v.M13, v.M23, v.M33));
    }

    /// One of a joint's own axes in the world (the shown pose).
    Vector3 JointAxis(int i, int axis)
    {
        var w = _world[i];
        var a = axis switch { 0 => new Vector3(w.M11, w.M12, w.M13), 1 => new Vector3(w.M21, w.M22, w.M23), _ => new Vector3(w.M31, w.M32, w.M33) };
        return a.LengthSquared() > 1e-12f ? Vector3.Normalize(a) : Vector3.UnitX;
    }

    /// One undo step per drag, or per run of wheel notches.
    void BeginJointEdit() { if (!_jointMoved) { JointEdits.Begin(); _jointMoved = true; } }

    void MoveSelected(float dx, float dy)
    {
        var m = _model!;
        // the view plane at the grabbed joint's depth: pixels -> world
        var (right, up, fwd) = ViewAxes();
                float depth = MathF.Max(Vector3.Dot(_anchor - Camera.Eye, fwd), 1e-3f);
                float perPixel = 2f * depth * MathF.Tan(Camera.FovY * 0.5f) / Math.Max(ClientSize.Height, 1);
                var world = (right * dx - up * dy) * perPixel;
        if (_axis >= 0 && _grabbed < _world.Length)
        {
            // along the grabbed joint's axis by how far the mouse went along it on screen
            var a = JointAxis(_grabbed, _axis);
            var flat = new Vector2(Vector3.Dot(a, right), Vector3.Dot(a, up));
            float len = flat.Length();
            world = len < 0.05f ? Vector3.Zero : a * (Vector2.Dot(new Vector2(dx, -dy), flat / len) * perPixel / MathF.Max(len, 0.25f));
        }
                _anchor += world;
        int? key = EditFrame;
        BeginJointEdit();
                foreach (int i in _selected)
                {
                    if (i >= m.Bones.Count || i >= _world.Length || HiddenJoint(i)) continue;
                    int p = m.Bones[i].Parent;
                    JointEdits.Add(i, JointOffsets.ToLocal(p >= 0 ? _world[p] : Matrix4x4.Identity, world), key);
                }
        RefreshJoints();
    }

    /// Turns the selected joints (one below another selected one is carried by it, not turned twice): a drag tumbles them
    /// about the view's axes, or about their locked axis, or with <paramref name="roll"/> about the line of sight.
    void TurnSelected(float dx, float dy, bool roll)
    {
        const float perPixel = 0.5f * MathF.PI / 180;
        var (right, up, fwd) = ViewAxes();
        TurnSelected(i => _axis >= 0 ? Quaternion.CreateFromAxisAngle(JointAxis(i, _axis), (dx - dy) * perPixel)
            : roll ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(fwd), dx * perPixel)
            : Quaternion.CreateFromAxisAngle(Vector3.Normalize(up), dx * perPixel) * Quaternion.CreateFromAxisAngle(Vector3.Normalize(right), dy * perPixel));
    }

    void TurnSelected(Func<int, Quaternion> worldTurn)
    {
        var m = _model!;
        int? key = EditFrame;
        BeginJointEdit();
        foreach (int i in _selected.ToList())
        {
            if (i >= m.Bones.Count || i >= _world.Length || HiddenJoint(i)) continue;
            bool carried = false;
            for (int p = m.Bones[i].Parent, guard = 0; p >= 0 && guard < 999; p = m.Bones[p].Parent, guard++) carried |= _selected.Contains(p);
            if (!carried) JointEdits.Turn(i, JointOffsets.ToLocalTurn(_world[i], worldTurn(i)), key);
        }
        RefreshJoints();
    }

    /// The wheel with the Turn tool and joints selected: twists them along the limb (toward the next joint). False: zoom.
    bool JointWheel(int delta)
    {
        if (!_skeleton || Tool != JointTool.Turn || _selected.Count == 0 || _model is not { } m || (ModifierKeys & Keys.Control) != 0) return false;
        if (_jd != JointDrag.Joints && (DateTime.UtcNow - _wheelAt).TotalSeconds > 0.8) _jointMoved = false;
        _wheelAt = DateTime.UtcNow;
        JointGrabbed?.Invoke(this, EventArgs.Empty);
        float angle = delta / 120f * ((ModifierKeys & Keys.Shift) != 0 ? 1 : 5) * MathF.PI / 180;
        TurnSelected(i =>
        {
            if (_axis >= 0) return Quaternion.CreateFromAxisAngle(JointAxis(i, _axis), angle);
            var along = Vector3.Zero;
            for (int c = 0; c < m.Bones.Count && c < _world.Length; c++)
                if (m.Bones[c].Parent == i && !HiddenJoint(c) && _world[c].Translation - _world[i].Translation is var d && d.LengthSquared() > along.LengthSquared()) along = d;
            return Quaternion.CreateFromAxisAngle(along.LengthSquared() > 1e-8f ? Vector3.Normalize(along) : JointAxis(i, 0), angle);
        });
        HandOverSoon();
        return true;
    }

    /// The host gets the edits half a second after the last one (wheel notches, typed values), as one edit.
    void HandOverSoon()
    {
        if (JointEditHost != null)
        {
            if (_wheelDone == null) { _wheelDone = new System.Windows.Forms.Timer { Interval = 500 }; _wheelDone.Tick += (_, _) => WheelDone(); Disposed += (_, _) => _wheelDone.Dispose(); }
            _wheelDone.Stop(); _wheelDone.Start();
        }
    }

    System.Windows.Forms.Timer? _wheelDone;
    /// A run of wheel notches ended: the host gets it as one edit.
    internal void WheelDone() { if (_wheelDone is not { Enabled: true }) return; _wheelDone.Stop(); _jointMoved = false; HandAllFramesToHost(); }

    void JointMouseUp(MouseEventArgs e)
    {
        var was = _jd; _jd = JointDrag.None;
        if (was == JointDrag.Lasso)
        {
            if (!_lassoAdds) _selected.Clear();
            foreach (int i in JointPick.InLasso(JointPoints(), _lasso, HiddenJoint)) _selected.Add(i);
            _lasso.Clear();
            JointsChanged();
        }
        else if (was == JointDrag.Ring) { LetGoOfRing(); if (_jointMoved) HandAllFramesToHost(); }
        else if (was == JointDrag.Joints && _jointMoved) HandAllFramesToHost();
        else if (was == JointDrag.None && e.Button == MouseButtons.Left && _skeleton && _selected.Count > 0 && Distance(_downAt, e.Location) < 3
                 && (ModifierKeys & (Keys.Control | Keys.Shift)) == 0)
        { _selected.Clear(); JointsChanged(); }   // a click on empty space clears the selection
        else if (was == JointDrag.None && e.Button == MouseButtons.Right && _skeleton && _model != null && Distance(_downAt, e.Location) < 3)
            ShowJointMenu(e.Location);
    }

    /// The all-frames moves of this drag go to the host (the import's rest joints) when there is one.
    void HandAllFramesToHost()
    {
        if (JointEditHost is not { } host) return;
        var delta = new Dictionary<int, JointEdit>();
        foreach (var (i, e) in JointEdits.AllEdits)
        {
            var was = _taken.GetValueOrDefault(i, JointEdit.None);
            var d = new JointEdit(e.Move - was.Move, e.Turn == was.Turn ? Quaternion.Identity : Quaternion.Normalize(Quaternion.Inverse(was.Turn) * e.Turn));
            if (d.Move.LengthSquared() > 1e-12f || d.Turns) delta[i] = d;
        }
        if (delta.Count == 0) return;
        if (host.TakeAllFrames(delta)) _taken = new(JointEdits.AllEdits);
    }

    [Browsable(false)] public bool CanUndoJoints => JointEditHost?.CanUndo == true || JointEdits.CanUndo;
    [Browsable(false)] public bool CanRedoJoints => JointEditHost == null && JointEdits.CanRedo;

    /// Undoes the last joint move (the host's first: the import's rest joints).
    public bool UndoJointEdit()
    {
        WheelDone();
        bool done = JointEditHost?.CanUndo == true ? JointEditHost.Undo() : JointEdits.Undo();
        RefreshJoints();
        return done;
    }

    public bool RedoJointEdit()
    {
        bool done = CanRedoJoints && JointEdits.Redo();
        RefreshJoints();
        return done;
    }

    /// Puts every joint moved by hand back (the preview layer and the host's).
    public bool ResetJointEdits()
    {
        if (JointEditHost is { } host) { bool put = host.Reset(); HostEditsChanged(); return put; }
        bool layer = !JointEdits.IsEmpty;
        JointEdits.Reset();
        RefreshJoints();
        return layer;
    }

    /// Puts the selected joints back.
    public bool ResetSelectedJoints()
    {
        if (JointEditHost is { } host) { bool put = host.Reset(_selected.ToList()); HostEditsChanged(); return put; }
        bool done = JointEdits.ResetJoints(_selected);
        RefreshJoints();
        return done;
    }

    void JointKeyDown(KeyEventArgs e)
    {
        bool plain = e.Modifiers == Keys.None, ctrl = e.Modifiers == Keys.Control;
        if (ctrl && e.KeyCode == Keys.Z) UndoJointEdit();
        else if (ctrl && e.KeyCode == Keys.Y) RedoJointEdit();
        else if (ctrl && e.KeyCode == Keys.S && JointEditHost == null && JointSaveRequested != null) JointSaveRequested(this, EventArgs.Empty);
        else if (plain && e.KeyCode == Keys.Escape && _selected.Count > 0) { _selected.Clear(); JointsChanged(); }
        else if (plain && e.KeyCode == Keys.Space && PlayToggleRequested != null) { PlayToggleRequested(this, EventArgs.Empty); JointsChanged(); }
        else if (plain && _skeleton && e.KeyCode == Keys.G) Tool = JointTool.Move;
        else if (plain && _skeleton && e.KeyCode == Keys.R) Tool = JointTool.Turn;
        else if (plain && _skeleton && e.KeyCode == Keys.H) ShowHandles = !ShowHandles;
        else if (plain && _skeleton && e.KeyCode is Keys.X or Keys.Y or Keys.Z && plain) AxisLock = AxisLock == e.KeyCode - Keys.X ? -1 : e.KeyCode - Keys.X;
        else return;
        e.Handled = true;
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Space or Keys.Escape || base.IsInputKey(keyData);

    void ShowJointMenu(Point at) => JointMenu().Show(this, at);

    internal ContextMenuStrip JointMenu()
    {
        _jointMenu ??= new ContextMenuStrip();
        var menu = _jointMenu;
        menu.Items.Clear();
        menu.Items.Add(new ToolStripMenuItem(EditFrame is int frame ? $"Joint edits apply to frame {frame} only" : "Joint edits apply to every frame") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        if (JointEditHost == null && JointSaveRequested != null) menu.Items.Add(new ToolStripMenuItem("Save joint edits…", null, (_, _) => JointSaveRequested?.Invoke(this, EventArgs.Empty), Keys.Control | Keys.S) { Enabled = !JointEdits.IsEmpty });
        menu.Items.Add(new ToolStripMenuItem("Undo joint edit", null, (_, _) => UndoJointEdit(), Keys.Control | Keys.Z) { Enabled = CanUndoJoints });
        if (JointEditHost == null)
        {
            menu.Items.Add(new ToolStripMenuItem("Redo joint edit", null, (_, _) => RedoJointEdit(), Keys.Control | Keys.Y) { Enabled = CanRedoJoints });
        }
        menu.Items.Add(new ToolStripMenuItem("Put the selected joints back", null, (_, _) => ResetSelectedJoints()) { Enabled = JointEditHost != null ? _selected.Count > 0 : JointEdits.Bones.Overlaps(_selected) });
        menu.Items.Add(new ToolStripMenuItem("Put all joints back", null, (_, _) => ResetJointEdits()) { Enabled = !JointEdits.IsEmpty || JointEditHost?.CanUndo == true });
        menu.Items.Add(new ToolStripMenuItem("Select all joints", null, (_, _) =>
        {
            for (int i = 0; i < _world.Length; i++) if (!HiddenJoint(i)) _selected.Add(i);
            JointsChanged();
        }));
        menu.Items.Add(new ToolStripMenuItem("Clear selection", null, (_, _) => { _selected.Clear(); JointsChanged(); }) { ShortcutKeyDisplayString = "Esc", Enabled = _selected.Count > 0 });
        return menu;
    }

    static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    void DrawLasso(int w, int h)
    {
        var col = new Vector4(1f, 0.85f, 0.25f, 0.9f);
        for (int i = 0; i < _lasso.Count; i++)
        {
            var a = _lasso[i]; var b = _lasso[(i + 1) % _lasso.Count];
            AddVert(new Vector3(a.X, a.Y, 0), col); AddVert(new Vector3(b.X, b.Y, 0), col);
        }
        int n = FlushLines();
        _lineProg!.Use();
        _lineProg.Mat("uViewProj", Matrix4x4.CreateOrthographicOffCenter(0, Math.Max(1, w), Math.Max(1, h), 0, -1, 1));
        _lineProg.Int("uRound", 0);
        GL.Disable(EnableCap.DepthTest);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.DrawArrays(PrimitiveType.Lines, 0, n);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
    }
}
