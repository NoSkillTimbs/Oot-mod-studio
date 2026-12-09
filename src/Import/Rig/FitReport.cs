using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// What an own-shape fit did to the game's skeleton, joint by joint, and where the fit is doubtful (design A, step 9's
/// first part; stage 1 of the import-fit plan). The import puts its lines in the fit's notes and warnings (the channel
/// the import screen and the command line print), and keeps the rows on the plan (ImportPlan.FitReport) for the later
/// stages' editors (the joint drag editor reads which joints are marked).
/// Each row: how far the game's joint moved from Link's place to the model's own (cm), and the doubts found for it:
///  * the app could not find the model's limb for that joint (the game's joint stays where Link has it, under its
///    parent: a shorter or longer limb than the model's own may show at that joint);
///  * the model's left and right joints differ by more than 1.5 cm in place (mirrored) or 3 % in segment length;
///  * the joint may lie outside the model's mesh: across the limb, model vertices are found on fewer than 3 of its 4
///    sides (within 15 cm, 4 cm along the bone), so the limb would bend about a point beside it.
public static class FitReport
{
    public sealed record Row(string Joint, float MovedCm, bool Found, List<string> Doubts);

    public sealed class Result
    {
        public List<Row> Rows { get; } = [];
        /// The plain-worded doubts, one per line (the import's warnings).
        public List<string> Warnings { get; } = [];
        /// One line with every joint's move, largest first (the import's notes).
        public string Summary { get; set; } = "";
        public bool Doubtful => Warnings.Count > 0;
    }

    /// The joints the report looks at: the body the game's clips move (both sides).
    public static readonly string[] Joints =
    [
        "Waist", "Spine_1", "Spine_2", "Neck", "Head",
        "Clavicle_L", "Arm_1_L", "Arm_2_L", "Wrist_L", "Leg_1_L", "Leg_2_L", "Ankle_L",
        "Clavicle_R", "Arm_1_R", "Arm_2_R", "Wrist_R", "Leg_1_R", "Leg_2_R", "Ankle_R",
    ];

    /// Limbs whose joint the app must find in the model (the others are placed by rule when missing: Spine_2 between
    /// its neighbours, an N64 model's Neck and Head at its head limb's pivot).
    static readonly HashSet<string> MustFind = new(StringComparer.Ordinal)
    {
        "Waist", "Arm_1_L", "Arm_2_L", "Wrist_L", "Leg_1_L", "Leg_2_L", "Ankle_L", "Arm_1_R", "Arm_2_R", "Wrist_R", "Leg_1_R", "Leg_2_R", "Ankle_R",
    };

    static string Plain(string joint)
    {
        string side = joint.EndsWith("_L", StringComparison.Ordinal) ? "left " : joint.EndsWith("_R", StringComparison.Ordinal) ? "right " : "";
        string j = side.Length > 0 ? joint[..^2] : joint;
        string what = j switch
        {
            "Waist" => "hips (waist)", "Spine_1" => "lower back", "Spine_2" => "upper back", "Neck" => "neck", "Head" => "head",
            "Clavicle" => "collarbone", "Arm_1" => "shoulder", "Arm_2" => "elbow", "Wrist" => "wrist",
            "Leg_1" => "hip joint", "Leg_2" => "knee", "Ankle" => "ankle", _ => j,
        };
        return side + what;
    }

