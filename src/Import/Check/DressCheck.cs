using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Check;

/// Whether a character's legs show through her long skirt when she is the player: her own cloth (the game's data and
/// solver rules, <see cref="GameCloth"/>) run through Link's moves at his speeds, the drawn skirt carried by it, and the
/// share of the leg points the skirt covers standing still that came out through it (<see cref="LegsThrough"/>).
/// No window and no GL: runs on any thread.
public static class DressCheck
{
    /// A move: one of Link's clips (the names to try, "|" between them), played from its first frame for a number of seconds, the character carried forward.
    /// <param name="Speed">forward speed on young Link (m/s); adults ×1.5; null: from the clip's feet</param>
    /// <param name="Up">take-off speed upward (m/s; 0: on the ground)</param>
    /// <param name="Drop">how far below the take-off the landing is (m): a jump or step off a ledge</param>
    /// <param name="Words">the move in a sentence ("when running")</param>
    public sealed record Move(string Name, string Clip, float Seconds, string Words, float? Speed = null, float Up = 0, float Drop = 0)
    {
        public bool Airborne => Up > 0 || Drop > 0;
        /// When an airborne move lands: y(t) = Up t − g t²/2 reaches −Drop.
        public float LandTime => Airborne ? (Up + MathF.Sqrt(Up * Up + 2 * 9.81f * Drop)) / 9.81f : -1;
    }

    /// Link's moves: idle, walk 1.4, run 4, roll 4.5 m/s, a crouch, a running jump off a ledge (landing 1 m lower), the
    /// jump attack (landing level), walking off a ledge (falling 1.5 m).
    public static readonly Move[] Moves =
    [
        new("idle", "Wait", 3, "standing still"), new("walk", "Move_Walk", 3, "walking", Speed: 1.4f), new("run", "Move_Run", 3, "running", Speed: 4f),
        new("roll", "Rolling_Long", 1.4f, "rolling", Speed: 4.5f), new("crouch", "Guard_Crouch|Bottle_Catch_Squat", 2, "crouching"),
        new("jump", "Jump_Run_FootL", 1.6f, "jumping", Speed: 3.5f, Up: 2.6f, Drop: 1.0f),
        new("jumpatk", "Sword_Attack_Jump", 1.2f, "doing the jump attack", Speed: 3f, Up: 2.2f),
        new("fall", "Fall_FootL", 1.4f, "falling", Speed: 2f, Drop: 1.5f),
    ];

    static readonly string[] NotGarment = ["Skin", "Hair", "Eye", "Face", "Teeth", "Brow", "lash", "Tongue", "Mouth", "Lip", "Leather", "Boots", "Shoe"];

    /// Whether a material is a garment's (not skin, hair, the face or footwear).
    public static bool IsGarment(string material) => !NotGarment.Any(x => material.Contains(x, StringComparison.OrdinalIgnoreCase));

    /// A bone of the leg itself (the thigh, shin and foot and their helpers): what boots and leggings follow.
    public static bool OnLeg(string n) => n.StartsWith("Leg_", StringComparison.Ordinal) || n.StartsWith("Ankle", StringComparison.Ordinal) || n.StartsWith("Toe", StringComparison.Ordinal)
        || n.StartsWith("Ph_Calf", StringComparison.Ordinal) || n.StartsWith("Ph_Knee", StringComparison.Ordinal) || n.StartsWith("Ph_Leg", StringComparison.Ordinal) || n.StartsWith("Ph_Ankle", StringComparison.Ordinal);

    public static bool IsAdult(PreviewModel model) => ClipBinding.PelvisHeight(model) > 0.75f;

