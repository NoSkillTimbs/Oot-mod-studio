using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// The mod list (library.json) couldn't be read (review D6, the same pattern as the settings file's
/// <see cref="SettingsProblem"/>): the user is told what happened and where the copy of the damaged file is, and
/// chooses. Nothing is written over the file until they do.
///  * "Start a new list": <see cref="ModLibrary.StartNewList"/>, and the list as shown (every mod, none on) is saved
///    in place of the damaged file (its copy, library.json.unreadable, stays).
///  * "Leave it for now" (or the question closed): nothing is written; the mods are shown with none on, and
///    switching or moving one says the list can't be saved.
/// The decision is here, apart from the window, so it can be tested with a stand-in for the question.
internal static class LibraryListProblem
{
    internal const string StartNewVerb = "Start a new list", LeaveVerb = "Leave it for now";
    internal const string Title = "Your mod list couldn't be read";

    /// What to say afterwards (a toast), or null when the list read and there is nothing to ask.
    internal static (Shell2.Tone Tone, string Text)? Settle(ModLibrary lib, Func<string, string[], string?> ask)
    {
        if (lib.ListProblem is not { } problem) return null;
        if (ask(Question(problem), [StartNewVerb, LeaveVerb]) != StartNewVerb)
            return (Shell2.Tone.Info, "The mod list wasn't changed. Your mods are shown with none switched on until it can be read or you start a new list.");
        if (!lib.StartNewList())
            return (Shell2.Tone.Warn, "library.json is open in another program (often a sync tool such as OneDrive or Dropbox), so it couldn't be copied and wasn't replaced. Close that program, then open the Mods tab again.");
        if (!lib.TrySave(out string? why)) return (Shell2.Tone.Bad, $"The new mod list wasn't saved: {why}");
        return (Shell2.Tone.Good, "A new mod list was started: every mod is listed, none switched on. The damaged list's copy is kept beside it.");
    }

    internal static string Question(string problem) =>
        problem + Environment.NewLine + Environment.NewLine
        + $"{StartNewVerb}: every mod is listed in name order with none switched on, and that list is saved in place of the damaged one. The copy stays where it is."
        + Environment.NewLine + Environment.NewLine
        + $"{LeaveVerb}: nothing is changed, so you can look at the file first.";
}
