namespace OotModStudio.Gui;

/// The window's tooltips (1.5.3, after the crash): every ToolTip in the app is one of these, owned by a
/// long-lived part of its window (the main window itself through <see cref="Ui.Tips"/>, or a panel that disposes it
/// with itself), never made and dropped.
///
/// Why: a ToolTip given a tip after it was disposed hooks the tip's window again (its HandleCreated), and the next time
/// that window's handle is made (a style change, a parked test window, a second window) WinForms threw
/// NullReferenceException in ToolTip.CreateHandle from the window's WM_CREATE. A panel's tooltip is disposed with
/// the panel, but its rows and timers could still set a tip a moment later. So once this is disposed every
/// SetToolTip is ignored, and so is a tip for a control that is gone or going.
///
/// Hold it as <c>OwnedToolTip</c> (not <c>ToolTip</c>): SetToolTip is hidden, not overridden (WinForms' isn't virtual).
public sealed class OwnedToolTip : ToolTip
{
    int _disposed;
    static readonly List<WeakReference<OwnedToolTip>> _all = [];
    public OwnedToolTip() { lock (_all) { _all.RemoveAll(w => !w.TryGetTarget(out var t) || t.IsDisposed); _all.Add(new(this)); } }

    /// Some other tooltip of the window already says something for this control.
    public static bool AnotherHas(Control control, OwnedToolTip than)
    {
        lock (_all) return _all.Any(w => w.TryGetTarget(out var t) && t != than && !t.IsDisposed && t._english.TryGetValue(control, out _));
    }

    /// Disposed (its owner is gone): it takes no more tips.
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <see cref="ToolTip.SetToolTip"/>, except after Dispose, and for a control that is disposed or being disposed.
    public new void SetToolTip(Control control, string? caption)
    {
        if (IsDisposed || control.IsDisposed || control.Disposing) return;
        // the tip is shown in the app's language (Loc.cs); its English is kept, so a language change redoes it
        _english.Remove(control);
        if (!string.IsNullOrEmpty(caption))
        {
            _english.Add(control, caption);
            // a ToolTip keeps every control it was given: one that is gone is let go, or its window stays in memory
            if (!_watched.TryGetValue(control, out _)) { _watched.Add(control, this); control.Disposed += Forget; }
        }
        if (_language == null) Listen();
        base.SetToolTip(control, caption == null ? null : Loc.T(caption));
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, string> _english = new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> _watched = new();
    Action? _language;

    void Forget(object? sender, EventArgs e)
    {
        if (sender is not Control c) return;
        c.Disposed -= Forget;
        _watched.Remove(c); _english.Remove(c);
        if (!IsDisposed) base.SetToolTip(c, null);
    }

    /// The language change reaches this tooltip without keeping it: a static event kept each one its window forgot to
    /// dispose, and with it the window and everything in it.
    void Listen()
    {
        var me = new WeakReference<OwnedToolTip>(this);
        Action? told = null;
        told = () => { if (me.TryGetTarget(out var t)) t.Retranslate(); else Loc.Changed -= told; };
        Loc.Changed += _language = told;
    }

    void Retranslate()
    {
        if (IsDisposed) return;
        foreach (var (control, english) in _english.ToArray())
            if (!control.IsDisposed && !control.Disposing) base.SetToolTip(control, Loc.T(english));
    }

    protected override void Dispose(bool disposing)
    {
        Interlocked.Exchange(ref _disposed, 1);
        if (_language is { } told) { _language = null; Loc.Changed -= told; }
        base.Dispose(disposing);
    }
}
