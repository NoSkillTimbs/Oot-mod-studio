using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using OotModStudio.Import;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Gameplay;

/// The model on screen as the comparing needs it: read from the installed file, with the textures it uses there.
public sealed record WatchedModel(PreviewModel Model, ITextureSource Textures);

/// Looks for faults while inspection mode is on and it is certain which model is on screen. Everything runs on one
/// thread of the lowest priority, and pictures are only asked for while the character stands still, a few at a time.
/// Turning the mode off ends the thread and forgets what wasn't a finding yet.
public sealed class FindingsWatch : IDisposable
{
    /// A fault needs this many pictures that agree, and at least half of those that show the place.
    public const int Agreeing = 5;
    /// So long without the fault in moving poses, after a correction, and it counts as gone.
    const double MovingEnough = 20;

    /// The pace: a few pictures, then a rest. A picture is only good when nothing moved from a little before it was asked for
    /// until it came (the picture is a moment older or newer than the joints).
    internal sealed record Pace(double Still, double Between, int Few, double Rest, int Most) { public static readonly Pace Normal = new(0.4, 3, 6, 60, 120); }

    readonly InspectionMode _mode;
    readonly GameplaySession _session;
    readonly GameplayFindings _findings;
    readonly Func<PictureInstance, string, string?, WatchedModel?> _load;
    readonly Pace _pace;
    readonly ConcurrentQueue<(double At, LiveSample? Sample)> _samples = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly CancellationTokenSource _gone = new();
    readonly object _gate = new();
    Thread? _thread;

    /// <param name="load">Reads a model file: the instance, the file, the mod's romfs folder. Called on the watch's thread.</param>
    public FindingsWatch(InspectionMode mode, GameplaySession session, GameplayFindings findings, Func<PictureInstance, string, string?, WatchedModel?> load) : this(mode, session, findings, load, Pace.Normal) { }

    internal FindingsWatch(InspectionMode mode, GameplaySession session, GameplayFindings findings, Func<PictureInstance, string, string?, WatchedModel?> load, Pace pace)
    {
        (_mode, _session, _findings, _load, _pace) = (mode, session, findings, load, pace);
        session.PoseMoved += Moved;
        mode.Changed += ModeChanged;
        if (mode.On) Start();
    }

    /// The watch's thread (tests and measurements).
    internal Thread? Worker { get { lock (_gate) return _thread; } }
    /// How many pictures were compared, and the time that took (tests and measurements).
    internal (int Pictures, TimeSpan Time) Compared { get; private set; }

    void Moved()
    {
        if (!_mode.On || _samples.Count > 200) return;
        _samples.Enqueue((_clock.Elapsed.TotalSeconds, _session.Sample));
        _wake.Set();
    }

    void ModeChanged(bool on) { if (on) Start(); else _wake.Set(); }

    void Start()
    {
        lock (_gate)
        {
            if (_gone.IsCancellationRequested) return;
            var off = CancellationTokenSource.CreateLinkedTokenSource(_mode.Running, _gone.Token).Token;
            _samples.Clear();
            _thread = new Thread(() => Work(off)) { IsBackground = true, Name = "Gameplay findings", Priority = ThreadPriority.Lowest };
            _thread.Start();
        }
    }

    /// What is known about one instance of one model file.
    sealed class About(PictureInstance of, string file, WatchedModel seen)
    {
        public readonly PictureInstance Of = of;
        public readonly string File = file, Rel = "Model/" + Path.GetFileName(file);
        public readonly PreviewModel Model = seen.Model;
        public readonly MotionCheck Motion = new(seen.Model);
        /// Made when the first picture is due.
        public ModelDrawing Drawing => _drawing ??= new(Model, seen.Textures);
        ModelDrawing? _drawing;
        public readonly PictureEvidence Evidence = new(seen.Model);
        public readonly HashSet<string> Found = [];
    }

