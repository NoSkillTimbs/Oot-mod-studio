using System.Diagnostics;
using System.Numerics;
using OotModStudio.Import;
using OotModStudio.Import.Check;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Preview.Animation;

/// A preview's hair and collar moved by the character's own cloth file (<see cref="GameCloth"/>). Only those: against a
/// recording of the running game the solver is nearer than hair at rest, for caps, skirts and belts it isn't, so their
/// bones are left as the caller has them.
///
/// It steps once per frame of the clip, at the game's rate, however often the picture is drawn, and a picture between two
/// steps gets what is between them. It plays the clip itself (<see cref="Use"/>), so it can start anywhere: a second of the
/// clip is run before the first picture, as if it had been playing. All calls are the window's thread's; the slow parts
/// (<see cref="Load"/>, a start that takes long) run beside it. Nothing runs unless pictures are asked for (<see cref="Put"/>).
public sealed class GameClothPlayer
{
    /// The line a window shows while the hair is played.
    public const string Approximate = "Hair: approximate, it can move differently in the game";

    const float Rate = 30;
    /// Frames run before the first picture.
    const int RunUp = 30;
    /// A gap up to this many frames is caught up with; a longer one (a jump, a window that was hidden) starts again.
    const int Gap = 8;
    /// A frame that takes longer (ms) halves the rate; a start that takes longer leaves the window's thread.
    const double SlowFrame = 8, SlowStart = 4;

    readonly PreviewModel _model;
    readonly List<GameCloth.Mesh> _meshes;
    readonly int[] _bones;
    readonly HelperBones? _rule; readonly int[] _ruled = [];
    HashSet<string> _pieces = new(StringComparer.Ordinal);
    bool _otherPieces, _ranAway;
    Clip? _clip;
    State? _now, _shown;
    Task<State?>? _starting;
    int _stride = 1;
    double _ms = -1;

    /// A clip as the preview plays it. <paramref name="Sample"/> puts a frame on a pose; it is called from a worker too, so
    /// it must not share anything that changes (a <see cref="ClipBinding"/>) with the window's own.
    public sealed record Clip(Action<float, Pose> Sample, int Frames, bool Loops);

    /// The simulation at two whole frames, one step apart, and what each driven bone is to its parent there.
    sealed class State
    {
        public required List<GameCloth.Sim> Sims;
        public required Clip Of;
        public required int Stride;    // frames from the one before the last step to the last
        public required Pose Pose;
        public int At;                 // the later of the two frames, counted on through loops
        public int Turns;              // frames of the loops gone by
        public Matrix4x4 Round = Matrix4x4.Identity, Back = Matrix4x4.Identity;   // how far one round of the clip takes the character
        public Matrix4x4 Place = Matrix4x4.Identity; public int Rounds;           // where it stands after the rounds so far
        public float Last;             // the frame last asked for
        public double Ms;
        public (Vector3 S, Quaternion R, Vector3 T)?[] A = [], B = [];
    }

    GameClothPlayer(PreviewModel model, List<GameCloth.Mesh> meshes, IEnumerable<GameCloth.Mesh> others, bool hair, (HelperBones Rule, int[] Bones)? rule)
    {
        if (rule is var (r, on)) (_rule, _ruled) = (r, on);
        _model = model; _meshes = meshes; Hair = hair;
        HashSet<int> Driven(IEnumerable<GameCloth.Mesh> of) => [.. of.SelectMany(m => m.BoneTriangles).Select(b => model.Bone(b.Bone)).Where(b => b >= 0)];
        var mine = Driven(meshes);
        _bones = [.. mine.Concat(Between(model, mine, Driven(others))).Order()];
    }

