using System.Numerics;
using System.Text;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Maps a source armature onto a game skeleton: exact game names first, then common naming conventions
/// (Mixamo, Blender/Rigify, Unity/VRChat/VRM humanoid, Unreal, Valve Biped, MMD), then hierarchy and geometry
/// (leg chains down to the lowest bones, arms out to the widest, spine between, left/right by side of the body).
/// Hair/cloth/face bones the game doesn't share stay unmapped: their weights go to the nearest mapped ancestor.
public static class BoneMapper
{
    /// The bones of a second pair of hands beside the arms, which fly off in one move of the game they are from (a
    /// rocket punch): fingers and hand of a side with no upper arm above them, while the same side has an arm with both.
    public static bool[] SecondHands(SourceModel src, IReadOnlyList<Slot?> slot)
    {
        var spare = new bool[slot.Count];
        bool Under(int b, Func<int, bool> of) { for (int p = b, c = 0; p >= 0 && c++ < slot.Count; p = src.Bones[p].Parent) if (of(p)) return true; return false; }
        foreach (int side in new[] { 1, -1 })
        {
            bool Is(int b, params Part[] parts) => slot[b] is { } s && s.Side == side && parts.Contains(s.Part);
            var fingers = Enumerable.Range(0, slot.Count).Where(b => Is(b, Part.Finger) && Under(b, p => Is(p, Part.Hand))).ToList();
            var off = fingers.Where(b => !Under(b, p => Is(p, Part.UpperArm))).ToList(); if (off.Count < 3 || fingers.Count - off.Count < 3) continue;
            var tops = new HashSet<int>();
            foreach (int b in off) { int top = b; for (int p = b, c = 0; p >= 0 && c++ < slot.Count; p = src.Bones[p].Parent) if (Is(p, Part.Forearm, Part.Hand)) top = p; tops.Add(top); }
            for (int b = 0; b < spare.Length; b++) spare[b] |= Under(b, tops.Contains);
        }
        return spare;
    }

    /// Corrects name slots by hierarchy: a twist/roll bone takes its parent's limb segment, and a finger word in the head is no finger.
    static void HierarchyFixups(SourceModel src, Slot?[] slotOf, int[] mapped)
    {
        var second = SecondHands(src, slotOf); for (int i = 0; i < slotOf.Length; i++) if (second[i] && mapped[i] < 0) slotOf[i] = null;
        // the head of something held (a skull on a sword's chain) is no head, when the body has one of its own
        bool Held(int i) { for (int a = src.Bones[i].Parent, c = 0; a >= 0 && c++ < slotOf.Length; a = src.Bones[a].Parent) if (slotOf[a] is { Part: Part.Hand, Twist: false }) return true; return false; }
        var heads = Enumerable.Range(0, slotOf.Length).Where(i => slotOf[i] is { Part: Part.Head or Part.Neck or Part.Eye }).ToList(); var held = heads.Where(Held).ToList();
        if (heads.Any(i => slotOf[i] is { Part: Part.Head } && !held.Contains(i))) foreach (int i in held) if (mapped[i] < 0) slotOf[i] = null;
        for (int i = 0; i < slotOf.Length; i++)
        {
            int p = src.Bones[i].Parent;
            // "L_Foreleg_a" under "L_UpperLeg_a" is the lower leg; anywhere else a foreleg is an animal's front one
            if (mapped[i] < 0 && slotOf[i] == null && p >= 0 && slotOf[p] is { Part: Part.Thigh, Twist: false } up && NameClassifier.Tokenize(src.Bones[i].Name) is var ws && ws.Contains("foreleg") && !ws.Any(NameClassifier.Helper))
                slotOf[i] = new Slot(Part.Calf, up.Side, 0, '\0');
            if (mapped[i] >= 0 || slotOf[i] is not { } s) continue;
            if (IsTwistName(src.Bones[i].Name) && p >= 0 && slotOf[p] is { } ps && ps.Side == s.Side
                && ps.Part is Part.UpperArm or Part.Forearm or Part.Thigh or Part.Calf && (ps.Part != s.Part || !s.Twist))
                slotOf[i] = new Slot(ps.Part, s.Side, 0, '\0', Twist: true);
            else if (s.Part == Part.Finger)
                for (int a = p; a >= 0; a = src.Bones[a].Parent)
                {
                    if (slotOf[a] is { Part: Part.Hand or Part.Finger or Part.Forearm }) break;
                    if (slotOf[a] is { Part: Part.Head or Part.Neck or Part.Eye }) { slotOf[i] = null; break; }
                }
        }
    }

