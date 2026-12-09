using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// Writes into mods from the window (review 3, card 1). Every writer opens a write session
/// (<see cref="ModWrites.Open"/>) and commits or fails it; the session holds the studio's gate, which the install
/// countdown, the install (<c>DeployNow</c>) and the install check (<c>RefreshInstallState</c>) read through
/// <see cref="_writes"/>. When the last session ends, <see cref="WritesEnded"/> runs what was asked for meanwhile.
public sealed partial class MainForm
{
    ModWriteGate? _writeGate;

    /// The studio's write gate: open sessions hold it (installs and the install check wait for all of them).
    ModWriteGate _writes
    {
        get
        {
            if (_writeGate != null) return _writeGate;
            _writeGate = ModWrites.GateFor(_studio);
            _writeGate.Released += WritesEnded;
            // WRITE-B1: the gate makes every write wait for an install that is copying. This thread must not block
            // for it (the window would freeze, and the install's lines are shown here), so it waits its own way
            _writeGate.NeverBlock(_uiThread, WaitForInstallHere);
            _writeGate.HeldByInstall += WriteHeldByInstall;
            Disposed += (_, _) => { var g = _writeGate; if (g == null) return; g.NeverBlock(null, null); g.HeldByInstall -= WriteHeldByInstall; g.Released -= WritesEnded; };
            return _writeGate;
        }
    }

    void WriteHeldByInstall(string what) => UI(() => Log($"Waiting for the install to finish before writing {what}…"));

    /// Tests: how the window's thread waits for an install instead of the dialog (what is written, "has it ended?").
    internal Func<string, Func<bool>, bool>? InstallWaitForTests { get; set; }

    /// A write was opened on the window's thread without awaiting (the Schedules and Talk tabs' Write, a toast's
    /// Undo) while an install is copying. The thread can't block, so a small dialog waits: it keeps the window's
    /// messages running, closes by itself when the install has ended (true: the write goes on), and offers
    /// "Don't write" (false: the write is refused, nothing was written).
    bool WaitForInstallHere(string what, Func<bool> ended)
    {
        if (InstallWaitForTests is { } test) return test(what, ended);
        if (IsDisposed || Life.IsCancellationRequested) return false;
        using var d = InstallWaitDialog(what);
        using var look = new System.Windows.Forms.Timer { Interval = 100 };
        look.Tick += (_, _) => { if (ended()) { look.Stop(); d.DialogResult = DialogResult.OK; } };
        look.Start();
        d.ShowDialog(ActiveForm is { IsDisposed: false, Visible: true } active ? active : this);
        return ended();
    }

    /// The dialog <see cref="WaitForInstallHere"/> shows, built but not shown.
    internal static FooterDialog InstallWaitDialog(string what)
    {
        var d = new FooterDialog { Text = "Waiting for the install" };
        var text = new Label { Text = $"An install is copying your mods into the emulator. This waits for it to finish, then writes {what}.", AutoSize = false, UseMnemonic = false };
        d.Stack(34, (text, 0));
        var stop = d.AddButton("Don't write");
        stop.DialogResult = DialogResult.Cancel;
        d.CancelButton = stop;
        return d;
    }

    /// Opens a write into <paramref name="mod"/> (null: whichever mod it turns out to be, as the import screen).
    /// Commit it when the files are whole, Fail it when the write stopped part way; disposing it uncommitted fails it.
    /// On the window's thread (the gate is read there right after). While an install is copying it waits in a small
    /// dialog (<see cref="WaitForInstallHere"/>) and throws <see cref="ModWriteRefusedException"/> (an IOException)
    /// when the user chose not to write; prefer <see cref="OpenModWriteAsync"/>, which waits without a dialog.
    internal ModWriteSession OpenModWrite(ModTarget? mod, string what)
    {
        _ = _writes;   // the window hears the gate from the first write on
        return ModWrites.Open(_studio, mod, what);
    }

    /// <see cref="OpenModWrite"/>, after an install that is copying the mods now has finished (AUD-B1: a write that
    /// starts under an install could have half its files copied). Says so when it waits. Since WRITE-B1 the gate
    /// itself holds a write back while an install copies (<see cref="ModWrites.OpenAsync"/>); the wait here also
    /// covers an install that is queued, or one that runs outside the jobs (after a Switch Toolbox save).
    internal async Task<ModWriteSession> OpenModWriteAsync(ModTarget? mod, string what)
    {
        if (InstallBusy)
        {
            Log($"Waiting for the install to finish before {what} writes into {(mod != null ? $"“{mod.Name}”" : "the mod")}…");
            await WaitForInstall();
        }
        _ = _writes;
        return await ModWrites.OpenAsync(_studio, mod, what);
    }

    /// An install runs, or is queued to run, now.
    bool InstallBusy => _jobs.IsRunning(InstallJob) || _jobs.IsQueued(InstallJob) || _studio.Installing;

    /// Returns once no install runs (or the window is closing).
    async Task WaitForInstall()
    {
        while (InstallBusy && !IsDisposed && !Life.IsCancellationRequested)
        {
            try { await Task.Delay(100, Life); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// The last write ended: the install asked for meanwhile runs (not after a failed write), and the state is
    /// checked. A session can end on a pool thread: this runs on the window's thread.
    void WritesEnded(ModWriteGate.Outcome o)
    {
        if (IsDisposed || Life.IsCancellationRequested) return;
        if (Thread.CurrentThread != _uiThread) { UI(() => WritesEnded(o)); return; }
        if (o.InstallDropped) Log("The install asked for while the mod was being written wasn't run: the write didn't finish. Install again when it has.");
        if (o.Install) _ = DeployNow();
        if (o.Check) RefreshInstallState();
        PushInstallStatus();
    }

    /// Runs <paramref name="work"/> (on a pool thread, as a job with a meter) inside a write session for
    /// <paramref name="mod"/>: the session is opened first (after a running install), committed when the work
    /// returns true, failed when it returns false or throws. False when it didn't finish.
    internal async Task<bool> RunModWriteJob(ModTarget mod, string what, string jobName, Func<CancellationToken, IProgress<(int Done, int Total, string Text)>, ModWriteSession, bool> work)
    {
        using var writing = await OpenModWriteAsync(mod, what);
        bool ok = false;
        try
        {
            await RunJob(jobName, (ct, progress) => Task.Run(() => { ok = work(ct, progress, writing); }, ct));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { ok = false; Log($"{jobName}: {e.Message}", Tone.Warn); }
        finally { if (ok) writing.Commit(); else writing.Fail(); }
        return ok;
    }
}
