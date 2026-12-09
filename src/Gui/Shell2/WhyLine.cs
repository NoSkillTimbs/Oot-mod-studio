namespace OotModStudio.Gui.Shell2;

// OWNER: B
/// The line under a control that can't be used: why (Muted) and a fix link (Gold), e.g. "Needs the size-table
/// data.  Set it up". Hidden while the control can be used. Windows shows no tooltip on a greyed-out button, so the
/// reason is said here, next to it.
public sealed class WhyLine : LinkLabel
{
    public Action? Fix { get; set; }

    public WhyLine()
    {
        AutoSize = true;
        UseMnemonic = false;
        Tag = "muted";
        Visible = false;
        LinkBehavior = LinkBehavior.HoverUnderline;
        Recolour();
        Theme.Changed += Recolour;
    }

    public void Set(GateState state)
    {
        Fix = state.Fix;
        bool show = !state.Open && state.Why != null;
        string text = show ? state.Why + (state.FixText != null ? "  " + state.FixText : "") : "";
        if (Text != text) Text = text;
        Links.Clear();
        if (show && state.FixText != null) Links.Add(text.Length - state.FixText.Length, state.FixText.Length);
        AccessibleName = text;
        Visible = show;
        Recolour();
    }

    /// What the fix link does (also for tests).
    public void RunFix() => Fix?.Invoke();

    protected override void OnLinkClicked(LinkLabelLinkClickedEventArgs e) { base.OnLinkClicked(e); RunFix(); }

    void Recolour()
    {
        if (IsDisposed) return;
        ForeColor = Theme.Muted;
        LinkColor = ActiveLinkColor = VisitedLinkColor = Theme.Gold;
    }

    protected override void Dispose(bool disposing) { if (disposing) Theme.Changed -= Recolour; base.Dispose(disposing); }
}

/// The rule: no new "Enabled = false" without a Gate. A gated control is on or off with its reason shown on its
/// WhyLine; RefreshAll works every gate out again (after a setting, a selection or a job changed).
public static class Gate
{
    // with the thread each gate was bound on: its controls are only ever touched there
    static readonly List<(WeakReference<Control> Control, WhyLine? Why, Func<GateState> State, Thread Owner)> Bound = [];
    static readonly object Lock = new();

    /// Gates <paramref name="control"/> by <paramref name="state"/>, the reason shown on <paramref name="why"/>.
    public static void Bind(Control control, WhyLine? why, Func<GateState> state)
    {
        lock (Lock) Bound.Add((new(control), why, state, Thread.CurrentThread));
        Apply(control, why, state);
    }

    /// Works every bound gate out again. Gates of controls that have gone are dropped.
    public static void RefreshAll()
    {
        List<(WeakReference<Control>, WhyLine?, Func<GateState>, Thread)> live;
        lock (Lock)
        {
            Bound.RemoveAll(b => !b.Control.TryGetTarget(out var c) || c.IsDisposed || !b.Owner.IsAlive);
            live = [.. Bound];
        }
        foreach (var (wr, why, state, owner) in live)
            if (wr.TryGetTarget(out var c) && !c.IsDisposed)
            {
                if (owner == Thread.CurrentThread) { Apply(c, why, state); continue; }
                // another window's gate (another thread): posted to its thread, never applied from here. A control
                // with no handle yet said InvokeRequired false and was changed from this thread, which corrupted its
                // links ("Overlapping link regions") when two windows refreshed at once; it is brought up to date by
                // its own window's next refresh.
                if (!c.IsHandleCreated) continue;
                try { c.BeginInvoke(() => { if (!c.IsDisposed) Apply(c, why, state); }); }
                catch (InvalidOperationException) { }   // its window went meanwhile
            }
    }

    /// How many gates are bound (tests).
    public static int Count { get { lock (Lock) return Bound.Count; } }

    /// The state now, for a control that wants to say more than the WhyLine (a button's text, a tooltip).
    public static GateState StateOf(Control control)
    {
        lock (Lock)
            foreach (var (wr, _, state, _) in Bound)
                if (wr.TryGetTarget(out var c) && c == control) return state();
        return GateState.Ready;
    }

    static void Apply(Control c, WhyLine? why, Func<GateState> state)
    {
        GateState s;
        try { s = state(); }
        catch (Exception e) { s = GateState.Closed("Couldn't check this: " + e.Message); }
        c.Enabled = s.Open;
        if (why is { IsDisposed: false }) why.Set(s);
        if (c.AccessibleDescription != (s.Open ? null : s.Why)) c.AccessibleDescription = s.Open ? null : s.Why;
    }
}
