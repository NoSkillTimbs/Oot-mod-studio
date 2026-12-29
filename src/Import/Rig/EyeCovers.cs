using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Face;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Guilty Gear Strive's heads may carry a shaded piece of skin in front of the open eyes ("H_eyemask_dark"), which that game
/// shows in some expressions and moves away in the others. At rest it hides the eyes, so the character never had any.
/// The joint's name alone says too little: a mask, a blindfold or a visor may hang on such a joint and is worn. So the piece
/// must also hide both of the model's eyes from the front and have the colour of the face's own skin. A fringe, lids, lashes,
/// glasses and an eye patch fail one of these; so does a file whose pictures can't be read, and then all stays.
static class EyeCovers
{
    static readonly Regex Cover = new("eye(?!lid|lash|brow).*(mask|cover|dark|hide)", RegexOptions.IgnoreCase), Eye = new("pupil|iris|hitomi|eye_?ball|eye_?base", RegexOptions.IgnoreCase), Skin = new("eye_?lid|cheek|nose|jaw|lip|mouth", RegexOptions.IgnoreCase);

    /// The share of the eyes hidden, and how far a channel (0..1) of the piece's colour may be from the skin's.
    const float Hidden = 0.9f, Alike = 0.06f;

    /// The triangles that are such a cover, by mesh.
    public static List<(int Mesh, HashSet<int> Tris)> Of(SourceModel src)
    {
        const int K = MeshData.MaxInfluences; var none = new List<(int, HashSet<int>)>();
        bool[] cover = [.. src.Bones.Select(b => Cover.IsMatch(b.Name))]; if (!cover.Contains(true)) return none;
        bool[] eye = [.. src.Bones.Select((b, i) => !cover[i] && Eye.IsMatch(b.Name))], skin = [.. src.Bones.Select((b, i) => !cover[i] && !eye[i] && Skin.IsMatch(b.Name))];
        var eyes = new List<Vector3>(); var found = new List<(int Mesh, List<int> Tris)>();
        for (int i = 0; i < src.Meshes.Count; i++)
        {
            var m = src.Meshes[i]; if (src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) || src.HiddenInFile.Contains(src.ObjectOf(m.Name)) || m.Weights.Length < m.VertexCount * K) continue;
            foreach (var p in PropParts.Islands(m))
            {
                if (Share(m, p, cover) > 0.8f) found.Add((i, p));
                else if (Share(m, p, eye) > 0.8f) foreach (int t in p) { var (a, b, c) = Tri(m, t); if (Vector3.Cross(b - a, c - a).Z > 0) eyes.Add((a + b + c) / 3); }
            }
        }
        if (found.Count == 0 || eyes.Count < 4) return none;
        float mid = (eyes.Min(e => e.X) + eyes.Max(e => e.X)) / 2; var by = eyes.GroupBy(e => e.X > mid).ToList(); if (by.Count < 2) return none;
        var over = found.Where(f => eyes.Any(e => Before(f, e))).ToList(); if (!by.All(side => side.Count(e => over.Any(f => Before(f, e))) > Hidden * side.Count())) return none;
        var alike = over.Where(f => SkinColoured(f.Mesh, f.Tris)).ToList(); if (alike.Count < over.Count) return none;
        return [.. alike.GroupBy(f => f.Mesh).Select(g => (g.Key, g.SelectMany(f => f.Tris).ToHashSet()))];

        bool Before((int Mesh, List<int> Tris) f, Vector3 e)
        {
            foreach (int t in f.Tris)
            {
                var (p, q, r) = Tri(src.Meshes[f.Mesh], t); float d = (q.X - p.X) * (r.Y - p.Y) - (r.X - p.X) * (q.Y - p.Y); if (MathF.Abs(d) < 1e-12f) continue;
                float u = ((e.X - p.X) * (r.Y - p.Y) - (r.X - p.X) * (e.Y - p.Y)) / d, v = ((q.X - p.X) * (e.Y - p.Y) - (e.X - p.X) * (q.Y - p.Y)) / d;
                if (u >= 0 && v >= 0 && u + v <= 1 && p.Z + (q.Z - p.Z) * u + (r.Z - p.Z) * v > e.Z) return true;
            }
            return false;
        }

        // against the face's lids, cheeks, nose and mouth; which way up the picture is read is the way that has their skin more even
        bool SkinColoured(int mesh, List<int> tris)
        {
            var m = src.Meshes[mesh]; var own = tris.SelectMany(t => Enumerable.Range(0, 3).Select(c => (mesh, (int)m.Indices[t * 3 + c]))).Distinct().ToList(); var face = new List<(int, int)>();
            for (int i = 0; i < src.Meshes.Count; i++)
            {
                var x = src.Meshes[i]; if (src.LooseParts.ContainsKey(src.ObjectOf(x.Name)) || src.HiddenInFile.Contains(src.ObjectOf(x.Name)) || x.Weights.Length < x.VertexCount * K) continue;
                for (int v = 0; v < x.VertexCount; v++) if (On(x, v, skin) > 0.5f) face.Add((i, v));
            }
            if (face.Count < 10) return false;
            var (want, wide) = Colour(face, false); var (other, wider) = Colour(face, true); bool flip = wider < wide; if (flip) want = other; if (want.X < 0) return false;
            var d = Vector3.Abs(Colour(own, flip).Mid - want); return MathF.Max(d.X, MathF.Max(d.Y, d.Z)) < Alike;
        }

        // the middle colour of some corners and how far they are from it; -1 without a picture
        (Vector3 Mid, float Wide) Colour(List<(int Mesh, int V)> of, bool flip)
        {
            var img = of.Select(x => x.Mesh).Distinct().ToDictionary(i => i, i => src.Meshes[i].Material is >= 0 and var k && k < src.Materials.Count ? FaceTransplantColour.ImageOf(src.Materials[k], _ => null) : null);
            var c = of.Where(x => img[x.Mesh] != null && x.V < src.Meshes[x.Mesh].Uv0.Length).Select(x => FaceTransplantColour.Texel(img[x.Mesh]!, src.Meshes[x.Mesh].Uv0[x.V], flip)).Select(t => new Vector3(t.X, t.Y, t.Z)).ToList();
            if (c.Count < 0.5f * of.Count) return (new(-1), float.MaxValue);
            float Mid(Func<Vector3, float> f) => c.Select(f).Order().ElementAt(c.Count / 2); var mid = new Vector3(Mid(v => v.X), Mid(v => v.Y), Mid(v => v.Z)); return (mid, c.Average(v => Vector3.Distance(v, mid)));
        }
    }

    static (Vector3, Vector3, Vector3) Tri(MeshData m, int t) => (m.Positions[m.Indices[t * 3]], m.Positions[m.Indices[t * 3 + 1]], m.Positions[m.Indices[t * 3 + 2]]);

    static float On(MeshData m, int v, bool[] of) { const int K = MeshData.MaxInfluences; float s = 0; for (int k = 0; k < K; k++) if (m.BoneIndices[v * K + k] is >= 0 and var b && b < of.Length && of[b]) s += m.Weights[v * K + k]; return s; }

    static float Share(MeshData m, List<int> tris, bool[] of) { var at = tris.SelectMany(t => Enumerable.Range(0, 3).Select(c => (int)m.Indices[t * 3 + c])).Distinct().ToList(); return at.Sum(v => On(m, v, of)) / at.Count; }
}