    void Work(CancellationToken off)
    {
        About? now = null;
        (PictureInstance, string)? unread = null;
        Matrix4x4[]? stood = null;
        double still = 0, next = 0;
        int few = 0, taken = 0;
        var wake = new[] { off.WaitHandle, _wake };
        while (!off.IsCancellationRequested)
        {
            WaitHandle.WaitAny(wake, 1000);
            while (!off.IsCancellationRequested && _samples.TryDequeue(out var s))
            {
                try
                {
                    if (s.Sample is not { } sample || !_session.Confirmed || _session.Game is not { Instance: { } of } game) { now?.Motion.Break(); stood = null; continue; }
                    string file = sample.Match.Skeleton.File;
                    if (now == null || now.Of != of || now.File != file)
                    {
                        if (unread == (of, file)) continue;   // it couldn't be read: not again and again
                        now = _load(of, file, game.ModRomfs) is { } seen ? new(of, file, seen) : null;
                        (stood, few, taken, unread) = (null, 0, 0, now == null ? (of, file) : null);
                        if (now == null) continue;
                    }
                    if (sample.Joints.Length != now.Model.Bones.Count) continue;
                    foreach (var issue in now.Motion.Add(s.At, sample.Joints)) Found(now, GameplayFindings.From(issue, of, now.Rel), Picture(off, of));
                    if (stood == null || Moves(now.Model, stood, sample.Joints)) (stood, still) = (sample.Joints, s.At);
                    // (an old sample, from while a picture was compared, says nothing about now)
                    if (taken < _pace.Most && s.At - still >= _pace.Still && s.At >= next && _clock.Elapsed.TotalSeconds - s.At < 0.3)
                    {
                        next = s.At + _pace.Between;
                        if (Picture(off, of) is { } frame && Stood(now.Model, stood))
                        {
                            Compare(now, sample.Joints, frame, off);
                            taken++;
                            if (++few >= _pace.Few) (few, next) = (0, _clock.Elapsed.TotalSeconds + _pace.Rest);
                        }
                        stood = null;
                    }
                    Recheck(now);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or InvalidDataException)
                {
                    // a file that is odd in some way is no finding: this model isn't looked at further
                    if (now != null) unread = (now.Of, now.File);
                    now = null;
                }
            }
        }
        _samples.Clear();
    }

    /// One picture of this instance; null when there is none, or something else is on screen by now.
    GameFrame? Picture(CancellationToken off, PictureInstance of)
    {
        var asked = _session.RequestPicture();
        try { if (!asked.Wait(5000, off)) return null; } catch (OperationCanceledException) { return null; }
        return asked.Result is { } frame && _session.Confirmed && _session.Game?.Instance == of ? frame : null;
    }

    /// The character still stands as it did, now that the picture is there.
    bool Stood(PreviewModel model, Matrix4x4[] stood)
    {
        // the joints of the moment after the picture, not of the one it was asked in
        Thread.Sleep(80);
        return _session.Sample is { } s && s.Joints.Length == stood.Length && !Moves(model, stood, s.Joints);
    }

    /// The body moved by more than breathing does: 1.5 cm is a pixel or two in a picture.
    static bool Moves(PreviewModel model, Matrix4x4[] a, Matrix4x4[] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (a[i].M44 == 1 && b[i].M44 == 1 && ClipBinding.IsMainBody(model.Bones[i].Name) && Vector3.DistanceSquared(a[i].Translation, b[i].Translation) > 0.015f * 0.015f) return true;
        return false;
    }

    void Compare(About now, Matrix4x4[] joints, GameFrame frame, CancellationToken off)
    {
        var took = Stopwatch.StartNew();
        now.Drawing.Stand(joints);
        var verdict = PictureCompare.Compare(now.Drawing, frame, off);
        Compared = (Compared.Pictures + 1, Compared.Time + took.Elapsed);
        if (verdict == null || off.IsCancellationRequested) return;
        foreach (var (issue, picture, seen, judged) in now.Evidence.Add(verdict, joints, frame)) Found(now, GameplayFindings.From(issue, now.Model, now.Of, now.Rel, seen, judged), picture);
    }

    void Found(About now, Finding finding, GameFrame? picture)
    {
        now.Found.Add(finding.Key);
        _findings.Add(finding, picture);
    }

    /// Corrected findings whose new build is on screen now: gone when it was looked at as long as a finding takes.
    void Recheck(About now)
    {
        foreach (var f in _findings.ToCheck(now.Of))
        {
            if (f.Model != now.Rel || now.Found.Contains(f.Key)) continue;
            if (f.Kind is FindingKind.WrongColour or FindingKind.MissingArea ? now.Evidence.Without(f) : now.Motion.Moving >= MovingEnough) _findings.Gone(f.Id);
        }
    }

