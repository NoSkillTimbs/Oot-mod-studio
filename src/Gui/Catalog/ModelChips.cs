using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// The Models tab's filter chips (picture 2, with the user's answers of 2026-11-27, P3/P4).
public enum ModelChip { All, Characters, Creatures, Enemies, Items, Equipment }

/// Which chip a model is under, apart from any window: Creatures are animals only (Cucco, Cow, Fish, horses and
/// their tack); enemies, mini-bosses and bosses are Enemies; sword, shield and sheath are Equipment with what Link
/// wears; bow, slingshot and quiver are Items with the rest of the things Link uses or NPCs hold.
public static class ModelChips
{
    public static readonly ModelChip[] Order = [ModelChip.All, ModelChip.Characters, ModelChip.Creatures, ModelChip.Enemies, ModelChip.Items, ModelChip.Equipment];

    /// The right panel's sub-tabs for a character (Audio left for the Audio tab; Equipment holds the sword / shield /
    /// mask pickers and the Position panel) and for an item.
    public static readonly string[] CharacterTabs = ["Animations", "Swap model", "Equipment"];
    public static readonly string[] ItemTabs = ["Item", "Swap model"];

    public static string Label(ModelChip c) => c.ToString();

    /// A remembered chip's word back to the chip; anything else is All.
    public static ModelChip Parse(string? s) => Enum.TryParse<ModelChip>(s, out var c) && Order.Contains(c) ? c : ModelChip.All;

    static readonly HashSet<string> EquipmentWeapons = new(StringComparer.Ordinal) { "Sword", "Shield", "Sheath" };

    public static ModelChip ChipOf(CatalogEntry e)
    {
        switch (e.Kind)
        {
            case CatalogKind.Equipment: return ModelChip.Equipment;
            case CatalogKind.Weapon: return EquipmentWeapons.Contains(e.Category) ? ModelChip.Equipment : ModelChip.Items;
            case CatalogKind.Item: return ModelChip.Items;
        }
        string cat = e.Category.EndsWith(" (static)", StringComparison.Ordinal) ? e.Category[..^" (static)".Length] : e.Category;
        return cat switch
        {
            "Animal" or "Horse" or "Horse tack" => ModelChip.Creatures,
            "Enemy" or "MiniBoss" or "Boss" => ModelChip.Enemies,
            _ => CatalogRules.IsHorseTack(e) ? ModelChip.Creatures : ModelChip.Characters,
        };
    }

    public static bool Shows(ModelChip chip, CatalogEntry e) => chip == ModelChip.All || ChipOf(e) == chip;

    /// Picked, it opens the item's side of the right panel (Item | Swap model); else the character's.
    public static bool IsItemSide(CatalogEntry e) => e.Kind != CatalogKind.Character;

    /// How many of <paramref name="found"/> each chip holds (All: every one).
    public static Dictionary<ModelChip, int> Counts(IEnumerable<CatalogEntry> found)
    {
        var n = Order.ToDictionary(c => c, _ => 0);
        foreach (var e in found) { n[ModelChip.All]++; n[ChipOf(e)]++; }
        return n;
    }

    /// The kind words of the list's gold lines under All, in the chips' order.
    public static int Rank(ModelChip c) => Array.IndexOf(Order, c);
}

/// The chips: two lines (All · Characters · Creatures / Enemies · Items · Equipment), scaled to fit the panel and
/// centred (P7). The chosen one has a gold border and words with a ✓, like the picked sub-tab. While a search runs,
/// each shows how many it found and dims at none. Tab reaches it; Left/Right/Home/End or Space pick.
public sealed class ChipBar : Control
{
    ModelChip _selected = ModelChip.All;
    Dictionary<ModelChip, int>? _counts;
    int _hover = -1;

    public event Action<ModelChip>? SelectedChanged;

