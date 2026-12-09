using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// The window notices when library.json is changed outside it (the command line, a text editor, another tool: review
/// D6): the Mods tab is read and shown again with a quiet note, after any drag or rename under way. The rule itself
/// is <see cref="LibraryListRefresh"/>; a change of the window's own that no longer applied when it was saved
/// (<see cref="ModLibrary.ListNote"/>) is said in a toast; an unreadable list is asked about once
/// (<see cref="LibraryListProblem"/>). Started from <see cref="RefreshMods"/>, so it follows the library in use.
public sealed partial class MainForm
{
    LibraryListWatcher? _listWatch;
    LibraryListRefresh? _listRefresh;
    ModLibrary? _listLib;
    System.Windows.Forms.Timer? _listRetry;
    Action<ModLibrary, string>? _listNote;
    string? _listProblemAsked;
    bool _listWatchHooked;

    /// Watches <paramref name="lib"/>'s list (again when the library in use changed). Cheap when it already does.
    void WatchLibraryList(ModLibrary lib)
    {
        _listLib = lib;
        if (!_listWatchHooked) { _listWatchHooked = true; Disposed += (_, _) => StopWatchingLibraryList(); }
        if (_listWatch is { } w && string.Equals(w.Root, lib.Root, StringComparison.OrdinalIgnoreCase)) { AskAboutListProblem(lib); return; }
        _listWatch?.Dispose();
        _listRefresh ??= new LibraryListRefresh(
            changedOnDisk: () => _listLib?.ChangedOnDisk ?? false,
            busy: () => Control.MouseButtons != MouseButtons.None || Application.OpenForms.Cast<Form>().Any(f => f.Modal),   // a drag, or a rename (or any question) on screen
            refresh: () => { RefreshMods(); RefreshInstallState(); },
            say: text => Toast(Tone.Info, text));
        if (_listNote == null)
        {
            _listNote = (l, note) =>
            {
                if (_listLib is not { } mine || !string.Equals(l.Root, mine.Root, StringComparison.OrdinalIgnoreCase)) return;
                OnWindowThread(() => Toast(Tone.Warn, note));
            };
            ModLibrary.ListNote += _listNote;
        }
        try { _listWatch = new LibraryListWatcher(lib.Root, () => OnWindowThread(NudgeLibraryList)); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { _listWatch = null; Log("The mod list isn't watched for outside changes: " + e.Message); }
        AskAboutListProblem(lib);
    }

    void NudgeLibraryList()
    {
        if (IsDisposed || _listRefresh is not { } r) return;
        if (r.Nudge() == LibraryListRefresh.Outcome.Waiting)
        {
            _listRetry ??= new System.Windows.Forms.Timer { Interval = 700 };
            _listRetry.Tick -= RetryLibraryList;
            _listRetry.Tick += RetryLibraryList;
            _listRetry.Start();
        }
        else _listRetry?.Stop();
    }

    void RetryLibraryList(object? sender, EventArgs e) => NudgeLibraryList();

    /// The list couldn't be read: asked once per problem, after the current work on screen.
    void AskAboutListProblem(ModLibrary lib)
    {
        if (lib.ListProblem is not { } problem || problem == _listProblemAsked) return;
        _listProblemAsked = problem;
        OnWindowThread(() =>
        {
            if (IsDisposed) return;
            if (LibraryListProblem.Settle(lib, (text, verbs) => Confirm.Ask(this, LibraryListProblem.Title, text, withCancel: false, verbs)) is { } said)
            {
                Toast(said.Tone, said.Text);
                if (lib.ListProblem == null) { _listProblemAsked = null; RefreshMods(); }
            }
        });
    }

    void OnWindowThread(Action act)
    {
        try { if (!IsDisposed && IsHandleCreated) BeginInvoke(act); }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { }   // the window is closing
    }

    void StopWatchingLibraryList()
    {
        _listWatch?.Dispose();
        _listWatch = null;
        _listRetry?.Dispose();
        _listRetry = null;
        if (_listNote != null) { ModLibrary.ListNote -= _listNote; _listNote = null; }
    }
}
