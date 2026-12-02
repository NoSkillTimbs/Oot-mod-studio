using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace OotModStudio.Gui;

/// A control's own opaque look (a side panel's sky, surface and carving; the preview frame's glass), drawn once into
/// a picture and copied from it on every paint after that, until what it was drawn from changes (the key: size,
/// place in the window, theme, DPI…). WinForms paints a see-through child (every label, the plain panels over the sky)
/// by running its parent's background and Paint again under it, so without this each label re-drew the whole panel:
/// with it, each one is a copy of its own small piece.
internal sealed class Backdrop : IDisposable
{
    Bitmap? _pic;
    object? _key;

    /// Copies the part of the look that <paramref name="g"/> is painting, drawing the look first with
    /// <paramref name="draw"/> (into a fresh picture of <paramref name="size"/>) if <paramref name="key"/> changed.
    public void Paint(Graphics g, Size size, object key, Action<Graphics> draw)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (_pic == null || _pic.Size != size || !Equals(_key, key))
        {
            _pic?.Dispose();
            _pic = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var pg = Graphics.FromImage(_pic)) draw(pg);
            _key = key;
        }
        Copy(g, _pic, new Rectangle(Point.Empty, size), Point.Empty);
    }

    /// Drops the picture (the next paint draws it again).
    public void Reset() { _pic?.Dispose(); _pic = null; _key = null; }

    public void Dispose() => Reset();

    /// Copies the part of <paramref name="area"/> that <paramref name="g"/> is painting (its clip) from
    /// <paramref name="pic"/>, whose pixel <paramref name="srcAt"/> goes to the area's top left. An opaque picture is
    /// copied without blending; a source reaching outside the picture is drawn as before (GDI+'s own edge handling).
    public static void Copy(Graphics g, Bitmap pic, Rectangle area, Point srcAt)
    {
        var cb = g.ClipBounds;
        var clip = Rectangle.FromLTRB(
            (int)Math.Max(area.Left, Math.Floor(cb.Left)), (int)Math.Max(area.Top, Math.Floor(cb.Top)),
            (int)Math.Min(area.Right, Math.Ceiling(cb.Right)), (int)Math.Min(area.Bottom, Math.Ceiling(cb.Bottom)));
        if (clip.Width <= 0 || clip.Height <= 0) return;
        var src = new Rectangle(srcAt.X + clip.X - area.X, srcAt.Y + clip.Y - area.Y, clip.Width, clip.Height);
        if (src.X < 0 || src.Y < 0 || src.Right > pic.Width || src.Bottom > pic.Height)
        {
            g.DrawImage(pic, area, new Rectangle(srcAt, area.Size), GraphicsUnit.Pixel);
            return;
        }
        // a plain pixel copy: nearest pixel on pixel centres (GDI+'s default filter blends a sub-picture's edge pixels
        // with what is outside it, which a copy without blending would show as a dark line)
        var (cm, im, pm) = (g.CompositingMode, g.InterpolationMode, g.PixelOffsetMode);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(pic, clip, src, GraphicsUnit.Pixel);
        (g.CompositingMode, g.InterpolationMode, g.PixelOffsetMode) = (cm, im, pm);
    }
}
