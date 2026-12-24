using System.Numerics;

namespace OotModStudio.Preview.Animation;

/// The game's helper bones (Phive HelperBoneParam) driven on a pose, as the game does after the clip is applied:
/// every DriverParams entry measures its bone's rotation against its base bone (relative to the entry's BaseRotate,
/// the rest relation), split into a twist about the entry's AimAxis (Roll) and a swing of the aim about the UpAxis
/// (BendH) and about Aim x Up (BendV); every DrivenParams entry then puts its bone at BaseTranslate (+ its Translate
/// channels) in its base bone's frame, turned BaseRotate * BendH * BendV * Roll, each channel either a static value or
/// the sum of its curves (Hermit2DSplit: points x, y, in-slope, out-slope; held flat outside the points) of driver
/// values. Driver attributes are hashed names in the file; the three rotation ones are told apart by how the game's
/// player document uses them (the wrist twist helpers read the twist, the elbow helper reads the elbow's bend, the
/// cuff helper Ph_Kote turns BendH from one and BendV from the other), see <see cref="Attributes"/>. Translation
/// attributes (legs, belt) are not known and leave those channels at rest.
/// What the clips do to these bones is overwritten, as in game (their tracks hold rest values).
public sealed class HelperBones
{
    public enum Attr { Unknown, Roll, BendH, BendV }

    /// Driver attribute hashes seen in the player's HelperBoneParam and what they measure.
    public static readonly Dictionary<uint, Attr> Attributes = new()
    {
        [1843776221] = Attr.Roll,   // Ph_Wrist_Assist_A/B, Ph_Arm_1_Assist: twist of Wrist / Arm_1 about the bone
        [1920147722] = Attr.BendH,  // Ph_Kote BendH: the hand's side-to-side bend at the wrist
        [652179061] = Attr.BendV,   // Ph_Elbow: the elbow's flex; Ph_Kote BendV
    };

    sealed record Driver(int Bone, int Base, Quaternion BaseRotate, Vector3 Aim, Vector3 Up);
    sealed record Curve(float[] X, float[] Y, float[] In, float[] Out)
    {
        public float At(float x)
        {
            int n = X.Length;
            if (n == 0) return 0;
            if (x <= X[0]) return Y[0];
            if (x >= X[n - 1]) return Y[n - 1];
            int i = 0; while (i + 1 < n && x > X[i + 1]) i++;
            float h = X[i + 1] - X[i]; if (h <= 1e-9f) return Y[i + 1];
            float t = (x - X[i]) / h, t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * Y[i] + (t3 - 2 * t2 + t) * h * Out[i] + (-2 * t3 + 3 * t2) * Y[i + 1] + (t3 - t2) * h * In[i + 1];
        }
    }
    sealed record Channel(float Static, List<(int Driver, Attr Attr, Curve Curve)> In)
    {
        public bool Driven => In.Count > 0;
    }
    sealed record Driven(int Bone, int Base, Quaternion BaseRotate, Vector3 BaseTranslate, Vector3 Aim, Vector3 Up, Channel[] Ch);
    // channel order: BendH, BendV, Roll, ScaleX, ScaleY, ScaleZ, TranslateX, TranslateY, TranslateZ
    static readonly string[] ChannelNames = ["BendH", "BendV", "Roll", "ScaleX", "ScaleY", "ScaleZ", "TranslateX", "TranslateY", "TranslateZ"];

    readonly PreviewModel _model;
    readonly List<Driver?> _drivers = [];
    readonly List<Driven> _driven = [];

    /// The bones this drives on the model (their names).
    public IReadOnlyList<string> DrivenBones => _driven.Select(d => _model.Bones[d.Bone].Name).ToList();

    bool Knows(Driven d) => d.Ch.All(c => c.In.All(i => i.Attr != Attr.Unknown && i.Driver >= 0 && i.Driver < _drivers.Count && _drivers[i.Driver] != null));

    /// Every input of the bones it drives is one this knows, and they are on the model.
    public bool Understood => _driven.All(Knows);

    /// The bones it drives whose every input is one this knows (the others would stand at rest in some channels).
    public IEnumerable<string> Known => _driven.Where(Knows).Select(d => _model.Bones[d.Bone].Name);

    /// It leaves the model's bind pose as it is. A rule made for a body of other proportions doesn't.
    public bool HoldsBind()
    {
        var bind = Pose.Bind(_model); var ruled = Pose.Bind(_model);
        Apply(ruled);
        Matrix4x4[] a = _model.World(bind), b = _model.World(ruled);
        for (int i = 0; i < a.Length; i++)
            if (Vector3.Distance(a[i].Translation, b[i].Translation) > 0.001f || MathF.Abs(Quaternion.Dot(Rot(a[i]), Rot(b[i]))) < 0.9998f) return false;   // 1 mm, 2 degrees
        return true;
    }

