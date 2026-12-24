using OotModStudio.Gui.Shell2;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// Settings › App: "Create desktop shortcut" (Workspace/DesktopShortcut.cs writes the .lnk).
public partial class MainForm
{
    /// Tests point this at a temp folder: they never write to the real desktop.
    internal static string? DesktopForTests;
    static string DesktopFolder => DesktopForTests ?? DesktopShortcut.Desktop;

    readonly Label _shortcutStatus = new() { Dock = DockStyle.Top, Height = 22, Tag = "muted", UseMnemonic = false };
    Button? _shortcutButton;

    /// The App card: where this copy runs from, and its desktop shortcut.
    Control BuildAppCard()
    {
        var card = Card("App", $"This copy: {Path.GetDirectoryName(DesktopShortcut.ThisExe)}");
        _shortcutButton = Btn("Create desktop shortcut", (_, _) => CreateDesktopShortcut());
        Stack(card.Body,
            Heading("Desktop shortcut"),
            Muted($"Puts \"{DesktopShortcut.Name}\" on your desktop, opening this copy, and offers to remove shortcuts to older builds. Again replaces it.", 22),
            _shortcutStatus,
            Row(_shortcutButton),
            Heading("Closing the window"),
            TraySwitchRow(),
            GuideSettingRow(),
            Heading("Temporary files"),
            TempFilesRow());
        // read when the Settings page is first shown (its controls get their windows then), not while the window is
        // built: reading the shortcut's target goes through the Windows shell (perf item 5)
        _shortcutStatus.Text = "…";
        void FirstShown(object? s, EventArgs e) { _shortcutStatus.HandleCreated -= FirstShown; RefreshShortcutStatus(); }
        _shortcutStatus.HandleCreated += FirstShown;
        return card;
    }

    /// The status line and button text: none yet, this copy's, or one left pointing at another copy.
    internal void RefreshShortcutStatus()
    {
        var (status, anyThere) = ShortcutStatusLine(DesktopShortcut.ThisExe, DesktopFolder, new WindowsShortcutShell());
        // the lines the text needs at the card's width (a long path wraps), as the "why" lines do
        _shortcutStatus.SizeChanged -= FitShortcutStatus; _shortcutStatus.SizeChanged += FitShortcutStatus;
        _shortcutStatus.Text = status;
        FitShortcutStatus(null, EventArgs.Empty);
        if (_shortcutButton != null)
            _shortcutButton.Text = anyThere ? "Update desktop shortcut" : "Create desktop shortcut";
    }

    /// The status line for the desktop: a shortcut opening this copy under any name (found by what it opens, as
    /// NewBuildShortcut finds the older builds' ones), else "OoT Mod Studio" opening another copy, else none.
    /// <c>AnyThere</c>: the button says "Update".
    internal static (string Text, bool AnyThere) ShortcutStatusLine(string exe, string desktop, IShortcutShell shell)
    {
        static bool Same(string a, string b) { try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; } }
        var links = shell.LinksIn(desktop);
        string? mine = links.FirstOrDefault(l => shell.TargetOf(l) is { } t && Same(t, exe));
        var older = NewBuildShortcut.FindOlder(desktop, exe, shell).Where(o => !o.SameName).ToList();   // the app's own name is said apart
        string names = string.Join(", ", older.Select(o => $"\"{o.Name}\""));
        string olderLine = older.Count switch
        {
            0 => "",
            1 => $" Another shortcut, {names}, opens an older build; the button offers to remove it.",
            _ => $" {older.Count} other shortcuts open older builds ({names}); the button offers to remove them.",
        };
        if (mine != null)
        {
            string name = Path.GetFileNameWithoutExtension(mine);
            return ((name.Equals(DesktopShortcut.Name, StringComparison.OrdinalIgnoreCase) ? "✓ On your desktop, opening this copy." : $"✓ On your desktop as \"{name}\", opening this copy.") + olderLine, true);
        }
        string own = DesktopShortcut.PathIn(desktop);
        if (links.Any(l => Same(l, own)))
            return ($"The one on your desktop opens another copy ({shell.TargetOf(own) ?? "unreadable"}). Update it to open this one." + olderLine, true);
        return ("Not on your desktop yet." + olderLine, false);
    }

    /// Tests: the answer to the shortcut question (null with <see cref="DesktopForTests"/> set: "Create shortcut",
    /// every older one ticked). No question window is shown in a test run.
    internal static Func<ShortcutQuestion, ShortcutAnswer?>? ShortcutAskForTests;

    void FitShortcutStatus(object? sender, EventArgs e)
    {
        var l = _shortcutStatus;
        if (l.Width < 40) return;
        int h = Math.Max(22, TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, 0), TextFormatFlags.WordBreak).Height + 4);
        if (l.Height != h) l.Height = h;
    }

    /// The button: the new-build question on demand (FirstRunShortcut.Offer: create the shortcut, and remove the
    /// ticked shortcuts to older builds), then the status line again.
    internal void CreateDesktopShortcut()
    {
        if (DesktopForTests == null && ShortcutAskForTests == null) FirstRunShortcut.Offer(this, _cfg, onlyCopy: true, onDemand: true);
        else
        {
            // tests: the same decision on their temp desktop, answered without a window
            var build = FirstRunShortcut.Current(onlyCopy: true) with { Desktop = DesktopFolder, UnderTests = DesktopForTests == null && StudioConfig.RunningUnderTests };
            var ask = ShortcutAskForTests ?? (q => new ShortcutAnswer(true, q.Older.Select(o => o.Link).ToList()));
            var o = NewBuildShortcut.Offer(_cfg, build, new WindowsShortcutShell(), ask, onDemand: true);
            if (o.Created != null) Toast(o.Problems.Count == 0 ? Tone.Good : Tone.Warn, $"\"{Path.GetFileNameWithoutExtension(o.Created)}\" is on your desktop, opening this build.");
            foreach (var p in o.Problems) Toast(Tone.Bad, p);
        }
        RefreshShortcutStatus();
    }
}
