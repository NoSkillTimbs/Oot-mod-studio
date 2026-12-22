using System.Numerics;

namespace OotModStudio.Preview.Render;

/// Orbit camera around a target point. Y-up, right-handed, distances in model units (metres).
public sealed class OrbitCamera
{
    public Vector3 Target { get; set; } = new(0, 1, 0);
    /// Azimuth around Y in radians (0 = looking at the model's front, i.e. camera on +Z).
    public float Yaw { get; set; }
    /// Elevation in radians, clamped to just under +-90 degrees.
    public float Pitch { get; set; } = 0.15f;
    public float Distance { get; set; } = 4f;
    public float FovY { get; set; } = MathF.PI / 4f;
    /// Radius of the scene (used for adaptive near/far planes).
    public float SceneRadius { get; set; } = 1f;

    Vector3 _with;   // how far it goes along with a travelling character; the view the user made (Target) stays theirs
    Vector3 LooksAt => Target + _with;

    /// Goes along with a character that travels: its hips at rest and now. Moves on the spot (a sway, a crouch) leave
    /// the picture still.
    public void Follow(Vector3 rest, Vector3 now, float height)
    {
        var off = now - rest; var flat = new Vector2(off.X, off.Z);
        if (!float.IsFinite(off.LengthSquared())) { _with = Vector3.Zero; return; }
        float free = height * 0.1f, far = flat.Length();
        flat = far > free ? flat * ((far - free) / far) : Vector2.Zero;
        float up = MathF.CopySign(MathF.Max(0, MathF.Abs(off.Y) - height * 0.1f), off.Y);
        _with = new(flat.X, up, flat.Y);
    }

    public void StayPut() => _with = Vector3.Zero;

    public Vector3 Eye
    {
        get
        {
            float cp = MathF.Cos(Pitch);
            var dir = new Vector3(cp * MathF.Sin(Yaw), MathF.Sin(Pitch), cp * MathF.Cos(Yaw));
            return LooksAt + dir * Distance;
        }
    }

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Eye, LooksAt, Vector3.UnitY);

    public (float Near, float Far) Planes
    {
        get
        {
            float r = MathF.Max(SceneRadius, 1e-3f);
            float far = Distance + r * 4f + 1f;
            float near = MathF.Max(Math.Max(Distance - r * 2f, 0f) * 0.5f, MathF.Max(Distance * 0.002f, r * 0.0005f));
            near = MathF.Min(near, Distance * 0.5f);
            return (MathF.Max(near, 1e-4f), far);
        }
    }

    /// OpenGL-style projection (clip z in [-w, w]) in System.Numerics row-vector convention.
    public Matrix4x4 Projection(float aspect)
    {
        var (n, f) = Planes;
        float t = 1f / MathF.Tan(FovY * 0.5f);
        return new Matrix4x4(
            t / MathF.Max(aspect, 1e-4f), 0, 0, 0,
            0, t, 0, 0,
            0, 0, (f + n) / (n - f), -1,
            0, 0, 2 * f * n / (n - f), 0);
    }

    public void Orbit(float dYaw, float dPitch)
    {
        Yaw += dYaw;
        Pitch = Math.Clamp(Pitch + dPitch, -1.55f, 1.55f);
    }

    /// Pans in the view plane by a fraction of the visible height.
    public void Pan(float dxPixels, float dyPixels, int viewportHeight)
    {
        float worldPerPixel = 2f * Distance * MathF.Tan(FovY * 0.5f) / Math.Max(viewportHeight, 1);
        var v = View;
        var right = new Vector3(v.M11, v.M21, v.M31);
        var up = new Vector3(v.M12, v.M22, v.M32);
        Target += (-right * dxPixels + up * dyPixels) * worldPerPixel;
    }

    /// Zooms toward the target; factor &lt; 1 moves closer.
    public void Zoom(float factor)
    {
        float min = MathF.Max(SceneRadius * 0.01f, 1e-3f);
        float max = MathF.Max(SceneRadius * 50f, 10f);
        Distance = Math.Clamp(Distance * factor, min, max);
    }

    public void Frame(Vector3 min, Vector3 max, float aspect = 1f)
    {
        var center = (min + max) * 0.5f;
        float radius = MathF.Max((max - min).Length() * 0.5f, 1e-3f);
        SceneRadius = radius;
        Target = center;
        float half = FovY * 0.5f;
        float halfH = MathF.Atan(MathF.Tan(half) * MathF.Min(aspect, 1f));
        Distance = radius / MathF.Sin(MathF.Min(half, halfH)) * 1.05f;
    }
}
