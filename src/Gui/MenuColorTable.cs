namespace OotModStudio.Gui;

/// The colours of the program's pop-up menus for Windows' professional renderer (<see cref="MenuLook"/> draws through it):
/// the menu on the theme's surface, with its separators in the border colour. Read from the theme each time a menu is
/// drawn, so a theme switch shows at once.
internal sealed class MenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Surface;
    public override Color ImageMarginGradientBegin => Theme.Surface;
    public override Color ImageMarginGradientMiddle => Theme.Surface;
    public override Color ImageMarginGradientEnd => Theme.Surface;
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Theme.Hover;
    public override Color MenuItemSelected => Theme.Hover;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Surface;
    public override Color CheckBackground => Theme.SurfaceAlt;
    public override Color CheckSelectedBackground => Theme.SurfaceAlt;
    public override Color CheckPressedBackground => Theme.SurfaceAlt;
}
