namespace OotModStudio.Import.Rig;

/// Whether a file has a body at all. Its bones can all be there (a face exported with the whole skeleton) while nothing
/// but the head has a model: then "100 % of the body mapped" says nothing.
public static class BodyParts
{
    static readonly (string Name, Part[] Slots)[] Groups =
    [
        ("body", [Part.Hips, Part.Spine]),
        ("arms", [Part.UpperArm, Part.Forearm, Part.Hand]),
        ("legs", [Part.Thigh, Part.Calf, Part.Foot]),
    ];

    /// The groups (body, arms, legs) no vertex of the included parts follows.
    public static List<string> Empty(ImportPlan plan)
    {
        const int K = MeshData.MaxInfluences;
        var bones = plan.Target.Bones;
        var used = new bool[bones.Count];
        foreach (var m in plan.Fitted.Meshes.Where(plan.Included))
            for (int v = 0; v < m.VertexCount; v++)
                for (int k = 0; k < K && v * K + k < m.Weights.Length; k++)
                    if (m.Weights[v * K + k] >= 0.5f && m.BoneIndices[v * K + k] is >= 0 and var b && b < used.Length) used[b] = true;
        var res = new List<string>();
        foreach (var (name, slots) in Groups)
        {
            var mine = Enumerable.Range(0, bones.Count).Where(i => RigSlots.ByTarget.TryGetValue(bones[i].Name, out var e) && slots.Contains(e.Slot.Part)).ToList();
            if (mine.Count > 0 && !mine.Any(i => used[i])) res.Add(name);
        }
        return res;
    }

    /// What to say when a file has no body, or hardly one; null when it has (a long dress without legs is a body).
    public static string? Missing(ImportPlan plan)
    {
        if (plan.Item != null || plan.Fitted.Meshes.Count == 0) return null;
        var empty = Empty(plan);
        if (empty.Count < 2) return null;
        return empty.Count == 3 ? "This file has no body: nothing follows the body, arms or legs. The character would be a floating head in game. Choose the file with the whole model."
            : $"This file has nothing on the {string.Join(" or ", empty)}. Those parts of the character would be missing in game.";
    }
}
