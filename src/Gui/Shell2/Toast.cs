using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace OotModStudio.Gui.Shell2;

// OWNER: B
/// Toasts (UI-PROTOTYPE-SPEC.md section 2): an owned borderless window that never takes focus, at most 3 at the
/// bottom right, 6 s (10 s with an action, paused on hover; Bad stays until closed), a repeat within 2 s shown
/// once (a Bad one: while the first is still up), held while a modal is open, each kept in Activity › Recent. The
/// rules live in the pure ToastQueue; the windows (ToastWindow) and where they go (ToastLayout) only show what it says. ToastHost joins them to a window.
public sealed class ToastQueue
{
    public const int Max = 3, LifeMs = 6000, ActionLifeMs = 10_000, RepeatMs = 2000, RecentMax = 200;

    /// One toast. It stays in <see cref="Recent"/> after it has gone from the screen, with its actions.
    public sealed class Item
    {
        readonly HashSet<ToastAction> _used = [];
        internal Item(Tone tone, string text, IReadOnlyList<ToastAction> actions, long at, bool noteOnly)
        { Tone = tone; Text = text; Actions = actions; CreatedAt = at; LastSeenAt = at; NoteOnly = noteOnly; }

        public Tone Tone { get; }
        public string Text { get; }
        public IReadOnlyList<ToastAction> Actions { get; }
        public long CreatedAt { get; }
        /// The clock time it came (Recent shows it).
        public DateTime When { get; } = DateTime.Now;
        /// A result card's compact copy: kept in Recent, never shown as a toast.
        public bool NoteOnly { get; }
        /// Bad toasts stay until they are closed.
        public bool Sticky => Tone == Tone.Bad;
        public int LifeMs => Actions.Count > 0 ? ActionLifeMs : ToastQueue.LifeMs;
        /// How long it has been on screen, not counting hover or a held queue.
        public long AgeMs { get; internal set; }
        /// Raised once, when the toast actually goes: its time ran out on screen, × closed it, a newer one pushed it
        /// out, or one of its actions closed it (that action is passed; null for the rest). A toast waiting for room
        /// or for a dialog to close hasn't gone. Something offered by the toast (an Undo) lives exactly as long.
        public event Action<ToastAction?>? Went;
        internal void Go(ToastAction? by)
        {
            if (Gone) return;
            Gone = true;
            Went?.Invoke(by);
        }
        public bool Hovered { get; internal set; }
        public bool Gone { get; internal set; }
        internal long LastSeenAt;
        public bool Used(ToastAction a) => _used.Contains(a);
        internal bool Use(ToastAction a) => _used.Add(a);
    }

    readonly List<Item> _visible = [], _waiting = [], _recent = [];
    long _clock;   // the last time the ages were brought up to
    bool _held;

    /// What shows now, oldest first (the newest is drawn at the bottom).
    public IReadOnlyList<Item> Visible => _visible;
    /// What waits for room (or for a modal to close).
    public IReadOnlyList<Item> Waiting => _waiting;
    /// Every toast and card of the session, newest first.
    public IReadOnlyList<Item> Recent => _recent;
    public bool Held => _held;

    /// Raised when what shows (or Recent) changed.
    public event Action? Changed;

    /// A new toast at <paramref name="now"/> (ms). Null when the same toast (tone and words, spaces and line ends at
    /// either end aside) came less than 2 s ago, or is a Bad one still on screen or waiting: it shows once. A safety
    /// net for two callers saying the same thing; each event should still raise one toast.
    public Item? Add(Tone tone, string text, IReadOnlyList<ToastAction> actions, long now)
    {
        Advance(now);
        text = text.Trim();
        var same = _recent.FirstOrDefault(r => !r.NoteOnly && r.Tone == tone && r.Text == text);
        if (same != null && (now - same.LastSeenAt < RepeatMs || same.Sticky && !same.Gone)) { same.LastSeenAt = now; return null; }
        var item = new Item(tone, text, actions, now, noteOnly: false);
        Remember(item);
        _waiting.Add(item);
        Promote();
        Changed?.Invoke();
        return item;
    }

    /// A line in Recent only (a result card's compact copy).
    public Item Note(Tone tone, string text, IReadOnlyList<ToastAction> actions, long now)
    {
        Advance(now);
        var item = new Item(tone, text, actions, now, noteOnly: true) { Gone = true };
        Remember(item);
        Changed?.Invoke();
        return item;
    }

