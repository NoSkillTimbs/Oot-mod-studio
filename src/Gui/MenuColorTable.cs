namespace OotModStudio.Gui;

/// The colours of the program's pop-up menus, for Windows' professional renderer: the menu on the theme's surface,
/// with its separators in the border colour. One table for every menu; each passes what makes it its own:
///  * <paramref name="border"/>: the menu's outer frame;
///  * <paramref name="itemBorder"/>: the frame of the hovered item;
///  * <paramref name="selected"/>: the hovered item's fill (also used for the top-level item gradient when
///    <paramref name="selectedGradient"/>);
///  * <paramref name="checks"/>: whether a checked item's box is drawn in SurfaceAlt (else Windows' colour);
///  * <paramref name="when"/>: while it returns false the whole table is Windows' own colours (MenuLook: only the
///    Studio design colours its menus through it).
/// Colours are read from the theme each time a menu is drawn, so a theme switch shows at once.
internal sealed class MenuColorTable(Func<Color> border, Func<Color> itemBorder, Func<Color> selected,
    bool selectedGradient = false, bool checks = true, Func<bool>? when = null) : ProfessionalColorTable
{
    bool On => when?.Invoke() ?? true;

    /// The right-click menus of the mods, models, files and dump lists (MainForm.Context).
    public static MenuColorTable ContextMenus() =>
        new(() => Theme.Border, () => Theme.Ornament, () => Theme.SurfaceAlt, selectedGradient: true, checks: false);

    /// The working-mod chip's menu (Shell2.WorkingModChip): framed in the trim colour.
    public static MenuColorTable WorkingModMenu() =>
        new(() => Theme.GoldSolid, () => Theme.Border, () => Theme.SurfaceAlt);

    /// Every other menu, through MenuLook: the theme's colours in the Studio design, Windows' otherwise.
    public static MenuColorTable StudioLook() =>
        new(() => Theme.Border, () => Theme.Hover, () => Theme.Hover, when: () => Theme.StudioLook);

    public override Color ToolStripDropDownBackground => On ? Theme.Surface : base.ToolStripDropDownBackground;
    public override Color ImageMarginGradientBegin => On ? Theme.Surface : base.ImageMarginGradientBegin;
    public override Color ImageMarginGradientMiddle => On ? Theme.Surface : base.ImageMarginGradientMiddle;
    public override Color ImageMarginGradientEnd => On ? Theme.Surface : base.ImageMarginGradientEnd;
    public override Color MenuBorder => On ? border() : base.MenuBorder;
    public override Color MenuItemBorder => On ? itemBorder() : base.MenuItemBorder;
    public override Color MenuItemSelected => On ? selected() : base.MenuItemSelected;
    public override Color MenuItemSelectedGradientBegin => On && selectedGradient ? selected() : base.MenuItemSelectedGradientBegin;
    public override Color MenuItemSelectedGradientEnd => On && selectedGradient ? selected() : base.MenuItemSelectedGradientEnd;
    public override Color SeparatorDark => On ? Theme.Border : base.SeparatorDark;
    public override Color SeparatorLight => On ? Theme.Surface : base.SeparatorLight;
    public override Color CheckBackground => On && checks ? Theme.SurfaceAlt : base.CheckBackground;
    public override Color CheckSelectedBackground => On && checks ? Theme.SurfaceAlt : base.CheckSelectedBackground;
    public override Color CheckPressedBackground => On && checks ? Theme.SurfaceAlt : base.CheckPressedBackground;
}
