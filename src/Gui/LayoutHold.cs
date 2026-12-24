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
    /// Tests only: pages are laid out while hidden, as they were (the comparison for <see cref="UntilShown"/>).
    internal static bool NoUntilShown;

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

    /// Holds the layout of a page that isn't shown yet until it is: what changes in it meanwhile (its texts filled in, its
    /// sizes scaled) is laid out once, when it is first seen. The hidden Settings page was laid out ~2,900 times while the
    /// window opened, most of the time the opening took.
    public static void UntilShown(Control page)
    {
        if (Off || NoUntilShown || page.Visible && page.IsHandleCreated) return;
        var held = new List<Control>();
        Collect(page, held);
        foreach (var c in held) c.SuspendLayout();
        void Shown(object? s, EventArgs e)
        {
            if (!page.Visible || !page.IsHandleCreated) return;   // "visible" before its window is up: not seen yet
            page.VisibleChanged -= Shown;
            for (int i = held.Count - 1; i >= 0; i--) if (!held[i].IsDisposed) held[i].ResumeLayout(false);
            Settle(held);
            held.Clear();
        }
        page.VisibleChanged += Shown;
    }

    /// Lays out <paramref name="all"/> (parents first in the list) until nothing moves: widths come down from the page and
    /// heights go back up, so it takes a few rounds. An AutoSize panel only grows, so each is then shut and opened again,
    /// the inner ones first, or it would keep the room its unwrapped texts took in the first round.
    static void Settle(List<Control> all)
    {
        static bool Grows(Control c) => c is Panel { AutoSize: true, AutoSizeMode: AutoSizeMode.GrowOnly, Visible: true, IsDisposed: false } and not (FlowLayoutPanel or TableLayoutPanel);
        foreach (var c in all) if (Grows(c)) c.Height = 0;
        Rounds(all);
        for (int i = all.Count - 1; i >= 0; i--)
        {
            if (!Grows(all[i])) continue;
            int was = all[i].Height;
            all[i].Height = 0;
            all[i].PerformLayout();
            all[i].Parent?.PerformLayout();
            if (all[i].Height != was) Rounds(all);   // what is around it is right before the next one out is measured
        }
        Rounds(all);
    }

    static void Rounds(List<Control> all)
    {
        for (int round = 0; round < 6; round++)
        {
            var before = all.ConvertAll(c => c.Bounds);
            foreach (var c in all) if (!c.IsDisposed) c.PerformLayout();
            for (int i = all.Count - 1; i >= 0; i--) if (!all[i].IsDisposed) all[i].PerformLayout();
            if (all.ConvertAll(c => c.Bounds).SequenceEqual(before)) break;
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
