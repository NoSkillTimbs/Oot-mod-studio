namespace OotModStudio.Gui;

/// Holds the layout of a whole subtree while something changes in it, then lays it out once, deepest first.
/// A page turning visible makes every container in it lay itself out again (ScrollableControl does on becoming
/// visible), and an AutoSize child doing so lays out each AutoSize parent above it: one control at a time, the
/// Settings page's cards were laid out ~30 times over (0.4–1 s per show). Held, each container lays out once.
public static class LayoutHold
{
    /// The subtrees held now (a hold inside one of them adds nothing; one elsewhere is held too).
    [ThreadStatic] static List<Control>? _held;

    /// Tests and probes only: no holding (before/after comparisons).
    internal static bool Off;

    /// Runs <paramref name="change"/> with the layout of <paramref name="root"/> and every container under it held.
    /// <paramref name="shown"/>: what the change brings into view, when that isn't <paramref name="root"/> (its first
    /// showing goes unheld, as the root's would).
    public static void Run(Control root, Action change, Control? shown = null)
    {
        var roots = _held ??= [];
        if (Off || root.IsDisposed || roots.Any(r => r == root || r.Contains(root))) { change(); return; }
        // the first showing of <shown> makes its windows: only its AutoSize containers are held then (holding all of
        // them, or the whole window, while the windows were made doubled Characters' first visit, 250 → 570 ms)
        bool firstShow = shown != null && !Seen.TryGetValue(shown, out _);
        if (firstShow) { Seen.Add(shown!, shown!); root = shown!; }
        var held = new List<Control>();
        Collect(root, held);
        // while the windows are made, only the AutoSize containers (through which one child's change climbs to the page)
        if (firstShow) held.RemoveAll(c => !c.AutoSize);
        foreach (var c in held) c.SuspendLayout();   // parents before children
        roots.Add(root);
        try { change(); }
        finally
        {
            roots.Remove(root);
            // children first: each parent then measures children that are already laid out
            for (int i = held.Count - 1; i >= 0; i--)
                if (!held[i].IsDisposed) held[i].ResumeLayout(true);
        }
    }

    /// The subtrees changed once already (their windows exist since).
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Seen = new();

    static void Collect(Control c, List<Control> into)
    {
        if (c.Controls.Count == 0 && into.Count > 0) return;   // a leaf lays nothing out
        into.Add(c);
        foreach (Control child in c.Controls) Collect(child, into);
    }
}
