using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Import.Fit;
using OotModStudio.Preview;

namespace OotModStudio.Gameplay;

/// Where the model is in a picture: the camera goes round its middle at Yaw and Pitch (radians), Size is its height as
/// a share of the picture's, and X, Y is where its middle is, in picture heights from the picture's middle (Y down).
public readonly record struct ModelView(float Yaw, float Pitch, float Size, float X, float Y);

/// The model drawn small without a graphics card or lights: which part is at each pixel and its plain colour. It runs on
/// the comparing thread, so the window's own 3D view is never held up. Surfaces are drawn from the sides the game draws them, but the parts whose sides
/// look wrong (<see cref="SeeThrough.Flagged"/>) from both: what the game leaves out there is just what is looked for.
public sealed class ModelDrawing
{
    /// The game's camera angle isn't known; 45 degrees is the preview's. At the distances the game keeps, another one
    /// moves the outline by less than the comparison allows for.
    const float Fov = MathF.PI / 4;

    /// One piece that is judged by itself: a part, on one region of the body.
    public sealed record Unit(int Mesh, string Where);

    readonly PreviewModel _model;
    readonly List<(int A, int B, int C, int Unit, int Bone, DrawnFaces Faces)> _tris = [];
    readonly Vector3[] _colour;            // per triangle, linear
    readonly int[] _start;                 // each mesh's first point
    readonly Vector3[] _points;
    readonly float _height;
    public IReadOnlyList<Unit> Units => _units;
    readonly List<Unit> _units = [];

    /// A drawing: per pixel the unit (-1: background, -2: the model, but nothing that can be judged), its plain colour
    /// (linear), how far it is from the camera, and whether the shield or sword may be in front of it.
    public sealed record Drawn(int Width, int Height, int[] Unit, Vector3[] Colour, float[] Depth, bool[] Covered);

    public ModelDrawing(PreviewModel model, ITextureSource textures)
    {
        _model = model;
        _start = new int[model.Meshes.Count];
        int points = 0;
        var hidden = model.DefaultHidden.ToHashSet(StringComparer.Ordinal);
        var off = new bool[model.Bones.Count];
        for (int i = 0; i < off.Length; i++) off[i] = hidden.Contains(model.Bones[i].Name) || model.Bones[i].Parent is var p and >= 0 && p < i && off[p];
        var at = new Dictionary<(int, string), int>();
        var colours = new List<Vector3>();
        var min = float.MaxValue; var max = float.MinValue;
        var wrongSides = SeeThrough.Flagged(SeeThrough.Measure(model)).Select(f => f.Mesh).ToHashSet();
        var small = new Dictionary<string, Picture?>(StringComparer.Ordinal);
        for (int m = 0; m < model.Meshes.Count; m++)
        {
            var x = model.Meshes[m];
            _start[m] = points;
            points += x.Positions.Length;
            var mat = x.Material >= 0 && x.Material < model.Materials.Count ? model.Materials[x.Material] : null;
            // see-through parts (eye shadow, glass) are lit by what is behind them; a left-out part is one empty triangle
            if (!x.Visible || x.Indices.Length <= 3 || mat == null || mat.Faces == DrawnFaces.None || MaterialLook.TransparencyOf(mat) == Transparency.SeeThrough) continue;
            Picture? picture = null;
            if (mat.ConstantAlbedo == null && mat.Albedo is { } name && !small.TryGetValue(name, out picture)) small[name] = picture = Picture.Of(textures.Get(name));
            var constant = MaterialLook.ConstantColour(mat, picture != null);
            var uv = x.PictureUv ?? x.Uv0;
            float cut = MaterialLook.TransparencyOf(mat) == Transparency.CutOut ? mat.AlphaRef : 0;
            // (cut-out strands let the scene through between them: they are drawn, not judged)
            bool judged = cut == 0 && (constant != null || picture != null) && !ClipFix.IsUnderPart(x.Name);
            for (int i = 0; i + 2 < x.Indices.Length; i += 3)
            {
                int a = (int)x.Indices[i], b = (int)x.Indices[i + 1], c = (int)x.Indices[i + 2];
                int bone = Main(x, a);
                if (bone >= 0 && bone < off.Length && off[bone]) continue;
                var colour = constant ?? Vector3.Zero;
                if (constant == null && picture != null && c < uv.Length && a < uv.Length && b < uv.Length)
                {
                    var texel = picture.At((uv[a] + uv[b] + uv[c]) / 3);
                    if (texel.W < cut * 0.5f) continue;   // (the picture is averaged: half empty is an edge)
                    colour = new(texel.X, texel.Y, texel.Z);
                }
                string where = bone >= 0 ? SeeThrough.Region(model, bone) : "";
                // gloves, boots and what is held change while playing, so hands and feet aren't judged
                int unit = -2;
                if (judged && where.Length > 0 && !where.EndsWith("hand", StringComparison.Ordinal) && !where.EndsWith("foot", StringComparison.Ordinal)
                    && !at.TryGetValue((m, where), out unit)) { at[(m, where)] = unit = _units.Count; _units.Add(new(m, where)); }
                _tris.Add((_start[m] + a, _start[m] + b, _start[m] + c, unit, bone, wrongSides.Contains(m) ? DrawnFaces.Both : mat.Faces));
                colours.Add(colour);
                min = MathF.Min(min, x.Positions[a].Y); max = MathF.Max(max, x.Positions[a].Y);
            }
        }
        _points = new Vector3[points];
        _colour = [.. colours];
        _height = MathF.Max(max - min, 0.1f);
        _usable = new bool[model.Bones.Count];
        Stand([]);
    }

