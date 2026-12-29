using System.Numerics;
using OotModStudio.Import.Source;

namespace OotModStudio.Import.Rig;

/// A skeleton for a figure that came without one (an .obj, a statue, a ripped scene): the body is read from its shape, in
/// little cubes. Hands are the ends furthest out at the sides, feet the ends at the floor; from each the limb is followed
/// inwards, ring by ring, to where it joins the body, so any pose with the limbs clear of the body will do. The skin is
/// given to the limbs by the same cubes, never by plain distance: a hand beside the hip stays a hand.
public static class AutoRig
{
    const int K = MeshData.MaxInfluences, N = 72;   // cubes over the height

    /// Gives the model bones and weights; false when its shape isn't a standing figure with two arms (nothing is changed).
    /// <param name="jointsOnly">just the bones: for a look at where the joints are (<see cref="ShapeReview"/>)</param>
    public static bool Apply(SourceModel m, bool jointsOnly = false) => Read(m, jointsOnly) || PartRig.Apply(m, jointsOnly) || Turned(m, jointsOnly);

    /// The same again for a figure that stands sideways in its file, turned to face front; and by its parts' names.
    static bool Turned(SourceModel m, bool jointsOnly)
    {
        if (m.Bones.Count > 0 || m.Meshes.Count == 0) return false;
        if (jointsOnly)
        {
            // only looked at: the model is turned and straightened when it gets its bones, so these joints are where they'll be
            var copy = new SourceModel { File = m.File }; copy.Meshes.AddRange(m.Meshes.Select(x => new MeshData { Name = x.Name, Positions = [.. x.Positions], Indices = x.Indices }));
            if (!Turned(copy, false)) return false; m.Bones.AddRange(copy.Bones); return true;
        }
        if (FrontTurn.Of(m) is not { } side) return NamedRig.Apply(m);
        if (side.Turn is not { } turn) { m.Warnings.Add("the model seems to stand sideways in its file; turn it to face front in your 3D program if it does"); return NamedRig.Apply(m); }
        SourceRepair.Rotate(m, turn); m.Warnings.Add("the model stood sideways in its file; it was turned to face front");
        return Read(m, false) || PartRig.Apply(m) || NamedRig.Apply(m);
    }

    /// Where an arm's rings, followed in from <paramref name="from"/>, open into the body: suddenly far thicker, or over the middle; -1: nowhere.
    static int Opens(List<(Vector3 C, float R, float In, List<int> All)> rings, int from, float h)
    {
        for (int k = from + 2; k < rings.Count; k++)
        {
            int n = Math.Min(k - from, 8); float thick = rings.Skip(k - n).Take(n).Select(r => r.R).Order().ElementAt(n / 2);
            if (rings[k].In < 0.02f * h || k >= from + 4 && rings[k].R > MathF.Max(1.9f * thick, 0.07f * h) && rings[k].R > rings[k - 1].R) return k;
        }
        return -1;
    }

    static float Reach(List<(Vector3 C, float R, float In, List<int> All)> rings, int end) => Enumerable.Range(1, Math.Max(0, end - 1)).Sum(k => Vector3.Distance(rings[k].C, rings[k - 1].C));

    /// The first ring behind an opening that closes again far out from the body, as a hand does and a body doesn't; 0: it doesn't.
    static int PastHand(List<(Vector3 C, float R, float In, List<int> All)> rings, int open, float far)
    {
        for (int k = open; k + 1 < rings.Count && rings[k].In > 0.5f * far; k++) if (rings[k + 1].R < 0.8f * rings[k].R) return k + 1;
        return 0;
    }

    /// The wrist behind spread fingers: slice by slice from outside, the first place after the hand's widest that is about as thin as any.
    static Vector3 Narrow(List<Vector3> points, float cx, int side, float c)
    {
        var slices = points.GroupBy(p => (int)(side * (p.X - cx) / c)).OrderByDescending(g => g.Key).Select(g => (Lo: g.Aggregate(Vector3.Min), Hi: g.Aggregate(Vector3.Max))).ToList();
        float Span(int k) { var d = slices[k].Hi - slices[k].Lo; return MathF.Sqrt(d.Y * d.Y + d.Z * d.Z); }
        int wide = Enumerable.Range(0, slices.Count).MaxBy(Span); float thin = Enumerable.Range(wide, slices.Count - wide).Min(Span);
        int at = Enumerable.Range(wide, slices.Count - wide).First(k => Span(k) <= 1.4f * thin); return (slices[at].Lo + slices[at].Hi) / 2;
    }

