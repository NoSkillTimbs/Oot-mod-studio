using System.Numerics;

namespace OotModStudio.Preview.Render;

/// Screen-space picking of skeleton joints in the 3D preview (the skeleton editor, 2026-12-08).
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

/// Joint moves made by hand in the preview, as a layer on top of whatever pose plays: translation offsets in each
/// joint's parent space, for every frame or for one frame (a paused clip). Only the moved joint moves: its children
/// keep their place (as the import's rest joints do, ImportPlan.HandJoints), so a lassoed chain moves as a whole.
public sealed class JointOffsets
{
    Dictionary<int, Vector3> _all = [];
    Dictionary<int, Dictionary<int, Vector3>> _frames = [];
    readonly Stack<(Dictionary<int, Vector3>, Dictionary<int, Dictionary<int, Vector3>>)> _undo = new();

    public bool IsEmpty => _all.Count == 0 && _frames.Count == 0;
    public bool CanUndo => _undo.Count > 0;
    public IReadOnlyDictionary<int, Vector3> AllFrames => _all;
    public bool HasFrame(int frame) => _frames.TryGetValue(frame, out var d) && d.Count > 0;

    /// Starts one undo step (a drag): the moves after it until the next Begin undo together.
    public void Begin() => _undo.Push(Snapshot());

    /// Moves <paramref name="bone"/> by <paramref name="localDelta"/> (its parent's space): on every frame, or only
    /// on <paramref name="frame"/>.
    public void Add(int bone, Vector3 localDelta, int? frame)
    {
        var d = frame is int f ? (_frames.TryGetValue(f, out var x) ? x : _frames[f] = []) : _all;
        d[bone] = d.GetValueOrDefault(bone) + localDelta;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        (_all, _frames) = _undo.Pop();
        return true;
    }

    /// Clears every move (one undo step).
    public void Reset() { if (IsEmpty) return; Begin(); _all = []; _frames = []; }

    /// Forgets the moves and their undo (another model).
    public void Clear() { _all = []; _frames = []; _undo.Clear(); }

    /// Removes the all-frames moves without an undo step (the host took them over: the import's rest joints).
    public void DropAllFrames() => _all = [];

    (Dictionary<int, Vector3>, Dictionary<int, Dictionary<int, Vector3>>) Snapshot() =>
        (new(_all), _frames.ToDictionary(kv => kv.Key, kv => new Dictionary<int, Vector3>(kv.Value)));

    /// The pose with the moves of <paramref name="frame"/> (null: the all-frames moves only); the same pose when
    /// there are none.
    public Pose Apply(PreviewModel m, Pose pose, int? frame)
    {
        var one = frame is int f && _frames.TryGetValue(f, out var fd) && fd.Count > 0 ? fd : null;
        if (_all.Count == 0 && one == null) return pose;
        var d = new Dictionary<int, Vector3>(_all);
        if (one != null) foreach (var (k, v) in one) d[k] = d.GetValueOrDefault(k) + v;
        int n = Math.Min(m.Bones.Count, pose.Translation.Length);
        var p = new Pose(pose.Translation.Length);
        p.CopyFrom(pose);
        foreach (var (i, v) in d) if (i >= 0 && i < n) p.Translation[i] += v;
        // children keep their place: undo the parent's move in the parent's own (posed) frame
        for (int c = 0; c < n; c++)
        {
            int i = m.Bones[c].Parent;
            if (i < 0 || !d.TryGetValue(i, out var v)) continue;
            var sr = Matrix4x4.CreateScale(pose.Scale[i]) * Matrix4x4.CreateFromQuaternion(pose.Rotation[i]);
            if (Matrix4x4.Invert(sr, out var inv)) p.Translation[c] -= Vector3.TransformNormal(v, inv);
        }
        return p;
    }

    /// A world move of a joint as a move in its parent's space (the parent's world matrix in the shown pose).
    public static Vector3 ToLocal(Matrix4x4 parentWorld, Vector3 worldDelta) =>
        Matrix4x4.Invert(parentWorld, out var inv) ? Vector3.TransformNormal(worldDelta, inv) : worldDelta;

    /// A parent-space move as a model-space move of the rest joint (the parent's bind world matrix).
    public static Vector3 ToRest(Matrix4x4 parentBindWorld, Vector3 localDelta) => Vector3.TransformNormal(localDelta, parentBindWorld);
}
