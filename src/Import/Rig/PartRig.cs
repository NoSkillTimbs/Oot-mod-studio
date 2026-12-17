using System.Numerics;

namespace OotModStudio.Import.Rig;

/// A skeleton for a figure of separate stiff pieces (a robot, a golem) whose file has none and whose outline
/// <see cref="AutoRig"/> can't read (arms as thick as the body, hanging to the floor). Its pieces come in mirrored pairs: the
/// outer column of them on each side is the arm, the inner one the leg, what stands in the middle hips, chest and head.
/// Every piece follows one bone, so none of them bends.
static class PartRig
{
    const int K = MeshData.MaxInfluences;
    readonly record struct Piece(MeshData Mesh, Vector3 Lo, Vector3 Hi) { public Vector3 Mid => (Lo + Hi) / 2; public Vector3 Size => Hi - Lo; }

    /// False when the pieces aren't such a figure's (nothing is changed).
    public static bool Apply(SourceModel m, bool jointsOnly = false)
    {
        if (m.Bones.Count > 0) return false;
        bool Shown(MeshData x) => x.VertexCount > 0 && !m.LooseParts.ContainsKey(m.ObjectOf(x.Name));
        var all = m.Meshes.Where(Shown).Select(x => new Piece(x, x.Positions.Aggregate(Vector3.Min), x.Positions.Aggregate(Vector3.Max))).ToList(); if (all.Count < 10) return false;
        Vector3 lo = all.Select(p => p.Lo).Aggregate(Vector3.Min), hi = all.Select(p => p.Hi).Aggregate(Vector3.Max); float h = hi.Y - lo.Y, near = 0.04f * h; if (!(h > 1e-6f)) return false;
        float cx = all.Where(p => p.Mid.X - (lo.X + hi.X) / 2 is var d && MathF.Abs(d) < near).Select(p => p.Mid.X).DefaultIfEmpty((lo.X + hi.X) / 2).Average();
        var side = all.Where(p => p.Lo.X > cx - 0.01f * h).ToList(); var other = all.Where(p => p.Hi.X < cx + 0.01f * h).ToList(); var middle = all.Except(side).Except(other).ToList();
        bool Twin(Piece p) => other.Any(q => Vector3.Distance(new(2 * cx - q.Mid.X, q.Mid.Y, q.Mid.Z), p.Mid) < 2 * near && Vector3.Distance(q.Size, p.Size) < 3 * near);
        if (middle.Count < 2 || side.Count != other.Count || side.Count < 5 || side.Count(Twin) < 0.8f * side.Count) return false;

        // arm and leg: the widest gap between the pieces' distances from the middle
        var far = side.OrderBy(p => p.Mid.X).ToList(); int cut = Enumerable.Range(2, Math.Max(1, far.Count - 4)).MaxBy(i => far[i].Mid.X - far[i - 1].Mid.X);
        if (far[cut].Mid.X - far[cut - 1].Mid.X < 0.05f * h) return false;
        var legX = far[cut - 1].Mid.X; float split = (legX + far[cut].Mid.X) / 2 - cx;
        var arm = far.Skip(cut).OrderByDescending(p => p.Mid.Y).ToList(); var leg = far.Take(cut).OrderByDescending(p => p.Mid.Y).ToList();
        if (arm.Count < 3 || leg.Count < 2 || arm.Max(p => p.Hi.Y) < leg.Max(p => p.Hi.Y) + 0.1f * h) return false;

        Vector3 At(Piece p, float up) => new(p.Mid.X, p.Lo.Y + up * p.Size.Y, p.Mid.Z);
        Vector3 shoulder = arm[0].Mid, wrist = At(arm[^1], 0.8f); wrist.Y = MathF.Min(wrist.Y, shoulder.Y - 0.2f * h);
        Vector3 elbow = (shoulder + wrist) / 2; foreach (var p in arm.Skip(1).SkipLast(1).OrderBy(p => MathF.Abs(p.Mid.Y - elbow.Y)).Take(1)) elbow = new(p.Mid.X, elbow.Y, p.Mid.Z);
        Vector3 hip = At(leg[0], 0.8f), ankle = new(leg[^1].Mid.X, leg.Min(p => p.Lo.Y) + 0.08f * h, leg[^1].Mid.Z), knee = (hip + ankle) / 2;
        float chestY = shoulder.Y - 0.05f * h, neckY = MathF.Max(shoulder.Y, (shoulder.Y + hi.Y) / 2); float z = middle.OrderByDescending(p => p.Size.X * p.Size.Y * p.Size.Z).First().Mid.Z;

        void Bone(string name, string? parent, Vector3 p) => m.Bones.Add(new SourceBone { Name = name, Parent = parent == null ? -1 : m.Bones.FindIndex(b => b.Name == parent), BindWorld = Matrix4x4.CreateTranslation(p) });
        Vector3 pelvis = new(cx, hip.Y + 0.02f * h, z); Bone("Hips", null, pelvis); Bone("Spine", "Hips", Vector3.Lerp(pelvis, new(cx, chestY, z), 0.4f)); Bone("Chest", "Spine", new(cx, chestY, z)); Bone("Neck", "Chest", new(cx, neckY, z)); Bone("Head", "Neck", new(cx, neckY + 0.03f * h, z));
        foreach (int s in new[] { 1, -1 })
        {
            string n = s > 0 ? "Left" : "Right"; Vector3 X(Vector3 p) => s > 0 ? p : p with { X = 2 * cx - p.X };
            Bone(n + "Shoulder", "Chest", Vector3.Lerp(new(cx, shoulder.Y, z), X(shoulder), 0.25f)); Bone(n + "Arm", n + "Shoulder", X(shoulder)); Bone(n + "ForeArm", n + "Arm", X(elbow)); Bone(n + "Hand", n + "ForeArm", X(wrist));
            Bone(n + "UpLeg", "Hips", X(hip)); Bone(n + "Leg", n + "UpLeg", X(knee)); Bone(n + "Foot", n + "Leg", X(ankle)); Bone(n + "ToeBase", n + "Foot", X(new(ankle.X, leg.Min(p => p.Lo.Y) + 0.02f * h, leg.Max(p => p.Hi.Z) - 0.05f * h)));
        }
        if (jointsOnly) return true;

        foreach (var x in m.Meshes)
        {
            string to = "Hips";
            if (Shown(x))
            {
                var p = all.First(q => ReferenceEquals(q.Mesh, x)); string n = p.Mid.X >= cx ? "Left" : "Right"; float out_ = MathF.Abs(p.Mid.X - cx), y = p.Mid.Y;
                to = middle.Contains(p) ? y > neckY || p.Lo.Y > shoulder.Y && p.Size.X < 0.5f * (shoulder.X - cx) ? "Head" : y > (pelvis.Y + chestY) / 2 ? "Chest" : "Hips"
                   : out_ > split ? n + (y < wrist.Y ? "Hand" : y < elbow.Y ? "ForeArm" : "Arm") : n + (y < ankle.Y ? "Foot" : y < knee.Y ? "Leg" : "UpLeg");
            }
            else if (m.LooseParts.ContainsKey(m.ObjectOf(x.Name)) && x.VertexCount > 0) to = x.Positions.Average(p => p.X) >= cx ? "LeftHand" : "RightHand";
            int b = m.Bones.FindIndex(q => q.Name == to); x.BoneIndices = new int[x.VertexCount * K]; x.Weights = new float[x.VertexCount * K];
            for (int v = 0; v < x.VertexCount; v++) { x.BoneIndices[v * K] = b; x.Weights[v * K] = 1; }
        }
        m.AutoRigged = true;
        m.Warnings.RemoveAll(w => w.StartsWith("no armature", StringComparison.Ordinal));
        m.Warnings.Add("the file has no skeleton; one was made from its separate pieces, each following one bone (look at the joints in the preview, and drag any that are off)");
        return true;
    }
}
