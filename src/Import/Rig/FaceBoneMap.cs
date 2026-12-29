using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Maps an imported face rig (an anime rig: Eye_up_01_L, Eyebrow_02_L, Mouth_up_01_C, Chin, ...) onto the game's face bones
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
    enum Role { None, UpperLid, LowerLid, Lash, EyeCentre, Eyeball, Brow, UpperLip, LowerLip, Corner, Chin, Nose, Cheek, TeethUp, TeethDown, Tongue, Jaw, Lid, Lip, Other }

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

    static readonly string[] NotFace = ["hair", "ear", "ribbon", "attach", "tear", "shade", "height", "line", "target", "sp", "he", "acce", "hat", "cloth", "ph", "end", "tip", "nub", "frown", "siwa", "shadow", "miken"];

    static readonly (Regex Was, string Is)[] Spelled =
    [
        (new(@"^([LR])FJ"), "$1_"), (new(@"^FJ"), ""), (new(@"(?i)(lip|teeth)L-node$"), "$1_lower"), (new(@"(?i)(lip|teeth)U-node$"), "$1_upper"), (new(@"(?i)LipS-node$"), "lip_side"),   // Melee
        (new(@"^(GDU|GD|G|J|JNT|DEF|c)_(?=[A-Za-z]{2})"), ""),                                                          // a bone's kind, not its name
        (new(@"^Mouth[LR]_(MouthTop|UnderEye|Cheek)(?=_|$)"), "muzzle"), (new(@"^Mouth[LR]_(?=(Lip|Jaw|Teeth|Tongue|Nose)(_|$))"), ""),   // a mouth on one side of a muzzle: L or R says which mouth, and the muzzle over it is no lip
        (new(@"^(\w+)_n$"), "$1"),                                                                                          // the plain one of several faces in a file
        (new(@"(?i)(^|_)(up|low)(in|mid|out|center)(?=_|$)"), "$1$2_$3"),                                                 // eyelid_upmid
        (new(@"(?i:mayu(ge)?)(?![a-z]{3})"), "brow"), (new(@"(?i)eyeblow"), "brow"), (new(@"(?i)mabuta|(?<![a-z])eld"), "eyelid"), (new(@"(?i)kuchibiru"), "lip"),
        (new(@"(?i)(?<![a-z])(kuchi|mou)(?![a-z])"), "mouth"), (new(@"(?i)(?<![a-z])ago(?![a-z])"), "chin"), (new(@"(?i)(?<![a-z])hoho(?![a-z])"), "cheek"),
    ];

    /// What a source bone's name says it moves, and its side (1 left, -1 right): for the tests.
    internal static (string, int) RoleOf(string name) { var (r, s) = SourceRole(name); return (r.ToString(), s); }

    static (Role Role, int Side) SourceRole(string name)
    {
        foreach (var (was, now) in Spelled) name = was.Replace(name, now);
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
        string all = string.Concat(w);
        bool Has(params string[] k) => w.Any(k.Contains);
        bool mouth = all.Contains("lip") || all.Contains("jaw") || all.Contains("chin");
        if (w.Count == 0 || w.Any(x => NotFace.Contains(x) && !(x == "end" && mouth))) return (Role.None, side);
        bool up = Has("up", "upper", "top"), down = Has("bottom", "down", "low", "lower", "under");
        if (all.Contains("tongue")) return (w.Count == 1 ? Role.Tongue : Role.Other, side);
        if (all.Contains("tooth") || all.Contains("teeth")) return (up ? Role.TeethUp : down ? Role.TeethDown : Role.Other, side);
        if (all.Contains("lash")) return (Role.Lash, side);
        if (all.Contains("brow")) return (Has("offset", "sub", "root") || all.Contains("sub") ? Role.Other : Role.Brow, side);
        if (all.Contains("lid") || all.StartsWith("eye"))
        {
            if (Has("locator", "loc") || all == "eyebase" && side != 0) return (Role.EyeCentre, side);
            if (w.Count == 1 && (w[0] == "eye" || w[0].StartsWith("eyeball", StringComparison.Ordinal))) return (Role.Eyeball, side);
            if (up) return (Role.UpperLid, side);
            if (down) return (Role.LowerLid, side);
            return (all.Contains("lid") && side != 0 ? Role.Lid : Role.Other, side);
        }
        if (all.Contains("mouth") || all.Contains("lip"))
        {
            if (Has("sub", "root", "offset")) return (Role.Other, side);
            if (up) return (Role.UpperLip, side);
            if (down) return (Role.LowerLip, side);
            if (Has("middle", "corner", "end", "side", "mid") && side != 0) return (Role.Corner, side);
            if (w.Count == 1 && w[0] == "lip" && side == 0) return (Role.Lip, 0);
            return (Role.Other, side);
        }
        if (all.Contains("chin") || all.Contains("jaw")) return (up ? Role.Other : down && all.Contains("jaw") ? Role.Jaw : w.Count == 1 || w.Count == 2 && w[1] == "end" ? Role.Chin : Role.Other, side);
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
        if (n == "Chin") return (Role.Jaw, 0);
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
            // only a mouth, or only eyes: the other is put where a face has it (it places nothing itself)
            if (mouth is { } only && (eyeL == null || eyeR == null))
            {
                float half = bones.Where(b => b.Role is Role.UpperLip or Role.LowerLip or Role.Corner).Select(b => MathF.Abs(b.P.X - only.X)).DefaultIfEmpty(0).Max(); if (half < 1e-4f) half = 0.025f;
                eyeL = only + new Vector3(1.4f * half, 2.2f * half, 0); eyeR = only + new Vector3(-1.4f * half, 2.2f * half, 0);
            }
            else if (eyeL is { } el && eyeR is { } er && mouth == null) mouth = (el + er) / 2 - new Vector3(0, 0.8f * MathF.Abs(el.X - er.X), 0);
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
            // a jaw may be bare too: it says where the lower teeth, the chin and the jaw's sides turn
            if (!weighted[i] && r != Role.EyeCentre && !(r == Role.Jaw && Descendants(src, i).Any(d => weighted[d]))) continue;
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
        // the best places taken first can leave a lip's inner corner the bone of its end: along the lip the bones keep their order
        foreach (var lip in new[] { "Lip_Up_", "Lip_Down_" })
            foreach (var side in new[] { "_L", "_R" })
            {
                float Off(float x, float mid) => MathF.Abs(x - mid);
                var on = Enumerable.Range(0, n).Where(i => s2t[i] >= 0 && target.Bones[s2t[i]].Name.StartsWith(lip, StringComparison.Ordinal) && target.Bones[s2t[i]].Name.EndsWith(side, StringComparison.Ordinal)).OrderBy(i => Off(SPos(i).X, sf.Mouth.X)).ToList();
                var to = on.Select(i => s2t[i]).OrderBy(t => Off(TPos(t).X, tf.Mouth.X)).ToList();
                for (int k = 0; k < on.Count; k++) if (s2t[on[k]] != to[k]) { s2t[on[k]] = to[k]; reason[on[k]] = $"face bone ({Describe(roles[on[k]].Role)}), in its order along the lip: {target.Bones[to[k]].Name}"; }
            }
        // one side's lips alone pull the mouth askew: what they carry goes with the middle of the lip
        foreach (var lip in new[] { "Lip_Up", "Lip_Down" })
        {
            var on = Enumerable.Range(0, n).Where(i => s2t[i] >= 0 && target.Bones[s2t[i]].Name.StartsWith(lip + "_", StringComparison.Ordinal)).ToList();
            bool Side(string s) => on.Any(i => target.Bones[s2t[i]].Name.EndsWith(s, StringComparison.Ordinal)); if (on.Count == 0 || Side("_L") == Side("_R")) continue;
            int mid = target.Bone(lip), first = on.MinBy(i => MathF.Abs(SPos(i).X - sf.Mouth.X)); bool free = mid >= 0 && !s2t.Contains(mid);
            foreach (int i in on) { s2t[i] = -1; conf[i] = 0; reason[i] = null; mapped--; }
            if (free) { s2t[first] = mid; conf[first] = 0.5f; reason[first] = $"face bone ({Describe(roles[first].Role)}), the only side: on the middle of the lip"; mapped++; }
        }
        if (MouthStill(src, roles))
            for (int i = 0; i < n; i++)
                if (s2t[i] >= 0 && IsFaceTarget(target, s2t[i]) && Mouth(roles[i].Role)) { s2t[i] = -1; conf[i] = 0; reason[i] = null; mapped--; }
        // the game's lids belong to the row's widest place, not to the bone that happens to sit where Link's lid is
        if (Lids(src, s2t, target) is { } rows)
        {
            for (int i = 0; i < n; i++) if (rows.To[i] >= 0 && s2t[i] >= 0) { s2t[i] = -1; conf[i] = 0; reason[i] = null; mapped--; }
            foreach (var (lid, i) in rows.Middle)
            {
                int t = target.Bone(lid); for (int o = 0; o < n; o++) if (s2t[o] == t) { s2t[o] = -1; conf[o] = 0; reason[o] = null; mapped--; }
                s2t[i] = t; conf[i] = 0.85f; reason[i] = $"the {(lid.Contains("_Up_") ? "upper" : "lower")} lid where the eye is open widest"; mapped++;
            }
        }
        return $"face: {mapped} of the target's {tb.Count} face bones took the model's face bones (lids, brows, lips, chin by name and place in the face; {cleared} name/eye matches replaced); other face bones follow the nearest mapped bone of the same part";
    }

    static bool Mouth(Role r) => r is Role.UpperLip or Role.LowerLip or Role.Corner or Role.Jaw or Role.Chin or Role.TeethUp or Role.TeethDown or Role.Tongue or Role.Lip;

    /// A monster's mouth: a snout far ahead of the eyes, or one single bone for all of it. A person's words would tear it, so
    /// it stays as it was made.
    static bool MouthStill(SourceModel src, (Role Role, int Side)[] roles)
    {
        var skin = SkinAt(src); Vector3? Mean(Func<(Role Role, int Side), bool> which) { var l = Enumerable.Range(0, roles.Length).Where(i => which(roles[i]) && skin[i] != null).Select(i => skin[i]!.Value).ToList(); return l.Count == 0 ? null : l.Aggregate(Vector3.Zero, (a, b) => a + b) / l.Count; }
        int bones = Enumerable.Range(0, roles.Length).Count(i => skin[i] != null && Mouth(roles[i].Role) && roles[i].Role is not (Role.TeethUp or Role.TeethDown or Role.Tongue)); if (bones == 0) return false;
        if (bones < 2) return true;
        bool Eye(Role r) => r is Role.Eyeball or Role.UpperLid or Role.LowerLid or Role.Lid;
        if (Mean(r => r.Role is Role.UpperLip or Role.LowerLip or Role.Corner or Role.Lip) is not { } mouth || Mean(r => Eye(r.Role) && r.Side > 0) is not { } l || Mean(r => Eye(r.Role) && r.Side < 0) is not { } r) return false;
        var across = l - r; float apart = across.Length(); if (apart < 1e-6f) return false;
        var down = mouth - (l + r) / 2; down -= across * (Vector3.Dot(down, across) / (apart * apart));
        return MathF.Abs(down.Z) > 0.9f * apart;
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
                // one on the middle of the lip serves both sides
                if (!same || side != 0 && roles[m].Side != 0 && roles[m].Side != side && target.Bones[s2t[m]].Name is not ("Lip_Up" or "Lip_Down")) continue;
                float d = Vector3.Distance(p, src.Bones[m].BindWorld.Translation);
                if (d < bd) { bd = d; best = m; }
            }
            if (best >= 0) r[i] = s2t[best];
        }
        return r;
    }

    /// True for a file with the target's own eye rig (a character exported to Blender and brought back): both sides'
    /// eyeball, upper and lower lid by the game's names, each on the game bone of that name, with skin on them. Read again
    /// by its shape (<see cref="FaceShape"/>), its eyeballs were given to the lids and a blink squashed them.
    public static bool HasGameEyes(SourceModel src, int[] s2t, PreviewModel target)
    {
        string[] names = ["Eyeball_L", "Eyelid_Up_Mid_L", "Eyelid_Down_Mid_L", "Eyeball_R", "Eyelid_Up_Mid_R", "Eyelid_Down_Mid_R"];
        var at = names.Select(n => src.Bones.FindIndex(b => b.Name == n)).ToList();
        if (at.Where((i, k) => i < 0 || target.Bone(names[k]) is var t && (t < 0 || s2t[i] != t)).Any()) return false;
        var skinned = Weighted(src); return at.Any(i => skinned[i]);
    }

    /// How an eye's rows of lid bones close on the game's one upper and one lower lid.
    public sealed class LidRows
    {
        /// Per source bone: the game lid its skin goes to (-1: not a lid of a row), and how much of it; the rest stays on the head.
        public required int[] To; public required float[] Share;
        /// Where the game's lid bones sit (the file's space): over and under each other where the eye is open widest.
        public required Dictionary<string, Vector3> Joints;
        /// The source bone nearest to each of them.
        public Dictionary<string, int> Middle = new(StringComparer.Ordinal);
        public required int Head;
    }

    /// Most faces have three or four lid bones over the eye and as many under it; the game has one that closes the whole
    /// lid. Moved alike, the corners (where the eye is hardly open) go as far as the middle: past the other lid, or the
    /// middle stops half way (a slanted blink, or half a one). Each lid bone takes the share of the
    /// game's lid that its own distance to the other lid is of the widest one, so the two lids meet along the whole eye.
    /// Null when no eye has both lids.
    public static LidRows? Lids(SourceModel src, int[] s2t, PreviewModel target)
    {
        int n = src.Bones.Count;
        if (s2t.Length != n || Analyse(src, s2t, target, mappingDone: true) is not { } a) return null;
        var skin = SkinAt(src); var rows = new LidRows { To = Enumerable.Repeat(-1, n).ToArray(), Share = new float[n], Joints = new(StringComparer.Ordinal), Head = a.Head };
        bool any = false;
        foreach (int side in new[] { 1, -1 })
        {
            string s = side > 0 ? "_L" : "_R"; int up = target.Bone("Eyelid_Up_Mid" + s), down = target.Bone("Eyelid_Down_Mid" + s); if (up < 0 || down < 0) continue;
            var lids = Enumerable.Range(0, n).Where(i => a.Roles[i].Role is Role.UpperLid or Role.LowerLid or Role.Lash && a.Roles[i].Side == side && skin[i] != null).ToList();
            // a lid bone sits on its lid, or (one pivot for both lids) in the eye's middle: then its skin says where the lid is
            bool pivots = lids.Any(i => a.Roles[i].Role == Role.UpperLid && lids.Any(j => a.Roles[j].Role == Role.LowerLid && Vector3.Distance(src.Bones[i].BindWorld.Translation, src.Bones[j].BindWorld.Translation) < 0.2f * Vector3.Distance(skin[i]!.Value, skin[j]!.Value)));
            Vector3 At(int i) => pivots ? skin[i]!.Value : src.Bones[i].BindWorld.Translation;
            var ups = lids.Where(i => a.Roles[i].Role == Role.UpperLid).OrderBy(i => At(i).X).ToList(); var lows = lids.Where(i => a.Roles[i].Role == Role.LowerLid).OrderBy(i => At(i).X).ToList();
            if (ups.Count == 0 || lows.Count == 0) continue;
            Vector3 On(List<int> row, float x)
            {
                var p = At(row[0]); if (x <= p.X) return p;
                foreach (int i in row.Skip(1)) { var q = At(i); if (x <= q.X) return Vector3.Lerp(p, q, (x - p.X) / MathF.Max(1e-6f, q.X - p.X)); p = q; }
                return p;
            }
            // two rows on one lid (the lash's upper edge over its lower one): the lower row says how far it goes and
            // the upper goes as far, so the lash keeps its thickness instead of folding into the lid's edge
            float wideX = At(ups[^1]).X - At(ups[0]).X;
            var rowUp = ups.ToDictionary(i => i, i => ups.Where(u => MathF.Abs(At(u).X - At(i).X) <= 0.07f * wideX).MinBy(u => At(u).Y));
            if (rowUp.Count(x => x.Key != x.Value) < MathF.Max(3, 0.35f * ups.Count)) rowUp = ups.ToDictionary(i => i, i => i);   // a corner, not a second row
            ups = [.. ups.Where(i => rowUp[i] == i)]; var upper = rowUp.Keys.Where(i => rowUp[i] != i).ToList();
            float Gap(int i) { var p = At(i); var o = On(a.Roles[i].Role == Role.LowerLid ? ups : lows, p.X); return MathF.Max(0, a.Roles[i].Role == Role.LowerLid ? o.Y - p.Y : p.Y - o.Y); }
            int wide = ups.Concat(lows).MaxBy(Gap); float most = Gap(wide); if (most < 1e-5f) continue;
            float x0 = At(wide).X; rows.Joints["Eyelid_Up_Mid" + s] = On(ups, x0) with { X = x0 }; rows.Joints["Eyelid_Down_Mid" + s] = On(lows, x0) with { X = x0 };
            rows.Middle["Eyelid_Up_Mid" + s] = ups.MinBy(i => MathF.Abs(At(i).X - x0)); rows.Middle["Eyelid_Down_Mid" + s] = lows.MinBy(i => MathF.Abs(At(i).X - x0));
            foreach (int i in ups.Concat(lows)) { rows.To[i] = a.Roles[i].Role == Role.UpperLid ? up : down; rows.Share[i] = Gap(i) / most; }
            foreach (int i in upper) { rows.To[i] = up; rows.Share[i] = rows.Share[ups.MinBy(u => MathF.Abs(At(u).X - At(i).X))]; }
            // the lashes go with the upper lid above them
            foreach (int i in lids.Where(i => a.Roles[i].Role == Role.Lash)) { rows.To[i] = up; rows.Share[i] = rows.Share[ups.MinBy(u => MathF.Abs(At(u).X - skin[i]!.Value.X))]; }
            // small helpers at the edge of the upper lid (the lash's root, the eye's corner) that no name explains: left on the
            // head, they held the lash's inner end up while the lid went down
            foreach (int i in Descendants(src, a.Head).Where(i => a.Roles[i].Role is Role.Other or Role.None && rows.To[i] < 0 && skin[i] is { } p && MathF.Sign(p.X - src.Bones[a.Head].BindWorld.Translation.X) == side
                && src.Bones[i].Name.Contains("eye", StringComparison.OrdinalIgnoreCase) && !src.Bones[i].Name.Contains("ball", StringComparison.OrdinalIgnoreCase) && !src.Bones[i].Name.Contains("brow", StringComparison.OrdinalIgnoreCase)))
            {
                var p = skin[i]!.Value; if (p.X < At(ups[0]).X - 0.3f * most || p.X > At(ups[^1]).X + 0.3f * most) continue;
                float low = On(lows, p.X).Y, over = (p.Y - On(ups, p.X).Y) / most, part = MathF.Min(Math.Clamp((p.Y - low) / most, 0, 1), rows.Share[ups.MinBy(u => MathF.Abs(At(u).X - p.X))]) * Math.Clamp((0.5f - over) / 0.25f, 0, 1);
                if (p.Y > low && part > 0) { rows.To[i] = up; rows.Share[i] = part; }
            }
            any = true;
        }
        return any ? rows : null;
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
        // a jaw named as a chin: the lower lip, the teeth or the chin's tip hang from it
        foreach (int i in Descendants(src, head).ToList())
            if (roles[i].Item1 == Role.Chin && Descendants(src, i).Any(d => roles[d].Item1 is Role.LowerLip or Role.TeethDown or Role.Chin or Role.Corner)) roles[i].Item1 = Role.Jaw;
        // lips only numbered (c_lip1, c_lip2): by their skin, over or under the middle of all of it
        var lips = Enumerable.Range(0, n).Where(i => roles[i].Item1 == Role.Lip).ToList();
        if (lips.Count > 0)
        {
            var skin = SkinAt(src); var known = lips.Where(i => skin[i] != null).ToList(); float mid = known.Count > 1 ? known.Average(i => skin[i]!.Value.Y) : float.NaN;
            if (lips.Count == 1 && roles.Any(r => r.Item1 is Role.Jaw or Role.Chin)) roles[lips[0]].Item1 = Role.UpperLip;   // the one lip beside a jaw
            else foreach (int i in lips) roles[i].Item1 = skin[i] is { } p && !float.IsNaN(mid) && p.Y != mid ? p.Y > mid ? Role.UpperLip : Role.LowerLip : Role.Other;
        }
        // a lid named neither upper nor lower: by its skin, over or under the eye's middle (the eye bone, else all its lids)
        if (roles.Any(r => r.Item1 == Role.Lid))
        {
            var skin = SkinAt(src);
            foreach (int side in new[] { 1, -1 })
            {
                var lids = Enumerable.Range(0, n).Where(i => roles[i].Item1 == Role.Lid && roles[i].Item2 == side).ToList(); if (lids.Count == 0) continue;
                int eye = Array.FindIndex(roles, r => r.Item1 is Role.Eyeball or Role.EyeCentre && r.Item2 == side);
                var known = lids.Where(i => skin[i] != null).ToList();
                float mid = eye >= 0 ? (skin[eye] ?? src.Bones[eye].BindWorld.Translation).Y : known.Count > 1 ? known.Average(i => skin[i]!.Value.Y) : float.NaN;
                foreach (int i in lids) roles[i].Item1 = skin[i] is { } p && !float.IsNaN(mid) ? p.Y >= mid ? Role.UpperLid : Role.LowerLid : Role.Other;
            }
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

    /// The middle of the skin each bone moves, by weight.
    static Vector3?[] SkinAt(SourceModel src)
    {
        var sum = new Vector3[src.Bones.Count]; var all = new float[src.Bones.Count];
        foreach (var m in src.Meshes)
            for (int k = 0; k < m.BoneIndices.Length; k++)
                if (m.Weights[k] > 0 && m.BoneIndices[k] is >= 0 and var b && b < all.Length) { sum[b] += m.Weights[k] * m.Positions[k / MeshData.MaxInfluences]; all[b] += m.Weights[k]; }
        return all.Select((w, b) => w > 0 ? sum[b] / w : (Vector3?)null).ToArray();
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
