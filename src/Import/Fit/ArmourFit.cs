using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Fit;

/// The worn gauntlets and boots SIZED to the wearer (without it a slim wearer gets a cuff far too big and fingers beside the gloved fist). The game draws an armour
/// vertex rigidly on its bone: its offset from the joint is Link's, so on a wearer whose forearm is shorter and slimmer
/// than Link's the cuff keeps Link's girth and runs 27% past
/// the wrist, and the glove keeps Link's hand size. <see cref="ArmourRebind"/> only spreads
/// the joints' rest maps so nothing tears; this sizes each part first, in the armour's own bind space (Link's rest):
///  * on a limb segment (forearm, shin): along the bone line by the wearer's segment length over Link's, across it by
///    the wearer's limb thickness over Link's (how far the body's own skin reaches from the bone line, 90th percentile,
///    at the limb's thickest quarter, the same bone on both bodies), about the segment's joint, so the cuff / boot leg hugs the limb as it hugs Link's;
///  * on the hand (the wrist and every bone under it): evenly by the wearer's hand size over Link's (the knuckle and
///    finger joints' distance from the wrist), about each bone's joint, so the gloved hand covers the wearer's hand;
///  * the foot (the ankle and under) keeps its size: the sole stays on the ground.
/// The game still draws each vertex on the wearer's own bones with the piece's own weights (nothing about the item but
/// its size and place changes). Each part's sizing is blended by the piece's bone weights, smoothed over the piece, so
/// the cuff and the glove meet where they met. A body that matches Link's (within 3%) leaves the armour as it is.
public static class ArmourFit
{
    public const float MinScale = 0.5f, MaxScale = 1.5f, Same = 0.03f, DeadZone = 0.002f, WeldM = 0.0005f;
    public const int SmoothPasses = 60;
    /// The share of a limb's skin a piece is sized to clear (see Radii).
    public const float Outer = 0.9f;
    /// A limb is measured in this many lengths along its bone; its thickness is the thickest of them (a sleeve's flared
    /// end, a calf), so the piece clears the limb's widest part as it clears Link's.
    public const int Bins = 4;
    /// The share of the wearer's posed limb samples (every pose, every vertex) the piece is sized to clear.
    public const float Posed = 0.95f;
    /// Around the limb: this many sectors; the share of posed samples a quarter's scale clears; the room kept (m).
    public const int Sectors = 8;
    public const float Clears = 0.99f, ClearM = 0.003f;
    /// The clearance never makes a piece wider around than Link's own (it already clears the limb as well as the game's
    /// piece does; some pieces' inner faces sit close to the bone, so the clearance can ask for more than that).
    public const float MaxClear = 1f;
    /// When set, the clearance's numbers per limb quarter are added here (probes).
    public static List<string>? Trace;

    /// One armour bone's sizing (Link's bind space): scale by Along along <see cref="Axis"/> and by Across around it, about <see cref="Centre"/>.
    public readonly record struct Size(string Bone, string Part, Vector3 Centre, Vector3 Axis, float Along, float Across, float Length = 0, float[]? AcrossAt = null);

    /// The armour's bytes sized to <paramref name="wearer"/> (see the class notes), or null when nothing moves more than
    /// <see cref="DeadZone"/>. <paramref name="link"/> is the game's own player model (the body the armour was made for).
    /// <paramref name="poses"/>: the wearer's bone worlds in the clip check's poses (the rest first); with them a limb
    /// piece is sized to clear the limb as it bends (see <see cref="Clearance"/>).
    public static byte[]? Fit(byte[] armourPlain, PreviewModel wearer, PreviewModel link, ICollection<string> notes, out string summary, IReadOnlyList<Matrix4x4[]>? poses = null)
    {
        summary = "";
        var armour = PreviewModelLoader.Load(armourPlain);
        var sizes = Sizes(armour, wearer, link);
        if (poses is { Count: > 0 }) Clearance(sizes, armour, wearer, link, poses);
        var moved = Moves(armour, sizes, out float worst);
        var carries = new HashSet<int>();
        foreach (var me in armour.Meshes) for (int i = 0; i < me.Weights.Length && i < me.Bones.Length; i++) if (me.Weights[i] > 0) carries.Add(me.Bones[i]);
        summary = string.Join(", ", sizes.Where((s, b) => carries.Contains(b) && (MathF.Abs(s.Along - 1) > Same || MathF.Abs(s.Across - 1) > Same)).Select(s => s.AcrossAt is { } at ? $"{s.Part} x{s.Along:0.00} long, x{at.Min():0.00}-{at.Max():0.00} round" : s.Along == s.Across ? $"{s.Part} x{s.Along:0.00}" : $"{s.Part} x{s.Along:0.00} long, x{s.Across:0.00} round").Distinct());
        if (worst < DeadZone) return null;
        return Swap.GearSize.MovedCopy(armourPlain, armour, (m, v, was) => moved[m][v], null, null, notes, "gear size");
    }

