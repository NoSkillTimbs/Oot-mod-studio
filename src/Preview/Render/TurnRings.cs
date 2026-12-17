using System.Numerics;

namespace OotModStudio.Preview.Render;

/// The three rotation circles round a joint: red X, green Y, blue Z, each round one of the joint's own axes. The same size
/// on screen whatever the zoom. The geometry only; <see cref="ModelViewport"/> draws them and turns the joints.
public sealed class TurnRings
{
    public const int Steps = 64;
    public static readonly Vector4[] Colours = [new(0.95f, 0.25f, 0.25f, 1), new(0.35f, 0.85f, 0.3f, 1), new(0.3f, 0.55f, 1f, 1)];

    public Vector3 Centre { get; }
    public float Radius { get; }
    readonly Vector3[] _axis, _u, _v;

    public TurnRings(Vector3 centre, float radius, Vector3 x, Vector3 y, Vector3 z)
    {
        Centre = centre; Radius = radius;
        _axis = [x, y, z]; _u = new Vector3[3]; _v = new Vector3[3];
        for (int k = 0; k < 3; k++)
        {
            var a = _axis[k];
            _u[k] = Vector3.Normalize(Vector3.Cross(a, MathF.Abs(a.X) < 0.8f ? Vector3.UnitX : Vector3.UnitY));
            _v[k] = Vector3.Cross(a, _u[k]);   // so a greater angle is a right-handed turn about the axis
        }
    }

    public Vector3 Axis(int ring) => _axis[ring];
    public Vector3 At(int ring, float angle) => Centre + (_u[ring] * MathF.Cos(angle) + _v[ring] * MathF.Sin(angle)) * Radius;

    /// The circle under the mouse within <paramref name="reach"/> pixels, and where on it; -1: none. The half nearer the
    /// eye wins where two lie equally close.
    public (int Ring, float Angle, float Distance) Hit(PointF at, float reach, Func<Vector3, PointF?> screen, Vector3 eye)
    {
        (int Ring, float Angle, float Distance) best = (-1, 0, reach);
        float bestScore = float.MaxValue;
        for (int k = 0; k < 3; k++)
        {
            var was = screen(At(k, 0));
            for (int i = 1; i <= Steps; i++)
            {
                float a1 = MathF.Tau * i / Steps, a0 = MathF.Tau * (i - 1) / Steps;
                var now = screen(At(k, a1));
                if (was is { } p && now is { } q)
                {
                    float dx = q.X - p.X, dy = q.Y - p.Y, len = dx * dx + dy * dy;
                    float t = len < 1e-6f ? 0 : Math.Clamp(((at.X - p.X) * dx + (at.Y - p.Y) * dy) / len, 0, 1);
                    float ex = p.X + t * dx - at.X, ey = p.Y + t * dy - at.Y, d = MathF.Sqrt(ex * ex + ey * ey);
                    float angle = a0 + (a1 - a0) * t, score = d + (Front(k, angle, eye) ? 0 : 2);
                    if (d <= reach && score < bestScore) { bestScore = score; best = (k, angle, d); }
                }
                was = now;
            }
        }
        return best;
    }

    /// Whether a point of a circle is on the side nearer the eye (the far half is drawn faint).
    public bool Front(int ring, float angle, Vector3 eye) => Vector3.Dot(At(ring, angle) - Centre, eye - Centre) >= 0;

    /// How far a mouse move turns a circle held at <paramref name="angle"/> (radians): the held point follows the mouse
    /// along the circle. Seen edge-on, where a circle's point would race away, the turn is held to a steady pace.
    public float Drag(int ring, float angle, float dx, float dy, Func<Vector3, PointF?> screen)
    {
        const float step = 0.01f;
        if (screen(At(ring, angle - step)) is not { } a || screen(At(ring, angle + step)) is not { } b || screen(Centre) is not { } c) return 0;
        var t = new Vector2(b.X - a.X, b.Y - a.Y) / (2 * step);   // pixels per radian, along the circle
        float len = t.Length();
        float full = 1;
        for (int i = 0; i < 8; i++) if (screen(At(ring, MathF.PI * i / 4)) is { } p) full = MathF.Max(full, MathF.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y)));
        if (len < 1e-3f) return 0;
        return Vector2.Dot(new Vector2(dx, dy), t / len) / MathF.Max(len, full * 0.25f);
    }
}
