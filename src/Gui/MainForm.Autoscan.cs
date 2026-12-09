using OotModStudio.Games;
using OotModStudio.Gui.Modes;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// The startup look for every emulator, PC port and recomp the studio can install into (Mods.TargetAutoscan, the one
/// target scanner): at every launch, once the window is idle after startup (as the install check), in the background
/// below the window's priority. What it finds is added to the settings switched off, with one toast saying what;
/// Settings › Mods' "Look for emulators and PC ports again" runs it with the drive walk and brings back targets
/// removed before. The window shares that one look (RecompTargets.ScanAsync / Cached read it).
public sealed partial class MainForm
{
    /// Tests let the window's look run (with TargetAutoscan's test folders set). Under tests it never runs
    /// otherwise: nothing real is scanned or added.
    internal static bool AutoscanForTests;

    static bool AutoscanAllowed => !StudioConfig.RunningUnderTests || AutoscanForTests;

    Task? _targetLook;
    bool _targetLookAsked;

    /// Startup: the look starts on the window's next idle moment (once per window).
    void StartTargetLookWhenIdle()
    {
        if (_targetLookAsked || !AutoscanAllowed) return;
        _targetLookAsked = true;
        WhenIdle(() => { if (!IsDisposed && !Life.IsCancellationRequested) _ = LookForTargets(lookAgain: false); });
    }

    /// Runs <paramref name="act"/> once, on the UI thread's next idle moment (Application.Idle).
    internal static void WhenIdle(Action act)
    {
        void Once(object? s, EventArgs e)
        {
            Application.Idle -= Once;
            act();
        }
        Application.Idle += Once;
    }

    /// Looks, adds what is new (switched off), saves through the normal paths, and says what was added.
    /// <paramref name="lookAgain"/>: walk the drives now and bring back targets removed before ("Look again").
    internal async Task LookForTargets(bool lookAgain)
    {
        if (!AutoscanAllowed) return;
        if (_targetLook is { IsCompleted: false } running)
        {
            if (!lookAgain) return;   // the startup look is running already
            try { await running; } catch { }
        }
        var look = LookOnce(lookAgain);
        _targetLook = look;
        await look;
    }

    /// What a look did: what it found and what it added, or why it couldn't look.
    internal sealed record Looked(TargetAutoscan.Result? Found, TargetAutoscan.Added? Added, Exception? Error);

    /// The look and its adding, with every failure caught (SCAN-B1: only IO errors were, so anything else ended in a
    /// quiet report and "Look again" just stopped). Never throws, except when out of memory.
    internal static async Task<Looked> LookSafely(bool lookAgain, StudioConfig cfg, ModesConfig? modes)
    {
        try
        {
            var found = await TargetAutoscan.ScanInBackground(lookAgain);
            return new Looked(found, TargetAutoscan.Apply(found, cfg, modes, lookAgain), null);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new Looked(null, null, e is AggregateException { InnerException: { } inner } ? inner : e); }
    }

    /// The log line and "Look again"'s toast when the look failed.
    internal static string LookFailedMessage(Exception e) => $"Couldn't look for emulators and PC ports: {e.Message}";

    async Task LookOnce(bool lookAgain)
    {
        int dismissedBefore = _cfg.DismissedTargets.Count;
        var looked = await LookSafely(lookAgain, _cfg, _modesCfg);
        if (IsDisposed || Life.IsCancellationRequested) return;
        if (looked.Error is { } error || looked.Found is not { } found || looked.Added is not { } added)
        {
            string why = LookFailedMessage(looked.Error ?? new InvalidOperationException("no result"));
            Log(why + (looked.Error is { } e ? $" ({e.GetType().Name})" : ""), Tone.Warn);
            if (lookAgain) Toast(Tone.Warn, why);
            return;
        }
        Log($"Looked for emulators and recomps ({(lookAgain ? "Look again" : "startup")}): {found.Timing}. " +
            $"Found {found.Switch.Count} Switch install folder(s) and {found.Modes.Count} for the other games; {added.Switch.Count + added.Modes.Count} new.", Tone.Info);
        // a walk its time budget cut (SCAN-N1): said, with what happens next; "Look again" says it in a toast too,
        // since the user is waiting for that look and it didn't get everywhere
        if (WalkStoppedLine(found) is { } stopped)
        {
            Log(stopped, Tone.Info);
            if (lookAgain) Toast(Tone.Info, stopped);
        }
        foreach (var t in added.Moved)
            Log($"{t.Name} (switched off) follows its newer build: {t.Path}", Tone.Info);
        foreach (var t in added.Pruned)
            Log($"{t.Name} ({t.Mode}) was taken out of that game's install targets: its install isn't at {t.Folder} any more.", Tone.Info);
        try
        {
            if (added.Switch.Count > 0 || added.Moved.Count > 0 || _cfg.DismissedTargets.Count != dismissedBefore) _cfg.Save();
            if ((added.Modes.Count > 0 || added.Pruned.Count > 0) && _modesCfg != null) _modesCfg.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("Couldn't save the install targets found: " + e.Message, Tone.Warn); }
        _detectStale = true;
        RefreshTargets();
        RefreshModeTargets();   // the other games' kept install folders (their Settings card)
        RefreshReadiness();
        PushInstallStatus();
        if (AutoscanMessage(added, _game) is { } say)
        {
            ToastAction[] show = [new ToastAction("Show", () => ShowAutoscanFinds(added))];
            Toast(Tone.Info, say, show);
        }
    }