    /// Keeps the eyeball slot only for "eye" bones that carry eyeball meshes: bones ringed round the eye that move face skin would hand that skin to the game's gameplay-only eye controller.
    static void EyeFixups(SourceModel src, Slot?[] slotOf, int[] mapped)
    {
        var eye = Enumerable.Range(0, slotOf.Length).Where(i => mapped[i] < 0 && slotOf[i] is { Part: Part.Eye }).ToHashSet();
        if (eye.Count == 0) return;
        // a file may keep helpers for its own game's eyes off the skeleton: where the head has an eye of that side, they are none
        bool OnHead(int i) { for (int p = src.Bones[i].Parent, c = 0; p >= 0 && c++ < src.Bones.Count; p = src.Bones[p].Parent) if (slotOf[p] is { Part: Part.Head }) return true; return false; }
        foreach (var side in eye.GroupBy(i => slotOf[i]!.Value.Side).ToList())
            if (side.Any(OnHead)) foreach (int i in side.Where(i => !OnHead(i)).ToList()) { slotOf[i] = null; eye.Remove(i); }
        const int K = MeshData.MaxInfluences;
        var inEyeMesh = new int[slotOf.Length]; var inOther = new int[slotOf.Length];
        foreach (var m in src.Meshes)
        {
            int nv = m.Positions.Length, weighted = 0, onEye = 0;
            for (int v = 0; v < nv; v++)
            {
                bool any = false, e = false;
                for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0.01f) { any = true; e |= eye.Contains(m.BoneIndices[v * K + k]); }
                if (any) weighted++; if (e) onEye++;
            }
            bool eyeMesh = weighted > 0 && onEye >= 0.8f * weighted;
            for (int v = 0; v < nv; v++)
                for (int k = 0; k < K; k++)
                    if (m.Weights[v * K + k] > 0.01f && eye.Contains(m.BoneIndices[v * K + k]))
                    { if (eyeMesh) inEyeMesh[m.BoneIndices[v * K + k]]++; else inOther[m.BoneIndices[v * K + k]]++; }
        }
        foreach (int i in eye) if (inOther[i] > inEyeMesh[i]) slotOf[i] = null;
    }

    /// Limbs named one joint up: shoulder-elbow-hand under a collar, shoulder-shoulder-arm-hand (Smash), leg-knee-foot. The
    /// names say which limb, the order in the chain which segment.
    static void LimbFixups(SrcSkel sk, Slot?[] a, int[] mapped)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            foreach (var (up, lo, end, before) in new[] { (Part.UpperArm, Part.Forearm, Part.Hand, Part.Clavicle), (Part.Thigh, Part.Calf, Part.Foot, Part.Hips) })
            {
                List<int> Of(Part p) => Enumerable.Range(0, a.Length).Where(i => mapped[i] < 0 && a[i] is { Twist: false } s && s.Part == p && s.Side == side && !sk.IsEnd(i)).OrderBy(sk.Depth).ToList();
                void Set(int i, Part p) => a[i] = new Slot(p, side, 0, '\0', Ordinal: true);
                var b = Of(before); var u = Of(up); var l = Of(lo); var e = Of(end);
                bool Line(int x, int y) => x != y && sk.IsAncestor(x, y);
                // collar, shoulder, elbow, each with helpers named after it ("elbow_L_AS00"): the shoulder is the upper arm, its helpers go with it
                if (u.Count == 0 && l.Count >= 1 && before == Part.Clavicle && b.FindLast(i => Line(i, l[0]) && !b.Any(j => Line(i, j) && Line(j, l[0]))) is var s && b.Contains(s) && sk.Pos(s) != sk.Pos(l[0])
                    && Enumerable.Range(0, a.Length).Any(i => a[i] is { Part: Part.Clavicle } c && c.Side == side && Line(i, s)))
                {
                    foreach (int i in b.Where(i => Line(s, i))) a[i] = null;
                    Set(s, up); continue;
                }
                // leg, knee: the second on the way to the foot (a helper beside it, "calf_L_AS01" under "knee_L", makes no thigh of the knee)
                var feet = Enumerable.Range(0, a.Length).Where(i => a[i] is { Twist: false } f && f.Part == end && f.Side == side && l.Count > 0 && Line(l[0], i)).ToList();   // (one with the game's own name too)
                if (u.Count == 0 && l.Count >= 2 && Line(l[0], l[1]) && (feet.Count == 0 || l.Skip(1).Any(i => Line(l[0], i) && feet.Any(f => Line(i, f))))) { Set(l[0], up); continue; }
                if (u.Count == 0 && l.Count == 1 && b.Count >= 2 && before == Part.Clavicle && Line(b[^1], l[0])) { Set(b[^1], up); continue; }  // collar, shoulder, elbow
                if (u.Count == 0 && l.Count == 1 && b.Count == 1 && before == Part.Clavicle && Line(b[0], l[0]) && Vector3.Distance(sk.Pos(b[0]), sk.Pos(l[0])) > 0.6f * Far(l[0], e)) { Set(b[0], up); continue; }   // shoulder, elbow
                if (l.Count == 0 && u.Count >= 2 && Line(u[0], u[^1])) { Set(u[^1], lo); continue; }                                      // arm 1, arm 2
                if (l.Count == 0 && u.Count == 1 && b.Count >= 2 && before == Part.Clavicle && Line(b[^1], u[0])) { Set(u[0], lo); Set(b[^1], up); }   // shoulder, shoulder, arm
            }
            float Far(int i, List<int> e) => e.Count > 0 ? Vector3.Distance(sk.Pos(i), sk.Pos(e[0])) : float.MaxValue;
        }
    }

    static bool IsTwistName(string name)
    {
        string w = name.ToLowerInvariant();
        return w.Contains("twist") || w.Contains("roll") || w.Contains("twst") || w.Contains('捩');
    }

    /// <param name="shape">the look at the model's shape taken before (<see cref="ShapeReview"/>); null: taken here when needed</param>
    public static RigMapping Map(SourceModel src, PreviewModel target, ShapeReview? shape = null)
    {
        int n = src.Bones.Count;
        var map = new RigMapping { SourceToTarget = Enumerable.Repeat(-1, n).ToArray() };
        var reason = new string?[n];
        var conf = new float[n];
        if (n == 0)
        {
            map.Warnings.Add("the source has no armature; the fitter will bind it to the nearest game bones by distance");
            map.UnmappedTarget.AddRange(RigSlots.All.Select(s => s.Target).Where(t => target.Bone(t) >= 0));
            return map;
        }
        var sk = new SrcSkel(src);
        var tgtIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < target.Bones.Count; i++) tgtIndex.TryAdd(target.Bones[i].Name, i);

        void Set(int s, int t, float c, string why) { map.SourceToTarget[s] = t; conf[s] = c; reason[s] = why; }

        // ---------------------------------------------------------------- 1. the game's own names
        int exact = 0;
        for (int i = 0; i < n; i++)
        {
            string nm = src.Bones[i].Name;
            if (tgtIndex.TryGetValue(nm, out int t) || tgtIndex.TryGetValue(StripNamespace(nm), out t)) { Set(i, t, 1f, "same name as the game bone"); exact++; }
        }
        // "Waist" is the game's name for the pelvis; above a bone named as the hips it is the lower back, which would
        // otherwise have no joint of its own and leave the whole bend to the ribs
        if (!RigFitter.IsGameModel(src) && tgtIndex.TryGetValue("Waist", out int pelvis))
            for (int i = 0; i < n; i++)
                if (map.SourceToTarget[i] == pelvis && Enumerable.Range(0, n).Any(h => h != i && map.SourceToTarget[h] < 0 && sk.IsAncestor(h, i) && NameClassifier.Classify(src.Bones[h].Name) is { Part: Part.Hips }))
                { Set(i, -1, 0, null!); exact--; }

        // the user's own picks come before any name
        foreach (var (game, own) in src.BoneChoice)
        {
            int s = src.Bones.FindIndex(b => b.Name == own);
            if (s < 0 || !tgtIndex.TryGetValue(game, out int t)) continue;
            for (int i = 0; i < n; i++) if (map.SourceToTarget[i] == t) Set(i, -1, 0, "another bone was picked for " + game);
            Set(s, t, 1f, "picked by you");
        }

        // ---------------------------------------------------------------- 2. naming conventions -> body slots
        var slotOf = new Slot?[n];
        for (int i = 0; i < n; i++)
        {
            if (map.SourceToTarget[i] >= 0) { slotOf[i] = RigSlots.ByTarget.GetValueOrDefault(target.Bones[map.SourceToTarget[i]].Name)?.Slot; continue; }
            slotOf[i] = NameClassifier.Classify(src.Bones[i].Name);
        }
        HierarchyFixups(src, slotOf, map.SourceToTarget);
        EyeFixups(src, slotOf, map.SourceToTarget);
        IdleHelpers(sk, slotOf, map.SourceToTarget);
        var byName = Enumerable.Range(0, n).Where(i => slotOf[i] != null && map.SourceToTarget[i] < 0).ToList();

        // ---------------------------------------------------------------- 3. structure (hierarchy + geometry)
        var structural = Structure.Detect(sk, slotOf, map.Warnings);

        // chain fix-ups for named bones: spine bones in order, finger segments in order, leg/arm words like Mixamo "LeftLeg"
        var assigned = new Slot?[n];
        for (int i = 0; i < n; i++) assigned[i] = slotOf[i];
        LimbFixups(sk, assigned, map.SourceToTarget);
        ResolveChains(sk, assigned, structural);
        // fill what the names didn't cover from the structural guess
        var named = new HashSet<string>(Enumerable.Range(0, n).Where(i => assigned[i] != null).Select(i => assigned[i]!.Value.Key));
        // a hand whose fingers have names: whatever else hangs from it (a bag) is none
        var handed = Enumerable.Range(0, n).Where(i => assigned[i] is { Part: Part.Finger }).Select(i => assigned[i]!.Value.Side).ToHashSet();
        for (int i = 0; i < n; i++)
            if (assigned[i] == null && structural.Slots[i] is { } g && !named.Contains(g.Key) && !sk.IsEnd(i) && !(g.Part == Part.Finger && handed.Contains(g.Side))) assigned[i] = g with { Geometric = true };

        // an elbow or knee on top of the joint above it (a helper there that points at the elbow) can't bend anything:
        // where another bone of that name is further down, that one is it
        foreach (var (part, above) in new[] { (Part.Forearm, Part.UpperArm), (Part.Calf, Part.Thigh) })
            foreach (int side in new[] { 1, -1 })
            {
                var tops = Enumerable.Range(0, n).Where(i => assigned[i] is { } a && a.Part == above && a.Side == side && !a.Twist).ToList(); if (tops.Count == 0) continue;
                var here = Enumerable.Range(0, n).Where(i => map.SourceToTarget[i] < 0 && assigned[i] is { } a && a.Part == part && a.Side == side).ToList();
                var top = sk.Pos(tops.MinBy(sk.Depth)); bool On(int i) => Vector3.Distance(sk.Pos(i), top) < 0.02f * sk.Height;
                if (here.Any(On) && here.Any(i => !On(i) && assigned[i] is { Twist: false })) foreach (int i in here.Where(On)) assigned[i] = null;
            }

        // a thigh is what the knee hangs from, an upper arm what the elbow does: a helper beside it may have the better name
        // ("hip_L00" next to "groin_L"). Taken for it, the thigh's skin stays with the hips and the shin tears off
        foreach (var (part, above) in new[] { (Part.Forearm, Part.UpperArm), (Part.Calf, Part.Thigh) })
            foreach (int side in new[] { 1, -1 })
            {
                bool Is(int i, Part p) => assigned[i] is { Twist: false } a && a.Part == p && a.Side == side;
                int low = Enumerable.Range(0, n).Where(i => Is(i, part) && sk.Weighted[i]).OrderBy(sk.Depth).DefaultIfEmpty(-1).First(); var tops = Enumerable.Range(0, n).Where(i => Is(i, above)).ToList();
                if (low < 0 || tops.Count == 0 || tops.Any(i => sk.IsAncestor(i, low) || map.SourceToTarget[i] >= 0)) continue;
                int own = src.Bones[low].Parent; while (own >= 0 && assigned[own] == null && Vector3.Distance(sk.Pos(own), sk.Pos(low)) < 0.08f * sk.Height) own = src.Bones[own].Parent;
                if (own < 0 || assigned[own] != null || map.SourceToTarget[own] >= 0 || tops.Min(i => Vector3.Distance(sk.Pos(own), sk.Pos(i))) > 0.12f * sk.Height) continue;
                foreach (int i in tops) assigned[i] = null;
                assigned[own] = new Slot(above, side, 0, '\0') { Geometric = true };
            }
        // the spine goes up in order: a chest that hangs from the upper back is above it, whatever the names say
        if (Enumerable.Range(0, n).Where(i => map.SourceToTarget[i] < 0 && assigned[i] is { Part: Part.Spine, Twist: false } && sk.Weighted[i]).OrderBy(sk.Depth).ToList() is { Count: > 1 } spine && spine.Zip(spine.Skip(1)).All(p => sk.IsAncestor(p.First, p.Second)))
        {
            var order = spine.Select(i => assigned[i]!.Value.Index).Order().ToList();
            for (int k = 0; k < spine.Count; k++) assigned[spine[k]] = assigned[spine[k]]!.Value with { Index = order[k] };
        }

        // no head: a bone named as the face carries it (small armoured knights: hips, body, face)
        bool Has(Part p) => assigned.Any(a => a is { } x && x.Part == p);
        int Own(string word) => Enumerable.Range(0, n).Where(i => assigned[i] == null && map.SourceToTarget[i] < 0 && sk.Weighted[i] && NameClassifier.Tokenize(src.Bones[i].Name).Contains(word)).OrderBy(sk.Depth).DefaultIfEmpty(-1).First();
        if (!Has(Part.Head) && Own("face") is >= 0 and var fc)
        {
            assigned[fc] = new Slot(Part.Head, 0, 0, '\0') { Geometric = true };
            if (!Has(Part.Spine) && Own("body") is >= 0 and var bd && sk.IsAncestor(bd, fc)) assigned[bd] = new Slot(Part.Spine, 0, 2, '\0') { Geometric = true };
        }

        foreach (int i in Enumerable.Range(0, n))
        {
            if (map.SourceToTarget[i] >= 0 || assigned[i] is not { } sl) continue;
            string? tname = RigSlots.TargetName(sl);
            if (tname == null || !tgtIndex.TryGetValue(tname, out int t)) continue;
            float c = sl.Geometric ? 0.6f : sl.Ordinal ? 0.8f : 0.9f;
            string why = sl.Geometric ? $"by position in the hierarchy ({sl.Describe()})" : sl.Ordinal ? $"name '{src.Bones[i].Name}' as {sl.Describe()}, by order in its chain" : $"name '{src.Bones[i].Name}' is {sl.Describe()}";
            if (sl.Twist) why += " (twist/roll helper, follows its segment)";
            // side check against the body: a 'left' bone should be on the character's left
            if (sl.Side != 0 && structural.Left is { } left && sk.Hips >= 0)
            {
                float d = Vector3.Dot(sk.Pos(i) - sk.Pos(sk.Hips), left);
                if (MathF.Abs(d) > 0.02f * sk.Height && MathF.Sign(d) != sl.Side) { c *= 0.6f; why += "; side disagrees with its position"; }
            }
            Set(i, t, c, why);
        }

        // ---------------------------------------------------------------- 3b. the shape: limbs nothing above could tell
        if (target.Bone("Arm_1_L") >= 0 && !RigFitter.IsGameModel(src) && !src.FromN64 && new[] { "Arm_1", "Arm_2", "Wrist", "Leg_1", "Leg_2", "Ankle" }.Any(g => Array.IndexOf(map.SourceToTarget, target.Bone(g + "_L")) < 0 || Array.IndexOf(map.SourceToTarget, target.Bone(g + "_R")) < 0))
            (shape ?? ShapeReview.Of(src)).Fill(src, map.SourceToTarget, target, i => conf[i] <= 0.6f, (s, t, why) => Set(s, t, t < 0 ? 0 : 0.55f, why));

        // ---------------------------------------------------------------- 4. sanity: exact-name extras far from their game bone
        var align = RigAlign.Compute(src, map.SourceToTarget, target);
        int demoted = 0;
        for (int i = 0; i < n; i++)
        {
            int t = map.SourceToTarget[i];
            if (t < 0 || RigSlots.ByTarget.ContainsKey(target.Bones[t].Name)) continue;
            var p = align.Apply(sk.Pos(i));
            float dist = Vector3.Distance(p, target.Bones[t].BindWorld.Translation);
            if (dist > 0.06f * align.TargetHeight)
            {
                Set(i, -1, 0, $"same name as {target.Bones[t].Name}, but {dist * 100:0} cm from it after fitting; follows its parent instead");
                demoted++;
            }
        }
        if (demoted > 0) map.Warnings.Add($"{demoted} same-named non-body bones sit far from the game's bone (different hair/cloth layout); their weights go to the nearest mapped parent");

        // ---------------------------------------------------------------- 5. the face (FaceBoneMap): lids, brows, lips onto
        // the game's face bones, so its expressions move an imported face (after step 4: face bones aren't demoted by distance)
        if (FaceBoneMap.Apply(src, target, map.SourceToTarget, conf, reason) is { } faceNote) map.Warnings.Add(faceNote);
        var faceTo = FaceBoneMap.Reweight(src, map.SourceToTarget, target);

        // ---------------------------------------------------------------- report
        for (int i = 0; i < n; i++)
        {
            int t = map.SourceToTarget[i];
            if (t >= 0) map.Matches.Add(new BoneMatch(i, src.Bones[i].Name, t, target.Bones[t].Name, conf[i], reason[i] ?? ""));
            else
            {
                int anc = NearestMappedAncestor(src, map.SourceToTarget, i);
                string why = reason[i] ?? (sk.IsEnd(i) ? "end/tip bone" : sk.Weighted[i] ? "no game equivalent" : "no game equivalent, no weights");
                string to = faceTo[i] >= 0 ? target.Bones[faceTo[i]].Name + " (nearest mapped bone of the same face part)" : anc >= 0 ? target.Bones[map.SourceToTarget[anc]].Name : "";
                map.Matches.Add(new BoneMatch(i, src.Bones[i].Name, -1, null, 0, why + (to.Length > 0 && sk.Weighted[i] ? $"; weights go to {to}" : "")));
            }
        }
        var mappedTargets = new HashSet<int>(map.SourceToTarget.Where(t => t >= 0));
        foreach (var s in RigSlots.All)
            if (target.Bone(s.Target) is int ti && ti >= 0 && !mappedTargets.Contains(ti)) map.UnmappedTarget.Add(s.Target);
        float have = 0, total = 0;
        foreach (var s in RigSlots.All.Where(s => s.CoreWeight > 0))
        {
            int ti = target.Bone(s.Target);
            if (ti < 0) continue;
            total += s.CoreWeight;
            if (mappedTargets.Contains(ti)) have += s.CoreWeight;
        }
        map.BodyCoverage = total > 0 ? have / total : 0;
        var missingCore = RigSlots.All.Where(s => s.CoreWeight > 0 && target.Bone(s.Target) >= 0 && !mappedTargets.Contains(target.Bone(s.Target))).Select(s => s.Target).ToList();
        if (missingCore.Count > 0) map.Warnings.Add("main body bones with nothing mapped: " + string.Join(", ", missingCore));
        int weightedUnmapped = Enumerable.Range(0, n).Count(i => map.SourceToTarget[i] < 0 && sk.Weighted[i]);
        if (weightedUnmapped > 0) map.Warnings.Add($"{weightedUnmapped} weighted source bones have no game equivalent (hair, cloth, extra helpers); their weights move to the nearest mapped parent");
        int otherTargets = target.Bones.Count(b => !mappedTargets.Contains(target.Bone(b.Name)) && !RigSlots.ByTarget.ContainsKey(b.Name));
        if (otherTargets > 0 && exact < n / 2) map.Warnings.Add($"{otherTargets} other game bones (face, hair/cloth physics, attachments) get no weights from this model");
        if (!align.Valid) map.Warnings.Add("couldn't find hips and head/feet on both skeletons; scale and alignment will use the mesh bounds");
        return map;
    }

    /// Text table for the CLI / logs.
    public static string Describe(RigMapping m, bool all = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Body coverage {m.BodyCoverage:P0}; {m.Matches.Count(x => x.TargetBone >= 0)} of {m.Matches.Count} source bones mapped");
        foreach (var x in m.Matches)
        {
            bool body = x.TargetName != null && RigSlots.ByTarget.ContainsKey(x.TargetName);
            if (!all && !body) continue;
            sb.AppendLine($"  {x.SourceName,-34} -> {x.TargetName ?? "-",-18} {(x.TargetBone >= 0 ? x.Confidence.ToString("0.00") : "    ")}  {x.Reason}");
        }
        if (!all)
        {
            var other = m.Matches.Where(x => !(x.TargetName != null && RigSlots.ByTarget.ContainsKey(x.TargetName))).ToList();
            int sameName = other.Count(x => x.TargetBone >= 0);
            if (sameName > 0) sb.AppendLine($"  + {sameName} other bones mapped by the same name (face, hair/cloth physics, helpers)");
            var moved = other.Where(x => x.TargetBone < 0 && x.Reason.Contains("weights go to ")).GroupBy(x => x.Reason[(x.Reason.IndexOf("weights go to ") + 14)..]).OrderByDescending(g => g.Count()).ToList();
            if (moved.Count > 0) sb.AppendLine($"  + {moved.Sum(g => g.Count())} unmapped weighted bones, weights moved to: " + string.Join(", ", moved.Select(g => $"{g.Key} ({g.Count()})")));
            int idle = other.Count(x => x.TargetBone < 0 && !x.Reason.Contains("weights go to "));
            if (idle > 0) sb.AppendLine($"  + {idle} unmapped bones without weights (ends, helpers)");
        }
        if (m.UnmappedTarget.Count > 0) sb.AppendLine("  unmapped game bones: " + string.Join(", ", m.UnmappedTarget));
        foreach (var w in m.Warnings) sb.AppendLine("  warning: " + w);
        return sb.ToString();
    }

    /// Named as the head.
    public static bool IsHead(string bone) => NameClassifier.Classify(bone) is { Part: Part.Head };

    public static int NearestMappedAncestor(SourceModel src, int[] map, int i)
    {
        for (int p = src.Bones[i].Parent; p >= 0; p = src.Bones[p].Parent) if (map[p] >= 0) return p;
        return -1;
    }

    static string StripNamespace(string s)
    {
        int k = Math.Max(s.LastIndexOf(':'), s.LastIndexOf('|'));
        return k >= 0 ? s[(k + 1)..] : s;
    }

    /// Helpers named like a limb that are none. A hand or foot that carries no skin, nor anything below it, and hangs from no limb (an aim or grip point at the floor)
    /// is not the hand or foot where a bone with skin has that name: taken for it, the elbow or knee would be sought
    /// halfway to it.
    static void IdleHelpers(SrcSkel sk, Slot?[] a, int[] map)
    {
        int n = a.Length; var live = new bool[n];
        for (int i = 0; i < n; i++) if (sk.Weighted[i]) for (int b = i, c = 0; b >= 0 && !live[b] && c++ <= n; b = sk.Src.Bones[b].Parent) live[b] = true;
        // the top of a skeleton, without skin, is what holds it ("ForeArm" the model's part, not the joint)
        for (int i = 0; i < n; i++)
            if (sk.Src.Bones[i].Parent < 0 && !sk.Weighted[i] && map[i] < 0 && a[i] is { Part: Part.Clavicle or Part.UpperArm or Part.Forearm or Part.Hand or Part.Finger or Part.Thigh or Part.Calf or Part.Foot or Part.Toe or Part.Eye or Part.Head or Part.Neck }) a[i] = null;
        for (int i = 0; i < n; i++)
        {
            if (live[i] || map[i] >= 0 || a[i] is not { Part: Part.Hand or Part.Foot } s) continue;
            bool Limb(int b) => a[b] is { Part: Part.UpperArm or Part.Forearm or Part.Thigh or Part.Calf };
            bool hangs = false; for (int b = sk.Src.Bones[i].Parent, c = 0; b >= 0 && c++ <= n; b = sk.Src.Bones[b].Parent) if (Limb(b)) { hangs = true; break; }
            if (!hangs && Enumerable.Range(0, n).Any(o => live[o] && a[o] is { } x && x.Part == s.Part && x.Side == s.Side)) a[i] = null;
        }
    }

    // ==================================================================== chain resolution
    static void ResolveChains(SrcSkel sk, Slot?[] a, Structure.Result st)
    {
        int n = a.Length;
        // spine: every bone classed as spine, in hierarchy order, split into Spine_1 / Spine_2 (the last one, the chest, is Spine_2)
        // Rigify names its neck and head spine.004..006: spine-named bones above the chest take the structural neck/head
        if (st.Chest >= 0)
            for (int i = 0; i < n; i++)
                if (a[i] is { Part: Part.Spine } && i != st.Chest && sk.IsAncestor(st.Chest, i))
                    a[i] = st.Slots[i] is { Part: Part.Neck or Part.Head } g ? g with { Ordinal = true } : new Slot(Part.Neck, 0, 0, '\0', Ordinal: true);
        var spine = Enumerable.Range(0, n).Where(i => a[i] is { Part: Part.Spine }).OrderBy(sk.Depth).ToList();
        if (spine.Count > 0)
        {
            // Rigify's DEF-spine (no separate hips bone) is the pelvis: the lowest spine bone that parents the thighs
            bool hasHips = Enumerable.Range(0, n).Any(i => a[i] is { Part: Part.Hips });
            if (!hasHips && st.Hips >= 0 && spine.Contains(st.Hips)) { a[st.Hips] = new Slot(Part.Hips, 0, 0, '\0', Ordinal: true); spine.Remove(st.Hips); }
            for (int k = 0; k < spine.Count; k++)
            {
                // the only one with a known name, above joints that have skin and none ("mback", "uback", "thorax"): those are the lower back
                int seg = spine.Count == 1 ? (Enumerable.Range(0, n).Any(i => a[i] == null && sk.Weighted[i] && st.Slots[i] is { Part: Part.Spine } && sk.IsAncestor(i, spine[0])) ? 2 : 1) : k == spine.Count - 1 ? 2 : k == 0 ? 1 : (k < spine.Count / 2.0 ? 1 : 2);
                a[spine[k]] = a[spine[k]]!.Value with { Index = seg, Ordinal = spine.Count > 2 };
            }
        }
        // necks: several neck bones all go to Neck (first one rotates, the rest follow)
        // limbs named only by word (Mixamo LeftLeg = calf, LeftArm = upper arm) are already resolved by the classifier.
        // fingers: segment numbers by depth within each finger
        foreach (var g in Enumerable.Range(0, n).Where(i => a[i] is { Part: Part.Finger }).GroupBy(i => (a[i]!.Value.Side, a[i]!.Value.Finger)))
        {
            var chain = g.Where(i => !sk.IsEnd(i)).OrderBy(sk.Depth).ToList();
            foreach (int i in g.Where(sk.IsEnd)) a[i] = null;   // Mixamo HandIndex4 / _end tips
            // a thumb's tip that isn't the last bone (an "_end" hangs from it): counted, it pushed two joints of the thumb onto one
            while (g.Key.Finger == 'A' && chain.Count > 3 && !sk.Live[chain[^1]]) { a[chain[^1]] = null; chain.RemoveAt(chain.Count - 1); }
            // a palm helper listed after the knuckle it stands beside, nearer the wrist and with none of the finger under it: taken in the
            // file's order the two changed places, and every finger folded back through the palm
            if (g.Key.Finger != 'A' && chain.Count > 3 && sk.Src.Bones[chain[0]].Parent is >= 0 and var palm && sk.Src.Bones[chain[1]].Parent == palm && sk.IsAncestor(chain[0], chain[2]) && !chain.Any(i => i != chain[1] && sk.IsAncestor(chain[1], i))
                && Vector3.Distance(sk.Pos(chain[1]), sk.Pos(palm)) < Vector3.Distance(sk.Pos(chain[0]), sk.Pos(palm))) (chain[0], chain[1]) = (chain[1], chain[0]);
            bool meta = chain.Count > 3 || chain.Any(i => a[i]!.Value.Metacarpal);
            int seg = 0;
            bool first = true;
            foreach (int i in chain)
            {
                var s = a[i]!.Value;
                bool isMeta = s.Metacarpal || (first && meta && chain.Count > 3);
                first = false;
                if (isMeta) { a[i] = s with { Index = 0, Metacarpal = true, Ordinal = true }; continue; }
                seg++;
                a[i] = s with { Index = Math.Min(3, seg), Ordinal = true };
            }
        }
    }

    // ==================================================================== source skeleton helpers
    internal sealed class SrcSkel
    {
        public readonly SourceModel Src;
        public readonly List<int>[] Children;
        public readonly bool[] Weighted;     // the bone itself has weights
        public readonly bool[] Live;         // it or a descendant has weights
        readonly int[] _depth;
        public float Height;
        public int Hips = -1;
        public SrcSkel(SourceModel src)
        {
            Src = src;
            int n = src.Bones.Count;
            Children = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
            _depth = new int[n];
            for (int i = 0; i < n; i++)
            {
                int p = src.Bones[i].Parent;
                if (p >= 0) { Children[p].Add(i); _depth[i] = _depth[p] + 1; }
            }
            Weighted = new bool[n]; var off = new HashSet<int>();
            foreach (var m in src.Meshes)
                for (int k = 0; k < m.BoneIndices.Length; k++)
                    if (m.Weights[k] > 0 && m.BoneIndices[k] >= 0 && m.BoneIndices[k] < n) Weighted[m.BoneIndices[k]] = true;
            Live = (bool[])Weighted.Clone();
            for (int i = n - 1; i >= 0; i--) if (Live[i] && src.Bones[i].Parent >= 0) Live[src.Bones[i].Parent] = true;
            // an ear, a sword or a cape's end by name is no hand or foot, however far out it sits (a cat's ears were taken for wrists)
            var limb = new bool[n]; for (int i = n - 1; i >= 0; i--) { limb[i] |= NameClassifier.Classify(src.Bones[i].Name) != null; if (limb[i] && src.Bones[i].Parent >= 0) limb[src.Bones[i].Parent] = true; }
            for (int i = 0; i < n; i++)
                if (!limb[i] && (src.Bones[i].Parent is >= 0 and var up && off.Contains(up) || NameClassifier.Tokenize(src.Bones[i].Name).Any(t => t is "ear" or "ears" or "prop" or "bag" or "purse" or "wpn" or "weapon" or "sword" or "shield" or "umbrella" or "mnt" or "mant" or "tail" or "eld" or "eye"))) { off.Add(i); Live[i] = false; }
            var b = Source.ModelImporter.Bounds(src);
            Height = MathF.Max(1e-3f, b.Max.Y - b.Min.Y);
            if (Height <= 1e-3f) Height = MathF.Max(1e-3f, Enumerable.Range(0, n).Select(i => Pos(i).Y).DefaultIfEmpty(1).Max() - Enumerable.Range(0, n).Select(i => Pos(i).Y).DefaultIfEmpty(0).Min());
        }
        public Vector3 Pos(int i) => Src.Bones[i].BindWorld.Translation;
        public int Depth(int i) => _depth[i];
        public bool IsEnd(int i)
        {
            // a leaf without weights: Blender's _end bones, Mixamo's HeadTop_End / HandIndex4, nubs
            return Children[i].Count == 0 && !Weighted[i];
        }
        public bool IsAncestor(int a, int d) { for (int p = d; p >= 0; p = Src.Bones[p].Parent) if (p == a) return true; return false; }
        public int Lca(int a, int b)
        {
            var up = new HashSet<int>();
            for (int p = a; p >= 0; p = Src.Bones[p].Parent) up.Add(p);
            for (int p = b; p >= 0; p = Src.Bones[p].Parent) if (up.Contains(p)) return p;
            return -1;
        }
        /// Bones from (exclusive) ancestor a down to (inclusive) d.
        public List<int> Path(int a, int d)
        {
            var l = new List<int>();
            for (int p = d; p >= 0 && p != a; p = Src.Bones[p].Parent) l.Add(p);
            l.Reverse();
            return l;
        }
        public IEnumerable<int> Descendants(int i) { foreach (int c in Children[i]) { yield return c; foreach (int d in Descendants(c)) yield return d; } }
    }

    // ==================================================================== structure detection
    internal static class Structure
    {
        public sealed class Result
        {
            public Slot?[] Slots = [];
            public int Hips = -1, Chest = -1;
            public Vector3? Left;       // character's left, from names or geometry
            public Vector3 Forward = Vector3.UnitZ;
        }

        public static Result Detect(SrcSkel sk, Slot?[] named, List<string> warnings)
        {
            int n = sk.Src.Bones.Count;
            var r = new Result { Slots = new Slot?[n] };
            var live = Enumerable.Range(0, n).Where(i => sk.Live[i]).ToList();
            if (live.Count < 4) return r;
            float h = sk.Height;

            int Find(Part p, int side) => Enumerable.Range(0, n).Where(i => named[i] is { } s && s.Part == p && (side == 0 || s.Side == side) && !s.Twist).OrderBy(sk.Depth).DefaultIfEmpty(-1).First();

            // facing from named sides, if any
            var lefts = Enumerable.Range(0, n).Where(i => named[i] is { Side: 1 } s && s.Part is Part.Thigh or Part.UpperArm or Part.Hand or Part.Clavicle or Part.Calf or Part.Foot).Select(sk.Pos).ToList();
            var rights = Enumerable.Range(0, n).Where(i => named[i] is { Side: -1 } s && s.Part is Part.Thigh or Part.UpperArm or Part.Hand or Part.Clavicle or Part.Calf or Part.Foot).Select(sk.Pos).ToList();
            Vector3? namedLeft = null;
            if (lefts.Count > 0 && rights.Count > 0)
            {
                var d = Avg(lefts) - Avg(rights); d.Y = 0;
                if (d.LengthSquared() > 1e-8f) namedLeft = Vector3.Normalize(d);
            }

            // feet: a mirrored pair of low bones whose common ancestor is reached in the fewest bones
            // (skirt and coat chains hang as low as the feet but are long chains of short bones)
            float minY = live.Min(i => sk.Pos(i).Y);
            Vector3 lateral = namedLeft ?? Vector3.UnitX;
            int footA = Find(Part.Foot, 1), footB = Find(Part.Foot, -1);
            if (footA < 0 || footB < 0)
            {
                var low = live.Where(i => sk.Pos(i).Y < minY + 0.15f * h).ToList();
                (footA, footB) = BestPair(sk, low, lateral, h, (a, b, c) => sk.Pos(c).Y > minY + 0.25f * h, preferLow: true);
                // legs hanging from the scene's own origin at the floor (GameCube rips): that bone is the hips, so it goes between them
                if (footA < 0)
                {
                    float Root(int c, int f) => sk.Path(c, f) is { Count: > 1 } p ? sk.Pos(p[0]).Y : float.MinValue;
                    (footA, footB) = BestPair(sk, low, lateral, h, (a, b, c) => MathF.Min(Root(c, a), Root(c, b)) > minY + 0.25f * h, preferLow: true);
                    if (footA >= 0) { int c = sk.Lca(footA, footB); sk.Src.Bones[c].BindWorld = Matrix4x4.CreateTranslation((sk.Pos(sk.Path(c, footA)[0]) + sk.Pos(sk.Path(c, footB)[0])) / 2 + new Vector3(0, 0.03f * h, 0)); }
                }
                // a chibi: the hips a hand's breadth above the feet, under a head half its height
                if (footA < 0) (footA, footB) = BestPair(sk, low, lateral, h, (a, b, c) => sk.Pos(c).Y > MathF.Max(sk.Pos(a).Y, sk.Pos(b).Y) + 0.05f * h, preferLow: true);
            }
            int hips = Find(Part.Hips, 0);
            if (footA >= 0 && footB >= 0)
            {
                int lca = sk.Lca(footA, footB);
                if (hips < 0 || (lca >= 0 && !sk.IsAncestor(hips, lca) && !sk.IsAncestor(lca, hips))) hips = lca;
            }
            if (hips < 0) { warnings.Add("couldn't find the hips (two legs) in the source armature"); return r; }
            r.Hips = sk.Hips = hips;
            r.Slots[hips] = new Slot(Part.Hips, 0, 0, '\0');

            // hands: a mirrored pair of the widest bones above the hips, not inside the legs
            int handA = Find(Part.Hand, 1), handB = Find(Part.Hand, -1);
            float LatH(int i) => Vector3.Dot(sk.Pos(i) - sk.Pos(hips), lateral);
            int legRootA = footA >= 0 && sk.IsAncestor(hips, footA) ? sk.Path(hips, footA).FirstOrDefault(-1) : -1;
            int legRootB = footB >= 0 && sk.IsAncestor(hips, footB) ? sk.Path(hips, footB).FirstOrDefault(-1) : -1;
            bool IsLeg(int i) => (legRootA >= 0 && sk.IsAncestor(legRootA, i)) || (legRootB >= 0 && sk.IsAncestor(legRootB, i));
            var upper = live.Where(i => i != hips && !IsLeg(i)).ToList();
            int tipA = -1, tipB = -1;
            if (upper.Count > 1)
            {
                float maxLat = upper.Max(i => MathF.Abs(LatH(i)));
                var wide = upper.Where(i => MathF.Abs(LatH(i)) > 0.6f * maxLat).ToList();
                (tipA, tipB) = BestPair(sk, wide, lateral, h, (a, b, c) => !IsLeg(c), preferLow: false, hipsY: sk.Pos(hips).Y);
                // on down the arm while one bone goes on outwards, about as long as the last: an elbow is no hand
                int Out(int i)
                {
                    while (i >= 0 && sk.Src.Bones[i].Parent is >= 0 and var p)
                    {
                        var on = sk.Children[i].Where(c => sk.Live[c] && MathF.Abs(LatH(c)) > MathF.Abs(LatH(i))).ToList();
                        if (on.Count != 1 || Vector3.Distance(sk.Pos(on[0]), sk.Pos(i)) < 0.4f * Vector3.Distance(sk.Pos(i), sk.Pos(p))) break;
                        i = on[0];
                    }
                    return i;
                }
                (tipA, tipB) = (Out(tipA), Out(tipB));
            }
            int chest = -1;
            if (handA >= 0 && handB >= 0) chest = sk.Lca(handA, handB);
            else if (tipA >= 0 && tipB >= 0) chest = sk.Lca(handA >= 0 ? handA : tipA, handB >= 0 ? handB : tipB);
            if (chest >= 0 && (chest == hips || IsLeg(chest))) chest = -1;
            r.Chest = chest;

            // legs
            var legs = new List<(int Side, List<int> Chain)>();
            foreach (int foot in new[] { footA, footB }.Where(f => f >= 0))
            {
                var path = sk.Path(hips, foot);
                // extend below/after the foot: the toe is a live descendant further forward
                int last = foot;
                while (true)
                {
                    int next = sk.Children[last].Where(c => sk.Live[c]).OrderBy(c => sk.Pos(c).Y).DefaultIfEmpty(-1).First();
                    if (next < 0) break;
                    path.Add(next); last = next;
                }
                if (path.Count > 0) legs.Add((0, path));
            }
            // facing from the toes (foot -> toe points forward) when names didn't tell
            Vector3 fwd = Vector3.UnitZ;
            if (namedLeft is { } nl) fwd = Vector3.Normalize(Vector3.Cross(nl, Vector3.UnitY));
            else
            {
                var toeDirs = new List<Vector3>();
                foreach (var (_, ch) in legs)
                {
                    int lowIdx = ch.FindIndex(i => sk.Pos(i).Y < sk.Pos(hips).Y - 0.6f * (sk.Pos(hips).Y - sk.Src.Bones.Min(b => b.BindWorld.Translation.Y)));
                    if (lowIdx >= 0 && lowIdx < ch.Count - 1) { var d = sk.Pos(ch[^1]) - sk.Pos(ch[lowIdx]); d.Y = 0; if (d.Length() > 0.02f * h) toeDirs.Add(Vector3.Normalize(d)); }
                }
                if (toeDirs.Count > 0) { var f = Avg(toeDirs); f.Y = 0; if (f.LengthSquared() > 1e-6f) fwd = Vector3.Normalize(f); }
            }
            r.Forward = fwd;
            var left = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, fwd));
            r.Left = left;
            int SideOf(int i) => Vector3.Dot(sk.Pos(i) - sk.Pos(hips), left) >= 0 ? 1 : -1;

            foreach (var (_, ch) in legs)
            {
                int side = SideOf(ch[Math.Min(ch.Count - 1, 1)]);
                AssignLimb(sk, ch, side, r.Slots, [Part.Foot, Part.Toe]);
            }

            // spine + neck + head
            if (chest >= 0)
            {
                // the spine runs from the hips (or the common root of hips and chest, when the legs hang off a separate
                // pelvis bone as in the game's own skeleton) up to the chest
                int spineRoot = sk.IsAncestor(hips, chest) ? hips : sk.Lca(hips, chest);
                var sp = spineRoot >= 0 ? sk.Path(spineRoot, chest) : [chest];
                for (int k = 0; k < sp.Count; k++)
                    r.Slots[sp[k]] = new Slot(Part.Spine, 0, sp.Count == 1 || k == sp.Count - 1 ? 2 : (k == 0 ? 1 : (k < sp.Count / 2.0 ? 1 : 2)), '\0');
                // head: up from the chest along the centre
                int top = sk.Descendants(chest).Where(i => sk.Live[i] && MathF.Abs(LatH(i)) < 0.08f * h && sk.Pos(i).Y > sk.Pos(chest).Y).OrderByDescending(i => sk.Pos(i).Y).DefaultIfEmpty(-1).First();
                if (top >= 0)
                {
                    var up = sk.Path(chest, top);
                    int headK = -1;
                    for (int k = 1; k < up.Count; k++) if (sk.Children[up[k]].Count(c => sk.Live[c]) >= 2 || sk.Children[up[k]].Count >= 3) { headK = k; break; }
                    if (headK < 0) headK = up.Count >= 2 ? 1 : 0;
                    // a bone without skin that stands over all it carries only marks the crown (Kingdom Hearts hangs the hair
                    // on one): the head is what carries skin under it
                    if (!sk.Weighted[up[headK]] && sk.Descendants(up[headK]).All(c => sk.Pos(c).Y < sk.Pos(up[headK]).Y))
                        for (int k = headK - 1; k > 0; k--) if (sk.Weighted[up[k]]) { headK = k; break; }
                    for (int k = 0; k < headK; k++) r.Slots[up[k]] = new Slot(Part.Neck, 0, 0, '\0');
                    r.Slots[up[headK]] = new Slot(Part.Head, 0, 0, '\0');
                }
                // arms
                foreach (int tip in new[] { tipA, tipB }.Where(t => t >= 0))
                {
                    int side = SideOf(tip);
                    int namedHand = side == 1 ? handA : handB;
                    var path = sk.Path(chest, namedHand >= 0 && sk.IsAncestor(chest, namedHand) ? namedHand : tip);
                    if (path.Count == 0) continue;
                    int handK = namedHand >= 0 ? path.Count - 1 : -1;
                    // the hand: the deepest bone with three or more children reaching further out (fingers)
                    if (handK < 0)
                        for (int k = path.Count - 1; k >= 2 && handK < 0; k--)
                            if (sk.Children[path[k]].Count(c => sk.Descendants(c).Prepend(c).Any(d => MathF.Abs(LatH(d)) > MathF.Abs(LatH(path[k])) + 0.005f * h)) >= 3) handK = k;
                    if (handK < 0) handK = Enumerable.Range(0, path.Count).LastOrDefault(k => sk.Weighted[path[k]], path.Count - 1);
                    if (handK < 0) handK = path.Count - 1;
                    var arm = path.Take(handK + 1).ToList();
                    AssignLimb(sk, arm, side, r.Slots, [Part.Hand], clavicle: true);
                    // fingers: live child chains of the hand
                    int hand = arm[^1];
                    var fingers = sk.Children[hand].Where(c => sk.Live[c] || sk.Children[c].Count > 0).ToList();
                    if (fingers.Count >= 2) AssignFingers(sk, hand, fingers, side, fwd, r.Slots);
                }
            }
            return r;
        }

        /// Splits a limb chain: the two longest segments are the upper and lower limb; bones before them are
        /// clavicle (arms), between them twist helpers; the rest are end parts (hand / foot, toe).
        static void AssignLimb(SrcSkel sk, List<int> ch, int side, Slot?[] slots, Part[] endParts, bool clavicle = false)
        {
            if (ch.Count == 0) return;
            if (!clavicle && ch.Count <= 3)
            {
                var parts = ch.Count switch { 1 => new[] { Part.Thigh }, 2 => [Part.Thigh, Part.Calf], _ => [Part.Thigh, Part.Calf, Part.Foot] };
                for (int k = 0; k < ch.Count; k++) slots[ch[k]] = new Slot(parts[k], side, 0, '\0');
                return;
            }
            int endCount = endParts.Length;
            int bodyLen = ch.Count - (clavicle ? 1 : endCount);   // bones that start a segment before the end parts
            if (clavicle)
            {
                // arm chain ends at the hand
                slots[ch[^1]] = new Slot(Part.Hand, side, 0, '\0');
                var seg = ch.Take(ch.Count - 1).ToList();
                if (seg.Count == 0) return;
                var lens = seg.Select((b, k) => (k, len: Vector3.Distance(sk.Pos(b), sk.Pos(k + 1 < ch.Count ? ch[k + 1] : b)))).ToList();
                // a joint at the middle of the chest is no shoulder, however long the way from there to the arm: that is the collarbone
                int from = 0;
                if (sk.Src.Bones[ch[0]].Parent is var mid and >= 0)
                {
                    var outward = sk.Pos(ch[^1]) - sk.Pos(mid); outward.Y = 0; float reach = outward.Length(), real = 0.02f * lens.Sum(x => x.len);
                    if (reach > 1e-4f) while (from < seg.Count && Vector3.Dot(sk.Pos(seg[from]) - sk.Pos(mid), outward / reach) < 0.12f * reach && lens.Skip(from + 1).Count(x => x.len > real) >= 2) from++;
                }
                var two = lens.Skip(from).OrderByDescending(x => x.len).Take(2).Select(x => x.k).OrderBy(k => k).ToList();
                int up = two[0], lo = two.Count > 1 ? two[1] : -1;
                for (int k = 0; k < seg.Count; k++)
                {
                    Part p = k < up ? Part.Clavicle : lo < 0 || k < lo ? Part.UpperArm : Part.Forearm;
                    bool twist = (p == Part.UpperArm && k != up) || (p == Part.Forearm && k != lo) || (p == Part.Clavicle && k != 0);
                    slots[seg[k]] = new Slot(p, side, 0, '\0', Twist: twist);
                }
                return;
            }
            // legs: [thigh .. calf .., foot, toe]; the foot is the first bone at the ankle (lowest-but-one region)
            int footK = ch.Count - 2;
            float hipY = sk.Pos(ch[0]).Y, minY = ch.Min(b => sk.Pos(b).Y);
            for (int k = 1; k < ch.Count; k++) if (sk.Pos(ch[k]).Y < minY + 0.12f * (hipY - minY)) { footK = k; break; }
            footK = Math.Clamp(footK, 2, ch.Count - 1);
            // a cartoon foot is so big that its ankle sits high: a bone that runs more ahead than down is the foot already, and
            // the low one after it the toes (round shoes were turned toes down as the end of his shins)
            while (footK > 2 && Ahead(sk, ch[footK - 1], ch[footK])) footK--;
            var legSeg = ch.Take(footK).ToList();
            var ll = legSeg.Select((b, k) => (k, len: Vector3.Distance(sk.Pos(b), sk.Pos(ch[k + 1])))).ToList();
            var t2 = ll.OrderByDescending(x => x.len).Take(2).Select(x => x.k).OrderBy(k => k).ToList();
            int thigh = t2[0], calf = t2.Count > 1 ? t2[1] : -1;
            for (int k = 0; k < legSeg.Count; k++)
            {
                Part p = calf < 0 || k < calf ? Part.Thigh : Part.Calf;
                bool twist = (p == Part.Thigh && k != thigh && k > 0) || (p == Part.Calf && k != calf);
                if (k < thigh) twist = true;
                slots[legSeg[k]] = new Slot(p, side, 0, '\0', Twist: twist);
            }
            slots[ch[footK]] = new Slot(Part.Foot, side, 0, '\0');
            for (int k = footK + 1; k < ch.Count; k++) if (!sk.IsEnd(ch[k])) slots[ch[k]] = new Slot(Part.Toe, side, 0, '\0', Twist: k > footK + 1);
        }

        /// True when the way from one leg bone to the next goes more forward or sideways than down.
        static bool Ahead(SrcSkel sk, int from, int to) { var d = sk.Pos(to) - sk.Pos(from); return new Vector2(d.X, d.Z).Length() > MathF.Abs(d.Y); }

        static void AssignFingers(SrcSkel sk, int hand, List<int> roots, int side, Vector3 fwd, Slot?[] slots)
        {
            roots = roots.Where(rt => sk.Live[rt]).ToList();
            if (roots.Count < 2) return;
            // thumb: the finger reaching furthest forward (it sits in front of the palm in T- and A-pose alike);
            // the others in order front to back: index, middle, ring, little
            float Fwd(int rt) => Vector3.Dot(Tip(sk, rt) - sk.Pos(hand), fwd);
            int thumb = roots.OrderByDescending(Fwd).First();
            var others = roots.Where(rt => rt != thumb).OrderByDescending(Fwd).ToList();
            char[] letters = others.Count switch { 1 => ['C'], 2 => ['B', 'D'], 3 => ['B', 'C', 'D'], _ => ['B', 'C', 'D', 'E'] };
            AssignFinger(sk, thumb, 'A', side, slots);
            for (int k = 0; k < others.Count && k < letters.Length; k++) AssignFinger(sk, others[k], letters[k], side, slots);
        }

        /// The mirrored pair (one each side of the centre) whose lowest common ancestor is closest in the hierarchy.
        static (int, int) BestPair(SrcSkel sk, List<int> cand, Vector3 lateral, float h, Func<int, int, int, bool> ok, bool preferLow, float hipsY = 0)
        {
            var pos = cand.Where(i => Vector3.Dot(sk.Pos(i), lateral) > 0.02f * h).ToList();
            var neg = cand.Where(i => Vector3.Dot(sk.Pos(i), lateral) < -0.02f * h).ToList();
            (int, int) best = (-1, -1); float bestScore = float.MaxValue;
            foreach (int a in pos)
                foreach (int b in neg)
                {
                    var pa = sk.Pos(a); var pb = sk.Pos(b);
                    // mirrored: same height and depth, opposite sides of the centre
                    if (MathF.Abs(pa.Y - pb.Y) > 0.04f * h) continue;
                    var off = (pa - pb) - lateral * Vector3.Dot(pa - pb, lateral);
                    if (off.Length() > 0.06f * h) continue;
                    if (MathF.Abs(Vector3.Dot(pa + pb, lateral)) > 0.08f * h) continue;
                    int c = sk.Lca(a, b);
                    if (c < 0 || !ok(a, b, c)) continue;
                    float steps = sk.Depth(a) + sk.Depth(b) - 2 * sk.Depth(c);
                    float score = steps * 10 + (preferLow ? (pa.Y + pb.Y) / h : -MathF.Abs(Vector3.Dot(pa - pb, lateral)) / h);
                    if (score < bestScore) { bestScore = score; best = (a, b); }
                }
            return best;
        }

        static int Next(SrcSkel sk, int b) => sk.Children[b].Where(c => sk.Live[c]).OrderByDescending(c => sk.Descendants(c).Count()).DefaultIfEmpty(-1).First();
        static Vector3 Tip(SrcSkel sk, int b) { for (int c = Next(sk, b); c >= 0; c = Next(sk, b)) b = c; return sk.Pos(b); }

        static void AssignFinger(SrcSkel sk, int root, char letter, int side, Slot?[] slots)
        {
            var chain = new List<int>();
            for (int b = root; b >= 0; b = Next(sk, b)) if (!sk.IsEnd(b)) chain.Add(b);
            int start = 0;
            if (chain.Count > 3 && letter != 'A') { slots[chain[0]] = new Slot(Part.Finger, side, 0, letter, Metacarpal: true); start = 1; }
            for (int k = start; k < chain.Count; k++) slots[chain[k]] = new Slot(Part.Finger, side, Math.Min(3, k - start + 1), letter);
        }

        static Vector3 Avg(List<Vector3> v) => v.Aggregate(Vector3.Zero, (a, b) => a + b) / Math.Max(1, v.Count);
    }
}