    /// The report of an own-shape fit (<paramref name="fit"/>'s Joints: the model's own joints) against the target's
    /// bind pose. Empty for a fit that snapped onto the target's joints (it has no joints of its own).
    public static Result Make(FittedModel fit, PreviewModel target)
    {
        var r = new Result();
        if (fit.Joints.Count == 0) return r;
        var positions = fit.Meshes.SelectMany(m => m.Positions).ToArray();
        foreach (var j in Joints)
        {
            int tb = target.Bone(j);
            if (tb < 0) continue;
            var linkAt = target.Bones[tb].BindWorld.Translation;
            bool found = fit.Joints.TryGetValue(j, out var own);
            var row = new Row(j, found ? Vector3.Distance(own, linkAt) * 100 : 0, found, []);
            if (!found && MustFind.Contains(j))
                row.Doubts.Add($"the model's {Plain(j)} wasn't found (check the bone mapping): the game's joint stays where Link has it, so that limb may bend at the wrong place");
            if (found && Outside(own, Axis(j, fit.Joints), positions) is { } missing)
                row.Doubts.Add($"the {Plain(j)} joint may lie outside the model's mesh (across the limb, no mesh within 15 cm {string.Join(" or ", missing)}): the limb would bend about a point beside it");
            r.Rows.Add(row);
        }
        // left / right: mirrored places and segment lengths
        foreach (var j in Joints.Where(n => n.EndsWith("_L", StringComparison.Ordinal)))
        {
            string k = j[..^2] + "_R";
            if (!fit.Joints.TryGetValue(j, out var l) || !fit.Joints.TryGetValue(k, out var rr)) continue;
            var mirrored = new Vector3(-rr.X, rr.Y, rr.Z);
            float off = Vector3.Distance(l, mirrored);
            if (off > 0.015f)
                r.Rows.First(x => x.Joint == j).Doubts.Add($"the left and right {Plain(j[..^2])} joints aren't mirror images: {off * 100:0.0} cm apart when mirrored");
            string? parent = ParentJoint(j);
            if (parent != null && fit.Joints.TryGetValue(parent, out var pl) && fit.Joints.TryGetValue(parent.EndsWith("_L", StringComparison.Ordinal) ? parent[..^2] + "_R" : parent, out var pr))
            {
                float a = Vector3.Distance(l, pl), b = Vector3.Distance(rr, pr);
                if (a > 0.01f && b > 0.01f && MathF.Abs(a / b - 1) > 0.03f)
                    r.Rows.First(x => x.Joint == j).Doubts.Add($"the left and right segments to the {Plain(j[..^2])} differ in length: {a * 100:0.0} cm and {b * 100:0.0} cm");
            }
        }
        r.Summary = "fit report (cm each of the game's joints moved from Link's place to the model's own): " +
                    string.Join(", ", r.Rows.Where(x => x.Found).OrderByDescending(x => x.MovedCm).Select(x => $"{x.Joint} {x.MovedCm:0.0}")) +
                    (r.Rows.Any(x => !x.Found) ? "; at Link's place (not in the model): " + string.Join(", ", r.Rows.Where(x => !x.Found).Select(x => x.Joint)) : "");
        foreach (var row in r.Rows) foreach (var d in row.Doubts) r.Warnings.Add("fit check: " + d);
        return r;
    }

    static string? ParentJoint(string j) => j[..^2] switch
    {
        "Arm_1" => "Clavicle" + j[^2..], "Arm_2" => "Arm_1" + j[^2..], "Wrist" => "Arm_2" + j[^2..],
        "Leg_2" => "Leg_1" + j[^2..], "Ankle" => "Leg_2" + j[^2..], _ => null,
    };

    /// The sides around <paramref name="p"/>, across the limb (<paramref name="axis"/>: along the bone), with no model
    /// vertex in a slab 8 cm thick and 15 cm out (a 120° sector each of four), in words; null when at most one side is
    /// empty (the joint is inside the mesh). Across the limb only: a low-poly N64 limb is two rings of vertices, so along
    /// the bone there may be nothing for 30 cm.
    static List<string>? Outside(Vector3 p, Vector3 axis, Vector3[] positions)
    {
        axis = axis.LengthSquared() > 1e-8f ? Vector3.Normalize(axis) : Vector3.UnitY;
        var side = Vector3.Cross(axis, MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX); side = Vector3.Normalize(side);
        var fwd = Vector3.Normalize(Vector3.Cross(side, axis));
        Vector3[] dirs = [side, -side, fwd, -fwd];
        string[] words = MathF.Abs(axis.Y) > 0.7f ? ["to one side", "to the other side", "in front", "behind"] : ["on one side", "on the other side", "above", "below"];
        var hit = new bool[4];
        foreach (var v in positions)
        {
            var d = v - p;
            float along = Vector3.Dot(d, axis);
            if (MathF.Abs(along) > 0.04f) continue;
            var across = d - along * axis; float len = across.Length();
            if (len < 1e-4f || len > 0.15f) continue;
            for (int i = 0; i < 4; i++) if (!hit[i] && Vector3.Dot(across, dirs[i]) > 0.5f * len) hit[i] = true;
        }
        var missing = Enumerable.Range(0, 4).Where(i => !hit[i]).Select(i => words[i]).ToList();
        return missing.Count >= 2 ? missing : null;
    }

    /// The bone's direction at a joint: towards the next joint down the limb (up the spine), else vertical.
    static Vector3 Axis(string j, IReadOnlyDictionary<string, Vector3> joints)
    {
        string s = j.EndsWith("_L", StringComparison.Ordinal) || j.EndsWith("_R", StringComparison.Ordinal) ? j[^2..] : "";
        string? next = j[..^s.Length] switch
        {
            "Clavicle" => "Arm_1", "Arm_1" => "Arm_2", "Arm_2" => "Wrist", "Leg_1" => "Leg_2", "Leg_2" => "Ankle",
            "Waist" => "Spine_1", "Spine_1" => "Neck", "Spine_2" => "Neck", "Neck" => "Head", _ => null,
        };
        string? prev = j[..^s.Length] switch { "Wrist" => "Arm_2", "Ankle" => "Leg_2", "Head" => "Neck", _ => null };
        if (next != null && joints.TryGetValue(next + s, out var n) && joints.TryGetValue(j, out var a)) return n - a;
        if (prev != null && joints.TryGetValue(prev + s, out var b) && joints.TryGetValue(j, out var c)) return c - b;
        return Vector3.UnitY;
    }
}
