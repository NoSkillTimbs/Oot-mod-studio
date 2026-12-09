using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

// OWNER: B
/// Where messages go (UI-PROTOTYPE-SPEC.md section 1, Message routing): a log line goes to Activity; an instant act
/// gets a toast (with Undo); a finished job gets a result card where it started (and a "View" toast when the user has
/// left that tab); a blocking error a FooterDialog; a control that can't be used its WhyLine.
///
/// Activity replaces the Terminal strip and the status strip: today's panes under the bar give way to the Activity
/// body (log, job meters, Recent). It is closed by default on every tab and never opens by itself; a panel the user
/// opened closes on a tab switch.
public sealed partial class MainForm
{
    readonly ActivityLog _activityLog = new();
    readonly ActivityState _activityState = new();
    readonly HashSet<ResultCard> _wiredCards = [];
    ActivityView? _activityView;
    ToastHost? _toasts;
    int? _activityUserBody;   // the body height the user dragged the splitter to (null: not dragged)
    readonly InstallWatch _installWatch = new();

    /// Part B's set-up, from InitJobs (in the constructor, before the window has a handle: nothing here makes one).
    void InitFeedback()
    {
        Fold.UseStore(_cfg.UiFolds);
        _toasts = new ToastHost(this, () => _termBar.IsHandleCreated && _termBar.Visible ? _termBar.PointToScreen(Point.Empty).Y : int.MaxValue);
        _toasts.Track(_termBar);   // the bar moves when the panel opens or closes: the toasts move with it

        _termBar.ActivityMode = true;
        var view = _activityView = new ActivityView(_activityLog) { Dock = DockStyle.Fill };
        // today's panes (the log and the Load-order status) give way to the Activity body. _log stays as a shim;
        // LoadOrderList (_loadOrder) is shown on the Mods page now (part D, LoadOrderFold).
        foreach (var c in _term.Controls.Cast<Control>().Where(c => c != _termBar).ToList()) _term.Controls.Remove(c);
        _meters.Parent?.Controls.Remove(_meters);
        view.AddUnderLog(_meters);
        view.Side.Controls.Add(new RecentList(_toasts) { Dock = DockStyle.Fill });
        _term.Controls.Add(view);
        view.BringToFront();   // docked last: below the bar, filling the rest
        _termBar.CancelClicked += CancelShownJob;
        // MainForm.cs's own Toggled handler has flipped _termUser already: follow it, at the Activity's height
        _termBar.Toggled += () => { _activityState.Sync(_termUser == true); ApplyActivity(); };
        _status.TextChanged += (_, _) => { if (_status.Text is { Length: > 0 } t && _jobs.Running.Count == 0) _termBar.LastLine = t; };
        _termUser = false;   // closed on every tab, Mods too
        _tabs!.SelectedIndexChanged += (_, _) => { _activityState.TabChanged(); ApplyActivity(); };
        // MainForm.cs's own handlers run first (ApplyTerminal, and its clamp for the old Terminal): these come after
        // them, so the Activity's height is the one that stands, on this same resize
        _termSplit.SplitterMoved += (_, _) => { if (_activityState.Open) _activityUserBody = _term.Height - _termBar.Height; };
        Resize += (_, _) => LayoutActivity();
    }

    /// Sizes the open Activity panel: 9 lines (at most 40% of the window), or the height the user dragged it to.
    void LayoutActivity()
    {
        if (_activityView == null || !_activityState.Open || WindowState == FormWindowState.Minimized) return;
        int body = ActivityState.BodyHeight(Metrics.L(this), ClientSize.Height, _activityUserBody);
        _termBodyHeight = body;
        int h = _termBar.Height + body;
        if (_term.Height != h) _term.Height = h;
    }

    /// Opens or closes the Activity panel as <see cref="_activityState"/> says.
    void ApplyActivity()
    {
        if (_activityView == null) return;
        _termUser = _activityState.Open;
        ApplyTerminal();
        LayoutActivity();
        _toasts?.Replace();
        AfterActivityChanged();
    }

    void AfterActivityChanged()
    {
        if (_activityState.Open) _activityLog.MarkSeen();
        _termBar.SetBadges(_activityLog.Badges);
    }

    /// A Warn or Bad line was logged: the bar's badge counts it while the panel is closed. The panel stays as it is.
    void ActivityProblemLogged()
    {
        if (!_termBar.ActivityMode) return;
        _activityState.Problem();
        if (_activityState.Open) _activityLog.MarkSeen();
        _termBar.SetBadges(_activityLog.Badges);
    }

