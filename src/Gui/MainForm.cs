using OotModStudio.Gui.Shell2;
using OotModStudio.Models;
using OotModStudio.Mods;
using OotModStudio.Nup;
using OotModStudio.Restbl;
using OotModStudio.Toolbox;
using OotModStudio.Workspace;
using RestblCalculator.Core;

namespace OotModStudio.Gui;

public sealed partial class MainForm : Form
{
    /// The settings (Program hands over the ones it read and settled at start-up: one copy, so "Start with new
    /// settings" there stands for this window's saves, SettingsProblem).
    readonly StudioConfig _cfg;

    /// Integration (screenshot harness): the config the next window built on this thread uses instead of the
    /// profile's (null: the profile's, as always).
    [ThreadStatic] internal static StudioConfig? ConfigForTests;
    readonly Studio _studio;
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
    // the status strip's meter (the running job's share); the Terminal shows one per job (_meters, MainForm.Jobs.cs)
    readonly ToolStripControlHost _progress = new(new MagicMeter { Width = 240, Height = 14 }) { Visible = false, AutoSize = false, Width = 240, Margin = new Padding(6, 5, 10, 3) };
    MagicMeter StripMeter => (MagicMeter)_progress.Control;
    readonly JobMeters _meters = new();
    readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ToolStripButton _cancel = new("Cancel") { Enabled = false };
    // (the status strip itself is gone: _status, _jobStatus, _progress and _cancel stay as the Activity bar's sources)
    HeaderTabs? _header;
    HeadlessTabs? _tabs;
    /// The bar under the header: the working-mod chip on the left, the install and readiness pills on the right
    /// (part C adds them with AddLeft / AddRight).
    readonly ContextBar _contextBar = new();

    /// Shows a tab by name; the old Models, Workshop and Dump tabs are sub-tabs of Files (MainForm.FilesTab.cs).
    void ShowTab(string name) => ShowTab(name, null);

    Theme.Mode ThemeMode() => ThemeModeOf(_cfg);

    /// The theme a config asks for (Program sets it before the window's fields make their fonts).
    /// (No light mode in this build: a config with neither style on, as the old light mode left it, opens in Hyrule.)
    internal static Theme.Mode ThemeModeOf(StudioConfig c) => c.DarkMode && !c.HyruleStyle ? Theme.Mode.Dark : Theme.Mode.Hyrule;

    /// 1.5.2 has two themes, Hyrule and Dark: a config saved in the old Light mode (neither style on), or with both on,
    /// is put right as the theme it opens in (Hyrule), so Settings shows that one on. True when it changed anything
    /// (it is written with the config's next save).
    internal static bool MigrateLook(StudioConfig c)
    {
        bool dark = ThemeModeOf(c) == Theme.Mode.Dark;
        if (c.DarkMode == dark && c.HyruleStyle == !dark) return false;
        c.DarkMode = dark; c.HyruleStyle = !dark;
        return true;
    }

    /// Sets a config's palette (Program, before the window is built; the window's constructor again).
    internal static void ApplyLook(StudioConfig c) => Theme.Set(ThemeModeOf(c));

    /// The app icon (from the exe), for every window the app opens.
    internal static Icon? AppIcon { get; private set; }

