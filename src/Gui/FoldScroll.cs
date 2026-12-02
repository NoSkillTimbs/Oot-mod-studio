namespace OotModStudio.Gui;

/// "A fold never moves what's above it", for the two lists that lay out and scroll their own rows: the Voices rows
/// (<see cref="VoiceEditorPanel"/>, an AutoScroll panel) and the Audio list (<see cref="Audio.AudioList"/>, its own
/// scroll bar). When a row or group closes while the list is scrolled down, the list gets shorter and the scroll
/// would have to move up to stay in range, pulling everything above the fold down the screen. So the height the list
/// scrolls over (<see cref="Extent"/>) keeps the room that was below the view until the user scrolls back up past it.
///
/// The two lists that the system scrolls for them keep their own way, because what moves them is the control itself:
/// <see cref="FoldingTree"/> (Characters, Items, Schedules; a ListBox: an anchor row plus a WndProc that keeps the
/// list box from picking a folded heading) and <see cref="GameFileTree"/> (Files; a TreeView: drawing held while
/// Windows opens a node, then the top node put back).
public sealed class FoldScroll
{
    /// The rows' own height, as last laid out.
    public int Content { get; private set; }

    /// The height the list scrolls over: <see cref="Content"/>, or more while a fold's room below is kept.
    public int Extent { get; private set; }

    /// The rows were laid out again (a fold, a refresh), <paramref name="content"/> high, with the list scrolled to
    /// <paramref name="scroll"/> in a <paramref name="view"/> high window. At the top the extent is the rows'; scrolled
    /// down, it keeps the room it had down to the bottom of the view, so a fold above leaves the rows where they are.
    /// Returns the new <see cref="Extent"/>.
    public int Layout(int content, int scroll, int view)
    {
        Content = content;
        return Extent = ExtentFor(content, scroll, view);
    }

    /// What <see cref="Layout"/> would make the extent, without keeping it (a list trying a width first).
    public int ExtentFor(int content, int scroll, int view) =>
        scroll > 0 ? Math.Max(content, Math.Min(Math.Max(Extent, content), scroll + view)) : content;

    /// Where a scroll to <paramref name="y"/> lands (within the extent). A scroll by the user, or any scroll up, gives
    /// back the room kept below that is no longer needed: it goes as the list is scrolled back up past it.
    public int ScrollTo(int y, int scroll, int view, bool user)
    {
        y = Math.Clamp(y, 0, Math.Max(0, Extent - view));
        if (user || y < scroll) Extent = Math.Max(Content, Math.Min(Extent, y + view));
        return y;
    }

    /// The largest scroll the extent allows in a <paramref name="view"/> high window.
    public int MaxScroll(int view) => Math.Max(0, Extent - view);

    /// A new list: nothing kept.
    public void Reset() { Content = 0; Extent = 0; }
}