    // ================================================================== toasts

    /// A toast at the bottom right: <paramref name="actions"/> are its links (Undo, View, Set it up, Details…).
    /// Kept in Activity › Recent for the session, and logged. Part B.
    internal void Toast(Tone tone, string text, params ToastAction[] actions)
    {
        Log(text, tone);
        ShowToast(tone, text, actions);
    }

    /// A toast, as <see cref="Toast"/>, and the toast itself, so what it offers (an Undo) can live exactly as long
    /// as it shows (<see cref="ToastQueue.Item.Went"/>). Null when no toast came up: there is no toast host, the same toast was said a moment ago, or this isn't the window's
    /// thread (it is then shown later). The caller then keeps its offer on a clock of its own.
    internal ToastQueue.Item? ToastItem(Tone tone, string text, params ToastAction[] actions)
    {
        Log(text, tone);
        if (InvokeRequired || _toasts == null || IsDisposed) { ShowToast(tone, text, actions); return null; }
        return _toasts.Add(tone, text, actions);
    }

    /// The toast alone (the line is logged already).
    void ShowToast(Tone tone, string text, params ToastAction[] actions)
    {
        if (_toasts == null || IsDisposed) return;
        if (InvokeRequired) { UI(() => ShowToast(tone, text, actions)); return; }
        _toasts.Add(tone, text, actions);
    }

    // ================================================================== result cards

    /// A finished job's result card, hosted in <paramref name="host"/> (where the job started; null: the current
    /// tab), with a compact copy in Recent and a "View" toast when the user has left that tab. The whole result is
    /// also logged under its key, so Details finds it. Part B.
    internal void ShowResult(JobResult result, Control? host = null)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { UI(() => ShowResult(result, host)); return; }
        Log($"{result.Title}: {result.Summary}", result.Tone, result.Key);
        foreach (var p in result.Problems) Log("  problem: " + p, Tone.Warn, result.Key);
        host ??= (Control?)_tabs?.SelectedTab ?? this;
        var card = ResultHost.Place(host, result);
        if (_wiredCards.Add(card))
        {
            card.ActionClicked += a => Guard.Fire(() => RunResultAction(card, a), e => ResultActionFailed(card, a, e));
            card.Disposed += (_, _) => _wiredCards.Remove(card);
        }
        var view = new ToastAction("View", () => ShowCard(card));
        _toasts?.Queue.Note(result.Tone, $"{result.Title} · {result.Summary}", [view], _toasts.Now);
        if (ResultHost.PageOf(host) is { } page && !OnScreen(page)) ShowToast(result.Tone, result.Title, new ToastAction("View", () => ShowCard(card)));
    }

    /// True when <paramref name="page"/> is the page in view (every tab control above it shows it).
    static bool OnScreen(TabPage page)
    {
        for (Control? c = page; c != null; c = c.Parent)
            if (c is TabPage p && p.Parent is TabControl tc && tc.SelectedTab != p) return false;
        return true;
    }

    /// Brings a card's tab into view (every tab control above it), and the card to the top of its page.
    void ShowCard(ResultCard card)
    {
        if (card.IsDisposed) { Toast(Tone.Info, "That result was closed; Activity › Recent still has it."); return; }
        var pages = new List<TabPage>();
        for (Control? c = card; c != null; c = c.Parent) if (c is TabPage p) pages.Add(p);
        pages.Reverse();
        foreach (var p in pages) if (p.Parent is TabControl tc) tc.SelectedTab = p;
        if (card.Parent is ScrollableControl sc) sc.ScrollControlIntoView(card);
    }

    LibraryMod? ModNamed(string? name) => name == null ? null : _studio.Library.Mods.FirstOrDefault(m => m.Name == name);

    IReadOnlyList<string> InstallTargetNames() => [.. _cfg.Targets.Where(t => t.Enabled).Select(t => t.Name)];

    /// What a card's button does: the standard verbs are wired to the app; Custom and Try again run their own work.
    async Task RunResultAction(ResultCard card, ResultAction a)
    {
        if (card.Result is not { } r) return;
        switch (a.Verb)
        {
            case ResultVerb.Details:
                OpenActivity(r.Key);
                break;
            case ResultVerb.OpenMod:
                ShowTab("Mods");
                if (ModNamed(r.ModName) is { } shown) { _selectedMod = shown; RefreshMods(); ShowModDetails(shown); }
                break;
            case ResultVerb.TurnOnAndInstall:
                var mod = ModNamed(r.ModName);
                if (mod == null) { Toast(Tone.Warn, $"Couldn't find \"{r.ModName}\" in the library: was it renamed or deleted?"); return; }
                card.SetLine("Installing…");
                // the install that starts after this click: one already running may not have this mod's change
                var ended = _installWatch.Next();
                // a click on the button is the go-ahead: switch it on without the countdown and install now (DeployNow
                // ends any countdown other switches started and takes them in); clashes are said after the install
                if (mod is { Enabled: false }) SwitchModNow(mod, true, offerUndo: false, deploy: false);
                _ = DeployNow();
                while (!ended.IsCompleted)
                {
                    await Task.WhenAny(ended, Task.Delay(300));
                    if (ended.IsCompleted) break;
                    // the clash question was cancelled, or nothing started and nothing waits: no install is coming
                    bool coming = _jobs.IsRunning(InstallJob) || _jobs.IsQueued(InstallJob);
                    if (mod is { Enabled: false } || !coming) { _installWatch.Forget(ended); if (!card.IsDisposed) card.SetLine(null); return; }
                }
                if (card.IsDisposed) return;
                if (await ended == JobOutcome.Done)
                {
                    card.Show(r with { ModOn = true, Actions = [.. r.Actions.Where(x => x.Verb != ResultVerb.TurnOnAndInstall)] });
                    card.SetLine(ResultCards.InstalledLine(InstallTargetNames()), Tone.Good);
                }
                else card.SetLine("✕ The install didn't finish: the Install button at the top right says why, and a click on it tries again.", Tone.Bad);
                break;
            default:
                if (a.Run != null) await a.Run();
                break;
        }
    }

    /// A card button's work threw (Try again, Swap another…): said on the card, in the log and as a toast.
    void ResultActionFailed(ResultCard card, ResultAction a, Exception e)
    {
        string key = card.Result?.Key ?? "result";
        Log($"{a.Text} failed: {e.Message}", Tone.Bad, key);
        if (!card.IsDisposed) card.SetLine($"✕ {a.Text} didn't work: Details has why.", Tone.Bad);
        ShowToast(Tone.Bad, $"{a.Text} failed: {e.Message}", new ToastAction("Details", () => OpenActivity(key)));
    }

    // ================================================================== Activity

    /// Opens the Activity panel, at the lines of the job <paramref name="key"/> when given. Part B.
    internal void OpenActivity(string? key = null)
    {
        if (_activityView == null) { _termUser = true; ApplyTerminal(); return; }
        _activityState.Request();
        ApplyActivity();
        _activityView.ShowKey(key);
    }
}

