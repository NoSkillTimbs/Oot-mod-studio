using System.Globalization;
using System.Numerics;
using OotModStudio.Import.Anim;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Preview.Render;

/// What the skeleton editor calls a joint, and which joints it offers (the body's, unless all are asked for: the game's
/// characters have hundreds, most of them cloth, hair, face and helper joints).
public static class JointNames
{
    static readonly (string Bone, string Words)[] Sided =
    [
        ("Clavicle", "collarbone"), ("Arm_1", "shoulder"), ("Arm_2", "elbow"), ("Wrist", "wrist"), ("Leg_1", "hip"), ("Leg_2", "knee"), ("Ankle", "ankle"), ("Toe", "toes"),
        ("Finger_A", "thumb"), ("Finger_B", "index finger"), ("Finger_C", "middle finger"), ("Finger_D", "ring finger"), ("Finger_E", "little finger"),
    ];

    /// "Right elbow" for Arm_2_R; the bone's own name when it has no words.
    public static string Words(string bone)
    {
        if (bone.Length > 2 && bone[^2] == '_' && bone[^1] is 'L' or 'R')
            foreach (var (b, w) in Sided)
                if (bone.StartsWith(b, StringComparison.Ordinal))
                {
                    string rest = bone[b.Length..^2].Trim('_');
                    return $"{(bone[^1] == 'L' ? "Left" : "Right")} {w}{(rest.Length > 0 ? " " + rest.Replace('_', ' ') : "")}";
                }
        return bone switch { "Root" => "Whole character", "Skl_Root" => "Hips", "Spine_1" => "Lower back", "Spine_2" => "Chest", _ => bone.Replace('_', ' ') };
    }

    /// The editor's joint list: its headings, in order.
    public static readonly string[] Groups = ["Head and neck", "Torso", "Arms and hands", "Legs and feet", "Fingers", "Other"];

    public static string Group(string bone)
    {
        bool On(params string[] starts) => starts.Any(s => bone.StartsWith(s, StringComparison.Ordinal));
        return !ClipBinding.IsMainBody(bone) ? Groups[5] : On("Neck", "Head") ? Groups[0] : On("Finger", "Wrist_Finger") ? Groups[4]
            : On("Clavicle", "Arm", "Wrist") ? Groups[2] : On("Leg", "Ankle", "Toe") ? Groups[3] : Groups[1];
    }

    /// The joints offered: the main body's when the model is a character (at least 8 of them), else every joint.
    public static bool[] Offered(PreviewModel m, bool all)
    {
        var body = m.Bones.Select(b => ClipBinding.IsMainBody(b.Name)).ToArray();
        if (all || body.Count(b => b) < 8) Array.Fill(body, true);
        return body;
    }
}

/// Pose files: joint edits as text, one line per joint ("joint Arm_1_R rx ry rz tx ty tz": degrees, X then Y then Z, and
/// metres in the parent's space), the layout LoZ Photomode saves its custom poses in. Its "shared" (the game pose a
/// custom pose is made on) and "hands" lines are read past: only the joints' edits are taken.
public static class JointPoses
{
    public sealed record Saved(string Name, string? Base, IReadOnlyList<(string Bone, JointEdit Edit)> Joints);

    public static string Write(string name, PreviewModel m, IReadOnlyDictionary<int, JointEdit> edits) =>
        Write(new Saved(name, null, edits.Where(k => !k.Value.IsNone && k.Key >= 0 && k.Key < m.Bones.Count).OrderBy(k => k.Key).Select(k => (m.Bones[k.Key].Name, k.Value)).ToArray()));

    public static string Write(Saved pose)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("pose ").Append(pose.Name.ReplaceLineEndings(" ").Trim()).Append('\n');
        if (pose.Base != null) sb.Append("shared ").Append(pose.Base).Append('\n');
        foreach (var (bone, e) in pose.Joints)
        {
            var r = FskaEncoder.ToEulerXYZ(e.Turn) * (180 / MathF.PI);
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"joint {bone} {r.X:0.000} {r.Y:0.000} {r.Z:0.000} {e.Move.X:0.0000} {e.Move.Y:0.0000} {e.Move.Z:0.0000}\n"));
        }
        return sb.ToString();
    }

    public static List<Saved> Read(string text)
    {
        var res = new List<Saved>();
        string? name = null, shared = null;
        var joints = new List<(string, JointEdit)>();
        void End() { if (name != null && joints.Count > 0) res.Add(new Saved(name, shared, joints.ToArray())); joints.Clear(); shared = null; }
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("pose ", StringComparison.Ordinal)) { End(); name = t[5..].Trim(); }
            else if (t.StartsWith("shared ", StringComparison.Ordinal)) shared = t[7..].Trim();
            else if (t.StartsWith("joint ", StringComparison.Ordinal))
            {
                var w = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var v = new float[6];
                if (w.Length < 8) continue;
                bool ok = true;
                for (int i = 0; i < 6; i++) ok &= float.TryParse(w[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) && float.IsFinite(v[i]);
                if (!ok) continue;
                const float R = MathF.PI / 180;
                joints.Add((w[1], new JointEdit(new Vector3(v[3], v[4], v[5]), BfresMath.FromEulerXYZ(v[0] * R, v[1] * R, v[2] * R))));
            }
        }
        End();
        return res;
    }

    /// Gives the layer a saved pose's edits in place of what those joints had (one undo step). Returns how many joints the model has.
    public static int Put(Saved pose, PreviewModel m, JointOffsets edits, int? frame)
    {
        var hit = pose.Joints.Where(j => m.Bone(j.Bone) >= 0 && !j.Edit.IsNone).ToList();
        if (hit.Count == 0) return 0;
        edits.Begin();
        foreach (var (b, e) in hit) edits.Set(m.Bone(b), e, frame);
        return hit.Count;
    }
}