    /// Per armour bone (index): how its vertices are sized.
    public static Size[] Sizes(PreviewModel armour, PreviewModel wearer, PreviewModel link)
    {
        var axL = ClipCheck.Axes.Of(link); var axW = ClipCheck.Axes.Of(wearer);
        var bindL = link.Bones.Select(b => b.BindWorld).ToArray(); var bindW = wearer.Bones.Select(b => b.BindWorld).ToArray();
        var radL = Radii(link, axL, bindL); var radW = Radii(wearer, axW, bindW);
        var hand = new Dictionary<string, float>(StringComparer.Ordinal);
        float HandScale(string wrist)
        {
            if (hand.TryGetValue(wrist, out float h)) return h;
            int wl = link.Bone(wrist), ww = wearer.Bone(wrist);
            double sl = 0, sw = 0;
            for (int b = 0; b < link.Bones.Count; b++)
            {
                if (b == wl || !Under(link, b, wl)) continue;
                int c = wearer.Bone(link.Bones[b].Name);
                if (c < 0 || !Under(wearer, c, ww)) continue;
                sl += Vector3.Distance(bindL[b].Translation, bindL[wl].Translation); sw += Vector3.Distance(bindW[c].Translation, bindW[ww].Translation);
            }
            return hand[wrist] = sl > 0.01 ? Round(Math.Clamp((float)(sw / sl), MinScale, MaxScale)) : 1;
        }
        var res = new Size[armour.Bones.Count];
        for (int b = 0; b < res.Length; b++)
        {
            string name = armour.Bones[b].Name;
            var none = new Size(name, name, Vector3.Zero, Vector3.UnitX, 1, 1);
            // the bone the game draws it by on the wearer: itself, else its nearest ancestor the wearer has
            int c = b;
            while (c >= 0 && wearer.Bone(armour.Bones[c].Name) < 0) c = armour.Bones[c].Parent;
            if (c < 0) { res[b] = none; continue; }
            string cn = armour.Bones[c].Name;
            int cl = link.Bone(cn), cw = wearer.Bone(cn);
            if (cl < 0) { res[b] = none; continue; }
            // the armour's vertices are stored in its own bind space (its bones' rest, not necessarily the player
            // model's): Link's joints and lines taken into it through the armour's own bind of the same bone
            Vector3 ToArmour(Vector3 p, int linkBone)
            {
                int ab = armour.Bone(link.Bones[linkBone].Name);
                if (ab < 0 || !Matrix4x4.Invert(bindL[linkBone], out var inv)) return p;
                return Vector3.Transform(Vector3.Transform(p, inv), armour.Bones[ab].BindWorld);
            }
            var centre = ToArmour(bindL[cl].Translation, cl);
            if (Ancestor(link, cl, "Wrist_") is { } wrist)
            {
                float h = HandScale(wrist);
                res[b] = new Size(name, wrist, centre, Vector3.UnitX, h, h);
                continue;
            }
            if (Ancestor(link, cl, "Ankle") != null || Ancestor(link, cl, "Toe") != null) { res[b] = none with { Part = "foot" }; continue; }
            // a limb segment: the nearest line bone (itself or an ancestor) with the body's skin on it on both bodies
            int s = axL.LineOfBone(cl);
            while (s >= 0 && !(radL[s] > 0 && wearer.Bone(link.Bones[s].Name) is int sw0 && sw0 >= 0 && axW.LineOfBone(sw0) == sw0 && radW[sw0] > 0)) s = link.Bones[s].Parent;
            if (s < 0) { res[b] = none; continue; }
            int sw = wearer.Bone(link.Bones[s].Name);
            var (a0, a1) = axL.Line(s, bindL); var (w0, w1) = axW.Line(sw, bindW);
            float lenL = Vector3.Distance(a0, a1), lenW = Vector3.Distance(w0, w1);
            if (lenL < 0.01f) { res[b] = none; continue; }
            float along = Round(Math.Clamp(lenW / lenL, MinScale, MaxScale)), across = Round(Math.Clamp(radW[sw] / radL[s], MinScale, MaxScale));
            var (c0, c1) = (ToArmour(a0, s), ToArmour(a1, s));
            res[b] = new Size(name, link.Bones[s].Name, c0, Vector3.Normalize(c1 - c0), along, across, Vector3.Distance(c0, c1));
        }
        return res;
    }

