using OotModStudio.Gui.Shell2;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// OWNER: B
/// Long work in the main window: everything goes through <see cref="_jobs"/> (Gui/Jobs.cs). This file is how the
/// window shows it: the status strip (text, a <see cref="MagicMeter"/>, Cancel) and, under the Terminal's log, a meter
/// per running job (<see cref="JobMeters"/>). The log gets plain lines only (how each job ended), never a text bar.
///
/// The status strip has two texts. <see cref="_jobStatus"/> belongs to the running jobs; <see cref="_status"/> is
/// for everything else ("Loading 4 textures…", "Install mods done."), so a note written there no longer wipes a
/// running job's progress.
///
/// In the prototype the strip's place is taken by the Activity bar (MainForm.Feedback.cs): the strip's fields stay
/// as shims (<see cref="_status"/>, <see cref="_jobStatus"/>, <see cref="_progress"/>, <see cref="_cancel"/>), the bar
/// shows the running job with its own meter and Cancel, and a failed job raises a Bad toast with Details instead of a
/// message box (ErrorDialog is kept for crashes only), unless the job reports its own outcome (JobFlags): one toast
/// per failure.
public sealed partial class MainForm : IJobView
{
    readonly Jobs _jobs;
    readonly ToolStripStatusLabel _jobStatus = new() { TextAlign = ContentAlignment.MiddleLeft, Visible = false };
    readonly System.Windows.Forms.Timer _jobTimer = new() { Interval = 100 };

    // Jobs: keys of the ones other code asks about
    const string InstallJob = "install", AnalyzeJob = "analyze", StartupJob = "startup", SourceImportJob = "source-import";
    static readonly JobOptions Exclusive = new(Exclusive: true, ErrorDialog: true);

    void InitJobs()
    {
        _jobTimer.Tick += (_, _) => { ShowJobs(); if (_jobs.Running.Count == 0 && !_meters.Busy) _jobTimer.Stop(); };
        _cancel.Click += (_, _) => CancelShownJob();
        _ = _writes;   // the write gate knows the window's thread from the start (WRITE-B1: it never blocks for an install)
        InitFeedback();   // part B: Activity, toasts, result cards (MainForm.Feedback.cs)
    }

    /// Cancel on the strip or the Activity bar: the job shown, when it can be stopped; else whatever can.
    void CancelShownJob()
    {
        var shown = PrimaryJob();
        if (shown is { Options.Cancellable: true }) _jobs.Cancel(shown.Key); else _jobs.CancelAll();
    }

    Job? PrimaryJob() { var r = _jobs.Running; return r.FirstOrDefault(j => j.Options.Exclusive) ?? r.FirstOrDefault(j => !j.Options.Quiet) ?? r.FirstOrDefault(); }

    // ------------------------------------------------------------------ IJobView

    void IJobView.JobsChanged() => UI(() =>
    {
        bool any = _jobs.Running.Count > 0;
        _installWatch.Seen(_jobs.Running.FirstOrDefault(j => j.Key == InstallJob));   // a new install has started: cards wait for it
        if (any && !_jobTimer.Enabled) _jobTimer.Start();
        ShowJobs();
        if (!any && !_meters.Busy) _jobTimer.Stop();
    });

    void IJobView.JobEnded(Job job, JobOutcome outcome, Exception? error) => UI(() =>
    {
        // until DeployNow marks its own job (job.MarkReportsOwnOutcome()), it is marked here
        if (job.Key == InstallJob) job.MarkReportsOwnOutcome();
        ExpireBar(job);
        bool abandoned = _abandonedBars.Remove(job);
        if (job.Options.Terminal)
        {
            // its meter shows for a moment how it ended (then goes); the log keeps one plain line
            var (frac, _, text) = job.Progress;
            _meters.Ended(job, outcome, reachedEnd: !abandoned);
            if (!_jobTimer.Enabled) _jobTimer.Start();
            if (outcome == JobOutcome.Done)
                Log(abandoned ? $"{job.Title}: stopped reporting at {frac ?? 0:P0}{(text.Length > 0 ? " (" + text + ")" : "")}." : $"{job.Title} done.", abandoned ? Tone.Info : Tone.Good, job.Key);
            else if (outcome == JobOutcome.Failed && error == null) Log($"{job.Title} failed at {frac ?? 0:P0}{(text.Length > 0 && text != "failed" ? " (" + text + ")" : "")}.", Tone.Bad, job.Key);
        }
        if (job.Key == InstallJob) _installWatch.Ended(job, outcome);
        if (abandoned) return;
        switch (outcome)
        {
            case JobOutcome.Done:
                if (!job.Options.Quiet) _status.Text = job.Title + " done.";
                break;
            case JobOutcome.Cancelled:
                if (!job.Options.Quiet) { _status.Text = job.Title + " cancelled."; Log(job.Title + " cancelled.", Tone.Info, job.Key); }
                break;
            case JobOutcome.Failed:
                _status.Text = job.Title + " failed.";
                if (error != null)
                {
                    Log($"{job.Title} failed: {error.Message}", Tone.Bad, job.Key);
                    if (WantsFailToast(job))
                    {
                        string key = job.Key;
                        ShowToast(Tone.Bad, $"{job.Title} failed: {error.Message}", new ToastAction("Details", () => OpenActivity(key)));
                    }
                }
                break;
        }
    });

