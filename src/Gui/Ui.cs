namespace OotModStudio.Gui;

/// Building blocks for parts of the window that are rebuilt while it runs (the mod rows, a mod's details, the
/// emulator targets, the dump's packages, the source chips).
public static class Ui
{
    /// The one tooltip window for the main form (per UI thread). A <c>new ToolTip()</c> per control was a window each,
    /// never released. A tooltip is a native window that only works on the thread that made it: the app has one UI
    /// thread, but tests build windows on several, and one shared tooltip popped an unhandled-exception box ("Adding the
    /// tip to the native ToolTip control did not succeed") from a hidden test window onto the user's screen.
    /// The main window owns it (<see cref="OwnTips"/>): it is disposed with that window, and the next window made on
    /// the thread gets a new one (a second window used to share the first one's, by then disposed with it).
    /// Once its window is gone this is that window's disposed tooltip, which ignores every tip (TIP-N1: it used to
    /// be a new one nobody owned, the "made and dropped" case OwnedToolTip exists to end). Only a thread that never
    /// had a window (a control built on its own, in a test) gets one made here.
    public static OwnedToolTip Tips => _tips ??= new OwnedToolTip();
    [ThreadStatic] static OwnedToolTip? _tips;
    /// This thread's windows' tooltips, the newest last: when a window goes, the one still open has its own back.
    [ThreadStatic] static List<OwnedToolTip>? _owned;

    /// <paramref name="window"/> owns this thread's tooltip from now on: a new one, disposed with the window.
    public static void OwnTips(Form window)
    {
        var tips = _tips = new OwnedToolTip();
        (_owned ??= []).Add(tips);
        window.Disposed += (_, _) =>
        {
            // Disposed is raised on the window's thread: the thread these statics belong to
            _owned?.Remove(tips);
            tips.Dispose();
            if (ReferenceEquals(_tips, tips)) _tips = _owned is { Count: > 0 } left ? left[^1] : tips;   // tips: disposed, ignores every tip
        };
    }

    public static void Tip(Control c, string? text) => Tips.SetToolTip(c, text);

    /// Replaces everything in <paramref name="host"/> with <paramref name="children"/> (added in order) and applies
    /// the theme. What was there before is disposed: Controls.Clear() alone leaves the removed controls, their
    /// window handles, fonts and timers alive until the form closes.
    public static void Replace(Control host, IEnumerable<Control> children)
    {
        host.SuspendLayout();
        try
        {
            Clear(host);
            foreach (var c in children) host.Controls.Add(c);
            Theme.Apply(host);
        }
        finally { host.ResumeLayout(true); }
    }

    /// Removes and disposes every child of <paramref name="host"/>. The disposing happens a moment later, from the
    /// message loop: the control whose click asked for the rebuild (a row's ▲, a Remove button) is among them and
    /// is still in the middle of that click.
    public static void Clear(Control host)
    {
        var old = host.Controls.Cast<Control>().ToArray();
        if (old.Length == 0) return;
        host.Controls.Clear();
        foreach (var c in old) Tips.SetToolTip(c, null);
        void DisposeAll() { foreach (var c in old) Discard(c); }
        if (host.IsHandleCreated && !host.IsDisposed) host.BeginInvoke(DisposeAll); else DisposeAll();
    }

    /// Disposes a control that is no longer shown, with its children and their tooltips.
    public static void Discard(Control c)
    {
        Forget(c);
        c.Dispose();
    }

    static void Forget(Control c)
    {
        Tips.SetToolTip(c, null);
        if (c.ContextMenuStrip is { } menu) { c.ContextMenuStrip = null; menu.Dispose(); }
        foreach (Control k in c.Controls) Forget(k);
    }

    /// Shows a menu made for one right-click and releases it once it has closed.
    public static void PopupAt(this ContextMenuStrip menu, Control at, Point where)
    {
        menu.Closed += (_, _) => { if (at.IsHandleCreated && !at.IsDisposed) at.BeginInvoke(menu.Dispose); else menu.Dispose(); };
        menu.Show(at, where);
    }

    /// Runs <paramref name="action"/> once the control has had no call for <paramref name="ms"/> (typing in a
    /// filter, edits arriving in a burst). The returned action is the trigger.
    public static Action Debounce(Control owner, int ms, Action action)
    {
        var timer = new System.Windows.Forms.Timer { Interval = ms };
        timer.Tick += (_, _) => { timer.Stop(); if (!owner.IsDisposed) action(); };
        owner.Disposed += (_, _) => timer.Dispose();
        return () => { timer.Stop(); timer.Start(); };
    }
}
