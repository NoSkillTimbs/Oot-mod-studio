namespace OotModStudio.Gui.Shell2;

// OWNER: D (mod library grid, 1.5.1)
/// The wait before switching mods on and off installs them: about 7 s after the LAST switch, so several mods can be
/// switched in a row and installed once. Every switch starts the wait again. While <see cref="Hold"/> says so (a mod
/// is being written, an install is running) the wait stands still and goes on afterwards. InstallNow ends it at
/// once; Cancel ends it without installing (the switches stay as they are and wait to be installed). It is shown in
/// the top bar's Install button (<see cref="InstallStatus.CountingDown"/>).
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
    /// wait stands still, and the button's tooltip says what is being written.
    public Mods.ModWriteGate? Writes { get; set; }

    /// Why the wait stands still: "the mod being written is done", "the install running now ends"
    /// (GUI-UI4); null when it doesn't.
    public string? HeldFor { get; private set; }

    /// A wait is under way.
    public bool Running { get; private set; }

    /// The wait stands still (<see cref="Hold"/>).
    public bool Held => Running && _heldLeft >= 0;

    /// Switches made since the wait began.
    public int Changes { get; private set; }

    /// Whole seconds left (rounded up), 0 when nothing waits.
    public int SecondsLeft => !Running ? 0 : (int)Math.Ceiling(Math.Max(0, _heldLeft >= 0 ? _heldLeft : _due - _now()) / 1000.0);

    /// The wait is over (or it was ended early): install.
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

    /// Ends the wait and installs.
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

    public void Dispose() => _timer?.Dispose();
}