    /// The physics bones a strand hangs from, or that hang from it, without a triangle of their own (the first bone of Malon's
    /// hair). The game leaves them as the clip has them; <see cref="ClothSim"/> swings them, and the whole strand with them.
    /// Not one that carries or hangs from a bone of the cloth that isn't played here: that stays as it is.
    static IEnumerable<int> Between(PreviewModel model, HashSet<int> mine, HashSet<int> others)
    {
        int Up(int b) => model.Bones[b].Parent;
        var over = new HashSet<int>(); var overOthers = new HashSet<int>();
        foreach (int d in mine) for (int b = Up(d); b >= 0; b = Up(b)) over.Add(b);
        foreach (int d in others) for (int b = Up(d); b >= 0; b = Up(b)) overOthers.Add(b);
        bool Under(int b) { for (b = Up(b); b >= 0; b = Up(b)) { if (mine.Contains(b)) return true; if (others.Contains(b)) return false; } return false; }
        return Enumerable.Range(0, model.Bones.Count).Where(b => model.Bones[b].Name.StartsWith("Ph_", StringComparison.Ordinal)
            && !mine.Contains(b) && !others.Contains(b) && !overOthers.Contains(b) && (over.Contains(b) || Under(b)));
    }

    /// Some of what it plays is hair (else only a collar).
    public bool Hair { get; }
    /// The model's bones it moves; no other bone of a pose is touched.
    public IReadOnlyList<int> Bones => _bones;
    public IReadOnlyList<string> Meshes => [.. _meshes.Select(m => m.Name)];
    /// What a step takes (ms, over the last ones; below 0: none yet), and whether it runs at half the rate for that.
    public double StepMs => _ms;
    public bool HalfRate => _stride > 1;
    /// Steps taken so far, and the time a step may take before the rate is halved (tests).
    internal int Steps => _steps;
    internal double SlowAt { get; set; } = SlowFrame;
    int _steps;
    /// A start on a worker has ended (raised there): a picture that stands still can be drawn again.
    public event Action? Started;

    /// A character's cloth files, with what its helper-bone document says (a player's; null: not known).
    public sealed class Cloth(IEnumerable<byte[]> files) : List<byte[]>(files) { public Dictionary<string, object?>? Rule { get; init; } }

    /// The cloth files a character's pack names, the first of <paramref name="actors"/> that has any.
    /// <param name="read">a file as the model shown would have it (plain), by romfs path; null: there is none</param>
    public static Cloth Files(IEnumerable<string> actors, Func<string, byte[]?> read)
    {
        foreach (var actor in actors)
        {
            var pack = read(ResourcePaths.ActorPack(actor));
            if (DressFindings.ClothOf(pack, actor).Select(read).OfType<byte[]>().ToList() is not { Count: > 0 } files) continue;
            return new(files) { Rule = GameDrawModel.IsPlayer(actor) ? DressFindings.HelperOf(pack, actor) : null };
        }
        return new([]);
    }

    /// The hair and collar of <paramref name="cloth"/> that the model draws; null when there is none (the hair then stands as
    /// the caller has it, as hair without cloth does in game). Slow: not for the window's thread.
    /// <param name="hair">meshes known to hold hair whatever they are called (an import's, on a strand of Link's cap)</param>
    public static GameClothPlayer? Load(PreviewModel model, IEnumerable<byte[]> cloth, IReadOnlySet<string>? hair = null)
    {
        var meshes = cloth.SelectMany(b => new GameCloth(b).Meshes).Where(m => m.Execution.Contains(GameCloth.Pass.Collide) && m.BoneTriangles.Any(b => model.Bone(b.Bone) >= 0)).ToList();
        if (meshes.Count == 0) return null;
        var drawn = Drawn(model, meshes);
        var takes = meshes.Zip(drawn).Where(x => x.Second.All > 0).Select(x => (Mesh: x.First, Hair: IsHair(x.First, x.Second, hair))).Where(x => x.Hair || IsCollar(x.Mesh)).ToList();
        return takes.Count == 0 ? null : new(model, [.. takes.Select(x => x.Mesh)], meshes.Except(takes.Select(x => x.Mesh)), takes.Any(x => x.Hair), RuleFor(model, [.. takes.Where(x => x.Hair).Select(x => x.Mesh)], (cloth as Cloth)?.Rule));
    }

