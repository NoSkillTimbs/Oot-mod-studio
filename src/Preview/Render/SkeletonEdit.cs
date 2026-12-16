using System.Numerics;

namespace OotModStudio.Preview.Render;

/// Screen-space picking of skeleton joints in the 3D preview (the skeleton editor).
public static class JointPick
{
    /// The joint nearest <paramref name="at"/> within <paramref name="radius"/> pixels, or -1 (nothing near: the drag
    /// orbits). Null points are behind the camera; <paramref name="skip"/> leaves joints out (hidden bones).
    public static int Nearest(IReadOnlyList<PointF?> points, PointF at, float radius, Func<int, bool>? skip = null)
    {
        int best = -1; float bestD = radius * radius;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] is not { } p || skip?.Invoke(i) == true) continue;
            float dx = p.X - at.X, dy = p.Y - at.Y, d = dx * dx + dy * dy;
            if (d <= bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// Whether <paramref name="p"/> is inside the polygon (even-odd rule).
    public static bool Inside(IReadOnlyList<PointF> poly, PointF p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i]; var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// The joints inside a lasso (fewer than 3 points: none).
    public static List<int> InLasso(IReadOnlyList<PointF?> points, IReadOnlyList<PointF> poly, Func<int, bool>? skip = null)
    {
        var r = new List<int>();
        if (poly.Count < 3) return r;
        for (int i = 0; i < points.Count; i++)
            if (points[i] is { } p && skip?.Invoke(i) != true && Inside(poly, p)) r.Add(i);
        return r;
    }
}

/// One joint's hand edit: a move in its parent's space and a turn about its own axes (applied before the pose's rotation,
/// so it stays a turn of the joint itself in every pose).
public readonly record struct JointEdit(Vector3 Move, Quaternion Turn)
{
    public static readonly JointEdit None = new(Vector3.Zero, Quaternion.Identity);
    public bool Moves => Move.LengthSquared() > 1e-14f;
    public bool Turns => MathF.Abs(Turn.W) < 1 - 1e-9f;
    public bool IsNone => !Moves && !Turns;
    /// This edit, then <paramref name="next"/> made on what it shows.
    public JointEdit Then(JointEdit next) => new(Move + next.Move, Quaternion.Normalize(Turn * next.Turn));
    /// A part of the edit (0 none, 1 all).
    public JointEdit Part(float w) => w >= 1 ? this : new(Move * w, Quaternion.Slerp(Quaternion.Identity, Turn, w));
}

/// Joint moves made by hand in the preview, as a layer on top of whatever pose plays: translation offsets in each
/// joint's parent space, for every frame or for one frame (a paused clip). Only the moved joint moves: its children
/// keep their place (as the import's rest joints do, ImportPlan.HandJoints), so a lassoed chain moves as a whole.
public sealed class JointOffsets
{
    Dictionary<int, JointEdit> _all = [];
    Dictionary<(string Clip, int Frame), Dictionary<int, JointEdit>> _frames = [];
    readonly Stack<State> _undo = new(), _redo = new();
    sealed record State(Dictionary<int, JointEdit> All, Dictionary<(string, int), Dictionary<int, JointEdit>> Frames);

    /// The clip on screen: one-frame edits belong to the clip they were made on.
    public string Clip { get; private set; } = "";
    /// The clip's length when it loops (its last frame is its first), else 0.
    public int Period { get; private set; }
    /// A one-frame edit fades out over this many frames either side (0: that frame alone).
    public int Blend { get; set; }

    public void UseClip(string clip, int period) { Clip = clip; Period = period; }

    public bool IsEmpty => _all.Count == 0 && _frames.Count == 0;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// The all-frames moves (turns: <see cref="AllEdits"/>).
    public IReadOnlyDictionary<int, Vector3> AllFrames => _all.Where(k => k.Value.Moves).ToDictionary(k => k.Key, k => k.Value.Move);
    public IReadOnlyDictionary<int, JointEdit> AllEdits => _all;
    public bool HasFrame(int frame) => _frames.TryGetValue((Clip, frame), out var d) && d.Count > 0;
    /// Whether the clip on screen has one-frame edits.
    public bool HasFrames => _frames.Any(k => k.Key.Clip == Clip && k.Value.Count > 0);
    /// Every bone with an edit that shows on the clip on screen.
    public HashSet<int> Bones => _all.Keys.Concat(_frames.Where(k => k.Key.Clip == Clip).SelectMany(k => k.Value.Keys)).ToHashSet();

