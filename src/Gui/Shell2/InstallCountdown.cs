namespace OotModStudio.Gui.Shell2;

/// The wait before switching mods on and off installs them: about 7 s after the LAST switch, so several mods can be
/// switched in a row and installed once. Every switch starts the wait again. While <see cref="Hold"/> says so (a mod
/// is being written, an install is running) the wait stands still and goes on afterwards. Install now ends it at
/// once; Cancel ends it without installing (the switches stay as they are and wait to be installed).
/// UI thread only. The clock can be given (tests); the window's own timer ticks it.
public sealed class InstallCountdown : IDisposable
{
    public const int DefaultDelayMs = 7000;

    readonly Func<long> _now;
    readonly System.Windows.Forms.Timer? _timer;
    long _due;
    long _heldLeft = -1;   // ≥ 0 while held: what was left of the wait
    int _lastSeconds = -1;

    /// <paramref name="now"/>: the clock in ms (default Environment.TickCount64); <paramref name="ownTimer"/>:
    /// tick itself with a window timer (off in tests that call <see cref="Tick"/>).
    public InstallCountdown(Func<long>? now = null, bool ownTimer = true)
    {
        _now = now ?? (() => Environment.TickCount64);
        if (ownTimer)
        {
            _timer = new System.Windows.Forms.Timer { Interval = 200 };
            _timer.Tick += (_, _) => Tick();
        }
    }

    /// How long the wait is, from the last switch.
    public int DelayMs { get; set; } = DefaultDelayMs;

    /// True while the wait has to stand still (an install is running; a mod being written, when <see cref="Writes"/>
    /// isn't given).
    public Func<bool>? Hold { get; set; }

    /// The write gate the mods' write sessions hold (<see cref="Mods.ModWrites.GateFor"/>): while a session is open the
    /// wait stands still, and the strip says what is being written.
    public Mods.ModWriteGate? Writes { get; set; }

    /// Why the wait stands still, for the strip: "the mod being written is done", "the install running now ends";
    /// null when it doesn't.
    public string? HeldFor { get; private set; }

    /// A wait is under way.
    public bool Running { get; private set; }

    /// The wait stands still (<see cref="Hold"/>).
    public bool Held => Running && _heldLeft >= 0;

    /// Switches made since the wait began.
    public int Changes { get; private set; }

    /// Whole seconds left (rounded up), 0 when nothing waits.
    public int SecondsLeft => !Running ? 0 : (int)Math.Ceiling(Math.Max(0, _heldLeft >= 0 ? _heldLeft : _due - _now()) / 1000.0);

    /// The wait is over (or Install now): install.
    public event Action? Due;

    /// Something to show changed: begun, a second gone, held, ended.
    public event Action? Changed;

    /// A switch: the wait starts again from the full delay.
    public void Poke()
    {
        Changes++;
        Running = true;
        _due = _now() + DelayMs;
        if (_heldLeft >= 0) _heldLeft = DelayMs;
        _timer?.Start();
        Tick();
        Say(force: true);
    }

    /// Install now: ends the wait and installs.
    public void InstallNow()
    {
        if (!Running) return;
        End();
        Due?.Invoke();
    }

    /// Ends the wait without installing. True when one was running.
    public bool Cancel()
    {
        if (!Running) return false;
        End();
        return true;
    }

    void End()
    {
        Running = false;
        Changes = 0;
        _heldLeft = -1;
        _timer?.Stop();
        Say(force: true);
    }

    /// Moves the wait on (the timer calls it; tests call it with their own clock).
    public void Tick()
    {
        if (!Running) return;
        long now = _now();
        string? why = HoldReason();
        if (why != null)
        {
            bool changed = why != HeldFor;
            HeldFor = why;
            if (_heldLeft < 0) { _heldLeft = Math.Max(0, _due - now); Say(force: true); }
            else if (changed) Say(force: true);
            return;
        }
        HeldFor = null;
        if (_heldLeft >= 0) { _due = now + _heldLeft; _heldLeft = -1; Say(force: true); }
        if (now >= _due) { InstallNow(); return; }
        Say(force: false);
    }

    /// Why the wait has to stand still now, or null. A write session open says what it writes; Hold alone (no gate
    /// given) is a write or an install, as the window's Hold always was.
    string? HoldReason()
    {
        if (Writes is { Writing: true } gate)
        {
            var under = gate.Under;
            return under.Count == 1 ? $"{under[0]} is done" : "the mod being written is done";
        }
        if (Hold?.Invoke() != true) return null;
        return Writes != null ? "the install running now ends" : "the mod being written is done";
    }

