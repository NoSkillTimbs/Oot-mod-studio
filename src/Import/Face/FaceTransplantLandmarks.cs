using System.Numerics;

namespace OotModStudio.Import.Face;

/// Where a face's features are, read from its mesh (model space: +Y up, +Z the way the face looks, +X its left):
/// eyes from the eye parts (or, with none, from the eye holes in the skin), nose tip, mouth, chin and the face's sides
/// from the skin's shape along the midline and across. The same reading runs on the import and on the donor game face,
/// so the pairs it gives (<see cref="Pairs"/>) mean the same spot on both. Nothing here reads a bone name: an imported
/// face often has no face bones at all (Dio has 10, none named like the game's).
public sealed class FaceLandmarks
{
    public Vector3 EyeL, EyeR, EyeInL, EyeOutL, EyeTopL, EyeBotL, EyeInR, EyeOutR, EyeTopR, EyeBotR;
    public Vector3 Bridge, NoseTip, MouthC, MouthL, MouthR, Chin, ChinBottom, Forehead, SideEyeL, SideEyeR, SideMouthL, SideMouthR;
    public string EyesFrom = "", MouthFrom = "";
    public List<string> Notes { get; } = [];

    public float Gap => MathF.Abs(EyeL.X - EyeR.X);
    public float MidX => (EyeL.X + EyeR.X) / 2;
    public float EyeY => (EyeL.Y + EyeR.Y) / 2;

    // ---- the face region (a rounded box in front view, in front of a depth plane): what is cut and what is taken
    public float Top, Bottom, HalfWidth, ZPlane;

    /// Shrinks the region about its centre by <paramref name="s"/> (the skin's own edge must stay outside it).
    public void Shrink(float s)
    {
        float c = CentreY, h = HalfHeight * s;
        Top = c + h; Bottom = c - h; HalfWidth *= s;
    }
    public float CentreY => (Top + Bottom) / 2;
    public float HalfHeight => (Top - Bottom) / 2;
    const float Power = 3;

    /// 0 at the region's centre, 1 on its outline (front view: a superellipse, so the brows' corners are inside).
    public float Rho(Vector3 p)
    {
        float x = MathF.Abs(p.X - MidX) / HalfWidth, y = MathF.Abs(p.Y - CentreY) / HalfHeight;
        return MathF.Pow(MathF.Pow(x, Power) + MathF.Pow(y, Power), 1 / Power);
    }

    public bool Inside(Vector3 p, float scale = 1, float deeper = 0) => Rho(p) <= scale && p.Z >= ZPlane - deeper;

    /// The outline point at angle <paramref name="a"/> (radians, 0 = the face's left), at <paramref name="scale"/>.
    public Vector2 OutlineXY(float a, float scale)
    {
        float c = MathF.Cos(a), s = MathF.Sin(a);
        return new Vector2(MidX + scale * HalfWidth * MathF.Sign(c) * MathF.Pow(MathF.Abs(c), 2 / Power),
                           CentreY + scale * HalfHeight * MathF.Sign(s) * MathF.Pow(MathF.Abs(s), 2 / Power));
    }

    /// Points of the skin along the outline at <see cref="OutlineScale"/> (filled by <see cref="Find"/>).
    public Vector3[] Outline = [];
    public const int OutlineCount = 20;
    public const float OutlineScale = 0.93f;

    /// The landmark pairs the warp uses, by name, in a fixed order.
    public IEnumerable<(string Name, Vector3 P)> Pairs()
    {
        yield return ("EyeL", EyeL); yield return ("EyeR", EyeR);
        yield return ("EyeInL", EyeInL); yield return ("EyeOutL", EyeOutL); yield return ("EyeTopL", EyeTopL); yield return ("EyeBotL", EyeBotL);
        yield return ("EyeInR", EyeInR); yield return ("EyeOutR", EyeOutR); yield return ("EyeTopR", EyeTopR); yield return ("EyeBotR", EyeBotR);
        yield return ("Bridge", Bridge); yield return ("NoseTip", NoseTip);
        yield return ("MouthC", MouthC); yield return ("MouthL", MouthL); yield return ("MouthR", MouthR);
        yield return ("Chin", Chin); yield return ("ChinBottom", ChinBottom); yield return ("Forehead", Forehead);
        yield return ("SideEyeL", SideEyeL); yield return ("SideEyeR", SideEyeR); yield return ("SideMouthL", SideMouthL); yield return ("SideMouthR", SideMouthR);
        for (int i = 0; i < Outline.Length; i++) yield return ($"Outline{i}", Outline[i]);
    }