    /// Starts one undo step (a drag): the edits after it until the next Begin undo together.
    public void Begin() { _undo.Push(Snapshot()); _redo.Clear(); }

    /// Moves <paramref name="bone"/> by <paramref name="localDelta"/> (its parent's space): on every frame, or only
    /// on <paramref name="frame"/>.
    public void Add(int bone, Vector3 localDelta, int? frame) => Add(bone, new JointEdit(localDelta, Quaternion.Identity), frame);

    /// Turns <paramref name="bone"/> by <paramref name="localTurn"/> about its own axes.
    public void Turn(int bone, Quaternion localTurn, int? frame) => Add(bone, new JointEdit(Vector3.Zero, localTurn), frame);

    public void Add(int bone, JointEdit edit, int? frame)
    {
        var d = frame is int f ? (_frames.TryGetValue((Clip, f), out var x) ? x : _frames[(Clip, f)] = []) : _all;
        var r = (d.TryGetValue(bone, out var was) ? was : JointEdit.None).Then(edit);
        d[bone] = r;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(Snapshot());
        (_all, _frames) = (_undo.Peek().All, _undo.Pop().Frames);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(Snapshot());
        (_all, _frames) = (_redo.Peek().All, _redo.Pop().Frames);
        return true;
    }

    /// Puts these joints back: their edits on every frame and on the clip's own frames (one undo step).
    public bool ResetJoints(IEnumerable<int> bones)
    {
        var set = bones.ToHashSet();
        if (!Bones.Overlaps(set)) return false;
        Begin();
        foreach (int b in set) { _all.Remove(b); foreach (var (k, d) in _frames) if (k.Clip == Clip) d.Remove(b); }
        foreach (var k in _frames.Where(k => k.Value.Count == 0).Select(k => k.Key).ToList()) _frames.Remove(k);
        return true;
    }

    /// Clears every move (one undo step).
    public void Reset() { if (IsEmpty) return; Begin(); _all = []; _frames = []; }

    /// Forgets the edits and their undo (another model, or they were saved).
    public void Clear() { _all = []; _frames = []; _undo.Clear(); _redo.Clear(); }

    /// Removes the all-frames moves without an undo step (the host took them over: the import's rest joints).
    public void DropAllFrames() => _all = [];

    public bool HasMoves => _all.Values.Concat(_frames.Values.SelectMany(d => d.Values)).Any(e => e.Moves);

    /// After the turns were saved: the moves stay to be saved elsewhere. The undo starts over.
    public void KeepMoves()
    {
        static Dictionary<int, JointEdit> M(Dictionary<int, JointEdit> d) => d.Where(k => k.Value.Moves).ToDictionary(k => k.Key, k => k.Value with { Turn = Quaternion.Identity });
        _all = M(_all);
        _frames = _frames.Select(k => (k.Key, E: M(k.Value))).Where(k => k.E.Count > 0).ToDictionary(k => k.Key, k => k.E);
        _undo.Clear(); _redo.Clear();
    }

    /// After the every-frame edits were saved into the model: one-frame edits stay. The undo starts over.
    public void KeepFrames() { _all = []; _undo.Clear(); _redo.Clear(); }

    State Snapshot() => new(new(_all), _frames.ToDictionary(kv => kv.Key, kv => new Dictionary<int, JointEdit>(kv.Value)));

    /// How much of an edit made on <paramref name="key"/> shows on <paramref name="frame"/>.
    float Weight(int key, int frame)
    {
        int d = Math.Abs(frame - key);
        if (Period > 0) { d %= Period; d = Math.Min(d, Period - d); }
        if (d == 0) return 1;
        if (d > Blend) return 0;
        float t = 1 - d / (Blend + 1f);
        return t * t * (3 - 2 * t);
    }

