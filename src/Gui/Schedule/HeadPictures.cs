using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Schedule;

/// The characters' heads as small round pictures, for the character list and beside spoken lines. They are the header's
/// headshots (<see cref="CharacterPortrait"/>), read in the background as they come into view; one that was never made is
/// made then, one at a time, while the window is in view. Until there is one (or when the character has no model) its
/// first letter stands in its place.
internal sealed class HeadPictures : IDisposable
{
    readonly Studio _studio;
    readonly Control _host;
    readonly Dictionary<string, Image?> _heads = new(StringComparer.Ordinal);        // null: looked for, none
    readonly Dictionary<(string, int), Bitmap> _round = [];
    readonly Stack<string> _wanted = new();
    readonly HashSet<string> _asked = new(StringComparer.Ordinal);
    bool _busy, _disposed;
    int _generation;

    /// Another picture arrived.
    public event Action? Changed;

    public HeadPictures(Studio studio, Control host)
    {
        _studio = studio; _host = host;
        Theme.Changed += Forget;
    }

    /// Another theme: the pictures are looked up again.
    public void Forget()
    {
        _generation++;
        _wanted.Clear(); _asked.Clear();
        foreach (var i in _heads.Values) i?.Dispose();
        foreach (var b in _round.Values) b.Dispose();
        _heads.Clear(); _round.Clear();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Theme.Changed -= Forget;
        Changed = null;
        Forget();
    }

    /// Whether the character's picture is there (tests).
    internal bool Has(string actor) => _heads.GetValueOrDefault(actor) != null;

    /// Nothing is being looked up or made (pictures of the tab, tests).
    internal bool Idle => !_busy && !_later && _wanted.Count == 0;
    bool _later;

    /// Draws the head into a circle; asks for the picture when there is none yet.
    public void Draw(Graphics g, string actor, Rectangle r)
    {
        if (_disposed || r.Width < 4) return;
        if (_asked.Add(actor)) { _wanted.Push(actor); Next(); }
        if (!_round.TryGetValue((actor, r.Width), out var bmp))
        {
            bmp = Compose(_heads.GetValueOrDefault(actor), actor, r.Width);
            _round[(actor, r.Width)] = bmp;
        }
        g.DrawImage(bmp, r);
    }

    static Bitmap Compose(Image? head, string actor, int px)
    {
        var bmp = new Bitmap(px, px);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var circle = new RectangleF(.75f, .75f, px - 1.5f, px - 1.5f);
        if (head != null)
        {
            // the picture's middle (its own ring and corners stay out), laid into the circle as a brush: smooth edges
            using var scaled = new Bitmap(px, px);
            using (var sg = Graphics.FromImage(scaled))
            {
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float cut = head.Width * .12f;
                sg.DrawImage(head, new RectangleF(0, 0, px, px), new RectangleF(cut, cut, head.Width - 2 * cut, head.Height - 2 * cut), GraphicsUnit.Pixel);
            }
            using var brush = new TextureBrush(scaled);
            g.FillEllipse(brush, circle);
        }
        else
        {
            using (var back = new SolidBrush(Theme.Back)) g.FillEllipse(back, circle);
            string name = Gui.CharacterNames.Parse(actor).Name;
            using var font = new Font(Theme.UiFont(8f).FontFamily, px * .46f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(Theme.Gold);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(name.Length > 0 ? name[..1] : "?", font, ink, new RectangleF(0, px * .03f, px, px), middle);
        }
        using var ring = new Pen(Theme.GoldSolid, px > 28 ? 1.5f : 1f);
        g.DrawEllipse(ring, circle);
        return bmp;
    }

    void Next()
    {
        if (_busy || _disposed || _wanted.Count == 0 || !_host.IsHandleCreated) return;
        _busy = true;
        string actor = _wanted.Pop(); // the last asked for is the one in view now
        int gen = _generation;
        bool render = Program.MainThreadId == Environment.CurrentManagedThreadId;
        Task.Run(() => CharacterPortrait.Read(_studio, actor, render, null)).ContinueWith(t =>
        {
            var found = t.IsCompletedSuccessfully ? t.Result : null;
            try { _host.BeginInvoke(() => Arrived(gen, actor, found)); }
            catch (InvalidOperationException) { found?.Image?.Dispose(); }    // the window closed
        }, TaskScheduler.Default);
    }

    void Arrived(int gen, string actor, CharacterPortrait.Found? found)
    {
        if (_disposed || gen != _generation) { found?.Image?.Dispose(); _busy = false; Next(); return; }
        if (found is { Image: null, Model: not null })
        {
            // made only while someone looks, and never under a drag
            if (!_host.Visible || Control.MouseButtons != MouseButtons.None) { _asked.Remove(actor); _busy = false; if (_host.Visible) Later(actor); return; }
            found.Make();
            // (drawing lets waiting messages through: the look may have changed, or the tab closed)
            if (_disposed || gen != _generation) { found.Image?.Dispose(); _busy = false; Next(); return; }
        }
        Image? small = null;
        if (found?.Image is { } full)
        {
            small = new Bitmap(96, 96);
            using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(full, 0, 0, 96, 96); }
            full.Dispose();
        }
        _heads[actor] = small;
        if (small != null)
        {
            foreach (var k in _round.Keys.Where(k => k.Item1 == actor).ToList()) { _round[k].Dispose(); _round.Remove(k); }
            Changed?.Invoke();
        }
        _busy = false;
        // a breath between pictures that had to be made: the window stays quick
        if (found?.Model != null) Later(null); else Next();
    }

    void Later(string? again)
    {
        _later = true;
        var t = new System.Windows.Forms.Timer { Interval = 120 };
        t.Tick += (_, _) => { t.Dispose(); _later = false; if (_disposed) return; if (again != null && _asked.Add(again)) _wanted.Push(again); Next(); };
        t.Start();
    }
}
