namespace OotModStudio.Gui.Shell2;

// OWNER: A
/// A switch for the screenshot harness (pictures of the window). The prototype's "--classic-<part>" switches that
/// lived here were retired with the classic UI (v1.3.0).
public static class ProtoFlags
{
    /// For pictures of the window (the screenshot harness), never set by the app: things that go away by themselves
    /// after a few seconds (the "✓ Ready" pill, 4 s) wait while they are held, so every shot of a state shows the
    /// same. null (the default): held only in a window that is not a top-level window, which nobody can see (the
    /// harness parks MainForm as a hidden child to draw it), so the harness needs no setting and the app's own
    /// window keeps its 4 s. true: held in every window; false: in none. Let go, their countdown starts over.
    public static bool? HoldTimedHides
    {
        get => Volatile.Read(ref _hold) switch { 1 => true, 2 => false, _ => null };
        set
        {
            int v = value switch { true => 1, false => 2, null => 0 };
            if (Interlocked.Exchange(ref _hold, v) != v) HoldChanged?.Invoke();
        }
    }
    static int _hold;

    /// Raised when <see cref="HoldTimedHides"/> changes (on the thread that set it).
    public static event Action? HoldChanged;
}