    /// The helper bones the strands of hair hang from (the first bone of Link's cap and of his belt's strap), as the game
    /// places them after the clip: whatever the model and the clip say, the cloth starts from there. A recording of the
    /// running game has the helper bones no cloth moves where the document puts them; for these two that is taken as read,
    /// since only what the cloth made of them could be recorded.
    static (HelperBones, int[])? RuleFor(PreviewModel model, List<GameCloth.Mesh> hair, Dictionary<string, object?>? doc)
    {
        if (doc == null) return null;
        var on = new HashSet<int>();
        // and what a flat shape they meet is on: the skirt's panel turns with the leg by the document, not by the clip
        var flat = hair.SelectMany(m => m.Planes.Where(f => f.Index >= 32 || m.Masks.Any(x => (x >> f.Index & 1) != 0))).Select(f => f.Bone);
        foreach (var name in hair.SelectMany(m => m.SimSkin ?? []).SelectMany(x => x).Select(x => x.Bone).Concat(flat).Distinct())
            for (int b = model.Bone(name); b >= 0 && on.Add(b); b = model.Bones[b].Parent) { }
        return HelperBones.For(doc, model, on.Select(b => model.Bones[b].Name)) is { } rule && on.Where(b => rule.DrivenBones.Contains(model.Bones[b].Name)).ToArray() is { Length: > 0 } ruled ? (rule, ruled) : null;
    }

    /// The pose the cloth starts from: the clip's, with the helper bones it hangs on where the game has them. Only those: the
    /// ones they are turned by are the caller's.
    void Rule(Pose pose)
    {
        if (_rule == null) return;
        var p = GamePose.Apply(_model, pose, _rule);
        foreach (int b in _ruled) (pose.Scale[b], pose.Rotation[b], pose.Translation[b]) = (p.Scale[b], p.Rotation[b], p.Translation[b]);
    }

    /// Hair by the name the game gives it, because the caller knows, or because what hangs on its bones is drawn as hair.
    static bool IsHair(GameCloth.Mesh m, (double All, double Hair) drawn, IReadOnlySet<string>? known) =>
        LinkCapCloth.IsHair(m.Name) || known?.Contains(m.Name) == true || drawn.Hair > drawn.All / 2;

    static bool IsCollar(GameCloth.Mesh m) => m.BoneTriangles.All(b => b.Bone.Contains("Collar", StringComparison.Ordinal));

    /// How much of the model hangs on each mesh's bones (skin weight), and how much of that is hair.
    static (double All, double Hair)[] Drawn(PreviewModel model, List<GameCloth.Mesh> meshes)
    {
        var owner = new int[model.Bones.Count];
        Array.Fill(owner, -1);
        for (int k = 0; k < meshes.Count; k++) foreach (var b in meshes[k].BoneTriangles) if (model.Bone(b.Bone) is >= 0 and var i) owner[i] = k;
        for (int i = 0; i < owner.Length; i++) if (owner[i] < 0 && model.Bones[i].Parent is >= 0 and var p && p < i) owner[i] = owner[p];
        var res = new (double All, double Hair)[meshes.Count];
        foreach (var m in model.Meshes)
        {
            bool hair = ImportPipeline.IsHair(m.Name, model.Materials.ElementAtOrDefault(m.Material)?.Name);
            foreach (var v in m.Indices)
                for (int j = (int)v * m.Influences; j < ((int)v + 1) * m.Influences && j < m.Weights.Length; j++)
                    if (m.Weights[j] > 0 && m.Bones[j] >= 0 && m.Bones[j] < owner.Length && owner[m.Bones[j]] is >= 0 and var k) { res[k].All += m.Weights[j]; if (hair) res[k].Hair += m.Weights[j]; }
        }
        return res;
    }

    /// Another clip (null: none): the next picture starts anew.
    public void Use(Clip? clip) { _clip = clip; _now = null; _shown = null; _starting = null; _ranAway = false; }