    /// A bone the game puts back where its parent is before the rule runs, whatever the model or the clip does with it
    /// (null: none).
    public string? PutBack { get; init; }

    HelperBones(PreviewModel model) { _model = model; }

    /// The helper bones of <paramref name="doc"/> (a merged HelperBoneParam document) that exist on
    /// <paramref name="model"/>; <paramref name="only"/> keeps the driven bones it accepts (null: all).
    public static HelperBones? From(Dictionary<string, object?> doc, PreviewModel model, Func<string, bool>? only = null, string? putBack = null)
    {
        if (doc.GetValueOrDefault("BoneNames") is not List<object?> names) return null;
        int B(object? id) { int i = Int(id); return i >= 0 && i < names.Count && names[i] is string s ? model.Bone(s) : -1; }
        var h = new HelperBones(model) { PutBack = putBack };
        foreach (var e in (doc.GetValueOrDefault("DriverParams") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
        {
            int bone = B(e.GetValueOrDefault("BoneNameId")), bas = B(e.GetValueOrDefault("BaseBoneNameId"));
            h._drivers.Add(bone < 0 || bas < 0 ? null : new Driver(bone, bas, Q(e.GetValueOrDefault("BaseRotate")), Axis(e.GetValueOrDefault("AimAxis"), Vector3.UnitX), Axis(e.GetValueOrDefault("UpAxis"), Vector3.UnitY)));
        }
        foreach (var e in (doc.GetValueOrDefault("DrivenParams") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
        {
            int bone = B(e.GetValueOrDefault("BoneNameId")), bas = B(e.GetValueOrDefault("BaseBoneNameId"));
            if (bone < 0 || bas < 0) continue;
            if (only != null && !only(model.Bones[bone].Name)) continue;
            var ch = new Channel[ChannelNames.Length];
            for (int c = 0; c < ch.Length; c++)
            {
                var v = e.GetValueOrDefault(ChannelNames[c]) as Dictionary<string, object?>;
                float st = c is >= 3 and <= 5 ? 1 : 0;
                var list = new List<(int, Attr, Curve)>();
                if (v?.GetValueOrDefault("StaticValue") is { } sv) st = F(sv);
                foreach (var ic in (v?.GetValueOrDefault("InConnections") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
                {
                    var dc = ic.GetValueOrDefault("DrivenCurve") as Dictionary<string, object?>;
                    var data = (dc?.GetValueOrDefault("Data") as List<object?> ?? []).Select(F).ToArray();
                    int n = data.Length / 4;
                    var cv = new Curve(new float[n], new float[n], new float[n], new float[n]);
                    for (int k = 0; k < n; k++) { cv.X[k] = data[k * 4]; cv.Y[k] = data[k * 4 + 1]; cv.In[k] = data[k * 4 + 2]; cv.Out[k] = data[k * 4 + 3]; }
                    uint hash = (uint)Convert.ToInt64(ic.GetValueOrDefault("DriverAttribute") ?? 0L);
                    list.Add((Int(ic.GetValueOrDefault("DriverParamId")), Attributes.GetValueOrDefault(hash), cv));
                }
                ch[c] = new Channel(st, list);
            }
            h._driven.Add(new Driven(bone, bas, Q(e.GetValueOrDefault("BaseRotate")), V(e.GetValueOrDefault("BaseTranslate")), Axis(e.GetValueOrDefault("AimAxis"), Vector3.UnitX), Axis(e.GetValueOrDefault("UpAxis"), Vector3.UnitY), ch));
        }
        return h._driven.Count == 0 ? null : h;
    }

    /// The same for the bones <paramref name="wanted"/> only, and the driven bones those are turned by (a strap by a skirt's panel).
    public static HelperBones? For(Dictionary<string, object?> doc, PreviewModel model, IEnumerable<string> wanted)
    {
        var all = From(doc, model); if (all == null) return null;
        var keep = wanted.ToHashSet(StringComparer.Ordinal);
        string Name(int b) => model.Bones[b].Name;
        for (bool more = true; more;)
        {
            more = false;
            foreach (var d in all._driven.Where(d => keep.Contains(Name(d.Bone))))
                foreach (var by in d.Ch.SelectMany(c => c.In).Select(i => i.Driver >= 0 && i.Driver < all._drivers.Count ? all._drivers[i.Driver] : null).OfType<Driver>())
                    more |= keep.Add(Name(by.Bone)) | keep.Add(Name(by.Base));
        }
        return From(doc, model, keep.Contains);
    }

    /// The twist (about <paramref name="aim"/>) and the aim's swing about <paramref name="up"/> (H) and about
    /// aim x up (V) of a rotation, radians in (-pi, pi].
    public static (float Roll, float BendH, float BendV) Measure(Quaternion q, Vector3 aim, Vector3 up)
    {
        q = Quaternion.Normalize(q);
        var side = Vector3.Normalize(Vector3.Cross(aim, up));
        float proj = q.X * aim.X + q.Y * aim.Y + q.Z * aim.Z;
        float roll = 2 * MathF.Atan2(proj, q.W);
        if (roll > MathF.PI) roll -= 2 * MathF.PI; else if (roll <= -MathF.PI) roll += 2 * MathF.PI;
        var a = Vector3.Transform(aim, q);
        float h = MathF.Atan2(-Vector3.Dot(a, side), Vector3.Dot(a, aim));
        float v = MathF.Atan2(Vector3.Dot(a, up), Vector3.Dot(a, aim));
        return (roll, h, v);
    }

    /// Drives the helper bones on <paramref name="pose"/> (local transforms of the model's bones), in place.
    public void Apply(Pose pose)
    {
        if (PutBack != null && _model.Bone(PutBack) is >= 0 and var back) pose.Translation[back] = Vector3.Zero;
        // two passes: a driver that is itself a driven helper sees its new place on the second
        for (int pass = 0; pass < 2; pass++)
        {
            var world = _model.World(pose);
            var vals = new (float Roll, float H, float V)[_drivers.Count];
            for (int k = 0; k < _drivers.Count; k++)
            {
                var d = _drivers[k]; if (d == null) continue;
                var rel = Quaternion.Inverse(Rot(world[d.Base])) * Rot(world[d.Bone]);
                rel = Quaternion.Normalize(Quaternion.Inverse(d.BaseRotate) * rel);
                vals[k] = Measure(rel, d.Aim, d.Up);
            }
            foreach (var e in _driven)
            {
                float Val(Channel c, float rest)
                {
                    if (!c.Driven) return c.Static;
                    float s = 0; bool any = false;
                    foreach (var (di, at, cv) in c.In)
                    {
                        if (di < 0 || di >= vals.Length || _drivers[di] == null || at == Attr.Unknown) continue;
                        float x = at switch { Attr.Roll => vals[di].Roll, Attr.BendH => vals[di].H, _ => vals[di].V };
                        s += cv.At(x); any = true;
                    }
                    return any ? s : rest;
                }
                var c = e.Ch;
                float bh = Val(c[0], 0), bv = Val(c[1], 0), roll = Val(c[2], 0);
                var side = Vector3.Normalize(Vector3.Cross(e.Aim, e.Up));
                var r = e.BaseRotate * Quaternion.CreateFromAxisAngle(e.Up, bh) * Quaternion.CreateFromAxisAngle(side, bv) * Quaternion.CreateFromAxisAngle(e.Aim, roll);
                var t = e.BaseTranslate + new Vector3(Val(c[6], 0), Val(c[7], 0), Val(c[8], 0));
                var s3 = new Vector3(Val(c[3], 1), Val(c[4], 1), Val(c[5], 1));
                var local = PreviewModel.Local(s3, Quaternion.Normalize(r), t);   // in the base bone's frame
                int parent = _model.Bones[e.Bone].Parent;
                if (parent == e.Base) { pose.Rotation[e.Bone] = Quaternion.Normalize(r); pose.Translation[e.Bone] = t; pose.Scale[e.Bone] = s3; }
                else
                {
                    var w = local * world[e.Base];
                    var pw = parent >= 0 ? world[parent] : Matrix4x4.Identity;
                    if (!Matrix4x4.Invert(pw, out var ipw)) continue;
                    if (!Matrix4x4.Decompose(w * ipw, out var sc, out var rq, out var tr)) continue;
                    pose.Rotation[e.Bone] = rq; pose.Translation[e.Bone] = tr; pose.Scale[e.Bone] = sc;
                }
                // keep this pass's world current for the bone and its children
                world = _model.World(pose);
            }
        }
    }

    static Quaternion Rot(Matrix4x4 m)
    {
        Matrix4x4.Decompose(m, out _, out var r, out _);
        return Quaternion.Normalize(r);
    }

    static int Int(object? o) => o switch { int i => i, uint u => (int)u, long l => (int)l, ulong ul => (int)ul, short s => s, ushort us => us, byte b => b, _ => -1 };
    static float F(object? o) => o switch { float x => x, double x => (float)x, int x => x, long x => x, uint x => x, _ => 0 };
    static Quaternion Q(object? o) => o is List<object?> l && l.Count == 4 ? Quaternion.Normalize(new Quaternion(F(l[0]), F(l[1]), F(l[2]), F(l[3]))) : Quaternion.Identity;
    static Vector3 V(object? o) => o is Dictionary<string, object?> v ? new Vector3(F(v.GetValueOrDefault("X")), F(v.GetValueOrDefault("Y")), F(v.GetValueOrDefault("Z"))) : Vector3.Zero;
    static Vector3 Axis(object? o, Vector3 fallback) { var v = V(o); return v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback; }
}