    public MainForm(string? openModel = null, string? openMod = null, StudioConfig? config = null)
    {
        _cfg = ConfigForTests ?? config ?? StudioConfig.Load();
        // the 3D preview's dragged size, one for every preview
        PreviewFrame.StageSize = (_cfg.PreviewTop, _cfg.PreviewShare);
        void KeepStage() { (_cfg.PreviewTop, _cfg.PreviewShare) = PreviewFrame.StageSize; _cfg.Save(); }
        PreviewFrame.StageSizeSet += KeepStage;
        Disposed += (_, _) => PreviewFrame.StageSizeSet -= KeepStage;
        _cfg.TakenOver += OtherCopySaved;
        // the window's own synchronization context: what its awaits post after it has closed (or after its thread
        // has ended, in tests) is dropped instead of throwing on a pool thread (UiContext)
        (_uiContext, _uiContextWas) = UiContext.Install();
        _uiThread = Thread.CurrentThread;
        // the window's tooltip (Ui.Tips): this window's own from here, disposed with it (OwnedToolTip.cs)
        Ui.OwnTips(this);
        HandleCreated += (_, _) => FlushEarlyUi();
        _jobs = new Jobs(this);
        if (openMod != null) _afterStartup = () => _ = ImportMod(openMod);
        if (openModel != null) _onCatalogReady.Add(() => BeginInvoke(async () => await OpenImportScreen(openModel)));
        _studio = new Studio(_cfg);
        AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Icon = AppIcon;
        Import.Source.BlendConverter.BlenderExe = _cfg.BlenderExe;
        _studio.Log += s => UI(() => Log(s));
        // a Switch Toolbox save (and the reinstall it can start, on the watcher's thread) changes what is waiting
        _studio.ModFileUpdated += (_, _) => UI(() => { RefreshModFiles(); RefreshInstallState(); });
        // a Switch Toolbox save repaired (or not) after a Workshop edit: said in one visible line
        _studio.ToolboxRepaired += (_, line) => UI(() => Toast(line == ToolboxRepair.RepairedLine ? Tone.Info : Tone.Warn, line));
        _studio.Installed += () => UI(RefreshInstallState);
        // any write into a mod, from any tab (Schedules, Dialogue, animation import, a dropped texture): the Install
        // button says so. Writes come in bursts and from other threads, so they are gathered for a moment first.
        var modWritten = Ui.Debounce(this, 400, () => { RefreshInstallState(); RefreshModRowCounts(); });
        // the Files pages read the working mod's files again when they change (gathered the same way; a hidden page
        // only notes it and reads them on its next show)
        string? changedFolder = null;
        var workingModWritten = Ui.Debounce(this, 400, () => { if (changedFolder is { } f) { changedFolder = null; WorkingModFolderChanged(f); } });
        void FilesWritten(string folder) { if (!ModFolders.Contains(_cfg.ModRoot, folder)) return; changedFolder = folder; workingModWritten(); }
        _onModWrite = w => { if (IsHandleCreated) UI(() => { modWritten(); FilesWritten(w.File); }); };   // before the window exists there is nothing to update
        ModWrites.Changed += _onModWrite;
        // a mod's folder changed outside the app (Explorer, Switch Toolbox): its kept facts were dropped (ModFacts),
        // so the rows and the install state are brought up to date the same way
        _onModFolderChanged = folder => { if (IsHandleCreated) UI(() => { modWritten(); FilesWritten(folder); }); };
        WorkingModChanged += _ => FilesFollowWorkingMod();
        ModFacts.Changed += _onModFolderChanged;
        // DPI scaling (decision 7): every size given in pixels at 96 dpi is scaled once, by the window, before it is
        // shown; the shell's own controls size themselves from their font (Shell2.Metrics) after that pass.
        // Set first, with the layout held until everything is in place.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "OoT Mod Studio";   // the name is never translated (Loc.cs)
        Loc.Init(_cfg.Language);
        // the look before any control is made: the shell's controls take their colours and sizes from it
        MigrateLook(_cfg);   // a saved Light mode is Hyrule now
        ApplyLook(_cfg);
        Font = Theme.UiFont(9.5f);   // every control inherits the program typeface
        Theme.RememberFontBase(this);   // fonts made after a DPI change are made at the window's scale (Theme.FontScale)
        // 1400×900 DIP until the window is placed on Load (WindowPlacement: clamped to the screen, or where it was)
        Width = 1400; Height = 900;
        StartPosition = FormStartPosition.Manual;

        // the pages are built in the order below (each may use what the one before it set up), then shown in the
        // header's order (TabNames, MainForm.FilesTab.cs): Mods · Models · Audio · Schedules ·
        // Files (Model files | Workshop) · Settings. Audio is put in after Models by InitNav (MainForm.AudioTab.cs)
        var mods = BuildModsTab();
        var catalogModels = BuildModelsCatalogTab();   // the Models tab: Characters and Items in one (MainForm.ModelsTab.cs)
        var schedules = BuildSchedulesTab();
        var models = BuildModelsTab();
        var workshop = BuildModTab();
        var settings = BuildSettingsTab();
        AddFrameSetting(settings);   // Appearance › "Use the Windows title bar" (MainForm.Frame.cs)
        // Models and Workshop move into Files here, in the constructor, before any window handle exists (GL safety)
        var (files, filesSub, filesInner) = MergeFiles(models, workshop, warn: why => Log("Warning: " + why));
        _filesSub = filesSub;
        _filesInner = filesInner;
        filesInner.SelectedIndexChanged += (_, _) => ModelsMaybeShown();
        var tabs = new HeadlessTabs { Dock = DockStyle.Fill };
        tabs.TabPages.AddRange([mods, catalogModels, schedules, files, settings]);
        LayoutHold.UntilShown(settings);

        var header = new HeaderTabs();
        header.SetItems(tabs.TabPages.Cast<TabPage>().Select(t => t.Text));
        header.SelectedChanged += i => tabs.SelectedIndex = i;
        tabs.SelectedIndexChanged += (_, _) => header.Selected = tabs.SelectedIndex;
        _header = header;
        _tabs = tabs;
        InitFrame(header);   // the banner is the window's top edge, with its caption buttons (MainForm.Frame.cs)
        InitGameSwitch(header, tabs);   // the game button at the header's right end (MainForm.Modes.cs)
        InitLanguage(header);   // the language button beside the brand (MainForm.Language.cs)
        InitNav(header, tabs);   // back / forward, search, the Settings gear, page fades (MainForm.Nav.cs)
        // Activity (part B's bar, TerminalBar.cs): a one-line bar that opens into the log, closed on every tab
        _log.BorderStyle = BorderStyle.None;
        var termBody = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 2, 10, 4) };
        // the log column: the log, and under it a meter per running job (no text bars in the log)
        var logColumn = new Panel { Dock = DockStyle.Fill };
        logColumn.Controls.Add(_log);
        logColumn.Controls.Add(_meters);
        termBody.Controls.Add(logColumn);
        // the load order moves to the Mods page (part D's Load order fold takes _loadOrder); until something hosts it
        // there, it stays beside the log as before
        if (_loadOrder.Parent == null)
        {
            var statusPane = new Panel { Dock = DockStyle.Right, Width = 460, Padding = new Padding(12, 0, 0, 0) };
            _loadOrder.Dock = DockStyle.Fill;
            statusPane.Controls.Add(_loadOrder);
            statusPane.Controls.Add(new Label { Text = "Load-order status", Dock = DockStyle.Top, Height = 22, Font = Theme.TitleFont(10.5f), Tag = "gold" });
            termBody.Controls.Add(statusPane);
        }
        _term.Controls.Add(termBody);
        _term.Controls.Add(_termBar);
        _termBar.Toggled += () => { _termUser = !_termBar.Open; ApplyTerminal(); };
        _termSplit.SplitterMoved += (_, _) => { if (_termBar.Open) _termBodyHeight = Math.Max(60, _term.Height - _termBar.Height); };
        // a panel the user opened closes on a tab switch (the host judges this)
        tabs.SelectedIndexChanged += (_, _) => { _termUser = null; ApplyTerminal(); ModelsMaybeShown(); };
        Resize += (_, _) => ApplyTerminal();
        InitJobs();
        InitLayoutCheck();
        FillContextBar(_contextBar);   // part C: the working-mod chip, the install and readiness pills (integration)
        InitGameplay();   // Inspection mode: its sign in that bar and the Gameplay view (MainForm.Gameplay.cs)
        HoldTimedHidesWhenAsked();
        // docking runs from the last added: the header, the context bar under it, then the Activity panel with its
        // divider above it; the tabs fill the rest
        Controls.Add(tabs);
        Controls.Add(_termSplit);
        Controls.Add(_term);
        Controls.Add(_contextBar);
        Controls.Add(header);
        Theme.Set(ThemeMode());
        OnTheme(() => { Theme.Apply(this); RefreshMods(); _models.Invalidate(); });
        Load += (_, _) => { PlaceWindow(); ApplyTerminal(); EnableDrop(); WireContextMenus(); KeyPreview = true; Theme.Apply(this); Loc.Attach(this); };
        // the window is shown first; what it shows is then read in the background (it used to block the first paint)
        Shown += async (_, _) => await StartupAsync();
        // the layout check once the first layout has settled: anything cut off is said in Activity (never opened).
        // A developer check: Debug builds only, or OOTMS_LAYOUT_CHECK=1 (Ctrl+Shift+D runs it at any time).
        if (LayoutCheckAtStartup) Shown += (_, _) => BeginInvoke(() => RunDpiAudit(said: false));
        FormClosing += (_, e) =>
        {
            // unsaved Schedules edits first (Cancel there keeps the window and its running jobs as they are), then a
            // running install is waited for: the window's lifetime decides (CloseHandlersLetClose, MainForm.Jobs.cs)
            EndGuide();   // a lesson puts back what it changed before the unsaved edits are asked about
            if (!CloseHandlersLetClose()) { e.Cancel = true; return; }
            EndLife();   // the window's background work stops here, before the studio it uses is disposed
            _cfg.WindowBounds = WindowPlacement.Save(WindowState == FormWindowState.Normal ? Bounds : RestoreBounds, WindowState == FormWindowState.Maximized);
            _cfg.Save(); _nupLease?.Dispose(); _studio.Dispose();
        };
        Disposed += (_, _) => StopLifeTimer();   // a window disposed while a close waited (tests)
        ResumeLayout(false);
        PerformLayout();
    }

    /// Places the window (it has its DPI now): where it was last time if that is still on a screen, else 1400×900
    /// DIP centred, maximised on a smaller screen. The smallest it can be made is 64 × 34 lines.
    void PlaceWindow()
    {
        // each screen with its own DPI: the size is worked out at the scale of the screen the window opens on, not
        // the one its handle was made on (screens of 100% and 150% side by side)
        var screens = WindowPlacement.Screens();
        var (bounds, maximized, at) = WindowPlacement.Initial(_cfg.WindowBounds, screens, Cursor.Position);
        var work = screens[at].Work;
        _placing = (bounds, work);
        FitMinimum(work);
        Bounds = bounds;
        // moving onto a screen of another DPI makes Windows send WM_DPICHANGED, and WinForms then scales the size a
        // second time: OnDpiChanged puts it back (until the window has been shown)
        if (Bounds != bounds) Bounds = WindowPlacement.Settle(bounds, work);
        if (maximized) WindowState = FormWindowState.Maximized;
        Shown += (_, _) => BeginInvoke(() => _placing = null);
    }

    /// While the window is being placed: where it is meant to go, and that screen's work area.
    (Rectangle Bounds, Rectangle Work)? _placing;

    /// The smallest the window can be made, 64 × 34 lines at its DPI now, never more than <paramref name="work"/>.
    void FitMinimum(Rectangle work)
    {
        var min = WindowPlacement.Minimum(Metrics.L(this));
        MinimumSize = new Size(Math.Min(min.Width, work.Width), Math.Min(min.Height, work.Height));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);   // scales the controls and applies Windows' suggested size
        if (e.Cancel) return;
        var work = Screen.FromRectangle(e.SuggestedRectangle).WorkingArea;
        FitMinimum(_placing?.Work ?? work);
        if (_placing is { } p && WindowState == FormWindowState.Normal && Bounds != p.Bounds) Bounds = WindowPlacement.Settle(p.Bounds, p.Work);
    }

    /// Keys anywhere in the window. Ctrl+1..6 pick a tab; the rest are added by the parts that own them
    /// (<see cref="AddShortcut"/>): Ctrl+Shift+P prototype tools, Ctrl+Shift+D layout check, Ctrl+I install (part C).
    readonly Dictionary<Keys, Action> _shortcuts = [];

    /// Runs <paramref name="run"/> for <paramref name="keys"/> (e.g. Keys.Control | Keys.I) wherever the focus is.
    internal void AddShortcut(Keys keys, Action run) => _shortcuts[keys] = run;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && StopGuideByKey()) return true;
        if (TabForKey(keyData) is int tab and >= 0 && _header != null && tab < _header.Items.Count) { _header.Selected = tab; return true; }
        if (_shortcuts.TryGetValue(keyData, out var run)) { run(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// What to do with unsaved Schedules edits when the window closes.
    internal enum UnsavedChoice { Write, Discard, Cancel }

    /// Closing with unsaved Schedules edits: timeline, place and swap edits live only in memory until "Save to <mod>"
    /// (dialogue text is kept as drafts), so closing used to lose them without a word. Asks Write / Discard / Cancel;
    /// true when the window may close. <paramref name="mod"/>: the Workshop mod a write goes into (null: none is
    /// chosen, so the question only offers Discard or Cancel); <paramref name="write"/>: true when all was written.
    /// <paramref name="textDrafts"/>: the Lines page's unsaved text edits, kept as drafts (the question says so).
    internal static bool MayCloseWithScheduleEdits(int unsaved, string? mod, Func<string, string?, UnsavedChoice> ask, Func<bool> write, int textDrafts = 0)
    {
        if (unsaved == 0) return true;
        return ask(UnsavedScheduleQuestion(unsaved, mod, textDrafts), mod) switch
        {
            UnsavedChoice.Discard => true,
            UnsavedChoice.Write => mod != null && write(),
            _ => false,
        };
    }

    internal static string UnsavedScheduleQuestion(int unsaved, string? mod, int textDrafts = 0)
    {
        string them = unsaved == 1 ? "it" : "them";
        return $"You have {unsaved} unsaved Schedules edit{(unsaved == 1 ? "" : "s")} (timeline, places, swaps or imported animations). Closing now loses {them}." +
               (textDrafts > 0 ? $" Your {textDrafts} text edit{(textDrafts == 1 ? " is kept as a draft" : "s are kept as drafts")} for next time." : "") +
               (mod != null ? $"\n\nSave {them} to \"{mod}\" first?" : $"\n\nNo mod is chosen yet: choose Cancel, then pick one under \"Into:\" at the top and save them from the Schedules tab.");
    }

    /// The close question's button that saves the edits into the working mod (the app's verb: "Save to &lt;mod&gt;").
    internal static string UnsavedSaveButton(string? mod) => $"Save to \"{mod}\"";

    /// The unsaved-edits question was answered (Discard, or a write that saved everything): a close put off for a
    /// running install doesn't ask again when it closes by itself. The answer holds only until the session changes:
    /// an edit made while waiting for the install would otherwise be lost without a word.
    internal sealed class CloseAnswer
    {
        public CloseAnswer(OotModStudio.Schedule.ScheduleSession session) => session.Changed += _ => Given = false;
        public bool Given { get; private set; }
        public void Give() => Given = true;
    }

    CloseAnswer? _closeAnswer;

    /// Unsaved Schedules edits a close would ask about now (not yet answered).
    bool ScheduleEditsPending => _schedules is { } panel && panel.Session.UnsavedCount > 0 && _closeAnswer?.Given != true;

    /// Asks about unsaved Schedules edits before the window closes (see <see cref="MayCloseWithScheduleEdits"/>).
    bool ScheduleEditsLetClose()
    {
        if (_schedules is not { } panel) return true;
        _closeAnswer ??= new CloseAnswer(panel.Session);
        if (_closeAnswer.Given) return true;
        var mod = ModWrites.Current(_studio);
        bool ok = MayCloseWithScheduleEdits(panel.Session.UnsavedCount, mod?.Name, AskUnsaved, () =>
        {
            panel.WriteInto(mod!);
            if (panel.Session.UnsavedCount == 0) return true;
            ShowTab("Schedules");   // what wasn't written, and why, is said there
            return false;
        }, panel.Session.Pending.Text?.Edited.Count ?? 0);
        if (ok) _closeAnswer.Give();
        return ok;
    }

    UnsavedChoice AskUnsaved(string question, string? mod)
    {
        var write = new TaskDialogButton(UnsavedSaveButton(mod));
        var discard = new TaskDialogButton("Discard edits");
        var cancel = TaskDialogButton.Cancel;   // one instance: the default button has to be one of the page's
        var page = new TaskDialogPage { Caption = "Unsaved schedule edits", Text = question, Icon = TaskDialogIcon.Warning, AllowCancel = true };
        if (mod != null) page.Buttons.Add(write);
        page.Buttons.Add(discard);
        page.Buttons.Add(cancel);
        page.DefaultButton = mod != null ? write : cancel;
        var answer = TaskDialog.ShowDialog(this, page);
        return answer == write ? UnsavedChoice.Write : answer == discard ? UnsavedChoice.Discard : UnsavedChoice.Cancel;
    }

    readonly Action<ModWrite> _onModWrite;
    readonly Action<string> _onModFolderChanged;

    /// Whether the startup layout check runs: in Debug builds, or when OOTMS_LAYOUT_CHECK=1.
    internal static bool LayoutCheckAtStartup =>
#if DEBUG
        true;
#else
        Environment.GetEnvironmentVariable("OOTMS_LAYOUT_CHECK") == "1";
#endif
    Action? _afterStartup;
    bool _fillingVersions;

    /// Reads what the window shows, after it is on screen: the game data, the mod library, the dump, the model
    /// sources. Slow parts run in the background with the status strip saying what is being read.
    async Task StartupAsync()
    {
        Task catalog = Task.CompletedTask;
        await _jobs.Run(StartupJob, "Loading", async job =>
        {
            Log($"RESTBL data: {_cfg.DataRoot ?? "NOT FOUND (set it in Settings)"}");
            Log($"Switch Toolbox: {_cfg.ToolboxExe ?? "NOT FOUND (set it in Settings)"}");
            Log($"Game romfs: {_cfg.GameRomfs ?? "not set"}{(ToolboxBridge.ExternalStringTable(_cfg.GameRomfs) != null ? " (external string table found)" : "")}");
            // the mods first: that is the tab in view
            job.Report("the mod library");
            SyncTargetCombos();
            if (_cfg.ModRoot != null && Directory.Exists(_cfg.ModRoot)) SetMod(_cfg.ModRoot);
            RefreshSettings();
            PickWorkingModAtStart();
            RefreshMods();
            if (GameFiles.Undecided(_cfg))
            {
                job.Report("the romfs folder, compared with the .nup (once)");
                if (await Task.Run(() => GameFiles.Settle(_cfg), Life)) _studio.ResetVanilla();
                if (GameFiles.Of(_cfg) is { } now) Log(now.Why ?? $"Game files are read from {now.Path}.");
                _dumpSettled?.Invoke();
                if (_modViewport?.Model == null && _selectedMod != null) _ = PreviewMod(_selectedMod);   // asked for before the game's files were settled
            }
            catalog = EnsureCatalog();
            if (await Task.Run(() => _studio.HasGame, Life))   // may read the dump: not on the window's thread
            {
                job.Report("the game data");
                try
                {
                    var (versions, current) = await Task.Run(() => (_studio.Game.Versions.ToList(), _studio.Version), Life);
                    if (Life.IsCancellationRequested) return;
                    _fillingVersions = true;
                    _version.Items.Clear();
                    foreach (var v in versions) _version.Items.Add(GameData.VersionName(v));
                    _version.SelectedItem = GameData.VersionName(current);
                }
                catch (Exception e) { Log("Game data failed to load: " + e.Message); }
                finally { _fillingVersions = false; }
            }
            // the Workshop's dump browser opens its dump when it is first shown (OpenWorkshopDumpOnce), not here
            if (_nup == null && _nupPath.Text.Length == 0) _nupPath.Text = WorkshopDump() ?? "";
            // the model sources are opened and checked when Files › Models is first shown (ModelsMaybeShown), not here
            RefreshSourceChips();
        }, new JobOptions(Quiet: true, Cancellable: false));
        if (IsDisposed || Life.IsCancellationRequested) return;
        _afterStartup?.Invoke();
        // the drive scan for PC recomps (seconds over every drive) waits until the catalog has loaded, so it
        // doesn't compete with the startup reads; Setup and Settings start it at once when they need it
        try { await Task.WhenAny(catalog, Task.Delay(TimeSpan.FromSeconds(60), Life)); } catch { }
        if (!IsDisposed && !Life.IsCancellationRequested) { ReleaseInstallCheck(); AllowRecompScan(); _ = RecheckDump(); _ = NoticeToolUpdates(); StartRepairs(); }
    }

    Workspace.OneAtATime? _catalogRuns;

    /// Builds the catalog (Characters, Items, animations) when there is a game dump and no catalog yet: at startup,
    /// and whenever the dump is set later (Settings, "Use as game dump", a dropped .nup). LoadCatalog itself does
    /// nothing once a catalog of that dump exists. A dump set while another is being read is read after it.
    Task EnsureCatalog() => (_catalogRuns ??= new(LoadCatalog)).Run();

    /// The game dump was set or changed: everything read from it is read again.
    void GameDumpChanged()
    {
        _studio.ResetVanilla();
        RefreshSettings();
        UpdateWorkshopSteps();
        RefreshMods();
        _ = EnsureCatalog();
        _ = SettleDump();
    }

    bool _dumpSettling;
    /// The romfs folder and the .nup have been compared: the Settings row says which is read.
    Action? _dumpSettled;

    /// With a romfs and a .nup both set, compares them once in the background; the romfs is read from then on when it
    /// is as new and as whole (<see cref="GameFiles"/>).
    async Task SettleDump()
    {
        if (_dumpSettling || !GameFiles.Undecided(_cfg)) return;
        _dumpSettling = true;
        bool other = false;
        try { other = await Throttle.Background(() => GameFiles.Settle(_cfg), Life); }
        catch (OperationCanceledException) { return; }
        finally { _dumpSettling = false; }
        if (IsDisposed) return;
        if (GameFiles.Of(_cfg) is { } now) Log(now.Why ?? $"Game files are read from {now.Path}.");
        _dumpSettled?.Invoke();
        if (other) GameDumpChanged(); else RefreshReadiness();
    }

    /// Finds game files written over in place since the romfs folder was listed, once the start is done with the disk.
    async Task RecheckDump()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), Life);
            if (!await Throttle.Background(() => GameFiles.Recheck(_cfg), Life) || IsDisposed) return;
            Log("The game dump's files changed: they are read again.");
            _catalogFor = null;
            GameDumpChanged();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("The romfs folder couldn't be listed: " + e.Message); }
    }

    // ================================================================== helpers

    // ------------------------------------------------------------------ the Activity panel (part B's bar)
    readonly TerminalBar _termBar = new();
    readonly Panel _term = new() { Dock = DockStyle.Bottom };
    readonly Splitter _termSplit = new() { Dock = DockStyle.Bottom, Height = 3, MinExtra = 260 };
    readonly LoadOrderList _loadOrder = new() { Font = Theme.UiFont(9f) };
    int? _termBodyHeight;   // the height the user dragged the open body to (null: nine lines)
    bool? _termUser;   // the user's choice until the next tab switch; null: closed

    /// Opens or closes the Activity panel for the tab in view (<see cref="ActivityOpen"/>): closed on every tab
    /// unless the user opened it; it never opens by itself. Open, its body is nine lines, at most 40% of the window.
    void ApplyTerminal()
    {
        bool open = ActivityOpen(_termUser, _tabs?.SelectedIndex ?? 0);
        int body = ActivityBodyHeight(_termBodyHeight, Metrics.L(this), ClientSize.Height);
        _termBar.Open = open;
        _termSplit.Visible = open;
        _termSplit.MinSize = _termBar.Height + 60;
        int h = _termBar.Height + (open ? body : 0);
        if (_term.Height != h) _term.Height = h;
    }

    /// Runs <paramref name="a"/> on the window's thread: at once when called there, else posted. Before the window
    /// has its handle, what other threads post is kept and run when it has one; once the window is gone it is dropped.
    /// (It used to run <paramref name="a"/> on the calling pool thread while there was no handle, and could throw
    /// there when the handle went between its check and BeginInvoke.)
    void UI(Action a)
    {
        if (IsDisposed || _lifeCts.IsCancellationRequested) return;
        if (Thread.CurrentThread == _uiThread) { a(); return; }
        if (!IsHandleCreated)
        {
            lock (_earlyUi) { if (!IsHandleCreated) { _earlyUi.Add(a); return; } }
        }
        try { BeginInvoke(a); }
        catch (InvalidOperationException) { }   // the handle went meanwhile (or the window was disposed): it is closing
    }

    readonly List<Action> _earlyUi = [];

    void FlushEarlyUi()
    {
        Action[] early;
        lock (_earlyUi) { early = [.. _earlyUi]; _earlyUi.Clear(); }
        if (early.Length > 0) BeginInvoke(() => { foreach (var a in early) if (!IsDisposed) a(); });
    }

    // ------------------------------------------------------------------ the window's life

    readonly UiContext _uiContext;
    readonly SynchronizationContext? _uiContextWas;
    readonly Thread _uiThread;
    readonly CancellationTokenSource _lifeCts = new();
    readonly List<Action> _themeHooks = [];

    /// Cancelled when the window closes (or is disposed without closing, as tests do): background work the window
    /// started checks it and stops, and nothing it posts back runs.
    internal CancellationToken Life => _lifeCts.Token;

    /// Subscribes to the static <see cref="Theme.Changed"/> for as long as the window lives (a static event kept
    /// every closed window, its catalog, model cache and textures, reachable: 0.6 GB per window in tests).
    void OnTheme(Action a) { Theme.Changed += a; _themeHooks.Add(a); }

    /// The window is going: its background work is cancelled, its jobs told to stop, the static events let go of it
    /// and its context drops what is posted from now on. Safe to call more than once.
    void EndLife()
    {
        if (_lifeCts.IsCancellationRequested) return;
        try { _lifeCts.Cancel(); } catch (ObjectDisposedException) { }
        try { _jobs.CancelAll(); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
        ModWrites.Changed -= _onModWrite;
        ModFacts.Changed -= _onModFolderChanged;
        foreach (var a in _themeHooks) Theme.Changed -= a;
        _themeHooks.Clear();
        lock (_earlyUi) _earlyUi.Clear();
        _shellTimer.Stop();
        if (Thread.CurrentThread == _uiThread) UiContext.Uninstall(_uiContext, _uiContextWas);
        else _uiContext.Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { EndLife(); _nupLease?.Dispose(); }
        base.Dispose(disposing);
    }
    static Button Btn(string text, EventHandler click) { var b = new Button { Text = text, AutoSize = true, Margin = new Padding(3) }; b.Click += click; return b; }
    /// Something the user asked for couldn't be done: said in the terminal and on the status strip, not in the
    /// "unexpected error" window.
    void Say(string problem) { Log(problem); _status.Text = problem; }

    string? PickFolder(string title, string? start = null)
    {
        using var d = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, InitialDirectory = start ?? "" };
        return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
    }

    string? PickFile(string filter, string? start = null)
    {
        using var d = new OpenFileDialog { Filter = filter, InitialDirectory = start ?? "" };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    // ================================================================== NUP tab (NUP_Extractor)
    readonly TextBox _nupPath = new() { Width = 600 };
    // the dump's packages, folders and files, named in plain words; a folder opens below itself (GameFileTree)
    readonly GameFileTree _nupTree = new() { Dock = DockStyle.Fill, HideSelection = false };
    readonly TextBox _nupSearch = new() { Width = 260, PlaceholderText = "Search file names" };
    readonly ListBox _nupResults = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
    readonly ToggleField _deep = new("Deep check (hash every file)", true);
    NupReader? _nup;
    /// The hold on the app's one parsed copy of the open dump (<see cref="NupShare"/>): the catalog and the game files
    /// read the same copy when it is the game dump.
    NupShare.Lease? _nupLease;
    List<NupPackageInfo> _nupPackages = [];
    bool _workshopDumpTried;

    /// The Workshop's dump browser, shown for the first time: the dump of the last session (or the game dump) opens
    /// now. Startup used to open it, a third parse of the 23.9 GB dump, whether or not the Workshop was looked at.
    void OpenWorkshopDumpOnce()
    {
        if (_workshopDumpTried || _nup != null || IsDisposed) return;
        _workshopDumpTried = true;
        if (_nupPath.Text.Length == 0) _nupPath.Text = WorkshopDump() ?? "";
        if (Path.Exists(_nupPath.Text.Trim().Trim('"')) && !_jobs.Busy) _ = OpenNup(quiet: true);
    }

    /// The dump the Workshop shows first: the game's, or another one opened there last time.
    string? WorkshopDump()
    {
        string? game = GameFiles.Of(_cfg)?.Path;
        bool own = _cfg.LastNup is not { } last || !Path.Exists(last) || PathsEqual.Same(last, _cfg.GameNup ?? "") || RomfsDump.At(last) != null;
        return own ? game : _cfg.LastNup;
    }

    /// Opens the dump whose path is in the box. The file is read and its packages described (once) in the
    /// background. <paramref name="quiet"/>: a failure is only logged (startup), not shown in a message box.
    async Task<bool> OpenNup(bool quiet = false)
    {
        string path = _nupPath.Text.Trim().Trim('"');
        if (path.Length == 0) { Say("Type or browse to the game dump first."); return false; }
        if (_jobs.Busy) { Say("Wait for the running job to finish before opening another dump: it may be reading this one."); return false; }
        try
        {
            var (lease, packages) = await Throttle.Background(() =>
            {
                var l = NupShare.Acquire(path, GameFiles.Of(_cfg)?.Romfs is { Update: { } u } r && PathsEqual.Same(r.Folder, path) ? u : null);
                try { return (l, NupService.Describe(l.Source.Reader)); }
                catch { l.Dispose(); throw; }
            });
            if (IsDisposed) { lease.Dispose(); return false; }
            _nupLease?.Dispose();
            _nupLease = lease;
            _nup = lease.Source.Reader; _nupPackages = packages;
            _cfg.LastNup = _nup.FilePath;
            _nupTree.BeginUpdate();
            _nupTree.Nodes.Clear();
            foreach (var d in packages) _nupTree.Nodes.Add(PackageNode(d));
            _nupTree.EndUpdate();
            LoadGameNames();   // the game's own names for its characters and things, then the files are named with them
            ShowDumpPackages();
            // the old dump's search results hold its file numbers: searched again in the new one, nothing picked
            ShowHits(_nupResults, []);
            if (_nupSearching) NupSearch();
            ShowDumpSelection();   // nothing of the old dump stays picked
            Log("Opened " + _nup.FilePath);
            return true;
        }
        catch (Exception e)
        {
            Say($"Couldn't open {Path.GetFileName(path)}: {e.Message}");
            if (!quiet) MessageBox.Show(this, e.Message, "Open game dump", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    void ExpandNode(TreeNode node)
    {
        if (_nup == null || node.Nodes.Count != 1 || node.Nodes[0].Tag != null) return;
        node.Nodes.Clear();
        var (pkg, _, dir, path) = ((int, bool, int, string))node.Tag!;
        // folders first, then files, each in the order of the names shown when the folder is opened (the plain names,
        // not the file names); names that arrive later (the game's own) change the text only, so nothing moves
        var rows = _nup.GetChildren((uint)dir)
            .Select(c => (c.IsDir, Node: DumpNode(pkg, c.IsDir, c.Index, path.Length == 0 ? c.Name : path + "/" + c.Name, c.Name, c.IsDir ? 0 : _nup.Files[c.Index].Size, _gameNames)))
            .OrderBy(r => !r.IsDir).ThenBy(r => r.Node.Plain, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Node.ToolTipText, StringComparer.Ordinal);
        node.Nodes.AddRange([.. rows.Select(r => (TreeNode)r.Node)]);
    }

    void NupSearch()
    {
        if (_nup == null || _nupSearch.Text.Length == 0) return;
        var nup = _nup;
        var hits = NupService.Search(nup, _nupSearch.Text).Select(h => (object)new SearchHit(h.FileIndex, h.Path, nup.Files[h.FileIndex].Size, _gameNames)).ToArray();
        ShowHits(_nupResults, hits);
    }

    /// Puts these hits in the results list in place of what it showed, with nothing picked.
    internal static void ShowHits(ListBox results, IReadOnlyList<object> hits)
    {
        results.BeginUpdate();   // one repaint, not one per hit
        results.Items.Clear();
        results.Items.AddRange([.. hits]);
        results.EndUpdate();
    }

    /// A search result: what the file is in plain words, then its path and size.
    /// <param name="Game">the game's own names (as the tree uses them), when read</param>
    internal sealed record SearchHit(int Index, string Path, ulong Size, IReadOnlyDictionary<string, string>? Game = null)
    {
        public override string ToString() => $"{GameFileNames.File(Path, Game)}  ·  {Path}  ({NupService.FormatBytes(Size)})";
    }

    /// One thing picked in the dump browser: a file, a folder, or a whole package (Path "").
    internal readonly record struct DumpPick(int Package, bool IsDir, int Index, string Path);

    /// The one current selection of the dump browser, read by the details box, "Extract…" and its right-click menus:
    /// while searching, the result picked (never the hidden tree's older selection); else the tree's. It used to ask
    /// whether the results list had the focus, which clicking the button had already taken away.
    internal static DumpPick? PickFrom(bool searching, object? hit, object? treeTag)
    {
        if (searching) return hit is SearchHit h ? new DumpPick(0, false, h.Index, h.Path) : null;   // a file: extracted by its index alone
        if (treeTag is not (int pkg, bool isDir, int idx, string path)) return null;
        return new DumpPick(pkg, isDir, idx, path);
    }

    /// The extract button names what it will extract.
    internal static string ExtractButtonText(DumpPick? pick) => pick switch
    {
        null => "Extract selected…",
        { IsDir: false } p => $"Extract {Path.GetFileName(p.Path)}…",
        { Path.Length: 0 } => "Extract the whole package…",
        { } p => $"Extract the {Path.GetFileName(p.Path.TrimEnd('/'))} folder…",
    };

    bool _nupSearching;   // the search results are shown in place of the tree
    DumpPick? DumpSelection() => PickFrom(_nupSearching, _nupResults.SelectedItem, _nupTree.SelectedNode?.Tag);

    async Task NupExtractSelected()
    {
        if (_nup == null) { Say("Open the game dump first (Step 1)."); return; }
        if (DumpSelection() is not { } p) { Say(_nupSearching ? "Pick a search result first." : "Pick a file or folder in the list first."); return; }
        if (!p.IsDir) { await ExtractOne(p.Index, Path.GetFileName(p.Path)); return; }
        await NupExtract(p.Path.Length == 0 ? "package" : "subtree", p.Package, p.Path);
    }

    async Task ExtractOne(int fileIndex, string name)
    {
        using var d = new SaveFileDialog { FileName = name };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var nup = _nup!;
        if (await _jobs.Run("extract", "Extract file", _ => Task.Run(() => NupService.ExtractSingle(nup, fileIndex, d.FileName)), Exclusive) == JobOutcome.Done)
            Log("Extracted " + d.FileName);
    }

    async Task NupExtract(string mode, int pkg, string? subtree)
    {
        if (_nup == null) return;
        var dest = PickFolder("Extract to", Path.GetDirectoryName(_nup.FilePath));
        if (dest == null) return;
        var nup = _nup;
        if (await _jobs.Run("extract", "Extract", job => Task.Run(() => NupService.Extract(nup, dest, mode, pkg, subtree,
                new SyncProgress<NupProgress>(x => job.Report(x.Done, x.Total, NupService.FormatBytes(x.Bytes))), job.Token)), Exclusive) != JobOutcome.Done) return;
        Log($"Extracted {mode} {subtree} to {dest}");
        AfterExtract(dest);
    }

    async Task NupExtractModels()
    {
        if (_nup == null) return;
        var pk = NupService.MainRomfsPackage(_nup);
        if (pk == null) { MessageBox.Show(this, "This dump has no base/update package with a romfs."); return; }
        var dest = PickFolder("Folder to receive romfs/Model", Path.GetDirectoryName(_nup.FilePath));
        if (dest == null) return;
        string target = Path.Combine(dest, "romfs", "Model");
        var nup = _nup;
        // Shader/ holds the external string table Toolbox needs to show names, so it comes along.
        if (await _jobs.Run("extract", "Extract models", job => Task.Run(() =>
            {
                NupService.Extract(nup, target, "subtree", pk.Index, "romfs/Model", new SyncProgress<NupProgress>(x => job.Report(x.Done, x.Total, x.Current)), job.Token);
                if (nup.ResolveDir(pk.RootDir, "romfs/Shader") != null)
                    NupService.Extract(nup, Path.Combine(dest, "romfs", "Shader"), "subtree", pk.Index, "romfs/Shader", null, job.Token);
            }), Exclusive) != JobOutcome.Done) return;
        AfterExtract(dest);
    }

    void AfterExtract(string dest)
    {
        string? romfs = new[] { Path.Combine(dest, "romfs"), Path.Combine(dest, "base", "romfs"), dest }.FirstOrDefault(d => ToolboxBridge.ExternalStringTable(d) != null);
        if (romfs != null && RomfsDump.At(_cfg.GameRomfs) == null && MessageBox.Show(this, $"Use {romfs} as the game romfs (gives Switch Toolbox the external string table)?", "Game romfs", MessageBoxButtons.YesNo) == DialogResult.Yes)
        { _cfg.GameRomfs = romfs; _cfg.Save(); GameDumpChanged(); }
        string? models = new[] { Path.Combine(dest, "romfs", "Model"), Path.Combine(dest, "base", "romfs", "Model") }.FirstOrDefault(Directory.Exists);
        if (models != null) AddModelSource(models);
    }

    async Task NupVerify()
    {
        if (_nup == null) return;
        if (_nup.IsFolder) { Say("Verify works on a .nup: a romfs folder has no checksums to check against."); return; }
        var nup = _nup; bool deep = _deep.Checked;
        List<string> problems = [];
        if (await _jobs.Run("verify", "Verify", job => Task.Run(() => problems = NupService.Verify(nup, deep, new SyncProgress<NupProgress>(x => job.Report(x.Done, x.Total, x.Current)), job.Token)), Exclusive) != JobOutcome.Done) return;
        foreach (var pr in problems.Take(200)) Log("  " + pr);
        Log(problems.Count == 0 ? (deep ? $"Verify: all {nup.Files.Count:N0} files match their SHA-256." : "Verify: TOC intact.") : $"Verify: {problems.Count} problems.");
    }

    // ================================================================== Models tab (library + Switch Toolbox)
    readonly TextBox _filter = new() { Width = 260, PlaceholderText = "Filter (e.g. Malon, Npc_, Enemy_)" };
    readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly ComboBox _group = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    readonly ToggleField _onlyChanged = new("Only changed or new");
    readonly ListView _models = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, VirtualMode = true, HideSelection = false, ShowItemToolTips = true };
    readonly TextBox _details = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Right, Width = 430, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f) };
    List<ModelEntry> _view = [];
    readonly Dictionary<ModelEntry, ModelReport> _reports = [];



    void ApplyFilter()
    {
        string f = _filter.Text.Trim();
        string kind = _kind.SelectedItem as string ?? "All";
        string group = _group.SelectedItem as string ?? "Characters & gear";
        _view = _sources.Entries.Where(e =>
            (f.Length == 0 || e.RomfsPath.Contains(f, StringComparison.OrdinalIgnoreCase) || ModelName(e).Contains(f, StringComparison.OrdinalIgnoreCase)) &&
            (kind == "All" || e.Kind.ToString() == kind) &&
            GroupMatch(e.Group, group) &&
            (group != "Link" || Catalog.LinkModels.IsLinkFile(e.FileName)) &&
            (!_onlyChanged.Checked || (_reports.TryGetValue(e, out var r) && r.State is VanillaState.Modified or VanillaState.New)))
            // Link's models always head the list (a stable sort: the rest keep their order)
            .OrderBy(e => !Catalog.LinkModels.IsLinkFile(e.FileName)).ToList();
        _models.VirtualListSize = _view.Count;
        _models.Invalidate();
    }

    ListViewItem Row(ModelEntry e)
    {
        _reports.TryGetValue(e, out var r);
        // what the file is in plain words ("Young Malon – model"); the game's path in the tooltip
        var item = new ListViewItem(ModelName(e) + (e.FileName.EndsWith(".bfres.mc", StringComparison.Ordinal) ? " (mc)" : "")) { BackColor = Theme.Surface, ForeColor = Theme.Text, UseItemStyleForSubItems = true, ToolTipText = e.RomfsPath };
        item.SubItems.Add(e.Kind.ToString());
        item.SubItems.Add(r == null ? "…" : r.Error != null ? "error" : r.State switch { VanillaState.Vanilla => "original", VanillaState.Modified => "changed", VanillaState.New => "new", _ => "" });
        item.SubItems.Add(ShortName(e.Source.Description));
        if (r?.State == VanillaState.Modified) item.ForeColor = Theme.Gold;
        if (r?.State == VanillaState.New) item.ForeColor = Theme.Accent;
        if (r?.NeedsRestbl == true || r?.Error != null) item.ForeColor = Theme.Warn;
        return item;
    }

    List<ModelEntry> Selected() => _models.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _view.Count).Select(i => _view[i]).ToList();

    void ShowDetails()
    {
        var e = Selected().FirstOrDefault();
        if (e == null) return;
        // a kept result has only the list's columns: the one file picked is read again for the details
        if (!_reports.TryGetValue(e, out var r) || r.FromCache)
        {
            r = ModelAnalyzer.Analyze(e, _studio.HasGame ? _studio.Game : null, _studio.HasGame ? _studio.Version : 0);
            _reports[e] = r;
            _models.Invalidate();
        }
        var lines = new List<string> { Describe.Path(e.RomfsPath), e.RomfsPath, "", $"Kind        {e.Kind}", $"Source      {ShortName(e.Source.Description)}", $"Size        {NupService.FormatBytes((ulong)e.StoredSize)} on disk, {NupService.FormatBytes((ulong)r.PlainSize)} decompressed", $"Dictionary  {(r.DictionaryId == 0 ? (e.Codec == "zs" ? "none (saved by Switch Toolbox?)" : "-") : "game dictionary " + r.DictionaryId)}", "" };
        if (r.Error != null) lines.Add("error: " + r.Error);
        if (r.Bfres is { } b)
        {
            lines.Add($"BFRES {b.Version}");
            lines.Add($"name: {b.Name ?? "(stored in Shader/ExternalBinaryString.bfres.zs)"}");
            lines.Add($"external flags: {b.External}{(b.MeshCodecResave ? "   [saved by Switch Toolbox mesh-codec path]" : "")}");
            lines.Add($"{b.Models} models, {b.Shapes} shapes, {b.Materials} materials, {b.Bones} bones, {b.VertexBuffers} vertex buffers");
            lines.Add($"anims: {b.SkeletalAnims} skeletal, {b.MaterialAnims} material, {b.BoneVisibilityAnims} bone-visibility, {b.ShapeAnims} shape, {b.SceneAnims} scene");
            lines.Add($"embedded files: {b.ExternalFiles}");
            for (int i = 0; i < b.ModelList.Count; i++) lines.Add($"  model {i} {b.ModelList[i].Name}: {b.ModelList[i].Shapes} shapes, {b.ModelList[i].Materials} materials, {b.ModelList[i].Bones} bones");
        }
        if (r.MeshCodec is { } mc)
            lines.Add(mc.ToolboxVariant ? "MCPK written by Switch Toolbox" : $"MCPK v{mc.Version:X8}\nFMSH {mc.FmshSize:N0} bytes ({mc.FmshStored:N0} stored)\ndecoded size {mc.DecodedSize:N0}\nmesh-codec payload {mc.PayloadSize:N0}\nflags 0x{mc.Flags:X}\n(payload is Nintendo's mesh codec, not zstd)");
        if (r.State != null)
        {
            lines.Add("");
            lines.Add($"vs vanilla {GameData.VersionName(_studio.Version)}: {r.State}");
            lines.Add($"RESTBL entry {_studio.Game.CanonicalName(e.RomfsPath)}");
            lines.Add($"  vanilla {r.VanillaRestbl?.ToString("N0") ?? "none"}   needed {r.RequiredRestbl?.ToString("N0") ?? "not tracked"}{(r.NeedsRestbl ? "   → mod needs a RESTBL" : "")}");
        }
        _details.Text = string.Join("\r\n", lines).Replace("\n", "\r\n").Replace("\r\r", "\r");
    }

    async void AddSelectedToMod()
    {
        var sel = Selected();
        if (sel.Count == 0) { Log("Select one or more models in the list first."); return; }
        var mod = await EnsureTargetMod($"Save {sel.Count} file(s) into which mod?");
        if (mod == null) return;
        var written = mod.Add(sel);
        Log(written.Count > 0 ? $"Added {written.Count} file(s) to {Path.GetFileName(mod.Root)}" : $"{Path.GetFileName(mod.Root)} already has {(sel.Count == 1 ? "that file" : "those files")}");
        RefreshModFiles();
        RefreshMods();
    }

    async void EditSelected()
    {
        var e = Selected().FirstOrDefault();
        if (e == null) { Log("Select a model in the list first."); return; }
        if (await EnsureTargetMod($"Switch Toolbox edits a copy of {Describe.Path(e.RomfsPath)} inside a mod (the original is never touched). Which mod?") == null) return;
        try { _studio.EditInToolbox(e); RefreshModFiles(); RefreshMods(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Edit in Switch Toolbox"); }
    }

    /// Opens the game's own copy of the selected file in Switch Toolbox, as a read-only temporary file. It used to
    /// open the listed file itself, which for a mod's row is the mod's edited copy (and Toolbox could save over it).
    void ViewVanilla()
    {
        var sel = Selected();
        if (ModelCommandBlocker(sel.Count, needsGameData: false, hasGame: true) is { } blocked) { Say(blocked); return; }
        var e = sel[0];
        try
        {
            var vanilla = _studio.Vanilla;
            if (GameOriginal(e, vanilla != null ? vanilla.Read : null, out var why) is not { } bytes) { Say(why!); return; }
            _studio.OpenInToolbox(ReadOnlyCopy(Path.Combine(AppPaths.Temp, "Game originals"), e.FileName, bytes));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Switch Toolbox"); }
    }

    /// The game's own bytes of a listed model file, whatever it is listed from: a dump row is the game's copy already;
    /// a folder row (a mod, maybe edited) is looked up in the game (<paramref name="readGame"/>, null without a
    /// dump). Null with <paramref name="why"/> said in plain words when there is no original to show.
    internal static byte[]? GameOriginal(ModelEntry e, Func<string, byte[]?>? readGame, out string? why)
    {
        why = null;
        if (e.DiskPath == null) return e.ReadRaw();
        if (readGame == null) { why = "View original needs the game dump: set it in Settings (Game files)."; return null; }
        var bytes = readGame(e.RomfsPath);
        if (bytes == null) why = $"{e.FileName} is new in this mod: the game has no original of it. Edit in Switch Toolbox opens this copy.";
        return bytes;
    }

    /// Writes a look-only copy (read-only, so Switch Toolbox can't save over it by mistake); the same name is
    /// written again the next time.
    internal static string ReadOnlyCopy(string folder, string name, byte[] bytes)
    {
        string file = Path.Combine(folder, name);
        Directory.CreateDirectory(folder);
        if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
        File.WriteAllBytes(file, bytes);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        return file;
    }

    /// Why a Models command can't run (said instead of doing nothing): nothing selected, or it needs the game's
    /// size-table data (its zstd dictionaries) and that isn't set. Null when it can run.
    internal static string? ModelCommandBlocker(int selected, bool needsGameData, bool hasGame) =>
        selected == 0 ? "Select a model in the list first."
        : needsGameData && !hasGame ? "This needs the RESTBL Calculator data folder (it holds the game's dictionaries): set it in Settings (Game files)."
        : null;

    void ExportDecompressed()
    {
        var sel = Selected();
        if (ModelCommandBlocker(sel.Count, needsGameData: true, _studio.HasGame) is { } blocked) { Say(blocked); return; }
        var dest = PickFolder("Export decompressed files to");
        if (dest == null) return;
        int done = 0;
        foreach (var e in sel)
        {
            try
            {
                var raw = e.ReadRaw();
                var plain = e.Codec == "zs" ? _studio.Game.Decompress(raw, e.RomfsPath) : raw;
                string name = e.Codec == "zs" ? e.FileName[..^3] : e.FileName;
                File.WriteAllBytes(Path.Combine(dest, name), plain);
                done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Say($"Couldn't export {e.FileName}: {ex.Message}"); }
        }
        Log($"Exported {done} of {sel.Count} file(s) to {dest}");
    }

    void ExportCsv()
    {
        using var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "models.csv" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var lines = new List<string> { "path,kind,stored,state,vanilla_restbl,required_restbl,models,shapes,materials,bones,error" };
        foreach (var e in _view)
        {
            _reports.TryGetValue(e, out var r);
            lines.Add(string.Join(",", e.RomfsPath, e.Kind, e.StoredSize, r?.State, r?.VanillaRestbl, r?.RequiredRestbl, r?.Bfres?.Models, r?.Bfres?.Shapes, r?.Bfres?.Materials, r?.Bfres?.Bones, r?.Error?.Replace(',', ';')));
        }
        try { File.WriteAllLines(d.FileName, lines); Log("Wrote " + d.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Say($"Couldn't write {Path.GetFileName(d.FileName)}: {ex.Message} If it is open in another program (Excel), close it there and export again."); }
    }

    // ================================================================== Mod & RESTBL tab (RESTBL Calculator)
    readonly ComboBox _version = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    readonly ToggleField _autoRestbl = new("Reinstall with a fresh merged RESTBL (if the mod is on)");
    readonly ToggleField _autoRecompress = new("Re-apply the game's zstd dictionary");
    readonly ListView _modFiles = new() { Dock = DockStyle.Top, Height = 220, View = View.Details, FullRowSelect = true };
    readonly ListView _entries = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };


    /// Makes <paramref name="path"/> the mod edits go into (the Workshop mod): the one Models, Workshop, Schedules
    /// and Dialogue write to. Nothing happens for an empty path.
    void SetMod(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var ws = new ModWorkspace(path);
        if (RomfsDump.Holding(ws.Romfs) != null) { Say("That's your game dump, which is never changed. Pick a mod folder."); return; }
        bool changed = !string.Equals(_cfg.ModRoot, ws.Root, StringComparison.OrdinalIgnoreCase);
        _cfg.ModRoot = ws.Root;
        ws.EnsureLayout();
        if (changed) _cfg.Save();
        WatchModForToolbox();
        Log("Mod folder: " + ws.Root);
        RefreshModFiles();
    }

    /// Watches the current mod's romfs for files Switch Toolbox saves (as SetMod does). The watch lives in the
    /// Toolbox bridge, so it has to be set again whenever the bridge is replaced.
    void WatchModForToolbox()
    {
        if (_cfg.ToolboxExe == null || _studio.Mod is not { } mod) return;
        try { _studio.Toolbox.Watch(mod.Romfs); }
        catch (Exception e) { Log("Couldn't watch the mod for Switch Toolbox saves: " + e.Message); }
    }

    int _modFilesGeneration;

    /// The line over the Workshop's file list when it is empty: where files come from (a new mod used to show a
    /// blank list, and the only add button there takes a file from disk). Only the tabs that have such a button are
    /// named (Characters has Swap… and From file…, not Save to <mod>). Without a mod it says nothing: Step 3's line
    /// above it already says to pick one.
    internal static string ModFilesEmptyText(bool haveMod, int files) =>
        !haveMod || files > 0 ? ""
        : "This mod has no files yet. To edit a game model, find it on the Models tab and use Save to <mod> (or Save original to <mod> on Items); " +
          "you can also drop a file on the window, or use Add edited file… for one from disk.";

    /// Lists the Workshop mod's files. Every model file is read and checked against the game, which takes a while
    /// for a big mod: that runs in the background (it used to hold the window after every Switch Toolbox save),
    /// and the list is filled in one go when it is done.
    async void RefreshModFiles()
    {
        var mod = _studio.Mod;
        UpdateWorkshopButtons();   // a mod picked (or gone) turns Step 3's buttons on or off
        // the list (every model file read and checked) is filled only while the Workshop is in view; otherwise on its
        // next show (FilesPageShown)
        if (CurrentTabName != "Workshop") { _workshopStale = true; return; }
        _workshopStale = false;
        int mine = ++_modFilesGeneration;
        // another mod than the list shows: its files replace the old mod's at once, nothing of the old mod stays
        // picked, and the preview leaves the old mod's model ("Pick a model file")
        bool otherMod = !string.Equals(_workshopModShown, mod?.Root, StringComparison.OrdinalIgnoreCase);
        _workshopModShown = mod?.Root;
        if (otherMod) ClearWorkshopPreview();
        if (mod == null || !Directory.Exists(mod.Romfs)) { _modFiles.Items.Clear(); SetWhy(_modFilesEmpty, ModFilesEmptyText(mod != null, 0)); return; }
        string romfs = mod.Romfs;
        bool hasGame = _studio.HasGame;
        string? selected = !otherMod && _modFiles.SelectedItems.Count > 0 ? _modFiles.SelectedItems[0].Tag as string : null;
        List<(string Rel, string File, string[] Cells, bool Needs)> rows;
        try
        {
            rows = await Task.Run(() =>
            {
                var game = hasGame ? _studio.Game : null; int version = hasGame ? _studio.Version : 0;
                var models = new FolderSource(romfs).Entries.ToDictionary(e => e.DiskPath!, StringComparer.OrdinalIgnoreCase);
                var list = new List<(string, string, string[], bool)>();
                foreach (var f in Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories).OrderBy(x => x))
                {
                    string rel = Path.GetRelativePath(romfs, f).Replace('\\', '/');
                    if (models.TryGetValue(f, out var e) && game != null)
                    {
                        var r = ModelAnalyzer.Analyze(e, game, version);
                        list.Add((rel, f, [r.Error != null ? "error" : r.State?.ToString() ?? "", r.DictionaryId == 0 && e.Codec == "zs" ? "none" : r.DictionaryId.ToString(),
                                           r.VanillaRestbl?.ToString("N0") ?? "", r.RequiredRestbl?.ToString("N0") ?? ""], r.NeedsRestbl));
                    }
                    else list.Add((rel, f, [], false));
                }
                return list;
            });
        }
        catch (Exception e) { if (mine == _modFilesGeneration && !IsDisposed) Log("Couldn't list the mod's files: " + e.Message); return; }
        if (mine != _modFilesGeneration || IsDisposed) return;   // a newer refresh is on its way
        _modFiles.BeginUpdate();
        _modFiles.Items.Clear();
        foreach (var (rel, file, cells, needs) in rows)
        {
            var item = new ListViewItem(rel) { Tag = file };
            item.SubItems.AddRange(cells);
            if (needs) item.ForeColor = Theme.Bad;
            _modFiles.Items.Add(item);
            if (file == selected) item.Selected = true;
        }
        _modFiles.EndUpdate();
        SetWhy(_modFilesEmpty, ModFilesEmptyText(true, rows.Count));
        // a new mod shows its first model at once (selecting it previews it)
        if (otherMod && _modFiles.SelectedItems.Count == 0 && FirstModelRow(rows.Select(r => r.Rel)) is int first) _modFiles.Items[first].Selected = true;
    }

    async Task Restbl(bool write)
    {
        // without the size-table data this used to throw outside the job and open the "unexpected error" window
        if (!_studio.HasGame) { Say(WorkshopWhy(haveData: false, haveToolbox: true, haveMod: true).CheckWhy); return; }
        var mod = _studio.Mod;
        if (mod == null && (mod = await EnsureTargetMod("Check the RESTBL of which mod?")) == null) return;
        GameData game; int ver;
        // a data folder typed into Settings that isn't one: said like any other problem (whatever reading it threw)
        try { game = _studio.Game; ver = _studio.Version; }
        catch (Exception e) { Say($"Couldn't read the RESTBL Calculator data: {e.Message} Check the folder in Settings (Game files)."); return; }
        RestblResult? result = null;
        await _jobs.Run("restbl", write ? "Generate RESTBL" : "Preview RESTBL", job => Task.Run(() =>
            result = mod.BuildRestbl(game, ver, write, new SyncProgress<(int Done, int Total)>(x => job.Report(x.Done, x.Total)))), Exclusive);
        if (result == null) return;
        _entries.BeginUpdate();
        _entries.Items.Clear();
        foreach (var e in result.Entries)
        {
            var it = new ListViewItem(e.Removed ? "-" : e.Added ? "+" : e.Grown ? "^" : "=");
            it.SubItems.AddRange([e.Name, e.Vanilla?.ToString("N0") ?? "-", e.Calculated.ToString("N0"), e.Removed ? "-" : e.Size.ToString("N0")]);
            if (e.Added || e.Grown) it.ForeColor = Theme.Good;
            if (e.Removed) it.ForeColor = Theme.Bad;
            _entries.Items.Add(it);
        }
        _entries.EndUpdate();
        Log(Studio.Describe(result));
        foreach (var w in result.Warnings) Log("  warning: " + w);
        RefreshModFiles();
    }

    async void Recompress()
    {
        // used to do nothing at all without a mod: now it asks which one, and says what is missing
        if (!_studio.HasGame) { Say(WorkshopWhy(haveData: false, haveToolbox: true, haveMod: true).CheckWhy); return; }
        var mod = _studio.Mod ?? await EnsureTargetMod("Re-apply the game dictionary to which mod?");
        if (mod == null) return;
        try
        {
            var res = mod.RecompressWithGameDictionary(_studio.Game);
            foreach (var (f, b, a) in res) Log($"  recompressed {f}: {b:N0} -> {a:N0}");
            Log($"{res.Count} file(s) recompressed with the game dictionary.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException) { Say("Couldn't re-apply the game dictionary: " + e.Message); }
        RefreshModFiles();
        RefreshInstallState();
    }

    async void InstallFile()
    {
        var mod = _studio.Mod ?? await EnsureTargetMod("Add the edited file to which mod?");   // used to do nothing without a mod
        if (mod == null) return;
        if (PickFile("BFRES (*.bfres;*.bfres.zs;*.bfres.mc)|*.bfres;*.zs;*.mc|All files|*.*") is not { } f) return;
        try
        {
            // a Switch Toolbox model is repaired on the way in (Mods.ToolboxRepair), and that is said in a toast
            var said = new List<string>();
            if (_studio.HasGame) _studio.EnsureExternalStrings();
            Log("Installed " + mod.Install(f, _studio.HasGame ? _studio.Game : null, _studio.Vanilla, said));
            foreach (var line in said) Toast(line == ToolboxRepair.RepairedLine ? Tone.Info : Tone.Warn, line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException) { Say($"Couldn't add {Path.GetFileName(f)}: {e.Message}"); }
        RefreshModFiles();
        RefreshInstallState();
    }

    // ================================================================== Settings
    readonly TextBox _sData = new() { Width = 700 }, _sToolbox = new() { Width = 700 }, _sRomfs = new() { Width = 700 };
    readonly Label _sToolboxRomfs = new() { AutoSize = true };


    void RefreshSettings()
    {
        _sData.Text = _cfg.DataRoot ?? ""; _sToolbox.Text = _cfg.ToolboxExe ?? ""; _sRomfs.Text = _cfg.GameRomfs ?? "";
        try { _sToolboxRomfs.Text = "Switch Toolbox's romfs path (config_paths.xml TotkGamePath): " + (_cfg.ToolboxExe != null ? _studio.Toolbox.ConfiguredRomfs ?? "(empty)" : "(Toolbox not found)"); }
        catch (Exception e) { _sToolboxRomfs.Text = e.Message; }
        RefreshTargets();
    }

    /// The library folder Settings saves: a new folder only when <paramref name="allowed"/> (the Library… button's
    /// check, <see cref="LibraryFolderOk"/>) takes it, else the current one stays. Settings used to save any folder,
    /// an emulator's mod folder too, which every install then rewrites.
    internal static string? LibraryToSave(string? typed, string? current, Func<string, bool> allowed)
    {
        if (typed == null || string.Equals(typed, current, StringComparison.OrdinalIgnoreCase)) return current;
        return allowed(typed) ? typed : current;
    }

    void SaveSettings()
    {
        static string? Set(string text) => text.Trim().Length > 0 ? text.Trim() : null;
        string? data = GameData.FindDataRoot(_sData.Text) ?? Set(_sData.Text), toolbox = Set(_sToolbox.Text), romfs = Set(_sRomfs.Text),
                library = LibraryToSave(Set(_sLibrary.Text), _cfg.ModLibrary, LibraryFolderOk), nup = Set(_sNup.Text);
        // either box takes either kind; a folder holding the romfs is as good as the romfs itself
        if (Directory.Exists(nup)) (romfs, nup) = (nup, null);
        if (romfs != null && RomfsDump.Find(romfs, out _) is { } found) romfs = found.Folder;
        if (library != (Set(_sLibrary.Text) ?? _cfg.ModLibrary)) _sLibrary.Text = library ?? "";   // refused: the box shows the library kept
        bool dataChanged = data != _cfg.DataRoot, toolboxChanged = toolbox != _cfg.ToolboxExe, romfsChanged = romfs != _cfg.GameRomfs,
             libraryChanged = library != _cfg.ModLibrary, nupChanged = nup != _cfg.GameNup;
        // leaving a box without editing it: nothing to save, and nothing to reset (a reset drops the Toolbox watch)
        if (!(dataChanged || toolboxChanged || romfsChanged || libraryChanged || nupChanged)) return;
        _cfg.DataRoot = data; _cfg.ToolboxExe = toolbox; _cfg.GameRomfs = romfs; _cfg.ModLibrary = library; _cfg.GameNup = nup;
        // each setting resets only what is read from it
        if (libraryChanged) { _studio.ResetLibrary(); _selectedMod = null; }
        if (nupChanged || romfsChanged) _studio.ResetVanilla();
        if (romfsChanged && _cfg.GameRomfs != null && !RomfsOk(_cfg.GameRomfs)) Log("Warning: " + RomfsText(_cfg.GameRomfs));
        _cfg.Save();
        if (dataChanged) _studio.ResetGame();
        if (toolboxChanged) { _studio.ResetToolbox(); WatchModForToolbox(); UpdateWorkshopButtons(); }
        Log("Settings saved.");
        RefreshSettings();
        RefreshMods();
        if (libraryChanged) SyncTargetCombos();
        // a dump (or the data to unpack it) set after startup: the catalog was only ever built at startup
        if (nupChanged || romfsChanged || dataChanged) { UpdateWorkshopSteps(); RefreshReadiness(); _ = EnsureCatalog(); _ = SettleDump(); }
        // another game data folder: what was worked out against the old one is worked out again
        if (dataChanged) { _reports.Clear(); QueueAnalysis(_sources.Entries); ApplyFilter(); }
    }
}