    /// Per line bone: how far the body's skin reaches from the bone line (the <see cref="Outer"/> share of its vertices on
    /// that line, between the joints, lie closer); 0 without enough skin. The outer reach, not the median: a cuff or boot
    /// leg has to clear the limb's thickest part (a calf), which the median of a slim limb undersells.
    static float[] Radii(PreviewModel m, ClipCheck.Axes axes, Matrix4x4[] bind)
    {
        var lists = new List<float>?[m.Bones.Count * Bins];
        var seen = new HashSet<Vector3>();   // each place once: a split shape's seam vertices count once
        foreach (var me in m.Meshes)
        {
            if (!me.Visible) continue;
            for (int v = 0; v < me.Positions.Length; v++)
            {
                if (!seen.Add(me.Positions[v])) continue;
                int line = axes.BoneOf(me, v);
                if (line < 0) continue;
                var (a0, a1) = axes.Line(line, bind); var ax = a1 - a0; float l2 = ax.LengthSquared();
                if (l2 < 1e-6f) continue;
                float t = Vector3.Dot(me.Positions[v] - a0, ax) / l2;
                if (t is < 0 or > 1) continue;
                (lists[line * Bins + Math.Min(Bins - 1, (int)(t * Bins))] ??= []).Add(Vector3.Distance(me.Positions[v], a0 + ax * t));
            }
        }
        var r = new float[m.Bones.Count];
        for (int b = 0; b < r.Length; b++)
            for (int i = 0; i < Bins; i++)
                if (lists[b * Bins + i] is { Count: >= 10 } l) { l.Sort(); r[b] = MathF.Max(r[b], l[(int)(l.Count * Outer)]); }
        return r;
    }