// ======================================================================== slots

public enum Part { Hips, Spine, Neck, Head, Clavicle, UpperArm, Forearm, Hand, Finger, Thigh, Calf, Foot, Toe, Eye }

/// A body part on one side (1 = left, -1 = right, 0 = centre). Index: spine 1/2, finger segment 1..3 (0 = metacarpal).
public readonly record struct Slot(Part Part, int Side, int Index, char Finger, bool Twist = false, bool Metacarpal = false, bool Ordinal = false, bool Geometric = false)
{
    public string Key => $"{Part}{Side}{Index}{Finger}";
    public string Describe()
    {
        string s = Side == 1 ? "left " : Side == -1 ? "right " : "";
        return Part switch
        {
            Part.Spine => $"spine {Index}",
            Part.Finger => $"{s}{FingerName(Finger)} {(Metacarpal ? "metacarpal" : "segment " + Index)}",
            _ => s + Part.ToString().ToLowerInvariant(),
        };
    }
    static string FingerName(char c) => c switch { 'A' => "thumb", 'B' => "index", 'C' => "middle", 'D' => "ring", 'E' => "little", _ => "finger" };
}

/// The game's body bones (OoT remake naming, shared by Link, NPCs and most humanoids).
public static class RigSlots
{
    public sealed record Entry(string Target, Slot Slot, float CoreWeight, string[] ChainChild);