    static bool Read(SourceModel m, bool jointsOnly)
    {
        if (m.Bones.Count > 0 || m.Meshes.Count == 0 || m.TriangleCount == 0) return false;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        bool Shown(MeshData x) => !m.LooseParts.ContainsKey(m.ObjectOf(x.Name));   // what it holds says nothing about its arms
        foreach (var x in m.Meshes.Where(Shown)) foreach (var p in x.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        // lying on its back: up is +Z in the file
        if (hi.Z - lo.Z > 2.2f * (hi.Y - lo.Y) && hi.Z - lo.Z > 0.8f * (hi.X - lo.X))
        {
            if (jointsOnly) return false;
            var r = SourceRepair.Turn(Vector3.UnitZ, Vector3.UnitY); SourceRepair.Rotate(m, r);
            if (Read(m, false)) { m.Warnings.Add("the model was lying down in its file; it was stood up"); return true; }
            Matrix4x4.Invert(r, out var back); SourceRepair.Rotate(m, back); return false;
        }
        float tall = hi.Y - lo.Y; if (!(tall > 1e-6f) || hi.X - lo.X > 4 * tall) return false;
        float c = tall / N;
        (int X, int Y, int Z) At(Vector3 p) => ((int)MathF.Floor((p.X - lo.X) / c), (int)MathF.Floor((p.Y - lo.Y) / c), (int)MathF.Floor((p.Z - lo.Z) / c));

        // ---- 1. the cubes the surface passes through, with the mean of it in each
        var cube = new Dictionary<(int, int, int), int>(); var mid = new List<Vector3>(); var hits = new List<int>();
        foreach (var x in m.Meshes.Where(Shown))
            for (int t = 0; t < x.TriangleCount; t++)
            {
                Vector3 a = x.Positions[x.Indices[t * 3]], b = x.Positions[x.Indices[t * 3 + 1]], d = x.Positions[x.Indices[t * 3 + 2]];
                int n = Math.Clamp((int)MathF.Ceiling(MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, d), Vector3.Distance(d, a))) / (c * 0.7f)), 1, 120);
                for (int u = 0; u <= n; u++)
                    for (int v = 0; v + u <= n; v++)
                    {
                        var p = a + (b - a) * ((float)u / n) + (d - a) * ((float)v / n); var key = At(p);
                        if (!cube.TryGetValue(key, out int i)) { cube[key] = i = mid.Count; mid.Add(Vector3.Zero); hits.Add(0); }
                        mid[i] += p; hits[i]++;
                    }
            }
        int count = mid.Count; for (int i = 0; i < count; i++) mid[i] /= hits[i];
        var near = new List<int>[count];
        foreach (var ((x, y, z), i) in cube)
        {
            near[i] = [];
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                if ((dx | dy | dz) != 0 && cube.TryGetValue((x + dx, y + dy, z + dz), out int j)) near[i].Add(j);
        }
        // loose pieces are bridged to the body at their nearest cube, so every cube has a way to it
        var mass = new int[count]; Array.Fill(mass, -1); var masses = new List<List<int>>();
        for (int i = 0; i < count; i++)
        {
            if (mass[i] >= 0) continue;
            var l = new List<int> { i }; mass[i] = masses.Count;
            for (int q = 0; q < l.Count; q++) foreach (int j in near[l[q]]) if (mass[j] < 0) { mass[j] = masses.Count; l.Add(j); }
            masses.Add(l);
        }
        var body = masses.OrderByDescending(l => l.Count).First(); bool[] inBody = new bool[count]; foreach (int i in body) inBody[i] = true;
        foreach (var l in masses.Where(l => l != body && l.Count > 0.02f * count).OrderByDescending(l => l.Count))
        {
            // close by (arms that end inside a sleeve): part of the figure; far off: not
            var (D, A, Z) = l.SelectMany(i => body.Where((_, k) => k % 2 == 0).Select(j => (D: Vector3.DistanceSquared(mid[i], mid[j]), A: i, Z: j))).MinBy(x => x.D);
            if (MathF.Sqrt(D) > 4 * c) continue;
            near[A].Add(Z); near[Z].Add(A); foreach (int i in l) inBody[i] = true;
        }
        var use = Enumerable.Range(0, count).Where(i => inBody[i]).ToList();

        // ---- 2. the middle, and whether the sides mirror each other
        float floor = use.Min(i => mid[i].Y), top = use.Max(i => mid[i].Y), h = top - floor;
        if (h < 0.5f * tall) return false;
        float left = use.Max(i => mid[i].X), right = use.Min(i => mid[i].X);
        float best = -1, cx = 0;
        for (float s = -6; s <= 6; s += 0.5f)
        {
            float x0 = (left + right) / 2 + s * c; int ok = 0;
            foreach (int i in use) { var (x, y, z) = At(new(2 * x0 - mid[i].X, mid[i].Y, mid[i].Z)); if (Enumerable.Range(-1, 3).Any(a => cube.ContainsKey((x + a, y, z)) || cube.ContainsKey((x, y, z + a)))) ok++; }
            if ((float)ok / use.Count > best + 0.002f) { best = (float)ok / use.Count; cx = x0; }
        }
        if (best < 0.6f) return false;
        Dictionary<int, float> Walk(IEnumerable<int> from)
        {
            var d = new Dictionary<int, float>(); var q = new PriorityQueue<int, float>();
            foreach (int i in from) { d[i] = 0; q.Enqueue(i, 0); }
            while (q.TryDequeue(out int i, out float di))
            {
                if (di > d[i]) continue;
                foreach (int j in near[i]) { float dj = di + Vector3.Distance(mid[i], mid[j]); if (!d.TryGetValue(j, out float o) || dj < o - 1e-6f) { d[j] = dj; q.Enqueue(j, dj); } }
            }
            return d;
        }

        // ---- 3. arms: from the outermost end inwards until the ring opens into the body
        var arm = new Dictionary<int, (float D, int Side)>(); var arms = new List<(int Side, Vector3 Shoulder, Vector3 Elbow, Vector3 Wrist, Vector3 Tip)>();
        foreach (int side in new[] { 1, -1 })
        {
            float U(int i) => side * (mid[i].X - cx);
            var up = use.Where(i => mid[i].Y > floor + 0.2f * h && mid[i].Y < floor + 0.97f * h).ToList(); if (up.Count == 0) return false;
            float far = up.Max(U); if (far < 0.12f * h) return false;
            var d = Walk(up.Where(i => U(i) > far - 1.5f * c).ToList());
            var rings = new List<(Vector3 C, float R, float In, List<int> All)>();
            for (int k = 0; k < 80; k++)
            {
                float a = k * 1.5f * c, b = a + 1.5f * c;
                var r = use.Where(i => d.TryGetValue(i, out float x) && x >= a && x < b).ToList(); if (r.Count == 0) break;
                var lo2 = r.Select(i => mid[i]).Aggregate(Vector3.Min); var hi2 = r.Select(i => mid[i]).Aggregate(Vector3.Max); var at = (lo2 + hi2) / 2;
                rings.Add((at, (hi2 - lo2).Length() / 2, r.Min(U), r));
            }
            // thickness of the arm: the middle of what lies outside; it ends where a ring is suddenly far thicker or over the middle
            int hand = 0, end = Opens(rings, 0, h); float reach = Reach(rings, end);
            // that near the fingertip it was the hand, its fingers spread: on from where it is thin again
            if (end >= 0 && (end < 4 || reach < 0.12f * h)) { hand = PastHand(rings, end, far); end = hand > 0 ? Opens(rings, hand, h) : -1; reach = Reach(rings, end); }
            if (end < hand + 4 || reach < 0.12f * h) return false;
            Vector3 Along(float f) { float w = f * reach; for (int k = 1; k < end; k++) { float s = Vector3.Distance(rings[k].C, rings[k - 1].C); if (w <= s) return Vector3.Lerp(rings[k - 1].C, rings[k].C, s > 0 ? w / s : 0); w -= s; } return rings[end - 1].C; }
            // the wrist: the thinnest ring a fifth to two fifths up from the fingertips; none thinner, a quarter
            int from = Math.Max(Math.Max(1, hand), (int)(end * 0.16f)), to = Math.Max(from + 1, (int)(end * 0.42f));
            float Even(int k) => (rings[Math.Max(0, k - 1)].R + 2 * rings[k].R + rings[Math.Min(end - 1, k + 1)].R) / 4;   // the cubes make single rings jump
            float thin = Enumerable.Range(from, to - from).Min(Even);
            int wr = Enumerable.Range(from, to - from).MinBy(k => Even(k) / thin + 1.5f * MathF.Abs((float)k / end - 0.25f));   // of an even forearm, where a hand usually starts
            float palm = rings.Take(wr).Select(r => r.R).DefaultIfEmpty(0).Max();
            var wrist = palm > 1.15f * Even(wr) ? rings[wr].C : Along(0.25f);
            if (hand > 0) wrist = Narrow(up.Select(i => mid[i]).Where(p => side * (p.X - cx) > rings[hand].In).ToList(), cx, side, c);
            var shoulder = rings[end - 1].C;
            // a hanging arm meets the body at the armpit: the shoulder is a little above
            var way = rings[end - 1].C - rings[Math.Max(0, end - 6)].C; if (way.Length() > 1e-6f && way.Y > 0) shoulder.Y += 0.06f * h * way.Y / way.Length();
            for (int k = 0; k < end; k++) foreach (int i in rings[k].All) arm.TryAdd(i, (d[i], side));
            // the bend, where the arm is furthest from a straight line; a straight arm bends half way
            float wristAt = 0; for (int k = 1; k < end && Vector3.Distance(rings[k].C, wrist) > c; k++) wristAt += Vector3.Distance(rings[k].C, rings[k - 1].C);
            var elbow = hand > 0 ? rings.Take(end).Select(r => r.C).MinBy(p => Vector3.Distance(p, (wrist + shoulder) / 2)) : Along((wristAt / reach + 1) / 2);
            arms.Add((side, shoulder, elbow, wrist, rings[0].C));
        }
        // one long and one short arm (pointing at the viewer, a cannon): mirrored shoulders at least
        float sy = arms.Average(a => a.Shoulder.Y);
        if (arms.Max(a => a.Shoulder.Y) - arms.Min(a => a.Shoulder.Y) > 0.2f * h) return false;

        // ---- 4. legs: the lowest height where the two sides meet
        var trunk = use.Where(i => !arm.ContainsKey(i)).ToList();
        var level = trunk.GroupBy(i => (int)((mid[i].Y - floor) / c)).ToDictionary(g => g.Key, g => g.ToList());
        int crotch = -1, most = (int)(0.62f * h / c);
        for (int y = 1; y < most; y++)
            if (level.TryGetValue(y, out var l) && l.Any(i => MathF.Abs(mid[i].X - cx) < 0.9f * c) && level.GetValueOrDefault(y + 1)?.Any(i => MathF.Abs(mid[i].X - cx) < 0.9f * c) == true) { crotch = y; break; }
        bool robe = crotch < 0.12f * h / c;   // a skirt to the floor: legs at the usual places
        float hipY = robe ? floor + MathF.Min(0.48f * h, (sy - floor) * 0.6f) : floor + crotch * c;
        // thighs that touch, or a skirt, hide where the legs part: on a figure of a person's build no lower than a person's
        bool person = !robe && (hi.Y - sy) < 0.28f * h && arms.Max(a => Vector3.Distance(a.Shoulder, a.Tip)) < 0.5f * h && hipY - floor > 0.25f * (sy - floor);
        float joint = hipY + 0.045f * h; if (person) joint = MathF.Max(joint, floor + 0.6f * (sy - floor));
        var feet = new List<(int Side, Vector3 Hip, Vector3 Knee, Vector3 Ankle, Vector3 Toe)>(); float front = 0;
        float foot = Math.Clamp(0.22f * (hipY - floor), 1.5f * c, 0.06f * h);
        foreach (int side in new[] { 1, -1 })
        {
            Vector3 Mid(float y0, float y1) { var l = trunk.Where(i => mid[i].Y >= y0 && mid[i].Y <= y1 && side * (mid[i].X - cx) > 0).Select(i => mid[i]).ToList(); return l.Count == 0 ? new(float.NaN) : (l.Aggregate(Vector3.Min) + l.Aggregate(Vector3.Max)) / 2; }
            var ankle = Mid(floor + foot, floor + foot + 2.5f * c); var sole = trunk.Where(i => mid[i].Y < floor + foot && side * (mid[i].X - cx) > 0).Select(i => mid[i]).ToList();
            var hip = Mid(hipY - 3 * c, hipY); if (float.IsNaN(ankle.X) || float.IsNaN(hip.X) || sole.Count == 0) return false;
            if (robe) { hip = new(cx + side * 0.055f * h, hipY, hip.Z); ankle = new(cx + side * 0.05f * h, floor + 0.045f * h, hip.Z); }
            hip.Y = joint; ankle.Y = floor + foot + c;
            float ahead = sole.Max(p => p.Z) - ankle.Z, behind = ankle.Z - sole.Min(p => p.Z); if (!robe) front += ahead - behind;
            var knee = robe ? (hip + ankle) / 2 : Mid((hip.Y + ankle.Y) / 2 - c, (hip.Y + ankle.Y) / 2 + c); if (float.IsNaN(knee.X)) knee = (hip + ankle) / 2; knee.Y = (hip.Y + ankle.Y) / 2;
            // a foot as high as the ankle was looked for: the middle of the foot, far ahead of the leg; the ankle is under the knee
            float lean = ankle.Z - knee.Z, sit = (sole.Max(p => p.Z) + sole.Min(p => p.Z)) / 2 - knee.Z;
            if (!robe && MathF.Abs(lean) > 0.5f * (knee.Y - ankle.Y) && sit * MathF.Sign(lean) > 0.6f * MathF.Abs(lean)) { ankle.Z = knee.Z; ahead = sole.Max(p => p.Z) - ankle.Z; }
            feet.Add((side, hip, knee, ankle, new(ankle.X, floor + 0.3f * foot, ahead)));
        }
        // the toes point forwards; legs lost under a belly say nothing, and nearly every file faces +Z
        int face = !robe && hipY - floor > 0.2f * h && front < -0.05f * h ? -1 : 1;

        float legTop = joint - 0.045f * h;
        // ---- 5. the trunk: hips, two spines, the neck at the narrowest place over the shoulders
        Vector3 Core(float y) { var l = trunk.Where(i => MathF.Abs(mid[i].Y - y) < 1.5f * c).Select(i => mid[i]).ToList(); return l.Count == 0 ? new(cx, y, 0) : new(cx, y, (l.Min(p => p.Z) + l.Max(p => p.Z)) / 2); }
        float Wide(int y) => level.TryGetValue(y, out var l) ? l.Where(i => MathF.Abs(mid[i].X - cx) < 0.3f * h).Select(i => MathF.Abs(mid[i].X - cx)).DefaultIfEmpty(9 * h).Max() : 9 * h;
        int s0 = (int)((sy - floor) / c) + 1, s1 = Math.Max(s0 + 2, (int)(s0 + 0.45f * (N - s0)));
        int neckAt = Enumerable.Range(s0, s1 - s0).MinBy(Wide); float above = Enumerable.Range(neckAt + 1, Math.Max(1, (int)(h / c) - neckAt)).Select(y => Wide(y) is var w && w < 9 * h ? w : 0).DefaultIfEmpty(0).Max();
        float neckY = above > 1.15f * Wide(neckAt) ? floor + neckAt * c : sy + 0.04f * h;
        float pelvis = joint + 0.015f * h; if (neckY < pelvis + 0.12f * h) pelvis = MathF.Max(legTop, neckY - 0.12f * h);

        // ---- 6. the bones, named as anybody would name them
        void Bone(string name, string? parent, Vector3 p) => m.Bones.Add(new SourceBone { Name = name, Parent = parent == null ? -1 : m.Bones.FindIndex(b => b.Name == parent), BindWorld = Matrix4x4.CreateTranslation(p) });
        var spine1 = Core(pelvis + 0.3f * (neckY - pelvis)); var chest = Core(pelvis + 0.62f * (neckY - pelvis));
        Bone("Hips", null, Core(pelvis)); Bone("Spine", "Hips", spine1); Bone("Chest", "Spine", chest); Bone("Neck", "Chest", Core(neckY)); Bone("Head", "Neck", Core(neckY + 0.035f * h));
        foreach (var a in arms)
        {
            string s = a.Side * face > 0 ? "Left" : "Right"; var sh = a.Shoulder; sh.X = cx + a.Side * MathF.Max(0.6f * MathF.Abs(sh.X - cx), MathF.Abs(sh.X - cx) - 0.02f * h);
            Bone(s + "Shoulder", "Chest", Vector3.Lerp(new(cx, sh.Y, Core(sh.Y).Z), sh, 0.25f)); Bone(s + "Arm", s + "Shoulder", sh); Bone(s + "ForeArm", s + "Arm", a.Elbow); Bone(s + "Hand", s + "ForeArm", a.Wrist);
        }
        foreach (var f in feet)
        {
            string s = f.Side * face > 0 ? "Left" : "Right"; float len = face > 0 ? f.Toe.Z : MathF.Max(0.5f * foot, trunk.Where(i => mid[i].Y < floor + foot && f.Side * (mid[i].X - cx) > 0).Max(i => f.Ankle.Z - mid[i].Z));
            Bone(s + "UpLeg", "Hips", f.Hip); Bone(s + "Leg", s + "UpLeg", f.Knee); Bone(s + "Foot", s + "Leg", f.Ankle); Bone(s + "ToeBase", s + "Foot", new(f.Toe.X, f.Toe.Y, f.Ankle.Z + face * 0.6f * len));
        }

        if (jointsOnly) return true;

        // ---- 7. the skin: each cube belongs to an arm, a leg or the trunk; inside it the joints blend over a little way
        int B(string n) => m.Bones.FindIndex(b => b.Name == n); Vector3 P(int b) => m.Bones[b].BindWorld.Translation;
        var weights = new (int, float)[count][]; float soft = 0.03f * h;
        static float Step(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        // the share that has passed a joint: the plane half way between the two bones' directions
        float Past(Vector3 p, Vector3 before, Vector3 joint, Vector3 after, float w) { var n = Vector3.Normalize(joint - before) + Vector3.Normalize(after - joint); return n.LengthSquared() < 1e-6f ? 0 : Step(Vector3.Dot(p - joint, Vector3.Normalize(n)) / (2 * w) + 0.5f); }
        (int, float)[] Trunk(Vector3 p)
        {
            string[] n = ["Hips", "Spine", "Chest", "Neck", "Head"]; var w = new float[5]; float rest = 1;
            for (int k = 4; k > 0; k--) { float at = P(B(n[k])).Y, s = rest * Step((p.Y - at) / (2 * (k > 2 ? 0.6f * soft : 1.3f * soft)) + 0.5f); w[k] = s; rest -= s; }
            w[0] = rest; return [.. Enumerable.Range(0, 5).Where(k => w[k] > 0.01f).Select(k => (B(n[k]), w[k]))];
        }
        for (int i = 0; i < count; i++)
        {
            var p = mid[i]; int side = p.X >= cx ? 1 : -1; string s = side * face > 0 ? "Left" : "Right";
            if (arm.TryGetValue(i, out var ar))
            {
                s = ar.Side * face > 0 ? "Left" : "Right"; int cl = B(s + "Shoulder"), u = B(s + "Arm"), l = B(s + "ForeArm"), ha = B(s + "Hand"); var tip = arms.First(a => a.Side == ar.Side).Tip;
                float hand = Past(p, P(l), P(ha), tip, 0.7f * soft), fore = Past(p, P(u), P(l), P(ha), soft), upper = Past(p, P(cl), P(u), P(l), soft);
                fore = MathF.Max(fore, hand); upper = MathF.Max(upper, fore);
                weights[i] = [(ha, hand), (l, fore - hand), (u, upper - fore), (B("Chest"), 1 - upper)];
            }
            else if (p.Y < legTop + 0.05f * h)
            {
                int t = B(s + "UpLeg"), l = B(s + "Leg"), f = B(s + "Foot"), o = B(s + "ToeBase");
                float off = Step(MathF.Abs(p.X - cx) / (0.03f * h));                              // between the legs: half and half
                float thigh = (1 - Step((p.Y - (legTop - 0.03f * h)) / (0.08f * h))) * (robe ? 0.6f : 1) * (0.5f + 0.5f * off);
                float calf = Past(p, P(t), P(l), P(f), soft) * thigh, ankle = Step((P(f).Y - p.Y) / (1.4f * foot) + 0.35f) * calf, toe = Step(face * (p.Z - P(o).Z) / soft + 0.5f) * ankle;
                weights[i] = [(B("Hips"), 1 - thigh), (t, thigh - calf), (l, calf - ankle), (f, ankle - toe), (o, toe)];
            }
            else weights[i] = Trunk(p);
            // the trunk beside a shoulder gives a little to the arm, or the armpit tears
            if (!arm.ContainsKey(i) && p.Y >= legTop + 0.05f * h)
            {
                var sh = P(B(s + "Arm")); float w = 0.5f * (1 - Step(Vector3.Distance(p, sh) / (0.09f * h)));
                if (w > 0.01f) weights[i] = [.. weights[i].Select(x => (x.Item1, x.Item2 * (1 - w))), (B(s + "Arm"), w)];
            }
        }
        // a smooth skin over the cubes, twice round; only where they touch
        for (int pass = 0; pass < 2; pass++)
        {
            var next = new (int, float)[count][];
            for (int i = 0; i < count; i++)
            {
                var sum = new Dictionary<int, float>(); void Add((int B, float W)[] l, float f) { foreach (var (b, w) in l) sum[b] = sum.GetValueOrDefault(b) + w * f; }
                Add(weights[i], 3); foreach (int j in near[i]) Add(weights[j], 3f / near[i].Count);
                next[i] = [.. sum.Select(x => (x.Key, x.Value))];
            }
            weights = next;
        }
        foreach (var x in m.Meshes)
        {
            var bi = new int[x.VertexCount * K]; var bw = new float[x.VertexCount * K];
            for (int v = 0; v < x.VertexCount; v++)
            {
                // between the cubes' middles, so a step from cube to cube isn't one in the skin
                var p = x.Positions[v]; var (cxi, cyi, czi) = At(p); var sum = new Dictionary<int, float>();
                if (cube.TryGetValue((cxi, cyi, czi), out int own))
                    foreach (int j in near[own].Append(own)) { float f = MathF.Max(0, 1.5f - Vector3.Distance(mid[j], p) / c); foreach (var (b, w) in weights[j]) sum[b] = sum.GetValueOrDefault(b) + w * (f * f + (j == own ? 0.05f : 0)); }
                if (sum.Count == 0) sum[Shown(x) ? 0 : B((p.X - cx) * face > 0 ? "LeftHand" : "RightHand")] = 1;
                var top4 = sum.OrderByDescending(s => s.Value).Take(Math.Min(K, 4)).ToList(); float all = top4.Sum(s => s.Value); if (all <= 0) { top4 = [new(0, 1)]; all = 1; }
                for (int k = 0; k < top4.Count; k++) { bi[v * K + k] = top4[k].Key; bw[v * K + k] = top4[k].Value / all; }
            }
            x.BoneIndices = bi; x.Weights = bw;
        }
        m.AutoRigged = true;
        m.Warnings.RemoveAll(w => w.StartsWith("no armature", StringComparison.Ordinal));
        m.Warnings.Add("the file has no skeleton; one was made from the shape of the body (look at the joints in the preview, and drag any that are off)");
        return true;
    }
}
