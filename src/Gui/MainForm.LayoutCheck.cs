using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// Developer aids kept from the retired prototype tools (MainForm.ProtoTools.cs, v1.3.0): the layout check (DpiAudit)
/// on Ctrl+Shift+D and at start-up (Debug builds, or OOTMS_LAYOUT_CHECK=1), and the screenshot harness's hold on the
/// timed "✓ Ready" pill (<see cref="ProtoFlags.HoldTimedHides"/>).
public sealed partial class MainForm
{
    void InitLayoutCheck() => AddShortcut(Keys.Control | Keys.Shift | Keys.D, () => RunDpiAudit(said: true));

    /// ProtoFlags.HoldTimedHides (pictures of the window): the "✓ Ready" pill's 4 s (part C's timer) wait while
    /// held: when asked, or by default while this window is parked as a child (not top-level), as the screenshot
    /// harness draws it. Done by stretching the timer's interval, so part C's own rule for hiding is left exactly as
    /// it is; let go, the interval is put back, which starts the 4 s over. Checked again when the window is parked
    /// or shown (the harness parks it after building it).
    void HoldTimedHidesWhenAsked()
    {
        int normal = _readyHide.Interval;
        void Follow()
        {
            if (IsDisposed) return;
            bool hold = ProtoFlags.HoldTimedHides ?? !TopLevel;
            int want = hold ? int.MaxValue : normal;
            if (_readyHide.Interval != want) _readyHide.Interval = want;
        }
        void Changed() { if (IsDisposed) return; if (InvokeRequired) BeginInvoke(Follow); else Follow(); }
        ProtoFlags.HoldChanged += Changed;
        Disposed += (_, _) => ProtoFlags.HoldChanged -= Changed;
        VisibleChanged += (_, _) => Follow();
        ParentChanged += (_, _) => Follow();
        HandleCreated += (_, _) => Follow();
        Follow();
    }

    /// The layout check: logs each problem in Activity; <paramref name="said"/> (Ctrl+Shift+D): also a toast.
    void RunDpiAudit(bool said)
    {
        var found = DpiAudit.Run(this);
        foreach (var line in found) Log("Layout check: " + line);
        if (found.Count > 0) Log($"Layout check: {found.Count} problem{(found.Count == 1 ? "" : "s")} at {DeviceDpi * 100 / 96}% ({ClientSize.Width}×{ClientSize.Height} px).");
        if (said)
            Toast(found.Count == 0 ? Tone.Good : Tone.Warn, found.Count == 0 ? "Layout check: nothing cut off." : $"Layout check: {found.Count} problem{(found.Count == 1 ? "" : "s")}.",
                found.Count == 0 ? [] : [new ToastAction("Details", () => OpenActivity())]);
    }
}
