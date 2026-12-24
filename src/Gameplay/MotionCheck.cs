using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Gameplay;

/// What can be wrong with the model as the game shows it.
public enum FindingKind { StretchedJoint, StretchedHanging, ThroughBody, WrongColour, MissingArea }

/// Something wrong with the followed skeleton that lasted. <paramref name="Part"/>: the joint it is worst at;
/// <paramref name="Amount"/>: how long over how long it should be (stretched), or how deep in metres (through the body).
public sealed record MotionIssue(FindingKind Kind, string Part, string Where, float Amount);

/// Looks at the live joints for what is wrong by itself. It doesn't compare them with an animation: the game lays aiming,
/// looking, foot placing and the held shield over its clips, so a turned joint proves nothing. Nor does it compare
/// hair and cloth with the preview, whose movement is only close to the game's.
public sealed class MotionCheck
{
    /// Everything has to last this long without a break before it counts.
    public const double Held = 0.5;
    /// Samples come about 20 to 30 times a second; a longer break starts the count again.
    const double Gap = 0.25;
    /// A limb may be this much longer or shorter than in the file: the limit the import's own check has
    /// (<see cref="CheckOptions.StretchLimit"/>). The game keeps these lengths to a fraction of a percent.
    public static readonly float BodyLimit = new CheckOptions().StretchLimit;
    /// ... and at least this many metres, so that a finger's rounding doesn't count.
    public const float BodyLeast = 0.01f;
    /// A hanging link may be this many times its length: 95% of the time Link's own hair stays under 2.0 on every move
    /// measured; his peaks go to 3.7, but only for a moment, and this has to last.
    /// Above three times and 2 cm the joint's place isn't believed at all (<see cref="LivePose.Misread"/>), so a strand is
    /// judged only between the two.
    public const float HangingLimit = 2.0f;
    public const float HangingLeast = 0.03f;
    /// Through the body: nearer to the middle of the trunk or head than this share of its thickness there. Hair and
    /// caps press into the surface in the game too, so only the inner half counts.
    public const float Deep = 0.5f;

    readonly PreviewModel _model;
    readonly List<(int Bone, int Parent, float Length, FindingKind Kind, string Where)> _links = [];
    readonly List<(int A, int B, float Radius)> _trunk = [];
    readonly List<(int Bone, string Where)> _outside = [];
    readonly Dictionary<(FindingKind, int), (double Since, double Last, float Most, float Sum, int Count)> _running = [];
    Matrix4x4[]? _before;
    double _at = double.NegativeInfinity;

    /// How long the joints were seen moving, for saying that a fault is gone.
    public double Moving { get; private set; }

    public MotionCheck(PreviewModel model)
    {
        _model = model;
        var bones = model.Bones;
        var draws = Draws(model);
        for (int i = 0; i < bones.Count; i++)
        {
            int p = bones[i].Parent;
            if (p <= 0) continue;   // the root's own place is the game's
            float rest = Vector3.Distance(bones[i].BindWorld.Translation, bones[p].BindWorld.Translation);
            if (ClipBinding.IsMainBody(bones[i].Name) && ClipBinding.IsMainBody(bones[p].Name))
            {
                if (rest >= 0.02f && SeeThrough.Region(model, i) is { Length: > 0 } where) _links.Add((i, p, rest, FindingKind.StretchedJoint, where));
            }
            // a link of one hanging strand: helpers that slide on a limb (sleeve, finger and knee supports) have no strand above them
            else if (draws[i] && Hanging(bones[i].Name) is { } what && Hanging(bones[p].Name) == what && rest >= 0.01f) _links.Add((i, p, rest, FindingKind.StretchedHanging, what));
        }
        foreach (var (from, to) in new[] { ("Spine_1", "Spine_2"), ("Spine_2", "Neck"), ("Neck", "Head") })
            if (model.Bone(from) is var a and >= 0 && model.Bone(to) is var b and >= 0 && Thickness(a, b) is > 0.02f and var r) _trunk.Add((a, b, r));
        for (int i = 0; i < bones.Count && _trunk.Count > 0; i++)
            if (draws[i] && Hanging(bones[i].Name) is { } what)
            {
                // only what rests clear of the body can be said to have gone into it
                var at = bones[i].BindWorld.Translation;
                if (_trunk.All(t => Away(at, bones[t.A].BindWorld.Translation, bones[t.B].BindWorld.Translation) >= t.Radius)) _outside.Add((i, what));
            }
    }

    /// The bones that move something drawn, themselves or through a bone below them: any other can't look wrong.
    static bool[] Draws(PreviewModel model)
    {
        var all = new bool[model.Bones.Count];
        foreach (var m in model.Meshes)
            for (int k = 0; k < m.Weights.Length && k < m.Bones.Length; k++)
                if (m.Weights[k] > 0 && m.Bones[k] >= 0 && m.Bones[k] < all.Length) all[m.Bones[k]] = true;
        for (int i = 0; i < all.Length; i++)
            if (all[i]) for (int p = model.Bones[i].Parent; p >= 0 && !all[p]; p = model.Bones[p].Parent) all[p] = true;
        return all;
    }

