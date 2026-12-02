using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using OotModStudio.Dialogue.TextBox;

namespace OotModStudio.Gui.Schedule;

/// The selected line as the game's dialogue window would show it, drawn from the game's own layout, textures, font
/// and animations (<see cref="TextBoxPainter"/>): the window comes in, the text types out, an arrow asks for a
/// button, and a click or Space / Enter / Right turns the page (Left goes back). After the last page the window
/// leaves; the next click plays the line again. Assets load off the UI thread; while they load, or when they
/// cannot, a one-line message is shown instead and <see cref="Ready"/> is false.
public sealed class TextBoxPreview : Control
{
    enum Step { Idle, In, Typing, Waiting, PageOut, Out, Ended }

    readonly Studio _studio;
    readonly System.Windows.Forms.Timer _frame = new() { Interval = 15 };
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 150 };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly TextBoxPainter.PictureCache _cache = new();
    readonly OwnedToolTip _tips = new();
    readonly Font _small = Theme.UiFont(8.5f);

    TextBoxAssets? _assets;
    string? _problem, _progress = "Loading the text box…";
    bool _loading;                  // a load is under way
    string _stamp = "";             // of the game dump the assets (or the failure) came from

    List<TextPage> _pages = [];
    string? _speaker, _pendingMarkup, _note;
    bool _forceTruth;
    int _page;
    Step _step = Step.Idle;
    double _stepAt, _windowAt, _promptAt, _lastInput, _lastEdit = -10, _lastKey = -10;
    int _burst;
    bool _revealAll, _truthShown;
    Rectangle _replayRect, _pageRect;
    bool _hotReplay;

    const double IdleSeconds = 30;      // looping animations rest after this long without a click or an edit

    public TextBoxPreview(Studio studio)
    {
        _studio = studio;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleName = "Text box preview";
        AccessibleDescription = "The selected line as the game shows it. Space or Enter: next page. Left: previous page.";
        _frame.Tick += (_, _) => Tick();
        _debounce.Tick += (_, _) => { _debounce.Stop(); ApplyEdit(); };
        Theme.Changed += OnThemeChanged;
        _tips.SetToolTip(this, Hint);
    }

    // ------------------------------------------------------------------ public surface

    /// True once the game's text box can be drawn.
    [Browsable(false)]
    public bool Ready => _assets != null;

    /// The game's text box once it is loaded (its font measures whether a line fits).
    public TextBoxAssets? Assets => _assets;

    /// Why the preview cannot be drawn (null while loading or when it can).
    [Browsable(false)]
    public string? Problem => _problem;

    /// Raised when <see cref="Ready"/> or <see cref="Problem"/> change.
    public event Action? ReadyChanged;

    [Browsable(false)]
    public int PageCount => _pages.Count;
    [Browsable(false)]
    internal int PageIndex => _page;
    /// True while the window is up and waiting for the button (the page is fully typed).
    [Browsable(false)]
    internal bool WaitingForButton => _step == Step.Waiting;
    /// True when the current page is drawn in the Mask of Truth window.
    [Browsable(false)]
    internal bool ShowsTruthWindow => _assets != null && _pages.Count > 0 && TruthNow;

    /// Draw every page in the Mask of Truth window (off: only the pages written in the Mask of Truth voice).
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ForceTruth
    {
        get => _forceTruth;
        set { if (_forceTruth == value) return; _forceTruth = value; Restart(); }
    }

    /// Shows another line from its first page: the window comes in again. markup null: nothing selected.
    /// note: a short remark drawn in the corner (for lines the game shows somewhere else than in this window).
    public void ShowLine(string? markup, string? speaker, string? note = null)
    {
        _debounce.Stop(); _pendingMarkup = null;
        _speaker = speaker; _note = note;
        _pages = markup == null ? [] : TextRuns.Parse(markup);
        _page = 0;
        _lastInput = Now;
        Restart();
    }

    /// The text of the shown line changed (the user is typing): keeps the page, does not replay the window.
    public void UpdateText(string markup)
    {
        _pendingMarkup = markup;
        _burst = Now - _lastKey < 0.7 ? _burst + 1 : 1;       // keystrokes coming in a row
        _lastKey = Now;
        _debounce.Stop(); _debounce.Start();
    }

    // ------------------------------------------------------------------ loading

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_assets == null && !_loading) LoadAssets();
    }

    /// Loads the game's text box again: after a failure ("Try again"), or when the game dump was changed.
    public void Retry()
    {
        if (_loading || IsDisposed) return;
        _assets = null; _problem = null; _progress = "Loading the text box…";
        _cache.Clear();
        Invalidate();
        LoadAssets();
    }

    /// The game dump may have been swapped since the text box was read (Settings): then it is read again.
    async void CheckDump()
    {
        if (_loading || _stamp.Length == 0) return;
        string now;
        try { now = await Task.Run(() => TextBoxAssets.Stamp(_studio)); } catch (Exception) { return; }
        if (IsDisposed || _loading || now == _stamp) return;
        Retry();
    }

    async void LoadAssets()
    {
        _loading = true;
        try
        {
            var progress = new Progress<string>(p => { if (_assets == null && !IsDisposed) { _progress = p; Invalidate(); } });
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    _stamp = await Task.Run(() => TextBoxAssets.Stamp(_studio));
                    var assets = await TextBoxAssets.LoadAsync(_studio, progress);
                    if (IsDisposed) return;
                    _assets = assets; _problem = null; _progress = null;
                    Restart();
                    break;
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException && attempt < 2)
                {
                    // the dump was being changed: read from the new one
                    if (IsDisposed) return;
                }
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _problem = "The game's text box could not be loaded: " + (ex is AggregateException { InnerException: { } inner } ? inner.Message : ex.Message) + " · click to try again";
            _progress = null;
            Invalidate();
        }
        finally { _loading = false; }
        if (!IsDisposed) ReadyChanged?.Invoke();
    }

    // ------------------------------------------------------------------ the sequence

    double Now => _clock.Elapsed.TotalSeconds;
    static bool Motion => SystemInformation.UIEffectsEnabled;
    TextPage? Page => _page >= 0 && _page < _pages.Count ? _pages[_page] : null;
    bool TruthNow => _forceTruth || (Page?.TruthVoice ?? false);
    float Seconds(string animation, string? layout = null) => _assets == null ? 0 : TextBoxPainter.Duration(_assets, animation, layout);

    void Go(Step step)
    {
        _step = step; _stepAt = Now;
        if (step == Step.Waiting) _promptAt = Now;
        bool truth = TruthNow;
        if (step == Step.In || truth != _truthShown) _windowAt = Now;      // the Truth mark plays when its window appears
        _truthShown = truth;
    }

    /// From the top of the current page list: window in, then type.
    void Restart()
    {
        if (_assets == null) { Invalidate(); return; }
        if (_pages.Count == 0 || _pages.All(p => p.Length == 0)) { _step = Step.Idle; StopFrames(); Invalidate(); return; }
        _page = Math.Clamp(_page, 0, _pages.Count - 1);
        _revealAll = !Motion;
        Go(Motion ? Step.In : Step.Waiting);
        StartFrames();
        Invalidate();
    }

    void ShowPage(int page, bool typed)
    {
        _page = Math.Clamp(page, 0, Math.Max(0, _pages.Count - 1));
        _revealAll = !typed || !Motion;
        Go(_revealAll ? Step.Waiting : Step.Typing);
        StartFrames();
        Invalidate();
    }

    /// The button press: finish typing, next page, leave after the last one, play again after that.
    void Advance()
    {
        if (_assets == null || _pages.Count == 0) return;
        _lastInput = Now;
        switch (_step)
        {
            case Step.In: _revealAll = true; Go(Step.Waiting); break;
            case Step.Typing: _revealAll = true; Go(Step.Waiting); break;
            case Step.Waiting when _page + 1 < _pages.Count:
                if (Motion) Go(Step.PageOut); else ShowPage(_page + 1, typed: false);
                break;
            case Step.Waiting:
                if (Motion) Go(Step.Out); else { _page = 0; ShowPage(0, typed: false); }
                break;
            case Step.Ended or Step.Idle: _page = 0; Restart(); return;
            default: return;
        }
        StartFrames();
        Invalidate();
    }

    void Back()
    {
        if (_assets == null || _pages.Count == 0) return;
        _lastInput = Now;
        if (_step is Step.Ended or Step.Out) { ShowPage(_pages.Count - 1, typed: false); return; }
        if (_page > 0) ShowPage(_page - 1, typed: false);
        else if (_step == Step.Typing) { _revealAll = true; Go(Step.Waiting); Invalidate(); }
    }

    void Replay() { _lastInput = Now; _page = 0; Restart(); }

    void ApplyEdit()
    {
        if (_pendingMarkup == null) return;
        var pages = TextRuns.Parse(_pendingMarkup);
        _pendingMarkup = null;
        // a single change types the page out again; someone typing along gets the text whole
        bool fast = _burst >= 2 || Now - _lastEdit < 1.2;
        _lastEdit = _lastInput = Now;
        _pages = pages;
        if (_assets == null) { Invalidate(); return; }
        if (_pages.Count == 0 || _pages.All(p => p.Length == 0)) { _step = Step.Idle; Invalidate(); return; }
        ShowPage(Math.Min(_page, _pages.Count - 1), typed: !fast);
    }

    void StartFrames() { if (!_frame.Enabled && Visible && IsHandleCreated && _assets != null) _frame.Start(); }
    void StopFrames() { if (_frame.Enabled) _frame.Stop(); }

    void Tick()
    {
        if (_assets == null || !Visible || IsDisposed) { StopFrames(); return; }
        double t = Now - _stepAt;
        bool moving = true;
        switch (_step)
        {
            case Step.In:
                if (t >= Seconds("In")) Go(_revealAll ? Step.Waiting : Step.Typing);
                break;
            case Step.Typing:
                if (Page is not { } page || _revealAll || page.RevealedAt((float)t, TextBoxPainter.LettersPerSecond(_assets)) >= page.Length) Go(Step.Waiting);
                break;
            case Step.PageOut:
                if (t >= Seconds("TextOut")) { _page++; _revealAll = false; Go(Step.Typing); }
                break;
            case Step.Out:
                if (t >= Seconds("Out")) { _step = Step.Ended; moving = false; }
                break;
            case Step.Waiting:
                // the arrow bounces and the Truth window's rim drifts for as long as the game waits; here they rest
                // once nobody has touched the preview for a while
                moving = Motion && Now - _lastInput < IdleSeconds;
                break;
            default: moving = false; break;
        }
        // 60 frames a second for the short transitions and the typing; the endless loops (the bouncing arrow, the
        // Truth window's drifting rim, which redraws a dozen pictures) run at 30
        int interval = _step == Step.Waiting && Now - _promptAt > 0.5 || _step is Step.Typing or Step.Waiting && _truthShown ? 33 : 15;
        if (_frame.Interval != interval) _frame.Interval = interval;
        if (!moving) StopFrames();
        Invalidate();
    }

    TextBoxState State()
    {
        double now = Now, t = now - _stepAt;
        var page = Page;
        var s = new TextBoxState
        {
            Truth = TruthNow, Speaker = _speaker, Page = page,
            Seconds = Motion ? (float)now : 0f,
            WindowSeconds = Motion ? (float)(now - _windowAt) : 1000f,
            PhaseSeconds = (float)t,
        };
        switch (_step)
        {
            case Step.In: s.Phase = TextBoxPhase.In; s.Revealed = 0; break;
            case Step.Typing: s.Revealed = page == null || _revealAll ? int.MaxValue : page.RevealedAt((float)t, TextBoxPainter.LettersPerSecond(_assets!)); break;
            case Step.Waiting: s.PromptSeconds = Motion ? (float)(now - _promptAt) : 1000f; break;
            case Step.PageOut: s.Phase = TextBoxPhase.PageOut; break;
            case Step.Out: s.Phase = TextBoxPhase.Out; break;
            default: s.Phase = TextBoxPhase.Hidden; break;
        }
        return s;
    }

    // ------------------------------------------------------------------ input

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        if (_assets == null) { if (_problem != null) Retry(); return; }      // "click to try again"
        if (_replayRect.Contains(e.Location)) Replay();
        else Advance();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool hot = _replayRect.Contains(e.Location);
        if (hot != _hotReplay) { _hotReplay = hot; Invalidate(_replayRect); _tips.SetToolTip(this, hot ? "Play the line again from the start" : Hint); }
    }

    /// The pointer wakes the resting loops (the bouncing arrow, the Truth window's rim).
    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _lastInput = Now;
        if (_step == Step.Waiting && Motion) StartFrames();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hotReplay) { _hotReplay = false; Invalidate(_replayRect); } }

    const string Hint = "Click or press Space for the next page · Left: previous page · R: play again";

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Space or Keys.Enter when _assets == null: if (_problem != null) Retry(); break;      // "try again" from the keyboard
            case Keys.Space or Keys.Enter or Keys.Right: Advance(); break;
            case Keys.Left: Back(); break;
            case Keys.R or Keys.Home: Replay(); break;
            default: return;
        }
        e.Handled = true; e.SuppressKeyPress = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated) CheckDump();
        if (!Visible) StopFrames();
        else if (_assets != null && _step is not (Step.Idle or Step.Ended)) { _lastInput = Now; StartFrames(); }
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); _cache.Clear(); }

    void OnThemeChanged() { if (!IsDisposed) Invalidate(); }

    // ------------------------------------------------------------------ painting


    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ClientRectangle;
        if (r.Width < 4 || r.Height < 4) return;
        // the stage: no game scene, a quiet dark backdrop with a faint grid so the window's soft edges read
        Color top = Theme.Mix(Theme.StageCenter, Color.Black, 0.25f), bottom = Theme.Mix(Theme.StageCenter, Color.Black, 0.55f);
        using (var bg = new LinearGradientBrush(r, top, bottom, 90f)) g.FillRectangle(bg, r);
        using (var grid = new SolidBrush(Color.FromArgb(10, 255, 255, 255)))
        {
            int cell = Math.Max(8, r.Height / 8);
            for (int y = 0, row = 0; y < r.Height; y += cell, row++)
                for (int x = (row & 1) * cell; x < r.Width; x += cell * 2) g.FillRectangle(grid, x, y, cell, cell);
        }
        _replayRect = _pageRect = Rectangle.Empty;

        if (_assets == null)
        {
            Message(g, r, _problem ?? _progress ?? "Loading the text box…", _problem != null);
        }
        else if (_pages.Count == 0 || _step == Step.Idle)
        {
            Message(g, r, "Select a line to see it in the game's text box.", false);
        }
        else
        {
            try
            {
                var area = RectangleF.Inflate(r, -3, -3);
                TextBoxPainter.Draw(g, area, _assets, State(), cache: _cache);
            }
            catch (Exception ex)
            {
                // a drawing fault must not take the Dialogue tab down
                StopFrames();
                _problem = "The text box could not be drawn: " + ex.Message + " · click to try again";
                _assets = null;
                BeginInvoke(() => ReadyChanged?.Invoke());
                Message(g, r, _problem, true);
            }
            if (_step == Step.Ended) Message(g, r, "End of the line · click to play it again", false);
            Overlay(g, r);
        }
        using var border = new Pen(Focused ? Theme.Accent : Theme.Border);
        g.DrawRectangle(border, 0, 0, r.Width - 1, r.Height - 1);
    }

    void Message(Graphics g, Rectangle r, string text, bool warn) =>
        TextRenderer.DrawText(g, text, Font, Rectangle.Inflate(r, -8, -4), warn ? Theme.Warn : Color.FromArgb(205, 212, 222),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

    /// Page counter and the replay button, bottom right.
    void Overlay(Graphics g, Rectangle r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        string pages = $"{Math.Min(_page + 1, _pages.Count)} / {_pages.Count}";
        var size = TextRenderer.MeasureText(g, pages, _small, Size.Empty, TextFormatFlags.NoPadding);
        int h = Math.Max(16, size.Height + 2), pad = 4;
        _replayRect = new Rectangle(r.Right - h - pad, r.Bottom - h - pad, h, h);
        _pageRect = new Rectangle(_replayRect.Left - size.Width - 10, _replayRect.Top, size.Width + 8, h);
        using (var chip = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
        {
            using var path = Theme.Pill(RectangleF.FromLTRB(_pageRect.Left, _pageRect.Top, _replayRect.Right, _replayRect.Bottom));
            g.FillPath(chip, path);
        }
        TextRenderer.DrawText(g, pages, _small, _pageRect, Color.FromArgb(225, 230, 238), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (!string.IsNullOrEmpty(_note) && _pageRect.Left - pad * 3 > 60)
        {
            int noteW = Math.Min(TextRenderer.MeasureText(g, _note, _small, Size.Empty, TextFormatFlags.NoPadding).Width + 10, _pageRect.Left - pad * 3);
            var noteRect = new Rectangle(r.Left + pad, _pageRect.Top, noteW, h);
            using (var chip = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) using (var path = Theme.Pill(noteRect)) g.FillPath(chip, path);
            TextRenderer.DrawText(g, _note, _small, Rectangle.Inflate(noteRect, -5, 0), Color.FromArgb(205, 212, 222), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        // replay: an open circle with an arrow head
        var c = _replayRect;
        float cx = c.Left + c.Width / 2f, cy = c.Top + c.Height / 2f, rad = c.Height * 0.27f;
        using var pen = new Pen(_hotReplay ? Theme.Accent : Color.FromArgb(225, 230, 238), 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, -50, 290);
        var tip = new PointF(cx + rad * MathF.Cos(-50 * MathF.PI / 180), cy + rad * MathF.Sin(-50 * MathF.PI / 180));
        using var head = new SolidBrush(pen.Color);
        g.FillPolygon(head, [new PointF(tip.X - 4.2f, tip.Y - 1.6f), new PointF(tip.X + 1.4f, tip.Y - 3.6f), new PointF(tip.X + 1.2f, tip.Y + 2.6f)]);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Theme.Changed -= OnThemeChanged;
            _frame.Dispose(); _debounce.Dispose(); _tips.Dispose(); _small.Dispose();
            _cache.Clear();
        }
        base.Dispose(disposing);
    }
}