    /// The generic "X failed: …" toast for a failed job: not for one that says how it ended itself
    /// (<see cref="JobFlags.ReportsOwnOutcome"/>), and not for quiet upkeep unless it was started with a click.
    internal static bool WantsFailToast(Job job) => !job.ReportsOwnOutcome() && (!job.Options.Quiet || job.Options.ErrorDialog);

    void IJobView.JobRefused(string title, Job inTheWay, bool queued) => UI(() =>
    {
        string line = queued ? $"{title} queued: it runs when {inTheWay.Title} finishes."
            : inTheWay.Title == title ? $"{title} is already running."
            : $"{title} not started: {inTheWay.Title} is still running. Try again when it has finished.";
        Log(line);
        _status.Text = line;
        // a click that started nothing says so where the user is looking (a queued install is no news)
        if (!queued) ShowToast(Tone.Info, line);
    });

    // ------------------------------------------------------------------ the status strip and the terminal's live lines

    void ShowJobs(Job? except = null)
    {
        var running = _jobs.Running.Where(j => j != except).ToList();
        ExpireIdleBars();
        var first = PrimaryJob();
        if (first == except) first = running.FirstOrDefault();
        if (first == null)
        {
            _jobStatus.Visible = false; _jobStatus.Text = "";
            _progress.Visible = false;
            _cancel.Enabled = false;
        }
        else
        {
            int others = running.Count(j => j != first && !j.Options.Quiet);
            string text = first.Describe() + (others > 0 ? $"   ·   +{others} more" : "");
            if (_jobStatus.Text != text) _jobStatus.Text = text;
            _jobStatus.Visible = true;
            var frac = first.Progress.Fraction;
            if (!_progress.Visible) { StripMeter.State = MagicMeter.MeterState.Running; StripMeter.Snap(frac); }
            _progress.Visible = true;
            StripMeter.Value = frac;   // null: a glint sweeps the track (working, no share to report)
            _cancel.Enabled = running.Any(j => j.Options.Cancellable);
        }
        var terminal = running.Where(j => j.Options.Terminal).ToList();
        _meters.Show(terminal);
        if (_termBar.ActivityMode)
        {
            // the Activity bar shows the job the strip would have shown, with its meter and Cancel
            if (first == null || first.Options.Quiet && running.All(j => j.Options.Quiet)) _termBar.SetJob(null, null, false);
            else _termBar.SetJob(_jobStatus.Text, first.Progress.Fraction, running.Any(j => j.Options.Cancellable));
        }
        // the closed Terminal strip shows what the newest one is doing
        else if (terminal.Count > 0 && terminal[^1].Describe() is var d && d != _termBar.LastLine) _termBar.LastLine = d;
    }

    /// One line in the Terminal's log (Activity in the prototype). Progress never goes here: it is shown by the meters.
    void Log(string s) => Log(s, null, null);

