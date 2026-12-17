using System.Numerics;

namespace OotModStudio.Import.Item;

/// Does a 3D file look like a prop (a sword, a shield, a mask) rather than a character? Used only to ASK: a file that
/// looks like one never opens the character import screen silently (it would be written as the character's body).
/// The rule (any unit, the file's own scale):
///   rigged like a character = at least 2 bones AND skin weights that spread over 2+ bones;
///   prop-shaped = long and thin (longest side ≥ 3× the next), or flat (thinnest side ≤ 15% of the longest),
///                 or small (longest side under 1.2 file units, i.e. a metre-scale file shorter than a child);
///   a prop = NOT rigged like a character AND prop-shaped.
/// An unrigged character (a statue, a T-pose with no armature) is wide and not flat, so it isn't called a prop.
public static class PropClassifier
{
    public sealed record Verdict(bool LooksLikeProp, int Bones, int SkinnedBones, Vector3 Size, string Why);

    public static Verdict Classify(SourceModel m)
    {
        var used = new HashSet<int>();
        foreach (var mesh in m.Meshes)
            for (int i = 0; i < mesh.Weights.Length && i < mesh.BoneIndices.Length; i++)
                if (mesh.Weights[i] > 0.01f) used.Add(mesh.BoneIndices[i]);
        var size = Size(m);
        float[] s = [size.X, size.Y, size.Z];
        Array.Sort(s);
        float longest = s[2], next = s[1], thinnest = s[0];
        int own = m.AutoRigged ? 0 : m.Bones.Count;   // a skeleton the app made says nothing about the file
        bool rigged = own >= 2 && used.Count >= 2;
        bool longThin = longest > 0 && next > 0 && longest >= 3 * next;
        bool flat = longest > 0 && thinnest <= 0.15f * longest;
        bool small = longest > 0 && longest < 1.2f;
        bool prop = !rigged && (longThin || flat || small);
        if (Headwear.Wearer(m)) return new(false, own, own == 0 ? 0 : used.Count, size, "it is a whole character with a hat on");
        if (Headwear.Is(m)) return new(true, own, own == 0 ? 0 : used.Count, size, "its name says it is worn on the head, and it has no arms or legs; it can take the place of one of the masks");
        string shape = longThin ? "long and thin" : flat ? "flat" : small ? "small" : "body-sized";
        string why = rigged
            ? $"it has a skeleton ({m.Bones.Count} bones) with skin weights on {used.Count} of them, like a character"
            : $"it has {(own <= 1 ? (own == 0 ? "no skeleton" : "only one bone") : "bones but no skin weights")} and is {shape}";
        return new(prop, own, own == 0 ? 0 : used.Count, size, why);
    }

    public static Vector3 Size(SourceModel m)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var mesh in m.Meshes) foreach (var p in mesh.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return max.X >= min.X ? max - min : Vector3.Zero;
    }
}
