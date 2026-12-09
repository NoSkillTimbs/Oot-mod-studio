using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Maps an imported face rig (anime-style rig: Eye_up_01_L, Eyebrow_02_L, Mouth_up_01_C, Chin, ...) onto the game's face bones
/// under Face_Root (Eyelid_Up_Mid_L, Eyebrow_In_L, Lip_Up, Chin_Point, ...), so the game's expressions (blinks, brows,
/// lips, all bones the clips move) move the imported face. Without it every face bone fell to Head and only the jaw
/// followed.
///
/// The rule: each source face bone gets a role from its name (upper lid, lower lid, brow, upper/lower lip, lip corner,
/// chin, nose, cheek, teeth, tongue), each game face bone likewise; within a role the bones are matched by where they
/// sit in the face (side by X, height against the eye or mouth centre, in/mid/out along the brow or lip line), each
/// side measured in its own face's units (eye gap, mouth width) because an anime face and the game's differ a lot in
/// proportion. At most one source bone per game face bone: the best placed one. The other source face bones stay
/// unmapped, but the fitter moves their weights to the nearest mapped face bone of the same part (<see cref="Reweight"/>),
/// so a whole eyelid row follows the blink rather than half of it.
///
/// The imported eyeballs are never put on the game's Eyeball_L/R (the game turns those to look around, and the import's
/// eyes are their own texture setup); an eye locator, if the rig has one, marks Eyeball_Root_L/R (the eye centre the lids
/// turn about). Source rigs that use the game's own names (a game model, a re-export of one) are left to the exact-name
/// step: the face step runs only on a source with no Face_Root of its own.
public static class FaceBoneMap
{
    enum Role { None, UpperLid, LowerLid, Lash, EyeCentre, Eyeball, Brow, UpperLip, LowerLip, Corner, Chin, Nose, Cheek, TeethUp, TeethDown, Tongue, Other }

    /// Below this many recognised face bones the source has no face rig worth mapping (a VRM's two eye bones): the
    /// mapper's old rule stays.
    const int MinFaceBones = 4;

    /// Greedy matches costlier than this (in the region's own units) are left out: a bone that far from any game bone of
    /// its kind is not that bone.
    const float MaxCost = 1.2f;

    /// True for a game bone under the target's Face_Root (Face_Root itself excluded).
    public static bool IsFaceTarget(PreviewModel t, int bone)
    {
        int root = t.Bone("Face_Root");
        if (root < 0 || bone < 0 || bone == root) return false;
        for (int b = t.Bones[bone].Parent, n = 0; b >= 0 && n < t.Bones.Count; b = t.Bones[b].Parent, n++) if (b == root) return true;
        return false;
    }

    // ==================================================================== roles

    static readonly string[] NotFace = ["hair", "ear", "ribbon", "attach", "tear", "shade", "height", "line", "target", "sp", "he", "acce", "hat", "cloth", "ph", "end", "tip", "nub"];

    static (Role Role, int Side) SourceRole(string name)
    {
        var tokens = NameClassifier.Tokenize(name);
        int side = 0;
        var w = new List<string>();
        foreach (var t in tokens)
        {
            if (t is "l" or "left") { side = 1; continue; }
            if (t is "r" or "right") { side = -1; continue; }
            if (t is "c" or "center" or "centre" || t.All(char.IsDigit)) continue;
            w.Add(t);
        }
        if (w.Count == 0 || w.Any(x => NotFace.Contains(x))) return (Role.None, side);
        string all = string.Concat(w);
        bool Has(params string[] k) => w.Any(k.Contains);
        bool up = Has("up", "upper", "top"), down = Has("bottom", "down", "low", "lower", "under");
        if (all.Contains("tongue")) return (w.Count == 1 ? Role.Tongue : Role.Other, side);
        if (all.Contains("tooth") || all.Contains("teeth")) return (up ? Role.TeethUp : down ? Role.TeethDown : Role.Other, side);
        if (all.Contains("lash")) return (Role.Lash, side);
        if (all.Contains("brow")) return (Has("offset", "sub", "root") ? Role.Other : Role.Brow, side);
        if (all.Contains("lid") || all.StartsWith("eye"))
        {
            if (Has("locator", "loc")) return (Role.EyeCentre, side);
            if (w.Count == 1 && w[0] is "eye" or "eyeball") return (Role.Eyeball, side);
            if (up) return (Role.UpperLid, side);
            if (down) return (Role.LowerLid, side);
            return (Role.Other, side);
        }
        if (all.Contains("mouth") || all.Contains("lip"))
        {
            if (Has("sub", "root", "in", "offset")) return (Role.Other, side);
            if (up) return (Role.UpperLip, side);
            if (down) return (Role.LowerLip, side);
            if (Has("middle", "corner", "end", "side", "mid")) return (Role.Corner, side);
            return (Role.Other, side);
        }
        if (all.Contains("chin") || all.Contains("jaw")) return (w.Count == 1 ? Role.Chin : Role.Other, side);
        if (all.Contains("nose")) return (w.Count == 1 ? Role.Nose : Role.Other, side);
        if (all.Contains("cheek")) return (Has("offset", "root") ? Role.Other : Role.Cheek, side);
        if (all.Contains("smile")) return (Role.Other, side);
        return (Role.None, side);
    }

