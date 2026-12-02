using OotModStudio.Gui.Shell2;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// The window for <see cref="NewBuildShortcut"/>: the question, a ticked line per older build's shortcut, and
/// "Create shortcut" / "Not now". A <see cref="FooterDialog"/> like <see cref="Confirm"/> (Confirm.Ask has no tick
/// boxes), so it takes the theme's colours (Hyrule or Dark) as every other question does. Program starts
/// <see cref="Offer"/> once the main window is on screen; the outcome is said in a toast, never thrown.
internal static class FirstRunShortcut
{
    /// This build, as the running app sees it.
    internal static ThisBuild Current(bool onlyCopy) => new(
        DesktopShortcut.ThisExe,
        typeof(FirstRunShortcut).Assembly.GetName().Version?.ToString(3) ?? "?",
        DesktopShortcut.Desktop,
        onlyCopy,
        StudioConfig.RunningUnderTests);

    /// Asks (when this build hasn't been asked; always when <paramref name="onDemand"/>) over <paramref name="owner"/>,
    /// and toasts what happened. Never throws.
    internal static void Offer(MainForm owner, StudioConfig cfg, bool onlyCopy, bool onDemand = false)
    {
        ShortcutOutcome outcome;
        try { outcome = NewBuildShortcut.Offer(cfg, Current(onlyCopy), new WindowsShortcutShell(), q => Ask(owner, q), onDemand); }
        catch (Exception ex)
        {
            // the app goes on: this is only a convenience
            try { owner.Toast(Tone.Bad, $"Couldn't look at the desktop shortcuts: {ex.Message}"); } catch { }
            return;
        }
        try { Say(owner, outcome); } catch { }
    }

    static void Say(MainForm owner, ShortcutOutcome o)
    {
        if (o.Created != null)
        {
            string removed = o.Removed.Count == 0 ? "" : $" Removed: {string.Join(", ", o.Removed.Select(n => $"\"{n}\""))} (in the Recycle Bin).";
            owner.Toast(o.Problems.Count == 0 ? Tone.Good : Tone.Warn, $"\"{Path.GetFileNameWithoutExtension(o.Created)}\" is on your desktop, opening this build.{removed}");
        }
        foreach (var p in o.Problems) owner.Toast(Tone.Bad, p);
    }

    /// Shows the question; null for "Not now" or the window closed.
    internal static ShortcutAnswer? Ask(IWin32Window? owner, ShortcutQuestion q)
    {
        using var d = Build(q, out var ticks);
        if (d.ShowDialog(owner) != DialogResult.OK) return null;
        return new ShortcutAnswer(true, ticks.Where(t => t.Box.Checked).Select(t => t.Older.Link).ToList());
    }

    /// The question built but not shown (window tests): the text, a ticked box per older shortcut (the one with the
    /// new one's name can't be unticked: writing the new one replaces it), then "Create shortcut" (default) and "Not now".
    internal static FooterDialog Build(ShortcutQuestion q, out List<(CheckBox Box, OlderShortcut Older)> ticks)
    {
        var d = new FooterDialog { Text = q.Title };
        var rows = new List<(Control, double)> { (new Label { Text = q.Text, AutoSize = false, UseMnemonic = false }, 0) };
        ticks = [];
        foreach (var o in q.Older)
        {
            var box = new CheckBox { Text = NewBuildShortcut.Line(o), Checked = true, Enabled = !o.SameName, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.TopLeft, CheckAlign = ContentAlignment.TopLeft };
            ticks.Add((box, o));
            rows.Add((box, 2.4));   // room for a long folder to wrap onto a second line
        }
        d.Stack(44, [.. rows]);
        var create = d.AddButton(NewBuildShortcut.CreateVerb, primary: true);
        create.DialogResult = DialogResult.OK;
        var notNow = d.AddButton(NewBuildShortcut.NotNowVerb);
        notNow.DialogResult = DialogResult.Cancel;
        d.AcceptButton = create;
        d.CancelButton = notNow;
        return d;
    }
}