    /// What is said when the drive walk ran out of time (null when it reached the end, or there was none): "The drive
    /// walk stopped after 8 s: 1,204 folders not looked at. It goes on from there the next time the studio opens, or
    /// when you look again ("Look for emulators and PC ports again (walks the drives)")."
    internal static string? WalkStoppedLine(TargetAutoscan.Result found) =>
        found.WalkStopped is { Length: > 0 } s
            ? $"{char.ToUpperInvariant(s[0])}{s[1..]}. It goes on from there the next time the studio opens, or when you look again (\"{LookAgainText}\")."
            : null;

    /// The toast's [Show] (SCAN-UI1): the card that lists what was added. The chosen game's own card when the look
    /// added something for it (ShowTargetsCardForCurrentGame); else Settings › Mods for a Switch find (the game button
    /// goes to the Switch game: that card is the Switch game's), else the card of the game it was added for.
    internal void ShowAutoscanFinds(TargetAutoscan.Added added)
    {
        bool forThisGame = _game == GameModes.SwitchOot ? added.Switch.Count > 0 : added.Modes.Any(m => m.Mode.Equals(_game.Id, StringComparison.OrdinalIgnoreCase));
        if (forThisGame) ShowTargetsCardForCurrentGame();
        else if (added.Switch.Count > 0) ShowSettingsCard(TargetsCardTitle(GameModes.SwitchOot));
        else if (added.Modes.Select(m => GameModes.Get(m.Mode)).FirstOrDefault(g => g != null) is { } other) ShowGameSettings(other);
        else ShowTargetsCardForCurrentGame();
    }

    /// The Settings card that lists the install targets of <paramref name="game"/>: "Mods" for the Switch game, that
    /// game's own card ("Ocarina of Time (N64) settings") for the others.
    internal static string TargetsCardTitle(GameMode game) =>
        game == GameModes.SwitchOot ? "Mods" : $"{ModesPanel.ShortTitle(game)} settings";

    /// Opens Settings at the card that lists the chosen game's install targets (for the autoscan toast's [Show] and the
    /// like: Settings › Mods isn't there when another game is chosen).
    internal void ShowTargetsCardForCurrentGame()
    {
        ShowTab("Settings");
        ScrollToSettingsCard(TargetsCardTitle(_game));
    }

    /// The toast for what a look added, or null when it added nothing: "Found Longshot v3.0.0 and Ryujinx: added to
    /// Settings › Mods (switched off). Switch on the ones you want mods installed into." Worded for the game chosen
    /// (<paramref name="chosen"/>; null: the Switch game): Settings › Mods is the Switch game's card, so with another
    /// game chosen a Switch find names the game it was added for, and a find for the chosen game names its own card
    /// (SCAN-UI1).
    internal static string? AutoscanMessage(TargetAutoscan.Added added, GameMode? chosen = null)
    {
        chosen ??= GameModes.SwitchOot;
        var parts = new List<string>();
        if (added.Switch.Count > 0)
        {
            var names = added.Switch.Select(t => RecompTargets.VersionOf(t) is { } v ? $"{t.Name} {(v.StartsWith('v') ? v : "v" + v)}" : t.Name).ToList();
            parts.Add(chosen == GameModes.SwitchOot
                ? $"Found {Join(names)}: added to Settings › {TargetsCardTitle(GameModes.SwitchOot)} (switched off)."
                : $"Found {Join(names)}: added to {ModesPanel.ShortTitle(GameModes.SwitchOot)}'s install targets, switched off.");
        }
        if (added.Modes.Count > 0)
        {
            // one name per program, with the games it was added for ("Azahar for Ocarina of Time 3D (3DS) and Majora's Mask 3D (3DS)")
            var names = added.Modes.GroupBy(m => m.Program, StringComparer.OrdinalIgnoreCase)
                .Select(g => $"{g.Key} for {Join(g.Select(m => m.Mode).Distinct(StringComparer.OrdinalIgnoreCase).Select(id => GameModes.Get(id) is { } gm ? ModesPanel.ShortTitle(gm) : id).ToList())}")
                .ToList();
            var games = added.Modes.Select(m => m.Mode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string where = games.Count == 1 && games[0].Equals(chosen.Id, StringComparison.OrdinalIgnoreCase) ? $"Settings › {TargetsCardTitle(chosen)}"
                : $"{(names.Count == 1 && games.Count == 1 ? "that game's" : "those games'")} install targets";
            parts.Add($"{(added.Switch.Count > 0 ? "Also found" : "Found")} {Join(names)}: added to {where} (switched off).");
        }
        if (parts.Count == 0) return null;
        parts.Add("Switch on the ones you want mods installed into.");
        return string.Join(" ", parts);

        static string Join(List<string> n) => n.Count == 1 ? n[0] : string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1];
    }
}