    /// The face's proportions in eye gaps (so a big face and a small one compare): what the donor choice matches.
    public Dictionary<string, float> Measures() => new()
    {
        ["eye height (eyes to chin)"] = (EyeY - ChinBottom.Y) / Gap,
        ["eyes to mouth"] = (EyeY - MouthC.Y) / Gap,
        ["nose length"] = (EyeY - NoseTip.Y) / Gap,
        ["face width"] = (SideEyeL.X - SideEyeR.X) / Gap,
        ["chin (mouth to chin)"] = (MouthC.Y - ChinBottom.Y) / Gap,
        ["eye size"] = ((EyeOutL.X - EyeInL.X) + (EyeInR.X - EyeOutR.X)) / 2 / Gap,
    };

    public string Describe() =>
        $"eye gap {Gap * 100:F1} cm; " + string.Join(", ", Measures().Select(kv => $"{kv.Key} {kv.Value:F2}")) + $"; eyes from {EyesFrom}, mouth from {MouthFrom}";

    /// Hints a donor's own rig gives (its lips): the mouth line and corners. The import gets none.
    public sealed record Hints(float? MouthY, float? MouthHalfWidth);

    /// Reads the landmarks. <paramref name="skin"/>: the welded skin vertices (the face's skin piece);
    /// <paramref name="eyeL"/>/<paramref name="eyeR"/>: the eye parts' welded vertices (empty: eye holes are looked for);
    /// <paramref name="mouthRatio"/>: mouth half-width in eye gaps when the mesh doesn't show the mouth's corners.
    public static FaceLandmarks? Find(FaceSurface s, IReadOnlyList<(int A, int B, int C)> skinTris, IReadOnlyCollection<int> eyeL, IReadOnlyCollection<int> eyeR,
                                      Hints? hints, float mouthRatio, List<string> log)
    {
        var lm = new FaceLandmarks();
        var skinIds = skinTris.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct().ToArray();
        var normals = FaceSurface.Normals(s.Pos.Count, s.Pos, skinTris);
        Vector3 P(int i) => s.Pos[i];

        // ---- eyes: the eye parts, else the two holes in the skin that mirror each other
        List<int> el = eyeL.ToList(), er = eyeR.ToList();
        lm.EyesFrom = "the eye parts";
        if (el.Count == 0 || er.Count == 0)
        {
            var loops = FaceSurface.Loops(FaceSurface.OpenEdges(skinTris)).Where(l => l.Count >= 6).ToList();
            (List<int>, List<int>)? best = null; float bestScore = float.MaxValue;
            foreach (var a in loops)
                foreach (var b in loops)
                {
                    var ca = Centre(a, s.Pos); var cb = Centre(b, s.Pos);
                    float gap = ca.X - cb.X;
                    if (gap < 0.025f || gap > 0.2f) continue;
                    if (MathF.Abs(ca.X + cb.X) > 0.25f * gap || MathF.Abs(ca.Y - cb.Y) > 0.15f * gap || MathF.Abs(ca.Z - cb.Z) > 0.25f * gap) continue;
                    float size = Extent(a, s.Pos).X;
                    if (size < 0.15f * gap || size > 0.8f * gap) continue;
                    float score = MathF.Abs(ca.X + cb.X) + MathF.Abs(ca.Y - cb.Y);
                    if (score < bestScore) { bestScore = score; best = (a, b); }
                }
            if (best is not { } eb) { log.Add("landmarks: no eye parts and no pair of eye holes in the skin; the face can't be read"); return null; }
            (el, er) = eb; lm.EyesFrom = "the eye holes in the skin";
        }
        void Eye(List<int> ids, bool left, out Vector3 c, out Vector3 inner, out Vector3 outer, out Vector3 top, out Vector3 bot)
        {
            var lo = ids.Select(P).Aggregate(new Vector3(1e9f), Vector3.Min); var hi = ids.Select(P).Aggregate(new Vector3(-1e9f), Vector3.Max);
            c = new Vector3((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, hi.Z);
            var pts = ids.Select(P).Where(p => p.Z >= (lo.Z + hi.Z) / 2).ToList();     // the front half (a whole eyeball's back is no use)
            if (pts.Count == 0) pts = ids.Select(P).ToList();
            var minX = pts.MinBy(p => p.X); var maxX = pts.MaxBy(p => p.X);
            inner = left ? minX : maxX; outer = left ? maxX : minX;
            top = pts.MaxBy(p => p.Y); bot = pts.MinBy(p => p.Y);
        }
        Eye(el, true, out lm.EyeL, out lm.EyeInL, out lm.EyeOutL, out lm.EyeTopL, out lm.EyeBotL);
        Eye(er, false, out lm.EyeR, out lm.EyeInR, out lm.EyeOutR, out lm.EyeTopR, out lm.EyeBotR);
        if (lm.EyeL.X < lm.EyeR.X) { log.Add("landmarks: the left eye is on the right; the face isn't facing +Z"); return null; }
        float g = lm.Gap, mid = lm.MidX, eyeY = lm.EyeY, eyeZ = (lm.EyeL.Z + lm.EyeR.Z) / 2;

        // the skin's front-most point in a window of the front view (null: none there)
        Vector3? Front(float x0, float x1, float y0, float y1, float minNz = -2)
        {
            Vector3? best = null;
            foreach (int i in skinIds)
            {
                var p = P(i);
                if (p.X < x0 || p.X > x1 || p.Y < y0 || p.Y > y1 || normals[i].Z < minNz) continue;
                if (best == null || p.Z > best.Value.Z) best = p;
            }
            return best;
        }

        lm.Bridge = Front(mid - 0.12f * g, mid + 0.12f * g, eyeY - 0.15f * g, eyeY + 0.15f * g) ?? new Vector3(mid, eyeY, eyeZ);
        lm.NoseTip = Front(mid - 0.2f * g, mid + 0.2f * g, eyeY - 1.3f * g, eyeY - 0.2f * g) ?? new Vector3(mid, eyeY - 0.6f * g, eyeZ + 0.3f * g);

        // ---- the midline profile from the nose down, as far as the skin goes (front-most point per step)
        var profile = new List<(Vector3 P, Vector3 N)>();
        float step = 0.05f * g;
        for (float y = lm.NoseTip.Y - step; y > eyeY - 4f * g; y -= step)
        {
            int bi = -1; float bz = float.MinValue;
            foreach (int i in skinIds)
            {
                var p = P(i);
                if (MathF.Abs(p.X - mid) > 0.15f * g || p.Y > y + step / 2 || p.Y <= y - step / 2) continue;
                if (p.Z > bz) { bz = p.Z; bi = i; }
            }
            if (bi < 0) { if (profile.Count > 6) break; continue; }
            profile.Add((P(bi), normals[bi]));
        }
        // the lips and chin are the forward bump under the nose; the chin's bottom is where the profile falls back
        // under the jaw towards the neck (a quarter of an eye gap behind the bump)
        int k0 = profile.FindIndex(q => q.P.Y < lm.NoseTip.Y - 0.3f * g);
        if (k0 < 0 || profile.Count - k0 < 4) { log.Add($"landmarks: the skin below the nose is too short to read ({profile.Count} steps)"); return null; }
        float mz = float.MinValue; int bottomK = k0;
        for (int k = k0; k < profile.Count; k++)
        {
            if (profile[k].P.Z > mz) mz = profile[k].P.Z;
            if (profile[k].P.Z < mz - 0.25f * g) break;
            bottomK = k;
        }
        lm.ChinBottom = profile[bottomK].P;
        lm.Chin = profile.Skip(k0 + (bottomK - k0) / 2).Take(bottomK - k0 - (bottomK - k0) / 2 + 1).MaxBy(q => q.P.Z).P;

        // ---- mouth: a rig hint (donor), else a hole in the skin on the midline, else a notch in the profile, else
        // the usual share of the nose-to-chin height
        float? mouthY = null, half = null;
        if (hints?.MouthY is { } hy) { mouthY = hy; half = hints.MouthHalfWidth; lm.MouthFrom = "its lip bones"; }
        if (mouthY == null)
        {
            foreach (var l in FaceSurface.Loops(FaceSurface.OpenEdges(skinTris)).Where(l => l.Count >= 6))
            {
                var c = Centre(l, s.Pos); var e = Extent(l, s.Pos);
                if (MathF.Abs(c.X - mid) > 0.12f * g || c.Y > lm.NoseTip.Y - 0.1f * g || c.Y < lm.ChinBottom.Y || e.X > 1.6f * g || e.X < 0.2f * g) continue;
                mouthY = c.Y; half = e.X / 2; lm.MouthFrom = "the mouth opening in the skin"; break;
            }
        }
        if (mouthY == null)
        {
            // depth below the straight line from the nose tip to the chin
            var a = lm.NoseTip; var b = lm.Chin;
            float bestD = 0.03f * g; int at = -1;
            for (int k = 1; k < profile.Count; k++)
            {
                var p = profile[k].P;
                if (p.Y >= a.Y - 0.15f * g || p.Y <= b.Y) continue;
                float t = (a.Y - p.Y) / Math.Max(1e-6f, a.Y - b.Y);
                float d = a.Z + (b.Z - a.Z) * t - p.Z;
                if (d > bestD) { bestD = d; at = k; }
            }
            if (at >= 0) { mouthY = profile[at].P.Y; lm.MouthFrom = "the notch between the lips"; }
        }
        if (mouthY == null) { mouthY = lm.NoseTip.Y - 0.38f * (lm.NoseTip.Y - lm.ChinBottom.Y); lm.MouthFrom = "the usual share of nose-to-chin"; }
        half ??= mouthRatio * g;
        lm.MouthC = Front(mid - 0.1f * g, mid + 0.1f * g, mouthY.Value - 0.08f * g, mouthY.Value + 0.08f * g) ?? new Vector3(mid, mouthY.Value, lm.Chin.Z);
        lm.MouthL = Front(mid + half.Value - 0.1f * g, mid + half.Value + 0.1f * g, mouthY.Value - 0.1f * g, mouthY.Value + 0.1f * g) ?? lm.MouthC + new Vector3(half.Value, 0, -0.1f * g);
        lm.MouthR = Front(mid - half.Value - 0.1f * g, mid - half.Value + 0.1f * g, mouthY.Value - 0.1f * g, mouthY.Value + 0.1f * g) ?? lm.MouthC - new Vector3(half.Value, 0, 0.1f * g);
        lm.Forehead = Front(mid - 0.15f * g, mid + 0.15f * g, eyeY + 0.65f * g, eyeY + 0.9f * g) ?? new Vector3(mid, eyeY + 0.8f * g, eyeZ);

        // ---- the face's sides: as far out as the skin still faces forward
        Vector3 Side(float y, float sign)
        {
            Vector3? best = null;
            foreach (int i in skinIds)
            {
                var p = P(i);
                if (MathF.Abs(p.Y - y) > 0.15f * g || (p.X - mid) * sign <= 0 || normals[i].Z < 0.35f || p.Z < eyeZ - 1.2f * g) continue;
                if (best == null || (p.X - mid) * sign > (best.Value.X - mid) * sign) best = p;
            }
            return best ?? new Vector3(mid + sign * g, y, eyeZ - 0.3f * g);
        }
        lm.SideEyeL = Side(eyeY - 0.2f * g, 1); lm.SideEyeR = Side(eyeY - 0.2f * g, -1);
        lm.SideMouthL = Side(mouthY.Value, 1); lm.SideMouthR = Side(mouthY.Value, -1);

        // ---- the region: from above the brows to under the chin, across the forward-facing cheeks
        lm.Top = eyeY + 0.85f * g;
        lm.Bottom = lm.ChinBottom.Y - 0.04f * g;
        lm.HalfWidth = 0.95f * Math.Min((lm.SideEyeL.X - lm.SideEyeR.X) / 2, Math.Max((lm.SideMouthL.X - lm.SideMouthR.X) / 2, 0.8f * g) * 1.25f);
        lm.ZPlane = Math.Min(lm.EyeL.Z, lm.EyeR.Z) - 0.75f * g;
        lm.PlaceOutline(s, skinIds);
        return lm;
    }


    /// The skin points along the outline (at <see cref="OutlineScale"/>): again after the region is shrunk.
    public void PlaceOutline(FaceSurface s, IReadOnlyCollection<int> skinIds)
    {
        Outline = new Vector3[OutlineCount];
        for (int k = 0; k < OutlineCount; k++)
        {
            var xy = OutlineXY(2 * MathF.PI * k / OutlineCount, OutlineScale);
            Vector3? best = null; float bd = float.MaxValue;
            foreach (int i in skinIds)
            {
                var p = s.Pos[i];
                if (p.Z < ZPlane) continue;
                float d = Vector2.Distance(new Vector2(p.X, p.Y), xy);
                // front-most of the skin within reach of the spot, else the nearest
                float score = d < 0.08f * Gap ? -p.Z : d + 10;
                if (score < bd) { bd = score; best = p; }
            }
            Outline[k] = best ?? new Vector3(xy, (EyeL.Z + EyeR.Z) / 2);
        }
    }

    static Vector3 Centre(List<int> ids, IReadOnlyList<Vector3> pos) => ids.Aggregate(Vector3.Zero, (a, i) => a + pos[i]) / Math.Max(1, ids.Count);
    static Vector3 Extent(List<int> ids, IReadOnlyList<Vector3> pos) =>
        ids.Select(i => pos[i]).Aggregate(new Vector3(-1e9f), Vector3.Max) - ids.Select(i => pos[i]).Aggregate(new Vector3(1e9f), Vector3.Min);
}
