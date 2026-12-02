using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// The one way a tab asks "which mod should this go into": a menu under the button that was pressed, listing the
/// library's mods with the working mod (the chip's) first and marked, and "Another folder…" last. Closing the menu writes
/// nothing. Used by Schedules, Dialogue and the animation import window, so the same edit never lands in a
/// different mod depending on which button wrote it.
public static class ModPicker
{
    /// Shows the menu under <paramref name="anchor"/>; <paramref name="chosen"/> runs with the mod picked.
    public static void Show(Control anchor, Studio studio, string title, Action<ModTarget> chosen, bool otherFolder = true)
    {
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