/// Waits for the install a click asked for. An install already running when the click came started before it, so it
/// may not have the change; the one to wait for is the next install that starts after the request (the queued run,
/// or a new one). Pure: MainForm tells it which install job runs now (<see cref="Seen"/>) and how each one ended.
public sealed class InstallWatch
{
    readonly List<TaskCompletionSource<JobOutcome>> _pending = [];   // asked for; their install hasn't started yet
    readonly Dictionary<object, List<TaskCompletionSource<JobOutcome>>> _armed = [];   // by the install they wait for
    object? _current;

    /// How many requests still wait.
    public int Waiting => _pending.Count + _armed.Values.Sum(l => l.Count);

    /// The end of the next install that starts from now on.
    public Task<JobOutcome> Next()
    {
        var t = new TaskCompletionSource<JobOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending.Add(t);
        return t.Task;
    }

    /// The install job running now (null: none). One not seen before has started: the requests made so far wait for it.
    public void Seen(object? running)
    {
        if (running != null && running != _current && _pending.Count > 0)
        {
            if (!_armed.TryGetValue(running, out var list)) _armed[running] = list = [];
            list.AddRange(_pending);
            _pending.Clear();
        }
        _current = running;
    }

    /// An install ended: the requests waiting for that one get its outcome.
    public void Ended(object job, JobOutcome outcome)
    {
        if (_armed.Remove(job, out var list)) foreach (var t in list) t.TrySetResult(outcome);
        if (_current == job) _current = null;
    }

    /// A request that started no install after all (the clash question was cancelled): it stops waiting.
    public void Forget(Task<JobOutcome> request)
    {
        _pending.RemoveAll(t => t.Task == request);
        foreach (var list in _armed.Values) list.RemoveAll(t => t.Task == request);
    }
}

/// Runs a button's work without dropping what it throws: <paramref name="failed"/> hears about it.
public static class Guard
{
    public static async void Fire(Func<Task> work, Action<Exception> failed)
    {
        try { await work(); }
        catch (Exception e) { failed(e); }
    }
}
