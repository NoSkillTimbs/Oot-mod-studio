using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Round characters (a ball with stubs for arms and feet). A person's skeleton tears them: the neck,
/// the spine and the knees all sit inside one ball. Navi's fits: a body that turns and two pairs of wings that beat.
/// The body with its face follows her body, the arms her upper wings, the feet her lower ones, each turning about the
/// model's own shoulder or hip (her clips only turn the wings, so a moved joint stays where it is put). The shape is
/// never changed: one uniform scale, to her size.
public static class RoundBody
{
    static readonly Regex ArmName = new(@"shoulder|arm(?!or|our|ature)|elbow|wrist|hand(?!le)|finger|thumb|^[lr]_(s|a|w|slv|thb|fng?)_\d", RegexOptions.IgnoreCase);
    static readonly Regex LegName = new(@"leg|knee|foot|feet|toe|ankle|shoe|thigh|calf|^[lr]_(l|f|t)_\d", RegexOptions.IgnoreCase);
    static readonly Regex LeftName = new(@"left|Left|^L(?=[A-Z0-9])|(^|[_.\-\s])l([_.\-\s]|$)|[a-z]L$", RegexOptions.None);

    static readonly Regex RightName = new(@"right|Right|^R(?=[A-Z0-9])|(^|[_.\-\s])r([_.\-\s]|$)|[a-z]R$", RegexOptions.None);

    /// A target flown by wings with no arms or legs (Navi).
    public static bool Suits(PreviewModel target) => target.Bone("Arm_1_L") < 0 && target.Bone("Head") >= 0 && target.Bone("Wing_Up_1_L") >= 0 && target.Bone("Wing_Up_1_R") >= 0;

    enum Part { Body, Arm, Leg }

    /// Each bone's part, by its own name or the nearest named one above it.
    static Part[] Parts(SourceModel src)
    {
        var r = new Part[src.Bones.Count];
        for (int i = 0; i < r.Length; i++)
            for (int b = i, n = 0; b >= 0 && n++ < r.Length; b = src.Bones[b].Parent)
            {
                string name = src.Bones[b].Name;
                if (LegName.IsMatch(name)) { r[i] = Part.Leg; break; }
                if (ArmName.IsMatch(name)) { r[i] = Part.Arm; break; }
            }
        return r;
    }

    /// The shares of a vertex that follow the arms and the feet.
    static (float Arm, float Leg) Share(MeshData m, int v, Part[] parts)
    {
        const int K = MeshData.MaxInfluences;
        if (m.Weights.Length < (v + 1) * K) return default;
        float arm = 0, leg = 0, all = 0;
        for (int k = 0; k < K; k++)
        {
            float w = m.Weights[v * K + k]; int b = m.BoneIndices[v * K + k];
            if (w <= 0 || b < 0 || b >= parts.Length) continue;
            all += w; if (parts[b] == Part.Arm) arm += w; else if (parts[b] == Part.Leg) leg += w;
        }
        return all > 0 ? (arm / all, leg / all) : default;
    }

