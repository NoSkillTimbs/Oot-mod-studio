using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Check;

/// How much of one part shows a hole where the game draws only one side of its surface.
/// <paramref name="Mesh"/>: the part's place in the measured model. <paramref name="ToViewer"/>: from the model toward
/// the eye, in the direction that shows the most of it.
public sealed record SeeThroughPart(int Mesh, string Name, int HolePixels, int Pixels, Vector3 ToViewer)
{
    public float Share => Pixels == 0 ? 0 : HolePixels / (float)Pixels;
    public string Key => "seethrough:" + Name;
    /// The hole pixels by what the game draws there instead: something further back or nothing at all (<see cref="Deep"/>), a
    /// surface of the part's own material close behind (a strand's other face), or another's (a lining under its cloth, the scalp).
    public int Deep { get; init; }
    public int NearOwn { get; init; }
    public int NearOther { get; init; }
    /// The part's triangles whose holes are mostly <see cref="Deep"/> ones (not only from a slant), by their place in the measured level's list.
    public IReadOnlySet<int> DeepTriangles { get; init; } = new HashSet<int>();
    /// Where on the body the holes are, in plain words ("neck", "left arm"), from the bones that area hangs on; empty: unknown.
    public string Where { get; init; } = "";
    public string Text => Where.Length == 0 ? $"\u201c{Name}\u201d will be see-through in game: its surface faces inward."
        : $"Part of the {Where} will be see-through in game: the surface there faces inward (\u201c{Name}\u201d).";
}

/// Finds the holes a model will show in game, without a graphics card: the model is drawn from all round into a small
/// picture, and a pixel whose nearest surface the game doesn't draw from that side is a hole. Cut-out pixels of an
/// image are taken as solid.
public static class SeeThrough
{
    /// A part is warned about when more than this share of what is seen of it is a hole (the game's own characters reach 2.5%).
    public const float Limit = 0.10f;
    /// Parts with fewer hole pixels than this (over all directions) are specks nobody sees.
    public const int MinPixels = 150;
    const int Size = 160;
    /// Close behind: within this share of the figure's size (1.7 cm on a person).
    const float Near = 0.01f;

    /// The six sides and the eight corners, each pointing from the model toward the eye.
    static readonly Vector3[] Directions = MakeDirections();