    /// The equipment on the character's back in the preview, by the names its shapes have in cloth files
    /// (<see cref="HairOverEquipment.IsPieceName"/>). The hair rests on those shapes and passes through the others', as the
    /// game switches them with the pieces.
    public void Wear(IEnumerable<string> pieces)
    {
        var now = pieces.ToHashSet(StringComparer.Ordinal);
        if (now.SetEquals(_pieces)) return;
        _pieces = now; _otherPieces = true;
        if (_now != null) foreach (var s in _now.Sims) Dress(s, now);
    }

    /// The shapes a stowed sword (with its sheath) or shield has in cloth files, from its actor.
    public static IEnumerable<string> ShapesOf(string actor) =>
        actor.StartsWith("Weapon_Sword_", StringComparison.Ordinal) ? ["Collidable_" + actor["Weapon_".Length..], "Collidable_Sheath_" + actor["Weapon_Sword_".Length..]]
        : actor.StartsWith("Weapon_Shield_", StringComparison.Ordinal) ? ["Collidable_" + actor["Weapon_".Length..]] : [];

    static void Dress(GameCloth.Sim sim, HashSet<string> pieces) => sim.LeaveOut(c => HairOverEquipment.IsPieceName(c.Name) && !pieces.Contains(c.Name));

    /// Puts the hair and collar at a frame of the clip on the pose, over what it has for those bones. False: nothing to put
    /// yet (a start still runs; the pose is as it was).
    /// <param name="still">the picture stands (paused, scrubbed): a frame that isn't the one shown is started anew, not played up to</param>
    public bool Put(Pose pose, float frame, bool still)
    {
        if (_clip is not { } clip || _ranAway || !float.IsFinite(frame)) return false;
        if (_starting is { IsCompleted: true } ended) 
        {
            _starting = null; _now = Ended(ended); _ranAway = _now == null;
            if (_now != null) foreach (var x in _now.Sims) Dress(x, _pieces);   // they may have changed while it ran
        }
        if (_starting == null)
        {
            if (still && _otherPieces) _now = null;
            _otherPieces = false;
            if (_now == null || !Reach(_now, frame, still)) Start(clip, frame);
        }
        if (_ranAway) return false;   // this clip throws the cloth about: its hair stands
        if (_now != null) _shown = _now;
        return _shown is { } s && Write(s, pose);
    }

    static State? Ended(Task<State?> t) => t.IsCompletedSuccessfully ? t.Result : null;

    /// Steps on to the frame. False: it can't be played up to.
    bool Reach(State s, float frame, bool still)
    {
        // a clip of one frame is a pose: it has settled, and stands
        if (s.Of.Frames <= 1) return true;
        // round again: the end of the clip has just been played, which is all a start at its first frames would run
        int turns = s.Of.Loops && !still && frame < s.Last - s.Of.Frames / 2f ? s.Turns + s.Of.Frames : s.Turns;
        float f = frame + turns;
        if (f < s.At - s.Stride || f > s.At + (still ? s.Stride : Gap)) return false;
        s.Turns = turns; s.Last = frame;
        while (s.At < f)
        {
            s.Stride = _stride;   // a new rate goes on from here
            if (!Step(s)) return false;
            Timed(s.Ms);
        }
        return true;
    }

    /// One stall (the computer was busy elsewhere) mustn't pass for a slow computer: that takes several slow steps.
    double Capped(double ms) => Math.Min(ms, 2 * SlowAt);

    internal void Timed(double ms)
    {
        ms = Capped(ms);
        _ms = _ms < 0 ? ms : _ms * 0.9 + ms * 0.1;
        if (_ms > SlowAt) _stride = 2;
    }

