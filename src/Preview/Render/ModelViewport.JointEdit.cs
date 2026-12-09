using System.ComponentModel;
using System.Numerics;
using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// Where joint moves made in a preview go when they apply to every frame: the import screen moves the built
/// skeleton's rest joints (ImportSession.MoveJoints) instead of keeping them as a preview layer.
public interface IJointEditHost
{
    /// The all-frames moves made since the last call (bone index -> move in the parent's space, as JointOffsets keeps
    /// them). True: the host keeps them (the viewport shows them until the host's rebuilt model arrives).
    bool TakeAllFrames(IReadOnlyDictionary<int, Vector3> localDeltaByBone);
    bool CanUndo { get; }
    bool Undo();
    bool Reset();
}

/// The skeleton editor (2026-12-08). With the skeleton shown: a left click on a joint selects it (Ctrl / Shift: add
/// or remove), a left drag on a joint moves the selected joints in the view plane, Shift- or Alt-drag on empty space
/// draws a lasso that selects the joints inside (Shift adds), a plain drag orbits as before. Grabbing a joint raises
/// <see cref="JointGrabbed"/> (a playing clip pauses there). A move applies to every frame, or only to the shown frame
/// when <see cref="ClipState"/> says the clip was paused by the user. Ctrl+Z undoes, Esc clears the selection, Space
/// raises <see cref="PlayToggleRequested"/>, a right click (no drag) opens the joint menu.
public partial class ModelViewport
{
    /// Joints moved by hand, applied on top of every pose set (SetPose).
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public JointOffsets JointEdits { get; } = new();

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
    Dictionary<int, Vector3> _taken = [];
    enum JointDrag { None, Joints, Lasso, Click }
    JointDrag _jd;
    bool _jointMoved, _lassoAdds;
    Point _downAt;
    Vector3 _anchor;
    ContextMenuStrip? _jointMenu;

    float PickRadius => 9f * DeviceDpi / 96f;

    void ForgetJointEdits() { JointEdits.Clear(); _taken = []; _selected.Clear(); _lasso.Clear(); _jd = JointDrag.None; }

    bool HiddenJoint(int i) => _model is { } m && i < m.Bones.Count && HiddenBones.Contains(m.Bones[i].Name);

    PointF?[] JointPoints()
    {
        var pts = new PointF?[_world.Length];
        for (int i = 0; i < pts.Length; i++) pts[i] = ToScreen(_world[i].Translation);
        return pts;
    }