    public static readonly List<Entry> All = Build();
    public static readonly Dictionary<string, Entry> ByTarget = All.ToDictionary(e => e.Target, StringComparer.Ordinal);

    static List<Entry> Build()
    {
        var l = new List<Entry>
        {
            new("Waist", new Slot(Part.Hips, 0, 0, '\0'), 1, []),
            new("Spine_1", new Slot(Part.Spine, 0, 1, '\0'), 1, ["Spine_2", "Neck"]),
            new("Spine_2", new Slot(Part.Spine, 0, 2, '\0'), 1, ["Neck"]),
            new("Neck", new Slot(Part.Neck, 0, 0, '\0'), 1, ["Head"]),
            new("Head", new Slot(Part.Head, 0, 0, '\0'), 1, []),
        };
        foreach (var (sd, s) in new[] { ("L", 1), ("R", -1) })
        {
            l.Add(new($"Clavicle_{sd}", new Slot(Part.Clavicle, s, 0, '\0'), 0.5f, [$"Arm_1_{sd}"]));
            l.Add(new($"Arm_1_{sd}", new Slot(Part.UpperArm, s, 0, '\0'), 1, [$"Arm_2_{sd}"]));
            l.Add(new($"Arm_2_{sd}", new Slot(Part.Forearm, s, 0, '\0'), 1, [$"Wrist_{sd}"]));
            l.Add(new($"Wrist_{sd}", new Slot(Part.Hand, s, 0, '\0'), 1, [$"Finger_C_1_{sd}", $"Wrist_Finger_C_{sd}", $"Finger_B_1_{sd}", $"Finger_D_1_{sd}", $"Wrist_Finger_B_{sd}"]));
            l.Add(new($"Leg_1_{sd}", new Slot(Part.Thigh, s, 0, '\0'), 1, [$"Leg_2_{sd}"]));
            l.Add(new($"Leg_2_{sd}", new Slot(Part.Calf, s, 0, '\0'), 1, [$"Ankle_{sd}"]));
            l.Add(new($"Ankle_{sd}", new Slot(Part.Foot, s, 0, '\0'), 1, [$"Toe_{sd}"]));
            l.Add(new($"Toe_{sd}", new Slot(Part.Toe, s, 0, '\0'), 0.5f, []));
            l.Add(new($"Eyeball_{sd}", new Slot(Part.Eye, s, 0, '\0'), 0, []));
            foreach (char f in "ABCDE")
            {
                if (f != 'A') l.Add(new($"Wrist_Finger_{f}_{sd}", new Slot(Part.Finger, s, 0, f, Metacarpal: true), 0, [$"Finger_{f}_1_{sd}"]));
                for (int k = 1; k <= 3; k++)
                    l.Add(new($"Finger_{f}_{k}_{sd}", new Slot(Part.Finger, s, k, f), 0, k < 3 ? [$"Finger_{f}_{k + 1}_{sd}"] : []));
            }
        }
        return l;
    }

