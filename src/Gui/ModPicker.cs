using OotModStudio.Mods;

namespace OotModStudio.Gui;

// OWNER: C
/// A window whose "Into:" list can be asked for a mod by the panels in it (and the windows it opens).
internal interface IIntoList
{
    /// Opens the Into list (at <paramref name="at"/> when the bar can't be reached from there);
    /// <paramref name="chosen"/> runs with the mod picked or made. False: there is no list to open.
    bool AskInto(Control at, string title, Action<ModTarget> chosen);
}

/// How Schedules, its lines and the animation import window ask "which mod should this go into" when none is chosen
/// yet: the main window's Into list. A panel outside the main window gets a menu under the button that was pressed,
/// listing the library's mods and "Another folder…" last. Closing the menu writes nothing.
public static class ModPicker
{
    /// Shows the menu under <paramref name="anchor"/>; <paramref name="chosen"/> runs with the mod picked.
    public static void Show(Control anchor, Studio studio, string title, Action<ModTarget> chosen, bool otherFolder = true)
    {
        for (var f = anchor.FindForm(); f != null; f = f.Owner)
            if (f is IIntoList into && into.AskInto(anchor, title, chosen)) return;
        List<ModTarget> mods;
        try { mods = ModWrites.Targets(studio); } catch { mods = []; }
        var current = ModWrites.Current(studio);
        bool IsCurrent(ModTarget m) => current != null && m.Root.Equals(current.Root, StringComparison.OrdinalIgnoreCase);
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel(title));
        foreach (var m in mods.OrderByDescending(IsCurrent))
        {
            var item = menu.Items.Add(IsCurrent(m) ? m.Name + "   ✎ working on it" : m.Name, null, (_, _) => chosen(m));
            if (IsCurrent(m)) item.Font = new Font(item.Font, FontStyle.Bold);
        }
        if (mods.Count == 0) menu.Items.Add(new ToolStripLabel("No mods yet: make one on the Mods tab") { Enabled = false });
        if (otherFolder)
        {
            if (mods.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Another folder…", null, (_, _) =>
            {
                using var dlg = new FolderBrowserDialog { Description = "The mod folder to write into (it holds romfs\\)", UseDescriptionForTitle = true };
                if (dlg.ShowDialog(anchor.FindForm()) == DialogResult.OK) chosen(ModWrites.For(studio, dlg.SelectedPath));
            });
        }
        menu.Closed += (_, _) => { if (anchor.IsHandleCreated && !anchor.IsDisposed) anchor.BeginInvoke(menu.Dispose); else menu.Dispose(); };
        menu.Show(anchor, new Point(0, anchor.Height));
    }
}