    /// THE CLEARANCE: a limb piece is sized
    /// around the bone so that, in every pose the clip check uses, the wearer's skin on that segment stays inside the
    /// piece's own inner surface, with <see cref="ClearM"/> to spare. Per quarter of the limb and per eighth around it
    /// (both in the segment bone's own frame, which the piece rides): the piece's inner surface there (the 5th percentile
    /// of its vertices' distance from the bone line) against the wearer's skin there in every pose, taken into the bone's
    /// rest frame. A quarter's scale is the one that clears 99% of those samples; never smaller than the wearer's rest limb over
    /// Link's, never more than Link's own piece (<see cref="MaxClear"/>). Between the quarters the scale is blended along the
    /// limb.
    static void Clearance(Size[] sizes, PreviewModel armour, PreviewModel wearer, PreviewModel link, IReadOnlyList<Matrix4x4[]> poses)
    {
        var axW = ClipCheck.Axes.Of(wearer);
        var bindW = wearer.Bones.Select(b => b.BindWorld).ToArray();
        var skins = poses.Select(w => { var k = new Matrix4x4[wearer.Bones.Count]; for (int b = 0; b < k.Length && b < w.Length; b++) k[b] = wearer.Bones[b].InverseBind * w[b]; return k; }).ToList();
        static float Q(List<float>? l, float q) { if (l is not { Count: >= 4 }) return float.NaN; l.Sort(); return l[Math.Min(l.Count - 1, (int)(l.Count * q))]; }
        int BinOf(float t) => Math.Clamp((int)(t * Bins), 0, Bins - 1);
        // (t along 0..1, sector around, distance) of a point in a bone frame whose line runs from j0 along ax (length len)
        static (float T, int S, float R) Polar(Vector3 p, Vector3 j0, Vector3 ax, float len)
        {
            var d = p - j0; float ta = Vector3.Dot(d, ax); var rad = d - ax * ta;
            var e1 = Vector3.Normalize(MathF.Abs(ax.Z) < 0.9f ? Vector3.UnitZ - ax * ax.Z : Vector3.UnitY - ax * ax.Y); var e2 = Vector3.Cross(ax, e1);
            float ang = MathF.Atan2(Vector3.Dot(rad, e2), Vector3.Dot(rad, e1));
            return (ta / len, Math.Clamp((int)((ang + MathF.PI) / (2 * MathF.PI) * Sectors), 0, Sectors - 1), rad.Length());
        }
        foreach (var part in sizes.Where(z => z.Length > 0).Select(z => z.Part).Distinct().ToList())
        {
            int sw = wearer.Bone(part), sa = armour.Bone(part);
            if (sw < 0 || sa < 0 || !Matrix4x4.Invert(armour.Bones[sa].BindWorld, out var invA) || !Matrix4x4.Invert(bindW[sw], out var invW)) continue;
            var one = sizes.First(z => z.Part == part && z.Length > 0);
            // the piece's inner surface, per quarter and eighth, in the bone's own frame
            var c0 = Vector3.Transform(one.Centre, invA); var c1 = Vector3.Transform(one.Centre + one.Axis * one.Length, invA);
            var axA = Vector3.Normalize(c1 - c0); float lenA = Vector3.Distance(c0, c1);
            var inner = new List<float>?[Bins * Sectors];
            foreach (var me in armour.Meshes)
                for (int v = 0; v < me.Positions.Length; v++)
                {
                    int d = ClipCheck.Dominant(me, v);
                    if (d < 0 || d >= sizes.Length || sizes[d].Part != part || sizes[d].Length <= 0) continue;
                    var (t, sct, r) = Polar(Vector3.Transform(me.Positions[v], invA), c0, axA, lenA);
                    if (t is < 0 or >= 1) continue;
                    (inner[BinOf(t) * Sectors + sct] ??= []).Add(r);
                }
            var innerR = inner.Select(l => Q(l, 0.05f)).ToArray();
            // the wearer's skin on the segment in every pose, in the same bone's rest frame
            var (w0, w1) = axW.Line(sw, bindW);
            var j0 = Vector3.Transform(w0, invW); var axL = Vector3.Normalize(Vector3.Transform(w1, invW) - j0); float lenW = Vector3.Distance(w0, w1);
            var need = new List<float>?[Bins];
            var seenW = new HashSet<Vector3>();
            foreach (var me in wearer.Meshes)
            {
                if (!me.Visible) continue;
                int inf = Math.Max(1, me.Influences);
                for (int v = 0; v < me.Positions.Length; v++)
                {
                    int dom = ClipCheck.Dominant(me, v);
                    if (axW.BoneOf(me, v) != sw || dom < 0 || ClipCheck.IsHandBone(wearer, dom) || !seenW.Add(me.Positions[v])) continue;
                    foreach (var (k, wp) in skins.Zip(poses))
                    {
                        Vector3 pos = default;
                        for (int i = 0; i < inf; i++) { int ix = v * inf + i; if (ix >= me.Weights.Length) break; float w = me.Weights[ix]; int b = me.Bones[ix]; if (w > 0 && b >= 0 && b < k.Length) pos += Vector3.Transform(me.Positions[v], k[b]) * w; }
                        if (!Matrix4x4.Invert(wp[sw], out var inv)) continue;
                        var (t, sct, r) = Polar(Vector3.Transform(pos, inv), j0, axL, lenW);
                        if (t is < 0 or >= 1) continue;
                        float ir = innerR[BinOf(t) * Sectors + sct];
                        if (float.IsFinite(ir) && ir > 0.005f) (need[BinOf(t)] ??= []).Add((r + ClearM) / ir);
                    }
                }
            }
            var at = new float[Bins]; var ok = new bool[Bins];
            for (int i = 0; i < Bins; i++)
            {
                float n = Q(need[i], Clears);
                if (!float.IsFinite(n)) continue;
                at[i] = Round(Math.Clamp(MathF.Max(n, one.Across), MinScale, MaxClear)); ok[i] = true;
                Trace?.Add($"{part} q{i}: {need[i]!.Count} posed samples need x{n:0.00} (rest x{one.Across:0.00}) -> x{at[i]:0.00}");
            }
            if (!ok.Any(x => x)) continue;
            for (int i = 0; i < Bins; i++)
                if (!ok[i]) { int j = Enumerable.Range(0, Bins).Where(j => ok[j]).OrderBy(j => Math.Abs(j - i)).First(); at[i] = at[j]; }
            for (int b = 0; b < sizes.Length; b++)
                if (sizes[b].Part == part && sizes[b].Length > 0) sizes[b] = sizes[b] with { AcrossAt = at, Across = at.Max() };
        }
    }

