using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Import.Write;

/// Writes the skeleton editor's all-frames edits into a model: its shape at rest becomes the one the preview shows, so
/// every animation shows it. The joints themselves stay where they were: the game's clips store a place for every bone
/// and would pull a moved joint back (ModelSwap.Import), and the skin with it. So a moved joint's skin moves and still
/// bends about the animations' joint; a turned joint is exact for what it carries rigidly (hands, head, ears, hair) and
/// only close for joints that bend below it, which the notes say. Vertices and normals are rewritten in place (every
/// detail level shares them), nothing else is.
public static class JointModelBake
{
    /// The model <paramref name="plain"/> (decompressed BFRES) with the edits made on <paramref name="editedOn"/> (matched
    /// by bone name). Null, with why in <paramref name="notes"/>, when it can't be written.
    public static byte[]? Bake(byte[] plain, PreviewModel editedOn, JointOffsets edits, ICollection<string> notes)
    {
        var model = PreviewModelLoader.Load(plain, editedOn.Name);
        var missing = new List<string>();
        var own = ReferenceEquals(editedOn, model) ? edits : edits.For(editedOn, model, moves: true, missing);
        if (missing.Count > 0) notes.Add($"not in this model: {string.Join(", ", missing)}");
        var pose = own.Apply(model, Pose.Bind(model), null);
        var world = model.World(pose);
        int n = model.Bones.Count;
        var skin = new Matrix4x4[n];
        var still = new bool[n];
        for (int b = 0; b < n; b++)
        {
            skin[b] = model.Bones[b].InverseBind * world[b];
            still[b] = Same(world[b], model.Bones[b].BindWorld);
        }
        if (still.All(s => s)) { notes.Add("no joint has an edit for every frame"); return null; }

        Matrix4x4? Skin(PreviewMesh me, int v)
        {
            var m = default(Matrix4x4); float total = 0; bool any = false;
            for (int k = 0; k < me.Influences; k++)
            {
                float w = me.Weights[v * me.Influences + k]; int b = me.Bones[v * me.Influences + k];
                if (w <= 0 || b < 0 || b >= n) continue;
                m += skin[b] * w; total += w; any |= !still[b];
            }
            return any && total > 0 ? m * (1 / total) : null;
        }
        float far = 0;
        var moved = GearSize.MovedCopy(plain, model, (k, v, was) =>
        {
            if (Skin(model.Meshes[k], v) is not { } m) return was;
            var to = Vector3.Transform(was, m);
            far = MathF.Max(far, Vector3.Distance(was, to));
            return to;
        }, null, null, notes, "joint edits");
        if (moved == null) return null;

        var turned = own.AllEdits.Where(e => e.Value.Turns).Select(e => e.Key).ToHashSet();
        var raw = new PlayerFit.RawModel(moved);
        var img = new BfresImage(moved);
        var used = new HashSet<int>();
        foreach (var sh in raw.Shapes)
        {
            int k = Enumerable.Range(0, model.Meshes.Count).First(i => !used.Contains(i) && model.Meshes[i].Positions.Length == sh.Vertices
                                                                      && (model.Meshes[i].Name == sh.Name || model.Meshes[i].Name.StartsWith(sh.Name + "__", StringComparison.Ordinal)));
            used.Add(k);
            if (turned.Count > 0)
                foreach (var a in new[] { "_n0", "_t0" })
                {
                    if (!sh.Attributes.TryGetValue(a, out var at) || at.Buffer != 0 || at.Format != 0x20e) continue;
                    for (int v = 0; v < sh.Vertices; v++)
                    {
                        if (Skin(model.Meshes[k], v) is not { } m) continue;
                        if (sh.Skin < 2)
                        {
                            // a rigid shape keeps its normals in its bone's space
                            var me = model.Meshes[k]; int b = me.Bones.Length > v * me.Influences ? me.Bones[v * me.Influences] : -1;
                            if (b < 0) continue;
                            m = model.Bones[b].BindWorld * m * model.Bones[b].InverseBind;
                        }
                        Turn(moved, sh.Base + v * sh.Stride + at.Offset, m);
                    }
                }
            Grow(moved, img, sh, far);
        }
        int below = Enumerable.Range(0, n).Count(b => !turned.Contains(b) && ClipBinding.IsMainBody(model.Bones[b].Name) && Vector3.Distance(world[b].Translation, model.Bones[b].BindWorld.Translation) > 0.01f
                                                      && Above(model, b, turned));
        if (below > 0) notes.Add($"{below} joint(s) below a turned joint still bend where the animations have them; for an arm or leg, save the turn into the animations instead");
        return moved;
    }

    static bool Above(PreviewModel m, int b, HashSet<int> of)
    {
        for (int i = m.Bones[b].Parent, guard = 0; i >= 0 && guard < 999; i = m.Bones[i].Parent, guard++) if (of.Contains(i)) return true;
        return false;
    }

    static bool Same(Matrix4x4 a, Matrix4x4 b)
    {
        var d = a - b;
        float s = 0;
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) s = MathF.Max(s, MathF.Abs(d[r, c]));
        return s < 1e-6f;
    }

    /// A stored 10_10_10_2 direction turned by <paramref name="m"/> (its two top bits, a tangent's sign, kept).
    static void Turn(byte[] d, int o, Matrix4x4 m)
    {
        uint x = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o));
        float C(int s) { int c = (int)((x >> s) & 1023); if (c > 511) c -= 1024; return MathF.Max(c / 511f, -1); }
        var was = new Vector3(C(0), C(10), C(20));
        if (was.LengthSquared() < 1e-8f) return;
        var v = Vector3.TransformNormal(was, m);
        if (v.LengthSquared() < 1e-12f) return;
        v = Vector3.Normalize(v);
        static uint P(float f) => (uint)((int)MathF.Round(Math.Clamp(f, -1, 1) * 511) & 1023);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(o), (x & 0xC0000000) | P(v.X) | (P(v.Y) << 10) | (P(v.Z) << 20));
    }

    /// The shape's bounding boxes and spheres grown by the farthest move, so the game never drops it at the screen's edge.
    static void Grow(byte[] d, BfresImage img, PlayerFit.RawModel.Shape sh, float by)
    {
        int box = img.Ptr(sh.Header + 56), sphere = img.Ptr(sh.Header + 64), lods = d[sh.Header + 91];
        // a box per sub-mesh and one per level, centre then half size; the spheres follow: one per bone, or per level
        int boxes = sphere > box && (sphere - box) / 24 is var between && between >= lods * 2 && between <= lods * 64 ? between : lods * 2;
        int spheres = sh.Palette.Length > 0 ? sh.Palette.Length : lods;
        void Add(int o)
        {
            float was = BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o));
            if (float.IsFinite(was) && was >= 0 && was < 1e4f) BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(o), was + by);
        }
        if (box > 0) for (int i = 0; i < boxes; i++) for (int c = 0; c < 3; c++) Add(box + i * 24 + 12 + 4 * c);
        if (sphere > 0) for (int i = 0; i < spheres; i++) Add(sphere + i * 16 + 12);
    }
}
