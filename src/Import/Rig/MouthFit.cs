using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Check;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Rig;

/// The mouth as one face. The game moves lips, teeth, tongue and jaw each by a bone of its own, all side by side under
/// Face_Root: nothing takes the teeth along with the chin. On an import whose chin found no bone the teeth went alone, down
/// through the jaw; a lip bone that carried a whole muzzle pulled at the lids. Looked for in the replaced character's own
/// face clips and put right by the weights; where lips too thin for that let teeth through, the hidden teeth go a little deeper. What is
/// seen of the face stays the file's.
public static class MouthFit
{
    const int K = MeshData.MaxInfluences;
    /// So much of the lower teeth and tongue may be past the jaw (the ends of a row, a tongue put out): more is a mouth coming apart.
    const float MostOut = 0.12f;
    /// So little of a row outside isn't seen: such a row stays as it is.
    const float Seen = 0.01f;
    /// So far back may teeth go, for a head at 1.5 m: more and an open mouth looks empty.
    const float Deepest = 0.006f / 1.5f;

    public const string Fine = "mouth: it moves with the face", Joined = "mouth: the chin, teeth and tongue now move together",
        Lips = "mouth: the teeth now follow the lips, they came out in front of them", Deeper = "mouth: the teeth now sit a little deeper, they came out in front of the lips", Inside = "mouth: teeth and tongue kept still, they came out through the face", Still = "mouth: kept still, it doesn't suit the game's expressions";

    static bool Inner(string b) => b is "Teeth_Down" or "Tongue_A";
    static bool Jaw(string b) => b is "Chin" or "Chin_Point";
    static bool Any(string b) => Inner(b) || Jaw(b) || b == "Teeth_Up" || b.StartsWith("Lip_", StringComparison.Ordinal);

    /// The step of the import: the built joints, the character's widest open mouths, and what had to change as one note.
    public static void Apply(Studio studio, ImportPlan plan)
    {
        if (!plan.OwnShape || plan.Source.FromN64 || RigFitter.IsGameModel(plan.Source) || plan.Target.Bone("Face_Root") < 0 || plan.Source.Bones.Any(b => b.Name == "Face_Root")) return;   // a game face says all of it itself
        var parts = plan.Fitted.Meshes.Where(m => !plan.LeftOut.Contains(plan.Source.ObjectOf(m.Name))).ToList();
        var to = SwapCheck.WithJoints(plan.Target, SwapCheck.BuildJoints(plan));
        var (poses, lips, every) = ModelSwap.IsPlayer(plan.TargetName) ? ([], [], null) : Widest(studio, plan.RomfsPath, plan.Target, to);
        if (Settle(to, parts, poses, lips, every) is { } said) plan.Fitted.Notes.Add(said);
    }

