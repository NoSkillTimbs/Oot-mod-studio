namespace OotModStudio.Gui.Shell2;

// OWNER: A
/// The one spacing rule (UI-PROTOTYPE-SPEC.md section 0, Sizes): L is a line of text, S half of it.
/// Gaps are 1S inside a group and 2S between groups; padding 2S; buttons and pills 1.75L; rows lines × L + 2S;
/// pens Px(c, px96). New controls size themselves only in OnLayout, OnFontChanged and OnDpiChangedAfterParent (and
/// after ScaleControl), so AutoScale's one pass can't scale them a second time.
public static class Metrics
{
    /// A line of text in the control's font: TextRenderer's height of "Ag" (about 17 px at 100%, 26 px at 150%).
    /// Fonts are in points, so on a 150% screen the same font measures 1.5 times as tall.
    public static int L(Control c) => L(c.Font);

    /// A line of text in this font, on the screen it is measured on.
    public static int L(Font font) => TextRenderer.MeasureText("Ag", font).Height;

    /// Half a line, at least 4 px.
    public static int S(Control c) => HalfOf(L(c));

    /// Half a line of this font, at least 4 px.
    public static int S(Font font) => HalfOf(L(font));

    static int HalfOf(int l) => Math.Max(4, (int)Math.Round(l / 2f));

    /// A length given at 96 dpi, at the control's DPI (pens, rims).
    public static int Px(Control c, float px96) => Math.Max(1, (int)Math.Round(px96 * c.DeviceDpi / 96f));

    /// <paramref name="lines"/> lines of the control's font, rounded (2.1L for the context bar, 1.75L for a pill).
    public static int Lines(Control c, double lines) => (int)Math.Round(lines * L(c));

    /// How many times 96 dpi the control's font is drawn at, in steps of a quarter (small and large fonts alike).
    static float Scale(Control c) => Math.Max(1f, MathF.Round(4 * L(c) / 17f) / 4);

    /// The one button height: 30 px at 96 dpi.
    public static int ButtonH(Control c) => (int)Math.Round(30 * Scale(c));

    /// The least height of anything to click: 28 px at 96 dpi.
    public static int ClickH(Control c) => (int)Math.Round(28 * Scale(c));

    /// The least width of a button (75 px at 96 dpi), and of a primary or footer button (96).
    public static int ButtonW(Control c) => (int)Math.Round(75 * Scale(c));
    public static int MainButtonW(Control c) => (int)Math.Round(96 * Scale(c));

    /// L and S for a font at a given DPI, for tests (no control or screen of that DPI needed): the font is measured
    /// as it would be on such a screen.
    public static (int L, int S) For(Font font, int dpi)
    {
        float screen;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) screen = g.DpiY;
        int l;
        if (Math.Abs(dpi - screen) < 0.5f) l = L(font);
        else
        {
            using var scaled = new Font(font.FontFamily, font.Size * dpi / screen, font.Style, font.Unit);
            l = L(scaled);
        }
        return (l, HalfOf(l));
    }
}