    /// The game's face bones that take a source bone, by role (the eyelid pivots at the eye centre, the Ph_ helpers,
    /// the jaw "Chin" and the sticky-lip helpers follow their parents and take none).
    static (Role Role, int Side) TargetRole(string n)
    {
        int side = n.EndsWith("_L", StringComparison.Ordinal) ? 1 : n.EndsWith("_R", StringComparison.Ordinal) ? -1 : 0;
        if (n.StartsWith("Ph_", StringComparison.Ordinal) || n.Contains("Sticky", StringComparison.Ordinal)) return (Role.None, side);
        if (n.StartsWith("Eyelid_Up_", StringComparison.Ordinal) && n.Length > 12 && side != 0 && n != (side == 1 ? "Eyelid_Up_L" : "Eyelid_Up_R")) return (Role.UpperLid, side);
        if (n.StartsWith("Eyelid_Down_", StringComparison.Ordinal) && side != 0 && n != (side == 1 ? "Eyelid_Down_L" : "Eyelid_Down_R")) return (Role.LowerLid, side);
        if (n.StartsWith("Eyeball_Root_", StringComparison.Ordinal) && side != 0) return (Role.EyeCentre, side);
        if (n is "Eyebrow_In_L" or "Eyebrow_In_R" or "Eyebrow_Mid_L" or "Eyebrow_Mid_R" or "Eyebrow_Out_L" or "Eyebrow_Out_R") return (Role.Brow, side);
        if (n == "Lip_Up" || n.StartsWith("Lip_Up_", StringComparison.Ordinal)) return (Role.UpperLip, side);
        if (n == "Lip_Down" || n.StartsWith("Lip_Down_", StringComparison.Ordinal)) return (Role.LowerLip, side);
        if (n == "Chin_Point") return (Role.Chin, 0);
        if (n == "Nose") return (Role.Nose, 0);
        if (n.StartsWith("Cheek_", StringComparison.Ordinal) && side != 0) return (Role.Cheek, side);
        if (n == "Teeth_Up") return (Role.TeethUp, 0);
        if (n == "Teeth_Down") return (Role.TeethDown, 0);
        if (n == "Tongue_A") return (Role.Tongue, 0);
        return (Role.None, side);
    }

    static bool Fits(Role src, Role tgt) => src == tgt || src == Role.Corner && tgt is Role.UpperLip or Role.LowerLip;

    // ==================================================================== face frames

    /// One model's face measured in its own units: eye centres, mouth centre, half the eye gap, eye-to-mouth height,
    /// the lip line's half width and each side's brow span.
    sealed class Frame
    {
        public Vector3 EyeL, EyeR, Mouth;
        public float HalfGap, Height, LipHalf;
        public readonly Dictionary<int, (float Min, float Max)> Brow = [];
        public Vector3 Eye(int side) => side >= 0 ? EyeL : EyeR;

