using System.Numerics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Build;

/// Skin weights for a model read from N64 display lists (a .zobj, a play-as pak, a Ship of Harkinian pack): each N64
/// limb is one rigid piece, and this game bends joints the N64 skeleton has none for. Rule:
///  * a limb (thigh, shin, foot, upper arm, forearm) stays rigid on its own bone, which keeps its volume, and blends
///    only across the joints it meets: over a band centred on the N64 seam ring where it meets the limb above (which
///    can be slanted: the armpit lies 14 cm lower than the top of the shoulder), as wide as the limb's median radius,
///    between the two sides of that joint only (its own bone and the weights of the limb above). The weights in a band
///    are a function of the position alone, so the two copies of a seam vertex (one per limb) get the same weights and
///    the seam cannot open in any pose. Where two bands reach (the crotch) a point follows the nearer limb only, so no
///    leg takes the other leg's weight;
///  * the trunk (pelvis, torso) follows the game's own trunk weights (the nearest game vertex), restricted to the trunk
///    bones and the bones between the trunk and the limbs (spine, clavicles, neck), so the shoulders follow Spine_2 and
///    the clavicles; weights of the game's cloth chains (skirt, belt, sleeves) count as the body bone they hang from;
///  * the head and hands stay rigid (the face rig and fingers would bend a face and fists drawn on one piece): the band
///    at the neck and wrists lies wholly on the trunk / forearm side.
/// Round 2 copied the game's weights to the limbs as well: an N64 thigh took Link's tunic skirt weights (folded onto
/// Waist) on half its vertices, so walking the thigh flattened into a sheet. No limb vertex takes a weight from a game
/// vertex here, so no cloth, helper or other-side weight can reach it.
internal static class N64JointWeights
{
    const int K = MeshData.MaxInfluences;
    const float Cell = 0.02f, Reach = 0.06f, MaxReach = 0.24f;

    internal sealed record Result(List<MeshData> Parts, int Rigid, int Banded, int Trunk, int Joints);

    sealed class Joint
    {
        public required string Child, Parent;
        public required int ChildBone;
        public required Vector3 At, Axis;
        public required float Half, Radius;
        public required bool ChildRigid;
        /// The game's helper bone at this joint (Ph_Knee, Ph_Leg_Support, Ph_Elbow: turned by the game about half the
        /// bend to keep the joint's volume), or -1.
        public int Helper = -1;
        /// The seam ring: each seam vertex's direction around the axis and its distance along it from At (a shoulder
        /// ring is slanted: the armpit lies lower than the top of the shoulder).
        public (Vector3 Dir, float Along)[] Ring = [];

        /// How far along the axis the seam lies in the direction of a point (At when there is no seam).
        public float SeamAt(Vector3 p)
        {
            if (Ring.Length == 0) return 0;
            var d = p - At; var perp = d - Vector3.Dot(d, Axis) * Axis;
            if (perp.LengthSquared() < 1e-8f) return Ring.Average(r => r.Along);
            perp = Vector3.Normalize(perp);
            float sw = 0, sa = 0;
            foreach (var (dir, along) in Ring)
            {
                float w = MathF.Max(0, Vector3.Dot(perp, dir)); w = w * w * w * w + 1e-3f;
                sw += w; sa += w * along;
            }
            return sa / sw;
        }
    }
    /// Helper bones in the bands (scratch switch for measuring; on).
    internal static bool UseHelpers = true;
    /// The two copies of a seam vertex weighted at one point (<see cref="SeamPoints"/>; scratch switch for measuring; on).
    [ThreadStatic] internal static bool KeepSeamCopiesApart;

    /// The game's volume helper at the joint between <paramref name="parent"/> and <paramref name="child"/>: a Ph_ bone
    /// under either of them within 5 cm of the child's joint that isn't a cloth chain or a twist/boot/sleeve helper.
    internal static int JointHelper(PreviewModel skel, int parent, int child)
    {
        var at = skel.Bones[child].BindWorld.Translation; int best = -1; float bd = 0.05f;
        for (int b = 0; b < skel.Bones.Count; b++)
        {
            var bn = skel.Bones[b];
            if (!bn.Name.StartsWith("Ph_", StringComparison.Ordinal) || bn.Parent != parent && bn.Parent != child) continue;
            if (new[] { "Skirt", "Belt", "Boots", "Sleeve", "Calf", "Porch", "Collar", "Hood", "Assist", "Ankle", "Roll", "Waist", "Gauntlet", "Kote" }.Any(x => bn.Name.Contains(x, StringComparison.Ordinal))) continue;
            float d = Vector3.Distance(bn.BindWorld.Translation, at);
            if (d < bd) { bd = d; best = b; }
        }
        return best;
    }

