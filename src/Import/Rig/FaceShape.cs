using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// What a model's eyes are made of.
public enum EyeKind
{
    /// Nothing but the face's texture: they can't blink, and nothing is pulled about to make them.
    Drawn,
    /// Pieces of their own with nothing to close them: the face is taken as it is and stays still.
    Still,
    /// Pieces of their own with a single lid bone each: they close to a line.
    Pieces,
    /// Behind lids with bones of their own (<see cref="FaceBoneMap.Lids"/>).
    Lids,
}

/// A face read from its shape, where its bones don't tell the game's expressions enough: the eye pieces of models with
/// one lid bone. The pieces' corners are given
/// to the game's upper and lower lid by how far each has to go to the line the lids meet on, so an eye shuts where it is
/// and the cheek and brow stay out of it; the skin that borders a piece goes with it, so no hole opens.
public sealed class FaceShape
{
    const int K = MeshData.MaxInfluences;
    /// How much of the way the game's upper lid goes in a blink; the lower one comes up the rest.
    const float UpperPart = Swap.CutsceneRetarget.UpperLidPart;

    public EyeKind Eyes { get; private init; }
    public string Summary => Eyes switch
    {
        EyeKind.Lids => "eyes: behind lids with their own bones; they blink",
        EyeKind.Still => "eyes: no eyelids to move; the face stays as it was made",
        EyeKind.Pieces => "eyes: pieces of their own with one lid bone each; they close to a line when the character blinks",
        _ => "eyes: drawn on the face, not modelled; they don't blink",
    };

    /// Where the game's face bones go (the file's space).
    internal Dictionary<string, Vector3> Joints { get; } = new(StringComparer.Ordinal);
    internal int Head { get; private init; } = -1;
    readonly Dictionary<(int, int, int), (int Lid, float Share)> _at = [];
    float _cell = 1;

    (int, int, int) Cell(Vector3 p) => ((int)MathF.Round(p.X / _cell), (int)MathF.Round(p.Y / _cell), (int)MathF.Round(p.Z / _cell));

    /// The game lid a corner of the mesh goes with and how much of its way; false: the bones decide.
    internal bool Takes(Vector3 p, out int lid, out float share)
    {
        lid = -1; share = 0; if (_at.Count == 0 || !_at.TryGetValue(Cell(p), out var x)) return false;
        (lid, share) = x; return true;
    }

    static readonly Regex EyeName = new(@"(?<![a-z])(eyes?|eyeballs?|ball|iris|pupils?|hitomi)(?![a-z])", RegexOptions.IgnoreCase);
    static readonly Regex NotEye = new("brow|mayu|shadow|socket|hair|glass|patch|mask", RegexOptions.IgnoreCase);