        public static Frame? Make(List<(Vector3 P, Role Role, int Side)> bones, Vector3? eyeL, Vector3? eyeR, Vector3? mouth)
        {
            Vector3? Avg(Func<(Vector3 P, Role Role, int Side), bool> f) { var l = bones.Where(f).Select(b => b.P).ToList(); return l.Count > 0 ? l.Aggregate(Vector3.Zero, (a, b) => a + b) / l.Count : null; }
            bool EyePart(Role r) => r is Role.UpperLid or Role.LowerLid or Role.Lash;
            eyeL ??= Avg(b => b.Side == 1 && EyePart(b.Role));
            eyeR ??= Avg(b => b.Side == -1 && EyePart(b.Role));
            mouth ??= Avg(b => b.Role is Role.UpperLip or Role.LowerLip or Role.Corner);
            if (eyeL is not { } l || eyeR is not { } r || mouth is not { } m) return null;
            var f = new Frame { EyeL = l, EyeR = r, Mouth = m, HalfGap = MathF.Abs(l.X - r.X) / 2, Height = (l.Y + r.Y) / 2 - m.Y };
            if (f.HalfGap < 1e-4f || f.Height < 1e-4f) return null;
            var lips = bones.Where(b => b.Role is Role.UpperLip or Role.LowerLip or Role.Corner).Select(b => MathF.Abs(b.P.X - m.X)).DefaultIfEmpty(0).Max();
            f.LipHalf = lips > 1e-4f ? lips : f.HalfGap / 2;
            foreach (int s in new[] { 1, -1 })
            {
                var xs = bones.Where(b => b.Role == Role.Brow && b.Side == s).Select(b => MathF.Abs(b.P.X - (l.X + r.X) / 2)).ToList();
                if (xs.Count > 0) f.Brow[s] = (xs.Min(), xs.Max());
            }
            return f;
        }

        /// Where a bone sits in this face, in the face's own units, for comparing with the other face. Lids and the eye
        /// centre: from that side's eye centre, outward positive, by half the eye gap. Brows: along the brow, 0 at its
        /// inner end, 1 at its outer end. Lips: across the mouth by its half width (height doesn't matter: an anime
        /// mouth is drawn on one line, upper and lower lip tell apart by name). The rest: from the mouth by the eye gap
        /// across and the eye-to-mouth height up, depth counted lightly.
        public Vector3 Norm(Vector3 p, Role role, int side)
        {
            float cx = (EyeL.X + EyeR.X) / 2;
            switch (role)
            {
                case Role.UpperLid or Role.LowerLid or Role.Lash or Role.EyeCentre:
                    var e = Eye(side == 0 ? (p.X >= cx ? 1 : -1) : side);
                    return new Vector3((p.X - e.X) * MathF.Sign(e.X - cx + 1e-9f), p.Y - e.Y, 0.5f * (p.Z - e.Z)) / HalfGap;
                case Role.Brow:
                    var (lo, hi) = Brow.TryGetValue(side, out var b) ? b : (0, HalfGap * 2);
                    return new Vector3(hi - lo > 1e-4f ? (MathF.Abs(p.X - cx) - lo) / (hi - lo) : 0.5f, 0, 0);
                case Role.UpperLip or Role.LowerLip or Role.Corner:
                    return new Vector3((p.X - Mouth.X) / LipHalf, 0, 0);
                default:
                    return new Vector3((p.X - cx) / HalfGap, (p.Y - Mouth.Y) / Height, 0.3f * (p.Z - Mouth.Z) / HalfGap);
            }
        }
    }

    // ==================================================================== mapping