    /// Game bone name for a slot (twist/ordinal flags ignored).
    public static string? TargetName(Slot s)
    {
        string sd = s.Side == 1 ? "L" : "R";
        return s.Part switch
        {
            Part.Hips => "Waist",
            Part.Spine => s.Index <= 1 ? "Spine_1" : "Spine_2",
            Part.Neck => "Neck",
            Part.Head => "Head",
            _ when s.Side == 0 => null,
            Part.Clavicle => $"Clavicle_{sd}",
            Part.UpperArm => $"Arm_1_{sd}",
            Part.Forearm => $"Arm_2_{sd}",
            Part.Hand => $"Wrist_{sd}",
            Part.Thigh => $"Leg_1_{sd}",
            Part.Calf => $"Leg_2_{sd}",
            Part.Foot => $"Ankle_{sd}",
            Part.Toe => $"Toe_{sd}",
            Part.Eye => $"Eyeball_{sd}",
            Part.Finger when s.Metacarpal || s.Index == 0 => s.Finger == 'A' ? $"Finger_A_1_{sd}" : $"Wrist_Finger_{s.Finger}_{sd}",
            Part.Finger => $"Finger_{s.Finger}_{Math.Clamp(s.Index, 1, 3)}_{sd}",
            _ => null,
        };
    }
}