    /// A vertex sized by a limb's per-quarter scale (blended between the quarters' middles).
    static Vector3 Bend(in Size s, Vector3 p)
    {
        var d = p - s.Centre; float ta = Vector3.Dot(d, s.Axis); var rad = d - s.Axis * ta;
        float x = ta / s.Length * Bins - 0.5f; var a = s.AcrossAt!;
        float across = x <= 0 ? a[0] : x >= Bins - 1 ? a[Bins - 1] : a[(int)x] + (a[(int)x + 1] - a[(int)x]) * (x - (int)x);
        return s.Centre + s.Axis * (ta * s.Along) + rad * across;
    }

    /// Scales to whole hundredths: the same body measured from a model whose shapes were split or reordered (a rebuild
    /// of a fixed mod) gives the same armour bytes.
    static float Round(float x) => MathF.Round(x * 100) / 100;

    static bool Under(PreviewModel m, int b, int top) { for (int p = b; p >= 0; p = m.Bones[p].Parent) if (p == top) return true; return false; }
    static string? Ancestor(PreviewModel m, int b, string prefix)
    {
        for (int p = b; p >= 0; p = m.Bones[p].Parent) if (m.Bones[p].Name.StartsWith(prefix, StringComparison.Ordinal)) return m.Bones[p].Name;
        return null;
    }

    static Matrix4x4 Map(Size s)
    {
        if (s.Along == 1 && s.Across == 1) return Matrix4x4.Identity;
        var u = s.Axis; float d = s.Along - s.Across, r = s.Across;
        var m = new Matrix4x4(
            r + d * u.X * u.X, d * u.X * u.Y, d * u.X * u.Z, 0,
            d * u.Y * u.X, r + d * u.Y * u.Y, d * u.Y * u.Z, 0,
            d * u.Z * u.X, d * u.Z * u.Y, r + d * u.Z * u.Z, 0,
            0, 0, 0, 1);
        m.Translation = s.Centre - Vector3.Transform(s.Centre, m);
        return m;
    }