    static (Vector3 Lo, Vector3 Hi) Box(IEnumerable<Vector3> pts)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var p in pts) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        return (lo, hi);
    }

    static (Vector3 Lo, Vector3 Hi) BodyBox(SourceModel src, Part[] parts) =>
        Box(src.Meshes.Where(m => !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name)))
            .SelectMany(m => Enumerable.Range(0, m.VertexCount).Where(v => { var (a, l) = Share(m, v, parts); return a + l < 0.5f; }).Select(v => m.Positions[v])));

    /// One ball of a body: without its arms and feet about as high as wide and deep, and most of the model's height.
    public static bool IsRound(SourceModel src)
    {
        if (src.Meshes.Count == 0) return false;
        var parts = Parts(src);
        if (src.Bones.Count > 4 && !src.AutoRigged && parts.All(x => x == Part.Body)) return false;   // a skeleton without names: its limbs can't be told from its belly
        var (lo, hi) = BodyBox(src, parts); if (hi.X < lo.X) return false;
        var all = Box(src.Meshes.Where(m => !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name))).SelectMany(m => m.Positions));
        var d = hi - lo; float most = MathF.Max(d.X, MathF.Max(d.Y, d.Z)), least = MathF.Min(d.X, MathF.Min(d.Y, d.Z));
        return least > 0 && most < 1.45f * least && d.Y > 0.6f * (all.Hi.Y - all.Lo.Y) && !HeadOnBody(src, parts, d.Y);
    }

    static readonly Regex HeadName = new(@"head(?!itm)|face|neck", RegexOptions.IgnoreCase);

    /// A head of its own over a body, however big the head: a small person, not a ball.
    static bool HeadOnBody(SourceModel src, Part[] parts, float height)
    {
        var head = new bool[src.Bones.Count];
        for (int i = 0; i < head.Length; i++) for (int b = i, n = 0; b >= 0 && n++ < head.Length; b = src.Bones[b].Parent) if (HeadName.IsMatch(src.Bones[b].Name)) { head[i] = true; break; }
        float hw = 0, tw = 0, hy = 0, ty = 0;
        foreach (var m in src.Meshes)
            for (int i = 0; i < m.Weights.Length && i < m.VertexCount * MeshData.MaxInfluences; i++)
            {
                float w = m.Weights[i]; int b = m.BoneIndices[i]; if (w <= 0 || b < 0 || b >= head.Length || parts[b] != Part.Body) continue;
                float y = m.Positions[i / MeshData.MaxInfluences].Y; if (head[b]) { hw += w; hy += w * y; } else { tw += w; ty += w * y; }
            }
        if (hw <= 0 || tw <= 0) return false;
        return hw > 0.1f * (hw + tw) && tw > 0.05f * (hw + tw) && hy / hw - ty / tw > 0.2f * height;
    }

    /// What the import says when a round model is put on a person.
    public const string Advice = "this is a round character (a ball with short arms and feet): a person's animations bend it where it has no joints. Navi suits it: her body carries it and her wings move its arms and feet";

    /// A person's arms let down from the pose they were made in: per part, each corner's turn in the file's space. Null when
    /// no arm was found. The arm is the named chain; a short first bone before the long one is the collar, which stays.
    static Func<MeshData, Matrix4x4[]?>? Hanging(SourceModel src, Part[] parts, Matrix4x4 turn)
    {
        int n = src.Bones.Count; Vector3 At(int b) => src.Bones[b].BindWorld.Translation; Matrix4x4.Invert(turn, out var back);
        var arm = new int[n]; Array.Fill(arm, -1); var turns = new List<Matrix4x4>(); float cx = 0; int named = 0;
        for (int i = 0; i < n; i++) if (parts[i] == Part.Body) { cx += Vector3.Transform(At(i), turn).X; named++; } if (named > 0) cx /= named;
        bool Under(int b, int top) { for (int c = 0; b >= 0 && c++ <= n; b = src.Bones[b].Parent) if (b == top) return true; return false; }
        for (int top = 0; top < n; top++)
        {
            if (parts[top] != Part.Arm || src.Bones[top].Parent is >= 0 and var up && parts[up] == Part.Arm) continue;
            var tip = Enumerable.Range(0, n).Where(b => parts[b] == Part.Arm && Under(b, top)).MaxBy(b => Vector3.DistanceSquared(At(b), At(top)));
            var chain = new List<int>(); for (int b = tip; b >= 0; b = src.Bones[b].Parent) { chain.Insert(0, b); if (b == top) break; }
            int from = 0; while (from + 2 < chain.Count && Vector3.Distance(At(chain[from]), At(chain[from + 1])) < 0.6f * Vector3.Distance(At(chain[from + 1]), At(chain[from + 2]))) from++;
            var d = At(tip) - At(chain[from]); if (d.Length() < 1e-6f) continue;
            float side = Vector3.Transform(At(tip), turn).X >= cx ? 1 : -1;
            var down = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0.34f * side, -0.93f, 0.12f), back));
            var m = Matrix4x4.CreateTranslation(-At(chain[from])) * Matrix4x4.CreateFromQuaternion(Swap.SwapAxes.Arc(Vector3.Normalize(d), down)) * Matrix4x4.CreateTranslation(At(chain[from]));
            for (int b = 0; b < n; b++) if (Under(b, chain[from])) arm[b] = turns.Count;
            turns.Add(m);
        }
        if (turns.Count is 0 or > 4) return null;   // a mane of "arms" isn't a person's
        return m =>
        {
            const int K = MeshData.MaxInfluences; if (m.Weights.Length < m.VertexCount * K) return null;
            var r = new Matrix4x4[m.VertexCount];
            for (int v = 0; v < r.Length; v++)
            {
                var sum = new Matrix4x4(); float all = 0;
                for (int k = 0; k < K; k++) { float w = m.Weights[v * K + k]; int b = m.BoneIndices[v * K + k]; if (w <= 0 || b < 0 || b >= n) continue; sum += (arm[b] >= 0 ? turns[arm[b]] : Matrix4x4.Identity) * w; all += w; }
                r[v] = all > 0 ? sum * (1 / all) : Matrix4x4.Identity;
            }
            return r;
        };
    }

    public static FittedModel Fit(SourceModel src, PreviewModel target, string targetName, out RigMapping map)
    {
        if (src.Bones.Count == 0) AutoRig.Apply(src);
        var said = PropParts.OneExpression(src);
        var parts = Parts(src); int n = src.Bones.Count;
        // the file's left hand and foot say which way it faces, in quarter turns (some hold their arms along Z)
        Vector3 left0 = default, right0 = default; float nl = 0, nr = 0;
        foreach (var m in src.Meshes)
            for (int i = 0; i < m.VertexCount * MeshData.MaxInfluences && i < m.Weights.Length; i++)
            {
                int b = m.BoneIndices[i]; float w = m.Weights[i]; if (w <= 0 || b < 0 || b >= n || parts[b] == Part.Body) continue;
                var p = m.Positions[i / MeshData.MaxInfluences];
                if (LeftName.IsMatch(src.Bones[b].Name)) { left0 += w * p; nl += w; } else if (RightName.IsMatch(src.Bones[b].Name)) { right0 += w * p; nr += w; }
            }
        var turn = Matrix4x4.Identity;
        if (nl > 0 && nr > 0)
        {
            var d = left0 / nl - right0 / nr;
            if (MathF.Abs(d.X) + MathF.Abs(d.Z) > 1e-5f) turn = Matrix4x4.CreateRotationY(MathF.Round(MathF.Atan2(d.Z, d.X) / (MathF.PI / 2)) * (MathF.PI / 2));
        }

        // a person isn't beaten about by wings as a ball's stubs are: the arms hang, and all four limbs only sway
        bool person = !IsRound(src); var posed = person ? Hanging(src, parts, turn) : null; float armPart = person ? 0.22f : 1, legPart = person ? 0.15f : 1;

        int body = target.Bone("Head");
        int Find(string a, string b) => target.Bone(a) is >= 0 and var x ? x : target.Bone(b);
        int armL = Find("Wing_Up_1_L", "Wing_Up_1_L"), armR = Find("Wing_Up_1_R", "Wing_Up_1_R"), legL = Find("Wing_Down_1_L", "Wing_Up_1_L"), legR = Find("Wing_Down_1_R", "Wing_Up_1_R");

        // her size with her wings: the model's longest side the same
        var hers = Box(target.Meshes.SelectMany(m => m.Positions));
        bool Shown(MeshData m) => !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name));
        var whole = Box(src.Meshes.Where(Shown).SelectMany(m => m.Positions));
        static float Longest(Vector3 d) => MathF.Max(d.X, MathF.Max(d.Y, d.Z));
        float scale = Longest(whole.Hi - whole.Lo) is > 1e-6f and var l0 ? Longest(hers.Hi - hers.Lo) / l0 : 1;
        var ball = BodyBox(src, parts); if (ball.Hi.X < ball.Lo.X) ball = whole;
        var middle = (ball.Lo + ball.Hi) / 2;
        var to = Matrix4x4.CreateTranslation(-middle) * turn * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(target.Bones[body].BindWorld.Translation);
        var turnOnly = turn;

        var fit = new FittedModel { TargetModel = targetName, Scale = scale };
        fit.Materials.AddRange(src.Materials);
        const int K = MeshData.MaxInfluences;
        var limb = new Dictionary<int, List<Vector3>>();
        var at = target.Bones[body].BindWorld.Translation;
        foreach (var s in src.Meshes)
        {
            var d = new MeshData { Name = s.Name, Material = s.Material, Indices = (uint[])s.Indices.Clone(), Uv0 = (Vector2[])s.Uv0.Clone() };
            var hang = posed?.Invoke(s);   // per corner: the arm's own turn
            d.Positions = s.Positions.Select((p, v) => Vector3.Transform(hang != null ? Vector3.Transform(p, hang[v]) : p, to)).ToArray();
            Vector3 Way(Vector3 x, int v) => Safe(Vector3.TransformNormal(hang != null ? Vector3.TransformNormal(x, hang[v]) : x, turnOnly));
            d.Normals = s.Normals.Length == s.Positions.Length ? s.Normals.Select(Way).ToArray() : [];
            if (s.Tangents is { } tg && tg.Length == s.Positions.Length) d.Tangents = tg.Select((t, v) => new Vector4(Way(new(t.X, t.Y, t.Z), v), t.W)).ToArray();
            d.CopyOptionalFrom(s);
            d.BoneIndices = new int[d.VertexCount * K]; d.Weights = new float[d.VertexCount * K];
            for (int v = 0; v < d.VertexCount; v++)
            {
                var (arm, leg) = Share(s, v, parts); bool left = d.Positions[v].X >= at.X;
                int k = 0; void Put(int b, float w) { if (w <= 0.001f || k >= K) return; d.BoneIndices[v * K + k] = b; d.Weights[v * K + k++] = w; }
                int a = left ? armL : armR, f = left ? legL : legR;
                Put(body, 1 - arm * armPart - leg * legPart); Put(a, arm * armPart); Put(f, leg * legPart);
                if (k == 0) { d.BoneIndices[v * K] = body; d.Weights[v * K] = 1; }
                if (!Shown(s)) continue;
                if (arm >= 0.5f) Add(a, d.Positions[v]); else if (leg >= 0.5f) Add(f, d.Positions[v]);
            }
            fit.Meshes.Add(d);
        }
        fit.Joints[target.Bones[body].Name] = at;
        // a limb turns about where it leaves the body: the middle of its end nearest the body's middle
        foreach (var (b, pts) in limb)
        {
            var near = pts.OrderBy(p => Vector3.DistanceSquared(p, at)).Take(Math.Max(1, pts.Count / 8)).ToList();
            fit.Joints[target.Bones[b].Name] = near.Aggregate(Vector3.Zero, (x, y) => x + y) / near.Count;
        }
        map = new RigMapping { SourceToTarget = new int[n] };
        for (int i = 0; i < n; i++)
        {
            bool left = Vector3.Transform(src.Bones[i].BindWorld.Translation, to).X >= at.X;
            map.SourceToTarget[i] = parts[i] switch { Part.Arm => left ? armL : armR, Part.Leg => left ? legL : legR, _ => body };
        }
        if (person) fit.Notes.Add("a person in her place: carried as one, the arms hanging, arms and legs swaying a little with her wings");
        fit.Notes.Add($"round-body fit: the body follows her body; {(limb.Count == 0 ? "no arms or feet were found, so it moves as one piece" : $"{limb.Count} arms and feet follow her wings, each about its own joint")}; one uniform scale x{scale:0.000}, as big as she is with her wings");
        fit.Warnings.AddRange(said);
        return fit;

        void Add(int b, Vector3 p) { if (!limb.TryGetValue(b, out var l)) limb[b] = l = []; l.Add(p); }
        static Vector3 Safe(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;
    }
}