    static Vector3[] MakeDirections()
    {
        var d = new List<Vector3> { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
        for (int i = 0; i < 8; i++) d.Add(Vector3.Normalize(new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
        return [.. d];
    }

    /// The parts that are warned about, worst first.
    public static List<SeeThroughPart> Flagged(IEnumerable<SeeThroughPart> parts) =>
        [.. parts.Where(p => p.HolePixels >= MinPixels && p.Share > Limit).OrderByDescending(p => p.HolePixels)];

    /// Every drawn part's share of holes, as the model stands at rest: in pictures of <paramref name="size"/> pixels, at a level of detail.
    public static List<SeeThroughPart> Measure(PreviewModel model, int size = Size, int level = 0)
    {
        var meshes = model.Meshes;
        var tris = new List<(int Mesh, int A, int B, int C)>();
        var points = new List<Vector3>(); var place = new List<int>();   // of each triangle, in its part's list
        var hidden = HiddenBones(model);
        for (int m = 0; m < meshes.Count; m++)
        {
            var x = meshes[m];
            if (!x.Visible || Faces(model, m) == DrawnFaces.None) continue;
            int at = points.Count;
            points.AddRange(x.Positions);
            var corners = x.IndicesAt(level);
            for (int i = 0; i + 2 < corners.Length; i += 3)
            {
                int a = (int)corners[i];
                int bone = a * x.Influences < x.Bones.Length ? x.Bones[a * x.Influences] : -1;
                if (bone >= 0 && bone < hidden.Length && hidden[bone]) continue;   // another form of the body, not shown
                place.Add(i / 3);
                tris.Add((m, at + a, at + (int)corners[i + 1], at + (int)corners[i + 2]));
            }
        }
        if (tris.Count == 0) return [];

        var holes = new int[Directions.Length][];
        var seen = new int[Directions.Length][];
        var byTriangle = new int[Directions.Length][];   // hole pixels of each triangle
        var behind = new int[Directions.Length][,]; var deep = new int[Directions.Length][];
        Parallel.For(0, Directions.Length, d => (holes[d], seen[d], byTriangle[d], behind[d], deep[d]) = Draw(model, Directions[d], points, tris, size));

        // each part's hole pixels by body region, from the bone that carries the triangle's first corner the most
        var regions = new Dictionary<string, int>?[meshes.Count];
        var first = new int[meshes.Count];
        for (int m = 0, at = 0; m < meshes.Count; m++)
        {
            first[m] = at;
            if (meshes[m].Visible && Faces(model, m) != DrawnFaces.None) at += meshes[m].Positions.Length;
        }
        for (int t = 0; t < tris.Count; t++)
        {
            int n = 0;
            for (int d = 0; d < Directions.Length; d++) n += byTriangle[d][t];
            if (n == 0) continue;
            var (m, a, _, _) = tris[t];
            string where = Region(model, Bone(meshes[m], a - first[m]));
            if (where.Length == 0) continue;
            var sum = regions[m] ??= new Dictionary<string, int>(StringComparer.Ordinal);
            sum[where] = sum.GetValueOrDefault(where) + n;
        }

        var gone = new HashSet<int>?[meshes.Count];
        for (int t = 0; t < tris.Count; t++)
            if (deep.Sum(d => d[t]) * 2 > byTriangle.Sum(d => d[t])) (gone[tris[t].Mesh] ??= []).Add(place[t]);
        var list = new List<SeeThroughPart>();
        for (int m = 0; m < meshes.Count; m++)
        {
            int h = 0, s = 0, worst = 0;
            for (int d = 0; d < Directions.Length; d++)
            {
                h += holes[d][m]; s += seen[d][m];
                if (holes[d][m] > holes[worst][m]) worst = d;
            }
            if (s > 0) list.Add(new SeeThroughPart(m, meshes[m].Name, h, s, Directions[worst]) { Where = Words(regions[m]), Deep = Sum(m, 0), NearOwn = Sum(m, 1), NearOther = Sum(m, 2), DeepTriangles = gone[m] ?? [] });
        }
        return list;

        int Sum(int m, int k) { int n = 0; foreach (var b in behind) n += b[m, k]; return n; }
    }

    /// The one region, or two when the second has at least half as much.
    static string Words(Dictionary<string, int>? regions)
    {
        if (regions == null) return "";
        var top = regions.OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal).Take(2).ToList();
        return top.Count == 2 && top[1].Value * 2 >= top[0].Value ? $"{top[0].Key} and {top[1].Key}" : top[0].Key;
    }

    /// The bone with the most weight on a vertex; -1: none.
    static int Bone(PreviewMesh m, int v)
    {
        int best = -1; float most = 0;
        for (int j = 0; j < m.Influences && v * m.Influences + j < m.Bones.Length; j++)
            if (m.Weights[v * m.Influences + j] > most) { most = m.Weights[v * m.Influences + j]; best = m.Bones[v * m.Influences + j]; }
        return best;
    }

    /// A bone's body region in plain words; a helper or unknown bone takes its parent's. Empty: none found.
    internal static string Region(PreviewModel model, int bone)
    {
        for (int i = bone, steps = 0; i >= 0 && i < model.Bones.Count && steps < 64; i = model.Bones[i].Parent, steps++)
        {
            string name = model.Bones[i].Name;
            string side = name.EndsWith("_L", StringComparison.Ordinal) ? "left " : name.EndsWith("_R", StringComparison.Ordinal) ? "right " : "";
            bool Is(params string[] starts) => starts.Any(w => name.StartsWith(w, StringComparison.OrdinalIgnoreCase));
            if (Is("Hair")) return "hair";
            if (Is("Neck")) return "neck";
            if (Is("Head", "Face", "Jaw", "Eye", "Mouth")) return "head";
            if (Is("Clavicle")) return side + "shoulder";
            if (Is("Arm", "Elbow")) return side + "arm";
            if (Is("Wrist", "Hand", "Finger", "Thumb")) return side + "hand";
            if (Is("Leg", "Knee")) return side + "leg";
            if (Is("Ankle", "Foot", "Toe")) return side + "foot";
            if (Is("Spine_1")) return "belly";
            if (Is("Spine", "Chest")) return "chest";
            if (Is("Waist", "Pelvis", "Hip", "Skl_Root")) return "hips";
        }
        return "";
    }

    static DrawnFaces Faces(PreviewModel model, int mesh)
    {
        int i = model.Meshes[mesh].Material;
        return i >= 0 && i < model.Materials.Count ? model.Materials[i].Faces : DrawnFaces.Both;
    }

    static bool[] HiddenBones(PreviewModel model)
    {
        var names = model.DefaultHidden.ToHashSet(StringComparer.Ordinal);
        var hidden = new bool[model.Bones.Count];
        for (int i = 0; i < hidden.Length; i++)
        {
            int p = model.Bones[i].Parent;
            hidden[i] = names.Contains(model.Bones[i].Name) || (p >= 0 && p < i && hidden[p]);
        }
        return hidden;
    }

    /// One direction's picture: per part, the pixels where it is nearest and how many of those are holes.
    static (int[] Holes, int[] Seen, int[] ByTriangle, int[,] Behind, int[] Deep) Draw(PreviewModel model, Vector3 toViewer, List<Vector3> points, List<(int Mesh, int A, int B, int C)> tris, int size)
    {
        var right = Vector3.Normalize(Vector3.Cross(MathF.Abs(toViewer.Y) > 0.99f ? -Vector3.UnitZ : Vector3.UnitY, toViewer));
        var up = Vector3.Cross(toViewer, right);
        var p = new Vector3[points.Count];   // x, y on the picture; z toward the eye
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var (_, a, b, c) in tris)
            foreach (int v in (ReadOnlySpan<int>)[a, b, c])
            {
                p[v] = new Vector3(Vector3.Dot(points[v], right), Vector3.Dot(points[v], up), Vector3.Dot(points[v], toViewer));
                min = Vector3.Min(min, p[v]); max = Vector3.Max(max, p[v]);
            }
        float extent = MathF.Max(MathF.Max(max.X - min.X, max.Y - min.Y), 1e-6f);
        float scale = (size - 2) / extent, tie = extent * 1e-4f;
        var depth = new float[size * size]; var owner = new int[size * size]; var hole = new bool[size * size]; var front = new int[size * size];
        var drawn = new float[size * size]; var shows = new int[size * size]; Array.Fill(drawn, float.MinValue); Array.Fill(shows, -1);   // the nearest surface the game draws
        Array.Fill(depth, float.MinValue); Array.Fill(owner, -1);
        for (int t = 0; t < tris.Count; t++)
        {
            var (mesh, ia, ib, ic) = tris[t];
            Vector3 a = p[ia], b = p[ib], c = p[ic];
            float ax = (a.X - min.X) * scale + 1, ay = (a.Y - min.Y) * scale + 1;
            float bx = (b.X - min.X) * scale + 1, by = (b.Y - min.Y) * scale + 1;
            float cx = (c.X - min.X) * scale + 1, cy = (c.Y - min.Y) * scale + 1;
            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (MathF.Abs(area) < 1e-9f) continue;
            // counter-clockwise on the picture = the front toward the eye
            bool away = area < 0;
            bool isHole = Faces(model, mesh) switch { DrawnFaces.Front => away, DrawnFaces.Back => !away, _ => false };
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx)))), x1 = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy)))), y1 = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float wa = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area;
                    float wb = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area;
                    float wc = 1 - wa - wb;
                    if (wa < -1e-5f || wb < -1e-5f || wc < -1e-5f) continue;
                    float z = wa * a.Z + wb * b.Z + wc * c.Z;
                    int at = y * size + x;
                    if (!isHole && z > drawn[at]) { drawn[at] = z; shows[at] = mesh; }
                    // two surfaces in the same place (a doubled sheet): the one the game draws wins
                    if (z > depth[at] + tie || (z >= depth[at] - tie && hole[at] && !isHole)) { depth[at] = z; owner[at] = mesh; hole[at] = isHole; front[at] = t; }
                }
        }
        var holes = new int[model.Meshes.Count]; var seen = new int[model.Meshes.Count];
        var byTriangle = new int[tris.Count]; var behind = new int[model.Meshes.Count, 3]; var deep = new int[tris.Count];
        for (int i = 0; i < owner.Length; i++)
        {
            int m = owner[i];
            if (m < 0) continue;
            seen[m]++;
            if (!hole[i]) continue;
            holes[m]++; byTriangle[front[i]]++;
            bool far = shows[i] < 0 || depth[i] - drawn[i] > extent * Near;
            behind[m, far ? 0 : model.Meshes[shows[i]].Material == model.Meshes[m].Material ? 1 : 2]++;
            if (far) deep[front[i]]++;
        }
        return (holes, seen, byTriangle, behind, deep);
    }
}
