namespace OotModStudio.Gui;

// Everything in the window that paints its own words, and every pop-up, goes through these two: they have the same
// names as the WinForms classes, and code inside OotModStudio.Gui (and below) finds these first, so no call changes.
// Each translates the text (Loc.T) before it is drawn or measured.

/// Painted text that is too long for its box wraps when the box has room for more lines, and otherwise gets a slightly
/// smaller font (down to three quarters). Paths keep their ellipsis. Tests listen for what still does not fit.
internal static class PaintFit
{
    public static Action<string, Rectangle, Size>? Overflow;
    static readonly Dictionary<(Font, float), Font> _small = new();
    const TextFormatFlags Cuts = TextFormatFlags.EndEllipsis | TextFormatFlags.PathEllipsis | TextFormatFlags.WordEllipsis;

    static Size Need(string text, Font font, int width, TextFormatFlags flags) =>
        System.Windows.Forms.TextRenderer.MeasureText(text, font, new Size((flags & TextFormatFlags.WordBreak) != 0 ? width : int.MaxValue, int.MaxValue), flags & ~Cuts);

    static bool Fits(Size need, Rectangle r) => need.Width <= r.Width + 2 && need.Height <= r.Height + 4;

    public static void Apply(string text, ref Font? font, Rectangle r, ref TextFormatFlags flags)
    {
        if (font == null || text.Length == 0 || r.Width <= 0 || r.Height <= 0 || text.Contains('\\')) return;
        var need = Need(text, font, r.Width, flags);
        if (Fits(need, r)) return;
        if ((flags & TextFormatFlags.WordBreak) == 0 && text.Contains(' ') || text.Any(c => c >= 0x3000))
        {
            var wrap = (flags | TextFormatFlags.WordBreak) & ~TextFormatFlags.SingleLine;
            var wrapped = Need(text, font, r.Width, wrap);
            if (Fits(wrapped, r)) { flags = wrap; return; }
        }
        for (float k = 0.95f; k >= 0.74f; k -= 0.05f)
        {
            if (!_small.TryGetValue((font, k), out var small)) _small[(font, k)] = small = new Font(font.FontFamily, font.Size * k, font.Style, font.Unit);
            need = Need(text, small, r.Width, flags);
            if (Fits(need, r) || k < 0.79f) { font = small; break; }
        }
        if (!Fits(need, r)) Overflow?.Invoke(text, r, need);
    }
}

internal static class TextRenderer
{
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore, Color back) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore, back);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore, flags);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore, Color back, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore, back, flags);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore) { var t = Loc.T(text); var f = TextFormatFlags.Default; PaintFit.Apply(t, ref font, r, ref f); System.Windows.Forms.TextRenderer.DrawText(dc, t, font, r, fore, f); }
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore, Color back) { var t = Loc.T(text); var f = TextFormatFlags.Default; PaintFit.Apply(t, ref font, r, ref f); System.Windows.Forms.TextRenderer.DrawText(dc, t, font, r, fore, back, f); }
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore, TextFormatFlags flags) { var t = Loc.T(text); PaintFit.Apply(t, ref font, r, ref flags); System.Windows.Forms.TextRenderer.DrawText(dc, t, font, r, fore, flags); }
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore, Color back, TextFormatFlags flags) { var t = Loc.T(text); PaintFit.Apply(t, ref font, r, ref flags); System.Windows.Forms.TextRenderer.DrawText(dc, t, font, r, fore, back, flags); }

    public static Size MeasureText(string? text, Font? font) => System.Windows.Forms.TextRenderer.MeasureText(Loc.T(text), font);
    public static Size MeasureText(string? text, Font? font, Size proposed) => System.Windows.Forms.TextRenderer.MeasureText(Loc.T(text), font, proposed);
    public static Size MeasureText(string? text, Font? font, Size proposed, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.MeasureText(Loc.T(text), font, proposed, flags);
    public static Size MeasureText(IDeviceContext dc, string? text, Font? font) => System.Windows.Forms.TextRenderer.MeasureText(dc, Loc.T(text), font);
    public static Size MeasureText(IDeviceContext dc, string? text, Font? font, Size proposed) => System.Windows.Forms.TextRenderer.MeasureText(dc, Loc.T(text), font, proposed);
    public static Size MeasureText(IDeviceContext dc, string? text, Font? font, Size proposed, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.MeasureText(dc, Loc.T(text), font, proposed, flags);
}

internal static class MessageBox
{
    public static DialogResult Show(string? text) => System.Windows.Forms.MessageBox.Show(Loc.T(text));
    public static DialogResult Show(string? text, string? caption) => System.Windows.Forms.MessageBox.Show(Loc.T(text), Loc.T(caption));
    public static DialogResult Show(string? text, string? caption, MessageBoxButtons buttons) => System.Windows.Forms.MessageBox.Show(Loc.T(text), Loc.T(caption), buttons);
    public static DialogResult Show(string? text, string? caption, MessageBoxButtons buttons, MessageBoxIcon icon) => System.Windows.Forms.MessageBox.Show(Loc.T(text), Loc.T(caption), buttons, icon);
    public static DialogResult Show(IWin32Window? owner, string? text) => System.Windows.Forms.MessageBox.Show(owner, Loc.T(text));
    public static DialogResult Show(IWin32Window? owner, string? text, string? caption) => System.Windows.Forms.MessageBox.Show(owner, Loc.T(text), Loc.T(caption));
    public static DialogResult Show(IWin32Window? owner, string? text, string? caption, MessageBoxButtons buttons) => System.Windows.Forms.MessageBox.Show(owner, Loc.T(text), Loc.T(caption), buttons);
    public static DialogResult Show(IWin32Window? owner, string? text, string? caption, MessageBoxButtons buttons, MessageBoxIcon icon) => System.Windows.Forms.MessageBox.Show(owner, Loc.T(text), Loc.T(caption), buttons, icon);
    public static DialogResult Show(IWin32Window? owner, string? text, string? caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton def) => System.Windows.Forms.MessageBox.Show(owner, Loc.T(text), Loc.T(caption), buttons, icon, def);
    public static DialogResult Show(string? text, string? caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton def) => System.Windows.Forms.MessageBox.Show(Loc.T(text), Loc.T(caption), buttons, icon, def);
}