    void Start(Clip clip, float frame)
    {
        int stride = _stride; var pieces = _pieces;
        State? Run()
        {
            var s = new State { Sims = [.. _meshes.Select(m => new GameCloth.Sim(_model, m) { FileOrder = true, Planes = true })], Of = clip, Stride = stride, Pose = Pose.Bind(_model), Last = frame };
            foreach (var x in s.Sims) Dress(x, pieces);
            // a clip that walks ends steps ahead of where it began, and the preview puts the character back there: in the game it
            // walks on, and so it does for the cloth, which would be flung across the room
            if (clip.Loops && clip.Frames > 1)
            {
                clip.Sample(0, s.Pose); var from = Root();
                clip.Sample(clip.Frames, s.Pose); var goes = Root();
                if (Matrix4x4.Invert(from, out var inv) && Matrix4x4.Invert(inv * goes, out var back)) (s.Round, s.Back) = (inv * goes, back);
                Matrix4x4 Root() => _model.Bone("Root") is >= 0 and var r ? _model.World(s.Pose)[r] : Matrix4x4.Identity;
            }
            int to = (int)MathF.Ceiling(frame);
            s.At = to - RunUp;
            double all = 0; int n = 0;
            while (s.At < to || n < 2) { if (!Step(s)) return null; all += Capped(s.Ms); n++; }
            s.Ms = all / n;
            return s;
        }
        if (_ms >= 0 && _ms * RunUp < SlowStart) { _now = Run(); _ranAway = _now == null; return; }
        _now = null;
        var task = _starting = Task.Run(Run);
        task.ContinueWith(t => { if (Ended(t) is { } s && ReferenceEquals(_starting, t)) { _ms = s.Ms; Started?.Invoke(); } }, TaskScheduler.Default);
    }

    /// One step: the clip's pose, the cloth on it, and the bones on the cloth. False when the numbers ran away.
    bool Step(State s)
    {
        long t0 = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _steps);
        s.At += s.Stride;
        int n = s.Of.Frames;
        // before the first frame: the end of a clip that goes round, else its first pose
        float f = s.Of.Loops && n > 0 ? (s.At % n + n) % n : Math.Clamp(s.At, 0, Math.Max(0, n));
        s.Of.Sample(f, s.Pose); Rule(s.Pose);
        for (int round = s.Of.Loops && n > 1 ? (int)Math.Floor((double)s.At / n) : 0; s.Rounds != round; s.Rounds += Math.Sign(round - s.Rounds))
            s.Place *= round > s.Rounds ? s.Round : s.Back;
        var body = _model.World(s.Pose);
        for (int i = 0; i < body.Length; i++) body[i] *= s.Place;
        foreach (var x in s.Sims)
        {
            x.Step(body, s.Stride / Rate);
            if (x.P.Any(p => !float.IsFinite(p.X + p.Y + p.Z))) return false;
        }
        var world = DressCheck.WithCloth(_model, s.Pose, s.Place, s.Sims);
        s.A = s.B;
        s.B = new (Vector3, Quaternion, Vector3)?[_bones.Length];
        for (int k = 0; k < _bones.Length; k++)
        {
            int b = _bones[k], p = _model.Bones[b].Parent;
            var up = Matrix4x4.Identity;
            if (p >= 0 && !Matrix4x4.Invert(world[p], out up)) continue;
            if (Matrix4x4.Decompose(world[b] * up, out var scale, out var turn, out var at) && float.IsFinite(scale.LengthSquared() + turn.LengthSquared() + at.LengthSquared())) s.B[k] = (scale, Quaternion.Normalize(turn), at);
        }
        s.Ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        return true;
    }

    bool Write(State s, Pose pose)
    {
        float u = Math.Clamp((s.Last + s.Turns - (s.At - s.Stride)) / s.Stride, 0, 1);
        for (int k = 0; k < _bones.Length; k++)
            if (s.A[k] is { } a && s.B[k] is { } b)
                (pose.Scale[_bones[k]], pose.Rotation[_bones[k]], pose.Translation[_bones[k]]) = (Vector3.Lerp(a.S, b.S, u), Quaternion.Slerp(a.R, b.R, u), Vector3.Lerp(a.T, b.T, u));
        return true;
    }
}
