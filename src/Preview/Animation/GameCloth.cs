using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Physics;

namespace OotModStudio.Preview.Animation;

/// A game cloth file's simulation meshes as the game simulates them (Havok cloth, read from the .bphcl), and a small
/// solver that runs them the same way: world-space particles under gravity and the file's damping, one solve iteration
/// per frame (every game cloth file uses 1 sub-step and 1 iteration), the file's standard and stretch links, local range
/// constraints (each particle within its shape radius of where the skin puts it, pulled back by its stiffness), and
/// capsule/sphere collidables on the body bones (particle radius + shape radius; each particle against the collidables
/// its collision mask names). It reproduces what the game's own data asks for, closely enough to measure how a garment
/// moves (flare, flip-up, legs through it, whip speed) and to compare a tuned copy against the original; it is not the
/// Havok solver itself (transitions, volumes, compressible links and wind are left out, and helper bones the
/// character's HelperBoneParam turns only move when the caller has turned them).
public sealed class GameCloth
{
    public sealed record Link(int A, int B, float Rest, float Stiffness);
    public sealed record Local(int Particle, float MaxDistance, float Stiffness, int MaxOffset, int StiffnessOffset);
    public sealed record Collider(string Name, string Bone, Matrix4x4 Offset, Vector3 Start, Vector3 End, float Radius, int Index, int RadiusOffset = -1);

    /// A flat shape: the particles that know it stay on the side <paramref name="Normal"/> points to, however far behind it
    /// they are asked to be. The strap of Link's belt has one on the front left panel of his skirt.
    /// <param name="Index">its place among the mesh's shapes: the bit of the collision mask</param>
    public sealed record Plane(string Name, string Bone, Matrix4x4 Offset, Vector3 Normal, float D, int Index)
    {
        /// Its normal and a point on it, its bone being at <paramref name="bone"/>.
        public (Vector3 Normal, Vector3 On) At(Matrix4x4 bone) { var w = Offset * bone; return (Vector3.Normalize(Vector3.TransformNormal(Normal, w)), Vector3.Transform(Normal * -D, w)); }
        /// How far a point is on the side it keeps (below 0: behind it).
        public float Beyond(Vector3 p, Matrix4x4 bone) { var (n, on) = At(bone); return Vector3.Dot(p - on, n); }
    }

    /// Two particles across a fold, free between two distances: nearer than <paramref name="Min"/> they are pushed apart
    /// (the cloth can't fold shut), further than <paramref name="Max"/> pulled together. Both stiffnesses are stored like a
    /// standard link's, divided by the two inverse masses (in all of the game's 45468 they come to exactly 1).
    public sealed record BendLink(int A, int B, float Min, float Max, float Bend, float Stretch);

    /// A fold between two triangles A-C-D and B-D-C that share the edge C-D, held at the angle it has at rest.
    /// The weights (A + B = 1, C + D = -1) are those of the point where the lines A-B and C-D cross with the two triangles laid
    /// flat, so wA A + wB B + wC C + wD D is how far the fold stands out of flat: nothing when flat, along the fold's normal
    /// when bent. <paramref name="Height"/> is how far it stands out at rest.
    /// <param name="Stiffness">as the file has it: negative, and divided by the sum of the free particles' inverse masses</param>
    public sealed record Fold(int A, int B, int C, int D, float WA, float WB, float WC, float WD, float Stiffness, float Height);

    /// One step of a solve iteration.
    public enum Pass { Links, Stretch, LocalRange, Collide, BendLinks, Folds }

