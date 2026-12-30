using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Fits a source model onto a game skeleton:
///  1. scale (ankles-to-head height, else hip height), turn to the game's facing (+Z), hips over hips, feet on the floor;
///  2. re-pose the mesh into the game's bind pose: per mapped body bone, the rotation that takes the source bone's
///     direction (joint to next joint) onto the game bone's direction, applied down the chain with linear blend skinning
///     (fixes T-pose vs A-pose, splayed legs, hand roll), and each joint moved onto the game joint so the game's
///     rotation pivots sit where the mesh bends;
///  3. weights re-expressed as game-skeleton bone indices (unmapped bones -> nearest mapped ancestor), merged, top N.
public static class RigFitter
{
    public sealed class Options
    {
        /// Influences kept per vertex. The vanilla characters use up to 8 (Player_Adult, Zelda, Malon child), so 8.
        public int MaxInfluences { get; init; } = MeshData.MaxInfluences;
        /// Move each mapped joint onto the game's joint (pivots line up; limbs of different length stretch at the joints).
        public bool SnapJoints { get; init; } = true;
        /// Rotate limbs into the game's bind pose. Off: only scale and align.
        public bool Repose { get; init; } = true;
        /// Stretch arm/leg/finger segments along their length so every joint lands on the game's joint.
        public bool StretchLimbs { get; init; } = true;
        /// An N64 source (one limb per vertex): spread each joint's bend over the vertices near the triangles that bridge
        /// two limbs (<see cref="BlendRigidSeams"/>). Off for the N64 export, which writes one limb per vertex anyway.
        public bool BlendRigidSeams { get; init; } = true;
        /// An N64 model's limb stretched along its length to reach the game's joints grows as thick, most in its middle
        /// (none at its two ends, so the joints still meet): a short chunky N64 leg doesn't turn into a long thin one.
        public bool ScaleN64Sections { get; init; } = true;
        /// An N64 Link model's head part is scaled (uniformly, about the base of its neck) to the game's head height.
        /// An older rule; off by default (matching the proportions of the Switch 2 model instead of making the head larger):
        /// <see cref="MatchN64Proportions"/> reshapes the head instead. When on,
        /// it replaces the head part of that rule.
        public bool ScaleN64Head { get; init; }
        /// An N64 Link model (play-as .zobj, SoH pack) fitted onto the game's joints: how far each part is reshaped toward
        /// the game character's corresponding part, per axis about its own pivot (<see cref="N64Proportions"/>): 0 = the
        /// N64 model's own proportions (as fitted: joints on the game's, stretched limbs as thick), 1 = the game's part
        /// sizes (head height, width and depth; torso, arm and leg sections with the clothes the player sees; hands; feet),
        /// each within the limits below. Seams stay where they are.
        public float MatchN64Proportions { get; init; } = DefaultN64Proportions;
        public const float DefaultN64Proportions = 1f;
        /// The import screen's words for the reshape option (<see cref="ImportFit.Reshape"/>: on = the round-5 fit at the
        /// default strength; off, the default = the model keeps its own shape, <see cref="ImportFit.OwnShape"/>; the CLI's
        /// --n64-proportions takes any strength) and its help line.
        public const string N64ProportionsWords = "N64 models: stretch and reshape it to this game's Link (changes its look)";
        public const string N64ProportionsHelp = "Off (the default): the model keeps its own shape and proportions; it is only scaled evenly to Link's hip height, its own joints are used, and the game fits Link's animations to them. On: its joints are put on Link's, its arms and legs are stretched to his lengths and its head and limbs are reshaped toward his sizes (the head taller, the forearms longer): it moves on Link's exact skeleton, but it no longer looks as it was made.";
        /// An own-shape fit (<see cref="SnapJoints"/> off): what the one uniform scale matches on the game character
        /// (<see cref="SizeRule"/>); null = the scale the fit had before (<see cref="SizeRule.OotRelative"/>).
        public SizeRule? Size { get; init; }
        /// Most the head's height may grow over its width (or shrink), as a fraction ("the face 20 % longer"); past it
        /// the difference is split: the head stays a bit shorter and a bit wider than the game's.
        public float N64FaceStretch { get; init; } = 0.20f;
        /// Limits of a part's width and depth factor.
        public float N64SectionMin { get; init; } = 0.8f;
        public float N64SectionMax { get; init; } = 1.2f;
        /// Weights below this are dropped before normalising.
        public float MinWeight { get; init; } = 1e-3f;
        /// Keep the source's own size, pose and joint positions: no scaling, turning, re-posing or snapping; only the
        /// weights move onto the game skeleton. Used for swaps (a game character's model, already in the game's space),
        /// whose joints the build writes at the source character's own positions.
        public bool KeepSourceSize { get; init; }

        /// The options for a swap: the source character keeps its own size.
        public static Options Swap => new() { KeepSourceSize = true, Repose = false, SnapJoints = false, StretchLimbs = false };

        /// The options for an imported file: scaled evenly to the target's height, turned, stood on the ground and its
        /// limbs turned into the game's bind pose, but no joint moved and no limb stretched. The model keeps its own
        /// proportions; its joints are recorded (<see cref="FittedModel.Joints"/>) and the build moves the game
        /// skeleton's joints to them.
        public static Options KeepProportions => new() { SnapJoints = false, StretchLimbs = false };
    }