// ======================================================================== names

/// Classifies a bone name from the common rigging conventions into a body slot (null: not a body bone).
public static class NameClassifier
{
    static readonly string[] SkipWords = ["feather", "ik", "pole", "target", "ctrl", "control", "mch", "helper", "armature", "breast", "bust", "skirt", "hair", "cloth", "cape", "tail", "wing", "jiggle", "physics", "dyn", "sec", "weapon", "wpn", "prop", "attach", "socket", "root", "armor", "armour", "earring", "ear", "acce", "accessory", "belt", "ribbon", "bag", "pod", "sheath", "scabbard", "sleeve", "hem", "dress", "coat", "hood", "chain", "necklace", "scarf", "bandana", "pony", "braid", "bang", "fringe", "tie", "strap", "pouch", "assist", "elbowpad", "kneepad", "pad", "shield", "sword", "magic", "pauldron", "camera"];

    /// Bones a rig works out from the others (Square Enix: "L_Knee_Spo", "R_StdWristRollKdi", a coat's "R_CollarA_b_Phy"):
    /// named for a joint, but not it.
    public static bool Helper(string token) => token is "spo" or "kdi" or "phy";

    static readonly System.Text.RegularExpressions.Regex CharacterNumber = new(@"(?<![A-Za-z0-9])[A-Za-z]\d{3,}(?![A-Za-z0-9])[_\-. ]?", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static Slot? Classify(string raw)
    {
        string name = raw;
        // Havok biped: "NPC L UpperArm [LUar]": the bracketed short tag repeats the name
        if (name.EndsWith(']') && name.LastIndexOf('[') is int tag and > 0) name = name[..tag].TrimEnd();
        int k = Math.Max(name.LastIndexOf(':'), name.LastIndexOf('|'));
        if (k >= 0) name = name[(k + 1)..];
        // a character's number ("r028_collar"): its letter is no side
        name = CharacterNumber.Replace(name, "");
        if (name.Length == 0) return null;
        // Japanese (MMD)
        if (name.Any(c => c > 0x2E80)) return Japanese(name);

        var tokens = Tokenize(name);
        // drop rig prefixes
        while (tokens.Count > 0 && tokens[0] is "mixamorig" or "valve" or "def" or "org" or "valvebiped" or "bip01" or "bip001" or "bip02" or "bip" or "j" or "cc" or "base" or "b" or "c" or "rig" or "jnt" or "jt" or "bn" or "bone" or "sk" or "skel" or "bind" or "deform" or "ue" or "npc" or "biped" or "char")
        {
            if (tokens[0] == "b" && tokens.Count > 1 && tokens[1] is "l" or "r") { tokens.RemoveAt(0); continue; }
            tokens.RemoveAt(0);
        }
        if (tokens.Count == 0) return null;
        if (tokens[0] is "ph" or "phys" or "dyn" or "spring" or "jiggle") return null;   // the game's physics bones (Ph_*), spring bones
        if (tokens.Any(t => Helper(t) || t is "mch" or "ik" or "pole" or "look" or "lookat" or "aim" or "ctrl" or "target" or "twistctrl" or "nub" or "end" or "tip" or "null" or "dummy")) return null;
        int side = 0;
        var words = new List<string>();
        var digits = new List<string>();
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (t is "l" or "left" or "lf" or "lft") { side = 1; continue; }
            if (t is "r" or "right" or "rt" or "rgt") { side = -1; continue; }
            if (t.All(char.IsDigit)) { digits.Add(t); continue; }
            words.Add(t);
        }
        if (words.Count == 0) return null;
        // Super Smash Bros.: what kind of joint it is, last ("HipN", "LArmJ")
        if (words.Count > 1 && words[^1] is "n" or "j") { words.RemoveAt(words.Count - 1); if (words is ["bust"]) words[0] = "chest"; }
        string w = string.Concat(words);
        if (SkipWords.Any(s => words.Contains(s)) && !w.Contains("spine") && !(w is "hiproot" or "pelvisroot")) return null;
        // fur on a limb ("armhair_R_A00", "footfur_L"): it hangs on the limb, it isn't the limb
        if (words.Any(x => x == "fur" || x.Length > 4 && (x.EndsWith("hair", StringComparison.Ordinal) || x.EndsWith("fur", StringComparison.Ordinal)))) return null;
        bool twist = words.Any(x => x is "twist" or "roll" or "twst" or "share") || w.Contains("twist") || w.Contains("roll");
        int num = digits.Count > 0 && int.TryParse(digits[^1], out var nn) ? nn : -1;

        // a ring worn on a limb, an ear or a belt is jewellery, not the finger next to the little one
        if (words.Contains("ring") && !w.Contains("finger") && words.Any(x => x is "arm" or "leg" or "neck" or "ear" or "nose" or "foot" or "ankle" or "wrist" or "waist" or "belt" or "head" or "hair" or "tail" or "horn" or "chest" or "knee" or "elbow")) return null;

        // fingers
        char finger = '\0';
        if (words.Contains("thumb") || w.Contains("thumb")) finger = 'A';
        else if (words.Contains("index") || w.Contains("index") || words.Contains("pointer") || words.Contains("fore") && words.Contains("finger")) finger = 'B';
        else if (words.Contains("middle") || w.Contains("middle") || words.Contains("mid") && w.Contains("finger")) finger = 'C';
        else if (words.Contains("ring") || w.Contains("ringfinger")) finger = 'D';
        else if (words.Contains("pinky") || words.Contains("little") || words.Contains("pinkie") || w.Contains("pinky") || w.Contains("little")) finger = 'E';
        // lettered fingers with numbered joints: LFingerB1, Finger_B_1_L
        else if (words.Count > 1 && words[^2] is "finger" or "fng" && words[^1] is { Length: 1 } letter && letter[0] is >= 'a' and <= 'e') finger = char.ToUpperInvariant(letter[0]);
        else if (w.StartsWith("finger") && digits.Count > 0)
        {
            // Valve Biped: Finger0 (thumb), Finger01, Finger02; Finger1.. index; Finger4.. little
            string d = digits[^1];
            int f = d[0] - '0';
            if (f is >= 0 and <= 4) { finger = "ABCDE"[f]; num = d.Length > 1 ? d[1] - '0' + 1 : 1; }
        }
        // toes named like fingers ("L_FootIndex_a")
        if (w.Contains("foot") && (finger != '\0' || w.Contains("finger"))) return side != 0 ? new Slot(Part.Toe, side, 0, '\0') : null;
        if (finger != '\0')
        {
            if (side == 0) return null;
            bool meta = w.Contains("metacarpal") || w.Contains("meta") || w.Contains("palm");
            return new Slot(Part.Finger, side, Math.Clamp(num < 0 ? 1 : num, 0, 3), finger, Metacarpal: meta);
        }

        // limbs (order matters: specific words first)
        if (w.Contains("clavicle") || w.Contains("shoulder") || w.Contains("collar")) return side != 0 ? new Slot(Part.Clavicle, side, 0, '\0') : null;
        if (w.Contains("forearm") || w.Contains("lowerarm") || w.Contains("loarm") || w.Contains("elbow") || w.Contains("lowarm")) return side != 0 ? new Slot(Part.Forearm, side, 0, '\0', Twist: twist) : null;
        if (w.Contains("upperarm") || w.Contains("uparm") || w == "arm" || w.StartsWith("arm") && !w.Contains("armor") || w.Contains("humerus")) return side != 0 ? new Slot(Part.UpperArm, side, 0, '\0', Twist: twist) : null;
        if (w == "palm" && side != 0 && num is >= 1 and <= 4) return new Slot(Part.Finger, side, 0, "BCDE"[num - 1], Metacarpal: true);   // Rigify palm.01..04
        if (w.Contains("hand") || w.Contains("wrist") || w == "palm") return side != 0 ? new Slot(Part.Hand, side, 0, '\0', Twist: twist) : null;
        if (w.Contains("thigh") || w.Contains("upleg") || w.Contains("upperleg") || w.Contains("femur") || w is "hip" && side != 0) return side != 0 ? new Slot(Part.Thigh, side, 0, '\0', Twist: twist) : null;
        if (w.Contains("calf") || w.Contains("shin") || w.Contains("knee") || w.Contains("lowerleg") || w.Contains("loleg") || w.Contains("crus") || w == "leg" || w.StartsWith("leg")) return side != 0 ? new Slot(Part.Calf, side, 0, '\0', Twist: twist) : null;
        if (w.Contains("toe") || w == "ball" || w.Contains("toebase")) return side != 0 ? new Slot(Part.Toe, side, 0, '\0') : null;
        if (w.Contains("foot") || w.Contains("ankle")) return side != 0 ? new Slot(Part.Foot, side, 0, '\0') : null;
        if (w.Contains("eye") && !w.Contains("lid") && !w.Contains("brow") && !w.Contains("lash")) return side != 0 ? new Slot(Part.Eye, side, 0, '\0') : null;
        if (side != 0) return null;
        // centre line
        if (w is "hips" or "hip" or "pelvis" or "pelvic" or "lowerbody" or "cog" or "centerofgravity" || w.StartsWith("pelvis") || w.StartsWith("hips")) return new Slot(Part.Hips, 0, 0, '\0');
        if (w is "kubi") return new Slot(Part.Neck, 0, 0, '\0');   // Japanese in Latin letters
        if (w is "atama") return new Slot(Part.Head, 0, 0, '\0');
        if (w.Contains("neck")) return new Slot(Part.Neck, 0, 0, '\0');
        if (w is "head" || w.StartsWith("head") && !w.Contains("top") && !w.Contains("end")) return new Slot(Part.Head, 0, 0, '\0');
        if (w.Contains("spine") || w.Contains("chest") || w.Contains("torso") || w.Contains("abdomen") || w.Contains("upperbody") || w is "back" or "waist" or "stomach" or "ribcage" or "thorax")
            return new Slot(Part.Spine, 0, w.Contains("upperchest") ? 3 : w.Contains("chest") || words.Contains("thorax") ? 2 : 1, '\0');
        return null;
    }

