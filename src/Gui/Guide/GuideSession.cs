namespace OotModStudio.Gui.Guide;

/// Runs one lesson or one question at a time over the app's windows. It knows steps, not tabs.
public sealed class GuideSession(Form main, bool offscreen = false) : IDisposable
{
    GuideOverlay? _view;
    GuideLesson? _lesson;
    int _at;
    bool _was, _seen, _lost;
    GuideCard? _question;

    public GuideLesson? Lesson => _lesson;
    public GuideStep? Step => _lesson?.Steps[_at];
    internal GuideOverlay? View => _view;
    /// A lesson or a question is up.
    public bool Busy => _lesson != null || _question != null;
    internal Func<long>? ClockForTests;
    /// Fills in what a step's words leave open (the name of the lesson's mod).
    public Func<string, string> Fill { get; init; } = text => text;

    /// A lesson ended (its lesson, and whether it was followed to its last step).
    public event Action<GuideLesson, bool>? Ended;

    // ------------------------------------------------------------------ questions

    public void Ask(GuideCard card, Func<GuideSpot?>? about, bool focus)
    {
        if (_lesson != null) return;
        _question = card;
        Over(main).Show(card, about);
        if (focus) _view!.Box.TakeFocus();
    }

    public bool Ticked => _view?.Box.Ticked ?? false;

    /// Takes a question away. Nothing when none is up.
    public void Dismiss()
    {
        if (_question == null) return;
        _question = null;
        Leave();
    }

    // ------------------------------------------------------------------ lessons

    public void Run(GuideLesson lesson)
    {
        if (_lesson != null) return;
        _question = null;
        _lesson = lesson;
        _at = 0;
        lesson.Begin?.Invoke();
        if (!offscreen) Application.Idle += OnIdle;
        ShowStep(entered: true);
    }

    bool Applies(int i) => _lesson!.Steps[i].When?.Invoke() ?? true;

    int? From(int i, int way)
    {
        for (i += way; i >= 0 && i < _lesson!.Steps.Count; i += way) if (Applies(i)) return i;
        return null;
    }

    public void Next() => Go(From(_at, 1));
    public void Back() { if (From(_at, -1) is { } i) Go(i); }

    /// Past the steps of the part this one is in.
    public void SkipPart()
    {
        int i = _at;
        while (From(i, 1) is { } n) { i = n; if (_lesson!.Steps[i].Part != Step!.Part) { Go(i); return; } }
        Go(null);
    }

    void Go(int? i)
    {
        if (_lesson == null) return;
        if (i is not { } to) { End(true); return; }
        _at = to;
        ShowStep(entered: true);
    }

    public void Stop() => End(false);

    /// Ends the lesson now, without the fade when the app is closing.
    public void End(bool finished, bool atOnce = false)
    {
        _question = null;
        if (_lesson is not { } l) { if (atOnce) Drop(); else Leave(); return; }
        _lesson = null;
        Application.Idle -= OnIdle;
        if (atOnce) Drop(); else Leave();
        l.End?.Invoke();
        Ended?.Invoke(l, finished);
    }

    /// "Step 3 of 5", or "Setting 2 of 14" inside a part.
    internal string Progress()
    {
        var steps = _lesson!.Steps;
        var step = steps[_at];
        if (step.Part != null)
        {
            var part = Enumerable.Range(0, steps.Count).Where(i => steps[i].Part == step.Part && Applies(i)).ToList();
            return $"{step.Part} {part.IndexOf(_at) + 1} of {part.Count}";
        }
        int n = steps.Take(_at).Count(s => s.Part == null) + steps.Take(_at).Where(s => s.Part != null).Select(s => s.Part).Distinct().Count();
        return $"Step {n + 1} of {_lesson.Count}";
    }

    void ShowStep(bool entered)
    {
        var step = Step!;
        if (entered)
        {
            (_seen, _lost) = (false, false);
            step.Enter?.Invoke();
            if (_lesson == null) return;   // it ended meanwhile
            _was = step.Done?.Invoke() ?? false;
        }
        bool last = From(_at, 1) == null;
        var buttons = new List<GuideButton> { new("Stop", Stop) };
        if (step.Part != null) buttons.Add(new($"Skip {step.Part.ToLowerInvariant()}s", SkipPart));
        if (From(_at, -1) != null) buttons.Add(new("Back", Back));
        buttons.Add(new(last ? "Done" : "Next", Next, Primary: true));
        Over(WindowNow()).Show(new GuideCard(step.Title, Fill(_lost && step.Where.Length > 0 ? step.Where : step.Instead?.Invoke() ?? step.Body), buttons) { Step = Progress(), Cancel = Stop, Width = step.Width }, step.Target, step.Clear);
        _seen |= _view!.Target != null;
    }

    Form WindowNow() => Step?.Window?.Invoke() is { IsDisposed: false, Visible: true } f ? f : main;

    GuideOverlay Over(Form host)
    {
        if (_view is { } v && v.Host == host && !v.Host.IsDisposed) return v;
        Drop();
        _view = new GuideOverlay(host, offscreen);
        if (ClockForTests != null) _view.Clock = ClockForTests;
        _view.TargetChanged += TargetChanged;
        return _view;
    }

    void TargetChanged()
    {
        if (_lesson == null) return;
        if (_view!.Target != null) { _seen = true; if (!_lost) return; _lost = false; }
        else { if (!_seen || _lost) return; _lost = true; }
        ShowStep(entered: false);
    }

    void OnIdle(object? s, EventArgs e) => Check();

    /// Looks whether the step's window opened or closed, and whether the user did what the step asks.
    public void Check()
    {
        if (Step is not { } step) return;
        if (_view == null || _view.Host != WindowNow()) ShowStep(entered: false);
        bool done = step.Done?.Invoke() ?? false, was = _was;
        _was = done;
        if (done && !was && From(_at, 1) != null) { Next(); return; }
        if (offscreen) _view!.Follow();
    }

    void Leave()
    {
        if (_view is not { } v) return;
        v.Leave(() => { v.Dispose(); if (_view == v) _view = null; });
    }

    void Drop() { _view?.Dispose(); _view = null; }

    public void Dispose() { Application.Idle -= OnIdle; _lesson = null; _question = null; Drop(); }
}
