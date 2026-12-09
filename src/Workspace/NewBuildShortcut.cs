namespace OotModStudio.Workspace;

// The first start of a new build (2026-11-26, the owner: "first run of any new test build should ask to create desktop
// shortcut and remove previous version's desktop shortcut"). Asked once per build, whatever the answer; the decision
// is here, apart from any window, with the question passed in (as Gui/SettingsProblem.cs does), so it is tested with
// a fake desktop and a fake shell. The window is Gui/FirstRunShortcut.cs; Program starts it once the window is shown.

/// The desktop as this needs it: the .lnk files in a folder, what each opens, writing the app's shortcut, and
/// sending one to the Recycle Bin. <see cref="WindowsShortcutShell"/> is the real one.
public interface IShortcutShell
{
    /// The .lnk files directly in <paramref name="folder"/> (none when it isn't there).
    IReadOnlyList<string> LinksIn(string folder);
    /// The program a shortcut opens; null when it can't be read.
    string? TargetOf(string lnk);
    /// Writes (or replaces) "OoT Mod Studio.lnk" in <paramref name="folder"/>, opening <paramref name="exe"/>, and
    /// returns its path. IOException with a sentence for the user when it can't.
    string Write(string folder, string exe);
    /// Sends <paramref name="lnk"/> to the Recycle Bin. IOException with a sentence when it can't.
    void Recycle(string lnk);
}

/// The Windows shell: <see cref="DesktopShortcut"/> (IShellLinkW + IPersistFile) writes and reads the .lnk files, the
/// Recycle Bin takes the removed ones.
public sealed class WindowsShortcutShell : IShortcutShell
{
    public IReadOnlyList<string> LinksIn(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.lnk", SearchOption.TopDirectoryOnly) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public string? TargetOf(string lnk) => DesktopShortcut.TargetOf(lnk);

    public string Write(string folder, string exe) => DesktopShortcut.Create(exe, folder);

    public void Recycle(string lnk)
    {
        // a shortcut file only: never a folder, never anything else
        if (!lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(lnk))
            throw new IOException($"\"{Path.GetFileName(lnk)}\" isn't a shortcut, so it was left alone.");
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(lnk, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.Security.SecurityException)
        {
            throw new IOException($"Couldn't remove \"{Path.GetFileNameWithoutExtension(lnk)}\" from the desktop: {ex.Message}", ex);
        }
    }
}

/// The running build: its exe, its version (the assembly's, "1.5.4"), the desktop folder, whether it is the only
/// copy running (it holds the single-instance claim) and whether it runs inside a test run.
public sealed record ThisBuild(string Exe, string Version, string Desktop, bool OnlyCopy, bool UnderTests);

/// A desktop shortcut that opens another build's OotModStudio.exe. <see cref="SameName"/>: it has the name the new
/// one gets ("OoT Mod Studio"), so writing the new one replaces it whatever its tick says.
public sealed record OlderShortcut(string Link, string Target, bool SameName)
{
    public string Name => Path.GetFileNameWithoutExtension(Link);
    public string Folder => Path.GetDirectoryName(Target) ?? "";
}

/// What the question shows: its text and a ticked line per older shortcut.
public sealed record ShortcutQuestion(string Title, string Text, IReadOnlyList<OlderShortcut> Older);
/// The answer: <see cref="Create"/> ("Create shortcut"), and the older shortcuts (their .lnk paths) whose line stayed ticked.
public sealed record ShortcutAnswer(bool Create, IReadOnlyList<string> Remove);
/// Why nothing was asked (None: it was).
public enum ShortcutSkip { None, UnderTests, NotOnlyCopy, BuildOutput, AlreadyAsked, AlreadyThere, InsideArchive }
/// What happened, for a toast: the shortcut made (null: none), the older ones removed, and sentences for what failed.
public sealed record ShortcutOutcome(ShortcutSkip Skipped, bool Asked, string? Created, IReadOnlyList<string> Removed, IReadOnlyList<string> Problems);

public static class NewBuildShortcut
{
    /// The app's exe file name: the assembly's own name (the csproj's AssemblyName, which names the exe), not a
    /// literal (ProfileTests keeps "OotModStudio…" literals to AppPaths).
    public static readonly string AppExe = typeof(NewBuildShortcut).Assembly.GetName().Name + ".exe";
    public const string CreateVerb = "Create shortcut", NotNowVerb = "Not now";
    public const string Title = "New build of OoT Mod Studio";

