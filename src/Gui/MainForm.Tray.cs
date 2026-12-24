using OotModStudio.Gui.Shell2;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// Close to the system tray (1.5.4): minimise into the system tray instead of closing, with a
// setting to turn this on and off.
//  * Closing the window on screen (its X, Alt+F4, the taskbar's Close) hides it to the notification area when
//    Settings › App › "Close to the system tray" is on (StudioConfig.CloseToTray, on by default). The app keeps
//    running: a countdown, an install or a swap carries on.
//  * The tray icon: a click opens the window again; right-click › Open or Exit. Exit is the real close, with every
//    question a close asks (unsaved Schedules edits, a write still running), asked in the window.
//  * Windows shutting down, the task manager and Application.Exit always close.
//  * A second start of the same copy brings this window forward instead of opening a second one, whatever the
//    switch says (Program, SingleInstance; since the architecture review, B5): two windows would each write
//    library.json. "Open with" on a second start opens the file here.
// Whether a close hides, waits or closes is WindowLifetime's (Workspace\WindowLifetime.cs, review D5): this window
// tells it what is true (SyncLife) and carries out what it returns; it holds none of the close flags itself.
// Hook: OnFormClosing (MainForm.Jobs.cs) asks the lifetime first; BuildAppCard (MainForm.Shortcut.cs) adds the switch.
public sealed partial class MainForm
{
    internal const string TraySetting = "Close to the system tray";
    internal const string TrayHint = "Closing the window keeps the app running in the notification area, by the clock. Click its icon to open it again; right-click it › Exit to quit.";
    internal const string TrayNote = "OoT Mod Studio is still running here. Click the icon to open it; right-click › Exit to quit. Settings › App turns this off.";
    internal const string TrayOpenText = "Open OoT Mod Studio";
    internal const string TrayExitText = "Exit";

    readonly ToggleSwitch _trayToggle = new() { AccessibleName = TraySetting };
    NotifyIcon? _tray;
    ContextMenuStrip? _trayMenu;

    /// The window's lifetime: the close intent and what a close waits for.
    readonly WindowLifetime _life = new();

    /// The lifetime (tests).
    internal WindowLifetime Lifetime => _life;

    /// The window is hidden in the tray (its icon shows there; in a test run no real icon is ever put there).
    internal bool InTray { get; private set; }

    /// The tray icon's menu (tests).
    internal ContextMenuStrip? TrayMenu => _trayMenu;

    /// Tests that exercise the tray set this; in any other test run a close quits, as the window tests expect.
    [ThreadStatic] internal static bool TrayInTests;

    /// The switch as it applies to this run (a test run hides only when the test asks for the tray).
    bool TrayApplies => _cfg.CloseToTray && (TrayInTests || !StudioConfig.RunningUnderTests);

    /// Tells the lifetime what is true now: the switch, the window on screen, what is written, an install, unsaved
    /// edits. Called before every question to it, so the facts it decides on are never stale.
    void SyncLife()
    {
        _life.TraySwitched(TrayApplies);
        if (Visible && !IsDisposed) _life.Shown(); else _life.Hidden();
        if (WritingNow() is { } what) _life.WriteStarted(what); else _life.WritesEnded();
        if (InstallBusy) _life.InstallStarted(); else _life.InstallEnded();
        _life.UnsavedEdits(ScheduleEditsPending);
    }

    /// Who asked for this close (a close the window calls itself reports UserClosing too: the lifetime's intent tells
    /// the two apart).
    static CloseSource SourceOf(CloseReason why) => why switch
    {
        CloseReason.UserClosing => CloseSource.Window,
        CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing or CloseReason.ApplicationExitCall => CloseSource.System,
        _ => CloseSource.Other,
    };

    /// Whether this close request hides the window to the tray instead: the setting is on, the user is closing the
    /// window on screen, and no close was asked for (Exit, or a close waiting for a write). A hidden window closes.
    internal bool HidesToTray(CloseReason why)
    {
        if (IsDisposed) return false;
        SyncLife();
        return _life.WouldHide(SourceOf(why));
    }

