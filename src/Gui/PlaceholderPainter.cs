using System.Runtime.CompilerServices;

namespace OotModStudio.Gui;

/// Draws a text box's hint (PlaceholderText) in the theme's muted colour. Windows draws it in the fixed system grey
/// (GrayText, 109,109,109), which all but vanishes on the dark themes' surfaces; this paints over it with
/// <see cref="Theme.Muted"/> whenever the box is empty and not focused (the same times the hint shows), both on screen
/// (WM_PAINT) and in pictures of the window (WM_PRINTCLIENT, used by DrawToBitmap).
/// <see cref="Theme"/> attaches it to every single-line text box it styles; attaching twice does nothing.
public static class PlaceholderPainter
{
    static readonly ConditionalWeakTable<TextBox, Hook> Hooks = new();

    public static void Attach(TextBox tb)
    {
        if (tb.Multiline || Hooks.TryGetValue(tb, out _)) return;
        Hooks.Add(tb, new Hook(tb));
    }

    sealed class Hook : NativeWindow
    {
        const int WM_PAINT = 0x000F, WM_PRINTCLIENT = 0x0318;
        readonly TextBox _box;

        public Hook(TextBox box)
        {
            _box = box;
            if (box.IsHandleCreated) AssignHandle(box.Handle);
            box.HandleCreated += (_, _) => { if (Handle == IntPtr.Zero) AssignHandle(box.Handle); };
            box.HandleDestroyed += (_, _) => ReleaseHandle();
        }

        bool Showing => _box.Text.Length == 0 && !_box.Focused && !string.IsNullOrEmpty(_box.PlaceholderText);

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg is not (WM_PAINT or WM_PRINTCLIENT) || !Showing) return;
            try
            {
                using var g = m.Msg == WM_PRINTCLIENT && m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(_box.Handle);
                Draw(g);
            }
            catch { }   // a box going away mid-paint: nothing to draw on
        }

        void Draw(Graphics g)
        {
            var r = _box.ClientRectangle;
            using (var back = new SolidBrush(_box.BackColor)) g.FillRectangle(back, r);
            // where the box draws its own first character: one pixel in, at the top
            var text = new Rectangle(r.X + 1, r.Y, r.Width - 2, r.Height);
            var flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (_box.TextAlign == HorizontalAlignment.Center) flags = (flags & ~TextFormatFlags.Left) | TextFormatFlags.HorizontalCenter;
            else if (_box.TextAlign == HorizontalAlignment.Right) flags = (flags & ~TextFormatFlags.Left) | TextFormatFlags.Right;
            TextRenderer.DrawText(g, _box.PlaceholderText, _box.Font, text, Theme.Muted, _box.BackColor, flags);
        }
    }
}