    /// Every vertex's sized place (per mesh), its sizing blended by the piece's bone weights smoothed over the piece
    /// (vertices at one place welded, neighbours by edge).
    internal static Vector3[][] Moves(PreviewModel armour, Size[] sizes, out float worst)
    {
        var map = sizes.Select(Map).ToArray();
        int nb = map.Length;
        var at0 = new int[armour.Meshes.Count]; int total = 0;
        for (int k = 0; k < at0.Length; k++) { at0[k] = total; total += armour.Meshes[k].Positions.Length; }
        var node = new int[total]; var cells = new Dictionary<(int, int, int), int>(); int nodes = 0;
        for (int k = 0; k < at0.Length; k++)
            foreach (var (p, v) in armour.Meshes[k].Positions.Select((p, v) => (p, v)))
            {
                var key = ((int)MathF.Round(p.X / WeldM), (int)MathF.Round(p.Y / WeldM), (int)MathF.Round(p.Z / WeldM));
                if (!cells.TryGetValue(key, out node[at0[k] + v])) cells[key] = node[at0[k] + v] = nodes++;
            }
        var wt = new float[nodes * nb];
        for (int k = 0; k < at0.Length; k++)
        {
            var me = armour.Meshes[k]; int inf = Math.Max(1, me.Influences);
            for (int v = 0; v < me.Positions.Length; v++)
                for (int i = 0; i < inf; i++)
                {
                    int at = v * inf + i;
                    if (at >= me.Weights.Length) break;
                    int b = me.Bones[at];
                    if (me.Weights[at] > 0 && b >= 0 && b < nb) wt[node[at0[k] + v] * nb + b] += me.Weights[at];
                }
        }
        for (int q = 0; q < nodes; q++)
        {
            float t = 0; for (int b = 0; b < nb; b++) t += wt[q * nb + b];
            if (t > 0) for (int b = 0; b < nb; b++) wt[q * nb + b] /= t;
        }
        var nbr = new HashSet<int>[nodes];
        for (int q = 0; q < nodes; q++) nbr[q] = [];
        for (int k = 0; k < at0.Length; k++)
        {
            var me = armour.Meshes[k];
            for (int t = 0; t + 2 < me.Indices.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = (int)me.Indices[t + e], b = (int)me.Indices[t + (e + 1) % 3];
                    if (a >= me.Positions.Length || b >= me.Positions.Length) continue;
                    int na = node[at0[k] + a], nbb = node[at0[k] + b];
                    if (na != nbb) { nbr[na].Add(nbb); nbr[nbb].Add(na); }
                }
        }
        var next = new float[wt.Length];
        for (int it = 0; it < SmoothPasses; it++)
        {
            for (int q = 0; q < nodes; q++)
            {
                int o = q * nb;
                if (nbr[q].Count == 0) { Array.Copy(wt, o, next, o, nb); continue; }
                float f = 0.5f / nbr[q].Count;
                for (int b = 0; b < nb; b++) next[o + b] = wt[o + b] * 0.5f;
                foreach (int u in nbr[q]) { int ou = u * nb; for (int b = 0; b < nb; b++) next[o + b] += wt[ou + b] * f; }
            }
            (wt, next) = (next, wt);
        }
        worst = 0;
        var res = new Vector3[armour.Meshes.Count][];
        for (int k = 0; k < at0.Length; k++)
        {
            var me = armour.Meshes[k];
            res[k] = (Vector3[])me.Positions.Clone();
            for (int v = 0; v < me.Positions.Length; v++)
            {
                int o = node[at0[k] + v] * nb;
                Vector3 acc = default; float ws = 0;
                for (int b = 0; b < nb; b++) { float w = wt[o + b]; if (w > 1e-6f) { acc += (sizes[b].AcrossAt != null ? Bend(sizes[b], me.Positions[v]) : Vector3.Transform(me.Positions[v], map[b])) * w; ws += w; } }
                if (ws <= 0) continue;
                var to = acc / ws;
                // a limb piece's own vertices (a cuff, a boot leg) take their limb's sizing alone: the hand's (or foot's)
                // smaller scale bled in by the smoothing pulled the cuff's wrist end in onto the forearm
                if (ClipCheck.Dominant(me, v) is int dv and >= 0 && dv < nb && sizes[dv].Length > 0)
                    to = sizes[dv].AcrossAt != null ? Bend(sizes[dv], me.Positions[v]) : Vector3.Transform(me.Positions[v], map[dv]);
                if (!float.IsFinite(to.X + to.Y + to.Z)) continue;
                worst = MathF.Max(worst, Vector3.Distance(to, me.Positions[v]));
                res[k][v] = to;
            }
        }
        return res;
    }
}