    /// The edits that show on <paramref name="frame"/> of the clip on screen (null: the all-frames edits only).
    public Dictionary<int, JointEdit> At(int? frame)
    {
        var d = new Dictionary<int, JointEdit>(_all);
        if (frame is not int f || _frames.Count == 0) return d;
        var total = new Dictionary<int, float>();
        var near = new List<(float W, Dictionary<int, JointEdit> Edits)>();
        foreach (var (k, e) in _frames)
            if (k.Clip == Clip && Weight(k.Frame, f) is > 0 and var w) { near.Add((w, e)); foreach (int b in e.Keys) total[b] = total.GetValueOrDefault(b) + w; }
        foreach (var (w, edits) in near)
            foreach (var (b, e) in edits)
                d[b] = (d.TryGetValue(b, out var was) ? was : JointEdit.None).Then(e.Part(w / MathF.Max(1, total[b])));   // two edited frames close together share, they don't add up
        return d;
    }

    /// The same edits for another model's bones, by name (a swap's model and the skeleton its clips are made for).
    /// <paramref name="left"/>: edited bones the other model lacks.
    public JointOffsets For(PreviewModel from, PreviewModel to, bool moves, ICollection<string>? left = null)
    {
        var r = new JointOffsets { Clip = Clip, Period = Period, Blend = Blend };
        Dictionary<int, JointEdit> Map(Dictionary<int, JointEdit> d)
        {
            var o = new Dictionary<int, JointEdit>();
            foreach (var (b, e) in d)
            {
                if (b < 0 || b >= from.Bones.Count) continue;
                int t = to.Bone(from.Bones[b].Name);
                if (t < 0) { if (left?.Contains(from.Bones[b].Name) == false) left.Add(from.Bones[b].Name); continue; }
                var x = moves ? e : e with { Move = Vector3.Zero };
                if (!x.IsNone) o[t] = x;
            }
            return o;
        }
        r._all = Map(_all);
        foreach (var (k, d) in _frames) if (Map(d) is { Count: > 0 } m) r._frames[k] = m;
        return r;
    }

    /// The pose with the moves of <paramref name="frame"/> (null: the all-frames moves only); the same pose when
    /// there are none.
    public Pose Apply(PreviewModel m, Pose pose, int? frame)
    {
        if (IsEmpty) return pose;
        var d = At(frame);
        if (d.Count == 0) return pose;
        int n = Math.Min(m.Bones.Count, pose.Translation.Length);
        var p = new Pose(pose.Translation.Length);
        p.CopyFrom(pose);
        foreach (var (i, e) in d)
        {
            if (i < 0 || i >= n) continue;
            p.Translation[i] += e.Move;
            if (e.Turns) p.Rotation[i] = Quaternion.Normalize(pose.Rotation[i] * e.Turn);
        }
        // children keep their place: undo the parent's move in the parent's own (posed) frame
        for (int c = 0; c < n; c++)
        {
            int i = m.Bones[c].Parent;
            if (i < 0 || !d.TryGetValue(i, out var e) || !e.Moves) continue;
            var sr = Matrix4x4.CreateScale(p.Scale[i]) * Matrix4x4.CreateFromQuaternion(p.Rotation[i]);
            if (Matrix4x4.Invert(sr, out var inv)) p.Translation[c] -= Vector3.TransformNormal(e.Move, inv);
        }
        return p;
    }

    /// A world move of a joint as a move in its parent's space (the parent's world matrix in the shown pose).
    public static Vector3 ToLocal(Matrix4x4 parentWorld, Vector3 worldDelta) =>
        Matrix4x4.Invert(parentWorld, out var inv) ? Vector3.TransformNormal(worldDelta, inv) : worldDelta;

    /// A world turn of a joint as a turn about its own axes (its world matrix in the shown pose).
    public static Quaternion ToLocalTurn(Matrix4x4 jointWorld, Quaternion worldTurn)
    {
        var r = WorldRotation(jointWorld);
        return Quaternion.Normalize(Quaternion.Inverse(r) * worldTurn * r);
    }

    /// The rotation of a world matrix, its scale left out.
    public static Quaternion WorldRotation(Matrix4x4 w)
    {
        static Vector3 N(Vector3 v) => v.LengthSquared() > 1e-20f ? Vector3.Normalize(v) : v;
        var x = N(new Vector3(w.M11, w.M12, w.M13)); var y = N(new Vector3(w.M21, w.M22, w.M23)); var z = N(new Vector3(w.M31, w.M32, w.M33));
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }

    /// A parent-space move as a model-space move of the rest joint (the parent's bind world matrix).
    public static Vector3 ToRest(Matrix4x4 parentBindWorld, Vector3 localDelta) => Vector3.TransformNormal(localDelta, parentBindWorld);
}