    internal static Result Weigh(IReadOnlyList<MeshData> parts, ImportPlan plan, PreviewModel skel, List<BfresBuilder.ShapeMesh> tpl, bool[] rigid)
    {
        int nb = skel.Bones.Count;
        int Parent(int b) => b >= 0 && b < nb ? skel.Bones[b].Parent : -1;
        bool Above(int a, int b) { for (int x = Parent(b); x >= 0; x = Parent(x)) if (x == a) return true; return false; }
        static string Side(string n) => n.EndsWith("_L", StringComparison.Ordinal) ? "L" : n.EndsWith("_R", StringComparison.Ordinal) ? "R" : "";

        // each part's limb and each limb's bone (the bone the fit mapped the N64 limb to)
        var limbOf = parts.Select(m => plan.Source.ObjectOf(m.Name)).ToArray();
        var limbBone = new Dictionary<string, int>();
        foreach (var limb in limbOf.Distinct())
        {
            int b = plan.Mapping.Matches.FirstOrDefault(x => x.SourceName == limb && x.TargetName != null) is { } mt ? skel.Bone(mt.TargetName!) : -1;
            if (b < 0)
            {
                var tot = new Dictionary<int, float>();
                for (int i = 0; i < parts.Count; i++)
                    if (limbOf[i] == limb && parts[i].BoneIndices.Length == parts[i].VertexCount * K)
                        for (int k = 0; k < parts[i].Weights.Length; k++)
                            if (parts[i].Weights[k] > 0) tot[parts[i].BoneIndices[k]] = tot.GetValueOrDefault(parts[i].BoneIndices[k]) + parts[i].Weights[k];
                b = tot.Count > 0 ? tot.MaxBy(kv => kv.Value).Key : -1;
            }
            if (b >= 0 && b < nb) limbBone[limb] = b;
        }
        var verts = limbBone.Keys.ToDictionary(l => l, l => Enumerable.Range(0, parts.Count).Where(i => limbOf[i] == l).SelectMany(i => parts[i].Positions).ToList());
        bool IsRigid(string l) => rigid[limbBone[l]];
        // the trunk: limbs on a middle bone (no side) that aren't the rigid head
        bool IsTrunk(string l) => !IsRigid(l) && Side(skel.Bones[limbBone[l]].Name) == "";

        // each limb's parent limb: the limb on the nearest bone above its own (a trunk limb first when several share it)
        var parentOf = new Dictionary<string, string>();
        foreach (var (l, b) in limbBone)
        {
            for (int x = Parent(b); x >= 0 && !parentOf.ContainsKey(l); x = Parent(x))
            {
                var on = limbBone.Where(kv => kv.Value == x && kv.Key != l).Select(kv => kv.Key).OrderByDescending(IsTrunk).ThenByDescending(c => verts[c].Count).FirstOrDefault();
                if (on != null) parentOf[l] = on;
            }
        }

        // the joints: every limb that isn't trunk, under a parent that isn't rigid
        var joints = new List<Joint>();
        foreach (var (c, a) in parentOf)
        {
            if (IsTrunk(c) || IsRigid(a) || verts[c].Count == 0) continue;
            int bc = limbBone[c];
            var at = skel.Bones[bc].BindWorld.Translation;
            var centroid = verts[c].Aggregate(Vector3.Zero, (s, p) => s + p) / verts[c].Count;
            var axis = centroid - at;
            if (axis.Length() < 1e-4f) continue;
            axis = Vector3.Normalize(axis);
            (float D, float R) Radial(Vector3 p) { var d = p - at; float t = Vector3.Dot(d, axis); return (t, (d - t * axis).Length()); }
            var rs = verts[c].Select(p => Radial(p).R).OrderBy(x => x).ToList();
            float median = rs[rs.Count / 2];
            float half = Math.Clamp(0.5f * median, 0.01f, 0.06f);
            // the seam: the child's vertices within 1 cm of a parent vertex (the N64 skin joining the two limbs); the
            // band is centred on it (an N64 thigh meets the pelvis a few cm below the hip joint)
            var pv = IsTrunk(a) ? limbBone.Keys.Where(IsTrunk).SelectMany(t => verts[t]).ToList() : verts[a];
            var seamPts = verts[c].Where(p => pv.Any(q => Vector3.DistanceSquared(p, q) < 1e-4f)).ToList();
            var seam = seamPts.Select(Radial).ToList();
            float centre = seam.Count > 0 ? seam.Average(x => x.D) : 0;
            float radius = (seam.Count > 0 ? seam.Max(x => x.R) : verts[c].Select(Radial).Where(x => x.D < centre + 2 * half).Select(x => x.R).DefaultIfEmpty(median).Max()) + 0.5f * half;
            joints.Add(new Joint { Child = c, Parent = a, ChildBone = bc, At = at + centre * axis, Axis = axis, Half = half, Radius = radius, ChildRigid = IsRigid(c), Helper = UseHelpers && !IsRigid(c) ? JointHelper(skel, limbBone[a], bc) : -1,
                Ring = seamPts.Select(p => { var d = p - (at + centre * axis); var perp = d - Vector3.Dot(d, axis) * axis; return (perp.LengthSquared() > 1e-8f ? Vector3.Normalize(perp) : Vector3.Zero, Vector3.Dot(d, axis)); }).ToArray() });
        }

        // the trunk's own weights: the nearest game vertex, its cloth chains folded onto the body bone they hang from,
        // restricted to the trunk bones and the bones between the trunk and its limbs
        var body = new int[nb];
        for (int b = 0; b < nb; b++)
        {
            int c = b;
            while (c >= 0 && skel.Bones[c].Name.StartsWith("Ph_", StringComparison.Ordinal)) c = Parent(c);
            body[b] = c < 0 ? b : c;
        }
        var allowed = new HashSet<int>(limbBone.Where(kv => IsTrunk(kv.Key)).Select(kv => kv.Value));
        foreach (var (c, a) in parentOf)
            if (IsTrunk(a))
                for (int x = Parent(limbBone[c]); x >= 0 && x != limbBone[a] && !allowed.Contains(x); x = Parent(x))
                    if (Above(limbBone[a], x)) allowed.Add(x);
        var grid = new Dictionary<(int, int, int), List<(MeshData Mesh, int V)>>();
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
        foreach (var t in tpl.Where(t => t.Mesh.Lods.Count > 0))
        {
            var gm = t.Mesh.Mesh;
            if (gm.BoneIndices.Length != gm.VertexCount * K) continue;
            for (int v = 0; v < gm.VertexCount; v++)
            {
                var k = Key(gm.Positions[v]);
                if (!grid.TryGetValue(k, out var l)) grid[k] = l = [];
                l.Add((gm, v));
            }
        }
        var trunkCache = new Dictionary<Vector3, Dictionary<int, float>>();
        Dictionary<int, float> Trunk(Vector3 p, int fallback)
        {
            if (trunkCache.TryGetValue(p, out var hit)) return hit;
            var (cx, cy, cz) = Key(p);
            Dictionary<int, float>? res = null;
            // the nearest game vertex within 6 cm; a body broader than Link's looks further out (12, then 24 cm) instead
            // of putting the point on one bone (integration pass 3: Goku 56 of 63 trunk points, Master Chief 190 of 316
            // had none within 6 cm, and the skin tore 10-13 cm at the neck and shoulders in a walk)
            for (float reach = Reach; res == null && reach <= MaxReach + 1e-4f; reach *= 2)
            {
                int r = (int)MathF.Ceiling(reach / Cell);
                var cand = new List<(float D, MeshData M, int V)>();
                for (int x = -r; x <= r; x++) for (int y = -r; y <= r; y++) for (int z = -r; z <= r; z++)
                    if (grid.TryGetValue((cx + x, cy + y, cz + z), out var l))
                        foreach (var (gm, gv) in l)
                            if (Vector3.Distance(gm.Positions[gv], p) is var d && d <= reach) cand.Add((d, gm, gv));
                cand.Sort((a, b) => a.D.CompareTo(b.D));
                foreach (var (_, gm, gv) in cand)
                {
                    var w = new Dictionary<int, float>(); float total = 0;
                    for (int k = 0; k < K; k++)
                    {
                        float x = gm.Weights[gv * K + k]; int b = gm.BoneIndices[gv * K + k];
                        if (x <= 0 || b < 0 || b >= nb) continue;
                        total += x;
                        if (allowed.Contains(body[b])) w[body[b]] = w.GetValueOrDefault(body[b]) + x;
                    }
                    float kept = w.Values.Sum();
                    if (total <= 0 || kept < 0.5f * total) continue;
                    res = w.ToDictionary(kv => kv.Key, kv => kv.Value / kept);
                    break;
                }
            }
            res ??= new() { [fallback] = 1 };
            trunkCache[p] = res;
            return res;
        }

        static float Smooth(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        // the share of a point that follows the child of a joint: a band 2 x Half wide centred on the seam (for a rigid
        // child, the head and hands, the band lies wholly on the parent's side and ends at the seam), and nothing
        // beside the limb, outside the seam ring (the other hip, the chest below a shoulder)
        static float Share(Joint j, Vector3 p)
        {
            var d = p - j.At; float along = Vector3.Dot(d, j.Axis), local = along - j.SeamAt(p);
            float s = j.ChildRigid ? Smooth((local + 2 * j.Half) / (2 * j.Half)) : Smooth((local + j.Half) / (2 * j.Half));
            if (s <= 0) return 0;
            float radial = (d - along * j.Axis).Length();
            return s * (1 - Smooth((radial - j.Radius) / j.Half));
        }
        static float Along(Joint j, Vector3 p) => Vector3.Dot(p - j.At, j.Axis) - j.SeamAt(p);
        static float RadialOf(Joint j, Vector3 p) { var d = p - j.At; return (d - Vector3.Dot(d, j.Axis) * j.Axis).Length(); }
        // the trunk limbs (pelvis, torso, collar) are one region: the same weights wherever two of them touch
        string Region(string limb) => IsTrunk(limb) ? "" : limb;
        var proximal = joints.ToDictionary(j => j.Child);
        var distal = joints.GroupBy(j => Region(j.Parent)).ToDictionary(g => g.Key, g => g.ToList());

        // the weights of a point of a limb (or of the trunk): its own, with the share of each limb below it whose band
        // reaches the point (where two bands overlap, at the crotch, they share)
        Dictionary<int, float> Field(string limb, Vector3 p, out bool inBand)
        {
            var own = IsTrunk(limb) ? Trunk(p, limbBone[limb]) : new Dictionary<int, float> { [limbBone[limb]] = 1 };
            var shares = (distal.GetValueOrDefault(Region(limb)) ?? []).Select(j => (J: j, F: Share(j, p))).Where(x => x.F > 0).ToList();
            // where two bands reach (the crotch between the hips), the point follows only the limb whose axis it is
            // nearer (relative to that limb's seam ring), so no leg vertex takes a share of the other leg
            if (shares.Count > 1)
            {
                var near = shares.MinBy(x => RadialOf(x.J, p) / x.J.Radius);
                shares = [near];
            }
            inBand = shares.Count > 0;
            if (!inBand) return own;
            // one joint with a helper bone: the middle of the band follows the helper (parent -> helper -> child), so the
            // seam ring turns with the helper's half-way turn instead of shrinking between the two bones (a linear blend
            // of a ring between two bones bent 90 degrees pinches it: an N64 import's thighs went to a third of their depth)
            if (shares.Count == 1 && shares[0].J.Helper >= 0)
            {
                var (hj, f1) = shares[0]; f1 = Math.Clamp(f1, 0, 1);
                var rh = own.ToDictionary(kv => kv.Key, kv => kv.Value * MathF.Max(0, 1 - 2 * f1));
                rh[hj.Helper] = rh.GetValueOrDefault(hj.Helper) + 1 - MathF.Abs(2 * f1 - 1);
                rh[hj.ChildBone] = rh.GetValueOrDefault(hj.ChildBone) + MathF.Max(0, 2 * f1 - 1);
                return rh;
            }
            float sum = shares.Sum(x => x.F), scale = sum > 1 ? 1 / sum : 1;
            var r = own.ToDictionary(kv => kv.Key, kv => kv.Value * (1 - sum * scale));
            foreach (var (j, f) in shares) r[j.ChildBone] = r.GetValueOrDefault(j.ChildBone) + f * scale;
            return r;
        }

        // the seams: the two copies of a seam vertex (one per limb) are weighted at ONE point, the middle of the copies
        // within 1 cm of each other across the joint. An N64 limb's copies don't coincide (one import's lie 5-7 mm apart),
        // and the band's weights change steeply across them (a band 2 x Half wide, the helper's share twice as fast): at
        // the right elbow the two copies took 58 % and 90 % of Ph_Elbow_R, and the seam opened 1.9 cm running, 2.4 cm in
        // the ocarina clip, once the own-shape forearm moved at its own length. Weighted at one point they can't part.
        Dictionary<(int Part, int V), Vector3> evalAt = KeepSeamCopiesApart ? [] : SeamPoints(parts, limbOf, limbBone, joints, IsTrunk, IsRigid);

        int rigidKept = 0, banded = 0, trunk = 0;
        var result = new List<MeshData>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
        {
            var m = parts[i];
            if (!limbBone.ContainsKey(limbOf[i]) || m.BoneIndices.Length != m.VertexCount * K) { result.Add(m); continue; }
            string limb = limbOf[i];
            var bi = (int[])m.BoneIndices.Clone(); var bw = (float[])m.Weights.Clone();
            for (int v = 0; v < m.VertexCount; v++)
            {
                float onRigid = 0;
                for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0 && m.BoneIndices[v * K + k] is int b && b >= 0 && b < nb && rigid[b]) onRigid += m.Weights[v * K + k];
                if (onRigid >= 0.5f || IsRigid(limb)) { rigidKept++; continue; }   // head and hands: as fitted
                var p = evalAt.GetValueOrDefault((i, v), m.Positions[v]);
                // in its own joint's band a limb's vertex takes the parent's weights at that point, as the parent's
                // copy of a seam vertex does: the two copies can't part
                bool inBand;
                var w = proximal.TryGetValue(limb, out var pj) && Along(pj, p) < pj.Half
                    ? Field(pj.Parent, p, out inBand)
                    : Field(limb, p, out inBand);
                if (inBand) banded++; else if (IsTrunk(limb)) trunk++;
                var top = w.Where(kv => kv.Value > 1e-4f).OrderByDescending(kv => kv.Value).Take(K).ToList();
                float sum = top.Sum(kv => kv.Value);
                for (int k = 0; k < K; k++)
                {
                    bi[v * K + k] = k < top.Count ? top[k].Key : 0;
                    bw[v * K + k] = k < top.Count ? top[k].Value / sum : 0;
                }
            }
            result.Add(BuiltModel.WithWeightsOf(m, bi, bw));
        }
        return new Result(result, rigidKept, banded, trunk, joints.Count);
    }