    /// The face step of <see cref="BoneMapper.Map"/>: clears what the name/eye rules put on the eyeballs and the exact-name
    /// face matches (an anime Chin is the chin's point, the game's Chin is the jaw's pivot), then maps the source's face
    /// bones onto the target's. Returns a note for the mapping's warnings, or null when nothing was done.
    internal static string? Apply(SourceModel src, PreviewModel target, int[] s2t, float[] conf, string?[] reason)
    {
        var a = Analyse(src, s2t, target);
        if (a == null) return null;
        var (head, roles, sp) = a.Value;
        int n = src.Bones.Count;

        // the target's face bones and their roles
        var tb = new List<(int Bone, Role Role, int Side)>();
        for (int t = 0; t < target.Bones.Count; t++)
            if (IsFaceTarget(target, t) && TargetRole(target.Bones[t].Name) is var (r, s) && r != Role.None) tb.Add((t, r, s));
        if (tb.Count == 0) return null;
        Vector3 TPos(int t) => target.Bones[t].BindWorld.Translation;
        Vector3? TB(string name) => target.Bone(name) is int i and >= 0 ? TPos(i) : null;
        var tLips = new[] { "Lip_Up", "Lip_Down" }.Select(TB).Where(p => p != null).Select(p => p!.Value).ToList();
        var tf = Frame.Make(tb.Select(x => (TPos(x.Bone), x.Role, x.Side)).ToList(),
                            TB("Eyeball_Root_L") ?? TB("Eyeball_L"), TB("Eyeball_Root_R") ?? TB("Eyeball_R"),
                            tLips.Count > 0 ? tLips.Aggregate(Vector3.Zero, (x, y) => x + y) / tLips.Count : null);

        // the source's face, in the target's space (turned to face the game's forward; scale doesn't matter here)
        var align = RigAlign.Compute(src, s2t, target);
        Vector3 SPos(int i) => align.Apply(src.Bones[i].BindWorld.Translation);
        var face = Enumerable.Range(0, n).Where(i => roles[i].Role != Role.None).ToList();
        Vector3? SB(Role r, int side) { var l = face.Where(i => roles[i].Role == r && roles[i].Side == side).ToList(); return l.Count > 0 ? SPos(l[0]) : null; }
        int mouthRoot = face.FirstOrDefault(i => roles[i].Role == Role.Other && NameClassifier.Tokenize(src.Bones[i].Name).Contains("mouth")
                                                 && NameClassifier.Tokenize(src.Bones[i].Name).Any(x => x is "root" or "in"), -1);
        var sf = Frame.Make(face.Select(i => (SPos(i), roles[i].Role, SideOf(roles[i].Side, SPos(i), align))).ToList(),
                            SB(Role.EyeCentre, 1) ?? SB(Role.Eyeball, 1), SB(Role.EyeCentre, -1) ?? SB(Role.Eyeball, -1),
                            mouthRoot >= 0 ? SPos(mouthRoot) : null);
        if (tf == null || sf == null) return null;

        // clear: the eye rule's Eyeball matches and exact-name face matches under the head
        int cleared = 0;
        foreach (int i in Descendants(src, head))
        {
            int t = s2t[i];
            if (t < 0) continue;
            string tn = target.Bones[t].Name;
            if (tn.StartsWith("Eyeball_", StringComparison.Ordinal) || IsFaceTarget(target, t))
            {
                s2t[i] = -1; conf[i] = 0; cleared++;
                reason[i] = roles[i].Role == Role.Eyeball ? "imported eyeball: kept off the game's eye-look bones (follows the head)" : null;
            }
        }

        // candidates: weighted source bones (the eye locator may be bare: it only marks the eye centre)
        var weighted = Weighted(src);
        var cand = new List<(float Cost, int S, int T)>();
        foreach (int i in face)
        {
            var (r, s0) = roles[i];
            if (r is Role.None or Role.Other or Role.Eyeball or Role.Lash) continue;
            if (!weighted[i] && r != Role.EyeCentre) continue;
            var p = SPos(i);
            int s = SideOf(s0, p, align);
            foreach (var (t, tr, ts) in tb)
            {
                if (!Fits(r, tr)) continue;
                if (s != 0 && ts != 0 && s != ts) continue;                      // never across the face
                if (ts != 0 && s == 0 && r is not (Role.UpperLip or Role.LowerLip)) continue;
                var ns = sf.Norm(p, r == Role.Corner ? tr : r, s == 0 ? ts : s);
                var nt = tf.Norm(TPos(t), tr, ts);
                float c = Vector3.Distance(ns, nt);
                if (ts == 0 && s != 0) c += 0.15f;                               // a centre bone prefers a centre source
                if (r == Role.Corner) c += 0.05f;                                // a named upper/lower lip bone first
                if (c <= MaxCost) cand.Add((c, i, t));
            }
        }
        var usedS = new HashSet<int>(); var usedT = new HashSet<int>(s2t.Where(t => t >= 0));
        int mapped = 0;
        foreach (var (c, i, t) in cand.OrderBy(x => x.Cost).ThenBy(x => x.S))
        {
            if (usedS.Contains(i) || usedT.Contains(t)) continue;
            usedS.Add(i); usedT.Add(t);
            s2t[i] = t; conf[i] = Math.Clamp(0.9f - 0.3f * c, 0.4f, 0.9f);
            reason[i] = $"face bone ({Describe(roles[i].Role)}), best placed for {target.Bones[t].Name}";
            mapped++;
        }
        return $"face: {mapped} of the target's {tb.Count} face bones took the model's face bones (lids, brows, lips, chin by name and place in the face; {cleared} name/eye matches replaced); other face bones follow the nearest mapped bone of the same part";
    }

    static string Describe(Role r) => r switch
    {
        Role.UpperLid => "upper eyelid", Role.LowerLid => "lower eyelid", Role.EyeCentre => "eye centre", Role.Brow => "eyebrow",
        Role.UpperLip => "upper lip", Role.LowerLip => "lower lip", Role.Corner => "lip corner", Role.TeethUp => "upper teeth",
        Role.TeethDown => "lower teeth", _ => r.ToString().ToLowerInvariant(),
    };