    /// True when the source is a game character's model (read by GameModelSource: its File is the romfs path).
    public static bool IsGameModel(SourceModel src) =>
        src.File.StartsWith("Model/", StringComparison.Ordinal) && src.File.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase);

    public static FittedModel Fit(SourceModel src, RigMapping map, PreviewModel target, string targetName) => Fit(src, map, target, targetName, null);

    /// <param name="opt">Null: <see cref="Options.Swap"/> for game models (they keep their own size), else the defaults
    /// (imported files are scaled to the target character's size).</param>
    public static FittedModel Fit(SourceModel src, RigMapping map, PreviewModel target, string targetName, Options? opt, ShapeReview? shape = null)
    {
        opt ??= IsGameModel(src) ? Options.Swap : new Options();
        int K = Math.Clamp(opt.MaxInfluences, 1, MeshData.MaxInfluences);
        var fit = new FittedModel { TargetModel = targetName };
        fit.Materials.AddRange(src.Materials);
        int nb = src.Bones.Count;
        var s2t = map.SourceToTarget.Length == nb ? map.SourceToTarget : Enumerable.Repeat(-1, nb).ToArray();

        // ---------------------------------------------------------------- 1. global alignment
        var align = RigAlign.Compute(src, s2t, target);
        if (opt.KeepSourceSize)
        {
            // a game model is already in the game's space (feet at the origin, facing +Z): leave it exactly as it is
            fit.Notes.Add($"kept the source character's own size (scaling to the target would be x{align.Scale:0.00}); joints stay at its own positions");
            align = new RigAlign { Valid = true, Scale = 1, TargetHeight = align.TargetHeight };
        }
        // an N64 Link model (play-as .zobj, SoH pack): OoT's HEAD limb pivots at the base of the neck and the source has
        // no neck bone, so its head joint pairs with the game's Neck joint for the height that sets the scale, and the
        // head part moves rigidly with the chest instead of snapping onto the game's Head joint (13 cm higher on adult
        // Link: the head rose on a stretched neck; a child's proportions differ again, so no joint is a safe target)
        // (only onto a target whose Neck carries its Head: the N64 export's own Link target names its collar "Neck")
        int headAtNeck = -1, tNeck = target.Bone("Neck"), tHeadBone = target.Bone("Head");
        bool NeckCarriesHead()
        {
            for (int b = tHeadBone, n = 0; b >= 0 && b < target.Bones.Count && n < target.Bones.Count; b = target.Bones[b].Parent, n++)
                if (b == tNeck) return true;
            return false;
        }
        if (!opt.KeepSourceSize && tNeck >= 0 && tHeadBone >= 0 && NeckCarriesHead() && Source.N64.N64Skeleton.IsLinkBoneSet(src.Bones.Select(b => b.Name).ToList())
            && !s2t.Any(t => t == tNeck))
        {
            headAtNeck = Array.FindIndex(s2t, t => t == tHeadBone);
            float tNeckY = target.Bones[tNeck].BindWorld.Translation.Y, tHeadY = target.Bones[tHeadBone].BindWorld.Translation.Y;
            var ankles = new[] { "Ankle_L", "Ankle_R" }.Select(target.Bone).Where(b => b >= 0).Select(b => target.Bones[b].BindWorld.Translation.Y).ToList();
            if (headAtNeck >= 0 && ankles.Count > 0 && align.How.Contains("ankles to head", StringComparison.Ordinal) && tHeadY - ankles.Average() > 1e-4f)
            {
                if (!opt.SnapJoints && src.FromN64)
                {
                    // keeping proportions: one scale for every N64 model (read from N64 data, so in N64 units: a model
                    // with Link's 21 limb names from another file, re-exported and rescaled, takes the relative rule), OoT's Link to the game's (vanilla Link's ankles
                    // to the base of his neck onto the game's), so a model taller or shorter than Link in OoT stays so
                    // (normalising each to Link's height made every play-as model Link's size)
                    var age = targetName.Contains("Child", StringComparison.OrdinalIgnoreCase) ? Source.N64.N64Skeleton.LinkAge.Child : Source.N64.N64Skeleton.LinkAge.Adult;
                    var w = Source.N64.N64Skeleton.VanillaLink(age).RestWorld();
                    float oot = (w[10].Translation.Y - (w[5].Translation.Y + w[8].Translation.Y) / 2) * Source.N64.N64ModelBuilder.UnitScale;
                    if (oot > 1e-4f)
                    {
                        align.Scale = (tNeckY - ankles.Average()) / oot;
                        align.How = System.Text.RegularExpressions.Regex.Replace(
                            align.How.Replace("height from ankles to head", $"OoT Link's size to the game's ({age.ToString().ToLowerInvariant()}: the model keeps its height relative to Link)", StringComparison.Ordinal),
                            @"scale [0-9.]+$", $"scale {align.Scale:0.###}");
                    }
                }
                else
                {
                    align.Scale *= (tNeckY - ankles.Average()) / (tHeadY - ankles.Average());
                    align.How = System.Text.RegularExpressions.Regex.Replace(
                        align.How.Replace("height from ankles to head", "height from ankles to head (the N64 head limb's pivot at the game's neck)", StringComparison.Ordinal),
                        @"scale [0-9.]+$", $"scale {align.Scale:0.###}");
                }
            }
        }
        fit.Scale = align.Scale;
        var G = align.Matrix;
        if (align.How.Length > 0 && !opt.KeepSourceSize) fit.Notes.Add(align.How);
        if (!align.Valid) fit.Warnings.Add("hips/head/feet not mapped on both skeletons: scaled by overall mesh height only");

        var bind = new Matrix4x4[nb];      // source rest frames after alignment (rigid)
        for (int i = 0; i < nb; i++) bind[i] = Source.ModelImporter.Rigid(src.Bones[i].BindWorld * G);
        var tpos = target.Bones.Select(b => b.BindWorld.Translation).ToArray();

        // ---------------------------------------------------------------- 2. re-pose
        var D = new Matrix4x4[nb];
        var children = Enumerable.Range(0, nb).Select(_ => new List<int>()).ToArray();
        var depth = new int[nb];
        for (int i = 0; i < nb; i++) if (src.Bones[i].Parent is int p && p >= 0 && p < nb) children[p].Add(i);
        for (int i = 0; i < nb; i++) { int d = 0; for (int q = src.Bones[i].Parent; q >= 0 && d <= nb; q = src.Bones[q].Parent) d++; depth[i] = d; }
        var rotated = new List<(string Bone, float Deg)>();
        var stretched = new List<(string Bone, float K)>();
        var Q = new Quaternion[nb];        // accumulated world rotation of each bone's frame
        // each D[i] as stretch-about-a-point then rigid move: v' = Q (S (v - h)) + h' (for dual-quaternion blending)
        var dqR = new Quaternion[nb]; var dqT = new Vector3[nb]; var stH = new Vector3[nb]; var stM = new Matrix4x4[nb];
        float maxSnap = 0; string? maxSnapBone = null;
        Vector3? headPivot = null;   // the N64 head limb's pivot (the base of the neck), where it lands
        var limbAxes = new Dictionary<int, (Vector3 A, Vector3 B, float K)>();   // N64 limbs stretched along their length (source bone -> its axis in game space)
        // finger bones the file has spread beside the fingers they move go back into them
        if (opt.Repose && !opt.KeepSourceSize && HandBones.IntoFingers(src, s2t, target, children, bind, G) is > 0 and var seated)
            fit.Notes.Add($"{seated} fingers had their bones beside them; they were turned back into the fingers");
        // a hand whose bones lie back to front in it is turned like the other one, and its fingers stay as they are
        var restAt = bind.Select(b => b.Translation).ToArray();
        var handBones = new[] { "L", "R" }.Where(_ => opt.Repose && !opt.KeepSourceSize).ToDictionary(s => s, s => HandBones.Mirrored(src, s2t, target, tpos, G, restAt, s));
        foreach (var (s, _) in handBones.Where(h => h.Value != null)) fit.Warnings.Add($"the bones of the {(s == "L" ? "left" : "right")} hand lie in it back to front; it was turned like the {(s == "L" ? "right" : "left")} hand, and its fingers don't move on their own");
        foreach (int i in Enumerable.Range(0, nb).OrderBy(x => depth[x]))
        {
            int parent = src.Bones[i].Parent;
            var pd = parent >= 0 ? D[parent] : Matrix4x4.Identity;
            var qp = parent >= 0 ? Q[parent] : Quaternion.Identity;
            int j = s2t[i];
            bool body = j >= 0 && RigSlots.ByTarget.ContainsKey(target.Bones[j].Name);
            int anc = BoneMapper.NearestMappedAncestor(src, s2t, i);
            bool segStart = body && (anc < 0 || s2t[anc] != j);
            // bones that don't start a game segment (twist helpers, hair, cloth, face) move exactly like their parent
            if (!segStart || !opt.Repose && !opt.SnapJoints || opt.KeepSourceSize)
            {
                D[i] = pd; Q[i] = qp;
                if (parent >= 0) { dqR[i] = dqR[parent]; dqT[i] = dqT[parent]; stH[i] = stH[parent]; stM[i] = stM[parent]; }
                else { dqR[i] = Quaternion.Identity; dqT[i] = Vector3.Zero; stH[i] = Vector3.Zero; stM[i] = Matrix4x4.Identity; }
                continue;
            }

            var restHead = bind[i].Translation;
            var head = Vector3.Transform(restHead, pd);
            // (the N64 head limb isn't snapped: the head part stays on the chest as in the file)
            var newHead = opt.SnapJoints && i != headAtNeck ? tpos[j] : head;
            if (i == headAtNeck) headPivot = newHead;
            float snap = Vector3.Distance(head, newHead);
            if (snap > maxSnap) { maxSnap = snap; maxSnapBone = target.Bones[j].Name; }
            var R = Quaternion.Identity;
            float k = 1; var u = Vector3.Zero;
            var entry = RigSlots.ByTarget[target.Bones[j].Name];
            // limbs only: arm/leg angles are pose (T vs A, legs apart); spine, neck, head, feet keep the source's shape
            // (a leaning neck or a heeled shoe is part of the design, and rotating them would push shoes through the floor)
            // (keeping proportions, the clavicle isn't turned: its slope is where the model's shoulders sit, not pose; turned to
            // Link's it raised or dropped the shoulder by a few cm, a shrug. The arm turns into the A-pose at the shoulder)
            if (opt.Repose && (entry.Slot.Part is Part.UpperArm or Part.Forearm or Part.Hand or Part.Finger or Part.Thigh or Part.Calf
                               || entry.Slot.Part is Part.Clavicle && opt.SnapJoints))
            {
                var (tc, sc) = ChainChild(entry.ChainChild, i, target, s2t, children, depth);
                var mirrored = entry.Slot.Part is Part.Hand or Part.Finger ? handBones.GetValueOrDefault(entry.Slot.Side == 1 ? "L" : "R") : null;
                if (tc >= 0 && sc >= 0 && (mirrored == null || entry.Slot.Part == Part.Hand))
                {
                    var restDir = mirrored?.Along ?? bind[sc].Translation - restHead;
                    var dirS = Vector3.Transform(restDir, qp);
                    var dirT = tpos[tc] - tpos[j];
                    if (dirS.LengthSquared() > 1e-12f && dirT.LengthSquared() > 1e-12f)
                    {
                        R = Arc(Vector3.Normalize(dirS), Vector3.Normalize(dirT));
                        // the hand: also match the palm's roll (index -> little finger across the knuckles)
                        if (entry.Slot.Part == Part.Hand)
                        {
                            string sd = entry.Slot.Side == 1 ? "L" : "R";
                            var (ti, si) = ChainChild([$"Finger_B_1_{sd}", $"Wrist_Finger_B_{sd}"], i, target, s2t, children, depth);
                            var (tl, sl) = ChainChild([$"Finger_E_1_{sd}", $"Wrist_Finger_E_{sd}", $"Finger_D_1_{sd}", $"Wrist_Finger_D_{sd}"], i, target, s2t, children, depth);
                            if (ti >= 0 && si >= 0 && tl >= 0 && sl >= 0)
                            {
                                var latS = Vector3.Transform(Vector3.Transform(mirrored?.Across ?? bind[si].Translation - bind[sl].Translation, qp), R);
                                var latT = tpos[ti] - tpos[tl];
                                var axis = Vector3.Normalize(dirT);
                                latS -= axis * Vector3.Dot(latS, axis); latT -= axis * Vector3.Dot(latT, axis);
                                if (latS.LengthSquared() > 1e-12f && latT.LengthSquared() > 1e-12f)
                                {
                                    latS = Vector3.Normalize(latS); latT = Vector3.Normalize(latT);
                                    float ang = MathF.Atan2(Vector3.Dot(Vector3.Cross(latS, latT), axis), Vector3.Dot(latS, latT));
                                    R = Quaternion.Concatenate(R, Quaternion.CreateFromAxisAngle(axis, ang));
                                }
                            }
                        }
                        float deg = 2 * MathF.Acos(Math.Clamp(MathF.Abs(R.W), 0, 1)) * 180 / MathF.PI;
                        if (deg > 1) rotated.Add((target.Bones[j].Name, deg));
                        // stretch the segment along its length so the next joint lands on the game's joint too
                        if (opt.SnapJoints && opt.StretchLimbs)
                        {
                            float raw = dirT.Length() / restDir.Length();
                            k = Math.Clamp(raw, 0.6f, 1.6f);
                            u = Vector3.Normalize(restDir);
                            if (MathF.Abs(raw - 1) > 0.15f) stretched.Add((target.Bones[j].Name, raw));
                            if (src.FromN64 && opt.ScaleN64Sections && MathF.Abs(k - 1) > 0.02f) limbAxes[i] = (tpos[j], tpos[tc], k);
                        }
                    }
                }
            }
            Q[i] = Quaternion.Concatenate(qp, R);
            // keeping proportions: the model's own joint, where the build puts the game's joint. The N64 head limb
            // pivots at the base of the neck: the game's Neck goes there and its Head above it by the game's neck
            if (!opt.SnapJoints)
            {
                if (i == headAtNeck)
                {
                    fit.Joints.TryAdd("Neck", newHead);
                    fit.Joints.TryAdd("Head", newHead + (tpos[tHeadBone] - tpos[tNeck]));
                }
                else fit.Joints.TryAdd(target.Bones[j].Name, newHead);
            }
            var d = Matrix4x4.CreateTranslation(-restHead);
            if (k != 1)
            {
                var st = Matrix4x4.Identity;
                float e = k - 1;
                st.M11 += e * u.X * u.X; st.M12 += e * u.X * u.Y; st.M13 += e * u.X * u.Z;
                st.M21 += e * u.Y * u.X; st.M22 += e * u.Y * u.Y; st.M23 += e * u.Y * u.Z;
                st.M31 += e * u.Z * u.X; st.M32 += e * u.Z * u.Y; st.M33 += e * u.Z * u.Z;
                d *= st;
            }
            D[i] = d * Matrix4x4.CreateFromQuaternion(Q[i]) * Matrix4x4.CreateTranslation(newHead);
            {
                var sm = Matrix4x4.Identity;
                if (k != 1) { float e = k - 1; sm.M11 += e * u.X * u.X; sm.M12 += e * u.X * u.Y; sm.M13 += e * u.X * u.Z; sm.M21 += e * u.Y * u.X; sm.M22 += e * u.Y * u.Y; sm.M23 += e * u.Y * u.Z; sm.M31 += e * u.Z * u.X; sm.M32 += e * u.Z * u.Y; sm.M33 += e * u.Z * u.Z; }
                dqR[i] = Quaternion.Normalize(Q[i]); dqT[i] = newHead - Vector3.Transform(restHead, dqR[i]); stH[i] = restHead; stM[i] = sm;
            }
        }
        // bones back to front don't say which finger is which either: curled by them the fist came apart, so it stays one piece
        foreach (var (s, h) in handBones)
            if (h != null) s2t = [.. s2t.Select(t => t >= 0 && target.Bones[t].Name is var n && n.StartsWith("Finger_", StringComparison.Ordinal) && n.EndsWith("_" + s, StringComparison.Ordinal) ? target.Bone("Wrist_" + s) : t)];
        if (stretched.Count > 0) fit.Notes.Add("limb lengths differ, stretched to the game's: " + string.Join(", ", stretched.Take(10).Select(x => $"{x.Bone} x{x.K:0.00}")) + (stretched.Count > 10 ? $" (+{stretched.Count - 10} more)" : ""));
        var big = rotated.Where(r => r.Deg >= 10).OrderByDescending(r => r.Deg).ToList();
        if (big.Count > 0) fit.Notes.Add("re-posed to the game's bind pose: " + string.Join(", ", big.Take(12).Select(r => $"{r.Bone} {r.Deg:0} deg")) + (big.Count > 12 ? $" (+{big.Count - 12} more)" : ""));
        var wild = rotated.Where(r => r.Deg > 120 && !r.Bone.StartsWith("Finger") && !r.Bone.StartsWith("Wrist_Finger")).ToList();
        if (wild.Count > 0) fit.Warnings.Add("large corrections (check the mapping): " + string.Join(", ", wild.Select(r => $"{r.Bone} {r.Deg:0} deg")));
        if (FitTurns.Shins(rotated) is { } shins) fit.Warnings.Add(shins);
        if (FreeHands.Words(src, s2t, target) is { } free) fit.Warnings.Add(free);
        // face bones (FaceBoneMap): keeping proportions, each mapped game face bone goes to its source bone, moved with
        // the head, so the rest face is the import's own and an expression turns its lids and lips about its own points.
        // A game pivot sitting on a mapped face bone (the eyelid pivots on Eyeball_Root, a Ph_ helper on its brow) goes
        // with it: the lids then close about the import's eye centre, not the target's
        // (a file with the game's own eye bones, an exported character, says all of that itself: its eyes keep their bones)
        bool eyesTold = FaceBoneMap.HasGameEyes(src, s2t, target);
        var lidRows = opt.KeepSourceSize || opt.SnapJoints || eyesTold ? null : FaceBoneMap.Lids(src, s2t, target);
        var face = opt.KeepSourceSize || opt.SnapJoints || eyesTold || IsGameModel(src) ? null : FaceShape.Of(src, s2t, target, lidRows);
        if (face != null) fit.Notes.Add(face.Summary);
        if (!opt.KeepSourceSize && !opt.SnapJoints)
        {
            var faceAt = new List<(int T, Vector3 P)>();
            if (face != null) foreach (var (bone, p) in face.Joints) fit.Joints[bone] = Vector3.Transform(Vector3.Transform(p, G), D[face.Head]);
            if (lidRows != null) foreach (var (lid, p) in lidRows.Joints) fit.Joints[lid] = Vector3.Transform(Vector3.Transform(p, G), D[lidRows.Head]);
            for (int i = 0; i < nb; i++)
                if (s2t[i] is int ft and >= 0 && FaceBoneMap.IsFaceTarget(target, ft) && fit.Joints.TryAdd(target.Bones[ft].Name, Vector3.Transform(bind[i].Translation, D[i])))
                    faceAt.Add((ft, fit.Joints[target.Bones[ft].Name]));
            for (int t = 0; t < target.Bones.Count && faceAt.Count > 0; t++)
            {
                if (!FaceBoneMap.IsFaceTarget(target, t) || fit.Joints.ContainsKey(target.Bones[t].Name)) continue;
                foreach (var (ft, p) in faceAt)
                    if (Vector3.Distance(tpos[t], tpos[ft]) < 1e-3f) { fit.Joints[target.Bones[t].Name] = p; break; }
            }
        }
        // palm bones the file has none of (most rigs): between its own wrist and knuckle, as far along as the game's. Left
        // at the game's distance they sat outside a smaller hand (Darunia's 18 cm from the wrist of a 10 cm hand) and
        // swung its fingers into spikes
        if (!opt.KeepSourceSize && !opt.SnapJoints)
            foreach (var side in new[] { "_L", "_R" })
                foreach (char f in "BCDE")
                {
                    string wn = "Wrist" + side, pn = $"Wrist_Finger_{f}{side}", kn = $"Finger_{f}_1{side}";
                    int w = target.Bone(wn), p = target.Bone(pn), k = target.Bone(kn);
                    if (w < 0 || p < 0 || k < 0 || fit.Joints.ContainsKey(pn) || !fit.Joints.TryGetValue(wn, out var wrist) || !fit.Joints.TryGetValue(kn, out var knuckle)) continue;
                    var palm = tpos[k] - tpos[w];
                    float along = palm.LengthSquared() < 1e-8f ? 0 : Math.Clamp(Vector3.Dot(tpos[p] - tpos[w], palm) / palm.LengthSquared(), 0, 1);
                    fit.Joints[pn] = Vector3.Lerp(wrist, knuckle, along);
                }
        // an elbow, wrist, knee or ankle the file has no bone for: where the shape bends
        if (shape != null && !opt.KeepSourceSize && !opt.SnapJoints && shape.Place(s2t, src, target, fit.Joints, (p, b) => Vector3.Transform(Vector3.Transform(p, G), D[b])) is > 0 and var placed)
            fit.Notes.Add($"{placed} joints the file has no bones for were placed where the shape bends");
        if (!opt.KeepSourceSize && !opt.SnapJoints && fit.Joints.Count > 0)
            fit.Notes.Add($"kept the model's own proportions: {fit.Joints.Count} of the game's joints go to the model's (no limb stretched)");
        if (!opt.KeepSourceSize && maxSnap > 0.08f * align.TargetHeight) fit.Warnings.Add($"joints moved up to {maxSnap * 100:0} cm onto the game skeleton (at {maxSnapBone}): the proportions differ a lot, expect stretching near that joint");

        // ---------------------------------------------------------------- 3. weights onto the game skeleton
        int rootTarget = new[] { "Waist", "Skl_Root", "Spine_1" }.Select(target.Bone).FirstOrDefault(x => x >= 0, 0);
        var toTarget = new int[nb];
        // an unmapped face bone (the rest of a lid row, the eyelashes) follows the nearest mapped bone of its face part,
        // so the whole lid blinks, not only the bone that took the game's lid
        var faceTo = FaceBoneMap.Reweight(src, s2t, target);
        for (int i = 0; i < nb; i++)
        {
            int a = s2t[i] >= 0 ? i : BoneMapper.NearestMappedAncestor(src, s2t, i);
            toTarget[i] = faceTo[i] >= 0 ? faceTo[i] : a >= 0 ? s2t[a] : rootTarget;
        }
        var segs = BodySegments(target);
        int autoWeighted = 0; float tall = src.Meshes.SelectMany(x => x.Positions).Select(p => p.Y).DefaultIfEmpty().Max() - src.Meshes.SelectMany(x => x.Positions).Select(p => p.Y).DefaultIfEmpty().Min();
        var Grot = G; Grot.Translation = Vector3.Zero;
        foreach (var m in src.Meshes)
        {
            int n = m.VertexCount;
            var pos = new Vector3[n]; var nrm = new Vector3[n];
            var tan = m.Tangents != null ? new Vector4[n] : null;
            var bi = new int[n * MeshData.MaxInfluences]; var bw = new float[n * MeshData.MaxInfluences];
            var acc = new Dictionary<int, float>();
            var loose = Boneless(m) ? LooseSkin.Of(m, [.. m.Positions.Select(p => NearestSegment(segs, tpos, Vector3.Transform(p, G), rootTarget))], tall) : null;
            for (int v = 0; v < n; v++)
            {
                var p = Vector3.Transform(m.Positions[v], G);
                var nn = v < m.Normals.Length ? Vector3.TransformNormal(m.Normals[v], Grot) : Vector3.UnitY;
                var tt = tan != null ? Vector3.TransformNormal(new Vector3(m.Tangents![v].X, m.Tangents[v].Y, m.Tangents[v].Z), Grot) : Vector3.Zero;
                Vector3 op = Vector3.Zero, on = Vector3.Zero, ot = Vector3.Zero;
                float wsum = 0;
                acc.Clear();
                // Dual-quaternion blending of each bone's turn (keeps volume where a joint is re-posed, e.g. a T-pose
                // shoulder turned 45 degrees into the game's A-pose; linear blending collapsed sleeves and armpits),
                // with the limb stretch blended linearly before it.
                Quaternion br = default, bd = default; Vector3 sp = Vector3.Zero; Quaternion first = default; bool any = false;
                for (int k = 0; k < MeshData.MaxInfluences; k++)
                {
                    int idx = v * MeshData.MaxInfluences + k;
                    if (idx >= m.Weights.Length) break;
                    float w = m.Weights[idx]; int b = m.BoneIndices[idx];
                    if (!(w > 0) || b < 0 || b >= nb) continue;
                    var qr = dqR[b];
                    if (!any) { first = qr; any = true; }
                    if (Quaternion.Dot(first, qr) < 0) qr = -qr;
                    var t = dqT[b];
                    var qd = new Quaternion(t.X, t.Y, t.Z, 0) * qr * 0.5f;
                    br += qr * w; bd += qd * w;
                    sp += (stH[b] + Vector3.Transform(p - stH[b], stM[b])) * w;
                    wsum += w;
                    if (lidRows != null && lidRows.To[b] is >= 0 and var lidTo)
                    {
                        // a lid near the eye's corner closes less than its middle; the rest stays on the head
                        float part = w * lidRows.Share[b]; if (part > 0) acc[lidTo] = acc.GetValueOrDefault(lidTo) + part;
                        if (w > part) acc[toTarget[lidRows.Head]] = acc.GetValueOrDefault(toTarget[lidRows.Head]) + w - part;
                        continue;
                    }
                    acc[toTarget[b]] = acc.GetValueOrDefault(toTarget[b]) + w;
                }
                if (face != null && face.Takes(m.Positions[v], out int eyeLid, out float eyeShare))
                {
                    acc.Clear(); if (eyeShare > 0) acc[eyeLid] = eyeShare;
                    if (eyeShare < 1) acc[toTarget[face.Head]] = 1 - eyeShare;
                }
                if (wsum > 0 && br.Length() > 1e-6f)
                {
                    sp /= wsum;
                    float len = br.Length();
                    br = Quaternion.Multiply(br, 1f / len); bd = Quaternion.Multiply(bd, 1f / len);
                    var tq = bd * Quaternion.Conjugate(br) * 2f;
                    op = Vector3.Transform(sp, br) + new Vector3(tq.X, tq.Y, tq.Z);
                    on = Vector3.Transform(nn, br);
                    if (tan != null) ot = Vector3.Transform(tt, br);
                }
                else if (wsum > 0)
                {
                    for (int k = 0; k < MeshData.MaxInfluences; k++)
                    {
                        int idx = v * MeshData.MaxInfluences + k;
                        if (idx >= m.Weights.Length) break;
                        float w = m.Weights[idx]; int b = m.BoneIndices[idx];
                        if (!(w > 0) || b < 0 || b >= nb) continue;
                        op += Vector3.Transform(p, D[b]) * w; on += Vector3.TransformNormal(nn, D[b]) * w;
                        if (tan != null) ot += Vector3.TransformNormal(tt, D[b]) * w;
                    }
                    op /= wsum;
                }
                else
                {
                    // no weights (static mesh / no armature): bind rigidly to the nearest game body bone
                    op = p; on = nn; ot = tt;
                    if (loose != null) foreach (var (b, w) in loose[v]) acc[b] = w; else acc[NearestSegment(segs, tpos, p, rootTarget)] = 1;
                    autoWeighted++;
                }
                pos[v] = op;
                nrm[v] = on.LengthSquared() > 1e-20f ? Vector3.Normalize(on) : Vector3.UnitY;
                if (tan != null) tan[v] = new Vector4(ot.LengthSquared() > 1e-20f ? Vector3.Normalize(ot) : Vector3.UnitX, m.Tangents![v].W);
                var top = acc.Where(x => x.Value >= opt.MinWeight).OrderByDescending(x => x.Value).Take(K).ToList();
                if (top.Count == 0) top = acc.OrderByDescending(x => x.Value).Take(1).ToList();
                float s = top.Sum(x => x.Value);
                for (int k = 0; k < top.Count; k++) { bi[v * MeshData.MaxInfluences + k] = top[k].Key; bw[v * MeshData.MaxInfluences + k] = top[k].Value / s; }
            }
            var fm = new MeshData
            {
                Name = m.Name, Material = m.Material, Positions = pos, Normals = nrm, Tangents = tan,
                Uv0 = m.Uv0, Indices = m.Indices, BoneIndices = bi, Weights = bw,
            };
            fm.CopyOptionalFrom(m);   // second UVs, colours, extras and where they came from
            fit.Meshes.Add(fm);
        }
        // keeping proportions: the soles on the game's floor. The ankles were lined up with the game's, but a model whose
        // ankles sit higher or lower over its soles than the game's would then sink into the floor or float; its own
        // ankle height is kept (the joints move with it), and the game fits its animations to the model's height
        if (!opt.KeepSourceSize && !opt.SnapJoints && fit.Meshes.Count > 0 && target.Meshes.Count > 0)
        {
            var feet = new[] { "Ankle_L", "Ankle_R", "Toe_L", "Toe_R" }.Select(target.Bone).Where(b => b >= 0).ToHashSet();
            float low = float.MaxValue;
            foreach (var m in fit.Meshes)
                for (int v = 0; v < m.VertexCount; v++)
                {
                    int best = -1; float bw = 0;
                    for (int k = 0; k < MeshData.MaxInfluences; k++)
                        if (m.Weights[v * MeshData.MaxInfluences + k] > bw) { bw = m.Weights[v * MeshData.MaxInfluences + k]; best = m.BoneIndices[v * MeshData.MaxInfluences + k]; }
                    if (feet.Contains(best)) low = MathF.Min(low, m.Positions[v].Y);
                }
            float dy = low == float.MaxValue ? 0 : target.Bounds().Min.Y - low;
            if (MathF.Abs(dy) > 1e-4f)
            {
                var up = new Vector3(0, dy, 0);
                foreach (var m in fit.Meshes) for (int v = 0; v < m.VertexCount; v++) m.Positions[v] += up;
                foreach (var key in fit.Joints.Keys.ToList()) fit.Joints[key] += up;
                if (MathF.Abs(dy) >= 0.005f) fit.Notes.Add($"stood on the game's floor: the model's soles were {MathF.Abs(dy) * 100:0.0} cm {(dy > 0 ? "below" : "above")} it with its ankles on the game's");
            }
            // the one uniform scale matched to the game character (design E1: hip height by default), about the point on
            // the floor under the hips, so the soles stay on the floor and only the size changes
            if (!src.FromN64 && SizeTo(opt.Size ?? SizeRule.OotRelative, fit, target, leftOut: name => src.WhyLeftOut(src.ObjectOf(name)) != null, unitsKnown: src.UnitsKnown) is { } sized || src.FromN64 && opt.Size is { } rule && (sized = SizeTo(rule, fit, target)!) != null) fit.Notes.Add(sized);
        }
        // an N64 Link model's head, sized to the game's head: OoT's adult Link carries a smaller head on the same body
        // than this game's Link (one model: its top 8.6 cm under Link's, its eyes 5 cm under his), so with the body
        // on Link's joints the head sat low and small, the worn head gear (hung on Link's Head_2, made for his skull)
        // floated over it and the hands came up to its eyes. The head part is scaled about its own pivot at the base of
        // the neck, uniformly (the face keeps its shape), until its top meets the top of the game's head.
        if (limbAxes.Count > 0 && LimbSections(src, fit.Meshes, limbAxes) is { } ls) fit.Notes.Add(ls);
        // an N64 Link model's parts reshaped toward the game character's (the head to its height without growing wider,
        // shoulders, sections, hands, feet), each about its own pivot, seams kept
        if (headAtNeck >= 0 && src.FromN64 && !opt.KeepSourceSize && opt.SnapJoints && opt.MatchN64Proportions > 0 && fit.Meshes.Count == src.Meshes.Count)
        {
            var pieceOf = new Dictionary<int, N64Proportions.Key?>();
            N64Proportions.Key? PartOf(int mi, int v)
            {
                var sm = src.Meshes[mi];
                int best = -1; float bw = 0;
                for (int k = 0; k < MeshData.MaxInfluences && v * MeshData.MaxInfluences + k < sm.Weights.Length; k++)
                    if (sm.Weights[v * MeshData.MaxInfluences + k] > bw) { bw = sm.Weights[v * MeshData.MaxInfluences + k]; best = sm.BoneIndices[v * MeshData.MaxInfluences + k]; }
                if (best < 0 || best >= nb) return null;
                int tb = toTarget[best];
                if (!pieceOf.TryGetValue(tb, out var key)) pieceOf[tb] = key = N64Proportions.PieceOfBone(target, tb);
                return key;
            }
            var lim = new N64Proportions.Limits(opt.MatchN64Proportions, opt.N64SectionMin, opt.N64SectionMax, FaceStretch: opt.N64FaceStretch);
            var applied = N64Proportions.Apply(target, fit.Meshes, PartOf, lim, skipHead: opt.ScaleN64Head);
            if (applied.FirstOrDefault(f => f.Key.Piece == N64Proportions.Piece.Head && f.Skipped) is { } h)
                fit.Notes.Add($"N64 model kept its own proportions: its head is x{h.RawAlong:0.00} the game character's height and x{h.RawW:0.00} its width, too far from Link's to be the same character's");
            else if (applied.Count > 0)
                fit.Notes.Add($"N64 model reshaped toward the game character's proportions (strength {opt.MatchN64Proportions:0.##}; seams kept): {N64Proportions.Describe(applied)}");
        }
        if (headAtNeck >= 0 && headPivot is { } pivot && src.FromN64 && !opt.KeepSourceSize && opt.ScaleN64Head
            && HeadScale(src, fit.Meshes, target, tHeadBone, headAtNeck, pivot) is { } hs)
            fit.Notes.Add(hs);
        if (opt.BlendRigidSeams && src.FromN64 && !opt.KeepSourceSize)
        {
            int blended = BlendRigidSeams(fit.Meshes, target);
            if (blended > 0) fit.Notes.Add($"smoothed the joints of an N64 model: {blended:N0} vertices near the triangles that bridge two limbs share their weight with the other limb, so the skin bends instead of tearing");
        }
        if (autoWeighted > 0) fit.Warnings.Add($"{autoWeighted:N0} vertices had no skin weights; bound to the nearest game body bones, piece by piece");
        int maxUsed = fit.Meshes.Count == 0 ? 0 : fit.Meshes.Max(MaxInfluencesUsed);
        fit.Notes.Add($"{fit.Meshes.Count} meshes, up to {maxUsed} influences per vertex (limit {K}), {fit.Meshes.SelectMany(x => x.BoneIndices.Where((b, k) => x.Weights[k] > 0)).Distinct().Count()} game bones used");
        return fit;
    }

    /// An N64 limb stretched to the game's joints (x k along its length) also grows across, by up to k in its middle and
    /// not at all at its two ends (1 + (k - 1) sin(pi t), t along the game's bone): the stretch alone made the forearms
    /// (x1.26) and thighs (x1.11) of one model longer at the same thickness, "thin". The ends stay as they were, so
    /// the seams with the limbs above and below don't move. Vertices are moved by their weight on the stretched limb.
    static string? LimbSections(SourceModel src, List<MeshData> meshes, Dictionary<int, (Vector3 A, Vector3 B, float K)> axes)
    {
        if (meshes.Count != src.Meshes.Count) return null;
        const int K = MeshData.MaxInfluences;
        int moved = 0;
        for (int mi = 0; mi < meshes.Count; mi++)
        {
            var sm = src.Meshes[mi]; var fm = meshes[mi];
            for (int v = 0; v < fm.VertexCount; v++)
            {
                float all = 0; var shift = Vector3.Zero;
                for (int k = 0; k < K && v * K + k < sm.Weights.Length; k++)
                {
                    float w = sm.Weights[v * K + k]; int b = sm.BoneIndices[v * K + k];
                    if (!(w > 0)) continue;
                    all += w;
                    if (!axes.TryGetValue(b, out var a)) continue;
                    var ax = a.B - a.A; float len = ax.Length(); if (len < 1e-4f) continue; ax /= len;
                    var p = fm.Positions[v];
                    float t = Math.Clamp(Vector3.Dot(p - a.A, ax) / len, 0, 1);
                    var radial = p - a.A - Vector3.Dot(p - a.A, ax) * ax;
                    shift += w * radial * ((a.K - 1) * MathF.Sin(MathF.PI * t));
                }
                if (all <= 0 || shift.LengthSquared() < 1e-12f) continue;
                fm.Positions[v] += shift / all;
                moved++;
            }
        }
        return moved == 0 ? null : $"N64 limbs stretched to the game's joints grow as thick in their middle (ends unchanged): {string.Join(", ", axes.Select(x => $"{src.Bones[x.Key].Name} x{x.Value.K:0.00}"))} ({moved:N0} vertices)";
    }

    /// Scales an own-shape fit evenly (meshes and the model's joints) so its hips (<see cref="SizeRule.HipHeight"/>) or its
    /// head top (<see cref="SizeRule.StandingHeight"/>) are at the game character's height above the floor, about the
    /// point on the floor under its Waist. Returns the note, or why it kept the size it had.
    /// <param name="leftOut">meshes that start left out (hidden in the file, props): no measure for the head</param>
    internal static string? SizeTo(SizeRule rule, FittedModel fit, PreviewModel target, bool anyScale = false, Func<string, bool>? leftOut = null, bool unitsKnown = false)
    {
        if (fit.Meshes.Count == 0 || target.Meshes.Count == 0) return null;
        float floor = target.Bounds().Min.Y, want = 0, have = 0; bool giant = anyScale;   // giant: any scale is right
        if (rule is SizeRule.HipHeight or SizeRule.OotRelative && TooTall(fit, target, floor, rule == SizeRule.HipHeight)) { rule = SizeRule.StandingHeight; giant = true; }
        if (rule == SizeRule.OotRelative) return null;
        if (rule == SizeRule.ExactHeight)
        {
            // an edit of the character itself stands on its joints: a new hat or haircut is no reason to resize the body; a
            // head that can't be measured (no skin on the head joint, or the joint near its top) goes by the neck
            if (target.Bone("Head") is not (>= 0 and var th) || !fit.Joints.TryGetValue("Head", out var at) || OnItsJoints(fit, target)
                || HeadCrown.Of(target, target.Bones[th].BindWorld.Translation.Y) is not { } its || HeadCrown.Of(fit, target, at.Y, leftOut) is not { } mine || mine - at.Y < 0.05f * (mine - floor))
                return SizeTo(SizeRule.GameHeight, fit, target, anyScale) is { } byNeck ? byNeck + (OnItsJoints(fit, target) ? "" : "; the top of its head couldn't be measured") : null;
            want = its - floor; have = mine - floor; giant |= Upright(fit, target, floor, mine);
        }
        else if (rule == SizeRule.GameHeight)
        {
            int tn = target.Bone("Head");
            if (tn < 0 || !fit.Joints.TryGetValue("Head", out var neck)) return SizeTo(SizeRule.StandingHeight, fit, target, anyScale);
            want = target.Bones[tn].BindWorld.Translation.Y - floor; have = neck.Y - floor;
        }
        else if (rule == SizeRule.HipHeight)
        {
            string[] hips = ["Leg_1_L", "Leg_1_R"];
            var t = hips.Select(target.Bone).Where(b => b >= 0).Select(b => target.Bones[b].BindWorld.Translation.Y).ToList();
            var m = hips.Where(fit.Joints.ContainsKey).Select(n => fit.Joints[n].Y).ToList();
            if (t.Count == 0 || m.Count == 0) return "size: kept the fit's scale: the model's hip joints weren't found, so it couldn't be matched to the game character's hip height";
            want = t.Average() - floor; have = m.Average() - floor;
        }
        else
        {
            int head = target.Bone("Head");
            if (HeadTop(target, head) is not { } top) return "size: kept the fit's scale: the game character has no head to measure";
            want = top - floor;
            bool Under(int b) { for (int n = 0; b >= 0 && b < target.Bones.Count && n < 512; b = target.Bones[b].Parent, n++) if (b == head) return true; return false; }
            float mt = float.MinValue;
            foreach (var mm in fit.Meshes)
                for (int v = 0; v < mm.VertexCount; v++)
                {
                    int best = -1; float bw = 0;
                    for (int k = 0; k < MeshData.MaxInfluences && v * MeshData.MaxInfluences + k < mm.Weights.Length; k++)
                        if (mm.Weights[v * MeshData.MaxInfluences + k] > bw) { bw = mm.Weights[v * MeshData.MaxInfluences + k]; best = mm.BoneIndices[v * MeshData.MaxInfluences + k]; }
                    if (best >= 0 && mm.Positions[v].Y > mt && Under(best)) mt = mm.Positions[v].Y;
                }
            if (mt == float.MinValue) return "size: kept the fit's scale: no part of the model follows its head, so it couldn't be matched to the game character's height";
            have = mt - floor;
            // a round body whose whole skeleton sits at its feet: its head joint says nothing about its height
            if (BodyTop(fit) - floor > 1.4f * have) { have = BodyTop(fit) - floor; giant = true; }
        }
        // real height: the head top where the file puts it, in metres (the fit's scale undone; the game's units are metres)
        if (rule == SizeRule.RealHeight) want = fit.Scale > 1e-6f ? have / fit.Scale : 0;
        // a giant of the game (over 7 m): keeping its own height means a figure of its own size, not a giant;
        // a file exactly one or two units tall was made to fit a box, and says nothing about its size
        if (rule == SizeRule.RealHeight && HeadTop(target, target.Bone("Head")) is { } far && far - floor > Giant)
        {
            giant = true;
            if (want is < 0.4f or > 3f || MathF.Abs(want - MathF.Round(want)) < 0.01f) want = 1.6f;
        }
        if (have < 0.05f || want < 0.05f) return null;
        float s = want / have;
        // the height the question states for this file is given, however far the fit's scale was off it (a child's short
        // legs stretched to a man's): the two checks below are for a file that says nothing about its size
        bool own = rule == SizeRule.RealHeight && !giant && unitsKnown && Check.SizeFit.OwnHeight(fit, target, leftOut) != null;
        // neither its file's size nor the fit's is one a character can have here (a cat whose stub legs were stretched to Link's)
        if (!own && rule == SizeRule.RealHeight && (s < 0.5f || s > 2f) && TooTall(fit, target, floor, false, 1.2f)) return SizeTo(SizeRule.StandingHeight, fit, target, true);
        if (!own && !giant && (s < 0.5f || s > 2f)) return $"size: kept the fit's scale: matching the {(rule == SizeRule.HipHeight ? "hip height" : rule == SizeRule.RealHeight ? "real height" : rule is SizeRule.GameHeight or SizeRule.ExactHeight ? "game character's height" : "standing height")} would scale it x{s:0.00} (check the bone mapping)";
        if (MathF.Abs(s - 1) < 1e-4f) return null;
        float before = fit.Scale;
        Rescale(fit, target, s);
        return $"size: {ImportFit.Words(rule)}: one uniform scale x{s:0.000} over the fit's x{before:0.000} (x{fit.Scale:0.000} in all); {(rule == SizeRule.HipHeight ? "hips" : rule == SizeRule.GameHeight ? "neck" : "head top")} {want * 100:0.0} cm above the floor, {(rule == SizeRule.RealHeight ? "its own height from the file" : "as the game character's")}";
    }

    /// Whether a fit's main joints are the game character's own (within 1 cm).
    static bool OnItsJoints(FittedModel fit, PreviewModel target)
    {
        string[] main = ["Head", "Neck", "Spine_2", "Arm_1_L", "Arm_1_R", "Arm_2_L", "Arm_2_R", "Leg_1_L", "Leg_1_R", "Leg_2_L", "Leg_2_R"];
        var both = main.Where(n => fit.Joints.ContainsKey(n) && target.Bone(n) >= 0).ToList();
        return both.Count > 6 && both.All(n => Vector3.Distance(fit.Joints[n], target.Bones[target.Bone(n)].BindWorld.Translation) < 0.01f);
    }

    /// The height (metres) a figure gets on a character its joints can't be matched to: the character's own, or the file's
    /// when asked for and believable; on a giant a person's, never the giant's.
    internal static float Height(float file, float character, SizeRule? rule)
    {
        bool told = file is >= 0.2f and <= 3f && MathF.Abs(file - MathF.Round(file)) > 0.01f, big = character > Giant;
        return rule == SizeRule.RealHeight && told ? file : big ? told ? file : 1.6f : character;
    }

    /// A game character taller than this (metres) is no measure for a person.
    const float Giant = 3.5f;
    internal static bool IsGiant(PreviewModel target) { var b = target.Bounds(); return b.Max.Y - b.Min.Y > 2 * Giant; }

    /// Gives an outfit the scale of the model it belongs to: the two files' shared bones say how their units compare.
    /// Null: it has it already, or they share too few bones to tell.
    internal static string? SizeLike(FittedModel fit, SourceModel src, ImportPlan like, PreviewModel target)
    {
        var at = like.Source.Bones.GroupBy(b => b.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().BindWorld.Translation, StringComparer.Ordinal);
        var both = src.Bones.GroupBy(b => b.Name, StringComparer.Ordinal).Where(g => at.ContainsKey(g.Key)).Select(g => (Mine: g.First().BindWorld.Translation, Its: at[g.Key])).ToList();
        if (both.Count < 8 || fit.Scale < 1e-6f) return null;
        static float Spread(IReadOnlyList<Vector3> p) { var c = p.Aggregate(Vector3.Zero, (a, b) => a + b) / p.Count; return MathF.Sqrt(p.Average(x => Vector3.DistanceSquared(x, c))); }
        float mine = Spread(both.Select(b => b.Mine).ToList()), its = Spread(both.Select(b => b.Its).ToList());
        if (mine < 1e-6f || its < 1e-6f) return null;
        float units = its / mine; if (MathF.Abs(units - 1) < 0.1f) units = 1;   // the same units, in another pose or with a longer coat
        float s = like.Fitted.Scale * units / fit.Scale;
        if (MathF.Abs(s - 1) < 1e-3f) return null;
        Rescale(fit, target, s);
        return $"size: as the model it is an outfit of (x{s:0.000})";
    }

    /// Scales a fit evenly about the point on the floor under its Waist.
    static void Rescale(FittedModel fit, PreviewModel target, float s)
    {
        var w = fit.Joints.TryGetValue("Waist", out var wj) ? wj : target.Bone("Waist") is int tw and >= 0 ? target.Bones[tw].BindWorld.Translation : Vector3.Zero;
        var pivot = new Vector3(w.X, target.Bounds().Min.Y, w.Z);
        foreach (var mm in fit.Meshes) for (int v = 0; v < mm.VertexCount; v++) mm.Positions[v] = pivot + (mm.Positions[v] - pivot) * s;
        foreach (var key in fit.Joints.Keys.ToList()) fit.Joints[key] = pivot + (fit.Joints[key] - pivot) * s;
        fit.Scale *= s;
    }

    /// A big head on tiny legs (a cartoon cat): with its hips at the game character's it would stand far over everybody.
    static bool TooTall(FittedModel fit, PreviewModel target, float floor, bool byHips, float over = 1.4f)
    {
        if (HeadTop(target, target.Bone("Head")) is not { } top) return false;
        string[] hips = ["Leg_1_L", "Leg_1_R"];
        var t = hips.Select(target.Bone).Where(b => b >= 0).Select(b => target.Bones[b].BindWorld.Translation.Y).ToList(); var m = hips.Where(fit.Joints.ContainsKey).Select(n => fit.Joints[n].Y).ToList();
        float s = t.Count > 0 && m.Count > 0 && m.Average() - floor > 0.01f ? (t.Average() - floor) / (m.Average() - floor) : 1;
        if (!byHips || s is < 0.5f or > 2) s = 1;   // the scale it would keep
        return s * (BodyTop(fit) - floor) > over * (top - floor);
    }

    /// Whether the crown found is a standing body's own: soles on the floor, hips, neck and crown one over the other, nothing
    /// much of the body over it. Then the bones are mapped well and any scale to the character's height is right: a fit is as
    /// far off as its limbs were short (Tails, whose stub legs were stretched to the character's, stood at twice its height).
    static bool Upright(FittedModel fit, PreviewModel target, float floor, float crown)
    {
        float tall = crown - floor, low = fit.Meshes.SelectMany(m => m.Positions).Min(p => p.Y);
        float? At(string joint) => fit.Joints.TryGetValue(joint, out var p) ? (p.Y - floor) / tall : null;
        return MathF.Abs(low - floor) < 0.05f * tall && BodyTop(fit) - floor < 1.25f * tall
            && At("Leg_1_L") is { } left && At("Leg_1_R") is { } right && MathF.Abs(left - right) < 0.05f && left > 0.08f
            && At("Neck") is { } neck && neck > left && At("Head") is { } head && head >= neck && head < 0.95f;
    }

    /// How high the body reaches: the middle of what reaches highest, not a horn or a flag pole.
    static float BodyTop(FittedModel fit)
    {
        var ys = fit.Meshes.SelectMany(x => x.Positions).Select(p => p.Y).Order().ToList();
        return ys.Count == 0 ? 0 : ys[(int)(0.97f * (ys.Count - 1))];
    }

    /// The most an N64 head is scaled to meet the game's head (either way): past this the model isn't Link-shaped.
    public const float MaxHeadScale = 1.35f, MinHeadScale = 0.85f;

    /// The top of the game's head (the highest vertex following its Head bone or a bone under it, hair included), in
    /// the model's bind pose; null when the target has no such vertex.
    public static float? HeadTop(PreviewModel target, int headBone)
    {
        if (headBone < 0) return null;
        bool Under(int b) { for (int n = 0; b >= 0 && n < 512; b = target.Bones[b].Parent, n++) if (b == headBone) return true; return false; }
        float top = float.MinValue;
        foreach (var m in target.Meshes)
            for (int v = 0; v < m.Positions.Length; v++)
            {
                int best = -1; float bw = 0;
                for (int k = 0; k < m.Influences; k++) if (m.Weights[v * m.Influences + k] > bw) { bw = m.Weights[v * m.Influences + k]; best = m.Bones[v * m.Influences + k]; }
                if (best >= 0 && m.Positions[v].Y > top && Under(best)) top = m.Positions[v].Y;
            }
        return top == float.MinValue ? null : top;
    }

    /// Scales an N64 model's head part (the vertices of its head limb, by their weight on it) uniformly about the
    /// head's pivot so its top meets the game's head top (<see cref="HeadTop"/>), within
    /// <see cref="MinHeadScale"/>..<see cref="MaxHeadScale"/>. Returns the note, or null when nothing changed.
    static string? HeadScale(SourceModel src, List<MeshData> meshes, PreviewModel target, int tHead, int headLimb, Vector3 pivot)
    {
        if (HeadTop(target, tHead) is not { } want || meshes.Count != src.Meshes.Count) return null;
        int nb = src.Bones.Count;
        var inHead = new bool[nb];
        for (int b = 0; b < nb; b++) for (int a = b, n = 0; a >= 0 && n <= nb; a = src.Bones[a].Parent, n++) if (a == headLimb) { inHead[b] = true; break; }
        const int K = MeshData.MaxInfluences;
        var hw = new float[meshes.Count][];
        float top = float.MinValue;
        for (int mi = 0; mi < meshes.Count; mi++)
        {
            var sm = src.Meshes[mi]; var fm = meshes[mi];
            hw[mi] = new float[fm.VertexCount];
            for (int v = 0; v < fm.VertexCount; v++)
            {
                float w = 0, all = 0;
                for (int k = 0; k < K && v * K + k < sm.Weights.Length; k++)
                {
                    float x = sm.Weights[v * K + k]; int b = sm.BoneIndices[v * K + k];
                    if (!(x > 0) || b < 0 || b >= nb) continue;
                    all += x; if (inHead[b]) w += x;
                }
                hw[mi][v] = all > 0 ? w / all : 0;
                if (hw[mi][v] >= 0.5f) top = MathF.Max(top, fm.Positions[v].Y);
            }
        }
        if (top == float.MinValue || top - pivot.Y < 0.02f || want - pivot.Y < 0.02f) return null;
        float raw = (want - pivot.Y) / (top - pivot.Y), s = Math.Clamp(raw, MinHeadScale, MaxHeadScale);
        if (MathF.Abs(s - 1) < 0.02f) return null;
        int moved = 0;
        for (int mi = 0; mi < meshes.Count; mi++)
        {
            var fm = meshes[mi];
            for (int v = 0; v < fm.VertexCount; v++)
            {
                if (hw[mi][v] <= 0) continue;
                fm.Positions[v] = pivot + (fm.Positions[v] - pivot) * (1 + (s - 1) * hw[mi][v]);
                moved++;
            }
        }
        return $"head sized to the game's: the N64 head's top was {(want - top) * 100:0.0} cm {(want > top ? "under" : "over")} the game's head top; scaled x{s:0.00} about its pivot at the base of the neck ({moved:N0} vertices, uniformly, so the face keeps its shape){(s != raw ? $" (x{raw:0.00} wanted, limited to {MinHeadScale:0.00}..{MaxHeadScale:0.00})" : "")}";
    }

    /// Rings of vertices on each side of a seam that take part of the other limb's weight.
    public const int SeamRings = 2;

    /// An N64 model's vertices follow one limb each, and the triangles bridging two limbs (the skinned joints) are all
    /// that holds the skin together: posed, those stretch alone, 10 to 30 cm at an imported model's hips and knees. This spreads the
    /// bend over the vertices of those triangles and <see cref="SeamRings"/> rings of their neighbours on each side:
    /// linearly from the seam outwards, a vertex at ring d (0 = on a bridging triangle) of a seam between its limb and
    /// another gives (SeamRings + 1 - d) / (2 SeamRings + 3) of its weight to the other limb, so each band of the joint
    /// bends by the same small part. Only triangles bridging two limbs at most three bones apart in the game skeleton
    /// count (an N64 torso on Spine_1 meets the upper arm across Spine_2 and the clavicle), only vertices on one bone
    /// are changed, and a vertex always keeps at least half on its own limb (its limb stays the one it follows most).
    /// Returns how many vertices changed.
    internal static int BlendRigidSeams(List<MeshData> meshes, PreviewModel target, int rings = SeamRings)
    {
        const int K = MeshData.MaxInfluences;
        int Parent(int b) => b >= 0 && b < target.Bones.Count ? target.Bones[b].Parent : -1;
        bool Near(int a, int b)
        {
            for (int x = a, i = 0; x >= 0 && i <= 3; x = Parent(x), i++) if (x == b) return true;
            for (int x = b, i = 0; x >= 0 && i <= 3; x = Parent(x), i++) if (x == a) return true;
            return false;
        }
        int changed = 0;
        foreach (var m in meshes)
        {
            int n = m.VertexCount;
            // the one bone of each rigid vertex (-1: already blended, or unweighted)
            var bone = new int[n];
            for (int v = 0; v < n; v++)
            {
                int b = -1, count = 0;
                for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0) { b = m.BoneIndices[v * K + k]; count++; }
                bone[v] = count == 1 ? b : -1;
            }
            // seams: bridging triangles between two nearby limbs; ring 0 = their vertices
            var share = new Dictionary<int, float>[n];
            var adj = new List<int>[n];
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
                foreach (var (x, y) in new[] { (a, b), (b, c), (c, a) }) { (adj[x] ??= []).Add(y); (adj[y] ??= []).Add(x); }
            }
            var seams = new Dictionary<(int Own, int Other), List<int>>();
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
                if (bone[a] < 0 || bone[b] < 0 || bone[c] < 0) continue;
                var bs = new[] { bone[a], bone[b], bone[c] }.Distinct().ToArray();
                if (bs.Length != 2 || !Near(bs[0], bs[1])) continue;
                foreach (int v in new[] { a, b, c })
                {
                    int other = bone[v] == bs[0] ? bs[1] : bs[0];
                    var key = (bone[v], other);
                    if (!seams.TryGetValue(key, out var list)) seams[key] = list = [];
                    list.Add(v);
                }
            }
            foreach (var ((own, other), start) in seams)
            {
                // rings outwards over the vertices of the same limb
                var depth = new Dictionary<int, int>();
                var queue = new Queue<int>();
                foreach (int v in start) if (depth.TryAdd(v, 0)) queue.Enqueue(v);
                while (queue.Count > 0)
                {
                    int v = queue.Dequeue();
                    if (depth[v] >= rings || adj[v] == null) continue;
                    foreach (int u in adj[v]) if (bone[u] == own && depth.TryAdd(u, depth[v] + 1)) queue.Enqueue(u);
                }
                foreach (var (v, d) in depth)
                {
                    float w = (float)(rings + 1 - d) / (2 * rings + 3);
                    var s = share[v] ??= [];
                    s[other] = Math.Max(s.GetValueOrDefault(other), w);
                }
            }
            for (int v = 0; v < n; v++)
            {
                if (share[v] is not { Count: > 0 } s) continue;
                var others = s.OrderByDescending(x => x.Value).Take(K - 1).ToList();
                float total = others.Sum(x => x.Value), scale = total > 0.5f ? 0.5f / total : 1;
                int own = bone[v];
                for (int k = 0; k < K; k++) { m.BoneIndices[v * K + k] = 0; m.Weights[v * K + k] = 0; }
                m.BoneIndices[v * K] = own; m.Weights[v * K] = 1 - total * scale;
                for (int i = 0; i < others.Count; i++) { m.BoneIndices[v * K + 1 + i] = others[i].Key; m.Weights[v * K + 1 + i] = others[i].Value * scale; }
                changed++;
            }
        }
        return changed;
    }

    public static int MaxInfluencesUsed(MeshData m)
    {
        int best = 0;
        for (int v = 0; v < m.VertexCount; v++)
        {
            int c = 0;
            for (int k = 0; k < MeshData.MaxInfluences; k++) if (m.Weights[v * MeshData.MaxInfluences + k] > 0) c++;
            best = Math.Max(best, c);
        }
        return best;
    }

    /// The first chain-child game bone that exists and has a mapped source descendant of <paramref name="i"/>
    /// (the shallowest one, so twist helpers in between are skipped).
    static (int Target, int Source) ChainChild(string[] names, int i, PreviewModel target, int[] s2t, List<int>[] children, int[] depth)
    {
        foreach (var name in names)
        {
            int tc = target.Bone(name);
            if (tc < 0) continue;
            var q = new Queue<int>(children[i]);
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                if (s2t[c] == tc) return (tc, c);
                foreach (int g in children[c]) q.Enqueue(g);
            }
        }
        return (-1, -1);
    }

    static List<(int Bone, int Child)> BodySegments(PreviewModel t)
    {
        var l = new List<(int, int)>();
        foreach (var e in RigSlots.All)
        {
            int b = t.Bone(e.Target);
            if (b < 0) continue;
            int c = e.ChainChild.Select(t.Bone).FirstOrDefault(x => x >= 0, -1);
            l.Add((b, c));
        }
        return l;
    }

    static bool Boneless(MeshData m) => !m.Weights.Any(w => w > 0);

    static int NearestSegment(List<(int Bone, int Child)> segs, Vector3[] tpos, Vector3 p, int fallback)
    {
        float best = float.MaxValue; int bi = fallback;
        foreach (var (b, c) in segs)
        {
            var a = tpos[b];
            float d;
            if (c >= 0)
            {
                var ab = tpos[c] - a;
                float t = ab.LengthSquared() > 1e-12f ? Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0, 1) : 0;
                d = Vector3.DistanceSquared(p, a + ab * t);
            }
            else d = Vector3.DistanceSquared(p, a);
            if (d < best) { best = d; bi = b; }
        }
        return bi;
    }

    /// Shortest rotation taking unit vector a onto unit vector b.
    static Quaternion Arc(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f)
        {
            var ax = Vector3.Cross(Vector3.UnitX, a);
            if (ax.LengthSquared() < 1e-6f) ax = Vector3.Cross(Vector3.UnitY, a);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(ax), MathF.PI);
        }
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

}