    static Slot? Japanese(string name)
    {
        string s = new string(name.Select(c => c is >= '０' and <= '９' ? (char)('0' + (c - '０')) : c).ToArray()).Trim();
        int side = 0;
        if (s.StartsWith('左')) { side = 1; s = s[1..]; }
        else if (s.StartsWith('右')) { side = -1; s = s[1..]; }
        if (s.Contains("ＩＫ") || s.Contains("IK") || s.EndsWith('P') || s.EndsWith('C') || s.Contains("先先") || s.Contains("ダミー")) return null;
        bool twist = s.Contains('捩');
        s = s.Replace("D", "").Replace("EX", "").Replace("捩", "");
        int num = s.LastOrDefault(char.IsDigit) is char d && d != '\0' ? d - '0' : -1;
        string core = new string(s.Where(c => !char.IsDigit(c)).ToArray());
        char finger = core switch { "親指" => 'A', "人指" or "人差指" => 'B', "中指" => 'C', "薬指" => 'D', "小指" => 'E', _ => '\0' };
        if (finger != '\0') return side == 0 ? null : new Slot(Part.Finger, side, finger == 'A' ? Math.Clamp(num + 1, 1, 3) : Math.Clamp(num, 1, 3), finger);
        if (side != 0)
            return core switch
            {
                "肩" => new Slot(Part.Clavicle, side, 0, '\0'),
                "腕" => new Slot(Part.UpperArm, side, 0, '\0', Twist: twist),
                "ひじ" or "肘" => new Slot(Part.Forearm, side, 0, '\0', Twist: twist),
                "手" when twist => new Slot(Part.Forearm, side, 0, '\0', Twist: true),   // 手捩 turns the forearm, half way down it
                "手" or "手首" => new Slot(Part.Hand, side, 0, '\0', Twist: twist),
                "足" or "脚" or "もも" => new Slot(Part.Thigh, side, 0, '\0'),
                "ひざ" or "膝" => new Slot(Part.Calf, side, 0, '\0'),
                "足首" => new Slot(Part.Foot, side, 0, '\0'),
                "つま先" or "足先" => new Slot(Part.Toe, side, 0, '\0'),
                "目" => new Slot(Part.Eye, side, 0, '\0'),
                _ => null,
            };
        return core switch
        {
            "下半身" => new Slot(Part.Hips, 0, 0, '\0'),
            "上半身" => new Slot(Part.Spine, 0, num >= 2 ? 2 : 1, '\0'),
            "首" => new Slot(Part.Neck, 0, 0, '\0'),
            "頭" => new Slot(Part.Head, 0, 0, '\0'),
            _ => null,
        };
    }