    /// For each source bone the mapping leaves unmapped: the target face bone its weights go to instead of the nearest
    /// mapped ancestor (the nearest mapped source bone of the same face part and side: the rest of a lid row, the
    /// eyelashes to the upper lid, a second tongue bone to the tongue), or -1 for the usual rule.
    public static int[] Reweight(SourceModel src, int[] s2t, PreviewModel target)
    {
        int n = src.Bones.Count;
        var r = Enumerable.Repeat(-1, n).ToArray();
        if (s2t.Length != n || Analyse(src, s2t, target, mappingDone: true) is not { } a) return r;
        var roles = a.Roles;
        Role Family(Role x) => x switch { Role.Lash => Role.UpperLid, Role.Corner => Role.Corner, _ => x };
        var mappedFace = Enumerable.Range(0, n).Where(i => s2t[i] >= 0 && IsFaceTarget(target, s2t[i]) && roles[i].Role != Role.None).ToList();
        if (mappedFace.Count == 0) return r;
        for (int i = 0; i < n; i++)
        {
            if (s2t[i] >= 0) continue;
            var (role, side) = roles[i];
            if (role is Role.None or Role.Other or Role.Eyeball or Role.EyeCentre)
            {
                // a second tongue bone (Tongue_Out_01) follows the tongue
                if (role == Role.Other && src.Bones[i].Name.Contains("tongue", StringComparison.OrdinalIgnoreCase)) role = Role.Tongue;
                else continue;
            }
            var fam = Family(role);
            var p = src.Bones[i].BindWorld.Translation;
            int best = -1; float bd = float.MaxValue;
            foreach (int m in mappedFace)
            {
                var mr = roles[m].Role;
                bool same = fam == Role.Corner ? mr is Role.UpperLip or Role.LowerLip or Role.Corner
                          : mr == fam || (fam is Role.UpperLip or Role.LowerLip && mr == Role.Corner);
                if (!same || side != 0 && roles[m].Side != 0 && roles[m].Side != side) continue;
                float d = Vector3.Distance(p, src.Bones[m].BindWorld.Translation);
                if (d < bd) { bd = d; best = m; }
            }
            if (best >= 0) r[i] = s2t[best];
        }
        return r;
    }

    // ==================================================================== helpers

    /// The source's head (the first bone mapped to the target's Head) and its face bones' roles; null when the face step
    /// doesn't apply (no face rig on either side, or the source uses the game's own face names).
    static (int Head, (Role Role, int Side)[] Roles, int Count)? Analyse(SourceModel src, int[] s2t, PreviewModel target, bool mappingDone = false)
    {
        int n = src.Bones.Count;
        if (target.Bone("Face_Root") < 0 || src.Bones.Any(b => b.Name == "Face_Root")) return null;
        int tHead = target.Bone("Head");
        if (tHead < 0) return null;
        int head = -1;
        for (int i = 0; i < n; i++) if (s2t[i] == tHead && (head < 0 || IsAncestor(src, i, head))) head = i;
        if (head < 0) return null;
        var roles = new (Role, int)[n];
        int count = 0;
        foreach (int i in Descendants(src, head))
        {
            roles[i] = SourceRole(src.Bones[i].Name);
            if (roles[i].Item1 is not (Role.None or Role.Other)) count++;
        }
        // once mapped, a face counts when any of its bones took a game face bone
        if (mappingDone ? !Enumerable.Range(0, n).Any(i => s2t[i] >= 0 && IsFaceTarget(target, s2t[i])) : count < MinFaceBones) return null;
        return (head, roles, count);
    }

    /// The side from the name only: face bones without a side word are the centre line (Mouth_up_01_C, Nose, Chin);
    /// guessing a side from a centre bone's tiny X offset paired them with one side's lip bones.
    static int SideOf(int named, Vector3 alignedPos, RigAlign align) => named;

    static bool IsAncestor(SourceModel src, int a, int d) { for (int p = d; p >= 0; p = src.Bones[p].Parent) if (p == a) return true; return false; }

    static IEnumerable<int> Descendants(SourceModel src, int root)
    {
        for (int i = 0; i < src.Bones.Count; i++)
            if (i != root && IsAncestor(src, root, i)) yield return i;
    }

    static bool[] Weighted(SourceModel src)
    {
        var w = new bool[src.Bones.Count];
        foreach (var m in src.Meshes)
            for (int k = 0; k < m.BoneIndices.Length; k++)
                if (m.Weights[k] > 0 && m.BoneIndices[k] >= 0 && m.BoneIndices[k] < w.Length) w[m.BoneIndices[k]] = true;
        return w;
    }
}