    /// The model's bone matrices with every bone the cloth writes on its simulated triangle, as the game does it
    /// (hclSimpleMeshBoneDeformOperator): each keeps its bind offset (the cloth file's own: <see cref="GameCloth.Sim.Bind"/>)
    /// from the triangle's frame, the bones under it follow.
    public static Matrix4x4[] WithCloth(PreviewModel model, Pose pose, Matrix4x4 place, IEnumerable<GameCloth.Sim> sims)
    {
        var driven = new Dictionary<int, Matrix4x4>();
        foreach (var sim in sims)
        {
            var m = sim.Data;
            foreach (var (bone, a, b, c) in m.BoneTriangles)
                if (model.Bone(bone) is int bi and >= 0 && a < m.Rest.Length && b < m.Rest.Length && c < m.Rest.Length
                    && Matrix4x4.Invert(GameCloth.Frame(m.Rest[a], m.Rest[b], m.Rest[c]), out var restInv))
                    driven[bi] = sim.Bind(bi) * restInv * GameCloth.Frame(sim.P[a], sim.P[b], sim.P[c]);
        }
        var w = new Matrix4x4[model.Bones.Count];
        for (int i = 0; i < w.Length; i++)
        {
            if (driven.TryGetValue(i, out var t)) { w[i] = t; continue; }
            int p = model.Bones[i].Parent;
            w[i] = PreviewModel.Local(pose.Scale[i], pose.Rotation[i], pose.Translation[i]) * (p >= 0 ? w[p] : place);
        }
        return w;
    }

    /// A move on a model, frame by frame, the character carried along (after a second of settling in the first pose:
    /// negative <c>K</c>).
    /// <param name="rule">the character's helper bones (<see cref="Rule"/>): turned after the clip and before the cloth runs, as in
    /// game, so the cloth's reference goes with them; null: the clip's own tracks only</param>
    public static IEnumerable<(int K, float T, Pose Pose, Matrix4x4 Place, Matrix4x4[] World)> Frames(PreviewModel model, Move move, SkeletalClip clip, float fps, IReadOnlyCollection<string>? leftOut = null, HelperBones? rule = null)
    {
        float speed = (move.Speed ?? 0) * (IsAdult(model) ? 1.5f : 1f), land = move.LandTime;
        var bind = GamePlayback.Bind(clip, model, BuildPlayback.Swapped, null, leftOut);
        for (int k = (int)-fps; k < (int)(move.Seconds * fps); k++)
        {
            float t = Math.Max(0, k) / fps, f = t * 30;
            float frame = clip.FrameCount <= 1 ? 0 : move.Airborne ? Math.Min(f, clip.FrameCount - 1) : f % (clip.FrameCount - 1);
            var pose = Pose.Bind(model);
            bind.ResetUnbound(pose);
            clip.Sample(frame, pose, bind);
            rule?.Apply(pose);
            float ta = move.Airborne ? Math.Min(t, land) : t;
            var place = Matrix4x4.CreateTranslation(0, move.Airborne ? move.Up * ta - 9.81f * 0.5f * ta * ta : 0, speed * ta);
            var w = model.World(pose);
            for (int i = 0; i < w.Length; i++) w[i] *= place;
            yield return (k, t, pose, place, w);
        }
    }

    /// <param name="Worst">the most of the leg (% of the points the skirt covers standing still) out through it in any frame</param>
    /// <param name="Mean">the share over all the move's frames: a single bad frame against every stride</param>
    public sealed record Shown(Move Move, double Worst, double Mean);

    /// Fewer leg points than this under the skirt are too few to judge by.
    const int Fewest = 30;