    readonly bool[] _usable;
    Vector3 _middle;
    readonly List<(Vector3 At, float Radius, Vector3? Out)> _gear = [];

    /// Bones that carry what isn't in the model's file: the shield, sheath and sword on the back, and what is held. They
    /// cover what is behind them, so nothing there is called wrong. Right hand and back: half the height of the Hylian shield; left
    /// hand: a hilt (a blade is too thin to change what most of a part looks like).
    static readonly (string Bone, float Radius)[] Gear = [("Weapon_L", 0.15f), ("Weapon_R", 0.3f), ("Pod_A", 0.35f), ("Pod_B", 0.35f)];

    static int Main(PreviewMesh m, int v)
    {
        int best = -1; float most = 0;
        for (int k = v * m.Influences; k < (v + 1) * m.Influences && k < m.Weights.Length; k++)
            if (m.Weights[k] > most) (most, best) = (m.Weights[k], m.Bones[k]);
        return best;
    }

    /// Puts the model in the pose of the game's joints (none: at rest). What hangs on a joint the game has squashed is drawn but not judged.
    public void Stand(Matrix4x4[] joints)
    {
        var world = joints.Length == 0 ? _model.Bones.Select(b => b.BindWorld).ToArray() : LivePose.AtHome(_model, joints);
        var skin = world.Select((w, i) => _model.Bones[i].InverseBind * w).ToArray();
        for (int i = 0; i < _usable.Length; i++) _usable[i] = joints.Length == 0 || i < joints.Length && joints[i].M44 == 1;
        Parallel.For(0, _model.Meshes.Count, new ParallelOptions { MaxDegreeOfParallelism = 1 }, m =>
        {
            var x = _model.Meshes[m];
            for (int v = 0; v < x.Positions.Length; v++)
            {
                var p = Vector3.Zero; float sum = 0;
                for (int k = v * x.Influences; k < (v + 1) * x.Influences && k < x.Weights.Length; k++)
                    if (x.Weights[k] > 0 && x.Bones[k] >= 0 && x.Bones[k] < skin.Length) { p += Vector3.Transform(x.Positions[v], skin[x.Bones[k]]) * x.Weights[k]; sum += x.Weights[k]; }
                _points[_start[m] + v] = sum > 0 ? p / sum : x.Positions[v];
            }
        });
        // the middle of what is drawn: a crouch or a stretched arm moves it, the search follows
        var low = new Vector3(float.MaxValue); var high = new Vector3(float.MinValue);
        foreach (var t in _tris) { low = Vector3.Min(low, _points[t.A]); high = Vector3.Max(high, _points[t.A]); }
        _middle = _tris.Count > 0 ? (low + high) / 2 : Vector3.Zero;
        _gear.Clear();
        foreach (var (bone, radius) in Gear) if (_model.Bone(bone) is var g and >= 0)
        {
            // what is on the back is flat against it: it faces the way the bone lies from the spine
            var at = world[g].Translation;
            Vector3? flat = null;
            if (bone.StartsWith("Pod", StringComparison.Ordinal) && _model.Bone("Spine_2") is var from and >= 0 && _model.Bone("Neck") is var to and >= 0)
            {
                Vector3 a = world[from].Translation, along = Vector3.Normalize(world[to].Translation - a), away = at - a - along * Vector3.Dot(at - a, along);
                if (away.Length() > 0.02f) flat = Vector3.Normalize(away);
            }
            _gear.Add((at, radius, flat));
        }
    }