    public ChipBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint
                 | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        TabStop = true;
        AccessibleName = "Show";
        AccessibleRole = AccessibleRole.PageTabList;
        Theme.Changed += Invalidate;
    }

    public ModelChip Selected
    {
        get => _selected;
        set
        {
            if (value == _selected) return;
            _selected = value;
            AccessibleDescription = Label(value);
            Invalidate();
            SelectedChanged?.Invoke(value);
        }
    }

    /// True while counts are shown (a search is in the box).
    public bool Counting => _counts != null;

    /// The counts a search found (null: no search; the chips say their names only).
    public void SetCounts(Dictionary<ModelChip, int>? counts)
    {
        _counts = counts;
        Invalidate();
    }

    public bool Dim(ModelChip c) => _counts != null && _counts.GetValueOrDefault(c) == 0;

    public string TextOf(ModelChip c) => Label(c);

    string Label(ModelChip c) => ModelChips.Label(c) + (_counts != null ? " " + _counts.GetValueOrDefault(c) : "");

    int Line => Metrics.L(Font);
    int Gap => Math.Max(2, Metrics.Px(this, 4));
    int ChipHeight => (int)Math.Round(Line * 1.6);

    public int PreferredHeight => 2 * ChipHeight + Gap + 2;

    /// Each chip's rectangle: three to a line, each line's chips scaled together to fit the width (never wider than
    /// their words want) and centred.
    internal Rectangle[] ChipRects()
    {
        var order = ModelChips.Order;
        var res = new Rectangle[order.Length];
        int pad = Metrics.Px(this, 10), gap = Gap, h = ChipHeight;
        int width = Math.Max(1, ClientSize.Width - 2);
        for (int row = 0; row < 2; row++)
        {
            var chips = order.Skip(row * 3).Take(3).ToArray();
            var want = chips.Select(c => TextRenderer.MeasureText(Label(c) + (c == _selected ? " ✓" : ""), Font).Width + 2 * pad).ToArray();
            int total = want.Sum() + gap * (chips.Length - 1);
            double scale = total > width ? (width - gap * (chips.Length - 1)) / (double)want.Sum() : 1;
            var w = want.Select(x => Math.Max(1, (int)Math.Floor(x * scale))).ToArray();
            int used = w.Sum() + gap * (chips.Length - 1);
            int x = 1 + (width - used) / 2, y = 1 + row * (h + gap);
            for (int i = 0; i < chips.Length; i++) { res[row * 3 + i] = new Rectangle(x, y, w[i], h); x += w[i] + gap; }
        }
        return res;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = ChipRects();
        for (int i = 0; i < r.Length; i++)
        {
            var c = ModelChips.Order[i];
            bool sel = c == _selected, dim = Dim(c), hov = i == _hover;
            var box = r[i];
            int rad = box.Height / 2;
            using var path = Rounded(box, rad);
            using (var fill = new SolidBrush(sel ? Theme.Mix(Theme.Surface, Theme.GoldSolid, .14f) : hov ? Theme.Mix(Theme.Surface, Theme.Text, .08f) : Theme.Surface)) g.FillPath(fill, path);
            using (var pen = new Pen(sel ? Theme.GoldSolid : Theme.Mix(Theme.Surface, Theme.Text, dim ? .12f : .28f), sel ? Math.Max(1.5f, Metrics.Px(this, 2)) : 1f)) g.DrawPath(pen, path);
            var ink = sel ? Theme.Gold : dim ? Theme.Mix(Theme.Surface, Theme.Muted, .55f) : Theme.Text;
            TextRenderer.DrawText(g, Label(c) + (sel ? " ✓" : ""), Font, box, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (sel && Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(box, -3, -3));
        }
    }

    static System.Drawing.Drawing2D.GraphicsPath Rounded(Rectangle r, int rad)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        int d = Math.Max(1, Math.Min(2 * rad, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    int HitTest(Point pt) => Array.FindIndex(ChipRects(), r => r.Contains(pt));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Focused) Focus();
        if (e.Button == MouseButtons.Left && HitTest(e.Location) is int i and >= 0) Selected = ModelChips.Order[i];
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = HitTest(e.Location); if (i != _hover) { _hover = i; Invalidate(); } Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Height = PreferredHeight; Invalidate(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Height = PreferredHeight; }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Press(e.KeyCode)) e.Handled = true;
    }

    /// A key as the chips take it (tests and OnKeyDown): true when it did something.
    public bool Press(Keys key)
    {
        int i = ModelChips.Rank(_selected), n = ModelChips.Order.Length;
        int to = key switch { Keys.Left or Keys.Up => Math.Max(0, i - 1), Keys.Right or Keys.Down => Math.Min(n - 1, i + 1), Keys.Home => 0, Keys.End => n - 1, _ => -1 };
        if (to < 0) return key == Keys.Space;
        Selected = ModelChips.Order[to];
        return true;
    }

    protected override void Dispose(bool disposing) { if (disposing) Theme.Changed -= Invalidate; base.Dispose(disposing); }
}