    void Remember(Item item)
    {
        _recent.Insert(0, item);
        if (_recent.Count > RecentMax) _recent.RemoveAt(_recent.Count - 1);
    }

    /// Ages the toasts up to <paramref name="now"/> and lets the ones whose time is up go.
    public void Tick(long now)
    {
        Advance(now);
        bool changed = false;
        foreach (var t in _visible.Where(t => !t.Sticky && t.AgeMs >= t.LifeMs).ToList()) { Drop(t); changed = true; }
        if (Promote() || changed) Changed?.Invoke();
    }

    void Advance(long now)
    {
        long d = Math.Max(0, now - _clock);
        _clock = Math.Max(_clock, now);
        if (_held || d == 0) return;
        foreach (var t in _visible) if (!t.Hovered) t.AgeMs += d;
    }

    /// The mouse is over a toast (its clock stops) or has left it.
    public void Hover(Item item, bool on, long now) { Advance(now); item.Hovered = on; }

    /// A modal window opened (true) or closed: while held nothing new shows and no clock runs.
    public void Hold(bool on, long now)
    {
        if (_held == on) return;
        Advance(now);
        _held = on;
        if (!on && Promote()) Changed?.Invoke();
    }

    /// × on a toast.
    public void Close(Item item, long now) => Close(item, null, now);

    void Close(Item item, ToastAction? by, long now)
    {
        Advance(now);
        bool changed = _visible.Contains(item) || _waiting.Contains(item);
        Drop(item, by);
        Promote();
        if (changed) Changed?.Invoke();
    }

    /// Runs one of a toast's actions, from the toast or from Recent: at most once. The toast then goes.
    public bool Run(Item item, ToastAction action, long now)
    {
        if (!item.Actions.Contains(action) || !item.Use(action)) return false;
        Close(item, action, now);
        action.Run();
        Changed?.Invoke();
        return true;
    }

    void Drop(Item item, ToastAction? by = null) { _visible.Remove(item); _waiting.Remove(item); item.Go(by); }

    /// Moves waiting toasts on screen while there is room; a full screen makes room by letting its oldest toast
    /// that isn't Bad go (it stays in Recent). With three Bad ones up, the new one waits.
    bool Promote()
    {
        if (_held) return false;
        bool changed = false;
        while (_waiting.Count > 0)
        {
            if (_visible.Count >= Max)
            {
                var oldest = _visible.FirstOrDefault(t => !t.Sticky);
                if (oldest == null) break;
                Drop(oldest);
            }
            var next = _waiting[0];
            _waiting.RemoveAt(0);
            next.AgeMs = 0;
            _visible.Add(next);
            changed = true;
        }
        return changed;
    }
}

/// Where the toasts go: stacked up from the bottom right of the window, 2S in from its right edge and 2S above the
/// Activity bar, S apart, the newest at the bottom.
public static class ToastLayout
{
    /// <param name="client">the window's client area, on the screen</param>
    /// <param name="barTop">the top of the Activity bar, on the screen</param>
    /// <param name="sizes">the toasts' sizes, oldest first</param>
    public static Rectangle[] Stack(Rectangle client, int barTop, IReadOnlyList<Size> sizes, int s)
    {
        var r = new Rectangle[sizes.Count];
        int bottom = Math.Min(barTop, client.Bottom) - 2 * s;
        for (int i = sizes.Count - 1; i >= 0; i--)
        {
            var z = sizes[i];
            r[i] = new Rectangle(client.Right - 2 * s - z.Width, bottom - z.Height, z.Width, z.Height);
            bottom = r[i].Top - s;
        }
        return r;
    }
}

/// One toast on the screen: an owned borderless window that never takes the focus (so typing carries on), 24L wide,
/// a gold frame, a tone bar, the text, its links and ×. The links are painted and hit here: no child control that
/// could take the focus.
public sealed class ToastWindow : Form
{
    const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
    ToastQueue.Item? _item;
    readonly List<(ToastAction Action, Rectangle Bounds)> _links = [];
    Rectangle _close, _text;
    Point _mouse = new(-1, -1);

    /// A link (or ×) was clicked. Null: ×.
    public event Action<ToastAction?>? Clicked;

