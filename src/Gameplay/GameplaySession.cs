using System.Diagnostics;
using System.IO.Hashing;

namespace OotModStudio.Gameplay;

public enum SessionStatus { Off, Waiting, Inspecting, Paused, CantSee }

/// The viewer's one background thread. It exists only while inspection mode is on: it looks for the game every 3 s, at
/// below normal priority. Taking a picture makes the game drop a frame, so pictures are taken only while someone needs
/// them (<see cref="Watched"/>, <see cref="RequestPicture"/>). They stay in memory until one is asked to be kept.
public sealed class GameplaySession : IDisposable
{
    /// This many identical pictures in a row and the game can't be seen.
    public const int FrozenAfter = 8;
    static readonly TimeSpan AskedStays = TimeSpan.FromSeconds(2);

    readonly InspectionMode _mode;
    readonly GameWatcher _watcher;
    readonly IWindowCapture _capture;
    readonly GameplayPictures _pictures;
    readonly TimeSpan _pictureEvery, _lookEvery;
    readonly object _gate = new();
    Thread? _thread;
    bool _disposed;
    PictureInstance? _frameOf, _matched;
    LinkMod? _named;
    bool _watched;
    TaskCompletionSource<GameFrame?>? _asked;
    readonly AutoResetEvent _wake = new(false);
    GameFrame? _latest;
    ulong _lastHash;
    int _same;

    public GameplaySession(InspectionMode mode, GameWatcher watcher, IWindowCapture capture, GameplayPictures pictures,
        TimeSpan? pictureEvery = null, TimeSpan? lookEvery = null, Func<GameState, IReadOnlyList<PoseSkeleton>>? skeletons = null)
    {
        _skeletons = skeletons;
        (_mode, _watcher, _capture, _pictures) = (mode, watcher, capture, pictures);
        _pictureEvery = pictureEvery ?? TimeSpan.FromMilliseconds(500);
        _lookEvery = lookEvery ?? TimeSpan.FromSeconds(3);
        mode.Changed += ModeChanged;
        if (mode.On) Start();
    }

    /// Something shown changed; raised on the background thread (or the one that switched the mode).
    public event Action? Updated;

    public SessionStatus Status { get; private set; }
    public GameState? Game { get; private set; }
    /// The last good picture; null when there is none, the game can't be seen, or inspection mode is off.
    public GameFrame? Latest { get { lock (_gate) return _latest; } }
    /// The followed skeleton now; null when the movement isn't being followed.
    public LiveSample? Sample { get { lock (_gate) return _sample; } }
    /// Memory's units per model unit for the followed skeleton; null when none is.
    public float? FollowedScale { get { lock (_gate) return _sample?.Match.Scale; } }
    /// Tests: the pause between fruitless searches.
    internal TimeSpan? PoseRetry;
    /// <see cref="Sample"/> changed, about 30 times a second while following; raised on the following thread.
    public event Action? PoseMoved;
    /// What opens the game's memory (tests give their own).
    internal Func<GameState, IMemory?> OpenMemory = ProcessMemory.Open;
    public bool Running { get { lock (_gate) return _thread is { IsAlive: true }; } }
    /// The background thread (tests and measurements).
    internal Thread? Worker { get { lock (_gate) return _thread; } }

    /// Someone is looking at the live picture (the Gameplay view is on screen).
    public bool Watched
    {
        get { lock (_gate) return _watched; }
        set { lock (_gate) { if (_watched == value) return; _watched = value; } _wake.Set(); }
    }

