using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// OWNER: C
/// The working mod: the one mod every tab and every drop writes into, shown by "Into:" in the context bar. Stored in _cfg.ModRoot through SetMod / ModWrites.Current, so Schedules and Workshop follow it.
/// Looking at a mod on the Mods tab never changes it. Also the setup entry points (OpenSetup, NeedSetup), the
/// readiness pill and checklist, the welcome card, and the install pill (UI-PROTOTYPE-SPEC.md sections 2 and 5).
///
/// Hooks for part A: call <see cref="FillContextBar"/> once from the constructor with the context bar (it puts the
/// chip and the two pills in it and starts the rest on Shown). Part D: dock <see cref="BuildWelcomeCard"/> at the top
/// of the Mods centre, call SetInstallStatus(InstallStatusNow()) when the plan changes and NoteInstallOutcome after
/// DeployNow.
public sealed partial class MainForm : IIntoList
{
    WorkingModFlow? _flow;
    WorkingModFlow Flow => _flow ??= NewFlow();

    WorkingModFlow NewFlow() => new(() => _studio.Library, () => _cfg.ModRoot, SetWorkingMod)
    {
        AskImported = (m, what) => Confirm.Ask(this, "Imported mod",
                $"You're working on \"{m.Name}\", an imported mod (someone else's package). {what} would change that package.\r\n\r\n" +
                "Write into it anyway (asked once), or choose another mod?", "Write into it", "Choose another mod") switch
            {
                "Write into it" => ImportedAnswer.WriteIntoIt,
                "Choose another mod" => ImportedAnswer.ChooseAnother,
                _ => ImportedAnswer.Cancel,
            },
        Pick = what => PickWorkingMod(what),
        PickNew = (what, name) => PickWorkingMod(what, name),
        Toast = (tone, text, actions) => Toast(tone, text, actions),
        Made = m =>
        {
            RefreshMods();
            Toast(Tone.Good, $"Made \"{m.Name}\": you're working in it now.", new ToastAction("Change mod", () => _ = PickWorkingMod(IntoWhich)));
        },
    };

    /// The mod edits go into, or null ("no mod yet"). A working mod whose folder is gone falls back to none (once,
    /// with a toast).
    internal ModTarget? WorkingMod => Flow.Current();

    /// Raised after the working mod changed (null: none).
    internal event Action<ModTarget?>? WorkingModChanged;