    public ToastWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        ControlBox = false;
        MinimizeBox = MaximizeBox = false;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        AccessibleRole = AccessibleRole.Alert;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW; return cp; }
    }

    /// True when the window is made so it never takes the focus (for tests).
    public bool NoActivate => (CreateParams.ExStyle & (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)) == (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW) && ShowWithoutActivation;

    public ToastQueue.Item? Item => _item;
    public IReadOnlyList<(ToastAction Action, Rectangle Bounds)> LinkRects => _links;
    public Rectangle CloseRect => _close;

    public void SetToast(ToastQueue.Item item)
    {
        _item = item;
        AccessibleName = item.Text + (item.Actions.Count > 0 ? ". " + string.Join(", ", item.Actions.Select(a => a.Text)) : "");
        Fit();
    }

    Font LinkFont => Theme.Shared(Theme.FontKind.Ui, Font.SizeInPoints - 0.5f, FontStyle.Underline);
    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
    const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    /// Sizes the window from its text: 24L wide, as tall as the text and the links need.
    void Fit()
    {
        if (_item == null) return;
        int l = Metrics.L(this), s = Metrics.S(this), bar = Metrics.Px(this, 4);
        int w = 24 * l;
        int x = bar + 2 * s, closeW = l;
        int textW = w - x - 2 * s - closeW - s;
        int textH = Math.Max(l, TextRenderer.MeasureText(_item.Text, Font, new Size(textW, 0), Wrap).Height);
        _text = new Rectangle(x, 2 * s, textW, textH);
        _close = new Rectangle(w - 2 * s - closeW, 2 * s, closeW, l);
        _links.Clear();
        int y = _text.Bottom + s, lx = x;
        foreach (var a in _item.Actions)
        {
            var size = TextRenderer.MeasureText(a.Text, LinkFont, Size.Empty, One);
            if (lx > x && lx + size.Width > w - 2 * s) { lx = x; y += l; }
            _links.Add((a, new Rectangle(lx, y, size.Width, l)));
            lx += size.Width + 2 * s;
        }
        int h = (_links.Count > 0 ? _links[^1].Bounds.Bottom : _text.Bottom) + 2 * s;
        Size = new Size(w, h);
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); Fit(); }

    /// The action under <paramref name="p"/> (client coordinates), or null.
    public ToastAction? ActionAt(Point p) => _links.FirstOrDefault(l => l.Bounds.Contains(p)).Action;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;
        Cursor = ActionAt(e.Location) != null || _close.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _mouse = new(-1, -1); Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        if (_close.Contains(e.Location)) Clicked?.Invoke(null);
        else if (ActionAt(e.Location) is { } a) Clicked?.Invoke(a);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        if (_item == null) return;
        int bar = Metrics.Px(this, 4);
        using (var b = new SolidBrush(Theme.ToneColor(_item.Tone))) g.FillRectangle(b, 0, 0, bar * 2, Height);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float pw = Metrics.Px(this, 2);
        using (var pen = Theme.GoldPen(new RectangleF(0, 0, Width, Height), pw)) g.DrawRectangle(pen, pw / 2, pw / 2, Width - pw, Height - pw);
        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, _item.Text, Font, _text, Theme.Text, Wrap);
        foreach (var (a, r) in _links)
        {
            bool used = _item.Used(a);
            TextRenderer.DrawText(g, a.Text, LinkFont, r, used ? Theme.Muted : r.Contains(_mouse) ? Theme.Text : Theme.Gold, One | TextFormatFlags.VerticalCenter);
        }
        TextRenderer.DrawText(g, "×", Font, _close, _close.Contains(_mouse) ? Theme.Text : Theme.Muted, One | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// Joins a <see cref="ToastQueue"/> to a window: one <see cref="ToastWindow"/> per toast on screen, stacked by
/// <see cref="ToastLayout"/>, following the window's moves, size and DPI, and the Activity bar (<see cref="Track"/>),
/// which moves when the panel opens or closes while the window stays put. The queue is held while a modal window
/// (a dialog or a message box) has the window disabled. Its clock only runs while a toast is up or waiting.
public sealed class ToastHost : IDisposable
{
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hWnd);

    readonly Form _owner;
    readonly Func<int> _barTop;
    readonly Dictionary<ToastQueue.Item, ToastWindow> _windows = [];
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    readonly long _start = Environment.TickCount64;
    readonly List<Control> _tracked = [];
    Control? _bar;

    public ToastQueue Queue { get; } = new();

    /// <param name="barTop">the top of the Activity bar on the screen (the toasts sit 2S above it)</param>
    public ToastHost(Form owner, Func<int> barTop)
    {
        _owner = owner;
        _barTop = barTop;
        Queue.Changed += Sync;
        _timer.Tick += (_, _) => Tick();
        owner.Move += (_, _) => Place();
        owner.Resize += (_, _) => Place();
        owner.DpiChanged += (_, _) => { foreach (var w in _windows.Values) w.Font = _owner.Font; Place(); };
        owner.HandleCreated += (_, _) => Sync();
        owner.Shown += (_, _) => Sync();   // toasts raised while the window was being built
        owner.FormClosed += (_, _) => Dispose();
    }

    public long Now => Environment.TickCount64 - _start;

    public ToastQueue.Item? Add(Tone tone, string text, IReadOnlyList<ToastAction> actions)
    {
        Queue.Hold(Modal, Now);   // a modal opened since the last tick (or none is ticking): the new toast waits for it
        return Queue.Add(tone, text, actions, Now);
    }

    bool Modal => !_owner.IsDisposed && _owner.IsHandleCreated && !IsWindowEnabled(_owner.Handle);

    /// The toast windows, oldest first (tests).
    public IReadOnlyList<ToastWindow> Windows => [.. Queue.Visible.Where(_windows.ContainsKey).Select(i => _windows[i])];

    /// Follows <paramref name="bar"/> (the Activity bar): the toasts are placed again when it, or anything it sits
    /// in, moves or changes size, as when the Activity panel opens and the bar goes up while the window stays.
    public void Track(Control bar)
    {
        _bar = bar;
        Hook();
    }

    void Hook()
    {
        foreach (var c in _tracked) { c.LocationChanged -= OnBarMoved; c.SizeChanged -= OnBarMoved; c.VisibleChanged -= OnBarMoved; c.ParentChanged -= OnBarParent; }
        _tracked.Clear();
        for (Control? c = _bar; c != null && c != _owner; c = c.Parent)
        {
            c.LocationChanged += OnBarMoved; c.SizeChanged += OnBarMoved; c.VisibleChanged += OnBarMoved; c.ParentChanged += OnBarParent;
            _tracked.Add(c);
        }
    }

    void OnBarMoved(object? sender, EventArgs e) => Place();
    void OnBarParent(object? sender, EventArgs e) { Hook(); Place(); }

    /// Places the toasts again (after a layout change the host can't see).
    public void Replace() => Place();

    /// One step of the clock: hover, the modal hold and the toasts' lives (the timer calls it).
    public void Tick()
    {
        if (_owner.IsDisposed) return;
        Queue.Hold(Modal, Now);
        var mouse = Cursor.Position;
        foreach (var (item, w) in _windows) if (w.Visible) Queue.Hover(item, w.Bounds.Contains(mouse), Now);
        Queue.Tick(Now);
    }

    void Sync()
    {
        if (_owner.IsDisposed || !_owner.IsHandleCreated) return;
        foreach (var (item, w) in _windows.Where(kv => !Queue.Visible.Contains(kv.Key)).ToList())
        {
            _windows.Remove(item);
            w.Close();
            w.Dispose();
        }
        foreach (var item in Queue.Visible)
        {
            if (_windows.ContainsKey(item)) continue;
            var w = new ToastWindow { Font = _owner.Font };
            w.SetToast(item);
            w.Clicked += a => { if (a == null) Queue.Close(item, Now); else Queue.Run(item, a, Now); };
            _windows[item] = w;
        }
        // the clock runs only while there is something to age, hover over or hold
        bool busy = Queue.Visible.Count + Queue.Waiting.Count > 0;
        if (busy != _timer.Enabled) _timer.Enabled = busy;
        Place();
    }

    void Place()
    {
        if (_owner.IsDisposed || !_owner.IsHandleCreated || _windows.Count == 0) return;
        var shown = Queue.Visible.Where(_windows.ContainsKey).Select(i => _windows[i]).ToList();
        var client = _owner.RectangleToScreen(_owner.ClientRectangle);
        var rects = ToastLayout.Stack(client, _barTop(), shown.Select(w => w.Size).ToList(), Metrics.S(_owner));
        bool canShow = _owner.Visible && _owner.WindowState != FormWindowState.Minimized;
        for (int i = 0; i < shown.Count; i++)
        {
            if (shown[i].Bounds != rects[i]) shown[i].Bounds = rects[i];
            if (canShow && !shown[i].Visible) shown[i].Show(_owner);   // owned: stays above the window, never activated
        }
    }

    public void Dispose()
    {
        _bar = null;
        Hook();
        _timer.Stop();
        _timer.Dispose();
        foreach (var w in _windows.Values) { w.Close(); w.Dispose(); }
        _windows.Clear();
    }
}
