using System.Numerics;
using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// The rotation circles of the skeleton editor: round the joint picked last, with either tool. Dragging one turns the
/// selected joints about that axis (Shift: fine). A joint's dot under the mouse still wins when it is nearer.
public partial class ModelViewport
{
    int _ring = -1, _ringHot = -1;   // the circle held, and the one under the mouse
    float _ringAngle, _ringTurned;
    TurnRings? _held;                // as it was when it was grabbed: it doesn't swing away under the mouse

    /// The joint the circles are round: the one clicked last, while it is selected.
    internal int RingJoint => _selected.Contains(_grabbed) ? _grabbed : _selected.Count > 0 ? _selected.Min() : -1;

    internal TurnRings? Rings()
    {
        if (_held != null) return _held;
        if (!_skeleton || !_handles || _model == null || RingJoint is var j && (j < 0 || j >= _world.Length) || HiddenJoint(j)) return null;
        var at = _world[j].Translation;
        var (_, _, fwd) = ViewAxes();
        float depth = Vector3.Dot(at - Camera.Eye, fwd);
        if (depth < 1e-3f) return null;
        float perPixel = 2f * depth * MathF.Tan(Camera.FovY * 0.5f) / Math.Max(ClientSize.Height, 1);
        float pixels = Math.Min(64f * DeviceDpi / 96f, Math.Min(ClientSize.Width, ClientSize.Height) * 0.3f);
        return new TurnRings(at, perPixel * pixels, JointAxis(j, 0), JointAxis(j, 1), JointAxis(j, 2));
    }

    (int Ring, float Angle, float Distance) RingAt(Point at) =>
        Rings() is { } r ? r.Hit(at, 7f * DeviceDpi / 96f, ToScreen, Camera.Eye) : (-1, 0, 0);

    /// Grabs the circle under the mouse, unless a joint's dot (<paramref name="joint"/>) is nearer.
    bool GrabRing(Point at, int joint)
    {
        var hit = RingAt(at);
        if (hit.Ring < 0) return false;
        if (joint >= 0 && ToScreen(_world[joint].Translation) is { } p && Distance(p, at) <= hit.Distance) return false;
        _held = Rings();
        (_ring, _ringAngle, _ringTurned) = (hit.Ring, hit.Angle, 0);
        _jd = JointDrag.Ring;
        JointGrabbed?.Invoke(this, EventArgs.Empty);
        JointsChanged();
        return true;
    }

    void DragRing(float dx, float dy)
    {
        if (_held is not { } r || _ring < 0) return;
        int axis = _ring;
        float angle = r.Drag(axis, _ringAngle + _ringTurned, dx, dy, ToScreen);
        if (angle == 0) return;
        _ringTurned += angle;
        TurnSelected(i => Quaternion.CreateFromAxisAngle(JointAxis(i, axis), angle));
    }

    void LetGoOfRing() { _ring = -1; _held = null; Invalidate(); }

    /// No button is down: the circle under the mouse lights up.
    void HoverRing(Point at)
    {
        int hot = -1;
        if (_skeleton && _handles && _selected.Count > 0 && RingAt(at) is { Ring: >= 0 } hit)
        {
            int joint = JointPick.Nearest(JointPoints(), at, PickRadius, HiddenJoint);
            if (joint < 0 || ToScreen(_world[joint].Translation) is not { } p || Distance(p, at) > hit.Distance) hot = hit.Ring;
        }
        if (hot == _ringHot) return;
        _ringHot = hot;
        Cursor = hot >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    void DrawRings(int w, int h)
    {
        if (Rings() is not { } r) return;
        float sx = w / (float)Math.Max(1, ClientSize.Width), sy = h / (float)Math.Max(1, ClientSize.Height);   // a picture may be of another size
        PointF? On(Vector3 p) => ToScreen(p) is { } s ? new PointF(s.X * sx, s.Y * sy) : null;
        // a line as two triangles, so it is as thick as asked on every graphics driver
        void Line(PointF? a, PointF? b, float thick, Vector4 c)
        {
            if (a is not { } p || b is not { } q) return;
            var d = new Vector2(q.X - p.X, q.Y - p.Y);
            if (d.LengthSquared() < 1e-8f) return;
            d = Vector2.Normalize(d) * thick / 2;
            Vector3 P(PointF f, float s, float e) => new(f.X - d.Y * s + d.X * e * 0.5f, f.Y + d.X * s + d.Y * e * 0.5f, 0);
            AddVert(P(p, 1, -1), c); AddVert(P(p, -1, -1), c); AddVert(P(q, 1, 1), c);
            AddVert(P(q, 1, 1), c); AddVert(P(p, -1, -1), c); AddVert(P(q, -1, 1), c);
        }
        float u = DeviceDpi / 96f * sy;
        foreach (bool front in new[] { false, true })
            for (int k = 0; k < 3; k++)
            {
                bool lit = _ring >= 0 ? k == _ring : k == _ringHot;
                var c = lit ? new Vector4(1f, 0.9f, 0.3f, 1) : TurnRings.Colours[k];
                if (_ring >= 0 && !lit) c.W = 0.35f;
                if (!front) c.W *= 0.3f;
                for (int i = 0; i < TurnRings.Steps; i++)
                {
                    float a = MathF.Tau * i / TurnRings.Steps, b = MathF.Tau * (i + 1) / TurnRings.Steps;
                    if (r.Front(k, (a + b) / 2, Camera.Eye) == front) Line(On(r.At(k, a)), On(r.At(k, b)), (lit ? 3.5f : 2.2f) * u, c);
                }
            }
        if (_ring >= 0)
        {
            // how far it has been turned: from where it was grabbed to where it is now
            var c = new Vector4(1f, 0.9f, 0.3f, 0.8f);
            Line(On(r.Centre), On(r.At(_ring, _ringAngle)), 1.2f * u, c with { W = 0.45f });
            Line(On(r.Centre), On(r.At(_ring, _ringAngle + _ringTurned)), 1.8f * u, c);
        }
        int n = FlushLines();
        _lineProg!.Use();
        _lineProg.Mat("uViewProj", Matrix4x4.CreateOrthographicOffCenter(0, Math.Max(1, w), Math.Max(1, h), 0, -1, 1));
        _lineProg.Int("uRound", 0);
        bool cull = GL.IsEnabled(EnableCap.CullFace);
        GL.Disable(EnableCap.CullFace); GL.Disable(EnableCap.DepthTest);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        GL.DrawArrays(PrimitiveType.Triangles, 0, n);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        if (cull) GL.Enable(EnableCap.CullFace);
    }
}