    void JointMouseDown(MouseEventArgs e)
    {
        _jd = JointDrag.None; _jointMoved = false; _downAt = e.Location;
        if (e.Button != MouseButtons.Left || !_skeleton || _model == null || _world.Length == 0) return;
        bool add = (ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
        int hit = JointPick.Nearest(JointPoints(), e.Location, PickRadius, HiddenJoint);
        if (hit >= 0)
        {
            if (add && _selected.Contains(hit)) { _selected.Remove(hit); _jd = JointDrag.Click; }
            else
            {
                if (!add && !_selected.Contains(hit)) _selected.Clear();
                _selected.Add(hit);
                _jd = JointDrag.Joints; _anchor = _world[hit].Translation;
            }
            JointGrabbed?.Invoke(this, EventArgs.Empty);
            Invalidate();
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
            case JointDrag.Joints:
                if (_model is not { } m || (dx == 0 && dy == 0)) return true;
                // the view plane at the grabbed joint's depth: pixels -> world
                var v = Camera.View;
                var right = new Vector3(v.M11, v.M21, v.M31); var up = new Vector3(v.M12, v.M22, v.M32); var fwd = -new Vector3(v.M13, v.M23, v.M33);
                float depth = MathF.Max(Vector3.Dot(_anchor - Camera.Eye, fwd), 1e-3f);
                float perPixel = 2f * depth * MathF.Tan(Camera.FovY * 0.5f) / Math.Max(ClientSize.Height, 1);
                var world = (right * dx - up * dy) * perPixel;
                _anchor += world;
                var (frame, frameOnly) = ClipState?.Invoke() ?? (null, false);
                int? key = frameOnly ? frame : null;
                if (!_jointMoved) { JointEdits.Begin(); _jointMoved = true; }
                foreach (int i in _selected)
                {
                    if (i >= m.Bones.Count || i >= _world.Length || HiddenJoint(i)) continue;
                    int p = m.Bones[i].Parent;
                    JointEdits.Add(i, JointOffsets.ToLocal(p >= 0 ? _world[p] : Matrix4x4.Identity, world), key);
                }
                if (_lastPose != null) SetPose(_lastPose);
                Invalidate();
                return true;
        }
        return false;
    }

    void JointMouseUp(MouseEventArgs e)
    {
        var was = _jd; _jd = JointDrag.None;
        if (was == JointDrag.Lasso)
        {
            if (!_lassoAdds) _selected.Clear();
            foreach (int i in JointPick.InLasso(JointPoints(), _lasso, HiddenJoint)) _selected.Add(i);
            _lasso.Clear();
            Invalidate();
        }
        else if (was == JointDrag.Joints && _jointMoved) HandAllFramesToHost();
        else if (was == JointDrag.None && e.Button == MouseButtons.Left && _skeleton && _selected.Count > 0 && Distance(_downAt, e.Location) < 3
                 && (ModifierKeys & (Keys.Control | Keys.Shift)) == 0)
        { _selected.Clear(); Invalidate(); }   // a click on empty space clears the selection
        else if (was == JointDrag.None && e.Button == MouseButtons.Right && _skeleton && _model != null && Distance(_downAt, e.Location) < 3)
            ShowJointMenu(e.Location);
    }

    /// The all-frames moves of this drag go to the host (the import's rest joints) when there is one.
    void HandAllFramesToHost()
    {
        if (JointEditHost is not { } host) return;
        var delta = new Dictionary<int, Vector3>();
        foreach (var (i, v) in JointEdits.AllFrames)
        {
            var d = v - _taken.GetValueOrDefault(i);
            if (d.LengthSquared() > 1e-12f) delta[i] = d;
        }
        if (delta.Count == 0) return;
        if (host.TakeAllFrames(delta)) _taken = new Dictionary<int, Vector3>(JointEdits.AllFrames);
    }

    bool CanUndoJoints => JointEditHost?.CanUndo == true || JointEdits.CanUndo;

    /// Undoes the last joint move (the host's first: the import's rest joints).
    public bool UndoJointEdit()
    {
        bool done = JointEditHost?.CanUndo == true ? JointEditHost.Undo() : JointEdits.Undo();
        if (done && _lastPose != null) SetPose(_lastPose);
        Invalidate();
        return done;
    }

    /// Puts every joint moved by hand back (the preview layer and the host's).
    public bool ResetJointEdits()
    {
        bool layer = !JointEdits.IsEmpty;
        JointEdits.Reset();
        _taken = [];
        bool host = JointEditHost?.Reset() == true;
        if (_lastPose != null) SetPose(_lastPose);
        Invalidate();
        return layer || host;
    }

    void JointKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Z && e.Modifiers == Keys.Control) { UndoJointEdit(); e.Handled = true; }
        else if (e.KeyCode == Keys.Escape && _selected.Count > 0) { _selected.Clear(); Invalidate(); e.Handled = true; }
        else if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None && PlayToggleRequested != null) { PlayToggleRequested(this, EventArgs.Empty); e.Handled = true; }
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Space or Keys.Escape || base.IsInputKey(keyData);

    void ShowJointMenu(Point at)
    {
        _jointMenu ??= new ContextMenuStrip();
        var menu = _jointMenu;
        menu.Items.Clear();
        var (frame, frameOnly) = ClipState?.Invoke() ?? (null, false);
        menu.Items.Add(new ToolStripMenuItem(frameOnly && frame != null ? $"Joint moves apply to frame {frame} only (paused)" : "Joint moves apply to every frame") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Undo joint move", null, (_, _) => UndoJointEdit(), Keys.Control | Keys.Z) { Enabled = CanUndoJoints });
        menu.Items.Add(new ToolStripMenuItem("Reset all joint moves", null, (_, _) => ResetJointEdits()) { Enabled = !JointEdits.IsEmpty || JointEditHost?.CanUndo == true });
        menu.Items.Add(new ToolStripMenuItem("Select all joints", null, (_, _) =>
        {
            for (int i = 0; i < _world.Length; i++) if (!HiddenJoint(i)) _selected.Add(i);
            Invalidate();
        }));
        menu.Items.Add(new ToolStripMenuItem("Clear selection", null, (_, _) => { _selected.Clear(); Invalidate(); }, Keys.Escape) { Enabled = _selected.Count > 0 });
        menu.Show(this, at);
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
