using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Schedule;

/// The small gold flag with a 1 in it: this line plays only once in the game.
internal static class OnceFlag
{
    static int Tall(Font font) => Math.Max(14, font.Height);
    public static int WidthOf(Font font) => (int)(Tall(font) * 1.05f);

    /// Draws the flag with its left edge at x, round cy.
    public static void Draw(Graphics g, Font font, float x, float cy)
    {
        float h = Tall(font), w = WidthOf(font), top = cy - h / 2;
        var smooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pole = new Pen(Theme.GoldSolid, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pole, x + 1, top + 1, x + 1, top + h - 1);
        float cloth = h * .74f, y = top + 1;
        using (var fill = new SolidBrush(Theme.GoldSolid))
            g.FillPolygon(fill, [new PointF(x + 1, y), new PointF(x + w, y), new PointF(x + w - w * .2f, y + cloth / 2), new PointF(x + w, y + cloth), new PointF(x + 1, y + cloth)]);
        using (var digit = new Font(font.FontFamily, cloth * .92f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var ink = new SolidBrush(Color.FromArgb(28, 24, 16)))
        using (var middle = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString("1", digit, ink, new RectangleF(x + 1, y, w * .84f, cloth), middle);
        g.SmoothingMode = smooth;
    }
}
