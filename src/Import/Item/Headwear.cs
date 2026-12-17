using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Item;

/// A hat, a cap, a helmet or a mask for the head: it replaces one of the game's masks, not a character, and it sits on
/// the crown by its rim instead of lying along the item's length as a sword does.
public static class Headwear
{
    static readonly Regex Word = new(@"(?<![a-z])(hats?|caps?|masks?|helmets?|helms?|hoods?|crowns?|tiaras?|headwear|headgear)(?![a-z])", RegexOptions.IgnoreCase);
    static readonly Regex Ending = new(@"[a-z](hat|cap|mask|helmet)$", RegexOptions.IgnoreCase);
    static readonly Regex Limb = new(@"arm(?!or|our|ature)|elbow|wrist|hand|finger|leg|knee|foot|toe|thigh|calf", RegexOptions.IgnoreCase);
    static readonly Regex Humps = new("(?<=[a-z0-9])(?=[A-Z])");

    /// A name that says so: "Hero Hat", "WpnHeroCap", "linkhat".
    public static bool Named(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name); string split = Humps.Replace(stem.Replace('_', ' '), " ");
        return Word.IsMatch(split) || Ending.IsMatch(stem);
    }

    /// The file is headwear: named as such, and nobody wears it in the file.
    public static bool Is(SourceModel m) => Holds(m) && !Wearer(m);

    /// The whole character is in the file, with the hat on (a round body with feet under it): a character, not a hat.
    public static bool Wearer(SourceModel m) => Holds(m) && Parts(m).Count < m.Meshes.Count;

    /// A hat is in the file: its name or its folder's says so and it has no arms or legs (a character with Cap in the name has).
    public static bool Holds(SourceModel m)
    {
        if (m.Bones.Any(b => Limb.IsMatch(b.Name)) || m.Bones.Count > 40) return false;
        return Named(m.File) || Path.GetDirectoryName(m.File) is { Length: > 0 } d && Named(Path.GetFileName(d) + ".x");
    }

    /// A game model worn on the head: the player's masks (not the ones on a shop's shelf, or other people's).
    public static bool Suits(string romfsPath) => romfsPath.Contains("_Mask_", StringComparison.Ordinal) && romfsPath.Contains("Armor_", StringComparison.Ordinal);

    /// The parts that are the hat. A file that holds its wearer too (a round character with Link's cap on) has one round body
    /// part, feet below it, and the hat reaching over both.
    public static List<MeshData> Parts(SourceModel m)
    {
        if (m.Meshes.Count < 3 || m.Bones.Count > 0) return m.Meshes;
        var box = m.Meshes.Where(x => x.VertexCount > 0).Select(x => (Mesh: x, Lo: x.Positions.Aggregate(Vector3.Min), Hi: x.Positions.Aggregate(Vector3.Max))).ToList();
        if (box.Count < 3) return m.Meshes;
        float lo = box.Min(b => b.Lo.Y), hi = box.Max(b => b.Hi.Y), tall = hi - lo; if (!(tall > 0)) return m.Meshes;
        bool feet = box.Any(b => b.Hi.Y < lo + 0.35f * tall && b.Lo.Y < lo + 0.05f * tall);
        if (!feet) return m.Meshes;
        var top = box.MaxBy(b => b.Hi.Y);
        var keep = box.Where(b => b.Mesh == top.Mesh || b.Lo.Y > lo + 0.5f * tall).Select(b => b.Mesh).ToList();
        return keep.Count < box.Count ? keep : m.Meshes;
    }

    /// Young Link's head under a mask, in the mask's own space (the head's joint at the origin, y up, z ahead): the
    /// middle and width of the hair, and how high a hat's rim sits on it.
    static readonly Vector3 Crown = new(0, 0.092f, 0.012f);
    const float Wide = 0.28f, Over = 1.08f;

    /// The hat on the head: its rim, the lowest part about as wide as the hat gets, round the crown, a little wider than
    /// the hair. The file stands upright and looks ahead as it was made.
    internal static (Matrix4x4 At, float Scale, Vector3 Rim) Seat(IReadOnlyList<Vector3> points)
    {
        var lo = points.Aggregate(Vector3.Min); var hi = points.Aggregate(Vector3.Max); float tall = hi.Y - lo.Y;
        const int Bands = 12; var wide = new (float Lo, float Hi, float Back, float Front)[Bands]; Array.Fill(wide, (float.MaxValue, float.MinValue, float.MaxValue, float.MinValue));
        foreach (var p in points)
        {
            ref var w = ref wide[tall > 0 ? Math.Clamp((int)((p.Y - lo.Y) / tall * Bands), 0, Bands - 1) : 0];
            w = (MathF.Min(w.Lo, p.X), MathF.Max(w.Hi, p.X), MathF.Min(w.Back, p.Z), MathF.Max(w.Front, p.Z));
        }
        float most = wide.Max(w => w.Hi - w.Lo); int at = Array.FindIndex(wide, w => w.Hi - w.Lo >= 0.85f * most); var rim = wide[at];
        // a tail or a veil hangs far behind the rim: its middle is taken from the front, as deep as it is wide
        // and a brim reaches out in front of it: the dome a little higher says where the head is
        var dome = wide[Math.Min(Bands - 1, at + 3)]; float front = dome.Hi - dome.Lo > 0.5f * most ? MathF.Min(rim.Front, dome.Front) : rim.Front;
        float depth = MathF.Min(front - rim.Back, 1.1f * (rim.Hi - rim.Lo));
        var middle = new Vector3((rim.Lo + rim.Hi) / 2, lo.Y + tall * at / Bands, front - depth / 2);
        float scale = most > 1e-6f ? Over * Wide / (rim.Hi - rim.Lo) : 1;
        return (Matrix4x4.CreateTranslation(-middle) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(Crown), scale, middle);
    }
}