    public sealed class Mesh
    {
        public required string Name { get; init; }
        /// Where the file's own skeleton has its bones at bind. Everything else in the file (rest positions, skin, shapes, the
        /// bones on their triangles) is measured from these places, not from those of the model that wears the cloth.
        public Dictionary<string, Matrix4x4> Bind { get; init; } = new(StringComparer.Ordinal);
        public required Vector3[] Rest { get; init; }            // model space, bind pose
        public required bool[] Fixed { get; init; }
        public required float[] Radius { get; init; }
        /// Inverse masses (Havok's own: link stiffness is stored divided by the two particles' inverse masses).
        public required float[] InvMass { get; init; }
        public required int[] RadiusOffsets { get; init; }       // DATA offsets of each particle's radius (for tuning)
        /// DATA offsets of each particle's inverse mass (for tuning).
        public int[] InvMassOffsets { get; init; } = [];
        public required List<Link> Links { get; init; }
        public required List<Link> Stretch { get; init; }
        public required List<Local> Locals { get; init; }
        /// What keeps hair, caps, belts and collars from folding up (skirts have neither).
        public List<BendLink> BendLinks { get; } = [];
        public List<Fold> Folds { get; } = [];
        public required List<Collider> Colliders { get; init; }
        public List<Plane> Planes { get; init; } = [];
        /// Bones the cloth writes (the simulated triangles drive them): in the reference skin they are replaced by
        /// their nearest bone the cloth doesn't write.
        public HashSet<string> Driven { get; init; } = new(StringComparer.Ordinal);
        public required uint[] Masks { get; init; }
        public float Damping { get; set; }
        public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);
        public int DampingOffset { get; init; }
        /// Triangles of the simulation mesh (particle indices), for the air: Havok's aerodynamics push each particle along
        /// its surface normal by the air it moves through, a = 0.5 rho Cd (v.n)^2 / surfaceDensity (simple wind uses the
        /// surface density for the mass), so light fabric (0.5 kg/m2: a dress) is blown back hard at running speed.
        public int[] Triangles { get; init; } = [];
        public float Drag { get; set; }
        public float SurfaceDensity { get; set; } = 1;
        public int SurfaceDensityOffset { get; init; } = -1;
        public List<int> LinkStiffnessOffsets { get; } = [];
        /// The bones the cloth writes and the simulated triangle each follows (its hclSimpleMeshBoneDeformOperator: bone
        /// name, the triangle's three particles): the drawn garment hangs off these bones.
        public List<(string Bone, int A, int B, int C)> BoneTriangles { get; } = [];
        /// DATA offsets of the local range sets' own stiffness, for sets whose constraints carry none (they use it).
        public List<int> SetStiffnessOffsets { get; } = [];
        /// The file's own skin of each particle's reference position (its hclObjectSpaceSkinPOperator: cloth-skeleton bone
        /// names and weights), or null when the file's skin isn't one <see cref="ClothSkin"/> reads (then the nearest render
        /// vertex's weights stand in).
        public List<(string Bone, float W)>[]? SimSkin { get; init; }
        /// Where the file's skin puts a particle at bind (its packed skin position), for the particles where that
        /// isn't its rest pose (more than 1 mm off: a skin moved on purpose, HairOverEquipment's anchors); else null.
        /// The reference position is the skin's: the rest pose only seeds the simulation and the bones' frames.
        public Vector3?[]? SkinRest { get; init; }
        public List<int> StretchStiffnessOffsets { get; } = [];
        /// The order the file runs its constraint sets in (hclSimulateOperator's constraintExecution; -1 is the
        /// collisions), as the steps this solver knows. Empty when it can't be read.
        public List<Pass> Execution { get; } = [];
    }

    public List<Mesh> Meshes { get; } = [];

    public GameCloth(byte[] bphcl) : this(new ClothFile(bphcl)) { }

    public GameCloth(ClothFile cf)
    {
        var t = cf.Tag;
        var colShape = new Dictionary<int, (Vector3 S, Vector3 E, float R, int RO)>(); var flat = new Dictionary<int, Vector4>();
        foreach (var c in cf.Collidables)
        {
            var co = cf.ItemObj(c.Item);
            int sh = t.SlotItem(co.Offset + cf.Fld(co, "shape").Offset);
            if (sh <= 0) continue;
            var so = cf.ItemObj(sh);
            if (c.Shape == "hclPlaneShape") { flat[c.Item] = cf.V4(so.Offset + cf.Fld(so, "planeEquation").Offset); continue; }
            Vector3 V(string f) { var v = cf.V4(so.Offset + cf.Fld(so, f).Offset); return new(v.X, v.Y, v.Z); }
            float R(string f) => cf.F32(so.Offset + cf.Fld(so, f).Offset);
            if (c.Shape == "hclCapsuleShape") colShape[c.Item] = (V("start"), V("end"), R("radius"), so.Offset + cf.Fld(so, "radius").Offset);
            else if (c.Shape == "hclSphereShape" && cf.Has(so, "sphere")) { int o = so.Offset + cf.Fld(so, "sphere").Offset; var s = cf.V4(o); colShape[c.Item] = (new(s.X, s.Y, s.Z), new(s.X, s.Y, s.Z), s.W, o + 12); }
        }
        foreach (var m in cf.Meshes)
        {
            if (m.SimCloths.Count == 0 || m.Skeleton == null) continue;
            int sc = m.SimCloths[0];
            var so = cf.ItemObj(sc);
            // rest positions
            var (poses, np, _) = cf.Arr(so, "simClothPoses");
            if (np == 0) continue;
            var pose = cf.ItemObj(t.SlotItem(cf.Elem(poses, 0).Offset));
            var (pa, npos, _) = cf.Arr(pose, "positions");
            var rest = new Vector3[npos];
            for (int i = 0; i < npos; i++) { var v = cf.V4(cf.Elem(pa, i).Offset); rest[i] = new(v.X, v.Y, v.Z); }
            var (pd, npd, pdt) = cf.Arr(so, "particleDatas");
            int rOff = t.Field(pdt, "radius")!.Value.Offset, imOff = t.Field(pdt, "invMass")!.Value.Offset;
            var radius = new float[npos]; var radOffs = new int[npos]; var inv = new float[npos]; var invOffs = new int[npos];
            for (int i = 0; i < Math.Min(npos, npd); i++) { radOffs[i] = cf.Elem(pd, i).Offset + rOff; radius[i] = cf.F32(radOffs[i]); invOffs[i] = cf.Elem(pd, i).Offset + imOff; inv[i] = cf.F32(invOffs[i]); }
            var fixedP = new bool[npos];
            var (fp, nfp, _) = cf.Arr(so, "fixedParticles");
            for (int i = 0; i < nfp; i++) { int p = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(cf.Elem(fp, i).Offset)); if (p < npos) fixedP[p] = true; }
            var masks = new uint[npos];
            var (ms, nms, _) = cf.Arr(so, "staticCollisionMasks");
            for (int i = 0; i < Math.Min(nms, npos); i++) masks[i] = BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(cf.Elem(ms, i).Offset));
            var info = cf.Sub(so, "simulationInfo");
            int dampOff = info.Offset + cf.Fld(info, "globalDampingPerSecond").Offset;
            var g = cf.V4(info.Offset + cf.Fld(info, "gravity").Offset);
            // collidables: per instance, attached to a cloth-skeleton bone with an offset
            var cols = new List<Collider>(); var planes = new List<Plane>();
            var (pic, npic, _) = cf.Arr(so, "perInstanceCollidables");
            var map = cf.Sub(so, "collidableTransformMap");
            var (ti, nti, _) = cf.Arr(map, "transformIndices");
            var (of, _, _) = cf.Arr(map, "offsets");
            for (int k = 0; k < Math.Min(npic, nti); k++)
            {
                int ci = t.SlotItem(cf.Elem(pic, k).Offset);
                bool isFlat = flat.TryGetValue(ci, out var eq);
                if (!colShape.TryGetValue(ci, out var shp) && !isFlat) continue;
                int bi = (int)BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(cf.Elem(ti, k).Offset));
                string bone = bi < m.Skeleton.Bones.Count ? m.Skeleton.Bones[bi].Name : "";
                string name = cf.Collidables.FirstOrDefault(c => c.Item == ci)?.Name ?? $"#{ci}";
                if (isFlat) { planes.Add(new Plane(name, bone, cf.Matrix(cf.Elem(of, k).Offset), new(eq.X, eq.Y, eq.Z), eq.W, k)); continue; }
                cols.Add(new Collider(name, bone, cf.Matrix(cf.Elem(of, k).Offset), shp.S, shp.E, shp.R, k, shp.RO));
            }
            var tris = new List<int>();
            var (tr, ntr, _) = cf.Arr(so, "triangleIndices");
            for (int i = 0; i + 2 < ntr; i += 3)
                for (int j = 0; j < 3; j++) tris.Add(BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(cf.Elem(tr, i + j).Offset)));
            float drag = 0, sd = 1; int sdOff = -1;
            if (cf.Has(so, "aerodynamicsData"))
            {
                var ae = cf.Sub(so, "aerodynamicsData");
                drag = cf.F32(ae.Offset + cf.Fld(ae, "dragCoefficient").Offset);
                sdOff = ae.Offset + cf.Fld(ae, "surfaceDensity").Offset;
                sd = cf.F32(sdOff);
            }
            List<(string, float)>[]? simSkin = null;
            Vector3?[]? skinRest = null;
            if (ClothSkin.Read(cf, m) is { } skin)
            {
                var ws = skin.Weights();
                var onParticle = skin.Particles(cf, rest);
                var byParticle = new List<(string, float)>[npos];
                foreach (var (v, p) in onParticle.OrderBy(x => x.Key)) byParticle[p] ??= ws[v];
                // vertices whose skin position was moved off their particle's rest (HairOverEquipment's anchors): where
                // the skin's first vertices are the particles in order (every vertex that sits on a particle below the
                // particle count is that particle), the vertex is its particle
                bool inOrder = onParticle.All(kv => kv.Key >= npos || kv.Value == kv.Key);
                if (inOrder)
                {
                    var s2m = skin.SkinToModel(cf);
                    foreach (var (v, vx) in skin.Vertices)
                    {
                        if (v >= npos || onParticle.ContainsKey(v)) continue;
                        var q = Vector3.Transform(ClothSkin.Unpack(vx.Packed), s2m);
                        if (Vector3.Distance(q, rest[v]) <= 0.001f) continue;
                        skinRest ??= new Vector3?[npos];
                        skinRest[v] = q;
                        byParticle[v] ??= ws[v];
                    }
                }
                else
                {
                    // else the file says it itself: each local range names the vertex its particle is held to
                    var s2m = skin.SkinToModel(cf);
                    foreach (var (p, v) in Held(cf, so))
                    {
                        if (p >= npos || onParticle.TryGetValue(v, out int on) && on == p || !skin.Vertices.TryGetValue(v, out var vx)) continue;
                        skinRest ??= new Vector3?[npos];
                        skinRest[p] = Vector3.Transform(ClothSkin.Unpack(vx.Packed), s2m); byParticle[p] = ws[v];
                    }
                }
                if (byParticle.All(x => x != null)) simSkin = byParticle;
            }
            var bind = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
            foreach (var (bone, w) in m.Skeleton.Bones.Zip(cf.PoseWorld(m.Skeleton))) bind.TryAdd(bone.Name, w);
            var mesh = new Mesh
            {
                Bind = bind,
                SimSkin = simSkin, SkinRest = skinRest,
                Triangles = tris.ToArray(), Drag = drag, SurfaceDensity = sd, SurfaceDensityOffset = sdOff,
                Driven = m.Skeleton.Bones.Where(b => b.Driven).Select(b => b.Name).ToHashSet(StringComparer.Ordinal),
                Name = m.Name, Rest = rest, Fixed = fixedP, Radius = radius, RadiusOffsets = radOffs, Masks = masks, InvMass = inv, InvMassOffsets = invOffs,
                Links = [], Stretch = [], Locals = [], Colliders = cols, Planes = planes, Damping = cf.F32(dampOff), DampingOffset = dampOff,
                Gravity = new Vector3(g.X, g.Y, g.Z) is { } gv && gv.LengthSquared() > 0 ? gv : new Vector3(0, -9.81f, 0),
            };
            var (cs, ncs, _) = cf.Arr(so, "staticConstraintSets");
            var pass = new Pass?[ncs];
            for (int i = 0; i < ncs; i++)
            {
                int c = t.SlotItem(cf.Elem(cs, i).Offset);
                var co = cf.ItemObj(c);
                string cls = t.TypeName(co.Type);
                pass[i] = cls switch { "hclStandardLinkConstraintSet" => Pass.Links, "hclStretchLinkConstraintSet" => Pass.Stretch, "hclLocalRangeConstraintSet" => Pass.LocalRange,
                                        "hclBendLinkConstraintSet" => Pass.BendLinks, "hclBendStiffnessConstraintSet" => Pass.Folds, _ => null };
                if (cls is "hclStandardLinkConstraintSet" or "hclStretchLinkConstraintSet")
                {
                    var (la, nl, lt) = cf.Arr(co, "links");
                    int fa = t.Field(lt, "particleA")!.Value.Offset, fb = t.Field(lt, "particleB")!.Value.Offset, fr = t.Field(lt, "restLength")!.Value.Offset, fs = t.Field(lt, "stiffness")!.Value.Offset;
                    var list = cls == "hclStandardLinkConstraintSet" ? mesh.Links : mesh.Stretch;
                    var offs = cls == "hclStandardLinkConstraintSet" ? mesh.LinkStiffnessOffsets : mesh.StretchStiffnessOffsets;
                    for (int k = 0; k < nl; k++)
                    {
                        int o = cf.Elem(la, k).Offset;
                        list.Add(new Link(BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fa)), BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fb)), cf.F32(o + fr), cf.F32(o + fs)));
                        offs.Add(o + fs);
                    }
                }
                else if (cls is "hclBendLinkConstraintSet" or "hclBendStiffnessConstraintSet")
                {
                    var (la, nl, lt) = cf.Arr(co, "links");
                    for (int k = 0; k < nl; k++)
                    {
                        int o = cf.Elem(la, k).Offset;
                        int U(string f) => BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + t.Field(lt, f)!.Value.Offset));
                        float F(string f) => cf.F32(o + t.Field(lt, f)!.Value.Offset);
                        int a = U("particleA"), b = U("particleB");
                        if (a >= npos || b >= npos) continue;
                        if (cls == "hclBendLinkConstraintSet") { mesh.BendLinks.Add(new BendLink(a, b, F("bendMinLength"), F("stretchMaxLength"), F("bendStiffness"), F("stretchStiffness"))); continue; }
                        int c2 = U("particleC"), d = U("particleD");
                        if (c2 >= npos || d >= npos) continue;
                        mesh.Folds.Add(new Fold(a, b, c2, d, F("weightA"), F("weightB"), F("weightC"), F("weightD"), F("bendStiffness"), FoldHeight(rest[a], rest[b], rest[c2], rest[d], F("restCurvature"))));
                    }
                }
                else if (cls == "hclLocalRangeConstraintSet")
                {
                    float setStiff = cf.Has(co, "stiffness") ? cf.F32(co.Offset + cf.Fld(co, "stiffness").Offset) : 1;
                    if (cf.Has(co, "stiffness") && cf.Has(co, "localConstraints") && cf.Arr(co, "localConstraints").Count > 0) mesh.SetStiffnessOffsets.Add(co.Offset + cf.Fld(co, "stiffness").Offset);
                    foreach (var arr in new[] { "localStiffnessConstraints", "localConstraints" })
                    {
                        if (!cf.Has(co, arr)) continue;
                        var (la, nl, lt) = cf.Arr(co, arr);
                        if (nl == 0) continue;
                        int fp2 = t.Field(lt, "particleIndex")!.Value.Offset;
                        var fmax = t.Field(lt, "shapeRadius") ?? t.Field(lt, "maximumDistance");
                        var fst = t.Field(lt, "stiffness");
                        for (int k = 0; k < nl; k++)
                        {
                            int o = cf.Elem(la, k).Offset;
                            int p = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fp2));
                            float st = fst != null ? cf.F32(o + fst.Value.Offset) : setStiff;
                            mesh.Locals.Add(new Local(p, cf.F32(o + fmax!.Value.Offset), st, o + fmax.Value.Offset, fst != null ? o + fst.Value.Offset : -1));
                        }
                    }
                }
            }
            foreach (var (oi, cls) in m.Operators)
            {
                if (cls != "hclSimulateOperator" || mesh.Execution.Count > 0) continue;
                var (ca, nc, _) = cf.Arr(cf.ItemObj(oi), "simulateOpConfigs");
                if (nc == 0) continue;
                var (xa, nx, _) = cf.Arr(cf.Elem(ca, 0), "constraintExecution");
                for (int i = 0; i < nx; i++)
                {
                    int set = BinaryPrimitives.ReadInt32LittleEndian(t.Data.AsSpan(cf.Elem(xa, i).Offset));
                    if (set == -1) mesh.Execution.Add(Pass.Collide);
                    else if (set >= 0 && set < ncs && pass[set] is { } p) mesh.Execution.Add(p);
                }
            }
            // the bones the simulated triangles carry (pair: bone offset = bone x 64, triangle offset = triangle x 6)
            foreach (var (oi, cls) in m.Operators)
            {
                if (cls != "hclSimpleMeshBoneDeformOperator") continue;
                var op = cf.ItemObj(oi);
                var (tp, ntp, tpt) = cf.Arr(op, "triangleBonePairs");
                int fbo = t.Field(tpt, "boneOffset")!.Value.Offset, fto = t.Field(tpt, "triangleOffset")!.Value.Offset;
                for (int k = 0; k < ntp; k++)
                {
                    int o = cf.Elem(tp, k).Offset;
                    int bone = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fbo)) / 64, tri = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fto)) / 6;
                    if (bone >= m.Skeleton.Bones.Count || tri * 3 + 2 >= tris.Count) continue;
                    mesh.BoneTriangles.Add((m.Skeleton.Bones[bone].Name, tris[tri * 3], tris[tri * 3 + 1], tris[tri * 3 + 2]));
                }
            }
            Meshes.Add(mesh);
        }
    }

    /// Which vertex of its skin each particle is held to, by the file's local ranges.
    static IEnumerable<(int Particle, int Vertex)> Held(ClothFile cf, ClothFile.Obj sim)
    {
        var t = cf.Tag; var (sets, n, _) = cf.Arr(sim, "staticConstraintSets");
        for (int i = 0; i < n; i++)
        {
            var set = cf.ItemObj(t.SlotItem(cf.Elem(sets, i).Offset));
            foreach (var list in new[] { "localConstraints", "localStiffnessConstraints" })
            {
                if (!cf.Has(set, list) || cf.Arr(set, list) is not (var item, > 0 and var count, var type) || t.Field(type, "referenceVertex") is not { } to || t.Field(type, "particleIndex") is not { } of) continue;
                for (int k = 0; k < count; k++) { int at = cf.Elem(item, k).Offset; yield return (BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(at + of.Offset)), BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(at + to.Offset))); }
            }
        }
    }

    /// How far a fold stands out at rest, from the curvature the file keeps for it. In every fold of the game's files that is
    /// 2 sin(angle / 2) over the sum of the two triangles' heights above the shared edge (the usual discrete curvature: edge
    /// length x bend over area), with the sign against the normal; times both heights it is the length of the weighted sum.
    public static float FoldHeight(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float restCurvature)
    {
        float edge = Vector3.DistanceSquared(c, d);
        return edge < 1e-14f ? 0 : -restCurvature * Vector3.Cross(c - a, d - a).Length() * Vector3.Cross(d - b, c - b).Length() / edge;
    }

    /// A triangle's frame (row vectors): x along a->b, z its normal, origin at a. A bone the cloth writes keeps its bind
    /// offset from its triangle's frame.
    public static Matrix4x4 Frame(Vector3 a, Vector3 b, Vector3 c)
    {
        var x = b - a; var z = Vector3.Cross(b - a, c - a);
        if (x.LengthSquared() < 1e-14f || z.LengthSquared() < 1e-14f) return Matrix4x4.CreateTranslation(a);
        x = Vector3.Normalize(x); z = Vector3.Normalize(z); var y = Vector3.Cross(z, x);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, a.X, a.Y, a.Z, 1);
    }

    // ------------------------------------------------------------------ the solver

    /// One simulation mesh on a model. Reference (skinned) positions: the file's own skin of each particle
    /// (<see cref="Mesh.SimSkin"/>), its bones as the pose has them; where the file's skin can't be read, the skin weights
    /// of the model's nearest render vertex at bind, the bones this cloth writes replaced by their nearest ancestor it
    /// doesn't write (other physics bones keep whatever the animation gives them: an animated skirt ring carries the
    /// cloth with it).
    public sealed class Sim
    {
        readonly Mesh _m;
        readonly (int Bone, float W, Vector3 Local)[][] _skin;
        readonly int[] _colBone, _planeBone;
        readonly (Vector3 Normal, Vector3 On)[] _planes;
        readonly bool[] _leftOut;
        public Vector3[] P { get; }
        Vector3[] _prev;
        public Vector3[] Ref { get; }
        public Matrix4x4[] ColliderWorld { get; }
        bool _primed;
        readonly PreviewModel _model;
        readonly bool _modelBind;
        public Mesh Data => _m;

        /// A bone's place at bind, as the numbers of the cloth file mean it: from the file's own skeleton, or the model's for
        /// a bone that skeleton doesn't have. An import with its own proportions wears a cloth made for other joints: from the
        /// model's bind its particles would hang beside the bones they belong to.
        public Matrix4x4 Bind(int bone) => !_modelBind && _m.Bind.TryGetValue(_model.Bones[bone].Name, out var w) ? w : _model.Bones[bone].BindWorld;
        Matrix4x4 InverseBind(int bone) => !_modelBind && _m.Bind.TryGetValue(_model.Bones[bone].Name, out var w) && Matrix4x4.Invert(w, out var inv) ? inv : _model.Bones[bone].InverseBind;

        /// <param name="modelBind">measure from the model's bind pose instead of the file's (how this solver did it before, to
        /// compare with; on a character in her own cloth the two are the same places)</param>
        public Sim(PreviewModel model, Mesh mesh, bool modelBind = false)
        {
            _m = mesh; _model = model; _modelBind = modelBind;
            int n = mesh.Rest.Length;
            P = new Vector3[n]; _prev = new Vector3[n]; Ref = new Vector3[n];
            _skin = new (int, float, Vector3)[n][];
            int Body(int b) { while (b >= 0 && mesh.Driven.Contains(model.Bones[b].Name)) b = model.Bones[b].Parent; return Math.Max(b, 0); }
            // nearest render vertex for each particle
            var verts = new List<(Vector3 P, int Mesh, int V)>();
            for (int k = 0; k < model.Meshes.Count; k++)
            {
                var me = model.Meshes[k];
                string mat = model.Materials[me.Material].Name;
                if (mat.Contains("Hair", StringComparison.OrdinalIgnoreCase) || mat.Contains("Eye", StringComparison.OrdinalIgnoreCase)) continue;
                for (int v = 0; v < me.Positions.Length; v += 2) verts.Add((me.Positions[v], k, v));
            }
            for (int i = 0; i < n; i++)
            {
                // the file's own skin: its bones as the pose has them (a bone the cloth writes is where the animation
                // puts it before the cloth runs, as in game)
                if (mesh.SimSkin?[i] is { Count: > 0 } own && own.All(x => model.Bone(x.Bone) >= 0))
                {
                    float tot = own.Sum(x => x.W);
                    var at = mesh.SkinRest?[i] ?? mesh.Rest[i];
                    _skin[i] = own.Select(x => (model.Bone(x.Bone), x.W / tot, Vector3.Transform(at, InverseBind(model.Bone(x.Bone))))).ToArray();
                    continue;
                }
                var best = verts.MinBy(x => Vector3.DistanceSquared(x.P, mesh.Rest[i]));
                var me = model.Meshes[best.Mesh];
                var ws = new Dictionary<int, float>();
                for (int j = 0; j < me.Influences; j++)
                {
                    float w = me.Weights[best.V * me.Influences + j];
                    if (w <= 0) continue;
                    int b = Body(me.Bones[best.V * me.Influences + j]);
                    ws[b] = ws.GetValueOrDefault(b) + w;
                }
                if (ws.Count == 0) ws[Body(model.Bone("Waist"))] = 1;
                float sum = ws.Values.Sum();
                _skin[i] = ws.Select(kv => (kv.Key, kv.Value / sum, Vector3.Transform(mesh.Rest[i], InverseBind(kv.Key)))).ToArray();
            }
            _colBone = mesh.Colliders.Select(c => model.Bone(c.Bone)).ToArray();
            ColliderWorld = new Matrix4x4[mesh.Colliders.Count];
            _planeBone = mesh.Planes.Select(c => model.Bone(c.Bone)).ToArray(); _planes = new (Vector3, Vector3)[_planeBone.Length];
            _leftOut = new bool[mesh.Colliders.Count];
        }

        /// The shapes the cloth passes through from now on, as the game switches a stowed piece's with the piece.
        public void LeaveOut(Func<Collider, bool> shape) { for (int c = 0; c < _leftOut.Length; c++) _leftOut[c] = shape(_m.Colliders[c]); }

        /// One game frame: <paramref name="world"/> are the model's bone world matrices this frame (character placement
        /// included), <paramref name="dt"/> the frame time.
        public void Step(Matrix4x4[] world, float dt)
        {
            int n = P.Length;
            for (int i = 0; i < n; i++)
            {
                Vector3 r = default;
                foreach (var (b, w, l) in _skin[i]) r += Vector3.Transform(l, world[b]) * w;
                Ref[i] = r;
            }
            for (int c = 0; c < _colBone.Length; c++) ColliderWorld[c] = _colBone[c] >= 0 ? _m.Colliders[c].Offset * world[_colBone[c]] : Matrix4x4.Identity;
            for (int c = 0; c < _planeBone.Length; c++) if (_planeBone[c] >= 0) _planes[c] = _m.Planes[c].At(world[_planeBone[c]]);
            if (!_primed) { for (int i = 0; i < n; i++) P[i] = _prev[i] = Ref[i]; _primed = true; }
            // globalDampingPerSecond: the share of velocity lost per second (the game's files: 0.001, next to none)
            float keep = MathF.Pow(1 - Math.Clamp(_m.Damping, 0, 0.999999f), dt);
            var g = _m.Gravity * dt * dt;
            // air: each particle's surface normal from its triangles
            var nrm = new Vector3[n];
            for (int k = 0; k + 2 < _m.Triangles.Length; k += 3)
            {
                int a = _m.Triangles[k], b = _m.Triangles[k + 1], c = _m.Triangles[k + 2];
                if (a >= n || b >= n || c >= n) continue;
                var tn = Vector3.Cross(P[b] - P[a], P[c] - P[a]);
                nrm[a] += tn; nrm[b] += tn; nrm[c] += tn;
            }
            float air = _m.Drag > 0 && _m.SurfaceDensity > 1e-4f ? 0.5f * 1.2f * _m.Drag / _m.SurfaceDensity : 0;
            for (int i = 0; i < n; i++)
            {
                if (_m.Fixed[i]) { _prev[i] = P[i]; P[i] = Ref[i]; continue; }
                var v = P[i] - _prev[i];
                _prev[i] = P[i];
                var acc = Vector3.Zero;
                if (air > 0 && nrm[i].LengthSquared() > 1e-12f)
                {
                    var nn = Vector3.Normalize(nrm[i]);
                    float vn = Vector3.Dot(v / dt, nn);
                    acc = -nn * (air * vn * MathF.Abs(vn));
                    // never more than stops the particle along the normal in one frame
                    float most = MathF.Abs(vn) / dt;
                    if (acc.Length() > most) acc = Vector3.Normalize(acc) * most;
                }
                P[i] += v * keep + g + acc * dt * dt;
            }
            if (FileOrder && _m.Execution.Contains(Pass.Collide))
            {
                foreach (var p in _m.Execution)
                    switch (p)
                    {
                        case Pass.Links: foreach (var l in _m.Links) Solve(l, false, true); break;
                        case Pass.Stretch: foreach (var l in _m.Stretch) Solve(l, true, false); break;
                        case Pass.LocalRange: LocalRange(); break;
                        case Pass.Collide: Collide(); break;
                        case Pass.BendLinks when Bends: foreach (var l in _m.BendLinks) Solve(l); break;
                        case Pass.Folds when Bends: foreach (var f in _m.Folds) Solve(f); break;
                    }
                return;
            }
            // one solve iteration: standard links, stretch links, then local range and collisions in the order
            // CollideLast says (the game's order isn't known; the measurements run both and keep the worse)
            foreach (var l in _m.Links) Solve(l, false, true);
            foreach (var l in _m.Stretch) Solve(l, true, false);
            if (CollideLast) { LocalRange(); Collide(); }
            else { Collide(); LocalRange(); }
        }

        /// Collisions after the local range (default) or before it: before it, the local range can pull a particle
        /// back into a leg that has swung through where the dress hangs.
        public bool CollideLast { get; set; } = true;

        /// The file's own order of constraints and collisions (<see cref="Mesh.Execution"/>) instead of
        /// <see cref="CollideLast"/>'s.
        public bool FileOrder { get; set; }

        /// The file's bend links and folds, where <see cref="FileOrder"/> comes to them (false: left out, as before that was read).
        public bool Bends { get; init; } = true;

        /// The file's flat shapes (false: left out, as before plan 025, which showed a tail behind its body that the plane on
        /// Link's skirt held in front of it in the game).
        public bool Planes { get; init; }

        void LocalRange()
        {
            int n = P.Length;
            foreach (var lc in _m.Locals)
            {
                if (lc.Particle >= n || _m.Fixed[lc.Particle]) continue;
                var d = P[lc.Particle] - Ref[lc.Particle]; float dl = d.Length();
                if (dl > lc.MaxDistance && dl > 1e-7f) P[lc.Particle] -= d / dl * ((dl - lc.MaxDistance) * Math.Clamp(lc.Stiffness, 0, 1));
            }
        }

        void Collide()
        {
            int n = P.Length;
            for (int i = 0; i < n; i++)
            {
                if (_m.Fixed[i]) continue;
                for (int c = 0; c < _m.Colliders.Count; c++)
                {
                    if (_leftOut[c]) continue;
                    var col = _m.Colliders[c];
                    if (col.Index < 32 && (_m.Masks[i] & (1u << col.Index)) == 0) continue;
                    var a = Vector3.Transform(col.Start, ColliderWorld[c]); var b = Vector3.Transform(col.End, ColliderWorld[c]);
                    var q = Closest(P[i], a, b);
                    var d = P[i] - q; float dl = d.Length(), r = col.Radius + _m.Radius[i];
                    if (dl >= r) continue;
                    P[i] = q + (dl > 1e-7f ? d / dl : Vector3.UnitY) * r;
                }
                for (int c = 0; Planes && c < _planes.Length; c++)
                {
                    if (_planeBone[c] < 0 || _m.Planes[c].Index < 32 && (_m.Masks[i] & (1u << _m.Planes[c].Index)) == 0) continue;
                    float off = Vector3.Dot(P[i] - _planes[c].On, _planes[c].Normal) - _m.Radius[i];
                    if (off < 0) P[i] -= _planes[c].Normal * off;
                }
            }
        }

        /// <param name="massScaled">the stored stiffness is the link's stiffness divided by the two inverse masses
        /// (standard links); otherwise it is the stiffness itself (stretch links, which tie a free particle to a fixed one)</param>
        void Solve(Link l, bool stretchOnly, bool massScaled)
        {
            int n = P.Length;
            if (l.A >= n || l.B >= n) return;
            var d = P[l.B] - P[l.A]; float dl = d.Length();
            if (dl < 1e-7f || (stretchOnly && dl <= l.Rest)) return;
            float wa = _m.Fixed[l.A] ? 0 : Math.Max(_m.InvMass[l.A], 1e-6f), wb = _m.Fixed[l.B] ? 0 : Math.Max(_m.InvMass[l.B], 1e-6f);
            if (wa + wb == 0) return;
            float s = Math.Clamp(massScaled ? l.Stiffness * (wa + wb) : l.Stiffness, 0, 1);
            var corr = d / dl * ((dl - l.Rest) * s / (wa + wb));
            P[l.A] += corr * wa; P[l.B] -= corr * wb;
        }

        float Free(int i) => _m.Fixed[i] ? 0 : Math.Max(_m.InvMass[i], 1e-6f);

        void Solve(BendLink l)
        {
            var d = P[l.B] - P[l.A]; float dl = d.Length();
            if (dl < 1e-7f || (dl >= l.Min && dl <= l.Max)) return;
            float wa = Free(l.A), wb = Free(l.B), w = wa + wb;
            if (w == 0) return;
            var (to, stored) = dl < l.Min ? (l.Min, l.Bend) : (l.Max, l.Stretch);
            var corr = d / dl * ((dl - to) * Math.Clamp(stored * w, 0, 1) / w);
            P[l.A] += corr * wa; P[l.B] -= corr * wb;
        }

        /// Havok's code isn't at hand; this is the position-based form its numbers fit. Each particle moves by stored stiffness
        /// x weight x inverse mass x what the fold is off by. Stored stiffness x the free inverse masses' sum is 0.2 for most folds
        /// of the game and never over 4: the 4 s / (sum of inverse masses) of Mueller's bending constraint (Position Based
        /// Dynamics, 2007) with s from 0 to 1. That closes the share stiffness x (sum of weight^2 x inverse mass) of the
        /// gap; uneven weights bring it over 1, which would swing past the rest angle, so it ends there.
        void Solve(Fold f)
        {
            Vector3 a = P[f.A], b = P[f.B], c = P[f.C], d = P[f.D];
            Vector3 na = Vector3.Cross(c - a, d - a), nb = Vector3.Cross(d - b, c - b);
            if (na.LengthSquared() < 1e-16f || nb.LengthSquared() < 1e-16f) return;
            var n = Vector3.Normalize(na) + Vector3.Normalize(nb);
            if (n.LengthSquared() < 1e-6f) return;                              // folded shut: no side to open to
            n = Vector3.Normalize(n);
            float wa = Free(f.A) * f.WA, wb = Free(f.B) * f.WB, wc = Free(f.C) * f.WC, wd = Free(f.D) * f.WD;
            float sum = wa * f.WA + wb * f.WB + wc * f.WC + wd * f.WD;
            if (sum <= 0) return;
            float off = Vector3.Dot(a * f.WA + b * f.WB + c * f.WC + d * f.WD, n) - f.Height;
            var corr = n * (off * Math.Clamp(-f.Stiffness * sum, 0, 1) / sum);
            P[f.A] -= corr * wa; P[f.B] -= corr * wb; P[f.C] -= corr * wc; P[f.D] -= corr * wd;
        }

        static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = b - a; float L = ab.LengthSquared();
            if (L < 1e-12f) return a;
            return a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / L, 0, 1);
        }
    }
}