    /// The frames of the character's face clips with the mouth open widest, and those where the lips move most (a smile or a sad mouth
    /// draws its corners back over the teeth with the jaw nearly shut), as the build bakes them onto the model. Every looked at frame for those who ask.
    static (List<Pose> Open, List<Pose> Lips, Func<IReadOnlyList<Pose>>? Every) Widest(Studio studio, string romfsPath, PreviewModel from, PreviewModel to)
    {
        int chin = from.Bone("Chin"), teeth = from.Bone("Teeth_Down"); if (chin < 0 || teeth < 0 || studio.Vanilla == null) return ([], [], null);
        ActorIndex index; try { index = ActorIndex.For(studio); } catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException) { return ([], [], null); }
        var (own, shared) = NpcAnimBake.Sets(romfsPath, index); var found = new List<(float Open, SkeletalClip Clip, int Frame)>(); var drawn = new List<(float Far, SkeletalClip Clip, int Frame)>(); var every = new List<(float, SkeletalClip Clip, int Frame)>();
        var lips = Enumerable.Range(0, from.Bones.Count).Where(b => from.Bones[b].Name.StartsWith("Lip_", StringComparison.Ordinal)).ToList();
        var sets = own.Concat(shared).ToList(); var scenes = NpcAnimBake.Cutscenes(studio.Vanilla.Paths, NpcAnimBake.ArchiveNames(romfsPath, index), sets).ToHashSet(StringComparer.Ordinal);   // one played as a cutscene has its strongest faces there, and no Face_ clips at all sometimes
        foreach (var path in sets.Select(ResourcePaths.AnimArchive).Concat(scenes.Order(StringComparer.Ordinal)))
        {
            bool scene = scenes.Contains(path); if (studio.Vanilla.Read(path) is not { } z) continue;
            foreach (var c in Fit.ClipPoses.Archive(path, studio.Game.Decompress(z, path)).Skeletal.Where(c => (scene || c.Name.StartsWith("Face_", StringComparison.Ordinal)) && c.BoneNames.Contains("Chin")))
            {
                var bind = ClipBinding.Same(c, from); var p = Pose.Bind(from); (float, SkeletalClip, int) best = (-1, c, 0);
                int step = Math.Max(1, scene ? Math.Min(30, c.FrameCount / 16) : c.FrameCount / 16);
                for (int f = 0; f < c.FrameCount; f += step)
                {
                    c.Sample(f, p, bind);
                    float turn = 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Dot(p.Rotation[chin], from.Bones[chin].Rotation)))), open = 0.1f * turn + Vector3.Distance(p.Translation[teeth], from.Bones[teeth].Translation);
                    if (open > best.Item1) best = (open, c, f);
                    every.Add((0, c, f));
                    if (f % (c.FrameCount < 16 ? 1 : step * 4) == 0) drawn.Add((lips.Sum(b => Vector3.Distance(p.Translation[b], from.Bones[b].Translation)), c, f));
                }
                found.Add(best);
            }
        }
        var played = new CutsceneRetarget.Played(from, to); List<Pose> res;
        var wide = found.OrderByDescending(x => x.Open).ThenBy(x => x.Clip.Name, StringComparer.Ordinal).ToList();
        List<Pose> Of(IEnumerable<(float, SkeletalClip Clip, int Frame)> frames) => [.. frames.Select(x => { var p = Pose.Bind(to); played.Sample(x.Clip, x.Frame, p); return p; })];
        // the talking ones too: they are played most, and pull the lips more than the jaw
        res = Of(wide.Take(6).Concat(wide.Skip(6).Where(x => x.Clip.Name.EndsWith("_Talk", StringComparison.Ordinal)).Take(6)));
        return (res, Of(drawn.OrderByDescending(x => x.Far).ThenBy(x => x.Clip.Name, StringComparer.Ordinal).ThenBy(x => x.Frame).Take(80)), () => Of(every));
    }

    /// Puts the mouth right on <paramref name="parts"/>, skinned to <paramref name="to"/> (the skeleton with the model's joints):
    /// what was done in words, or null for a face whose mouth has no bones. A mouth that is fine keeps every weight as it was.
    internal static string? Settle(PreviewModel to, IReadOnlyList<MeshData> parts, IReadOnlyList<Pose> poses, IReadOnlyList<Pose>? lips = null, Func<IReadOnlyList<Pose>>? every = null)
    {
        var fronts = poses.Concat(lips ?? []).ToList(); int head = to.Bone("Head"), chin = to.Bone("Chin"); if (head < 0) return null;
        var names = to.Bones.Select(b => b.Name).ToArray();
        float On(MeshData m, int v, Func<string, bool> which) { float w = 0; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0 && which(names[m.BoneIndices[k]])) w += m.Weights[k]; return w; }
        if (!parts.Any(m => Enumerable.Range(0, m.VertexCount).Any(v => On(m, v, Any) > 0))) return null;
        Below(to, parts, names, head);
        HashSet<(int, int)> Of(Func<string, bool> which) => parts.SelectMany((m, i) => Enumerable.Range(0, m.VertexCount).Where(v => On(m, v, which) > 0.5f).Select(v => (i, v))).ToHashSet();
        var low = Of(Inner); var high = Of(b => b == "Teeth_Up");
        bool alone = low.Count > 0 && !parts.Any(m => Enumerable.Range(0, m.VertexCount).Any(v => On(m, v, Jaw) > 0.3f && On(m, v, Inner) < 0.1f));
        var made = alone && chin >= 0 ? GiveJaw(to, parts, names, head, chin) : 0;
        var tried = new Tried(to, parts, names, head, low, high);
        // each row on its own: as it is when that is fine, else the way that leaves least of it outside
        (float Out, float Front, int Way) Best(bool upper, params Action[] ways)
        {
            Func<string, bool> mine = upper ? b => b == "Teeth_Up" : Inner; var keep = Kept(parts); var (o0, f0) = Score(); var best = (Out: o0, Front: f0, Way: 0); var done = Kept(parts);
            for (int i = 0; i < ways.Length && best.Out > Seen; i++)
            {
                // still is the last thing: a mouth that opens with its teeth hanging in the air looks wrong too
                if (i == ways.Length - 1 && best.Front <= Seen && best.Out <= MostOut) break;
                 Put(parts, keep); ways[i](); var (o, f) = Score(); if (o < best.Out - 0.001f) { best = (o, f, i + 1); done = Kept(parts); }
            }
            Put(parts, done); return best;
            (float Out, float Front) Score() { float f = tried.Front(fronts, upper); return (f + (upper ? 0 : Jawed(tried.Below(poses))), f); }
        }
        var lower = Best(false, () => { if (chin >= 0 && (!alone || made > 0)) Carry(parts, names, Inner, chin); }, () => Along(to, parts, names, tried, false), () => Under(false), () => Middle(false), () => Carry(parts, names, Inner, head));
        // a few ends of a row past the jaw are a file's own thin jaw and count little; more is a mouth coming apart
        static float Jawed(float below) => below > MostOut ? below : 0.2f * below;
        void Under(bool upper) => Behind(to, parts, names, tried, upper);
        void Middle(bool upper) { if (to.Bone(upper ? "Lip_Up" : "Lip_Down") is var lip and >= 0 && tried.Cover(upper).Any(c => Enumerable.Range(c.V * K, K).Any(k => parts[c.M].Weights[k] > 0 && parts[c.M].BoneIndices[k] == lip))) Carry(parts, names, upper ? b => b == "Teeth_Up" : Inner, lip); }
        var over = Best(true, () => Along(to, parts, names, tried, true), () => Under(true), () => Middle(true), () => Carry(parts, names, b => b == "Teeth_Up", head));
        // lips and teeth nearly at one depth: no weights part them, so the hidden teeth go back by the least that does
        float deepest = Deepest * to.Bones[head].BindWorld.Translation.Y; IReadOnlyList<Pose>? frames = null; bool back = false;
        lower = Back(false, lower, 5); over = Back(true, over, 4);
        if (lower.Out > MostOut || alone && made == 0 && lower.Way != 5) { tried.Rest(Tried.Lower); tried.Rest(Tried.Upper); Carry(parts, names, Any, head); return Still; }
        if (back && tried.Push(frames!, Tried.Lining, deepest) is var (_, was, left) && left > 0.8f * was) tried.Rest(Tried.Lining);
        if (back && lower.Way != 5) return Deeper;
        return lower.Way == 5 ? Inside : lower.Way is 2 or 3 or 4 || over.Way is 1 or 2 or 3 ? Lips : made > 0 || lower.Way == 1 ? Joined : over.Way == 4 ? Inside : Fine;

        (float Out, float Front, int Way) Back(bool upper, (float Out, float Front, int Way) row, int still)
        {
            if (row.Front <= Seen && tried.Push(fronts, upper ? Tried.Upper : Tried.Lower, 0).Was <= Seen) return row;
            frames ??= every?.Invoke() ?? fronts; int r = upper ? Tried.Upper : Tried.Lower; var (moved, was, left) = tried.Push(frames, r, deepest); if (moved > 0 && left > was - Seen) { tried.Rest(r); (moved, left) = (0, was); }   // nothing won
            back |= moved > 0; row = (row.Out - row.Front + (moved > 0 ? tried.Front(fronts, upper) : row.Front), row.Front, row.Way); if (left <= (upper ? Seen : MostOut) || row.Way == still) return row;
            // not enough: at rest nothing shows, so the row stays there, if that is better in these frames; the lower one only when much of it is out, for an open jaw without its teeth looks worse
            var keep = Kept(parts); var at = parts.Select(m => m.Positions).ToList(); tried.Rest(r); Carry(parts, names, upper ? b => b == "Teeth_Up" : Inner, head); foreach (var (m, v) in tried.Row(upper)) Set(parts[m], v, new() { [head] = 1 });
            var (_, _, stays) = tried.Push(frames, r, deepest); if (stays < left - Seen) { back = true; return (stays, row.Front, still); }
            Put(parts, keep); for (int i = 0; i < parts.Count; i++) parts[i].Positions = at[i]; return row;
        }
    }

    static List<(int[] Bones, float[] Weights)> Kept(IReadOnlyList<MeshData> parts) => parts.Select(m => ((int[])m.BoneIndices.Clone(), (float[])m.Weights.Clone())).ToList();
    static void Put(IReadOnlyList<MeshData> parts, List<(int[] Bones, float[] Weights)> kept) { for (int i = 0; i < parts.Count; i++) { kept[i].Bones.CopyTo(parts[i].BoneIndices, 0); kept[i].Weights.CopyTo(parts[i].Weights, 0); } }

    /// A row of teeth goes with the lip over it, each tooth with the lip at its own side: what moves with its cover stays behind it.
    /// The other lip's skin isn't asked (a tooth's tip under it would go the wrong way), and a tooth keeps one mix from root to tip.
    static void Along(PreviewModel to, IReadOnlyList<MeshData> parts, string[] names, Tried tried, bool upper)
    {
        var other = Other(to, names, upper); var cover = new List<(float X, Dictionary<int, float> On)>();
        foreach (var (m, v) in tried.Cover(upper))
        {
            var on = new Dictionary<int, float>(); float wrong = 0;
            for (int k = v * K; k < v * K + K; k++) if (parts[m].Weights[k] is > 0 and var w) { int b = parts[m].BoneIndices[k]; on[b] = on.GetValueOrDefault(b) + w; if (other(names[b])) wrong += w; }
            if (wrong < 0.1f && on.Any(x => Any(names[x.Key]))) cover.Add((parts[m].Positions[v].X, on));
        }
        if (!cover.Any(c => c.On.Keys.Any(b => names[b].StartsWith("Lip_", StringComparison.Ordinal)))) return;   // no lip over them
        float wide = 0.15f * MathF.Max(1e-4f, cover.Max(c => c.X) - cover.Min(c => c.X));
        foreach (var (i, v) in tried.Row(upper))
        {
            var m = parts[i]; float x = m.Positions[v].X; var acc = new Dictionary<int, float>();
            foreach (var (at, on) in cover) { float g = MathF.Exp(-(at - x) * (at - x) / (2 * wide * wide)) + 1e-9f; foreach (var (b, w) in on) acc[b] = acc.GetValueOrDefault(b) + g * w; }
            Set(m, v, acc);
        }
    }

    /// Each corner of a row goes with the very skin over it, so it stays as far behind it as at rest: where a smile draws the mouth's
    /// ends back, the row's ends go back too. A tip under the other lip goes with the nearest corner under its own.
    static void Behind(PreviewModel to, IReadOnlyList<MeshData> parts, string[] names, Tried tried, bool upper)
    {
        var other = Other(to, names, upper); var row = tried.Row(upper).ToList(); var on = new Dictionary<int, float>?[row.Count]; Vector3 At(int i) => parts[row[i].M].Positions[row[i].V];
        for (int i = 0; i < row.Count; i++)
        {
            if (tried.Over(At(i)) is not { } skin) continue; var acc = new Dictionary<int, float>(); float wrong = 0;
            foreach (var (v, share) in skin.On)
                for (int k = v * K; k < v * K + K; k++) if (parts[skin.M].Weights[k] is > 0 and var w) { int b = parts[skin.M].BoneIndices[k]; acc[b] = acc.GetValueOrDefault(b) + share * w; if (other(names[b])) wrong += share * w; }
            if (wrong < 0.05f) on[i] = acc;
        }
        var good = Enumerable.Range(0, row.Count).Where(i => on[i] != null).ToList(); if (!good.Any(i => on[i]!.Keys.Any(b => names[b].StartsWith("Lip_", StringComparison.Ordinal)))) return;   // no lip over them
        for (int i = 0; i < row.Count; i++)
        {
            var p = At(i); float Far(int j) { var d = At(j) - p; return 4 * d.X * d.X + d.Y * d.Y + d.Z * d.Z; }
            Set(parts[row[i].M], row[i].V, on[i] ?? on[good.MinBy(Far)]!);
        }
    }

    /// Which bones pull at the other lip's skin. The mouth's corners belong to both, whichever lip the bone is named for.
    static Func<string, bool> Other(PreviewModel to, string[] names, bool upper)
    {
        float X(string b) => MathF.Abs(to.Bones[to.Bone(b)].BindWorld.Translation.X); float end = names.Where(b => b.StartsWith("Lip_", StringComparison.Ordinal)).Select(X).DefaultIfEmpty(0).Max(); string lip = upper ? "Lip_Down" : "Lip_Up";
        return b => b.StartsWith(lip, StringComparison.Ordinal) && X(b) < 0.9f * end || upper && Jaw(b);
    }

    /// Every weight on the bones asked for goes to one bone.
    static void Carry(IReadOnlyList<MeshData> parts, string[] names, Func<string, bool> which, int bone)
    {
        foreach (var m in parts) for (int v = 0; v < m.VertexCount; v++) Give(m, v, names, which, bone, 1);
    }

    /// <paramref name="share"/> of a corner's weight on the bones asked for goes to one bone; false when it had none.
    static bool Give(MeshData m, int v, string[] names, Func<string, bool> which, int bone, float share)
    {
        var acc = new Dictionary<int, float>(); bool any = false;
        for (int k = v * K; k < v * K + K; k++)
        {
            float w = m.Weights[k]; if (!(w > 0)) continue; int b = m.BoneIndices[k];
            if (b != bone && which(names[b])) { any = true; acc[bone] = acc.GetValueOrDefault(bone) + w * share; w *= 1 - share; }
            if (w > 0) acc[b] = acc.GetValueOrDefault(b) + w;
        }
        if (!any) return false;
        Set(m, v, acc); return true;
    }

    /// A corner's four strongest shares, together one.
    static void Set(MeshData m, int v, Dictionary<int, float> acc)
    {
        float sum = acc.Values.Sum(); var top = acc.Where(x => x.Value > 0.004f * sum).OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(4).ToList(); float all = top.Sum(x => x.Value);
        for (int k = 0; k < K; k++) { m.BoneIndices[v * K + k] = k < top.Count ? top[k].Key : 0; m.Weights[v * K + k] = k < top.Count ? top[k].Value / all : 0; }
    }

    /// Skin at the eyes' height is no lip, whatever its bone: from two thirds of the way up to the lower lids it goes over to
    /// the head. A mouth that ends below the lids is left alone.
    static void Below(PreviewModel to, IReadOnlyList<MeshData> parts, string[] names, int head)
    {
        var lids = new[] { "Eyelid_Down_Mid_L", "Eyelid_Down_Mid_R" }.Select(to.Bone).Where(b => b >= 0).Select(b => to.Bones[b].BindWorld.Translation.Y).ToList();
        var lips = new[] { "Lip_Up", "Lip_Down" }.Select(to.Bone).Where(b => b >= 0).Select(b => to.Bones[b].BindWorld.Translation.Y).ToList();
        if (lids.Count == 0 || lips.Count == 0) return;
        float lid = lids.Min(), mouth = lips.Average(), from = float.Lerp(mouth, lid, 2 / 3f); if (lid - mouth < 0.005f) return;
        bool Skin(string b) => Jaw(b) || b.StartsWith("Lip_", StringComparison.Ordinal);
        bool High(MeshData m, int v) { if (m.Positions[v].Y < lid) return false; float w = 0; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0 && Skin(names[m.BoneIndices[k]])) w += m.Weights[k]; return w > 0.1f; }
        if (!parts.Any(m => Enumerable.Range(0, m.VertexCount).Any(v => High(m, v)))) return;
        foreach (var m in parts)
            for (int v = 0; v < m.VertexCount; v++)
                if (m.Positions[v].Y > from) Give(m, v, names, Skin, head, Smooth((m.Positions[v].Y - from) / (lid - from)));
    }

    /// The chin's skin given the jaw where the file has no bone for it: all of it below the mouth, softly less up to the
    /// mouth's line and back to the jaw's hinge. Only skin that was the head's. How many corners took it.
    static int GiveJaw(PreviewModel to, IReadOnlyList<MeshData> parts, string[] names, int head, int chin)
    {
        int up = to.Bone("Lip_Up"), low = to.Bone("Lip_Down"); if (up < 0 && low < 0) return 0;
        var mouth = up >= 0 && low >= 0 ? (to.Bones[up].BindWorld.Translation + to.Bones[low].BindWorld.Translation) / 2 : to.Bones[Math.Max(up, low)].BindWorld.Translation;
        float hinge = to.Bones[head].BindWorld.Translation.Z, deep = mouth.Z - hinge; if (deep < 0.01f) return 0;
        bool Head(string b) => b is "Head" or "Face_Root"; int n = 0;
        // the chin's lower edge, in front of the hinge under the mouth
        float edge = parts.SelectMany(m => Enumerable.Range(0, m.VertexCount).Where(v => m.Positions[v].Y < mouth.Y && m.Positions[v].Z > hinge + 0.6f * deep && MathF.Abs(m.Positions[v].X - mouth.X) < 0.3f * deep && Main(m, v, names, Head)).Select(v => m.Positions[v].Y)).DefaultIfEmpty(mouth.Y).Min();
        float tall = mouth.Y - edge; if (tall < 0.003f) return 0;
        foreach (var m in parts)
            for (int v = 0; v < m.VertexCount; v++)
            {
                var p = m.Positions[v]; float share = Smooth((mouth.Y - p.Y) / (0.4f * tall)) * Smooth((p.Z - hinge - 0.15f * deep) / (0.5f * deep));
                if (share > 0.02f && Give(m, v, names, Head, chin, share)) n++;
            }
        return n;
    }

    static bool Main(MeshData m, int v, string[] names, Func<string, bool> which)
    {
        float w = 0; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0 && which(names[m.BoneIndices[k]])) w += m.Weights[k]; return w > 0.5f;
    }

    static bool OnFace(MeshData m, int v, bool[] face) { float w = 0; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0 && face[m.BoneIndices[k]]) w += m.Weights[k]; return w > 0.5f; }

    static float Smooth(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    /// A face to try: which corners are teeth and which are skin, told once at the start, for what is joined to a lip or the jaw is
    /// still teeth.
    internal sealed class Tried
    {
        readonly PreviewModel _to; readonly IReadOnlyList<MeshData> _parts; readonly int _head; readonly Matrix4x4[] _bind, _back; readonly float _deep;
        readonly List<byte[]> _kind = []; readonly List<bool[]> _seen = []; readonly List<(int M, int A, int B, int C)> _skin = [], _outer = [];
        readonly List<Vector3[]> _rest; readonly List<(int M, int V)> _held = []; readonly List<Spot>[] _covered = [[], []];
        /// A place on a tooth: its triangle, the shares of the three corners and how much of the row it stands for.
        readonly record struct Spot(int M, int A, int B, int C, Vector3 At, float Area) { public Vector3 In(List<Vector3[]> at) => at[M][A] * At.X + at[M][B] * At.Y + at[M][C] * At.Z; }
        // near the corners, mid of the sides and the middle: teeth of few large faces cut through the skin between their corners
        static readonly Vector3[] Spots = [new(.9f, .05f, .05f), new(.05f, .9f, .05f), new(.05f, .05f, .9f), new(.5f, .5f, 0), new(0, .5f, .5f), new(.5f, 0, .5f), new(.6f, .2f, .2f), new(.2f, .6f, .2f), new(.2f, .2f, .6f), new(1 / 3f, 1 / 3f, 1 / 3f)];
        /// The rows as asked for in <see cref="Push"/>, the mouth's inside the third.
        public const int Lower = 0, Upper = 1, Lining = 2;
        Vector3 _lo, _hi; readonly HashSet<(int M, int V)> _rim = [];
        /// Teeth no skin covers at rest: the file has them in sight, which is its own look.
        public int Bare { get; }

        /// <param name="low">the lower teeth and tongue</param> <param name="high">the upper teeth</param>
        public Tried(PreviewModel to, IReadOnlyList<MeshData> parts, string[] names, int head, IReadOnlySet<(int M, int V)> low, IReadOnlySet<(int M, int V)> high)
        {
            _to = to; _parts = parts; _head = head; _rest = parts.Select(m => m.Positions).ToList();
            _bind = to.World(Pose.Bind(to)); _back = _bind.Select(w => Matrix4x4.Invert(w, out var i) ? i : Matrix4x4.Identity).ToArray();
            _deep = MathF.Abs((to.Bone("Lip_Down") is var lip and >= 0 ? _bind[lip] : _bind[head] * Matrix4x4.CreateTranslation(0, 0, 0.1f)).Translation.Z - _bind[head].Translation.Z);
            var face = new bool[names.Length]; int root = to.Bone("Face_Root");
            for (int b = 0; b < face.Length; b++) for (int a = b; a >= 0; a = to.Bones[a].Parent) if (a == root || b == head) { face[b] = true; break; }
            for (int i = 0; i < parts.Count; i++)
            {
                var m = parts[i]; var was = new byte[m.VertexCount]; _kind.Add(was);
                bool named = m.Name.Contains("teeth", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("tongue", StringComparison.OrdinalIgnoreCase);
                for (int v = 0; v < was.Length; v++) was[v] = (byte)(low.Contains((i, v)) ? 1 : high.Contains((i, v)) ? 2 : named ? 4 : OnFace(m, v, face) ? 3 : 0);
            }
            Vector3 lo = new(9e9f), hi = new(-9e9f); var row = new List<(int M, int A, int B, int C)>[] { [], [] };
            for (int i = 0; i < parts.Count; i++)
            {
                var m = parts[i]; var k = _kind[i];
                for (int v = 0; v < k.Length; v++) if (k[v] is 1 or 2) { row[k[v] - 1].Add((i, v, v, v)); lo = Vector3.Min(lo, m.Positions[v]); hi = Vector3.Max(hi, m.Positions[v]); }
                for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                {
                    int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2]; if (k[a] != k[b] || k[b] != k[c]) continue;
                    if (k[a] == 3) _skin.Add((i, a, b, c)); else if (k[a] is 1 or 2) row[k[a] - 1].Add((i, a, b, c));   // a row of few corners comes through between them
                }
            }
            if (row[0].Count + row[1].Count == 0 || _skin.Count == 0) return;
            // the skin one sees from the front: not the mouth's inside, nor the neck behind it
            var near = new Vector3(0.5f * _deep); float top = hi.Y + 0.1f * _deep; lo -= near; hi += near; (_lo, _hi) = (lo, hi with { Y = top }); var about = _skin.Where(s => Mid(_rest, s) is var p && p.X > lo.X && p.X < hi.X && p.Y > lo.Y && p.Y < hi.Y && p.Z > lo.Z).ToList();
            _outer = about.Where(s => Mid(_rest, s) is var p && !about.Any(o => Ahead(_rest, o, p) is { } z && z > p.Z + 0.02f * _deep)).ToList();
            _seen = _kind.Select(k => k.Select(x => x is 1 or 2).ToArray()).ToList(); foreach (var (m, a, b, c) in _outer) _seen[m][a] = _seen[m][b] = _seen[m][c] = true;
            static List<T> Some<T>(List<T> l) { int step = Math.Max(1, l.Count / 300); return [.. l.Where((_, i) => i % step == 0)]; }
            _held = Some(row[0].Where(x => x.A == x.B).ToList()).Where(x => Under(_rest, _skin, _rest[x.M][x.A])).Select(x => (x.M, x.A)).ToList();
            for (int r = 0; r < 2; r++)
            {
                var some = Some(row[r].Where(x => x.A != x.B).ToList()).SelectMany(x =>
                {
                    Vector3 a = _rest[x.M][x.A], b = _rest[x.M][x.B], c = _rest[x.M][x.C]; float area = MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2; return area < 1e-10f ? [] : Spots.Select(o => new Spot(x.M, x.A, x.B, x.C, o, area));
                }).ToList();
                var over = some.Select(x => { var p = x.In(_rest); float? z = null; foreach (var o in _outer) if (Ahead(_rest, o, p) is { } a && a >= p.Z && !(a >= z)) z = a; return (x, Deep: z - p.Z); }).ToList(); Bare += over.Count(x => x.Deep == null);
                // what lies deep in the mouth never shows through: counted with it, a tooth on the chin would seem little
                _covered[r] = over.Where(x => x.Deep < 0.1f * _deep).Select(x => x.x).ToList(); if (_covered[r].Count < 10) _covered[r] = over.Where(x => x.Deep != null).Select(x => x.x).ToList();
            }
        }

        static Vector3 Mid(List<Vector3[]> at, (int M, int A, int B, int C) t) => (at[t.M][t.A] + at[t.M][t.B] + at[t.M][t.C]) / 3;

        /// How far ahead a piece of skin is where a point is seen from the front; null beside it.
        static float? Ahead(List<Vector3[]> at, (int M, int A, int B, int C) t, Vector3 p)
        {
            Vector3 a = at[t.M][t.A], b = at[t.M][t.B], c = at[t.M][t.C];
            if (p.X < MathF.Min(a.X, MathF.Min(b.X, c.X)) || p.X > MathF.Max(a.X, MathF.Max(b.X, c.X)) || p.Y < MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) || p.Y > MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) return null;
            float d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); if (MathF.Abs(d) < 1e-12f) return null;
            float u = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / d, w = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / d;
            return u >= 0 && w >= 0 && u + w <= 1 ? a.Z + u * (b.Z - a.Z) + w * (c.Z - a.Z) : null;
        }

        List<Vector3[]> At(Pose pose) => At(pose, _kind.Select(k => k.Select(x => x != 0).ToArray()).ToList());
        List<Vector3[]> At(Pose pose, List<bool[]> which)
        {
            var now = _to.World(pose); Matrix4x4.Invert(now[_head], out var hi); var move = now.Select((w, b) => _back[b] * w * hi * _bind[_head]).ToArray();
            return _parts.Select((m, i) => m.Positions.Select((p, v) =>
            {
                if (!which[i][v]) return p;
                var o = Vector3.Zero; for (int k = v * K; k < v * K + K; k++) if (m.Weights[k] > 0) o += m.Weights[k] * Vector3.Transform(p, move[m.BoneIndices[k]]); return o;
            }).ToArray()).ToList();
        }

        /// The largest part of the lower teeth and tongue that leaves the jaw downwards in any of the poses: a corner with skin under it
        /// at rest and neither under nor near it now. A little through the skin is how many a file's own thin jaw is.
        public float Below(IEnumerable<Pose> poses)
        {
            if (_held.Count < 4) return 0; float clear = 0.08f * _deep, most = 0;
            foreach (var at in poses.Select(At)) most = MathF.Max(most, _held.Count(x => Gone(at, x)) / (float)_held.Count);
            return most;
            bool Gone(List<Vector3[]> at, (int M, int V) x)
            {
                var p = at[x.M][x.V]; if (Under(at, _skin, p)) return false;
                foreach (var (m, a, b, c) in _skin) if (Vector3.Distance(at[m][a], p) < clear || Vector3.Distance(at[m][b], p) < clear || Vector3.Distance(at[m][c], p) < clear) return false;
                return true;
            }
        }

        /// The largest part of a row that lies on the face in any of the poses: covered at rest, and now ahead of the lips' or chin's
        /// skin at its own height and side. Seen through the open lips there is no such skin, and that is no fault.
        public float Front(IEnumerable<Pose> poses, bool upper)
        {
            var row = _covered[upper ? 1 : 0]; float whole = row.Sum(x => x.Area), sum = 0, most = 0; int n = 0; if (whole <= 0) return 0;
            foreach (float o in poses.AsParallel().AsOrdered().Select(p => { var at = At(p, _seen); var near = new Near(at, _outer); return row.Where(x => On(at, near, x.In(at))).Sum(x => x.Area) / whole; })) { most = MathF.Max(most, o); sum += o; n++; }
            // the worst frame, and how often: one bad frame in a hundred is not as bad as all of them
            return n == 0 ? 0 : (most + sum / n) / 2;
            bool On(List<Vector3[]> at, Near near, Vector3 p) { bool any = false; foreach (var o in near.At(p)) if (Ahead(at, o, p) is { } z) { if (z >= p.Z - 1e-5f) return false; any = true; } return any; }
        }

        /// Moves the hidden corners of a row back into the mouth by the least that keeps it behind the skin in all the poses, never
        /// further than <paramref name="most"/>, softly less to the sides and to the back teeth. How far, and the most of it in front before and after.
        public (float Moved, float Was, float Left) Push(IReadOnlyList<Pose> poses, int row, float most)
        {
            var (tris, free) = Hidden(row); if (free.Count == 0) return (0, 0, 0);
            Vector3 lo = new(9e9f), hi = new(-9e9f); foreach (var (m, v) in free) { lo = Vector3.Min(lo, _rest[m][v]); hi = Vector3.Max(hi, _rest[m][v]); }
            var soft = Vector3.Max((hi - lo) * new Vector3(0.12f, 1, 0.3f), new(1e-4f)); var moved = free.ToDictionary(x => x, _ => 0f); var which = _parts.Select(m => new bool[m.VertexCount]).ToList();
            foreach (var (m, a, b, c) in _outer.Concat(tris)) which[m][a] = which[m][b] = which[m][c] = true;
            float whole = tris.Sum(t => Area(t)); var (need, left) = Through(); float was = left;
            for (int round = 0; round < 3 && need.Count > 0 && most > 0; round++)
            {
                foreach (var x in free)
                {
                    var p = _rest[x.M][x.V]; float by = 0; foreach (var (at, far) in need) by = MathF.Max(by, far * MathF.Exp(-((p - at) / soft).LengthSquared() / 2));
                    if (by > 1e-5f) moved[x] = MathF.Min(_rim.Contains(x) ? most / 4 : most, moved[x] + by);
                }
                foreach (var g in moved.Where(x => x.Value > 0).GroupBy(x => x.Key.M)) { var now = (Vector3[])_parts[g.Key].Positions.Clone(); foreach (var (x, by) in g) now[x.V].Z = _rest[x.M][x.V].Z - by; _parts[g.Key].Positions = now; }
                (need, left) = Through();
            }
            return (moved.Values.Max(), was, left);

            float Area((int M, int A, int B, int C) t) { Vector3 a = _rest[t.M][t.A], b = _rest[t.M][t.B], c = _rest[t.M][t.C]; return MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2 + 1e-12f; }
            // skin far behind is the throat or the cheek past an open mouth, not what covers the place
            // how much deeper each place would have to be, the most of all poses, and the largest share in front in one of them
            (List<(Vector3 At, float Far)> Need, float Left) Through()
            {
                var by = new Dictionary<Vector3, float>(); float worst = 0; var free3 = free.Select(x => _rest[x.M][x.V]).ToHashSet();
                Parallel.ForEach(poses, pose =>
                {
                    var at = At(pose, which); var near = new Near(at, _outer); var mine = new Dictionary<Vector3, float>(); float on = 0;
                    foreach (var t in tris)
                        foreach (var o in Spots)
                        {
                            var p = new Spot(t.M, t.A, t.B, t.C, o, 0).In(at); float? skin = null; foreach (var s in near.At(p)) if (Ahead(at, s, p) is { } z && !(z <= skin)) skin = z;
                            if (!(skin < p.Z - 1e-5f) || p.Z - skin > 0.2f * _deep) continue; on += Area(t) / Spots.Length; float far = p.Z - skin.Value + 0.0004f;
                            foreach (int v in new[] { t.A, t.B, t.C }) if (_rest[t.M][v] is var q && free3.Contains(q)) mine[q] = MathF.Max(mine.GetValueOrDefault(q), far);
                        }
                    lock (by) { worst = MathF.Max(worst, on / whole); foreach (var (q, far) in mine) by[q] = MathF.Max(by.GetValueOrDefault(q), far); }
                });
                return ([.. by.Select(x => (x.Key, x.Value))], worst);
            }
        }

        /// A row back at its own place.
        public void Rest(int row) { foreach (var g in Hidden(row).Free.GroupBy(x => x.M)) { var now = (Vector3[])_parts[g.Key].Positions.Clone(); foreach (var (m, v) in g) now[v] = _rest[m][v]; _parts[g.Key].Positions = now; } }

        /// What of a row is hidden at rest and may move: its triangles, and their corners. A tooth or tongue in sight stays whole, and so
        /// does each corner that is joined to the skin one sees. Of the mouth's inside only what is hidden from the sides, above and below too.
        (List<(int M, int A, int B, int C)> Tris, List<(int M, int V)> Free) Hidden(int row)
        {
            if (_hidden[row] is { } known) return known; var tris = new List<(int M, int A, int B, int C)>(); if (_skin.Count == 0 || _outer.Count == 0) return (_hidden[row] = (tris, [])).Value;
            var shown = new HashSet<Vector3>(); foreach (var (m, a, b, c) in _outer) foreach (int v in new[] { a, b, c }) shown.Add(_rest[m][v]);
            IEnumerable<(int M, int A, int B, int C)> All() { for (int i = 0; i < _parts.Count; i++) { var ix = _parts[i].Indices; for (int t = 0; t + 2 < ix.Length; t += 3) yield return (i, (int)ix[t], (int)ix[t + 1], (int)ix[t + 2]); } }
            bool In(int m, int v) => _rest[m][v] is var p && p.X >= _lo.X && p.X <= _hi.X && p.Y >= _lo.Y && p.Y <= _hi.Y && p.Z >= _lo.Z;
            if (row == Lining)
            {
                var outer = _outer.Concat(Hidden(Lower).Tris).Concat(Hidden(Upper).Tris).ToHashSet(); tris.AddRange(_skin.Where(t => In(t.M, t.A) && In(t.M, t.B) && In(t.M, t.C) && !outer.Contains(t))); Dictionary<Vector3, bool> under;
                Vector3[] from = [Vector3.UnitZ, new(1, 0, 1), new(-1, 0, 1), new(0, 1, 1), new(0, -1, 1)]; var cover = _skin.Where(s => Mid(_rest, s).Z > _lo.Z).ToList();
                under = tris.SelectMany(t => new[] { _rest[t.M][t.A], _rest[t.M][t.B], _rest[t.M][t.C] }).Distinct().AsParallel().AsOrdered().Select(p => (P: p, Hid: !shown.Contains(p) && from.All(d => cover.Any(s => Hit(s, p, d))))).ToDictionary(x => x.P, x => x.Hid);
                foreach (var (p, h) in under) if (!h) shown.Add(p);
                // its edge, laid on the lip's as a part of its own: a little back from there the lip still hides it
                foreach (var g in tris.GroupBy(t => t.M).Where(g => g.Count() > _outer.Count(o => o.M == g.Key)))
                {
                    float at = 0.025f * _deep; var lip = _outer.Where(o => o.M != g.Key).ToList(); var ends = lip.SelectMany(o => new[] { _rest[o.M][o.A], _rest[o.M][o.B], _rest[o.M][o.C] }).Distinct().ToList();
                    foreach (var same in g.Concat(_outer.Where(o => o.M == g.Key)).SelectMany(t => new[] { t.A, t.B, t.C }).Distinct().GroupBy(v => _rest[g.Key][v]))
                        if (ends.Any(q => Vector3.Distance(q, same.Key) < at) || lip.Any(o => Ahead(_rest, o, same.Key) is { } z && MathF.Abs(z - same.Key.Z) < at)) foreach (int v in same) _rim.Add((g.Key, v));
                }
                bool Set(int m, int v) => shown.Contains(_rest[m][v]) && !_rim.Contains((m, v)); tris.RemoveAll(t => Set(t.M, t.A) && Set(t.M, t.B) && Set(t.M, t.C));
            }
            else
            {
                // pieces joined at their corners: a row's back teeth are often the head's or the jaw's by weight, and go along unless
                // the piece is part of the face. A piece of both rows is the one's that has more of it
                var root = new Dictionary<Vector3, Vector3>(); Vector3 Root(Vector3 p) { while (root.TryGetValue(p, out var up) && up != p) p = up; return p; } var all3 = All().Where(t => _kind[t.M][t.A] is > 0 and < 4 && _kind[t.M][t.B] is > 0 and < 4 && _kind[t.M][t.C] is > 0 and < 4).ToList();
                foreach (var t in all3) { var a = Root(_rest[t.M][t.A]); root.TryAdd(a, a); foreach (int v in new[] { t.B, t.C }) { var b = Root(_rest[t.M][v]); root.TryAdd(b, b); if (b != a) root[b] = a; } }
                var face = shown.Where(root.ContainsKey).Select(Root).ToHashSet(); var has = new Dictionary<Vector3, int[]>();
                foreach (var t in all3) { var r = Root(_rest[t.M][t.A]); if (!has.TryGetValue(r, out var n)) has[r] = n = new int[4]; foreach (int v in new[] { t.A, t.B, t.C }) n[_kind[t.M][v]]++; }
                foreach (var t in all3)
                {
                    var r = Root(_rest[t.M][t.A]); int[] k = [_kind[t.M][t.A], _kind[t.M][t.B], _kind[t.M][t.C]]; bool whole = !face.Contains(r) && has[r][1] + has[r][2] > 0.2f * has[r][3];
                    if (whole ? has[r][1] >= has[r][2] == (row == Lower) : k.All(x => x == row + 1)) tris.Add(t);
                }
                var own = tris.ToHashSet(); var near = new Near(_rest, [.. _skin.Where(t => !own.Contains(t))]); var piece = new Dictionary<Vector3, (int Open, int All)>(); var bare = new List<Vector3>();
                foreach (var t in tris)
                {
                    int open = Spots.Count(o => { var p = new Spot(t.M, t.A, t.B, t.C, o, 0).In(_rest); return !near.At(p).Any(s => Ahead(_rest, s, p) >= p.Z); }); var r = Root(_rest[t.M][t.A]); var (n, all) = piece.GetValueOrDefault(r); piece[r] = (n + open, all + Spots.Length);
                    if (open > 0) bare.AddRange([_rest[t.M][t.A], _rest[t.M][t.B], _rest[t.M][t.C]]);
                }
                shown.UnionWith(bare); tris.RemoveAll(t => piece[Root(_rest[t.M][t.A])] is var (n, all) && n > 0.05f * all);
            }
            return (_hidden[row] = (tris, [.. tris.SelectMany(t => new[] { (t.M, t.A), (t.M, t.B), (t.M, t.C) }).Concat(row == Lining ? _rim : []).Distinct().Where(x => _rim.Contains(x) || !shown.Contains(_rest[x.M][x.Item2]))])).Value;
        }

        /// Whether a line from a point meets a piece of skin.
        bool Hit((int M, int A, int B, int C) t, Vector3 p, Vector3 d)
        {
            Vector3 a = _rest[t.M][t.A], e = _rest[t.M][t.B] - a, f = _rest[t.M][t.C] - a, h = Vector3.Cross(d, f); float det = Vector3.Dot(e, h); if (MathF.Abs(det) < 1e-14f) return false;
            var s = p - a; float u = Vector3.Dot(s, h) / det; if (u < 0 || u > 1) return false; var q = Vector3.Cross(s, e); float w = Vector3.Dot(d, q) / det; return w >= 0 && u + w <= 1 && Vector3.Dot(f, q) / det > 1e-4f;
        }
        readonly (List<(int M, int A, int B, int C)> Tris, List<(int M, int V)> Free)?[] _hidden = new (List<(int M, int A, int B, int C)>, List<(int M, int V)>)?[3];

        /// The skin sorted into squares as seen from the front, for a face of thousands of triangles is asked in dozens of poses.
        sealed class Near
        {
            const int N = 32; readonly List<(int M, int A, int B, int C)>?[] _in = new List<(int M, int A, int B, int C)>?[N * N]; readonly Vector3 _lo = new(9e9f), _size;
            public Near(List<Vector3[]> at, List<(int M, int A, int B, int C)> skin)
            {
                var hi = new Vector3(-9e9f); foreach (var (m, a, b, c) in skin) foreach (int v in new[] { a, b, c }) { _lo = Vector3.Min(_lo, at[m][v]); hi = Vector3.Max(hi, at[m][v]); }
                _size = Vector3.Max(hi - _lo, new(1e-6f)) / N;
                foreach (var t in skin)
                {
                    Vector3 a = at[t.M][t.A], b = at[t.M][t.B], c = at[t.M][t.C], l = Vector3.Min(a, Vector3.Min(b, c)), h = Vector3.Max(a, Vector3.Max(b, c));
                    for (int x = X(l.X); x <= X(h.X); x++) for (int y = Y(l.Y); y <= Y(h.Y); y++) (_in[y * N + x] ??= []).Add(t);
                }
            }
            int X(float x) => Math.Clamp((int)((x - _lo.X) / _size.X), 0, N - 1); int Y(float y) => Math.Clamp((int)((y - _lo.Y) / _size.Y), 0, N - 1);
            public List<(int M, int A, int B, int C)> At(Vector3 p) => _in[Y(p.Y) * N + X(p.X)] ?? [];
        }

        /// The skin right over a point at rest: its corners, each with its share there.
        public (int M, (int V, float Share)[] On)? Over(Vector3 p)
        {
            var best = (Z: float.MaxValue, T: (M: -1, A: 0, B: 0, C: 0)); foreach (var o in _outer) if (Ahead(_rest, o, p) is { } z && z >= p.Z && z < best.Z) best = (z, o);
            var t = best.T; if (t.M < 0) return null; Vector3 a = _rest[t.M][t.A], b = _rest[t.M][t.B], c = _rest[t.M][t.C]; float d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            float u = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / d, w = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / d; return (t.M, [(t.A, 1 - u - w), (t.B, u), (t.C, w)]);
        }

        /// A row's own corners.
        public IEnumerable<(int M, int V)> Row(bool upper) => _kind.SelectMany((k, i) => Enumerable.Range(0, k.Length).Where(v => k[v] == (upper ? 2 : 1)).Select(v => (i, v)));

        /// The skin over a row at rest, corner by corner.
        public IEnumerable<(int M, int V)> Cover(bool upper)
        {
            foreach (var x in _covered[upper ? 1 : 0]) if (Over(x.In(_rest)) is { } skin) foreach (var (v, _) in skin.On) yield return (skin.M, v);
        }
    }

    /// Whether some of the skin lies straight under a point.
    static bool Under(List<Vector3[]> at, List<(int M, int A, int B, int C)> skin, Vector3 p)
    {
        foreach (var (m, ia, ib, ic) in skin)
        {
            Vector3 a = at[m][ia], b = at[m][ib], c = at[m][ic]; if (a.Y > p.Y && b.Y > p.Y && c.Y > p.Y) continue;
            float d = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z); if (MathF.Abs(d) < 1e-12f) continue;
            float u = ((p.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (p.Z - a.Z)) / d, w = ((b.X - a.X) * (p.Z - a.Z) - (p.X - a.X) * (b.Z - a.Z)) / d;
            if (u >= 0 && w >= 0 && u + w <= 1 && a.Y + u * (b.Y - a.Y) + w * (c.Y - a.Y) < p.Y) return true;
        }
        return false;
    }
}