    /// Splits on separators, camelCase and letter/digit boundaries; lower case.
    public static List<string> Tokenize(string s)
    {
        var l = new List<string>();
        var cur = new StringBuilder();
        void Flush() { if (cur.Length > 0) { l.Add(cur.ToString().ToLowerInvariant()); cur.Clear(); } }
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsLetterOrDigit(c)) { Flush(); continue; }
            if (cur.Length > 0)
            {
                char p = cur[^1];
                bool boundary = (char.IsLower(p) && char.IsUpper(c)) || (char.IsDigit(p) != char.IsDigit(c))
                             || (char.IsUpper(p) && char.IsUpper(c) && i + 1 < s.Length && char.IsLower(s[i + 1]));
                if (boundary) Flush();
            }
            cur.Append(c);
        }
        Flush();
        return l;
    }
}

// ======================================================================== source -> game alignment

/// Uniform scale + rotation about Y + translation that puts the source skeleton over the game skeleton:
/// facing from the left/right pairs, height from head to ankles (or hips to the floor), hips over hips.
public sealed class RigAlign
{
    public bool Valid;
    public float Scale = 1;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 SourcePivot, TargetPivot;
    public float TargetHeight = 1.7f;
    public string How = "";

    public Vector3 Apply(Vector3 p) => Vector3.Transform(p - SourcePivot, Rotation) * Scale + TargetPivot;
    public Matrix4x4 Matrix => Matrix4x4.CreateTranslation(-SourcePivot) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateTranslation(TargetPivot);

    public static RigAlign Compute(SourceModel src, int[] map, PreviewModel target)
    {
        var a = new RigAlign();
        var tb = target.Bounds();
        a.TargetHeight = MathF.Max(0.1f, tb.Max.Y - tb.Min.Y);
        // first (top-most) source bone mapped to each game bone
        var first = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < map.Length; i++)
            if (map[i] >= 0 && !first.ContainsKey(target.Bones[map[i]].Name)) first[target.Bones[map[i]].Name] = i;
        Vector3? S(string n) => first.TryGetValue(n, out int i) ? src.Bones[i].BindWorld.Translation : null;
        Vector3? T(string n) => target.Bone(n) is int i && i >= 0 ? target.Bones[i].BindWorld.Translation : null;

        // facing
        Vector3? Side(Func<string, Vector3?> f)
        {
            var acc = Vector3.Zero; int c = 0;
            foreach (var b in new[] { "Leg_1", "Arm_1", "Clavicle", "Ankle", "Wrist", "Leg_2", "Arm_2" })
                if (f(b + "_L") is { } l && f(b + "_R") is { } r) { acc += l - r; c++; }
            acc.Y = 0;
            return c > 0 && acc.LengthSquared() > 1e-10f ? Vector3.Normalize(acc) : null;
        }
        var sl = Side(S); var tl = Side(T);
        if (sl is { } sL && tl is { } tL)
        {
            var sf = Vector3.Cross(sL, Vector3.UnitY); var tf = Vector3.Cross(tL, Vector3.UnitY);
            float ang = MathF.Atan2(Vector3.Cross(sf, tf).Y, Vector3.Dot(sf, tf));
            a.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, ang);
            if (MathF.Abs(ang) > 0.05f) a.How += $"turned {ang * 180 / MathF.PI:0} deg to face the game's forward; ";
        }
        var sb = Source.ModelImporter.Bounds(src);
        float sFloor = sb.Min.Y, tFloor = target.Meshes.Count > 0 ? tb.Min.Y : 0;
        Vector3? Ank(Func<string, Vector3?> f) => f("Ankle_L") is { } l && f("Ankle_R") is { } r ? (l + r) / 2 : f("Ankle_L") ?? f("Ankle_R");
        var sHip = S("Waist") ?? S("Skl_Root") ?? S("Spine_1"); var tHip = T("Waist") ?? T("Skl_Root") ?? T("Spine_1");
        var sHead = S("Head"); var tHead = T("Head");
        var sAnk = Ank(S); var tAnk = Ank(T);
        if (sHead is { } sh && tHead is { } th && sAnk is { } sa && tAnk is { } ta && sh.Y - sa.Y > 1e-4f)
        {
            a.Scale = (th.Y - ta.Y) / (sh.Y - sa.Y); a.How += "height from ankles to head; "; a.Valid = sHip != null && tHip != null;
        }
        else if (sHip is { } sh2 && tHip is { } th2 && sh2.Y - sFloor > 1e-4f)
        {
            a.Scale = (th2.Y - tFloor) / (sh2.Y - sFloor); a.How += "hip height; "; a.Valid = true;
        }
        else if (sb.Max.Y - sb.Min.Y > 1e-4f) { a.Scale = a.TargetHeight / (sb.Max.Y - sb.Min.Y); a.How += "mesh height; "; }
        a.Scale = Math.Clamp(a.Scale, 1e-3f, 1e3f);
        // hips over hips in XZ; ankles on ankles (or floor on floor) in Y
        var sp = sHip ?? (sb.Min + sb.Max) / 2; var tp = tHip ?? (tb.Min + tb.Max) / 2;
        a.SourcePivot = new Vector3(sp.X, 0, sp.Z);
        a.TargetPivot = new Vector3(tp.X, 0, tp.Z);
        float sy = sAnk is { } sa2 && tAnk is { } ta2 ? sa2.Y : sFloor;
        float ty = sAnk != null && tAnk is { } ta3 ? ta3.Y : tFloor;
        a.SourcePivot.Y = sy; a.TargetPivot.Y = ty;
        a.How += $"scale {a.Scale:0.###}";
        return a;
    }
}
