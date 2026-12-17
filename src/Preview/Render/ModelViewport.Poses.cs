using System.ComponentModel;
using System.Numerics;

namespace OotModStudio.Preview.Render;

/// A pose the editor makes itself, from the model's own joints.
public enum ReadyPose { T, A, HandsRelaxed, HandsPoint, HandsPeace, HandsFist }

/// The skeleton editor without the mouse: joints picked from a list, exact values, and ready-made poses.
public partial class ModelViewport
{
    /// The handles are drawn and can be dragged (H). Off, the selected joints are still edited by their values.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowHandles { get => _handles; set { _handles = value; JointsChanged(); } }
    bool _handles = true;

    /// The joints the editor offers, in the order of <see cref="JointNames.Groups"/>.
    public IReadOnlyList<(string Group, int Bone)> OfferedJoints() => _model is not { } m ? [] :
        m.Bones.Select((b, i) => (Group: JointNames.Group(b.Name), Bone: i)).Where(x => !HiddenJoint(x.Bone))
            .OrderBy(x => Array.IndexOf(JointNames.Groups, x.Group)).ThenBy(x => x.Bone).ToList();

    /// Selects these joints and no others.
    public void SelectJoints(IEnumerable<int> bones)
    {
        _selected.Clear();
        foreach (int b in bones) if (_model is { } m && b >= 0 && b < m.Bones.Count && !HiddenJoint(b)) _selected.Add(b);
        JointsChanged();
    }

    /// The one joint selected, or -1.
    [Browsable(false)] public int OneJoint => _selected.Count == 1 ? _selected.First() : -1;

    /// A joint's edit as it is now, on the frames an edit applies to; with a host, its moves too, which are in the model already.
    public JointEdit EditOf(int bone)
    {
        var e = JointEdits.Of(bone, EditFrame);
        return JointEditHost is { } host && !HostShowsOther && _model is { } m && bone >= 0 && bone < m.Bones.Count && host.Moves.TryGetValue(m.Bones[bone].Name, out var v)
            ? e with { Move = e.Move + v } : e;
    }

    /// Sets a joint's edit to exactly this. Values changed one after another on the same joint are one undo step.
    public void EditTo(int bone, JointEdit want)
    {
        if (_model is not { } m || bone < 0 || bone >= m.Bones.Count) return;
        JointGrabbed?.Invoke(this, EventArgs.Empty);
        bool goesOn = bone == _typed && (DateTime.UtcNow - _typedAt).TotalSeconds < 0.8;
        if (!goesOn) { WheelDone(); _jointMoved = false; }
        _typed = bone; _typedAt = DateTime.UtcNow;
        var now = EditOf(bone);
        BeginJointEdit();
        JointEdits.Add(bone, new JointEdit(want.Move - now.Move, Quaternion.Normalize(Quaternion.Inverse(now.Turn) * want.Turn)), EditFrame);
        RefreshJoints();
        HandOverSoon();
    }
    int _typed = -1;
    DateTime _typedAt;

    /// Puts the model into a ready-made pose, from the pose it shows (one undo step). The hands follow the selection: the
    /// side a selected joint is on, else both. False when the model has none of the joints it needs.
    public bool Put(ReadyPose pose)
    {
        if (_model is not { } m || _world.Length == 0) return false;
        JointGrabbed?.Invoke(this, EventArgs.Empty);
        _jointMoved = false;
        bool done = false;
        var picked = _selected.Where(i => i < m.Bones.Count).Select(i => m.Bones[i].Name).ToList();
        bool left = picked.Any(n => n.EndsWith("_L")), right = picked.Any(n => n.EndsWith("_R"));
        string[] sides = pose >= ReadyPose.HandsRelaxed && left != right ? [left ? "_L" : "_R"] : ["_L", "_R"];
        // the character's own sideways, level: from one shoulder (or hip) to the other
        var across = Across(m, "Arm_1") ?? Across(m, "Leg_1");
        foreach (var side in sides)
        {
            if (pose >= ReadyPose.HandsRelaxed) { done |= PutHand(m, pose, side); continue; }
            if (across is not { } a) return false;
            var out_ = side == "_L" ? a : -a;
            done |= Aim(pose == ReadyPose.T ? out_ : Vector3.Normalize(out_ - Vector3.UnitY), "Arm_1" + side, "Arm_2" + side, "Wrist" + side);
            done |= Aim(-Vector3.UnitY, "Leg_1" + side, "Leg_2" + side, "Ankle" + side);
        }
        return done;
    }