    /// Asks for one picture (a correction needs it). It is <see cref="Latest"/> when the task ends, so it can be kept at
    /// once; null when the game can't be pictured or inspection mode is off.
    public Task<GameFrame?> RequestPicture()
    {
        Task<GameFrame?> asked;
        lock (_gate)
        {
            if (_disposed || !_mode.On) return Task.FromResult<GameFrame?>(null);
            asked = (_asked ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        _wake.Set();
        return asked;
    }

    void Answer(GameFrame? frame)
    {
        TaskCompletionSource<GameFrame?>? asked;
        lock (_gate) (asked, _asked) = (_asked, null);
        asked?.TrySetResult(frame);
    }

    /// What it is doing, in words.
    public string Says => Status switch
    {
        SessionStatus.Off => "Inspection mode is off",
        SessionStatus.Waiting => "Waiting for the game",
        SessionStatus.Paused => "Paused: the game is minimised",
        SessionStatus.CantSee => "Can't see the game",
        _ => Game?.Instance is { } i ? $"Inspecting {i.ModelName} in {i.TargetName}" : $"Watching {Game?.GameName}",
    };

    /// Whether it is certain that the installed model is what the game shows: the one mod that changes Link has both ages,
    /// or the skeleton that is followed is that mod's, at its own size. Automatic findings need this.
    public bool Confirmed { get { lock (_gate) return Game?.Instance is { } i && IsConfirmed(i); } }

    /// The game holds a character's joints in model units (scale 1.000 measured in the running game); the finder's own
    /// distances are good to a few percent. The same proportions at another size are another character.
    internal const float SizeTolerance = 0.05f;

    /// The mod whose Link is followed: the one the skeleton's file is from, when the size is the model's own and no other
    /// mod's Link has the same skeleton (then either could be on screen). Null: not certain.
    static LinkMod? Followed(GameState? game, PoseMatch match, IReadOnlyList<PoseSkeleton> skeletons)
    {
        if (game == null || MathF.Abs(match.Scale - 1) > SizeTolerance) return null;
        bool Has(LinkMod m, string file) => m.Files.Contains(file, StringComparer.OrdinalIgnoreCase);
        if (game.LinkMods.FirstOrDefault(m => Has(m, match.Skeleton.File)) is not { } mod) return null;
        return skeletons.Any(s => !Has(mod, s.File) && Alike(s, match.Skeleton)) ? null : mod;
    }

    /// The finder couldn't tell these two apart: the same joints, as far from their parents (its own tolerance is wider
    /// than 2%, but it takes the better fit).
    static bool Alike(PoseSkeleton a, PoseSkeleton b)
    {
        var (joints, linked) = b.Rigid;
        return a.Count == b.Count && joints.All(i => a.Bones[i] == b.Bones[i]) && linked.All(i => MathF.Abs(a.Length[i] - b.Length[i]) <= MathF.Max(0.002f, b.Length[i] * 0.02f));
    }

    bool IsConfirmed(PictureInstance of) => Game?.Instance == of && (Game.LinkMods.Count == 1 && Game.BothAges || _matched == of);

    /// The pose finder matched this instance's skeleton (false: it lost it).
    internal void Matched(PictureInstance of, bool following)
    {
        lock (_gate) _matched = following ? of : null;
    }

    /// Keeps the picture on screen, in the folder of the model it shows. Null when that model isn't certain. A picture
    /// kept for an automatic finding also needs <see cref="Confirmed"/>; one the user keeps by hand doesn't.
    public KeptPicture? KeepPicture(string? finding = null)
    {
        lock (_gate) return _latest is { } f && _frameOf is { } i && (finding == null || IsConfirmed(i)) ? _pictures.Keep(i, f, finding) : null;
    }

    /// Of several mods that change Link, the one whose skeleton is followed is the one on screen: that settles the model.
    GameState? Named(GameState? game)
    {
        lock (_gate)
        {
            if (game is not { LinkMods.Count: > 1 }) return game;
            if (_named is not { } mod || !game.LinkMods.Any(m => m.Instance == mod.Instance))
                return game with { Instance = null, ModelFile = null, ModRomfs = null, Unsure = "More than one mod there changes Link." };
            string shown = _sample?.Match.Skeleton.File ?? mod.Files[0];
            return game with { Instance = mod.Instance, ModelFile = shown, ModRomfs = mod.Romfs, Unsure = null };
        }
    }

    void ModeChanged(bool on) { if (on) Start(); else Forget(); }

    void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var token = CancellationTokenSource.CreateLinkedTokenSource(_mode.Running, _stop.Token).Token;
            Status = SessionStatus.Waiting;
            _thread = new Thread(() => Work(token)) { IsBackground = true, Name = "Gameplay viewer", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }
        Updated?.Invoke();
    }

    /// Off: the pictures in memory go at once, whatever the background thread is in the middle of.
    void Forget()
    {
        lock (_gate)
        {
            (_latest, _frameOf, _matched, _named, _sample, Game, Status, _same) = (null, null, null, null, null, null, SessionStatus.Off, 0);
            _followed = default;
        }
        Answer(null);
        Updated?.Invoke();
    }

    void Work(CancellationToken off)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan nextLook = TimeSpan.Zero, nextPicture = TimeSpan.Zero, forgetAsked = TimeSpan.Zero;
        GameState? game = null;
        var wake = new[] { off.WaitHandle, _wake };
        _watcher.Reset();   // what was seen before the switch was off doesn't count
        while (!off.IsCancellationRequested)
        {
            try
            {
                if (clock.Elapsed >= nextLook)
                {
                    nextLook = clock.Elapsed + _lookEvery;
                    game = Named(_watcher.Look());
                    // a new build of a model replaces the old one's pictures
                    if (game?.Instance is { } now && !off.IsCancellationRequested) _pictures.Replaced(now);
                    Looked(off, game);
                }
                if (off.IsCancellationRequested) break;
                bool needed, askedOnly;
                lock (_gate) (needed, askedOnly) = (_watched || _asked != null, !_watched && _asked != null);
                if (clock.Elapsed >= nextPicture)
                {
                    if (needed)
                    {
                        GameFrame? frame = null;
                        var taking = Stopwatch.StartNew();
                        var seen = game is { Loaded: true } ? _capture.Capture(game.Window, game.Pid, out frame) : CaptureStatus.CantSee;
                        // a slow picture slows the next ones down: the game keeps nine tenths of the time or more
                        var rest = TimeSpan.FromTicks(Math.Max(_pictureEvery.Ticks, taking.Elapsed.Ticks * 10));
                        nextPicture = clock.Elapsed + rest;
                        // one asked for, with nobody watching, stays long enough to be kept
                        forgetAsked = askedOnly && frame != null ? clock.Elapsed + AskedStays : TimeSpan.Zero;
                        Take(off, game, seen, frame);
                    }
                    else if (clock.Elapsed >= forgetAsked) NoPictures(off, game);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                nextPicture = clock.Elapsed + _pictureEvery;
                Take(off, game, CaptureStatus.CantSee, null);
            }
            var due = nextPicture > clock.Elapsed && nextPicture < nextLook ? nextPicture : nextLook;
            var sleep = due - clock.Elapsed;
            WaitHandle.WaitAny(wake, sleep > TimeSpan.Zero ? sleep : TimeSpan.FromMilliseconds(1));
        }
    }

    /// The game was looked for: what follows from that, apart from pictures.
    void Looked(CancellationToken off, GameState? game)
    {
        bool waiting = game is not { Loaded: true };
        lock (_gate)
        {
            if (off.IsCancellationRequested) return;
            Game = game;
            if (game?.Instance != _matched) _matched = null;
            // a picture of a game that is gone, or of another model, is not the live one
            if (waiting || game?.Instance != _frameOf) (_latest, _frameOf) = (null, null);
            if (waiting) (Status, _same) = (SessionStatus.Waiting, 0);
            else if (Status is SessionStatus.Waiting or SessionStatus.Off) Status = SessionStatus.Inspecting;
            Follow(off, game);
        }
        if (waiting) Answer(null);
        Updated?.Invoke();
    }

    /// Nobody needs a picture: none is taken, an old one is not passed off as live, and nothing is said about seeing.
    void NoPictures(CancellationToken off, GameState? game)
    {
        lock (_gate)
        {
            var status = game is { Loaded: true } ? SessionStatus.Inspecting : SessionStatus.Waiting;
            if (off.IsCancellationRequested || (_latest == null && Status == status)) return;
            (_latest, _frameOf, _same, _lastHash, Status) = (null, null, 0, 0, status);
        }
        Updated?.Invoke();
    }

    void Take(CancellationToken off, GameState? game, CaptureStatus seen, GameFrame? frame)
    {
        lock (_gate)
        {
            if (off.IsCancellationRequested) return;
            game = Named(game);   // the skeleton may have been found or lost since the game was last looked for
            if (game is not { Loaded: true }) (Status, frame, _same) = (SessionStatus.Waiting, null, 0);
            else if (seen == CaptureStatus.Minimised) (Status, frame, _same) = (SessionStatus.Paused, null, 0);
            else if (seen != CaptureStatus.Ok || frame == null || OneColour(frame)) (Status, frame) = (SessionStatus.CantSee, null);
            else
            {
                ulong hash = XxHash64.HashToUInt64(frame.Bgra);
                _same = hash == _lastHash ? _same + 1 : 1;
                _lastHash = hash;
                if (_same >= FrozenAfter) (Status, frame) = (SessionStatus.CantSee, null);
                else Status = SessionStatus.Inspecting;
            }
            _latest = frame;
            _frameOf = frame == null ? null : game?.Instance;
        }
        Answer(frame);
        Updated?.Invoke();
    }

    /// Follows the movement of the installed model, on a thread of its own (a search takes a while and pictures go on),
    /// for as long as the same game shows the same model. Called with the lock held.
    void Follow(CancellationToken off, GameState? game)
    {
        // which files, not which mod: with several, that is known only once one is followed
        (int Pid, string? Of) now = game is { Loaded: true, LinkMods.Count: > 0 } ? (game.Pid, string.Join("|", game.LinkMods.Select(m => m.Instance.ModelId + m.Instance.ModelHash))) : default;
        if (now == _followed || _skeletons == null) return;
        _followStop?.Cancel();
        (_followed, _sample, _matched, _named) = (now, null, null, null);
        if (now.Of == null) return;
        // where it was found lasts as long as that game runs
        if (_spotOf != now.Pid) (_spotOf, _spot) = (now.Pid, new());
        var spot = _spot;
        var gone = (_followStop = CancellationTokenSource.CreateLinkedTokenSource(off)).Token;
        _followers.RemoveAll(t => !t.IsAlive);
        var thread = new Thread(() =>
        {
            IReadOnlyList<PoseSkeleton> all = [];
            try { all = _skeletons(game!); LivePose.Run(() => gone.IsCancellationRequested ? null : OpenMemory(game!), all, gone, s => Sampled(gone, all, s), retry: PoseRetry, giveUp: LivePose.GiveUpAfter, options: ScanOptions.Gentle, spot: spot); }
            catch (Exception) { Sampled(gone, all, null); }   // following is extra: it never takes the app down
        }) { IsBackground = true, Name = "Gameplay pose", Priority = ThreadPriority.BelowNormal };
        _followers.Add(thread);
        thread.Start();
    }

    void Sampled(CancellationToken gone, IReadOnlyList<PoseSkeleton> skeletons, LiveSample? sample)
    {
        bool turned;
        lock (_gate)
        {
            if (gone.IsCancellationRequested) return;
            turned = (sample == null) != (_sample == null) || sample != null && !ReferenceEquals(sample.Match, _sample!.Match);
            _sample = sample;
            if (turned)
            {
                var mod = sample == null ? null : Followed(Game, sample.Match, skeletons);
                (_named, _matched) = (mod, mod?.Instance);
                Game = Named(Game);
            }
        }
        PoseMoved?.Invoke();
        if (turned) Updated?.Invoke();
    }

    /// A black (or otherwise blank) picture: what a capture that doesn't work gives.
    internal static bool OneColour(GameFrame f)
    {
        int low = 255, high = 0;
        for (int i = 0; i + 2 < f.Bgra.Length; i += 4 * 97)
        {
            int light = (f.Bgra[i] + f.Bgra[i + 1] * 2 + f.Bgra[i + 2]) / 4;
            low = Math.Min(low, light); high = Math.Max(high, light);
        }
        return high - low < 6;
    }

    public void Dispose()
    {
        Thread? t;
        Thread[] followers;
        lock (_gate) { _disposed = true; t = _thread; followers = _followers.ToArray(); }
        _mode.Changed -= ModeChanged;
        _stop.Cancel();
        Answer(null);
        // a picture call stuck in a frozen game is left behind: the thread is a background one
        var clock = Stopwatch.StartNew();
        foreach (var thread in followers.Prepend(t!).Where(x => x != null))
            thread.Join((int)Math.Max(0, 900 - clock.ElapsedMilliseconds));
    }
    readonly CancellationTokenSource _stop = new();
    readonly Func<GameState, IReadOnlyList<PoseSkeleton>>? _skeletons;
    readonly List<Thread> _followers = [];
    CancellationTokenSource? _followStop;
    (int Pid, string? Of) _followed;
    int _spotOf;
    LivePose.Spot _spot = new();
    LiveSample? _sample;
}
