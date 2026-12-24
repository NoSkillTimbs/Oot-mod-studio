using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Build;

/// The game's volume helpers at the knee and hip (Ph_Knee under Leg_1, Ph_Leg_Support under Waist: bones the game
/// turns about half a joint's bend, HelperBoneParam, so the skin over the joint keeps its volume) hang from the bone
/// ABOVE the joint they serve. A skeleton whose joints moved to a model's own (an own-shape import) left them where they
/// sat on Link: with an imported model's thigh 4.2 cm shorter than his, Ph_Knee hung 3.7 cm down the shin and Ph_Leg_Support
/// 5.3 cm from the hip, so the knee band turned about a point off the knee and the hip band found no helper at all (both
/// pinched in a dash: knee 67 %, hip 37 % of the thigh's section). Rule: such a helper keeps its rest offset from the
/// joint it serves (the child joint), not from the bone it hangs from. A helper that hangs from the joint's own bone
/// (Ph_Elbow under Arm_2) already follows it and is left alone. Bones only move in the built skeleton; no vertex moves.
internal static class JointHelperSeat
{
    /// Adds the helpers' positions to <paramref name="joints"/> (model-space joints the build writes, as
    /// SwapCheck.BuildJoints gives them: every bone that moved, followers included). A helper the user placed
    /// (<paramref name="placed"/>: ImportPlan.JointOverrides) stays where it is. Returns the helpers moved.
    internal static List<string> Seat(PreviewModel target, Dictionary<string, Vector3> joints, IReadOnlyDictionary<string, Vector3>? placed = null)
    {
        var moved = new List<string>();
        int n = target.Bones.Count;
        for (int c = 0; c < n; c++)
        {
            int p = target.Bones[c].Parent;
            if (p < 0 || !ClipBinding.IsMainBody(target.Bones[c].Name) || !ClipBinding.IsMainBody(target.Bones[p].Name)) continue;
            if (!joints.TryGetValue(target.Bones[c].Name, out var cNew)) continue;   // the joint didn't move: neither did the helper
            int h = N64JointWeights.JointHelper(target, p, c);
            if (h < 0 || target.Bones[h].Parent != p) continue;
            string hn = target.Bones[h].Name;
            if (placed != null && placed.ContainsKey(hn)) continue;   // the user's correction
            var offset = target.Bones[h].BindWorld.Translation - target.Bones[c].BindWorld.Translation;
            var was = joints.GetValueOrDefault(hn, target.Bones[h].BindWorld.Translation);
            var delta = cNew + offset - was;
            joints[hn] = cNew + offset;
            moved.Add(hn);
            // bones under the helper (none on Link's model today) go with it
            for (int d = h + 1; d < n; d++)
            {
                bool under = false;
                for (int a = target.Bones[d].Parent; a >= 0 && !under; a = target.Bones[a].Parent) under = a == h;
                if (under && (placed == null || !placed.ContainsKey(target.Bones[d].Name)))
                    joints[target.Bones[d].Name] = joints.GetValueOrDefault(target.Bones[d].Name, target.Bones[d].BindWorld.Translation) + delta;
            }
        }
        return moved;
    }