    /// The point each seam vertex is weighted at (part, vertex) -> point: vertices of two limbs that meet at a joint (a
    /// limb and the limb above it, the trunk's limbs among themselves) within 1 cm of each other are grouped, chained
    /// through each other, and every vertex of a group is weighted at the group's middle. A joint whose child is rigid
    /// (head, hands) keeps its band wholly on the parent side and is left out; so are rigid limbs.
    static Dictionary<(int Part, int V), Vector3> SeamPoints(IReadOnlyList<MeshData> parts, string[] limbOf, Dictionary<string, int> limbBone, List<Joint> joints,
                                                               Func<string, bool> isTrunk, Func<string, bool> isRigid)
    {
        const float Near = 0.01f;
        string Region(string l) => isTrunk(l) ? "" : l;
        var meet = new HashSet<(string, string)>();
        foreach (var j in joints.Where(j => !j.ChildRigid))
        {
            meet.Add((j.Child, Region(j.Parent))); meet.Add((Region(j.Parent), j.Child));
        }
        bool Meet(string a, string b) => a != b && (Region(a) == "" && Region(b) == "" || meet.Contains((Region(a), Region(b))));

        var pts = new List<(int I, int V, string Limb, Vector3 P)>();
        for (int i = 0; i < parts.Count; i++)
        {
            string l = limbOf[i];
            if (!limbBone.ContainsKey(l) || isRigid(l)) continue;
            for (int v = 0; v < parts[i].VertexCount; v++) pts.Add((i, v, l, parts[i].Positions[v]));
        }
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / Near), (int)MathF.Floor(p.Y / Near), (int)MathF.Floor(p.Z / Near));
        var grid = new Dictionary<(int, int, int), List<int>>();
        for (int k = 0; k < pts.Count; k++)
        {
            var key = Key(pts[k].P);
            if (!grid.TryGetValue(key, out var l)) grid[key] = l = [];
            l.Add(k);
        }
        var up = Enumerable.Range(0, pts.Count).ToArray();
        int Find(int x) { while (up[x] != x) { up[x] = up[up[x]]; x = up[x]; } return x; }
        var paired = new bool[pts.Count];
        for (int k = 0; k < pts.Count; k++)
        {
            var (cx, cy, cz) = Key(pts[k].P);
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                if (grid.TryGetValue((cx + x, cy + y, cz + z), out var cell))
                    foreach (int o in cell)
                        if (o > k && Meet(pts[k].Limb, pts[o].Limb) && Vector3.DistanceSquared(pts[k].P, pts[o].P) < Near * Near)
                        { up[Find(o)] = Find(k); paired[k] = paired[o] = true; }
        }
        var res = new Dictionary<(int, int), Vector3>();
        foreach (var g in Enumerable.Range(0, pts.Count).Where(k => paired[k]).GroupBy(Find))
        {
            var mid = g.Aggregate(Vector3.Zero, (s, k) => s + pts[k].P) / g.Count();
            foreach (int k in g) res[(pts[k].I, pts[k].V)] = mid;
        }
        return res;
    }
}