    /// This build: its folder and its version (a new folder or a new version is a new build).
    public static string Key(string exe, string version) =>
        Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(exe)) ?? exe).TrimEnd('\\', '/').ToLowerInvariant() + "|" + version;

    /// The build's name for the user: what its folder says after "OoT Mod Studio " ("1.5.4 test 3": the exe itself
    /// only knows 1.5.4), else the version.
    public static string Label(string exe, string version)
    {
        string folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(exe)) ?? "") ?? "";
        const string prefix = "OoT Mod Studio ";
        return folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && folder.Length > prefix.Length
            ? folder[prefix.Length..].Trim() : version;
    }

    /// Running from a build's output (a bin\ or obj\ folder on the way to the exe): a developer's run, never asked.
    public static bool InBuildOutput(string exe) =>
        (Path.GetDirectoryName(Path.GetFullPath(exe)) ?? "").Split('\\', '/')
            .Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase) || p.Equals("obj", StringComparison.OrdinalIgnoreCase));

    /// Opened from inside a zip: the archive program runs a copy from a folder of its own under Temp (WinRAR's Rar$…,
    /// 7-Zip's 7zO…, Windows' Temp1_name.zip or …name.zip.xyz) and removes it later.
    public static bool InsideArchive(string exe)
    {
        var parts = (Path.GetDirectoryName(Path.GetFullPath(exe)) ?? "").Split('\\', '/');
        int temp = Array.FindIndex(parts, p => p.Equals("Temp", StringComparison.OrdinalIgnoreCase) || p.Equals("Tmp", StringComparison.OrdinalIgnoreCase));
        return temp >= 0 && parts.Skip(temp + 1).Any(p => p.StartsWith("Rar$", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("7zO", StringComparison.Ordinal) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || p.Contains(".zip.", StringComparison.OrdinalIgnoreCase));
    }

    internal const string ExtractFirst = "This copy was opened from inside a zip, so it can be out of date and disappears later. Extract the zip to a folder and start the app from there.";

    static bool SameFile(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// An app shortcut for another build: its resolved target is an OotModStudio.exe in a folder other than this exe's.
    static bool OpensAnotherBuild(string? target, string exe)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        try
        {
            return Path.GetFileName(target).Equals(AppExe, StringComparison.OrdinalIgnoreCase)
                && !SameFolder(Path.GetDirectoryName(Path.GetFullPath(target)) ?? "", Path.GetDirectoryName(Path.GetFullPath(exe)) ?? "");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// The desktop's shortcuts that open another build of the app, found by what they open (never by their name).
    public static IReadOnlyList<OlderShortcut> FindOlder(string desktop, string exe, IShortcutShell shell)
    {
        string own = DesktopShortcut.PathIn(desktop);
        var found = new List<OlderShortcut>();
        foreach (var lnk in shell.LinksIn(desktop))
            if (shell.TargetOf(lnk) is { } t && OpensAnotherBuild(t, exe))
                found.Add(new OlderShortcut(lnk, t, SameFile(lnk, own)));
        return found;
    }

    /// The question's text.
    public static string Text(ThisBuild b) =>
        $"This is a new build of OoT Mod Studio ({Label(b.Exe, b.Version)}). Put a shortcut to it on the desktop?";

    /// A ticked line under the question, one per older shortcut.
    public static string Line(OlderShortcut o) =>
        $"Remove the shortcut to the older build: {o.Name} → {o.Folder}" + (o.SameName ? " (the new one takes its place)" : "");

    /// Asks once for this build (<paramref name="ask"/> shows the question; null is "Not now" or closed) and does what
    /// was chosen. Never throws for the desktop: what failed is in the outcome's Problems. <paramref name="onDemand"/>
    /// (Settings or the palette): asked whatever was asked before.
    public static ShortcutOutcome Offer(StudioConfig cfg, ThisBuild b, IShortcutShell shell, Func<ShortcutQuestion, ShortcutAnswer?> ask, bool onDemand = false)
    {
        ShortcutOutcome Skip(ShortcutSkip why) => new(why, false, null, [], []);
        if (b.UnderTests) return Skip(ShortcutSkip.UnderTests);
        // a shortcut to it would open an old copy, then nothing
        if (InsideArchive(b.Exe)) return new(ShortcutSkip.InsideArchive, false, null, [], [ExtractFirst]);
        string key = Key(b.Exe, b.Version);
        if (!onDemand)
        {
            if (!b.OnlyCopy) return Skip(ShortcutSkip.NotOnlyCopy);
            if (InBuildOutput(b.Exe)) return Skip(ShortcutSkip.BuildOutput);
            if (cfg.ShortcutAskedBuilds.Contains(key, StringComparer.OrdinalIgnoreCase)) return Skip(ShortcutSkip.AlreadyAsked);
        }
        var problems = new List<string>();
        IReadOnlyList<OlderShortcut> older;
        bool ownThere;
        try
        {
            older = FindOlder(b.Desktop, b.Exe, shell);
            ownThere = shell.LinksIn(b.Desktop).Any(l => shell.TargetOf(l) is { } t && SameFile(t, b.Exe));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            older = []; ownThere = false;
        }
        // the user already put this build on the desktop and nothing older is there: nothing to ask
        if (!onDemand && ownThere && older.Count == 0)
        {
            Remember(cfg, key, problems);
            return new ShortcutOutcome(ShortcutSkip.AlreadyThere, false, null, [], problems);
        }

        var answer = ask(new ShortcutQuestion(Title, Text(b), older));
        Remember(cfg, key, problems);   // never asked again for this build, either way
        if (answer is not { Create: true }) return new ShortcutOutcome(ShortcutSkip.None, true, null, [], problems);

        string? created = null;
        try { created = shell.Write(b.Desktop, b.Exe); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add(ex.Message); }
        var removed = new List<string>();
        // the older ones go only once the new one is there, so the desktop never ends up with none
        if (created != null)
            foreach (var o in older)
            {
                if (o.SameName || !answer.Remove.Contains(o.Link, StringComparer.OrdinalIgnoreCase)) continue;
                // checked again just before: still a .lnk on the desktop, still opening another build of the app
                if (!o.Link.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !SameFolder(Path.GetDirectoryName(o.Link) ?? "", b.Desktop)
                    || !OpensAnotherBuild(shell.TargetOf(o.Link), b.Exe)) continue;
                try { shell.Recycle(o.Link); removed.Add(o.Name); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add(ex.Message.Contains(o.Name) ? ex.Message : $"Couldn't remove \"{o.Name}\": {ex.Message}"); }
            }
        return new ShortcutOutcome(ShortcutSkip.None, true, created, removed, problems);
    }

    static void Remember(StudioConfig cfg, string key, List<string> problems)
    {
        if (!cfg.ShortcutAskedBuilds.Contains(key, StringComparer.OrdinalIgnoreCase)) cfg.ShortcutAskedBuilds.Add(key);
        if (!cfg.TrySave(out var p) && p != null) problems.Add(p);
    }
}
