using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// The app's settings file (config.json) couldn't be read at start-up (architecture review B10): the user is told
/// what happened and where the copy of the damaged file is, and chooses. Program asks before the window is built;
/// the decision is here, apart from any window, so it can be tested with a stand-in for the question.
///  * "Start with new settings": <see cref="StudioConfig.StartFresh"/>, so the new settings may be saved over the
///    damaged file (its copy, config.json.unreadable, stays).
///  * "Close and let me look" (or the question closed): the app ends and nothing is written.
///  * StartFresh refused (the file was open in another program, so nothing could be copied from it and it may well
///    be fine): said, with "Try again", which reads the file again; once the lock is gone it reads as it was.
internal static class SettingsProblem
{
    internal const string StartFreshVerb = "Start with new settings", LookVerb = "Close and let me look", TryAgainVerb = "Try again";
    internal const string Title = "Your settings couldn't be read";

    /// The settings to start with, or null to close without writing anything. <paramref name="reload"/> reads the
    /// settings file again (Try again); <paramref name="folder"/> is where it is (said to the user);
    /// <paramref name="ask"/> shows a question with its verbs and returns the verb chosen (null: closed).
    internal static StudioConfig? Settle(StudioConfig cfg, Func<StudioConfig> reload, string folder, Func<string, string[], string?> ask)
    {
        if (cfg.LoadProblem is not { } problem) return cfg;
        if (ask(Question(problem, folder), [StartFreshVerb, LookVerb]) != StartFreshVerb) return null;
        while (!cfg.StartFresh())
        {
            if (ask(LockedQuestion(folder), [TryAgainVerb, LookVerb]) != TryAgainVerb) return null;
            cfg = reload();
            if (cfg.LoadProblem == null) return cfg;   // the lock is gone and it read: the user's own settings
            // still unreadable: the user already chose new settings, so the loop takes them when it now can
        }
        return cfg;
    }

    /// The question on screen (Program passes this as Settle's ask): exactly the verbs given, no Cancel; closing
    /// the window answers the last one ("Close and let me look").
    internal static string? AskOnScreen(string text, string[] verbs) => Shell2.Confirm.Ask(null, Title, text, withCancel: false, verbs);

    /// The dialog <see cref="AskOnScreen"/> shows, built but not shown (tests).
    internal static Shell2.ConfirmDialog BuildQuestion(string text, string[] verbs) => Shell2.Confirm.Build(null, Title, text, withCancel: false, verbs);

    /// The first question: what happened, where the file and its copy are, and what each answer does.
    internal static string Question(string problem, string folder) =>
        problem + Environment.NewLine + Environment.NewLine
        + $"The settings file is in {folder}." + Environment.NewLine + Environment.NewLine
        + $"{StartFreshVerb}: the app opens with default settings (your game dump, mod library and install places will need setting again) and saves them in place of the damaged file. The copy stays where it is."
        + Environment.NewLine + Environment.NewLine
        + $"{LookVerb}: the app closes and nothing is changed, so you can look at the file first.";

    /// The settings file is held open by another program, so new settings can't safely replace it.
    internal static string LockedQuestion(string folder) =>
        "The settings file (config.json) is open in another program, often a sync tool such as OneDrive or Dropbox, so it couldn't be read or copied. "
        + "It may well be fine, so it isn't replaced." + Environment.NewLine + Environment.NewLine
        + $"Close that program (or wait for it to finish), then press {TryAgainVerb}. The file is in {folder}.";
}