    void Say(bool force)
    {
        int s = SecondsLeft;
        if (!force && s == _lastSeconds) return;
        _lastSeconds = s;
        Changed?.Invoke();
    }

    /// What the strip says now. <paramref name="heldFor"/>: why it waits (<see cref="HeldFor"/>).
    public static string Text(bool running, bool held, int seconds, int changes, string? heldFor = null)
    {
        if (!running) return "";
        string what = changes == 1 ? "1 switch" : $"{changes} switches";
        return held ? $"Install waits until {heldFor ?? "the mod being written is done"} ({what})…" : $"Installing in {seconds} s… ({what})";
    }

    /// What the strip says now, for this wait.
    public string Says => Text(Running, Held, SecondsLeft, Changes, HeldFor);

    public void Dispose() => _timer?.Dispose();
}

/// The strip over the mod library while switches wait to be installed: "Installing in 7 s… [Install now] [Cancel]".
/// It never asks anything; it hides itself when the wait ends.
public sealed class InstallCountdownStrip : Panel
{
    readonly Label _text = new() { AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    public readonly LinkLabel InstallNow = new() { Text = "Install now", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    public readonly LinkLabel Cancel = new() { Text = "Cancel", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    InstallCountdown? _countdown;

    /// [Cancel] ended the wait (nothing was installed).
    public event Action? CancelClicked;

    public InstallCountdownStrip()
    {
        Visible = false;
        AccessibleRole = AccessibleRole.StatusBar;
        AccessibleName = "Install countdown";
        InstallNow.AccessibleName = "Install now";
        Cancel.AccessibleName = "Cancel the install";
        Controls.AddRange([_text, InstallNow, Cancel]);
    }

    /// What it shows now.
    public string Says => _text.Text;

    /// Laid over the list (MainForm places it on the list's top edge, in front): no gap under it, the whole strip is
    /// the bar. Docked above a list (false), it keeps S of gap under it.
    public bool Overlay { get; set; }

    public void Follow(InstallCountdown countdown)
    {
        _countdown = countdown;
        countdown.Changed += ShowState;
        InstallNow.LinkClicked += (_, _) => countdown.InstallNow();
        Cancel.LinkClicked += (_, _) => { if (countdown.Cancel()) CancelClicked?.Invoke(); };
        ShowState();
    }

    /// The text and visibility follow the countdown (named so it doesn't hide Control.Show).
    void ShowState()
    {
        if (IsDisposed || _countdown is not { } c) return;
        _text.Text = c.Says;
        AccessibleDescription = _text.Text;
        if (Visible != c.Running) Visible = c.Running;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = Metrics.L(this), s = Metrics.S(this);
        int h = Metrics.Lines(this, 1.75);
        int want = Overlay ? h : h + s;   // docked: S under it, the gap to the list
        if (Height != want) Height = want;
        int y = (h - l) / 2;
        int right = ClientSize.Width - s;
        Cancel.Location = new Point(right - Cancel.PreferredWidth, y);
        InstallNow.Location = new Point(Cancel.Left - s - InstallNow.PreferredWidth, y);
        _text.Bounds = new Rectangle(s, 0, Math.Max(1, InstallNow.Left - 2 * s), h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int h = Metrics.Lines(this, 1.75);
        using (var b = new SolidBrush(Theme.SurfaceAlt)) e.Graphics.FillRectangle(b, 0, 0, Width, h);
        using (var bar = new SolidBrush(ModTileColumn.OnFill)) e.Graphics.FillRectangle(bar, 0, 0, Metrics.Px(this, 3), h);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var b = new SolidBrush(Parent?.BackColor ?? Theme.Back);
        e.Graphics.FillRectangle(b, ClientRectangle);
    }

    /// The text and links are repainted in the theme's colours (Theme.Apply styles them too).
    public void ApplyTheme()
    {
        _text.ForeColor = Theme.Text;
        _text.BackColor = Theme.SurfaceAlt;
        foreach (var link in new[] { InstallNow, Cancel })
        {
            link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = Theme.Gold;
            link.BackColor = Theme.SurfaceAlt;
        }
        Invalidate(true);
    }
}