    /// The helper bones of the player's pack that the long garments hang from (a skirt's first ring, turned by the thighs), or
    /// null when it has none. Only those whose every input is known: a rule half read would hold the skirt where the game doesn't.
    internal static HelperBones? Rule(byte[]? pack, string player, PreviewModel model, IReadOnlyList<GameCloth> cloth)
    {
        if (Mods.DressFindings.HelperOf(pack, player) is not { } doc) return null;
        var under = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bone in Long(model, cloth).SelectMany(m => m.SimSkin ?? []).SelectMany(x => x).Select(x => x.Bone).Distinct())
            for (int b = model.Bone(bone); b >= 0 && under.Add(model.Bones[b].Name); b = model.Bones[b].Parent) { }
        return HelperBones.From(doc, model, under.Contains)?.Known.ToHashSet(StringComparer.Ordinal) is { Count: > 0 } known ? HelperBones.From(doc, model, known.Contains) : null;
    }

    /// Every move, with all the model's long garments simulated. Empty when the cloth has none, or the model no legs.
    /// <param name="asBefore">the solver as it first was (the model's bind, no bend links or folds). For
    /// <see cref="DressChoice"/>, whose pick is written into swaps the user knows: with the newer solver 6 of the game's 28 adults
    /// with long skirts would get another cut, and only a look in the game can say whether a better one.</param>
    public static List<Shown> Run(PreviewModel model, IReadOnlyList<GameCloth> cloth, IReadOnlyList<(Move Move, SkeletalClip Clip)> moves, IReadOnlyCollection<string>? leftOut = null, float fps = 30, HelperBones? rule = null, bool asBefore = false)
    {
        var garments = Long(model, cloth);
        if (garments.Count == 0) return [];
        var driven = garments.SelectMany(m => m.BoneTriangles).Select(b => b.Bone).ToHashSet(StringComparer.Ordinal);
        var thru = new[] { false, true }.Select(sewn => new LegsThrough(model, IsGarment, OnLeg, driven, sewn)).Where(t => t.Points >= Fewest).ToList();
        if (thru.Count == 0) return [];
        var res = new Shown[moves.Count];
        int every = Math.Max(1, (int)MathF.Round(fps / 15));
        Parallel.For(0, moves.Count, i =>
        {
            var (move, clip) = moves[i];
            var sims = garments.Select(m => new GameCloth.Sim(model, m, asBefore) { FileOrder = true, Bends = !asBefore }).ToList();
            double worst = 0, sum = 0; int n = 0;
            foreach (var (k, _, pose, place, w) in Frames(model, move, clip, fps, leftOut, rule))
            {
                foreach (var s in sims) s.Step(w, 1 / fps);
                if (k < 0 || k % every != 0) continue;
                var cw = WithCloth(model, pose, place, sims);
                var skin = new Matrix4x4[cw.Length];
                for (int b = 0; b < skin.Length; b++) skin[b] = model.Bones[b].InverseBind * cw[b];
                double t = thru.Max(x => x.Measure(skin, cw));
                worst = Math.Max(worst, t); sum += t; n++;
            }
            res[i] = new Shown(move, worst, n == 0 ? 0 : sum / n);
        });
        return [.. res];
    }

    /// The long garments (<see cref="PlayerDress.IsLong"/>) the cloth carries on the model.
    static List<GameCloth.Mesh> Long(PreviewModel model, IReadOnlyList<GameCloth> cloth) =>
        new[] { "Skl_Root", "Leg_1_L", "Leg_1_R", "Leg_2_L", "Leg_2_R", "Ankle_L", "Ankle_R" }.Any(b => model.Bone(b) < 0) ? []
        : [.. cloth.SelectMany(c => c.Meshes).Where(m => m.BoneTriangles.Count > 0 && PlayerDress.IsLong(m, model))];

    // ------------------------------------------------------------------ in words

    /// A move shows legs all along from this share on average (%), and for a moment from this share in its worst frame.
    const double Often = 15, Moment = 20;

    /// <param name="Often">legs show all along a move, not just for a moment</param>
    public sealed record Finding(bool Often, string Text);

    /// What to say about the moves, or null when the skirt keeps the legs in.
    public static Finding? Say(IReadOnlyList<Shown> shown)
    {
        static string List(IEnumerable<string> x) { var l = x.ToList(); return l.Count < 2 ? string.Concat(l) : $"{string.Join(", ", l.Take(l.Count - 1))} and {l[^1]}"; }
        var often = shown.Where(s => s.Mean >= Often).OrderByDescending(s => s.Mean).ToList();
        var brief = shown.Except(often).Where(s => s.Worst >= Moment).OrderByDescending(s => s.Worst).ToList();
        if (often.Count > 0) return new(true, $"Legs show through the skirt when {List(often.Select(s => $"{s.Move.Words} ({s.Mean:0}%)"))}.");
        return brief.Count == 0 ? null : new(false, $"Legs show through the skirt for a moment when {List(brief.Select(s => $"{s.Move.Words} (up to {s.Worst:0}%)"))}.");
    }

    /// The check on a playable character's files. Null: no long skirt, or nothing shows.
    /// <param name="player">Player_Adult or Player_Child: whose clips the model plays</param>
    /// <param name="game">a game file (plain) by romfs path</param>
    /// <param name="asBefore">the solver the known warnings were made with (<see cref="Run"/>). The newer one isn't shown to be better
    /// for skirts (against the running game it does no better than a skirt at rest), so the words stay as users know them
    /// until a recording with skirts says otherwise; <see cref="DressChoice"/> then changes with it</param>
    /// <param name="pack">the player's actor pack as it is worn (plain), for its helper bones: only the newer solver uses them</param>
    public static Finding? Check(byte[] modelPlain, IEnumerable<byte[]> cloth, string player, Func<string, byte[]?> game, bool asBefore = true, byte[]? pack = null)
    {
        var cloths = cloth.Select(b => new GameCloth(b)).ToList();
        if (cloths.Count == 0) return null;
        var model = PreviewModelLoader.Load(modelPlain);
        if (Long(model, cloths).Count == 0) return null;
        var leftOut = game(Mods.ResourcePaths.Model(player, player)) is { } link ? SwapTracks.Garment(link, modelPlain) : [];
        return Say(Run(model, cloths, Clips(player, game), leftOut, rule: asBefore ? null : Rule(pack, player, model, cloths), asBefore: asBefore));
    }

    /// The player whose model file this is; null: another character's.
    internal static string? Player(string modelRomfs) => new[] { "Player_Adult", "Player_Child" }.FirstOrDefault(p => modelRomfs == Mods.ResourcePaths.Model(p, p));

    /// Link's clip for each move (the first of its names he has); a move he has no clip for is left out.
    public static List<(Move Move, SkeletalClip Clip)> Clips(string player, Func<string, byte[]?> game)
    {
        var archives = new[] { "01", "02", "03", "04", "Cba" }.Select(s => (Key: player + s, Plain: game($"Model/{player}_{s}_Animation.anim.bfres.zs")))
            .Where(a => a.Plain != null).Select(a => Fit.ClipPoses.Archive(a.Key, a.Plain!)).ToList();
        var res = new List<(Move, SkeletalClip)>();
        foreach (var m in Moves)
            if (m.Clip.Split('|').Select(n => archives.Select(a => a.FindSkeletal(n)).FirstOrDefault(c => c != null)).FirstOrDefault(c => c != null) is { } clip) res.Add((m, clip));
        return res;
    }

    /// The check as the last step of <see cref="PlayerFinish"/>, on the files as they will be written: what shows goes into
    /// the swap's warnings (a moment only: its notes). Never throws for the model's data.
    internal static void Step(PlayerFinish.Inputs i, PlayerFinish.Outcome o)
    {
        try
        {
            // the pause menu's own copy of the cloth isn't worn in play
            var cloth = i.Character.Cloth.Where(p => !p.Contains("_Inventory", StringComparison.Ordinal)).Select(o.Final).OfType<byte[]>();
            if (o.Final(i.Character.Model) is { } model && Check(model, cloth, i.Player, i.Game) is { } f) (f.Often ? o.Warnings : o.Notes).Add(f.Text);
        }
        catch (Exception e) when (Expected(e)) { o.Notes.Add($"The skirt check couldn't run on the model ({e.Message})."); }
    }

    internal static bool Expected(Exception e) => (e is AggregateException a ? a.InnerExceptions[0] : e)
        is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or NullReferenceException or KeyNotFoundException;
}
