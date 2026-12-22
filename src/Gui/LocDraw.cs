namespace OotModStudio.Gui;

// Everything in the window that paints its own words, and every pop-up, goes through these two: they have the same
// names as the WinForms classes, and code inside OotModStudio.Gui (and below) finds these first, so no call changes.
// Each translates the text (Loc.T) before it is drawn or measured.

internal static class TextRenderer
{
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore, Color back) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore, back);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore, flags);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Point pt, Color fore, Color back, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, pt, fore, back, flags);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, r, fore);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore, Color back) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, r, fore, back);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, r, fore, flags);
    public static void DrawText(IDeviceContext dc, string? text, Font? font, Rectangle r, Color fore, Color back, TextFormatFlags flags) => System.Windows.Forms.TextRenderer.DrawText(dc, Loc.T(text), font, r, fore, back, flags);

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
