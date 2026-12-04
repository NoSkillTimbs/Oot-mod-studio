using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui.Guide;

/// Something to press in the guide's box.
public sealed record GuideButton(string Text, Action Click, bool Primary = false);

/// A lesson to pick in the guide's box.
public sealed record GuideChoice(string Title, string Subtitle, Action Click);

/// What the guide's box says: a title, a text (**bold**, "• " lines), lessons to pick, a tick box, and buttons.
public sealed record GuideCard(string Title, string Body, IReadOnlyList<GuideButton> Buttons)
{
    public string Step { get; init; } = "";
    public string Tick { get; init; } = "";
    public IReadOnlyList<GuideChoice> Choices { get; init; } = [];
    /// The target gets a ring and stays dimmed (the pill a question is about).
    public bool RingOnly { get; init; }
    /// Esc, and closing the box.
    public Action? Cancel { get; init; }
    public int Width { get; init; } = 450;
}

/// The control a step is about: the part of <paramref name="On"/> to light up (in its own coordinates).
public readonly record struct GuideSpot(Control On, Rectangle Area)
{
    public static GuideSpot? Of(Control? c) => c is { IsDisposed: false } ? new(c, c.ClientRectangle) : null;

    /// The least area around some controls, as one spot.
    public static GuideSpot? Around(params Control?[] all)
    {
        var shown = all.OfType<Control>().Where(c => c.Visible && c.Parent != null).ToList();
        if (shown.Count == 0) return null;
        var first = shown[0];
        return new(first, shown.Select(c => first.RectangleToClient(c.RectangleToScreen(c.ClientRectangle))).Aggregate(Rectangle.Union));
    }

    /// The part that shows, in <paramref name="window"/>'s client coordinates; null when it isn't on screen (another
    /// tab, scrolled away, a closed part).
    public Rectangle? In(Form window)
    {
        if (On.IsDisposed || !On.Visible || !On.IsHandleCreated || On.FindForm() != window) return null;
        var r = On.RectangleToScreen(Area);
        for (Control? c = On.Parent; c != null && c != window; c = c.Parent)
        {
            if (!c.Visible) return null;
            r.Intersect(c.RectangleToScreen(c.ClientRectangle));
        }
        r = window.RectangleToClient(r);
        r.Intersect(window.ClientRectangle);
        return r.Width > 3 && r.Height > 3 ? r : null;
    }
}

/// One step of a lesson. All of it is data: the guide doesn't know the tabs.
public sealed record GuideStep(string Title, string Body, Func<GuideSpot?> Target)
{
    /// The user did it: the lesson goes on. Counts from when it turns true while the step shows.
    public Func<bool>? Done { get; init; }
    /// Puts the app where the step needs it (a tab, a search cleared). Run when the step is shown.
    public Action? Enter { get; init; }
    /// The window the step is in, when it isn't the main one (null while it isn't open).
    public Func<Form?>? Window { get; init; }
    /// Said when the target isn't on screen: where to find it.
    public string Where { get; init; } = "";
    /// Said instead of <see cref="Body"/> when it isn't null: what the step is about isn't there (an action was skipped).
    public Func<string?>? Instead { get; init; }
    /// Shown only then (a switch the window has for some files only).
    public Func<bool>? When { get; init; }
    /// Steps of one part ("Setting") count together as one step, and can be skipped together.
    public string? Part { get; init; }
    public int Width { get; init; } = 450;
    /// The box stays off this too when there is room: a column of settings, say.
    public Func<GuideSpot?>? Clear { get; init; }
}

/// A lesson: its steps, what it needs first, and what it changes back when it ends.
public sealed record GuideLesson(string Tab, string Title, string Subtitle, string Does, IReadOnlyList<GuideStep> Steps)
{
    /// What is missing for this lesson (null: it can run).
    public Func<string?>? Missing { get; init; }
    /// Run when the lesson starts and when it ends.
    public Action? Begin { get; init; }
    public Action? End { get; init; }
    public int Count => Steps.Count(s => s.Part == null) + Steps.Where(s => s.Part != null).Select(s => s.Part).Distinct().Count();
    public string Line => $"{Subtitle} · {Count} steps";
}