    /// A log line with its tone (null: read from the words, ActivityLog.ToneOf) and the job it belongs to, so
    /// Details on a card or a toast can find it.
    void Log(string s, Tone? tone, string? key = null)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {s}";
        var added = _activityLog.Add(s, tone, key);
        if (!_termBar.ActivityMode) _log.AppendText(line + Environment.NewLine);
        _termBar.LastLine = line.ReplaceLineEndings(" ");
        if (added.Tone is Tone.Warn or Tone.Bad) ActivityProblemLogged();
    }

    // ------------------------------------------------------------------ the older entry points, kept as forwards
    // (MainForm.Import.cs, Catalog.cs, Export.cs, QuickAnimImport.cs and Preview.cs still call these)

    /// A job with a count for progress; one at a time. Forwards to <see cref="Jobs.Run"/>.
    Task RunJob(string name, Func<CancellationToken, IProgress<(int Done, int Total, string Text)>, Task> job) =>
        _jobs.Run("job:" + name, name, j => job(j.Token, new SyncProgress<(int Done, int Total, string Text)>(p => j.Report(p.Done, p.Total, p.Text))), Exclusive);

    readonly Dictionary<int, Job> _bars = [];
    readonly HashSet<Job> _abandonedBars = [];
    int _nextBar;
    const int BarIdleMs = 10_000;

    /// A progress bar on the terminal's last line. Forwards to <see cref="Jobs.Begin"/>; the number is the bar's handle.
    int BeginProgress(string label)
    {
        int id = ++_nextBar;
        _bars[id] = _jobs.Begin("bar:" + id, label, new JobOptions(Terminal: true, Cancellable: false));
        return id;
    }

    /// Moves a bar started with <see cref="BeginProgress"/>. The old calls have no "finished": a bar ends when it
    /// reaches 100 %, when its item is "failed", or when nothing has moved it for a while (some callers stop at
    /// 50 %). A call for a bar that has ended starts it again.
    void UpdateProgress(int bar, string label, double frac, string item)
    {
        if (IsDisposed) return;
        if (!_bars.TryGetValue(bar, out var job)) _bars[bar] = job = _jobs.Begin("bar:" + bar, label, new JobOptions(Terminal: true, Cancellable: false));
        job.Report(frac, item);
        if (item == "failed") _jobs.End(job, JobOutcome.Failed);
        else if (frac >= 1) _jobs.End(job, JobOutcome.Done);
    }

    void ExpireBar(Job job) { foreach (var k in _bars.Where(kv => kv.Value == job).Select(kv => kv.Key).ToList()) _bars.Remove(k); }

    void ExpireIdleBars()
    {
        foreach (var job in _bars.Values.Where(j => j.IdleMs > BarIdleMs).ToList())
        {
            // left as it stands (not forced to 100 %): the work never said it finished
            ExpireBar(job);
            _abandonedBars.Add(job);
            _jobs.End(job, JobOutcome.Done);
        }
    }

    // ------------------------------------------------------------------ closing while a mod is being written

    /// What closing does while a mod is being written. The user hasn't said yet whether they'd rather be asked each
    /// time; 1.5.3 waits, then closes (true). To ask instead, set this to a question (Confirm.Ask: "Close when it's
    /// done" / "Keep the window open") that returns true to wait and close, false to keep the window open. Either way
    /// the window never closes under a write, so a half-written mod is never left behind. The argument is what is
    /// being written ("the swap (Malon swap)").
    internal Func<string, bool> CloseWhenWritten { get; set; } = _ => true;

    /// The one look-again timer while a close waits (for a write or an install); the waiting itself is the
    /// lifetime's (_life, Workspace\WindowLifetime.cs), not this window's.
    System.Windows.Forms.Timer? _lifeTimer;

    /// How long "Stop … and close" gives the write to stop before the window closes anyway (a write stuck waiting,
    /// such as for a mod's sound banks, hears no cancel). Writes are whole files with backups, so closing then
    /// leaves no half-written file.
    internal int StopGraceMs { get; set; } = 5000;

    /// Tests: the answer to "Stop … and close / Keep waiting" instead of the dialog (true: stop and close).
    internal Func<string, bool>? StopAndCloseForTests { get; set; }

    /// The link on the toast that says the close is waiting.
    internal const string CloseNowText = "Close now";

    /// "the swap (Malon swap)" → "the swap": the job as the question's button names it.
    internal static string StopVerb(string what)
    {
        int at = what.LastIndexOf(" (", StringComparison.Ordinal);
        string name = at > 0 && what.EndsWith(')') ? what[..at] : what;
        return name.StartsWith("the ", StringComparison.Ordinal) && name.Length <= 32 ? $"Stop {name} and close" : "Stop the write and close";
    }

    /// The question a second close request asks (CLOSE-UI1), built but not shown: [Stop … and close] [Keep waiting].
    /// Keep waiting is the default (Enter, Esc and the dialog's own X).
    internal static FooterDialog StopQuestion(string what, out Button stop, out Button keep)
    {
        var d = new FooterDialog { Text = "Close while a mod is being written?" };
        var text = new Label
        {
            Text = $"The window is waiting for {what} to finish. Stopping now ends the write early: every file is written whole and the versions it replaced are kept in the mod's backups, but the mod may be left with only some of the new files. It isn't installed until you make the change again.",
            AutoSize = false, UseMnemonic = false,
        };
        d.Stack(38, (text, 0));
        keep = d.AddButton("Keep waiting", primary: true);
        keep.DialogResult = DialogResult.Cancel;
        stop = d.AddButton(StopVerb(what));
        stop.DialogResult = DialogResult.OK;
        d.AcceptButton = keep; d.CancelButton = keep;
        return d;
    }

    /// A second close request while the close waits for a write, or the wait's "Close now" link: asks whether to
    /// stop the write and close, or keep waiting. Nothing is asked when nothing is written any more.
    internal void AskToStopAndClose()
    {
        if (IsDisposed) return;
        SyncLife();
        if (!_life.BeginAskStop()) return;   // nothing written, already stopping, or the question is open
        string what = _life.Writing!;
        bool stop = false;
        try
        {
            if (StopAndCloseForTests is { } test) stop = test(what);
            else
            {
                using var d = StopQuestion(what, out _, out _);
                stop = d.ShowDialog(this) == DialogResult.OK;
            }
        }
        finally { if (!stop) _life.StopAnswered(false, 0, 0); }   // Keep waiting (or the dialog failed): as it was
        if (!stop) return;
        if (IsDisposed) { _life.StopAnswered(false, 0, 0); return; }
        StopAndClose(_life.StopAnswered(true, Environment.TickCount64, StopGraceMs));
    }

    /// Stops what is being written and closes: every running job is asked to stop (its token is cancelled, whether
    /// or not it shows a Cancel; not the install, which finishes its copy), then the window closes as soon as nothing
    /// is written, and after <see cref="StopGraceMs"/> at the latest (the lifetime's StopBy).
    void StopAndClose(LifetimeAction wait)
    {
        string what = wait.What ?? "the write";
        Log($"Stopping {what} and closing…");
        _status.Text = $"Stopping {what}, then closing…";
        foreach (var job in _jobs.Running.Where(j => j.Key != InstallJob)) job.Cancel();
        EnsureLifeTimer();
    }

    /// What is being written into a mod now: the oldest open write session of this studio ("the swap (Malon swap)"),
    /// or the sound banks the audio editor holds; null when nothing is.
    string? WritingNow() =>
        _writes.Writing ? _writes.Under.FirstOrDefault() ?? "the mod being written"
        : HoldsSoundBanks ? "the sounds being written into the mod" : null;

    /// The one place closing is decided (review 3; the audio editor's own override is merged here). While ANY write
    /// into a mod is open (every write session of this studio: a swap, an Apply, a Talk line, a rebuild; and the
    /// sound banks the audio editor holds, AUD-B2), closing waits for it to end, says "Closing when … is done…" in the
    /// strip, then closes. Windows shutting down (or the task manager, or Application.Exit) isn't held: the sound
    /// records are written before the banks and the next Apply finishes the job; a swap made again finishes a swap.
    /// The FormClosing handlers (unsaved Schedules edits, a running install: MainForm.cs) run once nothing is written.
    /// The wait has a way out (CLOSE-UI1): its toast offers "Close now", and a second close request asks "Stop … and
    /// close / Keep waiting" (<see cref="AskToStopAndClose"/>). Stop cancels the running jobs' tokens and closes when
    /// the write has stopped, or after <see cref="StopGraceMs"/> when it doesn't (a session stuck waiting).
    /// Since the architecture review (D5) the decision itself is WindowLifetime's: this window tells it what is true
    /// (SyncLife) and carries out the one action it returns. The intent it holds is why a close carried out after a
    /// wait is never hidden to the tray (B1).
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (IsDisposed) { base.OnFormClosing(e); return; }
        SyncLife();
        var a = _life.CloseAsked(SourceOf(e.CloseReason));
        switch (a.Do)
        {
            case LifetimeAct.Hide:
                // Settings › App › "Close to the system tray": the window hides instead, and everything keeps running
                e.Cancel = true;
                HideToTray();
                return;
            case LifetimeAct.Wait:
                e.Cancel = true;
                if (a.Started && !CloseWhenWritten(a.What!)) { _life.KeepEditing(); return; }   // "Keep the window open"
                Waiting(a);
                return;
            case LifetimeAct.AskStop:
                e.Cancel = true;
                AskToStopAndClose();   // asked again while it waits: stop, or keep waiting
                return;
            case LifetimeAct.Stay:
                e.Cancel = true;
                return;
        }
        // Continue: the FormClosing handlers run (MainForm.cs: CloseHandlersLetClose)
        base.OnFormClosing(e);
    }

    /// The closing handlers' part, once OnFormClosing let the close go on: unsaved Schedules edits are asked about,
    /// then an install that is writing into the emulator folder is waited for (stopping it half-way would leave the
    /// game with some of the files); every other job is asked to stop. False: the close was put off or called off.
    bool CloseHandlersLetClose()
    {
        SyncLife();
        var a = _life.Proceed();
        while (a.Do == LifetimeAct.AskUnsaved) a = _life.EditsAnswered(ScheduleEditsLetClose());
        if (a.Do == LifetimeAct.Wait) { Waiting(a); return false; }
        if (a.Do != LifetimeAct.Close) return false;   // Keep editing
        StopLifeTimer();
        _jobs.CancelAll();
        return true;
    }

    /// A close waits: the strip says for what (and, the first time, the log or a toast with "Close now"); the one
    /// timer looks again every 250 ms (sessions end on any thread, the sound banks are let go on a pool thread, and an
    /// install started by a Switch Toolbox save runs outside the jobs).
    void Waiting(LifetimeAction a)
    {
        if (a.For == LifetimeWait.Writes)
        {
            string says = _life.Stopping ? $"Stopping {a.What}, then closing…" : $"Closing when {a.What} is done…";
            if (_status.Text != says) _status.Text = says;
            // the strip's text is the Activity bar's line; the link is on the toast (and a second close asks too)
            if (a.Started && !_life.Stopping) Toast(Tone.Info, says, new ToastAction(CloseNowText, AskToStopAndClose));
        }
        else if (a.For == LifetimeWait.Install && a.Started)
        {
            Log("Closing as soon as the install has finished (the emulator folder is being written)…");
            _status.Text = "Finishing the install, then closing…";
        }
        EnsureLifeTimer();
    }

    void EnsureLifeTimer()
    {
        if (_lifeTimer != null || IsDisposed) return;
        var t = _lifeTimer = new System.Windows.Forms.Timer { Interval = 250 };
        t.Tick += (_, _) =>
        {
            if (IsDisposed) { StopLifeTimer(); return; }
            SyncLife();
            var a = _life.Tick(Environment.TickCount64);
            if (a.Do == LifetimeAct.Wait) { Waiting(a); return; }
            StopLifeTimer();
            if (a.Do != LifetimeAct.Close) return;
            if (a.GaveUp) Log($"Closing: {a.What} didn't stop in time. Its files are whole; make the change again to finish it.");
            Close();   // the intent decides this close: it is never hidden to the tray
        };
        t.Start();
    }

    void StopLifeTimer()
    {
        var t = _lifeTimer;
        _lifeTimer = null;
        if (t == null) return;
        t.Stop();
        t.Dispose();
    }

    /// Closing waits for a write into a mod now (tests).
    internal bool CloseWaitsForWrites => _life.WaitingFor == LifetimeWait.Writes;

    /// Closing waits for an install now (tests).
    internal bool CloseWaitsForInstall => _life.WaitingFor == LifetimeWait.Install;
}

/// Flags on a running <see cref="Job"/> that only the window reads (Jobs.cs and JobOptions stay as they are). A flag
/// belongs to that run: the next run with the same key starts without it.
public static class JobFlags
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Job, object> Own = new();

    /// The job says how it ended itself (a toast with Retry, a card): a failure raises no generic "X failed" toast,
    /// so it is one toast, not two. Call it from the job's work, before it can fail.
    public static void MarkReportsOwnOutcome(this Job job) => Own.AddOrUpdate(job, true);

    /// True when <see cref="MarkReportsOwnOutcome"/> was called for this run.
    public static bool ReportsOwnOutcome(this Job job) => Own.TryGetValue(job, out _);
}