    /// Hides the window to the tray. The first time, a note at the icon says the app is still running.
    internal void HideToTray()
    {
        var tray = EnsureTray();
        Hide();
        _life.Hidden();
        InTray = true;
        if (!StudioConfig.RunningUnderTests) tray.Visible = true;
        Log("Closed to the system tray: the app is still running. Click its icon to open it; right-click › Exit to quit.");
        if (_cfg.TrayNoteSeen) return;
        _cfg.TrayNoteSeen = true;
        _cfg.Save();
        if (!StudioConfig.RunningUnderTests) tray.ShowBalloonTip(8000, "OoT Mod Studio", TrayNote, ToolTipIcon.Info);
    }

    /// Opens the window again from the tray (its icon, its menu, a second start of the app).
    internal void RestoreFromTray()
    {
        if (IsDisposed) return;
        if (_tray != null) _tray.Visible = false;
        InTray = false;
        Show();
        _life.Shown();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    /// Program: the second-start requests from the claim on (B5). Those that came while this window was being built
    /// were queued; they are honoured once it is on screen, and later ones as they come.
    internal void TakeStartRequests(StartRequests requests) =>
        Shown += (_, _) => requests.Attach(path => UI(() => FromAnotherStart(path)));

    /// A second start: the window comes forward (from the tray or from behind other windows), whatever the tray
    /// switch says; "Open with" opens its file here, the way a drop of it goes. A close already asked for stands, so
    /// no file is opened into a closing window.
    internal void FromAnotherStart(string? path)
    {
        if (IsDisposed) return;
        SyncLife();
        if (_life.SecondStart().Do != LifetimeAct.Show) return;
        RestoreFromTray();
        if (path == null) return;
        if (_life.Intent != CloseIntent.None) { Toast(Tone.Warn, $"{Path.GetFileName(path)} wasn't opened: OoT Mod Studio is closing."); return; }
        Log($"Opening {path} (from another start of the app)…");
        // as "Open with" at startup (the same helper, MainForm.Drop.cs): what needs the characters waits for them
        _ = OpenWhenReady(path);
    }

    /// Exit: the real close. The window comes back first, so anything the close asks is asked where it can be seen;
    /// a close that was called off (Keep editing) leaves it open, and one that waits for a write or an install still
    /// closes after: the lifetime keeps the intent, so the deferred close is never hidden to the tray (B1).
    internal void ExitApp()
    {
        if (IsDisposed) return;
        SyncLife();
        if (_life.ExitAsked().Do != LifetimeAct.Close) return;
        if (!Visible) RestoreFromTray();
        Close();
    }

    /// Settings › App's switch (and the palette's): saved at once.
    internal void UseCloseToTray(bool on)
    {
        if (_trayToggle.Checked != on) _trayToggle.SetQuiet(on);
        if (_cfg.CloseToTray == on) return;
        _cfg.CloseToTray = on;
        _life.TraySwitched(TrayApplies);   // a close already asked for still closes (B1)
        _cfg.Save();
        Log(on ? "Closing the window now keeps the app running in the system tray." : "Closing the window now quits the app.");
    }

    /// The switch's row, for the App card.
    Control TraySwitchRow()
    {
        _trayToggle.SetQuiet(_cfg.CloseToTray);
        _trayToggle.CheckedChanged += (_, _) => UseCloseToTray(_trayToggle.Checked);
        return SwitchRow(TraySetting, TrayHint, _trayToggle);
    }

    NotifyIcon EnsureTray()
    {
        if (_tray != null) return _tray;
        var menu = _trayMenu = Menu((TrayOpenText, RestoreFromTray), (InspectionOffText, ToggleInspection), ("-", null), (TrayExitText, ExitApp));
        InspectionMenuItem((ToolStripMenuItem)menu.Items[1]);
        menu.Items[0].Font = new Font(menu.Font, FontStyle.Bold);   // what a click on the icon does
        var tray = _tray = new NotifyIcon { Icon = AppIcon ?? Icon, Text = "OoT Mod Studio", ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
        tray.BalloonTipClicked += (_, _) => RestoreFromTray();
        // the icon goes with the window (a NotifyIcon left undisposed stays in the tray until the mouse passes over it)
        Disposed += (_, _) => { tray.Visible = false; tray.Dispose(); menu.Dispose(); };
        return tray;
    }
}