    /// What hangs from this bone, in plain words; null: nothing the game's cloth moves.
    internal static string? Hanging(string bone)
    {
        if (!bone.StartsWith("Ph_", StringComparison.Ordinal)) return null;
        bool Has(string w) => bone.Contains(w, StringComparison.OrdinalIgnoreCase);
        return Has("Hair") ? "hair" : Has("Cap_") || Has("Hood") ? "cap" : Has("Skirt") ? "skirt" : Has("Belt") ? "belt" : Has("Cape") ? "cape" : Has("Tail") ? "tail" : null;
    }

    /// How far the surface is from the line between two joints: the nearest tenth of the points that belong to them, so
    /// that loose clothes don't make the body thick.
    float Thickness(int a, int b)
    {
        Vector3 from = _model.Bones[a].BindWorld.Translation, to = _model.Bones[b].BindWorld.Translation;
        var far = new List<float>();
        foreach (var m in _model.Meshes)
            for (int v = 0; v < m.Positions.Length && m.Indices.Length > 3; v++)
                for (int k = v * m.Influences; k < (v + 1) * m.Influences && k < m.Weights.Length; k++)
                    if (m.Bones[k] == a && m.Weights[k] > 0.5f) { far.Add(Away(m.Positions[v], from, to)); break; }
        far.Sort();
        return far.Count < 20 ? 0 : far[far.Count / 10];
    }

    static float Away(Vector3 p, Vector3 a, Vector3 b)
    {
        var d = b - a;
        float t = d.LengthSquared() > 1e-9f ? Math.Clamp(Vector3.Dot(p - a, d) / d.LengthSquared(), 0, 1) : 0;
        return Vector3.Distance(p, a + d * t);
    }

    /// Takes the joints at <paramref name="seconds"/> (a joint that isn't a rotation is left out: this pose counts neither for nor against it) and returns what has
    /// just lasted long enough. Each fault is returned once, until it has gone away for a moment.
    public IReadOnlyList<MotionIssue> Add(double seconds, Matrix4x4[] joints)
    {
        if (joints.Length != _model.Bones.Count) return [];
        if (_before != null && LivePoseRecording.Jumped(_before, joints)) _running.Clear();
        if (_before != null && seconds - _at < Gap && !_before.AsSpan().SequenceEqual(joints)) Moving += seconds - _at;
        (_before, _at) = (joints, seconds);
        var found = new List<(MotionIssue Issue, float Over)>();
        void Look(FindingKind kind, int bone, string where, float amount, bool wrong, float over)
        {
            var key = (kind, bone);
            if (!wrong) { _running.Remove(key); return; }
            var r = _running.TryGetValue(key, out var had) && seconds - had.Last <= Gap ? had : (Since: seconds, Last: seconds, Most: 0f, Sum: 0f, Count: 0);
            bool was = r.Count > 0 && r.Last - r.Since >= Held;
            r = (r.Since, seconds, MathF.Max(r.Most, over), r.Sum + amount, r.Count + 1);
            _running[key] = r;
            // ten poses at least: two of them half a second apart say nothing about what was between
            if (!was && seconds - r.Since >= Held) { if (r.Count >= 10) found.Add((new(kind, _model.Bones[bone].Name, where, r.Sum / r.Count), r.Most)); else _running[key] = (seconds, seconds, 0, 0, 0); }
        }
        foreach (var (i, p, rest, kind, where) in _links)
        {
            if (joints[i].M44 != 1 || joints[p].M44 != 1) continue;
            float now = Vector3.Distance(joints[i].Translation, joints[p].Translation), ratio = now / rest;
            if (kind == FindingKind.StretchedHanging && LivePose.Misread(now, rest)) continue;
            bool wrong = kind == FindingKind.StretchedJoint ? MathF.Abs(ratio - 1) > BodyLimit && MathF.Abs(now - rest) > BodyLeast
                : ratio > HangingLimit && now - rest > HangingLeast;
            Look(kind, i, where, ratio, wrong, MathF.Abs(ratio - 1));
        }
        foreach (var (i, where) in _outside)
        {
            if (joints[i].M44 != 1) continue;
            float deep = 0;
            foreach (var (a, b, radius) in _trunk)
                if (joints[a].M44 == 1 && joints[b].M44 == 1)
                    deep = MathF.Max(deep, radius * Deep - Away(joints[i].Translation, joints[a].Translation, joints[b].Translation));
            Look(FindingKind.ThroughBody, i, where, deep, deep > 0, deep);
        }
        // one for a limb or a strand, at its worst joint
        return [.. found.GroupBy(f => (f.Issue.Kind, f.Issue.Where)).Select(g => g.MaxBy(f => f.Over).Issue)];
    }

    /// The followed place was lost: what comes next isn't a continuation.
    public void Break() { _running.Clear(); _before = null; }
}