    Vector3? Across(PreviewModel m, string joint)
    {
        int l = m.Bone(joint + "_L"), r = m.Bone(joint + "_R");
        if (l < 0 || r < 0) return null;
        var d = _world[l].Translation - _world[r].Translation; d.Y = 0;
        return d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : null;
    }

    /// Turns each joint of a chain so the next one lies in <paramref name="dir"/> from it.
    bool Aim(Vector3 dir, params string[] chain)
    {
        bool done = false;
        for (int i = 0; i + 1 < chain.Length; i++) done |= AimOne(chain[i], chain[i + 1], dir);
        return done;
    }

    bool AimOne(string joint, string next, Vector3 dir)
    {
        int a = _model!.Bone(joint), b = _model.Bone(next);
        if (a < 0 || b < 0) return false;
        var now = _world[b].Translation - _world[a].Translation;
        if (now.LengthSquared() < 1e-10f) return false;
        BeginJointEdit();
        JointEdits.Turn(a, JointOffsets.ToLocalTurn(_world[a], Import.Swap.SwapAxes.Arc(Vector3.Normalize(now), dir)), EditFrame);
        RefreshJoints();   // the next joint is aimed from where this turn took it
        return true;
    }

    /// Straight fingers and bent ones: each finger joint's lean toward the palm, summed along the finger (degrees).
    bool PutHand(PreviewModel m, ReadyPose pose, string side)
    {
        int wrist = m.Bone("Wrist" + side), index = m.Bone("Finger_B_1" + side), middle = m.Bone("Finger_C_1" + side);
        int little = new[] { "Finger_E_1", "Finger_D_1", "Finger_C_1" }.Select(n => m.Bone(n + side)).FirstOrDefault(i => i >= 0, -1);
        if (middle < 0) middle = index;
        if (wrist < 0 || index < 0 || little < 0 || little == index) return false;
        var along = Vector3.Normalize(_world[middle].Translation - _world[wrist].Translation);
        var knuckles = _world[little].Translation - _world[index].Translation;
        var palm = Vector3.Normalize(Vector3.Cross(knuckles, along) * (side == "_L" ? 1 : -1));
        float[] straight = [5, 8, 10], relaxed = [18, 40, 55], fist = [75, 165, 225];
        bool done = false;
        foreach (char finger in "BCDE")
        {
            var lean = pose switch
            {
                ReadyPose.HandsRelaxed => relaxed,
                ReadyPose.HandsPoint when finger == 'B' => straight,
                ReadyPose.HandsPeace when finger is 'B' or 'C' => straight,
                _ => fist,
            };
            for (int j = 1; j <= 3; j++)
            {
                string joint = $"Finger_{finger}_{j}{side}", next = $"Finger_{finger}_{j + 1}{side}";
                float rad = lean[j - 1] * MathF.PI / 180;
                if (m.Bone(next) >= 0) done |= AimOne(joint, next, along * MathF.Cos(rad) + palm * MathF.Sin(rad));
                else if (j > 1 && m.Bone(joint) is var last and >= 0)
                {
                    // a fingertip has no next joint: it bends on from the one before it, against its rest, by the same step
                    float more = (lean[j - 1] - lean[j - 2]) * MathF.PI / 180;
                    BeginJointEdit();
                    JointEdits.Turn(last, JointOffsets.ToLocalTurn(_world[last], Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(along, palm)), more)), EditFrame);
                    RefreshJoints();
                    break;
                }
                else break;
            }
        }
        return done;
    }
}