    /// Makes <paramref name="modRoot"/> the working mod (null: none). Part C.
    internal void SetWorkingMod(string? modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot))
        {
            if (_cfg.ModRoot == null) return;
            _cfg.ModRoot = null;
            _cfg.Save();
            RefreshModFiles();
        }
        else
        {
            string before = _cfg.ModRoot ?? "";
            SetMod(modRoot);
            if (string.Equals(before, _cfg.ModRoot, StringComparison.OrdinalIgnoreCase)) return;
        }
        WorkingModNowShown();
    }

    /// What the Into list says over its mods when it is opened to change the working mod.
    internal const string IntoWhich = "Save into which mod?";

    /// The working mod goes to the top of the Into list's recent mods.
    void NoteRecentMod(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || (_cfg.RecentMods.Count > 0 && PathsEqual.Same(_cfg.RecentMods[0], root))) return;
        _cfg.RecentMods.RemoveAll(r => PathsEqual.Same(r, root));
        _cfg.RecentMods.Insert(0, root);
        if (_cfg.RecentMods.Count > 12) _cfg.RecentMods.RemoveRange(12, _cfg.RecentMods.Count - 12);
        _cfg.Save();
    }

    /// The working mod changed (here, or by code that set _cfg.ModRoot itself): the chip, the Workshop's mod list
    /// and the write buttons follow, and WorkingModChanged is raised once.
    void WorkingModNowShown()
    {
        _shownRoot = _cfg.ModRoot;
        NoteRecentMod(_shownRoot);
        var now = string.IsNullOrWhiteSpace(_cfg.ModRoot) ? null : ModWrites.Current(_studio);
        ShowChip(now);
        try { SyncTargetCombos(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        WriteButtonsFollow();
        Gate.RefreshAll();
        WorkingModChanged?.Invoke(now);
    }

    string? _shownRoot;

    /// Makes <paramref name="folder"/> the working mod from a place other than the chip (the Workshop's and Models'
    /// mod box, "Edit in Workshop", "Other folder…"), and says so with Undo: every tab writes into it from now on,
    /// and the chip at the top is easy to miss. Nothing is said when it already was the working mod.
    internal void WorkOnWithNotice(string folder)
    {
        string? before = _cfg.ModRoot;
        string? beforeName = PeekWorkingMod()?.Name;
        SetWorkingMod(folder);
        if (string.Equals(before ?? "", _cfg.ModRoot ?? "", StringComparison.OrdinalIgnoreCase) || PeekWorkingMod() is not { } now) return;
        var (tone, text, actions) = NowWorkingOnToast(now.Name, beforeName, () =>
        {
            SetWorkingMod(before);
            Toast(Tone.Info, PeekWorkingMod() is { } back ? $"Back to working on “{back.Name}”." : "No mod is being worked on again: writes ask which mod.");
        });
        Toast(tone, text, actions);
    }

    /// The toast for a working mod changed away from the chip: what it is now (and was), with Undo.
    internal static (Tone Tone, string Text, ToastAction[] Actions) NowWorkingOnToast(string name, string? previousName, Action undo) =>
        (Tone.Info, $"You're now working on “{name}”{(previousName != null ? $" (it was “{previousName}”)" : "")}: every tab writes into it.", [new ToastAction("Undo", undo)]);

    /// The working mod to write <paramref name="what"/> into. With none, the Into list opens and the pick is returned
    /// (null: closed); with <paramref name="newModName"/> its new-mod box is open with that name, so Enter makes it.
    /// An imported working mod asks once.
    internal Task<ModTarget?> WorkingModOrAsk(string what, string? newModName = null) => Flow.For(what, newModName);

    /// A save button's text naming the working mod: "Save to Malon swap" ("Save to…" with none: it asks).
    internal string WriteLabel(string verb) => WriteLabelFor(verb, PeekWorkingMod()?.Name);

    /// The working mod as it stands, with no side effects (no toast, no save): for labels, and while the window is
    /// being built. <see cref="WorkingMod"/> is the one that notices a folder that has gone.
    ModTarget? PeekWorkingMod()
    {
        try { return !string.IsNullOrWhiteSpace(_cfg.ModRoot) && Directory.Exists(_cfg.ModRoot) ? ModWrites.Current(_studio) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    // ------------------------------------------------------------------ the chip and its menu

    WorkingModChip? _chip;
    ChipMenu? _chipMenu;

    void ShowChip(ModTarget? mod)
    {
        if (_chip == null) return;
        bool imported = mod != null && LibraryModAt(mod.Root) is { IsImported: true };
        _chip.SetMod(mod?.Name, imported);
        Ui.Tip(_chip, mod == null ? "No mod is chosen yet: a save asks which one. Click to choose it now." : $"Your next save goes into \"{mod.Name}\".\r\n{mod.Root}\r\nClick to choose another mod, or make a new one.");
    }

    /// The library mod in <paramref name="root"/> (null: not a library mod).
    LibraryMod? LibraryModAt(string root)
    {
        try { return _studio.Library.Mods.FirstOrDefault(m => PathsEqual.Same(m.Folder, root)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// Opens the chip menu and waits for a pick: the folder of the mod picked or made, or null (closed). Without a
    /// chip on screen (no context bar), today's chooser.
    /// <paramref name="newName"/>: the new-mod box is open, with this name in it. <paramref name="at"/>: the button that
    /// asks, in a window over this one (the list opens there: the bar can't be reached).
    Task<string?> PickWorkingMod(string what, string? newName = null, Control? at = null)
    {
        if (_chip is not { IsHandleCreated: true, Visible: true } chip || chip.FindForm() is not { Visible: true })
            return Task.FromResult(PickOrCreateMod(what) is { } m ? m.Folder : null);
        // one wait per menu: a menu closed by a newer one answers its own wait (null), never the newer one's; the
        // caller carries on after the menu's Closed event, not inside it
        var wait = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        OpenChipMenu(what, picked => wait.TrySetResult(picked), at, newName: newName);
        return wait.Task;
    }

    /// Panels ask for a mod here (ModPicker). From a window over this one the list opens at the button that asks.
    bool IIntoList.AskInto(Control at, string title, Action<ModTarget> chosen)
    {
        if (_chip is not { IsHandleCreated: true, Visible: true }) return false;
        OpenChipMenu(title, picked => { if (picked != null && WorkingMod is { } m) BeginInvoke(() => chosen(m)); }, at.FindForm() == this ? null : at);
        return true;
    }

    /// Opens the Into list under the chip, its right edge on the chip's. <paramref name="why"/>: what a write is waiting
    /// for (said as the list's first line). <paramref name="closed"/> hears what was picked or made when it closes
    /// (null: nothing). <paramref name="anchor"/>: where the list opens (the chip when none is given).
    /// <paramref name="newName"/>: the new-mod box is open, with this name in it.
    void OpenChipMenu(string? why = null, Action<string?>? closed = null, Control? anchor = null, string? newName = null)
    {
        if (_chip == null) { closed?.Invoke(null); return; }
        _chipMenu?.Close();
        List<LibraryMod> mods;
        try { mods = _studio.Library.Mods.ToList(); }
        catch (Exception e) { Toast(Tone.Bad, "Your mod library couldn't be read: " + e.Message); mods = []; }
        // while a write waits for a mod, "no mod" isn't an answer (closing the menu is)
        var menu = _chipMenu = new ChipMenu(mods, _cfg.ModRoot, offerNoMod: why == null, _cfg.RecentMods) { Font = Font };
        if (why != null) menu.Items.Insert(0, new ToolStripLabel(why.Length > 70 ? why[..69] + "…" : why) { ForeColor = Theme.Gold });
        string? chosen = null;
        menu.Picked += m => { chosen = m.Folder; SetWorkingMod(m.Folder); };
        menu.NoModRequested += () => { chosen = null; SetWorkingMod(null); };
        menu.CreateRequested += name =>
        {
            try
            {
                var made = _studio.Library.Create(WorkingModFlow.FreeName(_studio.Library, name));
                chosen = made.Folder;
                SetWorkingMod(made.Folder);
                RefreshMods();
                Toast(Tone.Good, $"Made \"{made.Name}\": you're working in it now.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Toast(Tone.Bad, $"Couldn't make the mod \"{name}\": {e.Message}"); }
        };
        menu.Closed += (_, _) =>
        {
            closed?.Invoke(chosen);
            if (ReferenceEquals(_chipMenu, menu)) _chipMenu = null;
            BeginInvoke(menu.Dispose);
        };
        Theme.Apply(menu);
        var at = anchor ?? _chip;
        if (newName != null) menu.BeginNewMod(WorkingModFlow.FreeName(_studio.Library, newName));
        void Place() => menu.Show(at, new Point(at.Width, at.Height), ToolStripDropDownDirection.BelowLeft);
        menu.Reopened += Place;   // it grew: its right edge stays on the pill's
        Place();
        if (menu.NameBox is { } box) { box.Focus(); box.SelectAll(); }
    }

    // ------------------------------------------------------------------ write buttons that name the working mod

    WriteButtons? _writeButtons;
    WriteButtons WriteButtonList => _writeButtons ??= new WriteButtons(() => PeekWorkingMod()?.Name);

    /// <paramref name="b"/>'s text becomes "<verb> to <working mod>" and follows the chip.
    Button NamesWorkingMod(Button b, string verb) => WriteButtonList.Add(b, verb);

    void WriteButtonsFollow() => WriteButtonList.Follow();

    // ------------------------------------------------------------------ setup: the readiness pill, its drop-down, the Settings card, the welcome card

    StatusPill? _readyPill, _installPill;
    SetupDropDown? _setupDrop;
    ReadinessPanel? _setupCardPanel;
    WelcomeCard? _welcome;
    IReadOnlyList<ReadinessRow> _readiness = [];
    string? _gameUpdate;
    bool _wasReady;
    readonly System.Windows.Forms.Timer _readyHide = new() { Interval = 4000 };

    /// Opens the setup drop-down (the readiness pill), at <paramref name="item"/>'s row, flashing it. Part C.
    /// Without the pill on screen: Settings, at the Setup card.
    internal void OpenSetup(SetupItem? item = null)
    {
        RefreshReadiness();
        var pill = _readyPill;
        if (WhereSetupOpens(pill is { IsHandleCreated: true } && pill.FindForm() is { Visible: true }) == SetupWhere.DropDown)
        {
            _readyHide.Stop();
            pill!.Visible = true;
            pill.Flash();
            _setupDrop ??= NewSetupDrop();
            FillSetup(_setupDrop.Panel);
            _setupDrop.WorkingArea = Screen.FromControl(pill).WorkingArea;   // it sizes itself as it opens
            // the frame is themed once, and again after a theme change (the rows are themed as they are made)
            if (_setupDropThemed != _setupThemeGen) { Theme.Apply(_setupDrop.Frame); _setupDropThemed = _setupThemeGen; }
            // under the pill, its right edge on the pill's
            _setupDrop.Show(pill, new Point(pill.Width - _setupDrop.FitWidth, pill.Height));
            if (item is { } i) _setupDrop.Panel.Flash(i);
            return;
        }
        ShowTab("Settings");
        if (item is { } at) _setupCardPanel?.Flash(at);
    }

    /// Says something needs setting up first: a Warn toast with [Set it up], which opens that row. Replaces the
    /// "…in Settings first" messages. Part C.
    internal void NeedSetup(SetupItem item, string why)
    {
        var (tone, text, action) = NeedSetupToast(item, why, i => OpenSetup(i));
        Toast(tone, text, action);
    }

    SetupDropDown NewSetupDrop()
    {
        var d = new SetupDropDown(Font);
        d.Panel.ActionClicked += SetupClicked;
        return d;
    }

    /// Whether the welcome card is shown: not once it was closed with Done, and not to someone whose setup was
    /// already complete before the card existed (they updated from an older version).
    internal static bool ShowWelcome(StudioConfig cfg, IReadOnlyList<ReadinessRow> rows) =>
        !cfg.WelcomeSeen && !rows.All(r => r.Done || r.Optional);

    /// The first-run card for the Mods centre (part D docks it Top above the preview), or null once it was closed
    /// with Done.
    internal Control? BuildWelcomeCard()
    {
        if (_cfg.WelcomeSeen) return null;
        if (!ShowWelcome(_cfg, Readiness.Compute(_cfg, Detected(), null, _gameUpdate)))
        {
            _cfg.WelcomeSeen = true;   // set up before the welcome card existed: nothing to welcome them to
            _cfg.Save();
            return null;
        }
        if (_welcome is { IsDisposed: false }) return _welcome;
        var card = _welcome = new WelcomeCard { Font = Font };
        card.Checklist.ActionClicked += SetupClicked;
        card.Done += () =>
        {
            _cfg.WelcomeSeen = true;
            _cfg.Save();
            card.Visible = false;
            card.Parent?.Controls.Remove(card);
            _welcome = null;
            BeginInvoke(card.Dispose);
            RefreshReadiness(force: true);   // the pill stays until setup is complete
        };
        FillSetup(card.Checklist);
        return card;
    }

    /// The Settings tab's "Setup" card (built by BuildSettingsTab).
    Control BuildSetupCard()
    {
        var card = Card("Setup", "What the studio needs, and what it found. Every \"set it up\" message opens its row here.");
        var panel = _setupCardPanel = new ReadinessPanel { Dock = DockStyle.Top, AutoSize = true, Font = Font };
        panel.ActionClicked += SetupClicked;
        card.Body.Controls.Add(panel);
        // filled when the Settings page is first shown, not while the window is built: the checklist probes the
        // emulators' folders and every path in the settings (perf item 5); RefreshReadiness fills it from then on
        void FirstShown(object? s, EventArgs e) { panel.HandleCreated -= FirstShown; FillSetup(panel); }
        panel.HandleCreated += FirstShown;
        return card;
    }

    IReadOnlyList<DeployTarget> _detected = [];
    long _detectedAt;
    // looked for on the first call and after anything that may have changed it (a flag: "never" used to be
    // long.MinValue, and TickCount64 - long.MinValue overflowed to a negative number, so nothing was ever looked for)
    bool _detectStale = true;

    bool _recompScanAllowed;

    /// Lets the PC-recomp drive scan start (after startup's catalog load, or at once when Setup/Settings need it),
    /// and looks again so what it finds is shown.
    void AllowRecompScan()
    {
        if (_recompScanAllowed) return;
        _recompScanAllowed = true;
        _detectStale = true;
        // the startup look for every emulator and recomp (MainForm.Autoscan.cs): on the window's next idle moment, in
        // the background, below the window's priority. Started first, so the recomps' look it shares is its own.
        StartTargetLookWhenIdle();
        if (IsHandleCreated && !IsDisposed) RefreshReadiness();
    }

    /// The emulators found by name (looked for again at most every 10 s). <paramref name="scan"/>: the caller shows
    /// PC recomps now (Setup, Settings), so their drive scan starts even if startup hasn't let it yet.
    IReadOnlyList<DeployTarget> Detected(bool scan = false)
    {
        if (scan && !_recompScanAllowed) { _recompScanAllowed = true; _detectStale = true; }
        long now = Environment.TickCount64;
        if (_detectStale || now - _detectedAt > 10_000)
        {
            // emulators by name, plus PC recomps (Ocarina Reborn) once their background drive scan has found them
            try { _detected = DeployTarget.Detect().Concat(RecompTargets.Cached ?? []).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _detected = []; }
            if (RecompTargets.Cached == null && _recompScanAllowed) _ = RecompTargets.ScanAsync().ContinueWith(_ => { _detectStale = true; UI(() => RefreshReadiness()); }, TaskScheduler.Default);
            _detectedAt = now;
            _detectStale = false;
        }
        return _detected;
    }

    void FillSetup(ReadinessPanel panel)
    {
        var notAdded = NotYetAdded(_cfg, Detected());
        // targets that are there but off (the startup look adds what it finds off): "Switch on Lichii"
        var off = _cfg.Targets.Where(t => !t.Enabled).ToList();
        if (_readiness.Count == 0) _readiness = Readiness.Compute(_cfg, Detected(), null, _gameUpdate);
        // the rows are made again only when they (or their buttons, or the theme) changed since this checklist was last
        // filled: the setup drop-down rebuilt and re-themed every row on each opening (~0.1–0.2 s)
        var actions = _readiness.ToDictionary(r => r, r => Actions(r));
        IReadOnlyList<ReadinessAction> Actions(ReadinessRow r) => Readiness.ActionsFor(r, notAdded, off) is var a && panel == _setupCardPanel ? Readiness.InSettings(r, a) : a;
        if (!_setupThemeHooked) { _setupThemeHooked = true; OnTheme(() => _setupThemeGen++); }
        string key = _setupThemeGen + "\n" + string.Join("\n", _readiness.Select(r => r + " » " + string.Join(" | ", actions[r])));
        if (panel.Controls.Count > 0 && _setupFilled.TryGetValue(panel, out var was) && was == key) return;
        panel.SetRows(_readiness, r => actions.TryGetValue(r, out var a) ? a : Actions(r));
        Theme.Apply(panel);
        _setupFilled.AddOrUpdate(panel, key);
    }

    /// What each checklist was last filled with (FillSetup).
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReadinessPanel, string> _setupFilled = new();
    int _setupThemeGen;
    int _setupDropThemed = -1;
    bool _setupThemeHooked;

    /// Works the checklist out again; the pill and every open checklist follow when it changed.
    void RefreshReadiness(bool force = false)
    {
        if (IsDisposed) return;
        var rows = Readiness.Compute(_cfg, Detected(), null, _gameUpdate);
        bool changed = force || !rows.SequenceEqual(_readiness);
        _readiness = rows;
        if (changed)
        {
            foreach (var p in new[] { _setupCardPanel, _welcome?.Checklist, _setupDrop is { Visible: true } d ? d.Panel : null })
                // the Settings card fills itself when its page is first shown (BuildSetupCard)
                if (p is { IsDisposed: false } && (p != _setupCardPanel || p.IsHandleCreated)) FillSetup(p);
        }
        ShowReadyPill();
    }

    /// "Setup 2/4 ▾" (Warn) while something required is missing; "✓ Ready" for 4 s when it is all done, then hidden.
    void ShowReadyPill()
    {
        if (_readyPill == null) return;
        bool ready = Readiness.IsReady(_readiness);
        _readyPill.Text = Readiness.PillText(_readiness);
        _readyPill.Tone = ready ? Tone.Good : Tone.Warn;
        Ui.Tip(_readyPill, ready ? "Everything the studio needs is set up." : "Some setup is still missing. Click to see what, and set it up.");
        if (!ready) { _readyHide.Stop(); _readyPill.Visible = true; }
        else if (!_wasReady) { _readyPill.Visible = true; _readyHide.Stop(); _readyHide.Start(); }
        else if (!_readyHide.Enabled && !(_setupDrop?.Visible ?? false)) _readyPill.Visible = false;
        _wasReady = ready;
    }

    void SetupClicked(ReadinessRow row, ReadinessAction action)
    {
        _setupDrop?.Close();
        if (action.Verb == ReadinessVerb.ShowSetting)
        {
            // focused, its box scrolls into view
            (row.Item switch { SetupItem.GameDump => _sRomfs.TextLength > 0 || _sNup.TextLength == 0 ? _sRomfs : _sNup, SetupItem.SizeTable => _sData, SetupItem.Library => _sLibrary, _ => _sToolbox }).Focus();
            return;
        }
        // a dump set here is set (the catalog starts, the row shows a meter) but not opened: the user stays on the
        // welcome card, the Setup card or the page under the pill. The Workshop's own buttons open it.
        _ = Detected(scan: true);   // the Setup card lists PC recomps: their drive scan may start now
        SetupActions.Run(row, action, new SetupHost(this), null, openDump: false);
        _detectStale = true;
        RefreshReadiness();
    }

    /// The checklist's buttons, carried out in the window.
    sealed class SetupHost(MainForm f) : ISetupHost
    {
        public StudioConfig Config => f._cfg;
        public string? PickFile(string title, string filter) => f.PickFile(filter);
        public string? PickFolder(string title, string? start) => f.PickFolder(title, start);
        public bool Confirm(string title, string text, string verb) => Shell2.Confirm.Ask(f, title, text, verb) == verb;
        public bool LibraryOk(string folder) => f.LibraryFolderOk(folder);
        public void OpenDump(string path) { f._nupPath.Text = path; f.ShowTab("Files", "Workshop"); _ = f.OpenNup(); }
        public void OpenGameUpdate() => f.OpenGameUpdate();
        public void Say(Tone tone, string text) => f.Toast(tone, text);

        public void Install(SetupItem item)
        {
            if (item == SetupItem.SizeTable) _ = Run(f.InstallOrUpdateRestbl);
            else if (item == SetupItem.Toolbox) _ = Run(f.InstallOrUpdateToolbox);
            async Task Run(Func<Task> install) { await f.RunToolJob(install); f.RefreshReadiness(); Gate.RefreshAll(); }
        }

        public void Changed(SetupItem item)
        {
            f._cfg.Save();
            switch (item)
            {
                case SetupItem.GameDump:
                    // the Workshop's path box shows it too, ready for its own buttons (a dump open there stays open)
                    if (f._nup == null) f._nupPath.Text = f.WorkshopDump() ?? "";
                    f.GameDumpChanged();   // the catalog, previews and the clash check read it (the row shows a meter while it is read)
                    break;
                case SetupItem.SizeTable:
                    f._studio.ResetGame(); f._reports.Clear(); f.QueueAnalysis(f._sources.Entries); f.ApplyFilter();
                    f.RefreshSettings(); f.UpdateWorkshopSteps(); f.RefreshMods(); _ = f.EnsureCatalog();
                    break;
                case SetupItem.Library:
                    f._studio.ResetLibrary(); f._selectedMod = null; f.RefreshSettings(); f.RefreshMods(); f.SyncTargetCombos();
                    break;
                case SetupItem.Emulator:
                    f.RefreshTargets(); f.RefreshMods(); f.RefreshReadiness();
                    break;
                case SetupItem.Toolbox:
                    f._studio.ResetToolbox(); f.WatchModForToolbox(); f.UpdateWorkshopButtons(); f.RefreshSettings();
                    break;
            }
            f.Log($"Setup: {item} set.");
        }
    }

    // ------------------------------------------------------------------ the Install button

    InstallStatus _installStatus = new(InstallState.Checking);
    bool _installFailed;
    string? _installFailWhy;
    bool _wasInstalling;

    /// The Install button's state (fed from the install plan; the window's timer also works it out).
    internal void SetInstallStatus(InstallStatus status)
    {
        _installStatus = status;
        if (_installPill == null) return;
        _installPill.Text = status.PillText;
        _installPill.Tone = status.PillTone;
        _installPill.Look = status.PillLook;
        _installPill.StopShown = status.InstallsIn != null;
        if (_chip != null) _chip.Locked = status.State == InstallState.Installing;   // the mod can't be changed under an install
        _installPill.Busy = status.State == InstallState.Installing;
        _installPill.AccessibleRole = status.ClickOpensMenu ? AccessibleRole.ButtonDropDown : AccessibleRole.PushButton;
        Ui.Tip(_installPill, PillTip(status, _waiting));
    }

    /// The install pill's state from what the window knows now (the targets, the emulators found, the install plan
    /// worked out in the background, a running install, the last install's outcome).
    internal InstallStatus InstallStatusNow()
    {
        int on = _cfg.Targets.Count(t => t.Enabled);
        // a target that is there but off (the startup look adds what it finds off): "Switch on Lichii to install"
        string? off = on == 0 ? TargetAutoscan.SuggestedOff(_cfg)?.Name : null;
        // an install waiting for a write into a mod to finish shows as on its way (X-B2)
        bool installing = _jobs.IsRunning(InstallJob) || _jobs.IsQueued(InstallJob) || _studio.Installing || _writes.InstallWaiting;
        return InstallStatus.From(on, _waiting?.Count ?? 0, installing, _installFailed, _planError ?? (_installFailed ? _installFailWhy : null), _waiting == null && _planError == null, off, _behind)
            .CountingDown(_countdown, _waiting?.Count ?? 0);
    }

    /// How the last install ended (part D calls this after DeployNow). A failure turns the pill to "Install failed ·
    /// Retry" with a Bad toast, until the next install.
    internal void NoteInstallOutcome(JobOutcome outcome, string? why = null)
    {
        _installFailed = outcome == JobOutcome.Failed;
        _installFailWhy = _installFailed ? why : null;
        if (_installFailed) Toast(Tone.Bad, "The install didn't finish" + (why != null ? ": " + why : "."), new ToastAction("Retry", () => _ = DeployNow()), new ToastAction("Details", () => OpenActivity(InstallJob)));
        SetInstallStatus(InstallStatusNow());
    }

    /// What a click on the install pill does in each state. Every state does something: while it says
    /// "Checking…" (the first plan since start-up isn't worked out yet) a click installs as soon as the check is
    /// done, which is what Ctrl+I does in any state (Install checks first).
    internal enum PillClick { Nothing, OpenSetup, Install, Retry, Menu, InstallWhenChecked, SwitchOnAndInstall }

    internal static PillClick PillClickFor(InstallState state) => state switch
    {
        InstallState.NoTarget => PillClick.OpenSetup,
        InstallState.SwitchOn => PillClick.SwitchOnAndInstall,
        InstallState.Waiting => PillClick.Install,
        InstallState.Failed => PillClick.Retry,
        InstallState.UpToDate or InstallState.Installing => PillClick.Menu,
        InstallState.Checking => PillClick.InstallWhenChecked,
        _ => PillClick.Nothing,
    };

    /// The pill's tooltip: what the state means (InstallStatus.Tip), and for "Checking…" what a click does.
    internal static string PillTip(InstallStatus status, IReadOnlyList<string>? waiting)
    {
        string tip = status.Tip(waiting);
        return status.State == InstallState.Checking ? tip + " Click to install as soon as that's done." : tip;
    }

    async Task InstallPillClicked()
    {
        var s = InstallStatusNow();
        if (s.InstallsIn != null) { Countdown.InstallNow(); return; }   // counting down: now
        switch (PillClickFor(s.State))
        {
            case PillClick.OpenSetup:
                OpenSetup(SetupItem.Emulator);
                break;
            case PillClick.SwitchOnAndInstall:
                if (TargetAutoscan.SuggestedOff(_cfg) is not { } off) { OpenSetup(SetupItem.Emulator); break; }
                SetupActions.Run(new ReadinessAction($"Switch on {off.Name}", ReadinessVerb.SwitchOn, off.Path), new SetupHost(this));
                RefreshReadiness();
                if (_cfg.Targets.Any(t => t.Enabled)) await InstallClicked();
                break;
            case PillClick.Install:
                await InstallClicked();
                break;
            case PillClick.Retry:
                _installFailed = false;
                await DeployNow();
                break;
            case PillClick.Menu:
                ShowInstallMenu();
                break;
            case PillClick.InstallWhenChecked:
                // still working out what the emulator needs: Install checks first (as Ctrl+I does), then installs
                // what is waiting; the pill shows "Installing…" while it runs
                Toast(Tone.Info, "Still working out what your emulator needs: it installs as soon as that's done.");
                await InstallClicked();
                break;
        }
        SetInstallStatus(InstallStatusNow());
    }

    /// Up to date or installing: where it installs, Install again, the folder, Emulators….
    void ShowInstallMenu()
    {
        if (_installPill == null) return;
        var menu = new ContextMenuStrip { Font = Font, ShowImageMargin = false };
        menu.Items.Add(new ToolStripLabel("Installs to:") { ForeColor = Theme.Muted });
        var on = _cfg.Targets.Where(t => t.Enabled).ToList();
        foreach (var t in on)
        {
            var target = t;
            menu.Items.Add($"✓ {t.Name}   {t.Path}", null, (_, _) => OpenFolder(target.Path));
        }
        if (on.Count == 0) menu.Items.Add(new ToolStripLabel("nowhere yet") { ForeColor = Theme.Warn });
        menu.Items.Add(new ToolStripSeparator());
        var again = menu.Items.Add("Install again (rebuilds the size table)", null, async (_, _) => await DeployNow(forceSizeTable: true));
        again.Enabled = !_jobs.IsRunning(InstallJob);
        again.ToolTipText = again.Enabled ? "Installs every mod that is on again, with a fresh merged RESTBL." : "An install is running.";
        if (on.FirstOrDefault() is { } first) menu.Items.Add("Open install folder", null, (_, _) => OpenFolder(first.Path));
        menu.Items.Add("Emulators…", null, (_, _) => OpenSetup(SetupItem.Emulator));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        Theme.Apply(menu);
        menu.Show(_installPill, new Point(_installPill.Width - menu.PreferredSize.Width, _installPill.Height));
    }

    void OpenFolder(string path)
    {
        // never makes the folder: an install folder can be inside a real emulator's folder
        if (!Directory.Exists(path)) { Toast(Tone.Info, $"{path} isn't there yet: the first install makes it."); return; }
        try { System.Diagnostics.Process.Start("explorer.exe", path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Toast(Tone.Bad, $"Couldn't open {path}: {e.Message}"); }
    }

    // ------------------------------------------------------------------ the context bar

    readonly System.Windows.Forms.Timer _shellTimer = new() { Interval = 500 };
    int _shellTicks;

    /// Called once, from the constructor, with the bar docked under the header: Refresh and the where-you-are line at
    /// the left; at the right Guide, "Into: <mod>", Install, and Setup at the far end. Starts the rest when the window is shown.
    internal void FillContextBar(ContextBar bar)
    {
        _chip = new WorkingModChip { Font = Font, AutoSize = true };
        _chip.MenuRequested += () => OpenChipMenu();
        if (_tabs != null) InitTabRefresh(_tabs);   // ↻ Refresh, at the left end (MainForm.TabRefresh.cs)
        _readyPill = new StatusPill { Font = Font, AutoSize = true, Tone = Tone.Warn, Text = "Setup ▾", AccessibleRole = AccessibleRole.ButtonDropDown };
        _readyPill.Click += (_, _) => { if (_setupDrop is { Visible: true } d) d.Close(); else OpenSetup(); };
        _installPill = new StatusPill { Font = Font, AutoSize = true, Text = "Checking…" };
        _installPill.Click += async (_, _) => await InstallPillClicked();
        bar.AddRight(_readyPill);
        _installPill.StopClicked += () => { if (Countdown.Cancel()) CountdownCancelled(); };
        Countdown.Changed += () => { if (!IsDisposed) SetInstallStatus(InstallStatusNow()); };
        bar.AddRight(_installPill);
        bar.AddRight(_chip);
        bar.GivesWay = _chip;
        AddGuidePill(bar);   // ✦ Guide, left of Into (Guide\MainForm.Guide.cs)
        _readyHide.Tick += (_, _) =>
        {
            _readyHide.Stop();
            if (Readiness.IsReady(_readiness) && !(_setupDrop?.Visible ?? false) && _readyPill != null) _readyPill.Visible = false;
        };
        _shellTimer.Tick += (_, _) => ShellTick();
        // Ctrl+I installs (the Install button left the Mods page). Integration: through part A's shortcut table, so
        // it works wherever the focus is (a text box would otherwise take Ctrl+I as a Tab)
        AddShortcut(Keys.Control | Keys.I, () => _ = InstallClicked());
        Shown += (_, _) => ShellShown();
        void Repaint() { _chip?.Invalidate(); _readyPill?.Invalidate(); _installPill?.Invalidate(); _setupDrop?.Frame.Invalidate(); }
        OnTheme(Repaint);
        FormClosed += (_, _) => { _shellTimer.Stop(); _shellTimer.Dispose(); _readyHide.Dispose(); };
        // built in the constructor: only looks (a working mod whose folder is gone is said once the window is shown)
        ShowChip(PeekWorkingMod());
        _shownRoot = _cfg.ModRoot;
    }

    void ShellShown()
    {
        // a working mod whose folder is gone says so once, and the chip shows "no mod yet"
        ShowChip(WorkingMod);
        RefreshReadiness(force: true);
        SetInstallStatus(InstallStatusNow());
        _shellTimer.Start();
        _ = LookForGameUpdate();
    }

    /// Every half second: the chip follows _cfg.ModRoot (code that sets it directly), the install pill follows the
    /// plan and the jobs, the dump row's meter follows the catalog; the checklist every 3 s (paths can appear or go).
    void ShellTick()
    {
        if (IsDisposed) return;
        if (!string.Equals(_shownRoot, _cfg.ModRoot, StringComparison.OrdinalIgnoreCase)) WorkingModNowShown();
        bool installing = _jobs.IsRunning(InstallJob) || _jobs.IsQueued(InstallJob) || _studio.Installing;
        if (installing && !_wasInstalling) _installFailed = false;   // a new install: the old failure is history
        _wasInstalling = installing;
        var s = InstallStatusNow();
        if (s != _installStatus || _installPill?.Text != s.PillText) SetInstallStatus(s);
        if (_installPill is { Busy: true } p && _jobs.Running.FirstOrDefault(j => j.Key == InstallJob) is { } job) p.Progress = job.Progress.Fraction;
        foreach (var panel in new[] { _setupCardPanel, _welcome?.Checklist, _setupDrop?.Panel })
            panel?.SetBusy(SetupItem.GameDump, _catalogRuns is { Running: true });
        if (++_shellTicks % 6 == 0) RefreshReadiness();
    }

    /// Looks (once, in the background) for a game dump newer than the size-table data: the checklist then gets its
    /// Game update row, and the pill comes back.
    async Task LookForGameUpdate()
    {
        if (!_studio.HasGame || GameFiles.Of(_cfg) == null) return;
        var life = Life;
        try
        {
            string? found = await Throttle.Background(() =>
            {
                using var svc = new GameUpdateService(_studio);
                var st = svc.Detect();
                return st.Newer ? OotModStudio.Restbl.GameData.VersionName(st.Highest) : null;
            }, life);
            if (IsDisposed || life.IsCancellationRequested || found == _gameUpdate) return;
            _gameUpdate = found;
            RefreshReadiness(force: true);
            if (found != null) Toast(Tone.Info, $"Your game dump has version {found}: check your mods for the update.", new ToastAction("Set it up", () => OpenSetup(SetupItem.GameUpdate)));
        }
        catch (OperationCanceledException) { }   // the window closed
        catch (Exception e) { if (!life.IsCancellationRequested) Log("Couldn't check for a game update: " + e.Message); }
    }

    // ------------------------------------------------------------------ drops, Workshop gates, the Advanced fold (pure parts)

    /// The drop hint for one dropped item of <paramref name="kind"/> (Kind()), naming where it goes.
    internal static string DropHintFor(string kind, string? workingMod) => kind switch
    {
        "folder" or "zip" => "Drop to import as a new mod",
        "nup" => "Drop to open the game dump",
        "model" or "texture" => workingMod != null ? $"Drop to add to {workingMod}" : "Drop to add to a mod (you choose which)",
        "source-model" => "Drop to open it in the import screen",
        "image" => workingMod != null ? $"Drop to add it to {workingMod} as the game texture of its name" : "Drop to add it to a mod as the game texture of its name (you choose which)",
        "animation" => "Drop to import the animation (or convert it to FBX / Blend)",
        "3ds" => "Drop to open it in the 3DS mode",
        _ => "Drop to import",
    };

    /// Workshop Step 3 (edit) and Step 4 (size table) as gates: why a button is off, and the link that fixes it.
    internal static (GateState Edit, GateState Check) WorkshopGates(bool haveData, bool haveToolbox, bool haveMod, Action<SetupItem> setup, Action pickMod)
    {
        var why = WorkshopWhy(haveData, haveToolbox, haveMod);
        var edit = !haveMod ? GateState.Closed(why.EditWhy, "Choose a mod", pickMod)
            : !haveToolbox ? GateState.Closed(why.EditWhy, "Set it up", () => setup(SetupItem.Toolbox))
            : GateState.Ready;
        var check = !haveData ? GateState.Closed(why.CheckWhy, "Set it up", () => setup(SetupItem.SizeTable)) : GateState.Ready;
        return (edit, check);
    }

    /// Workshop Step 4's size-table details list: shown while the Advanced fold is open, and Check opens the fold,
    /// so its results are always on screen (the list is where Check puts them).
    internal static void SizeTableDetails(Fold fold, Control entries, Button check)
    {
        void Follow() => entries.Visible = fold.Open;
        fold.Toggled += Follow;
        Follow();
        check.Click += (_, _) =>
        {
            if (!fold.Open) fold.Open = true;
            entries.Visible = true;
        };
    }

    /// A save button's text: "Save to Malon swap", or "Save to…" with no working mod (the click then asks).
    internal static string WriteLabelFor(string verb, string? modName) => modName != null ? $"{verb} to {modName}" : verb + " to…";

    /// Where OpenSetup goes: the readiness pill's drop-down when the pill is on screen, else Settings › Setup.
    internal enum SetupWhere { DropDown, SettingsCard }

    internal static SetupWhere WhereSetupOpens(bool pillOnScreen) => pillOnScreen ? SetupWhere.DropDown : SetupWhere.SettingsCard;

    /// The toast NeedSetup shows: Warn, the reason, and [Set it up], which opens that row.
    internal static (Tone Tone, string Text, ToastAction Action) NeedSetupToast(SetupItem item, string why, Action<SetupItem> open) =>
        (Tone.Warn, why, new ToastAction("Set it up", () => open(item)));

    /// Workshop Step 1's typed path: set as the game dump and opened in one step, like "Choose romfs…".
    internal static void UseTypedDump(ISetupHost host, string typed)
    {
        string path = typed.Trim().Trim('"').Trim();
        if (Readiness.IsDir(path)) { SetupActions.SetRomfs(host, path); return; }
        if (!Readiness.IsFile(path))
        {
            host.Say(Tone.Warn, path.Length == 0 ? "Type the path of your game dump first, or use \"Choose romfs…\"." : $"There's nothing at {path}. Check the path, or use \"Choose romfs…\".");
            return;
        }
        SetupActions.SetDump(host, path);
    }

    /// The expert tools (decision 6) behind a fold titled "Advanced", folded until opened.
    internal static Fold AdvancedFold(string key, params Control[] tools)
    {
        // the header draws Title (Text drew nothing), and the tools go in the Body that folds: added to the fold itself
        // they were docked over the header and cut to its height (no "Advanced" header, Re-apply cut at 144 dpi)
        var fold = new Fold { Key = key, Title = "Advanced", Text = "Advanced", Dock = DockStyle.Top, Open = false };
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        row.Controls.AddRange(tools);
        fold.Body.Controls.Add(row);
        // open: as tall as the tools need at the fold's width (they wrap when it is narrow)
        fold.OpenHeight = () => row.GetPreferredSize(new Size(Math.Max(1, fold.Width), 0)).Height;
        return fold;
    }
}

/// What to do when the working mod is someone else's package.
internal enum ImportedAnswer { Cancel, WriteIntoIt, ChooseAnother }

/// The working mod's rules, apart from the window so they can be tested: a personal working mod is used with no
/// question; none asks through the Into list (with a name given, its new-mod box is filled in); an imported one asks once per mod; a folder that is gone falls back to none, said once.
internal sealed class WorkingModFlow(Func<ModLibrary> library, Func<string?> getRoot, Action<string?> setRoot)
{
    readonly HashSet<string> _importedOk = new(StringComparer.OrdinalIgnoreCase);
    string? _saidGone;

    /// Asks about writing into an imported mod (the mod, what would be written).
    public Func<LibraryMod, string, ImportedAnswer>? AskImported { get; set; }
    /// Opens the Into list (what is waiting): the folder picked or made, or null.
    public Func<string, Task<string?>>? Pick { get; set; }
    /// The same with its new-mod box open and this name in it. Without one, a mod of that name is made at once.
    public Func<string, string, Task<string?>>? PickNew { get; set; }
    public Action<Tone, string, ToastAction[]>? Toast { get; set; }
    /// A mod was made for a write (newModName).
    public Action<LibraryMod>? Made { get; set; }

    static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    /// The working mod, or null. A folder that isn't there any more is let go (the root is cleared) with one toast.
    public ModTarget? Current()
    {
        string? root = getRoot();
        if (string.IsNullOrWhiteSpace(root)) return null;
        string full;
        try { full = Full(root); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { setRoot(null); return null; }
        if (!Directory.Exists(full))
        {
            string name = Path.GetFileName(full);
            if (!string.Equals(_saidGone, full, StringComparison.OrdinalIgnoreCase))
            {
                _saidGone = full;
                Toast?.Invoke(Tone.Warn, $"\"{name}\" isn't there any more (moved or deleted), so no mod is being worked on.", []);
            }
            setRoot(null);
            return null;
        }
        var lib = TryLibrary();
        var m = lib?.Mods.FirstOrDefault(x => Full(x.Folder).Equals(full, StringComparison.OrdinalIgnoreCase));
        return new ModTarget(m?.Name ?? Path.GetFileName(full), full);
    }

    ModLibrary? TryLibrary() { try { return library(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; } }

    /// The mod to write <paramref name="what"/> into (null: the user backed out).
    public async Task<ModTarget?> For(string what, string? newModName = null)
    {
        if (Current() is { } cur)
        {
            var lib = TryLibrary();
            var m = lib?.Mods.FirstOrDefault(x => Full(x.Folder).Equals(cur.Root, StringComparison.OrdinalIgnoreCase));
            if (m is not { IsImported: true } || _importedOk.Contains(cur.Root)) return cur;
            switch (AskImported?.Invoke(m, what) ?? ImportedAnswer.WriteIntoIt)
            {
                case ImportedAnswer.WriteIntoIt: _importedOk.Add(cur.Root); return cur;
                case ImportedAnswer.Cancel: return null;
            }
            // choose another: a new mod when a name was given, else the menu
        }
        if (!string.IsNullOrWhiteSpace(newModName) && TryLibrary() is { } l)
        {
            if (PickNew != null)
            {
                string? chosen = await PickNew(what, newModName.Trim());
                if (string.IsNullOrWhiteSpace(chosen)) return null;
                setRoot(chosen);
                return Current();
            }
            var made = l.Create(FreeName(l, newModName.Trim()));
            setRoot(made.Folder);
            Made?.Invoke(made);
            return new ModTarget(made.Name, Full(made.Folder));
        }
        if (Pick == null) return null;
        string? picked = await Pick(what);
        if (string.IsNullOrWhiteSpace(picked)) return null;
        setRoot(picked);
        return Current();
    }

    /// <paramref name="name"/>, or "<name> 2", "<name> 3"… when a mod (or folder) has it already.
    public static string FreeName(ModLibrary lib, string name)
    {
        bool Taken(string n) => lib.Mods.Any(m => m.Name.Equals(ModLibrary.SafeName(n), StringComparison.OrdinalIgnoreCase)) || Directory.Exists(Path.Combine(lib.Root, ModLibrary.SafeName(n)));
        if (!Taken(name)) return name;
        for (int i = 2; ; i++) if (!Taken($"{name} {i}")) return $"{name} {i}";
    }
}

/// Write buttons whose text names the working mod ("Save to Malon swap") and follows it.
internal sealed class WriteButtons(Func<string?> name)
{
    readonly List<(Button Button, string Verb)> _buttons = [];

    /// The buttons still followed.
    public int Count => _buttons.Count;

    /// <paramref name="b"/>'s text becomes "<verb> to <working mod>" and follows it.
    public Button Add(Button b, string verb)
    {
        _buttons.Add((b, verb));
        b.Text = MainForm.WriteLabelFor(verb, name());
        return b;
    }

    /// The working mod changed: every button says so. Buttons that are gone are let go.
    public void Follow()
    {
        _buttons.RemoveAll(w => w.Button.IsDisposed);
        string? now = name();
        foreach (var (b, verb) in _buttons) { string t = MainForm.WriteLabelFor(verb, now); if (b.Text != t) b.Text = t; }
    }
}