    internal static FaceShape? Of(SourceModel src, int[] s2t, PreviewModel target, FaceBoneMap.LidRows? rows)
    {
        int tHead = target.Bone("Head"), n = src.Bones.Count; if (tHead < 0 || target.Bone("Eyelid_Up_Mid_L") < 0 || n == 0) return null;
        int head = Array.IndexOf(s2t, tHead); if (head < 0) return null;
        var under = new bool[n]; for (int i = 0; i < n; i++) for (int b = i, c = 0; b >= 0 && c++ <= n; b = src.Bones[b].Parent) if (b == head) { under[i] = true; break; }
        // the head's corners, and which are eye pieces
        var all = new List<Vector3>(); var eyes = new List<Vector3>(); var lidSkin = new List<(Vector3 P, float W)>(); var parts = new List<(string Name, List<Vector3> Pts, int Tris)>();
        foreach (var m in src.Meshes)
        {
            if (m.Weights.Length < m.VertexCount * K || src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) || src.HiddenInFile.Contains(src.ObjectOf(m.Name))) continue;
            string name = m.Name + " " + (m.Material >= 0 && m.Material < src.Materials.Count ? src.Materials[m.Material].Name : "");
            var on = new List<Vector3>(); int off = 0;
            for (int v = 0; v < m.VertexCount; v++)
            {
                float h = 0, e = 0, l = 0; for (int k = 0; k < K; k++) if (m.Weights[v * K + k] is > 0 and var w && m.BoneIndices[v * K + k] is >= 0 and var b && b < n) { if (under[b]) h += w; if (under[b] && FaceBoneMap.RoleOf(src.Bones[b].Name).Item1 is "Eyeball") e += w; if (under[b] && FaceBoneMap.RoleOf(src.Bones[b].Name).Item1 is "Lid" or "UpperLid" or "LowerLid" or "Lash") l += w; }
                if (h < 0.5f) { off++; continue; }
                all.Add(m.Positions[v]); on.Add(m.Positions[v]); if (e > 0.5f) eyes.Add(m.Positions[v]); else if (l > 0.05f) lidSkin.Add((m.Positions[v], l));
            }
            if (on.Count > 0 && off == 0) parts.Add((name, on, m.TriangleCount));
        }
        if (all.Count == 0) return null;
        if (rows != null) return new FaceShape { Eyes = EyeKind.Lids, Head = head };
        Vector3 lo = all.Aggregate(Vector3.Min), hi = all.Aggregate(Vector3.Max); float cx = src.Bones[head].BindWorld.Translation.X;
        bool Small(List<Vector3> p) { var d = p.Aggregate(Vector3.Max) - p.Aggregate(Vector3.Min); return d.Y < 0.35f * (hi.Y - lo.Y) && d.Length() < 0.9f * (hi - lo).Length(); }
        if (eyes.Count == 0)
            foreach (var p in parts.Where(p => EyeName.IsMatch(p.Name.Replace('_', ' ')) && !NotEye.IsMatch(p.Name) && Small(p.Pts))) eyes.AddRange(p.Pts);
        var f = new FaceShape { Head = head, Eyes = eyes.Count < 6 ? EyeKind.Drawn : lidSkin.Count == 0 ? EyeKind.Still : EyeKind.Pieces, _cell = MathF.Max(1e-7f, 2e-4f * (hi.Y - lo.Y)) };
        if (f.Eyes != EyeKind.Pieces) return f;
        foreach (int side in new[] { 1, -1 })
        {
            var e = eyes.Where(p => (p.X - cx) * side > 0).ToList(); if (e.Count < 3) continue;
            string s = side > 0 ? "_L" : "_R"; int up = target.Bone("Eyelid_Up_Mid" + s), down = target.Bone("Eyelid_Down_Mid" + s); if (up < 0 || down < 0) continue;
            Vector3 a = e.Aggregate(Vector3.Min), b = e.Aggregate(Vector3.Max); float gap = b.Y - a.Y, meet = a.Y + (1 - UpperPart) * gap; if (gap <= 0) continue;
            // the one lid bone of such an eye carries the brow along: only its skin by the eye shuts, less the further off
            foreach (var (p, w) in lidSkin.Where(x => (x.P.X - cx) * side > 0))
            {
                float off = MathF.Max(0, MathF.Max(a.X - p.X, p.X - b.X)) / gap, over = MathF.Max(0, p.Y - b.Y) / gap, under_ = MathF.Max(0, a.Y - p.Y) / gap;
                float deep = MathF.Max(0, MathF.Max(a.Z - p.Z, p.Z - b.Z) - 0.3f * gap) / gap;
                float near = Math.Clamp(1 - deep / 0.7f, 0, 1) * Math.Clamp(1 - off / 0.8f, 0, 1) * Math.Clamp(1 - over / 0.9f, 0, 1) * Math.Clamp(1 - under_ / 0.5f, 0, 1);
                f._at[f.Cell(p)] = p.Y >= meet ? (up, near * Math.Clamp((p.Y - meet) / (b.Y - meet), 0, 1)) : (down, near * Math.Clamp((meet - p.Y) / (meet - a.Y), 0, 1));
            }
            foreach (var p in e) f._at[f.Cell(p)] = p.Y >= meet ? (up, (p.Y - meet) / (b.Y - meet)) : (down, (meet - p.Y) / (meet - a.Y));
            var mid = (a + b) / 2; f.Joints["Eyelid_Up_Mid" + s] = mid with { Y = b.Y }; f.Joints["Eyelid_Down_Mid" + s] = mid with { Y = a.Y, Z = mid.Z - Swap.CutsceneRetarget.LidOut * gap };   // shut in place: the eye itself closes, no lid has to pass over it
            f.Joints["Eyeball_Root" + s] = mid;
        }
        return f;
    }
}