    public void Dispose()
    {
        _session.PoseMoved -= Moved;
        _mode.Changed -= ModeChanged;
        lock (_gate) _gone.Cancel();
        _wake.Set();
    }
}

/// Adds up what the pictures of one instance say. A picture from the same side in the same pose as an earlier one is the
/// same evidence again, so it isn't counted.
internal sealed class PictureEvidence(PreviewModel model)
{
    readonly List<(ModelView View, Matrix4x4[] Joints)> _counted = [];
    readonly Dictionary<(int Mesh, string Where), int> _judged = [];
    readonly Dictionary<int, int> _judgedMesh = [];
    readonly Dictionary<(FindingKind, int Mesh, string What), (int Count, PictureIssue Best, GameFrame Frame, float Score)> _seen = [];
    readonly HashSet<(FindingKind, int, string)> _told = [];

    /// Takes one picture's verdict; returns what has now been seen often enough, each once, with its best picture.
    public IReadOnlyList<(PictureIssue Issue, GameFrame Picture, int Seen, int Judged)> Add(PictureVerdict v, Matrix4x4[] joints, GameFrame frame)
    {
        if (_counted.Any(c => Same(c.View, v.View) && !OtherPose(c.Joints, joints))) return [];
        _counted.Add((v.View, joints));
        foreach (var j in v.Judged) _judged[j] = _judged.GetValueOrDefault(j) + 1;
        foreach (int m in v.Judged.Select(j => j.Mesh).Distinct()) _judgedMesh[m] = _judgedMesh.GetValueOrDefault(m) + 1;
        var found = new List<(PictureIssue, GameFrame, int, int)>();
        foreach (var i in v.Issues)
        {
            var key = (i.Kind, i.Mesh, i.Kind == FindingKind.WrongColour ? i.Colour : i.Where);
            var s = _seen.GetValueOrDefault(key);
            s = v.Score > s.Score ? (s.Count + 1, i, frame, v.Score) : s with { Count = s.Count + 1 };
            _seen[key] = s;
            int judged = i.Kind == FindingKind.WrongColour ? _judgedMesh[i.Mesh] : _judged.GetValueOrDefault((i.Mesh, i.Where));
            if (s.Count >= FindingsWatch.Agreeing && s.Count * 2 >= judged && _told.Add(key)) found.Add((s.Best, s.Frame, s.Count, judged));
        }
        return found;
    }

    /// Enough pictures showed the finding's place, and at most one of them the fault.
    public bool Without(Finding f)
    {
        for (int m = 0; m < model.Meshes.Count; m++)
            if (Finding.Name(model.Meshes[m].Name) == Finding.Name(f.Part)
                && (f.Kind == FindingKind.WrongColour ? _judgedMesh.GetValueOrDefault(m) : _judged.GetValueOrDefault((m, f.Where))) >= FindingsWatch.Agreeing
                && _seen.Where(s => s.Key.Item1 == f.Kind && s.Key.Mesh == m && (f.Kind == FindingKind.WrongColour || s.Key.What == f.Where)).Sum(s => s.Value.Count) <= 1) return true;
        return false;
    }

    /// Seen from within some ten degrees, at nearly the same size.
    static bool Same(ModelView a, ModelView b) => MathF.Abs(MathF.IEEERemainder(a.Yaw - b.Yaw, MathF.Tau)) < 0.2f && MathF.Abs(a.Pitch - b.Pitch) < 0.15f && MathF.Abs(MathF.Log(a.Size / b.Size)) < 0.15f;

    /// A joint of the body is somewhere else by 5 cm or more, as seen from its root.
    bool OtherPose(Matrix4x4[] a, Matrix4x4[] b)
    {
        int root = Enumerable.Range(0, model.Bones.Count).FirstOrDefault(i => a[i].M44 == 1 && b[i].M44 == 1 && ClipBinding.IsMainBody(model.Bones[i].Name), -1);
        if (root < 0 || !Matrix4x4.Invert(a[root], out var fromA) || !Matrix4x4.Invert(b[root], out var fromB)) return false;
        for (int i = 0; i < model.Bones.Count; i++)
            if (a[i].M44 == 1 && b[i].M44 == 1 && ClipBinding.IsMainBody(model.Bones[i].Name)
                && Vector3.Distance(Vector3.Transform(a[i].Translation, fromA), Vector3.Transform(b[i].Translation, fromB)) > 0.05f) return true;
        return false;
    }
}