    /// Draws the model as <paramref name="view"/> has it. <paramref name="without"/>: units left out, to see what is behind them.
    public Drawn Draw(ModelView view, int width, int height, IReadOnlyCollection<int>? without = null)
    {
        var unit = new int[width * height]; var colour = new Vector3[width * height]; var depth = new float[width * height];
        Array.Fill(unit, -1); Array.Fill(depth, float.MaxValue);
        float half = MathF.Tan(Fov / 2), away = _height / (2 * half * MathF.Max(view.Size, 0.02f));
        float cp = MathF.Cos(view.Pitch), sp = MathF.Sin(view.Pitch), cy = MathF.Cos(view.Yaw), sy = MathF.Sin(view.Yaw);
        Vector3 back = new(cp * sy, sp, cp * cy), right = new(cy, 0, -sy), up = Vector3.Cross(back, right);
        float focal = height / (2 * half), midX = width / 2f + view.X * height, midY = height / 2f + view.Y * height;
        Vector3 On(Vector3 p)
        {
            p -= _middle;
            float z = away - Vector3.Dot(p, back);
            return z < 0.05f ? new(0, 0, -1) : new(midX + Vector3.Dot(p, right) * focal / z, midY - Vector3.Dot(p, up) * focal / z, z);
        }
        var on = _projected ??= new Vector3[_points.Length];
        for (int i = 0; i < on.Length; i++) on[i] = On(_points[i]);
        for (int t = 0; t < _tris.Count; t++)
        {
            var (ia, ib, ic, u, bone, faces) = _tris[t];
            if (without != null && without.Contains(u)) continue;
            Vector3 a = on[ia], b = on[ib], c = on[ic];
            if (a.Z < 0 || b.Z < 0 || c.Z < 0) continue;
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            // (Y runs down here: counter-clockwise, the front, has a negative area)
            if (MathF.Abs(area) < 1e-6f || faces == DrawnFaces.Front && area > 0 || faces == DrawnFaces.Back && area < 0) continue;
            int x0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 0.5f)), x1 = Math.Min(width - 1, (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) - 0.5f));
            int y0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f)), y1 = Math.Min(height - 1, (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - 0.5f));
            int shown = bone >= 0 && bone < _usable.Length && !_usable[bone] ? -2 : u;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float wa = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area, wb = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area, wc = 1 - wa - wb;
                    if (wa < 0 || wb < 0 || wc < 0) continue;
                    float z = wa * a.Z + wb * b.Z + wc * c.Z;
                    int i = y * width + x;
                    if (z < depth[i]) (depth[i], unit[i], colour[i]) = (z, shown, _colour[t]);
                }
        }
        var covered = new bool[unit.Length];
        foreach (var (where, radius, flat) in _gear)
        {
            var g = On(where);
            if (g.Z < 0) continue;
            float r = radius * focal / g.Z;
            var centre = where - _middle - back * away;   // from the camera
            for (int y = Math.Max(0, (int)(g.Y - r)); y <= Math.Min(height - 1, (int)(g.Y + r)); y++)
                for (int x = Math.Max(0, (int)(g.X - r)); x <= Math.Min(width - 1, (int)(g.X + r)); x++)
                {
                    int i = y * width + x;
                    if (covered[i] || (x - g.X) * (x - g.X) + (y - g.Y) * (y - g.Y) > r * r) continue;
                    if (flat is not { } n) { covered[i] = depth[i] > g.Z - radius * 0.25f; continue; }
                    // a disc a hand thick: its two faces, and its rim between them
                    var ray = right * ((x + 0.5f - midX) / focal) - up * ((y + 0.5f - midY) / focal) - back;
                    float slant = Vector3.Dot(ray, n), near = float.MaxValue, far = float.MinValue;
                    foreach (float side in (ReadOnlySpan<float>)[-0.06f, 0.12f])
                        if (MathF.Abs(slant) > 1e-3f) { float z = (Vector3.Dot(centre, n) + side) / slant; (near, far) = (MathF.Min(near, z), MathF.Max(far, z)); }
                    // where the ray is within the disc's round, front to back
                    float a = ray.LengthSquared(), b = Vector3.Dot(ray, centre), root = b * b - a * (centre.LengthSquared() - radius * radius);
                    if (root <= 0 || near > far) continue;
                    root = MathF.Sqrt(root);
                    (near, far) = (MathF.Max(near, (b - root) / a), MathF.Min(far, (b + root) / a));
                    covered[i] = near <= far && depth[i] > near;
                }
        }
        return new(width, height, unit, colour, depth, covered);
    }
    Vector3[]? _projected;

    /// A texture averaged down to at most 64 pixels a side, in linear light.
    sealed class Picture
    {
        int _w, _h;
        Vector4[] _px = [];

        public static Picture? Of(DecodedTexture? t)
        {
            if (t == null || t.Width < 1 || t.Height < 1 || t.Rgba.Length < t.Width * t.Height * 4) return null;
            int w = Math.Min(64, t.Width), h = Math.Min(64, t.Height);
            var p = new Picture { _w = w, _h = h, _px = new Vector4[w * h] };
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * t.Width / w, x1 = Math.Max(x0 + 1, (x + 1) * t.Width / w), y0 = y * t.Height / h, y1 = Math.Max(y0 + 1, (y + 1) * t.Height / h);
                    var sum = Vector4.Zero; int n = 0;
                    for (int v = y0; v < y1; v += Math.Max(1, (y1 - y0) / 4))
                        for (int u = x0; u < x1; u += Math.Max(1, (x1 - x0) / 4), n++)
                        {
                            int i = (v * t.Width + u) * 4;
                            sum += t.Srgb ? new(Light.Linear(t.Rgba[i]), Light.Linear(t.Rgba[i + 1]), Light.Linear(t.Rgba[i + 2]), t.Rgba[i + 3] / 255f) : new Vector4(t.Rgba[i], t.Rgba[i + 1], t.Rgba[i + 2], t.Rgba[i + 3]) / 255f;
                        }
                    p._px[y * w + x] = sum / n;
                }
            return p;
        }

        public Vector4 At(Vector2 uv)
        {
            int x = Math.Min(_w - 1, (int)((uv.X - MathF.Floor(uv.X)) * _w)), y = Math.Min(_h - 1, (int)((uv.Y - MathF.Floor(uv.Y)) * _h));
            return x < 0 || y < 0 ? default : _px[y * _w + x];   // (a UV that isn't a number)
        }
    }
}

/// Stored colour bytes to amounts of light.
static class Light
{
    static readonly float[] Table = [.. Enumerable.Range(0, 256).Select(i => i / 255f).Select(c => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f))];
    public static float Linear(byte b) => Table[b];
}