    /// The character's helper-bone document (Phive HelperBoneParam, merged) re-expressed for a built skeleton whose
    /// joints moved: the game puts each driven helper at its entry's BaseTranslate in its base bone's frame (plus the
    /// translate channels) every frame, whatever the model's bind says, so a document left at Link's offsets would put
    /// Ph_Knee back at his thigh length (3.7 cm down an own-shape shin) and Ph_Leg_Support at his hips. Each entry's
    /// BaseTranslate moves by how far the built bind of its bone moved in its base bone's frame against the
    /// character's own model (rotations stay: the built bones rest as the character's). Null when nothing moved by
    /// 0.5 mm or more. <paramref name="changed"/>: the helpers whose entries moved.
    /// <param name="strands">bones that carry the model's own hair or tail (<see cref="Physics.HairStrands.Bones"/>). They were
    /// put and turned for it, and Link's belt strap and cap turn on two of them: left at his turn, a tail starts from his
    /// strap's direction and swings forward between her legs with every step. Their entries are the built bind outright (made
    /// again from any document), and what turned the strap with his skirt and legs does nothing: a tail hangs from the hips.</param>
    internal static Dictionary<string, object?>? ReExpress(Dictionary<string, object?> doc, PreviewModel character, PreviewModel built, out List<string> changed, IReadOnlyCollection<string>? strands = null)
    {
        changed = [];
        if (doc.GetValueOrDefault("BoneNames") is not List<object?> names || doc.GetValueOrDefault("DrivenParams") is not List<object?> driven) return null;
        string? Name(object? id) => id is int or uint or long or ulong or short or ushort or byte && Convert.ToInt64(id) is var i && i >= 0 && i < names.Count ? names[(int)i] as string : null;
        static float F(object? o) => o switch { float x => x, double x => (float)x, int x => x, long x => x, _ => 0 };
        Vector3 Local(PreviewModel m, int bone, int bas) =>
            Matrix4x4.Invert(m.Bones[bas].BindWorld, out var inv) ? Vector3.Transform(m.Bones[bone].BindWorld.Translation, inv) : Vector3.Zero;
        var outList = new List<object?>(driven.Count);
        foreach (var o in driven)
        {
            if (o is not Dictionary<string, object?> e || Name(e.GetValueOrDefault("BoneNameId")) is not { } bn || Name(e.GetValueOrDefault("BaseBoneNameId")) is not { } ba
                || character.Bone(bn) is not (>= 0 and var cb) || character.Bone(ba) is not (>= 0 and var cBase) || built.Bone(bn) is not (>= 0 and var bb) || built.Bone(ba) is not (>= 0 and var bBase))
            { outList.Add(o); continue; }
            if (strands?.Contains(bn) == true)
            {
                outList.Add(AtRest(e, Matrix4x4.Invert(built.Bones[bBase].BindWorld, out var up) ? built.Bones[bb].BindWorld * up : built.Bones[bb].BindWorld));
                changed.Add(bn);
                continue;
            }
            var delta = Local(built, bb, bBase) - Local(character, cb, cBase);
            if (delta.Length() < 0.0005f) { outList.Add(o); continue; }
            var bt = e.GetValueOrDefault("BaseTranslate") as Dictionary<string, object?>;
            var t = new Vector3(F(bt?.GetValueOrDefault("X")), F(bt?.GetValueOrDefault("Y")), F(bt?.GetValueOrDefault("Z"))) + delta;
            var copy = new Dictionary<string, object?>(e, StringComparer.Ordinal)
            {
                ["BaseTranslate"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["X"] = t.X, ["Y"] = t.Y, ["Z"] = t.Z },
            };
            outList.Add(copy);
            changed.Add(bn);
        }
        if (changed.Count == 0) return null;
        var res = new Dictionary<string, object?>(doc, StringComparer.Ordinal) { ["DrivenParams"] = outList };
        res.Remove("$parent");
        return res;
    }

    /// An entry that holds its bone at <paramref name="place"/> in the base bone. The curves stay, all at zero: whether the
    /// game still places a bone that nothing drives isn't known.
    static Dictionary<string, object?> AtRest(Dictionary<string, object?> entry, Matrix4x4 place)
    {
        Physics.SkeletonMerge.Decompose(place, out _, out var r, out var t);
        var res = new Dictionary<string, object?>(entry, StringComparer.Ordinal)
        {
            ["BaseTranslate"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["X"] = t.X, ["Y"] = t.Y, ["Z"] = t.Z },
            ["BaseRotate"] = new List<object?> { r.X, r.Y, r.Z, r.W },
        };
        foreach (var name in new[] { "BendH", "BendV", "Roll", "TranslateX", "TranslateY", "TranslateZ" })
        {
            if (entry.GetValueOrDefault(name) is not Dictionary<string, object?> channel) continue;
            var still = new Dictionary<string, object?>(channel, StringComparer.Ordinal);
            if (still.ContainsKey("StaticValue")) still["StaticValue"] = 0f;
            if (channel.GetValueOrDefault("InConnections") is List<object?> links) still["InConnections"] = links.Select(l => l is Dictionary<string, object?> link ? Flat(link) : l).ToList();
            res[name] = still;
        }
        return res;

        // points x, y, in-slope, out-slope
        static object? Flat(Dictionary<string, object?> link) =>
            link.GetValueOrDefault("DrivenCurve") is not Dictionary<string, object?> curve || curve.GetValueOrDefault("Data") is not List<object?> data ? link
            : new Dictionary<string, object?>(link, StringComparer.Ordinal) { ["DrivenCurve"] = new Dictionary<string, object?>(curve, StringComparer.Ordinal) { ["Data"] = data.Select((x, i) => i % 4 == 0 ? x : 0f).ToList() } };
    }
}
