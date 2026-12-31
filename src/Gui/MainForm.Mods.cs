using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

public sealed partial class MainForm
{
    // ================================================================== Mods tab (mod manager)
    readonly Panel _modDetails = new() { Dock = DockStyle.Right, Width = 520, Padding = new Padding(10), AutoScroll = true };
    LibraryMod? _selectedMod;

    readonly PreviewFrame _modPreview = new() { Title = "No mod selected", Description = "Pick a mod on the left to see what it changes.", Hints = "Drag: rotate   ·   Right-drag: pan   ·   Wheel: zoom   ·   F: frame" };

    /// The Mods tab (UI-PROTOTYPE-SPEC.md section 3).
    TabPage BuildModsTab()
    {
        _keptClashes.Attach(_cfg);   // Keep both / Keep as is / Let “B” win, remembered across restarts
        return BuildModsTabNew();
    }

    /// The Mods preview's model picker: ‹ [model ▾] › n of N over the display switches (MainForm.Preview.cs loads the pick).
    readonly ModModelPicker _modModelPicker = new();

    void ShowModPreview(LibraryMod? m)
    {
        if (m == null) { _modPreview.Title = "No mod selected"; _modPreview.Description = "Pick a mod on the left to see what it changes."; return; }
        _modPreview.Title = m.Info.Name;
        // the shown model first (a long "Changes …" line would push it out of the caption's three lines)
        bool named = _modShown != null && _modShownFor == m.Name;
        _modPreview.Description = (named ? ShownModelLine(_modShown!, _modShownStats) + "\n" : "") + ModSummary(m);
        SyncModParts(m);   // the Details' Parts list is the shown model's (MainForm.ModParts.cs)
    }

    /// The picker under the Mods preview's caption: a pick is remembered for the mod (this session) and shown.
    void WireModModelPicker()
    {
        _modModelPicker.Picked += c =>
        {
            if (_modPickerMod is not { } m) return;
            _modModelPicks[m.Name] = c.RomfsPath;
            if (_selectedMod?.Name == m.Name) _ = ShowModModel(m, c);
        };
        // the frame keeps its oval and caption clear of the row: laid out again when it shows, hides or resizes
        void Refit() { _modPreview.PerformLayout(); _modPreview.Invalidate(); }
        _modModelPicker.VisibleChanged += (_, _) => Refit();
        _modModelPicker.SizeChanged += (_, _) => Refit();
        _modPreview.Controls.Add(_modModelPicker);
    }

    /// What the preview says about a mod: what it changes, who made it, whether it is on.
    internal static string ModSummary(LibraryMod m)
    {
        var files = m.Facts.Files;
        // Summarise by what is changed: "the Hookshot (2 models)", "Adult Link (1 model, 3 textures)".
        var groups = files.GroupBy(f => f.RomfsPath.StartsWith("Model/", StringComparison.Ordinal) ? Describe.Actor(Path.GetFileName(f.RomfsPath).Split('.')[0].Replace("_Animation", "")) : Describe.Path(f.RomfsPath))
                          .Select(g => g.Key + string.Concat(Count(g.Count(f => f.RomfsPath.StartsWith("Model/") && !f.RomfsPath.Contains(".anim.")), "model"),
                                                             Count(g.Count(f => f.RomfsPath.Contains(".anim.")), "animation set"),
                                                             Count(g.Count(f => !f.RomfsPath.StartsWith("Model/")), "file")))
                          .ToList();
        static string Count(int n, string what) => n == 0 ? "" : $" · {n} {what}{(n == 1 ? "" : "s")}";
        // an empty mod (a new one, or one just cleared) says how to put something in it, not only that it is empty
        // a mod with only code patches (exefs/, such as a 60fps patch) has no romfs files but is not empty
        int patches = CodePatchCount(m);
        bool empty = files.Count == 0 && patches == 0;
        return (empty ? EmptyModHint : m.Info.Description ?? (groups.Count > 0 ? "Changes " + string.Join(", ", groups.Take(3)) + (groups.Count > 3 ? $" and {groups.Count - 3} more" : "")
                                                                               : $"Code patches only ({patches} patch{(patches == 1 ? "" : "es")})"))
               + (m.Info.Author != null ? $"\nby {m.Info.Author}" : "") + (m.Enabled ? "   ·   On" : "   ·   Off");
    }

    internal static bool ShowsEmptyHint(LibraryMod m) => m.Facts.Files.Count == 0 && m.Facts.CodePatchCount == 0;

    static int CodePatchCount(LibraryMod m) => m.Facts.CodePatchCount;   // kept from the mod's last walk (ModFacts)

    internal const string EmptyModHint = "This mod is empty. To fill it: swap a character's model on the Models tab, drop model or mod files onto this window, " +
                                         "or use Files › Workshop to copy game files into it and edit them.";

    /// Rebuilds the mod list from the library, at once. What takes time (reading every clashing file, merging
    /// archives, comparing with the emulator folder) is worked out in the background by
    /// <see cref="RefreshInstallState"/>; the clash notes and the Install button's "changes waiting" follow when it
    /// arrives, and until then show what was last known.
    void RefreshMods()
    {
        if (IsDisposed || _modListView == null) return;   // the Mods page isn't built yet
        ModLibrary lib;
        try { lib = _studio.Library; }
        catch (Exception e) { Log("Library failed to load: " + e.Message); return; }
        // personal mods always load above imported ones, so each tab's order is the real priority
        var grouped = lib.Mods.Where(m => !m.IsImported).Concat(lib.Mods.Where(m => m.IsImported)).ToList();
        // (an unreadable list isn't saved over: said once by WatchLibraryList, not thrown from here)
        if (!grouped.SequenceEqual(lib.Mods)) { lib.SetOrder(grouped); if (lib.ListProblem == null && !lib.TrySave(out string? why)) Log("The mod order wasn't saved: " + why); }
        WatchLibraryList(lib);   // outside changes of library.json refresh this tab (MainForm.LibraryWatch.cs)
        RefreshModsNew(lib);
        _freshenSoon?.Invoke();   // a mod switched, moved, deleted or put back: what is in view follows (MainForm.Freshness.cs)
    }

    /// The window opens with the mod last worked in picked, so its details and its model show, not only its mark in the
    /// list. A mod picked meanwhile stays; one no longer in the library picks nothing.
    void PickWorkingModAtStart()
    {
        if (_selectedMod != null || PeekWorkingMod() is not { } working) return;
        try { _selectedMod = _studio.Library.Mods.FirstOrDefault(m => PathsEqual.Same(m.Folder, working.Root)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }   // RefreshMods says why
    }

    /// Whether edits can go into <paramref name="m"/>: its folder is there and not read-only. (Library mods are always
    /// folders: packages are unpacked when imported.)
    internal static bool CanWorkOn(LibraryMod m)
    {
        try { return Directory.Exists(m.Folder) && !new DirectoryInfo(m.Folder).Attributes.HasFlag(FileAttributes.ReadOnly); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// A mod's tile was double-clicked: it becomes the working mod (the chip, the Swap panel, Voices, Audio and the import
    /// screen follow through <see cref="WorkingModChanged"/>), unless it can't be written into.
    void WorkInMod(LibraryMod m)
    {
        if (!CanWorkOn(m)) return;
        if (string.Equals(Path.GetFullPath(m.Folder), _cfg.ModRoot is { } r ? Path.GetFullPath(r) : null, StringComparison.OrdinalIgnoreCase)) return;
        SetWorkingMod(m.Folder);
    }

    // ------------------------------------------------------------------ the install plan, worked out in the background

    DeployPlan? _lastPlan;          // the plan for the library as it was last read (null until the first one arrives)
    /// The install that has just run with every step done: its plan, the key the check finds it by and its targets.
    sealed record CleanInstall(DeployPlan Plan, string Key, string Targets);
    CleanInstall? _cleanInstall;
    /// Tests: how many install checks took the install's own result instead of comparing the targets again.
    internal int ChecksFromInstall;
    string? _planKey;               // what that plan was made from: the mods that are on and their files' sizes and times
    List<string>? _waiting;         // what an install would do now, in words (null: not known yet)
    string? _planError;
    /// When the check runs: one at a time, one more when asked meanwhile, held at startup (InstallCheckRuns.cs).
    readonly InstallCheckRuns _planRuns = new();

    /// Works out, in the background, what the Install button and the clash notes show: the install plan (kept
    /// while the library's files are unchanged) and what installing it would change in the emulator folders.
    /// Call it after anything that may have changed either; calls while one is running make one more run.
    void RefreshInstallState()
    {
        if (IsDisposed || Life.IsCancellationRequested) return;
        if (_writes.DeferCheck()) return;   // a mod is half-written (a swap, a build): checked when it is done
        // switches wait for their install (the countdown): the check runs once, after it (installed or cancelled)
        if (Countdown.Running) return;   // (the install's own refresh runs it, or Cancel does)
        // startup: what was waiting last time is shown from disk at once; the check waits for the window to be idle
        switch (_planRuns.Request())
        {
            case InstallCheckRuns.Answer.Held: ShowKeptInstallState(); return;
            case InstallCheckRuns.Answer.Queued: return;
        }
        _ = WorkOutInstallState();
    }

    async Task WorkOutInstallState()
    {
        try
        {
            do
            {
                _planRuns.Begin();
                if (Life.IsCancellationRequested) return;
                List<LibraryMod> enabled, all;
                try { all = _studio.Library.Mods.ToList(); enabled = all.Where(m => m.Enabled).ToList(); } catch { return; }
                var targets = _cfg.Targets.Where(t => t.Enabled).ToList();
                var havePlan = _lastPlan; string? haveKey = _planKey;
                var clean = Interlocked.Exchange(ref _cleanInstall, null);   // the install that has just run, once
                string? library = _cfg.ModLibrary;
                DeployPlan? plan = null; string? key = null; List<string>? waiting = null; string? error = null, behind = null;
                var recompCheck = RecompCheck.None;
                var emulatorCheck = EmulatorCheck.None;
                var repairs = Repair.TargetRepair.Result.Nothing;
                var detectedRecomps = RecompTargets.Cached ?? [];
                // below the window's priority: it reads every clashing file and compares the emulator folders
                await Throttle.Background(() =>
                {
                    try
                    {
                        // every mod's folder facts are walked here when they changed, not by the rows on the UI thread
                        foreach (var m in all) { try { _ = m.Facts; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
                        key = PlanKey(enabled);
                        // just after an install every target took (no step failed): that plan, and nothing waiting, when
                        // the library and the targets are what it installed (INS-1: each target was compared again)
                        bool installedNow = clean != null && clean.Key == key && clean.Targets == KeptStateKey("", targets);
                        plan = installedNow ? clean!.Plan : key == haveKey && havePlan != null ? havePlan : _studio.PlanDeploy(enabled);
                        var game = _studio.HasGame ? _studio.Game : null; int version = game != null ? _studio.Version : 0;
                        waiting = [];
                        var late = new List<string>();   // the targets with something waiting
                        // the mods' folders are walked once for every target (INS-2), not once per target
                        if (installedNow) Interlocked.Increment(ref ChecksFromInstall);
                        else
                            foreach (var (t, diff, failed) in Deployer.DiffAll(plan, targets, game, version))
                            {
                                int before = waiting.Count;
                                if (diff != null) waiting.AddRange(diff.Actions.Select(a => targets.Count > 1 ? $"{t.Name}: {a.What}" : a.What));
                                else waiting.Add($"{t.Name}: can't be compared ({failed!.Message})");
                                if (waiting.Count > before) late.Add(t.Name);
                            }
                        // the pill names the emulator that is behind when another one is up to date ("Eden is behind")
                        behind = late.Count > 0 && late.Count < targets.Count ? string.Join(", ", late) : null;
                        InstallStateStore.Save(library, KeptStateKey(key, targets), waiting);   // shown at once next start
                        // Hookshot / Longshot: a newer build to follow, code patches to build in (MainForm.RecompBuilds.cs)
                        try { recompCheck = CheckRecomps(targets, enabled, detectedRecomps, _recompPlans); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        // emulator updates: a moved load folder, mods switched off in the emulator (MainForm.EmulatorUpdates.cs)
                        try { emulatorCheck = CheckEmulators(targets); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        // what an update moved, emptied or made unreadable (MainForm.Repairs.cs)
                        try { repairs = CheckRepairs(targets, enabled, detectedRecomps); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                    catch (Exception e) { error = e.Message; }
                });
                if (IsDisposed || Life.IsCancellationRequested) return;
                if (error != null)
                {
                    if (error != _planError) Log("Couldn't check clashes: " + error);
                    _planError = error; _lastPlan = null; _planKey = null; _waiting = null;
                }
                else
                {
                    _planError = null;
                    _lastPlan = plan; _planKey = key; _waiting = waiting; _behind = behind;
                    GameTextMaybeChanged(enabled);   // the Talk tab's "in the game" text follows the mods that are on
                }
                ShowClashSummary();
                UpdateModRows();
                PushInstallStatus();
                if (ApplyRepairs(repairs) | ApplyEmulatorCheck(emulatorCheck) | ApplyRecompCheck(recompCheck)) _planRuns.Again();   // a target moved to a newer build: compare against it
            } while (_planRuns.RunAgain && !IsDisposed);
        }
        finally { _planRuns.Ended(); }
    }

    /// Until the window is idle after startup (and the catalog has loaded), the install check doesn't run: it read
    /// every clashing file at once with the startup reads (1–5 s with two mods on, minutes with many). Installing and
    /// switching a mod on still plan at once (PlanNow).
    bool _keptStateAsked;

    /// The targets behind the library when others are up to date (the install pill's tip names them), or null.
    string? _behind;

    /// Lets the install check run, on the window's next idle moment, at below-normal priority.
    void ReleaseInstallCheck()
    {
        if (!_planRuns.Held || IsDisposed) return;
        void Once(object? s, EventArgs e)
        {
            Application.Idle -= Once;
            if (IsDisposed || !_planRuns.Held) return;
            if (_planRuns.Release()) RefreshInstallState();
        }
        Application.Idle += Once;
    }

    /// The key a kept install state is found by: what the plan is made from, and the install targets it was compared with.
    static string KeptStateKey(string planKey, IEnumerable<DeployTarget> targets) =>
        planKey + "|" + string.Join("|", targets.Select(t => t.Path.ToLowerInvariant()));

    /// Shows what was waiting at the end of the last session's check, when the library is exactly as it was then
    /// (worked out in the background: the key walks the mods' kept facts).
    void ShowKeptInstallState()
    {
        if (_keptStateAsked || _waiting != null) return;
        _keptStateAsked = true;
        List<LibraryMod> enabled;
        try { enabled = _studio.Library.Mods.Where(m => m.Enabled).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        var targets = _cfg.Targets.Where(t => t.Enabled).ToList();
        string? library = _cfg.ModLibrary;
        _ = Throttle.Background(() => InstallStateStore.Load(library, KeptStateKey(PlanKey(enabled), targets)), Life).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } kept)
                UI(() => { if (_waiting != null || _lastPlan != null) return; _waiting = kept; UpdateModRows(); PushInstallStatus(); });
        }, TaskScheduler.Default);
    }

    /// Identifies what a plan is made from without reading file contents: the mods that are on, in order, with
    /// every file's size and time, and the game files they are checked against.
    string PlanKey(List<LibraryMod> enabled)
    {
        var h = new System.IO.Hashing.XxHash64();
        void Add(string s) => h.Append(System.Text.Encoding.UTF8.GetBytes(s + "\n"));
        Add($"{_cfg.DataRoot}|{_cfg.GameNup}|{_cfg.GameRomfs}");
        // the text layer goes on every install (no switch): a save to it is a change waiting, like a mod's file
        Add("text layer|" + Dialogue.TextLayer.StampOf(_cfg.ModLibrary));
        foreach (var m in enabled)
        {
            Add("mod|" + m.Folder);
            // which of its message lines are the dialogue swap's (they win over other mods' changes to those lines)
            Add("swap text|" + Dialogue.SwapTextRecord.StampOf(m.Folder));
            // the sizes and times kept since the mod's last walk (ModFacts: walked again when its folder changes)
            foreach (var (file, length, ticks) in m.Facts.Entries) Add($"{file}|{length}|{ticks}");
        }
        return Convert.ToHexString(h.GetCurrentHash());
    }

    /// The plan for the library as it is now, worked out in the background (for a decision that needs it at once:
    /// switching a mod on, the Install button).
    async Task<DeployPlan> PlanNow()
    {
        var enabled = _studio.Library.Mods.Where(m => m.Enabled).ToList();
        return await Task.Run(() => _studio.PlanDeploy(enabled));
    }

    /// The plan's clashes that involve a mod (by name: the library's mods are read again on a refresh).
    List<Clash> ClashesOf(LibraryMod m, DeployPlan? plan = null) =>
        (plan ?? _lastPlan)?.Clashes.Where(c => c.Kind != ClashKind.Identical && c.Mods.Any(x => x.Name == m.Name)).ToList() ?? [];

    // ------------------------------------------------------------------ the rows

    /// A row's second line without clashes: files, code patches, author, version.
    internal static string ModRowBase(LibraryMod m)
    {
        int files = m.Facts.Files.Count;
        int patches = CodePatchCount(m);
        return (files > 0 || patches == 0 ? $"{files} file{(files == 1 ? "" : "s")}" : "") + (patches > 0 ? $"{(files > 0 ? " · " : "")}{patches} code patch{(patches == 1 ? "" : "es")}" : "") + (m.Info.Author != null ? $" · by {m.Info.Author}" : "") + (m.Info.Version != null ? $" · v{m.Info.Version}" : "");
    }

    /// Brings the rows' second lines (file counts, clash notes) and the details' problem line up to date without
    /// rebuilding anything: for when the plan arrives, or a tab wrote into a mod.
    void UpdateModRows()
    {
        if (_modListView != null)
        {
            foreach (var row in _modListView.Rows)
            {
                var (text, warn, tip) = ModRowNew(row.Mod);
                row.Sub = text; row.SubWarn = warn; row.Tip = tip;
                row.Files = ModRowBase(row.Mod);
                row.SetOn(row.Mod.Enabled);
            }
        }
        ShowModProblems();
    }

    void RefreshModRowCounts() => UpdateModRows();

    /// A mod switched on or off by a switch outside the Mods list (the swap card's [Turn on & install]): saved and
    /// installed at once (an install button). No question on the way: a clash it makes is said after the install,
    /// with [Turn off …] and [Keep both] (<see cref="NoteSwitchClashes"/>).
    async Task ToggleMod(LibraryMod m, ToggleSwitch toggle)
    {
        var lib = _studio.Library;
        m.Enabled = toggle.Checked;
        if (m.Enabled) _switchedOn.Add(m.Name); else _switchedOn.Remove(m.Name);
        lib.Save();
        Log($"{m.Name} turned {(m.Enabled ? "on" : "off")}");
        _modListView?.RowOf(m.Name)?.SetOn(m.Enabled);
        await DeployNow();
    }

    internal enum ClashChoice { KeepBoth, TurnOffOthers, Cancel }

    /// The "Turning on X causes N clashes" question, built but not shown: what happens and what can be done in a body
    /// that scrolls, and Keep both / Turn off the others / Cancel in a footer that can't be cut off. Since 1.5.1 it is
    /// never shown while switching mods (switching asks nothing: NoteSwitchClashes says the clash after the install,
    /// with the same choices as links); it stays for its layout tests until it is retired with them.
    /// <paramref name="answer"/> says what was picked (Cancel until a button is pressed).
    internal static ConfirmDialog BuildClashDialog(string modName, IReadOnlyList<Clash> clashes, out Func<ClashChoice> answer)
    {
        const string keepBoth = "Keep both (use load order)";
        var others = string.Join(", ", clashes.SelectMany(c => c.Mods).Select(o => o.Name).Where(n => n != modName).Distinct());
        string turnOff = $"Turn off {others}";
        string text = "The studio already worked out how to install these together. Here is what happens and what you can do:\r\n\r\n" +
                      string.Join("\r\n\r\n", clashes.Select(c => "• " + c.Explanation + string.Concat(c.Suggestions.Select(s => "\r\n     – " + s))));
        var d = Confirm.Build(null, $"Turning on {modName} causes {clashes.Count} clash{(clashes.Count == 1 ? "" : "es")}", text, keepBoth, turnOff);
        answer = () => d.Answer == keepBoth ? ClashChoice.KeepBoth : d.Answer == turnOff ? ClashChoice.TurnOffOthers : ClashChoice.Cancel;
        return d;
    }

    /// The library is where mods are kept and edited; an emulator's mod folder is where they get installed. Using an
    /// install folder (or a folder holding one) as the library would make every install rewrite the library, so it is refused.
    bool LibraryFolderOk(string folder)
    {
        if (LibraryRefusal(folder, _cfg.Targets) is not { } why) return true;
        MessageBox.Show(this, why, "Mod library folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    /// Why <paramref name="folder"/> can't be the library (null: it can): an emulator's install folder, or a folder
    /// inside one or holding one.
    internal static string? LibraryRefusal(string folder, IEnumerable<DeployTarget> targets)
    {
        static string Dir(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) + Path.DirectorySeparatorChar;
        static bool Under(string inner, string outer) => inner.StartsWith(outer, StringComparison.OrdinalIgnoreCase);
        string full = Dir(folder);
        // the dump is only read; and a library holding it would list it as a mod
        if (RomfsDump.Holding(full) != null || (Directory.Exists(full) && Directory.EnumerateDirectories(full).Any(d => RomfsDump.At(Path.Combine(d, "romfs")) != null)))
            return $"{folder} holds your game dump, which is never changed. Pick another folder for the library.";
        bool emulatorFolder = Path.GetFileName(Path.TrimEndingDirectorySeparator(full)).Equals(DeployTarget.TitleId, StringComparison.OrdinalIgnoreCase)
            || targets.Any(t => !string.IsNullOrWhiteSpace(t.Path) && (Under(full, Dir(t.Path)) || Under(Dir(t.Path), full)));
        if (!emulatorFolder) return null;
        return $"{folder} is an emulator's mod folder: installing copies mods into it, so it can't also be the library. " +
               "Pick a folder of your own for the library, and keep the emulator folder as an install target in Settings.";
    }

    /// The Install button: checks every mod that is on, on both tabs, against each other first; when one would hide
    /// another's changes, says so and lets you cancel; then installs them all.
    /// What Install does about clashes nobody has answered yet: nothing (none), or open the Load order fold at the
    /// first one (its Let “B” win / Turn off “B” / Keep as is choices) while everything installs as the load order says.
    internal enum InstallClashAction { None, OpenFold }

    internal static InstallClashAction InstallClashStep(int unanswered) =>
        unanswered == 0 ? InstallClashAction.None : InstallClashAction.OpenFold;

    /// A line of the details' Files list: the plain name and the path ("texture Malon_Alb   —   Tex/Malon_Alb.bntx.zs"),
    /// or the path alone when there is no plain name for it (it used to show the path twice).
    internal static string FileLine(string romfsPath)
    {
        string plain = Describe.Path(romfsPath);
        return plain == romfsPath ? romfsPath : plain + "   —   " + romfsPath;
    }

    async Task InstallClicked()
    {
        if (_jobs.IsRunning("install-check")) return;   // a second click while the first is still checking
        if (!OfferTarget()) return;   // no target on: it used to check quietly and install nowhere, saying nothing
        DeployPlan? checkedPlan = null;
        if (await _jobs.Run("install-check", "Check mods", async _ => checkedPlan = await PlanNow(), new JobOptions(Quiet: true, Cancellable: false)) != JobOutcome.Done || checkedPlan is not { } plan) return;
        int personal = plan.Enabled.Count(m => !m.IsImported), imported = plan.Enabled.Count(m => m.IsImported);
        var serious = plan.Clashes.Where(c => c.NeedsAttention).ToList();
        int merged = plan.Clashes.Count(c => c.Kind != ClashKind.Identical) - serious.Count;
        Log($"Install: checked {personal} personal and {imported} imported mod(s) that are on: {plan.Files.Count} file(s), " +
            (serious.Count == 0 ? "no clashes" : $"{serious.Count} clash(es)") + (merged > 0 ? $", {merged} merged" : "") + (plan.Warnings.Count > 0 ? $", {plan.Warnings.Count} warning(s)" : "") + ".");
        // the text layer still goes in with no mod on: it said every studio file would go
        if (plan.Enabled.Count == 0) Log(plan.Files.Count > 0 ? "  no mod is on: installing removes the studio's mods from the emulator; only your text layer (Lines page edits) is installed."
                                                              : "  no mod is on: installing removes the studio's mods from the emulator.");
        // only clashes not already answered (Keep both at switch-on, Keep as is or Let “B” win in the fold, or an
        // earlier Install anyway): asking again about a choice already made taught people to click OK without reading
        var fresh = _keptClashes.Unaccepted(serious);
        switch (InstallClashStep(fresh.Count))
        {
            case InstallClashAction.OpenFold:
                // no "Install anyway?" box: The fold opens at the first one with its choices; everything
                // installs now as the load order says (the higher mod's copy), and a choice there installs again
                _loadFold?.ShowClash(fresh[0]);
                Log($"  {fresh.Count} clash(es) not answered yet: installing with the load order deciding; choose in Load order.");
                var first = fresh[0];
                Toast(Tone.Warn, $"{ClashCount(fresh.Count)} not answered yet: {first.Winner.Info.Name} wins for now. Choose in Load order.",
                      new ToastAction("Show", () => { ShowTab("Mods"); _loadFold?.ShowClash(first); }));
                break;
        }
        // a click on Install also rebuilds the size table when nothing else changed; the plan just checked is installed
        // when nothing changed since (INS-1: it was planned again inside the install)
        await DeployNow(forceSizeTable: true, checkedPlan: plan);
    }

    static string ClashCount(int n) => n == 1 ? "1 clash" : $"{n} clashes";

    /// Installs the mods that are on. One install at a time: while another job runs (or an install is already
    /// running) the request is queued and runs once when that ends, however many changes asked for it meanwhile.
    /// Integration (merge): the first-run card (part C's, docked Top above the preview) is taller than the Mods
    /// centre at 1280×642 once every row offers [Use] / "Found:", which put its Done button off the bottom. While
    /// the card is up and does not fit, the centre scrolls; the preview under it keeps a few lines.
    static void KeepWelcomeInReach(Panel centre)
    {
        bool fitting = false;
        void Fit()
        {
            if (fitting || centre.IsDisposed) return;
            fitting = true;
            try
            {
                for (int pass = 0; pass < 2; pass++)   // a scroll bar narrows the card, which can make it taller
                {
                    var card = centre.Controls.OfType<WelcomeCard>().FirstOrDefault(c => c.Visible && !c.IsDisposed);
                    int need = card == null ? 0 : card.Height + Metrics.Lines(centre, 6);
                    bool scroll = need > centre.ClientSize.Height;
                    var min = scroll ? new Size(0, need) : Size.Empty;
                    if (centre.AutoScrollMinSize == min && centre.AutoScroll == scroll) break;
                    centre.AutoScrollMinSize = min;
                    centre.AutoScroll = scroll;
                    centre.PerformLayout();
                }
            }
            finally { fitting = false; }
        }
        centre.Layout += (_, _) => Fit();
        centre.ControlRemoved += (_, _) => Fit();   // Done takes the card away: the preview gets the whole centre back
        Fit();
    }

    /// Tests set it to 1 to have the next install fail at once (before any work), to see how a failure is said.
    internal static int FailNextInstallForTests;

    /// Tests set it to run inside the install job while it holds the write gate's read side (a copy that takes time).
    internal static Action? DuringInstallForTests;

    async Task DeployNow(bool forceSizeTable = false, DeployPlan? checkedPlan = null)
    {
        // this install takes in every switch still waiting for the countdown: the countdown ends here, unsaid
        Countdown.Cancel();
        // a mod is still being written (a swap, a build): installing now would copy it half-done; it installs when
        // the write ends, and not at all if the write fails
        bool waitingAlready = _writes.InstallWaiting;
        if (_writes.DeferInstall())
        {
            if (!waitingAlready) Log("The install waits until the mod has finished being written.");
            PushInstallStatus();   // the pill says it is waiting
            return;
        }
        var targets = _cfg.Targets.ToList();
        var gate = _writes;
        bool deferred = false; string? unfinished = null;
        var run = _jobs.Run(InstallJob, "Install mods", _ => Task.Run(() =>
        {
            // the read side of the write gate for the length of the copy (WRITE-B1): a write that starts now waits
            // in ModWrites.Open until the copy has ended, whichever writer it is. It never waits itself: a write that
            // opened since this install was asked for (it may have been queued behind another job) defers it, as
            // above, and it runs when that write ends.
            using var copying = gate.TryEnterInstall();
            if (copying == null) { deferred = true; return; }
            if (Interlocked.Exchange(ref FailNextInstallForTests, 0) != 0) throw new IOException("it failed on purpose (a test).");
            DuringInstallForTests?.Invoke();
            var running = Deployer.RunningEmulators(targets);
            if (running.Count > 0) _studio.Say($"Note: {string.Join(", ", running)} is running. Restart the game (or the emulator) to load the changed mods.");
            var (plan, reports) = _studio.DeployAll(forceSizeTable, checkedPlan);
            unfinished = DeployReport.Unfinished(reports);
            _installedPlan = plan;   // the clashes the switched-on mods made are said from it (no second plan)
            // every target took every step: nothing is waiting for this plan, and the check after the install needn't
            // compare each target again (INS-1). Kept with the key the check finds the plan by and the targets it ran on
            _cleanInstall = reports.Count > 0 && reports.All(r => r.Failed == 0) && reports.Count == targets.Count(t => t.Enabled)
                ? new CleanInstall(plan, PlanKey(plan.Enabled.ToList()), KeptStateKey("", targets.Where(t => t.Enabled))) : null;
            foreach (var r in reports) foreach (var w in r.Warnings) _studio.Say(w.StartsWith(r.Target.Name + ":", StringComparison.Ordinal) ? w : $"{r.Target.Name}: {w}");
            foreach (var w in plan.Warnings) _studio.Say("Warning: " + w);
            foreach (var n in plan.Notes) _studio.Say(n);   // the text layer on top of the mods (and where it wins over one)
        }), new JobOptions(Exclusive: true, WhenBusy: WhenBusy.Queue, Cancellable: false));
        PushInstallStatus();   // Installing…
        var outcome = await run;
        if (deferred)
        {
            // nothing was copied: a write began first. The gate runs the install when the write ends (WritesEnded)
            if (IsDisposed) return;
            Log("The install waits until the mod has finished being written.");
            PushInstallStatus();
            return;
        }
        if (outcome is JobOutcome.Done or JobOutcome.Failed) _lastInstallFailed = outcome == JobOutcome.Failed || unfinished != null;
        if (IsDisposed) return;
        RefreshMods();
        PushInstallStatus();
        // a failed install says so where the user is, with Retry and Details, and the install pill shows "Install
        // failed · Retry" (part C's NoteInstallOutcome; it replaces the job's own toast, so there is one Bad toast)
        if (outcome is JobOutcome.Done or JobOutcome.Failed)
            NoteInstallOutcome(_lastInstallFailed ? JobOutcome.Failed : outcome, outcome == JobOutcome.Failed ? "the game may still have the old mods" : unfinished);   // a file the game held open: not installed
        if (outcome == JobOutcome.Done && Interlocked.Exchange(ref _installedPlan, null) is { } installed) NoteSwitchClashes(installed);
    }

    /// Opens a mod package (folder, .zip, .7z, .rar), checks it against the game and the library, and shows what it
    /// found before anything is copied: other game, files the game won't load, compression, model layout, clashes.
    async Task ImportMod(string path)
    {
        // the game's own files are the game dump, never a mod
        if (Directory.Exists(path) && RomfsDump.Find(path, out _) is { } romfs)
        {
            SetupActions.SetRomfs(new SetupHost(this), romfs.Folder);
            RefreshReadiness();
            Toast(Tone.Info, "That's the game's own files: set as your game dump, not added as a mod.");
            return;
        }
        ModPackage? pkg = null;
        Exception? failure = null;
        var outcome = await _jobs.Run("import-mod", "Check mod", _ => Task.Run(() => { try { pkg = ModInspector.Open(path); } catch (Exception e) { failure = e; } }), Exclusive);
        if (outcome == JobOutcome.Refused) return;   // said by the jobs: another job is running
        if (pkg == null)
        {
            // said where the user is, not only in the log
            if (failure != null) Toast(Tone.Bad, $"Couldn't open {Path.GetFileName(path)}: {failure.Message}", new ToastAction("Details", () => OpenActivity()));
            else Log($"Couldn't open {Path.GetFileName(path)}: cancelled");
            return;
        }
        ImportDone? done;
        using (pkg) done = await ReviewModImport(pkg);
        if (done is { } d)
        {
            // Import & turn on: each new mod is switched on like a flip of its switch (no question: a clash is said
            // after the install), one install for the lot at once, then a card where the user is (the mod's details)
            _selectedMod = d.Mods.LastOrDefault();
            RefreshMods();
            var result = await FinishImport(_studio.Library, d.Mods, d.TurnOn, m => SwitchMod(m, true, offerUndo: false, deploy: false), () => DeployNow());
            if (IsDisposed) return;
            RefreshMods();
            foreach (var (m, on) in result)
                ShowResult(ResultCards.ForImport(m.Info.Name, m.Files().Count, d.Fixes, on, on && !_lastInstallFailed, d.Problems), _modResultSlot);
            return;
        }
        RefreshMods();
    }

    /// What the import review imported: the mods made, whether to turn them on (Import &amp; turn on), the fixes
    /// applied and the problems it still found.
    sealed record ImportDone(List<LibraryMod> Mods, bool TurnOn, int Fixes, List<string> Problems);

    /// The import review's buttons (the prototype): the primary one turns the new mod on and installs it.
    internal static readonly string[] ImportVerbs = ["Import & turn on", "Import only", "Cancel"];

    /// After an import: Import &amp; turn on switches the new mod on (saved); Import only leaves it off.
    internal static void AfterImport(ModLibrary lib, LibraryMod mod, bool turnOn)
    {
        var inLib = lib.Mods.FirstOrDefault(m => m.Name == mod.Name) ?? mod;
        inLib.Enabled = mod.Enabled = turnOn;
        lib.Save();
    }

    /// After the import review: every new mod starts off; with Import &amp; turn on each one is switched on through
    /// <paramref name="switchOn"/> (the switch, without its countdown: the install here is at once), then one install
    /// for all that are on. Says which ended up on.
    internal static async Task<List<(LibraryMod Mod, bool On)>> FinishImport(ModLibrary lib, IReadOnlyList<LibraryMod> mods, bool turnOn, Func<LibraryMod, Task<bool>> switchOn, Func<Task> install)
    {
        foreach (var m in mods) AfterImport(lib, m, turnOn: false);
        var on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (turnOn)
            foreach (var m in mods)
            {
                var inLib = lib.Mods.FirstOrDefault(x => x.Name == m.Name) ?? m;
                if (await switchOn(inLib) && inLib.Enabled) on.Add(m.Name);
            }
        if (on.Count > 0) await install();
        return mods.Select(m => (m, on.Contains(m.Name))).ToList();
    }

    async Task<ImportDone?> ReviewModImport(ModPackage pkg)
    {
        var f = new ModImportReview(Path.GetFileName(pkg.Source), pkg.SuggestedName, pkg.Variants.Select(v => v.Name).ToList());
        var (name, option, list, details, summary) = (f.ModName, f.Option, f.List, f.Details, f.Summary);
        var (import, importOnly) = (f.Import, f.ImportOnly);
        // only lines with a fix can be ticked; the selected line shows in full below
        list.ItemCheck += (_, e) => { if (list.Items[e.Index].Tag is ModFinding { Fix: null }) e.NewValue = CheckState.Unchecked; };
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag is not ModFinding x) { details.Text = ""; return; }
            string nl = Environment.NewLine;
            string fix = x.Fix != null ? $"{nl}Fix: {FixText(x.Fix.Value)} ({(list.SelectedItems[0].Checked ? "will be applied" : "not applied: tick it to apply")})" : "";
            details.Text = $"{x.LevelText}{(x.File != null ? "  ·  " + x.File : "")}{nl}{x.Text}{fix}";
        };

        var checks = new Dictionary<ModVariant, List<ModFinding>>();
        async Task<List<ModFinding>> ChecksFor(ModVariant v)
        {
            if (!checks.TryGetValue(v, out var r)) checks[v] = r = await Task.Run(() => ModInspector.Check(_studio, v));
            return r;
        }
        IEnumerable<ModVariant> Chosen() => option.SelectedIndex >= pkg.Variants.Count ? pkg.Variants : pkg.Variants.Count > 0 ? [pkg.Variants[Math.Max(0, option.SelectedIndex)]] : [];

        int showGen = 0;
        async Task Show()
        {
            int mine = ++showGen;   // picking another option while checks run: only the latest choice fills the list
            list.BeginUpdate(); list.Items.Clear();
            void Add(ModFinding x, string? prefix = null)
            {
                var it = new ListViewItem(x.LevelText) { Tag = x, Checked = x.Fix != null, ToolTipText = x.Text };
                it.SubItems.Add((prefix ?? "") + (x.File ?? ""));
                it.SubItems.Add(x.Text + (x.Fix != null ? $"  → fix: {FixText(x.Fix.Value)}" : ""));
                it.ForeColor = x.Level switch { FindingLevel.Problem => Theme.Bad, FindingLevel.Warning => Theme.Warn, _ => Theme.Muted };
                list.Items.Add(it);
            }
            foreach (var x in pkg.Findings) Add(x);
            int problems = pkg.Findings.Count(x => x.Level == FindingLevel.Problem), warnings = pkg.Findings.Count(x => x.Level == FindingLevel.Warning), files = 0;
            foreach (var v in Chosen())
            {
                files += v.Files.Count;
                var checks = await ChecksFor(v);
                if (mine != showGen) { list.EndUpdate(); return; }
                foreach (var x in checks)
                {
                    Add(x, option.SelectedIndex >= pkg.Variants.Count ? $"[{v.Name}] " : null);
                    if (x.Level == FindingLevel.Problem) problems++; else if (x.Level == FindingLevel.Warning) warnings++;
                }
            }
            list.EndUpdate();
            bool otherGame = pkg.Findings.Any(x => x.Level == FindingLevel.Problem && x.Text.StartsWith("Made for another game", StringComparison.Ordinal));
            summary.Text = pkg.Variants.Count == 0 ? "Nothing to import: no game files were found in this package."
                : $"{files} file(s) · {problems} problem(s) · {warnings} warning(s)." +
                  (otherGame ? " This mod is for a different game; importing it is not recommended." : problems + warnings == 0 ? " Ready to import." : " The ticked fixes are applied while importing.");
            summary.ForeColor = problems > 0 ? Theme.Bad : warnings > 0 ? Theme.Warn : Theme.Good;
            import.Enabled = importOnly.Enabled = pkg.Variants.Count > 0;
        }
        option.SelectedIndexChanged += async (_, _) => await Show();
        if (option.Items.Count > 0) option.SelectedIndex = 0; else await Show();

        ImportDone? done = null;
        import.Click += async (_, _) => await Import(turnOn: true);
        importOnly.Click += async (_, _) => await Import(turnOn: false);
        async Task Import(bool turnOn)
        {
            var fixes = list.Items.Cast<ListViewItem>().Where(i => i.Checked && i.Tag is ModFinding { Fix: not null }).Select(i => (ModFinding)i.Tag!).ToList();
            string baseName = string.IsNullOrWhiteSpace(name.Text) ? pkg.SuggestedName : name.Text.Trim();
            var chosen = Chosen().ToList();
            import.Enabled = importOnly.Enabled = false;
            var made = new List<LibraryMod>();
            foreach (var v in chosen)
            {
                string modName = chosen.Count > 1 ? $"{baseName} - {v.Name}" : baseName;
                (LibraryMod Mod, List<string> Notes)? res = null;
                await _jobs.Run("import-mod", "Import mod", _ => Task.Run(() => res = ModInspector.Import(_studio, pkg, v, modName, fixes)), Exclusive);
                if (res is { } r)
                {
                    Log(turnOn ? $"Imported '{r.Mod.Name}' from {Path.GetFileName(pkg.Source)}. It's on and being installed."
                        : $"Imported '{r.Mod.Name}' from {Path.GetFileName(pkg.Source)}. It's off: switch it on in the list to install it.");
                    foreach (var n in r.Notes) Log("  " + n);
                    _selectedMod = r.Mod;
                    made.Add(r.Mod);
                }
            }
            var problems = list.Items.Cast<ListViewItem>().Where(i => !i.Checked && i.Tag is ModFinding { Level: FindingLevel.Problem }).Select(i => ((ModFinding)i.Tag!).Text).Distinct().ToList();
            if (made.Count > 0) done = new ImportDone(made, turnOn, fixes.Count, problems);
            f.Close();
        }
        f.ShowDialog(this);
        f.Dispose();
        return done;
    }

    /// A fix in the import review's words ("→ fix: …", "Fix: …").
    internal static string FixText(ModFix fix) => fix switch
    {
        ModFix.Recompress => "recompress with the game's dictionary",
        ModFix.Compress => "compress it the way the game expects",
        ModFix.Relayout => "repair the model so the game draws it correctly",
        ModFix.Decompress => "decompress it (the game reads it uncompressed)",
        ModFix.Skip => "leave it out",
        ModFix.PlayerFit => "fit it for the player",
        _ => fix.ToString(),
    };

    /// The mod import review's window: the name and option, the summary, the findings (tick a line to apply its fix),
    /// the selected line in full, and Import &amp; turn on / Import only / Cancel in a footer that can't be cut off.
    /// Sized from the font; the body scrolls when the screen is short. Built and filled by ReviewModImport.
    internal sealed class ModImportReview : FooterDialog
    {
        public readonly TextBox ModName;
        public readonly ComboBox Option = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        public readonly ListView List = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true, MultiSelect = false };
        public readonly TextBox Details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
        public readonly Label Summary = new() { AutoSize = false, UseMnemonic = false };
        public readonly Label Hint = new() { AutoSize = false, Tag = "muted", UseMnemonic = false, Text = "Ticked lines are fixed while importing. Untick a fix to copy that file as it is." };
        public readonly Button Import, ImportOnly, Cancel;
        readonly Label _nameLabel = new() { Text = "Name", AutoSize = true, UseMnemonic = false };
        readonly Label _optionLabel = new() { Text = "Option", AutoSize = true, UseMnemonic = false };
        readonly FlowLayoutPanel _top = new() { WrapContents = true, Margin = Padding.Empty, Padding = Padding.Empty };

        public ModImportReview(string fileName, string suggestedName, IReadOnlyList<string> variants)
        {
            Text = $"Import mod: {fileName}";
            WidestInL = 58;
            ModName = new TextBox { Text = suggestedName };
            foreach (var v in variants) Option.Items.Add(v);
            if (variants.Count > 1) Option.Items.Add("All options (one mod each)");
            _optionLabel.Visible = Option.Visible = variants.Count > 1;
            List.Columns.Add(""); List.Columns.Add("File"); List.Columns.Add("What the studio found");
            _top.Controls.AddRange([_nameLabel, ModName, _optionLabel, Option]);
            Stack(58, (_top, 0), (Summary, 0), (Hint, 0), (List, 12), (Details, 4.5));
            Import = AddButton(ImportVerbs[0], primary: true);
            ImportOnly = AddButton(ImportVerbs[1]);
            Cancel = AddButton(ImportVerbs[2]);
            Cancel.DialogResult = DialogResult.Cancel;
            List.SizeChanged += (_, _) => FitColumns();
            AcceptButton = null;   // Enter in the name box doesn't import
            CancelButton = Cancel;
            Summary.TextChanged += (_, _) => Body.PerformLayout();   // the summary wraps to as many lines as it has
        }

        /// The name box, the option list and the columns follow the font (L).
        protected override void SizeContent()
        {
            int l = Metrics.L(this), s = Metrics.S(this);
            ModName.Width = 18 * l;
            Option.Width = 16 * l;
            int labelTop = Math.Max(0, (ModName.PreferredHeight - l) / 2);
            _nameLabel.Margin = new Padding(0, labelTop, s, s);
            _optionLabel.Margin = new Padding(2 * s, labelTop, s, s);
            ModName.Margin = Option.Margin = new Padding(0, 0, 0, s);
        }

        // the last column takes what the first two and the scrollbar leave, so nothing runs off the side
        void FitColumns()
        {
            int l = Metrics.L(this), room = List.Width - 4 - SystemInformation.VerticalScrollBarWidth;
            if (List.Columns.Count < 3 || room < 20 * l) return;
            List.Columns[0].Width = 5 * l; List.Columns[1].Width = Math.Min(17 * l, room / 3);
            List.Columns[2].Width = room - List.Columns[0].Width - List.Columns[1].Width;
        }
    }

    void NewMod()
    {
        string? name = Prompt("New mod", "Name of the new mod:");
        if (string.IsNullOrWhiteSpace(name)) return;
        try { _selectedMod = _studio.Library.Create(name); Log($"Created {_selectedMod.Folder}. {EmptyModHint}"); RefreshMods(); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "New mod"); }
    }

    string? Prompt(string title, string label, string value = "")
    {
        using var f = BuildPrompt(title, label, value, out var box);
        return f.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
    }

    /// The one-line question <see cref="Prompt"/> asks, built but not shown (a <see cref="FooterDialog"/>: OK and
    /// Cancel in a footer that can't be cut off, sized from the font).
    internal static FooterDialog BuildPrompt(string title, string label, string value, out TextBox answer) =>
        TextPrompt.Build(title, label, value, "OK", out answer);

    void ShowModDetails(LibraryMod? m)
    {
        bool changed = _selectedMod?.Name != m?.Name || _modViewport?.Model == null;
        _selectedMod = m;
        if (_modListView != null) { if (_modListView.Selected?.Name != m?.Name) _modListView.Selected = m; if (_modDetailsSide != null) _modDetailsSide.Visible = m != null; }
        ShowModPreview(m);
        if (changed) _ = PreviewMod(m);
        SaveModInfoFields();   // what was typed for the mod shown until now is kept
        _modInfoFields = null;
        _modDetails.SuspendLayout();
        try
        {
            Ui.Clear(_modDetails);   // disposed, not only removed
            if (m != null) BuildModDetailsNew(m);
        }
        finally { _modDetails.ResumeLayout(true); }
    }

    ModInfoFields? _modInfoFields;   // the details panel's text boxes (null: no mod shown)

    /// Saves what was typed in the details panel, before it is rebuilt or the library is read again.
    void SaveModInfoFields()
    {
        if (_modInfoFields is { } fields && fields.Save()) { Log($"Saved details of {fields.Mod.Name}"); ShowSavedModInfo(fields.Mod); }
    }

    /// After the details were saved without a rebuild: the mod's row (name, author, version) and the preview follow.
    void ShowSavedModInfo(LibraryMod m)
    {
        UpdateModRows();
        if (_selectedMod == m) ShowModPreview(m);
    }

    /// The line in the details that says why the selected mod needs a look (filled when the plan is known).
    void ShowModProblems()
    {
        if (_modWhy is { IsDisposed: false } why && _selectedMod is { } sm) ShowModWhy(why, sm);
    }

    /// The details panel's Name, Author, Version and About boxes for one mod. What was typed is saved when a box is
    /// left and before the panel is rebuilt (another mod clicked, Refresh), as Settings does: it used to be saved
    /// only by the Save button, and clicking another mod threw it away.
    internal sealed class ModInfoFields(LibraryMod mod, TextBox name, TextBox author, TextBox version, TextBox about)
    {
        // what the boxes started with (or were last saved as): only what was changed since is written
        string[] _shown = [name.Text, author.Text, version.Text, about.Text];

        string[] Now => [name.Text, author.Text, version.Text, about.Text];

        public LibraryMod Mod => mod;

        /// <paramref name="flash"/>: a label that shows "✓ Saved" for a moment after each save (the prototype's details).
        public void SaveOnLeave(Action saved, Label? flash = null)
        {
            foreach (var box in new[] { name, author, version, about })
                box.Leave += (_, _) =>
                {
                    if (!Save()) return;
                    saved();
                    if (flash is { IsDisposed: false }) Flash(flash);
                };
        }

        static void Flash(Label flash)
        {
            flash.Text = "✓ Saved";
            flash.Visible = true;
            var t = new System.Windows.Forms.Timer { Interval = 1800 };
            t.Tick += (_, _) => { t.Stop(); t.Dispose(); if (!flash.IsDisposed) flash.Text = ""; };
            t.Start();
        }

        /// Writes the changed fields into mod.json. False: nothing was changed, or the mod's folder is gone (deleted
        /// while it was shown; writing would bring an empty folder back).
        public bool Save()
        {
            var now = Now;
            if (now.SequenceEqual(_shown) || !Directory.Exists(mod.Folder)) return false;
            if (now[0] != _shown[0] && now[0].Trim().Length > 0) mod.Info.Name = now[0].Trim();
            if (now[1] != _shown[1]) mod.Info.Author = NullIfEmpty(now[1]);
            if (now[2] != _shown[2]) mod.Info.Version = NullIfEmpty(now[2]);
            if (now[3] != _shown[3]) mod.Info.Description = NullIfEmpty(now[3]);
            mod.SaveInfo();
            _shown = now;
            return true;
        }

        static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    readonly AcceptedClashes _keptClashes = new();

    /// The clashes the user already answered (Keep both at switch-on, Keep as is or Let “B” win in the fold), by file
    /// and the mods in it; only clashes that need the user count. Kept across restarts (stage 3): <see cref="Attach"/>
    /// reads and writes StudioConfig.KeptClashes, one entry per set of mods with the count and a hash of the files
    /// they clash on. An entry read back counts once a plan shows those mods clashing on exactly those files; when
    /// the files differ (a mod was updated) the clash is asked about again. Entries whose mods are gone are dropped
    /// (<see cref="Prune"/>).
    internal sealed class AcceptedClashes
    {
        sealed class Group
        {
            public required List<string> Mods { get; init; }   // folder names, sorted
            public HashSet<string> Paths { get; } = new(StringComparer.Ordinal);
        }

        readonly Dictionary<string, Group> _kept = new(StringComparer.Ordinal);        // answered this run (or matched from the config)
        readonly Dictionary<string, KeptClash> _saved = new(StringComparer.Ordinal);   // what the config holds, by mod set
        readonly HashSet<string> _matched = new(StringComparer.Ordinal);              // config entries already matched this run
        StudioConfig? _cfg;

        internal static string Key(Clash c) => c.RomfsPath + "|" + GroupKey(c);
        static string GroupKey(Clash c) => GroupKey(c.Mods.Select(m => m.Name));
        static string GroupKey(IEnumerable<string> names) => string.Join("|", names.Select(n => n.ToUpperInvariant()).Order(StringComparer.Ordinal));
        static List<string> Names(Clash c) => c.Mods.Select(m => m.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();

        /// The files' hash: XxHash64 of the sorted paths, one per line.
        static string Hash(IEnumerable<string> paths) =>
            System.IO.Hashing.XxHash64.HashToUInt64(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', paths.Order(StringComparer.Ordinal)))).ToString("x16");

        /// Reads the kept clashes from <paramref name="cfg"/>, and writes them back to it (and saves it) on every change.
        public void Attach(StudioConfig cfg)
        {
            _cfg = cfg;
            _saved.Clear(); _matched.Clear();
            foreach (var k in cfg.KeptClashes ?? [])
                if (k?.Mods is { Count: > 1 } && !string.IsNullOrEmpty(k.Hash)) _saved[GroupKey(k.Mods)] = k;
        }

        public void Accept(IEnumerable<Clash> clashes)
        {
            var touched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in clashes.Where(c => c.NeedsAttention && c.Mods.Count > 1))
            {
                string g = GroupKey(c);
                if (!_kept.TryGetValue(g, out var group)) _kept[g] = group = new Group { Mods = Names(c) };
                if (group.Paths.Add(c.RomfsPath)) touched.Add(g);
            }
            foreach (var g in touched) { _saved[g] = Entry(_kept[g]); _matched.Add(g); }
            if (touched.Count > 0) Persist();
        }

        /// Takes answers back (Undo of Let “B” win): those files are asked about again.
        public void Forget(IEnumerable<Clash> clashes)
        {
            var touched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in clashes)
                if (_kept.TryGetValue(GroupKey(c), out var group) && group.Paths.Remove(c.RomfsPath)) touched.Add(GroupKey(c));
            foreach (var g in touched)
            {
                if (_kept[g].Paths.Count == 0) { _kept.Remove(g); _saved.Remove(g); }
                else _saved[g] = Entry(_kept[g]);
            }
            if (touched.Count > 0) Persist();
        }

        /// Drops what is kept for mods no longer in the library (<paramref name="names"/>: the mods still there).
        public void Prune(IEnumerable<string> names)
        {
            var have = names.Select(n => n.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
            bool Gone(IEnumerable<string> mods) => mods.Any(m => !have.Contains(m.ToUpperInvariant()));
            int before = _saved.Count;
            foreach (var g in _saved.Where(kv => Gone(kv.Value.Mods)).Select(kv => kv.Key).ToList()) { _saved.Remove(g); _matched.Remove(g); }
            foreach (var g in _kept.Where(kv => Gone(kv.Value.Mods)).Select(kv => kv.Key).ToList()) _kept.Remove(g);
            if (_saved.Count != before) Persist();
        }

        public List<Clash> Unaccepted(IEnumerable<Clash> clashes)
        {
            var list = clashes as IList<Clash> ?? clashes.ToList();
            MatchSaved(list);
            return list.Where(c => !(_kept.TryGetValue(GroupKey(c), out var g) && g.Paths.Contains(c.RomfsPath))).ToList();
        }

        /// A config entry counts once these clashes show its mods clashing on exactly its files.
        void MatchSaved(IList<Clash> clashes)
        {
            if (_saved.Count == _matched.Count) return;
            foreach (var group in clashes.Where(c => c.NeedsAttention && c.Mods.Count > 1).GroupBy(GroupKey, StringComparer.Ordinal))
            {
                if (_matched.Contains(group.Key) || !_saved.TryGetValue(group.Key, out var entry)) continue;
                var paths = group.Select(c => c.RomfsPath).Distinct(StringComparer.Ordinal).ToList();
                if (paths.Count != entry.Files || Hash(paths) != entry.Hash) continue;   // changed since: ask again
                if (!_kept.TryGetValue(group.Key, out var g)) _kept[group.Key] = g = new Group { Mods = Names(group.First()) };
                g.Paths.UnionWith(paths);
                _matched.Add(group.Key);
            }
        }

        static KeptClash Entry(Group g) => new() { Mods = [.. g.Mods], Files = g.Paths.Count, Hash = Hash(g.Paths) };

        void Persist()
        {
            if (_cfg == null) return;
            _cfg.KeptClashes = _saved.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList();
            _cfg.Save();
        }
    }

    /// Packs a mod into a .zip the user picks, in the background; a file that can't be written (open elsewhere,
    /// read-only folder) is said in the terminal instead of ending in the error window.
    async Task ExportModZip(LibraryMod m)
    {
        string file;
        using (var d = new SaveFileDialog { Filter = "Zip|*.zip", FileName = ModLibrary.SafeName(m.Info.Name) + ".zip" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            file = d.FileName;
        }
        var lib = _studio.Library;
        string? problem = null;
        await _jobs.Run("export-zip:" + m.Name, $"Export {m.Name}", _ => Task.Run(() =>
        {
            try { lib.Export(m, file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { problem = e.Message; }
        }));
        if (problem == null) Log("Exported " + file + ". " + ModLibrary.WhereItGoes(ModLibrary.ExportFolderName(m)));
        else Say($"Couldn't export {m.Name} to {Path.GetFileName(file)}: {problem} If the file is open in another program, close it there and export again.");
    }

    bool _filesExpanded;

    /// Empties a mod so it can be rebuilt from scratch: everything in its folder (game files, backups, source copies,
    /// build records) goes to the Recycle Bin; only its name and details (mod.json) stay.
    async Task ClearMod(LibraryMod m)
    {
        var entries = Directory.Exists(m.Folder)
            ? Directory.EnumerateFileSystemEntries(m.Folder).Where(e => !Path.GetFileName(e).Equals("mod.json", StringComparison.OrdinalIgnoreCase)).ToList() : [];
        if (entries.Count == 0 && m.Files().Count == 0) { Log($"{m.Name} is already empty."); return; }
        if (MessageBox.Show(this, $"Clear '{m.Name}'?\r\n\r\nEverything in its folder ({m.Files().Count} game file(s), backups and source copies) moves to the Recycle Bin. " +
                "The mod keeps its name and details, so you can build into it again from a fresh start.", "Clear mod", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        int moved = 0;
        // in a write session (WRITE-B2): it waits for an install that is copying the mods, and the install
        // countdown and installs wait until the folder is empty. Committed: the mod is emptied on purpose
        using (var writing = await OpenModWriteAsync(ModWrites.For(_studio, m.Folder), $"clearing {m.Name}"))
        {
            foreach (var e in entries)
            {
                try
                {
                    if (Directory.Exists(e)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(e, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(e, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    moved++;
                }
                catch (OperationCanceledException) { Log($"Stopped clearing {m.Name}."); break; }
                catch (Exception ex) { Log($"Couldn't clear {Path.GetFileName(e)}: {ex.Message}"); }
            }
            Directory.CreateDirectory(m.Romfs);
            writing.Commit();
        }
        if (IsDisposed) return;
        Log($"Cleared {m.Name}: {moved} item(s) moved to the Recycle Bin. It's empty and ready for a fresh build.");
        _studio.Library.Reload();
        RefreshMods();
        if (m.Enabled) { Log("  it's on: reinstalling so the emulator copy is emptied too"); await DeployNow(); }
    }

    /// Saves the mod list; when it can't be saved (another copy holds it, the file is unreadable, a disk error) a warning
    /// toast says why instead of an error dialog (integration pass 3: these callers let ModLibrary.Save's IO errors through).
    bool SaveLibraryList()
    {
        if (_studio.Library.TrySave(out var why)) return true;
        Toast(Tone.Warn, $"The mod list wasn't saved: {why}");
        return false;
    }

    void DeleteMod(LibraryMod m)
    {
        if (MessageBox.Show(this, $"Move '{m.Name}' to the Recycle Bin? It will also be removed from the emulator on the next install.", "Delete mod", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        // in a write session (WRITE-B2): the folder isn't taken away under an install that is copying it. This is
        // the window's thread and not awaited (DeleteModInstant calls it), so while an install copies, the small
        // "Waiting for the install" dialog waits; "Don't write" there leaves the mod where it is
        ModWriteSession writing;
        try { writing = OpenModWrite(ModWrites.For(_studio, m.Folder), $"deleting {m.Name}"); }
        catch (ModWriteRefusedException) { Toast(Tone.Info, $"Kept {m.Name}: an install was still copying the mods. Delete it again when the install has finished."); return; }
        using var deleting = writing;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(m.Folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            writing.Commit();
        }
        catch (OperationCanceledException) { writing.Commit(); Log($"Kept {m.Name} (delete cancelled)."); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            writing.Fail();   // part of it may be gone: nothing asked for meanwhile is installed
            // a file in it is open somewhere (the game, Switch Toolbox, Blender, Explorer's preview)
            Say($"Couldn't delete {m.Name}: {e.Message} Close whatever has its files open and delete it again. Nothing was installed or removed.");
            _studio.Library.Reload();   // part of it may be gone
            RefreshMods();
            return;
        }
        if (ModFolders.Contains(m.Folder, _cfg.ModRoot)) { _cfg.ModRoot = null; _cfg.Save(); SyncTargetCombos(); RefreshModFiles(); }
        _studio.Library.Reload();
        SaveLibraryList();
        _selectedMod = null;
        Log($"Deleted {m.Name} (in the Recycle Bin)");
        _ = DeployNow();
    }

    void ShowClashSummary()
    {
        if (_loadFold != null) ShowLoadOrderFold();
        if (_lastPlan == null) { _loadOrder.SetEntries([]); _termBar.SetSummary(); return; }
        var clashes = _lastPlan.Clashes.Where(c => c.Kind != ClashKind.Identical).ToList();
        int mods = _lastPlan.Enabled.Count, files = _lastPlan.Files.Count, warnings = _lastPlan.Warnings.Count;
        // a clash is a file where one mod's change is lost; files merged cleanly lose nothing and are counted apart
        int serious = clashes.Count(c => c.NeedsAttention), merged = clashes.Count - serious;
        static string N(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
        var parts = new List<(string, bool)> { (N(mods, "mod", "mods") + " on", false), (N(files, "file", "files"), false), (N(serious, "clash", "clashes"), serious > 0) };
        if (merged > 0) parts.Add((N(merged, "merged file", "merged files"), false));
        parts.Add((N(warnings, "warning", "warnings"), warnings > 0));
        _termBar.SetSummary([.. parts]);
        var lines = new List<LoadOrderList.Entry> { new($"{N(mods, "mod", "mods")} on · {N(files, "file", "files")} to install · {N(serious, "clash", "clashes")}{(merged > 0 ? $" · {N(merged, "merged file", "merged files")}" : "")} · {N(warnings, "warning", "warnings")}") };
        // who the player is at each age, when a mod that is on changes a body (the plan's decision)
        if (_lastPlan.Decisions.OfKind(DecisionKind.PlayerBody).Any()) lines.Add(new(PlayerBodyLine(_lastPlan.Decisions)));
        // each clash, with why the plan decided it so under it
        foreach (var c in clashes)
            lines.Add(new($"{ClashTag(c.Kind)} {c.Explanation}" + (c.NeedsAttention && c.Suggestions.Count > 0 ? " " + c.Suggestions[0] : ""), c.Decision?.Reason is { Length: > 0 } why ? [why] : null));
        foreach (var n in _lastPlan.Notes) lines.Add(new(n));   // the text layer on top of the mods, one line per language
        lines.AddRange(LoadOrderList.GroupWarnings(_lastPlan.Warnings));   // a mod's stray files: one line per folder, the files under it
        _loadOrder.SetEntries(lines);
    }

    /// The clash summary's line on the player's body: "The player's body: child: an imported model, adult: Link (the game's)".
    internal static string PlayerBodyLine(InstallDecisions decisions) => "The player's body: " + decisions.Bodies;

    /// The load order list's word for how a clash came out (it showed the enum's name, "[MergedClean]").
    internal static string ClashTag(ClashKind k) => k switch
    {
        ClashKind.Overridden => "⚠ Clash:",
        ClashKind.MergedWithOverrides => "⚠ Merged, but some files lost:",
        ClashKind.MergedClean => "Merged:",
        _ => "Same file:",
    };

    // ================================================================== Settings: library, dump, targets, dark mode
    readonly TextBox _sLibrary = new() { Width = 700 }, _sNup = new() { Width = 700 };
    readonly FlowLayoutPanel _targetsPanel = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 4) };


    /// Another copy of the app (the command line) changed settings this one has just taken over.
    void OtherCopySaved(IReadOnlyList<string> fields)
    {
        // (a save inside a row's own event: the rows are made again once that is over)
        if (fields.Contains(nameof(StudioConfig.Targets)) && IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) RefreshTargets(); }));
    }

    void RefreshTargets()
    {
        _sLibrary.Text = _cfg.ModLibrary ?? ""; _sNup.Text = _cfg.GameNup ?? "";
        var rows = new List<Control>();
        var recompBuilds = RecompTargets.Cached;   // the startup look's recomps (null until it has run): for "Move to …"
        foreach (var target in _cfg.Targets.ToList())
        {
            // the switch, the name and folder (on more lines when long), then the buttons at the right edge
            var row = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 2, 0, 2) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var sw = new ToggleSwitch { AccessibleName = $"Install to {target.Name}" };
            sw.SetQuiet(target.Enabled);
            sw.CheckedChanged += (_, _) =>
            {
                // the user's switch: the target is theirs now, the look no longer moves it (SCAN-B2)
                target.SwitchByUser(sw.Checked); _cfg.Save(); Log($"Target {target.Name} {(target.Enabled ? "on" : "off")}"); RefreshMods();
                // its row's "found on this PC" and "Move to …" follow, once this switch's own event is over
                if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) RefreshTargets(); }));
            };
            var remove = new Button { Text = "Remove", AutoSize = true, MinimumSize = new Size(75, 30) };
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(this, RemoveTargetQuestion(target.Name), "Remove target", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                _cfg.Targets.Remove(target); TargetAutoscan.Dismiss(_cfg, target); _cfg.Save(); RefreshTargets(); RefreshMods(); _detectStale = true; RefreshReadiness();
            };
            // a target the startup look added and the user hasn't switched on says so (TargetAutoscan)
            string found1 = target.AutoAdded && !target.Enabled ? "   · found on this PC" : "";
            sw.Anchor = AnchorStyles.Left; remove.Anchor = AnchorStyles.Right;
            row.Controls.Add(sw, 0, 0);
            row.Controls.Add(new Label { Text = $"{target.Name}  ({target.Layout})  {target.Path}{found1}", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(6, 0, 0, 0), UseMnemonic = false }, 1, 0);
            // a recomp target the user switched off, with a newer build found: offered, never done by itself (SCAN-C2)
            if (TargetAutoscan.NewerBuildOffer(_cfg, target, recompBuilds) is { } newer)
            {
                var move = new Button { Text = MoveToNewerText(newer), AutoSize = true };
                move.Click += (_, _) =>
                {
                    Log($"{target.Name} moved to its newer build: {newer.Path} (was {target.Path}; its mods folder is left as it is)", Tone.Info);
                    target.Path = newer.Path; _cfg.Save(); RefreshTargets(); RefreshMods(); _detectStale = true; RefreshReadiness();
                };
                move.Anchor = AnchorStyles.Right;
                row.Controls.Add(move, 2, 0);
            }
            row.Controls.Add(remove, 3, 0);
            rows.Add(row);
        }
        if (_cfg.Targets.Count == 0) rows.Add(new Label { Text = "No targets yet. Add Lichii, Eden, Ryujinx, Ocarina Reborn, Hookshot, Longshot or a custom folder.", AutoSize = true, Tag = "muted" });
        else if (!_cfg.Targets.Any(t => t.Enabled)) rows.Add(new Label { Text = "Every target is switched off: switch on the ones you want mods installed into.", AutoSize = true, Tag = "muted" });
        // No "Found X: [Add X]" rows any more (SCAN-C2, SCAN-UI3): the startup look (TargetAutoscan) adds every
        // emulator, port and recomp it finds as a switched-off target above, by one rule (TargetAutoscan.NotCovered),
        // so there is one way a found install becomes a target. Redrawn when the look has run (LookOnce).
        var detected = DeployTarget.Detect();
        // the drive walk's result is kept between sessions (walked again at most once a day); an install moved or
        // made somewhere new is found again here. It runs the whole startup look with the drive walk, and brings
        // back targets removed before (MainForm.Autoscan.cs)
        var again = new LinkLabel { Text = LookAgainText, AutoSize = true, Padding = new Padding(0, 4, 0, 4) };
        again.LinkClicked += (_, _) =>
        {
            again.Enabled = false; again.Text = "Looking on the drives…";
            (AutoscanAllowed ? LookForTargets(lookAgain: true) : RecompTargets.Rescan())
                .ContinueWith(_ => UI(() => { _detectStale = true; RefreshTargets(); RefreshReadiness(); }), TaskScheduler.Default);
        };
        rows.Add(again);
        if (!detected.Any(d => d.Name == "Lichii") && !_cfg.Targets.Any(t => t.Name.Contains("lichii", StringComparison.OrdinalIgnoreCase)))
        {
            var addLichii = new Button { Text = "Add Lichii…", AutoSize = true };
            addLichii.Click += (_, _) => AddTarget(TargetLayout.Eden, "Lichii");
            rows.Add(addLichii);
        }
        Ui.Replace(_targetsPanel, rows);   // the rows that were there are disposed
        if (!_targetsFitted) { _targetsFitted = true; _targetsPanel.ClientSizeChanged += (_, _) => FitTargets(); }
        FitTargets();
    }

    bool _targetsFitted;

    /// The targets' rows are as wide as the card.
    void FitTargets()
    {
        int w = _targetsPanel.ClientSize.Width;
        if (w < 100) return;
        foreach (var row in _targetsPanel.Controls.OfType<TableLayoutPanel>())
        {
            var size = new Size(w, row.GetPreferredSize(new Size(w, 0)).Height);
            if (row.Size != size) row.Size = size;
        }
    }

    /// Settings › Mods › "Add Eden… / Add Ryujinx… / Add custom folder…" (and "Add Lichii…").
    /// <paramref name="emulator"/>: the emulator's name when it isn't the layout's own (Lichii uses Eden's layout).
    void AddTarget(TargetLayout layout, string? emulator = null)
    {
        string label = emulator ?? layout.ToString();
        string what = layout switch
        {
            TargetLayout.Eden => $"{label}'s user folder (e.g. %APPDATA%\\{label.ToLowerInvariant()}) or its load\\" + DeployTarget.TitleId + " folder",
            TargetLayout.Ryujinx => "Ryujinx's user folder (e.g. %APPDATA%\\Ryujinx) or its mods\\contents\\" + DeployTarget.TitleId + " folder",
            _ => "The emulator's mod folder for this game (it usually ends in " + DeployTarget.TitleId + "): each mod goes in as <ModName>\\romfs\\…",
        };
        if (PickFolder(what) is not { } picked) return;
        // a recomp's folder (Ocarina Reborn, Hookshot: its build, bin or mods) installs into <build>\mods
        if (RecompTargets.FromPicked(picked) is { } recomp) { AddFoundTarget(recomp); return; }
        string path = DeployTarget.NormaliseGameFolder(layout, picked);
        string suggested = layout == TargetLayout.Custom ? Path.GetFileName(path) : label;
        if (TargetFromPick(layout, picked, Prompt("Target name", "Name for this target:", suggested), label) is not { } target) return;
        AddFoundTarget(target);
    }

    /// Adds an emulator folder found or picked in Settings, through the Setup row's own action. True: it is a
    /// target now, on.
    bool AddFoundTarget(DeployTarget target)
    {
        AddRealTarget(new SetupHost(this), target);   // SetupHost.Changed saves the config and refreshes the targets
        bool added = _cfg.Targets.Any(t => t.Enabled && !string.IsNullOrWhiteSpace(t.Path) && PathsEqual.Same(t.Path, target.Path));
        Log(added ? $"Added target {target.Name}: {target.Path}" : $"{target.Name} wasn't added.");
        return added;
    }

    /// Carries out "add this emulator folder" (picked by hand) with the Setup row's own add (SetupActions.AddTarget,
    /// as its "Other folder…"); a folder that is already listed but off is switched back on.
    internal static void AddRealTarget(ISetupHost host, DeployTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Name)) target.Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target.Path));
        SetupActions.AddTarget(host, target);
    }

    /// The target a picked folder and a typed name make. Cancel on the name (null) adds nothing: it used to add the
    /// target anyway, under the layout's name.
    internal static DeployTarget? TargetFromPick(TargetLayout layout, string picked, string? name, string fallbackName) =>
        name == null ? null : new() { Name = name.Length > 0 ? name : fallbackName, Path = DeployTarget.NormaliseGameFolder(layout, picked), Layout = layout };

    /// Emulators found on this PC that aren't a target yet, for one-click adding: the look's own rule
    /// (TargetAutoscan.NotCovered): not a target's folder, and not a recomp that has a target already, whichever
    /// build (SCAN-C2: a newer Longshot build was offered as a second, switched-on Longshot).
    internal static List<DeployTarget> NotYetAdded(IEnumerable<DeployTarget> targets, IEnumerable<DeployTarget> detected) =>
        TargetAutoscan.NotCovered(targets, detected);

    /// Settings › Mods' link that runs the whole look with the drive walk (SCAN-UI2: it said "PC recomps").
    internal const string LookAgainText = "Look for emulators and PC ports again (walks the drives)";

    /// The Remove button's question.
    internal static string RemoveTargetQuestion(string name) =>
        $"Remove target {name}? Mods already installed there stay until you delete them. It won't be added again when the studio looks for emulators and PC ports (\"{LookAgainText}\" brings it back).";

    /// The button that moves a switched-off recomp target to its newer build: "Move to v3.1.0".
    internal static string MoveToNewerText(DeployTarget newer) =>
        RecompTargets.VersionOf(newer) is { } v ? $"Move to {(v.StartsWith('v') ? v : "v" + v)}" : "Move to the newer build";

    /// As above, without the ones the user removed from Settings › Mods (TargetAutoscan.Dismiss): they aren't offered
    /// again until "Look again".
    internal static List<DeployTarget> NotYetAdded(StudioConfig cfg, IEnumerable<DeployTarget> detected) =>
        NotYetAdded(cfg.Targets, detected).Where(d => !TargetAutoscan.IsDismissed(cfg, d)).ToList();

    /// Install with no target on: opens Setup › Emulator (the emulators found there). True: install now.
    bool OfferTarget()
    {
        if (_cfg.Targets.Any(t => t.Enabled)) return true;
        OpenSetup(SetupItem.Emulator);
        Log("Install: nothing was installed (no emulator target is on).");
        return false;
    }

    // ================================================================== the prototype's Mods page (UI-PROTOTYPE-SPEC.md section 3)

    ModListView? _modListView;        // null until the Mods page is built
    LoadOrderFold? _loadFold;
    SidePanel? _modDetailsSide;
    Panel? _modResultSlot;            // a result card for the selected mod (an import), in the details
    WhyLine? _modWhy;                 // the selected mod's clashes and warnings, with a link to the fold
    Panel? _newModRow;                // "New empty mod…", inline under the toolbar
    readonly HashSet<string> _seenClashes = [];
    bool _clashesSeeded;

    /// The Mods page: Library (24L) | preview | Details (26L). The library is two columns of tiles, your mods and
    /// imported ones, in load order, with the Load order fold under it; moves, deletes and clears install at once
    /// with Undo, switches after a short countdown (one install for several switches); the Install button, the
    /// address bar and the Personal / Imported tabs are gone (the install pill and drops replace them).
    TabPage BuildModsTabNew()
    {
        var page = new TabPage("Mods");
        var left = new SidePanel("Mod Library", 344, DockStyle.Left);
        var right = _modDetailsSide = new SidePanel("Details", 376, DockStyle.Right) { Visible = false };

        // ---- toolbar: [Add mod ▾] [Find a mod], and under them [↻ All] [Turn off all] [⋯]
        var toolbar = ModsToolbar(out var add, out var find, out var more);
        _addModButton = add;
        add.Click += (_, _) => AddModMenu().PopupAt(add, new Point(0, add.Height));
        Ui.Tip(more, "Library folder, fixes after a game update");
        more.Click += (_, _) => LibraryMoreMenu().PopupAt(more, new Point(0, more.Height));

        // ---- New empty mod, inline: a prefilled name, "Work in it now" ticked, Enter makes it (no dialog)
        _newModRow = BuildNewModRow();

        // ---- the list
        var list = _modListView = new ModListView { Dock = DockStyle.Fill };
        list.SetClosed(false, _cfg.YourModsClosed);
        list.SetClosed(true, _cfg.ImportedModsClosed);
        list.ClosedChanged += () => { _cfg.YourModsClosed = list.IsClosed(false); _cfg.ImportedModsClosed = list.IsClosed(true); _cfg.Save(); };
        find.TextChanged += (_, _) => list.Filter = find.Text;
        find.KeyDown += (_, e) => { if (e.KeyCode == Keys.Down) { e.SuppressKeyPress = true; list.Selected ??= list.ShownRows.FirstOrDefault()?.Mod; list.FocusTiles(); } };
        list.SelectedChanged += m => { if (m?.Name != _selectedMod?.Name) ShowModDetails(m); };   // keys and right-clicks only look at a mod
        // one click only looks; a double-click works in that mod, as picking it in "Into:" does (its ⏻, ⚠, ↻ and menu
        // still do only what they do); only ⏻, Space / Enter and the menu switch a mod, and the install waits
        list.RowDoubleClicked += WorkInMod;
        list.Switched += async (m, on) => await SwitchMod(m, on);
        list.ToggleRequested += async m => await SwitchMod(m, !m.Enabled);
        list.MoveRequested += async (m, d) => await MoveModInstant(m, d);
        list.MoveToRequested += async (m, i) => await MoveModTo(m, i);
        list.DeleteRequested += async m => await DeleteModInstant(m);
        list.RenameRequested += RenameMod;
        list.MenuRequested += (m, c, p) => { ShowModDetails(m); Popup(ModMenuNew(m), c, p); };
        list.RebuildRequested += async m => await Reimport([m]);
        var under = (TableLayoutPanel)more.Parent!;
        under.Controls.Add(_reimportAll = ReimportAllButton(add), 0, 0);
        under.Controls.Add(_turnOffAll = TurnOffAllButton(add), 1, 0);
        list.ClashClicked += m => _loadFold?.ShowClashOf(m);
        list.AddModRequested += c => AddModMenu().PopupAt(c, new Point(0, c.Height));
        list.GoToCharactersRequested += () => ShowTab("Characters");

        // ---- the Load order fold (bottom): 2L folded, 40% of the panel open
        var fold = _loadFold = new LoadOrderFold { Dock = DockStyle.Bottom };
        fold.Open = _cfg.UiFolds.TryGetValue(fold.Key, out bool open) && open;
        fold.Toggled += () => { _cfg.UiFolds[fold.Key] = fold.Open; _cfg.Save(); FitFold(); };
        fold.LetWin += async (c, b) => await LetWinInstant(c, b);
        fold.TurnOff += async (_, b) => { if (_studio.Library.Mods.FirstOrDefault(x => x.Name == b.Name) is { } mod) await SwitchMod(mod, false); };
        fold.KeepAsIs += c =>
        {
            // load order is per mod, so the answer covers every file these mods clash on; remembered across restarts
            var settled = ClashFixes.Settled(c, _lastPlan?.Clashes ?? [c]);
            _keptClashes.Accept(settled);
            Toast(Tone.Info, $"{c.Winner.Info.Name} keeps winning over {ClashFixes.Loser(c).Info.Name}" + (settled.Count > 1 ? $" ({settled.Count} files)" : "") +
                             ". You won't be asked again unless the clash changes.");
            ShowClashSummary();
            UpdateModRows();
        };
        void FitFold() { int h = fold.WantedHeight(left.Body.ClientSize.Height); if (fold.Height != h) fold.Height = h; }
        left.Body.Resize += (_, _) => FitFold();
        fold.FontChanged += (_, _) => FitFold();

        // docking runs from the last added: the toolbar on top, the new-mod row under it, the fold at the bottom
        left.Body.Controls.Add(list);
        left.Body.Controls.Add(fold);
        left.Body.Controls.Add(_newModRow);
        left.Body.Controls.Add(toolbar);
        left.Body.AutoScroll = false;
        FitFold();

        // ---- centre: the welcome card (first run, part C's) above the preview
        var centre = new Panel { Dock = DockStyle.Fill };
        _modPreview.Stage.Controls.Add(new Label { Text = "3D preview", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" });
        _modPreview.Dock = DockStyle.Fill;
        WireModModelPicker();
        centre.Controls.Add(_modPreview);
        // integration: part C's card, with its checklist filled and Done wired (null once seen)
        _modsCentre = centre;
        if (BuildWelcomeCard() is { } welcome) { welcome.Dock = DockStyle.Top; centre.Controls.Add(welcome); }
        KeepWelcomeInReach(centre);

        // ---- details
        _modDetails.Dock = DockStyle.Fill; _modDetails.Padding = new Padding(0); _modDetails.AutoScroll = true;
        right.Body.Controls.Add(_modDetails);
        right.Body.AutoScroll = false;

        page.Controls.Add(centre);
        page.Controls.Add(right);
        page.Controls.Add(left);
        // widths from the font: 24L | at least 18L | 26L, the sides giving way (down to 60%) on a narrow window
        void Fit()
        {
            int l = Metrics.L(page), cw = page.ClientSize.Width;
            if (cw <= 0) return;
            int lw = 24 * l, rw = right.Visible ? 26 * l : 0;
            float k = Math.Clamp((cw - 18f * l) / Math.Max(1, lw + rw), .6f, 1f);
            int nl = (int)(lw * k), nr = (int)(26 * l * k);
            if (left.Width != nl) left.Width = nl;
            if (right.Width != nr) right.Width = nr;
        }
        // gaps S (and half of it), from the page's font: set again when the font or the DPI changes
        int spacedFor = -1;
        void Space()
        {
            int s = Metrics.S(page);
            if (s == spacedFor) return;
            spacedFor = s;
            add.Margin = new Padding(0, 0, s, 0);
            find.Margin = more.Margin = Padding.Empty;
            _reimportAll!.Margin = _turnOffAll!.Margin = new Padding(0, 0, s, 0);
            under.Margin = new Padding(0, s, 0, 0);
            toolbar.Padding = new Padding(0, s / 4, 0, s);
            list.Padding = new Padding(0, 0, s / 4, 0);
            if (_newModRow != null) _newModRow.Padding = new Padding(0, 0, 0, s);
        }
        page.Layout += (_, _) => { Space(); Fit(); };
        right.VisibleChanged += (_, _) => Fit();
        page.FontChanged += (_, _) => { Space(); Fit(); };
        page.DpiChangedAfterParent += (_, _) => { Space(); Fit(); };

        // a mod chosen in the chip (part C) or here: the tiles' "✓ Working" and the details follow
        WorkingModChanged += _ => { if (IsDisposed) return; UpdateWorkingMarks(); if (_selectedMod != null) ShowModDetails(_selectedMod); };
        // typed into the details and the window closed at once: kept
        SaveDetailsOnClose(this, SaveModInfoFields);
        // deletes still waiting for their Undo time go to the Recycle Bin now (the next start sweeps any left)
        FormClosed += (_, _) => ExpireAllStashes();
        // switches still waiting for their install: closing asks nothing and installs nothing (they are saved; the
        // next start shows them as changes waiting, as before)
        FormClosing += (_, _) => Countdown.Cancel();
        FormClosed += (_, _) => Countdown.Dispose();
        Disposed += (_, _) => Countdown.Dispose();   // (a window disposed without closing: nothing fires after)
        OnTheme(fold.ApplyTheme);   // the rows are rebuilt by RefreshMods on a theme change
        return page;
    }

    /// The library's toolbar, [Add mod ▾] [Find a mod] over a row that ends in [⋯], without its actions (BuildModsTabNew
    /// wires them and puts the two buttons for all mods before the ⋯).
    /// Both buttons are 1.75 lines high, sized from their font only (on a font or DPI change, and whenever something
    /// else resizes them, such as AutoScale's pass at 144 dpi, which used to leave Add mod twice the Find box's
    /// height); the Find box sits in the middle of the row.
    internal static TableLayoutPanel ModsToolbar(out Button add, out TextBox find, out Button more)
    {
        var addButton = add = new Button { Text = "Add mod ▾", AutoSize = false, Tag = "primary", Margin = Padding.Empty, Padding = Padding.Empty };
        void Fit()
        {
            int s = Metrics.S(addButton);
            var size = new Size(TextRenderer.MeasureText(addButton.Text, addButton.Font).Width + 2 * s, Metrics.ButtonH(addButton));
            if (addButton.Size != size) addButton.Size = size;
        }
        add.FontChanged += (_, _) => Fit();
        add.DpiChangedAfterParent += (_, _) => Fit();
        add.Resize += (_, _) => Fit();
        add.TextChanged += (_, _) => Fit();
        Fit();
        find = new TextBox { PlaceholderText = "Find a mod", Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "Find a mod" };
        more = Theme.MoreButton("More library actions");
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var under = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        under.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        under.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        under.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        under.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        under.Controls.Add(more, 2, 0);
        toolbar.Controls.Add(add, 0, 0); toolbar.Controls.Add(find, 1, 0);
        toolbar.Controls.Add(under, 0, 1); toolbar.SetColumnSpan(under, 2);
        return toolbar;
    }

    /// The library's "⋯": the library folder and the fixes after a game update. (Refresh left it for the top bar's
    /// ↻ Refresh, MainForm.TabRefresh.cs.)
    internal ContextMenuStrip LibraryMoreMenu() => Menu(
        ("Library folder…", () => { if (PickFolder("Mod library folder", _cfg.ModLibrary) is { } f && LibraryFolderOk(f)) { _cfg.ModLibrary = f; _cfg.Save(); _studio.ResetLibrary(); RefreshSettings(); RefreshMods(); } }),
        ("Fix mods after a game update…", () => { using (var d = new GameUpdateDialog(_studio)) d.ShowDialog(this); _studio.ResetLibrary(); RefreshSettings(); RefreshMods(); }));

    /// [Add mod ▾]: import a downloaded mod, paste a path, or a new empty mod (inline).
    ContextMenuStrip AddModMenu() => Menu(
        ("Import a downloaded mod… (.zip .7z .rar)", async () =>
        {
            if (PickFile("Mod packages (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar|All files|*.*") is { } f) await ImportMod(f);
        }),
        ("Import a mod folder…", async () => { if (PickFolder("Mod folder (it holds romfs\\ or Model\\, Pack\\ …)") is { } f) await ImportMod(f); }),
        ("Paste path", async () =>
        {
            string path = Clipboard.ContainsText() ? Clipboard.GetText().Trim().Trim('"') : "";
            if (path.Length > 0 && (File.Exists(path) || Directory.Exists(path))) await OpenPath(path);   // any file or folder goes where it belongs
            else Toast(Tone.Warn, path.Length == 0 ? "Copy the path of a mod, model or other file first, then Paste path." : $"Nothing is at {path}. Copy the path of a file or folder, then Paste path.");
        }),
        ("-", null),
        ("New empty mod…", ShowNewModRow));

    /// The inline "New empty mod" row: a prefilled name and "Work in it now" (ticked); Enter makes it, Esc closes.
    Panel BuildNewModRow()
    {
        var row = new Panel { Dock = DockStyle.Top, Visible = false };   // its bottom gap (S) is set with the page's spacing
        var name = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Name of the new mod" };
        var work = new CheckBox { Text = "Work in it now", Checked = true, AutoSize = true, Dock = DockStyle.Right };
        var make = new Button { Text = "Make it", AutoSize = true, Dock = DockStyle.Right, Tag = "primary" };
        var close = new Button { Text = "×", AutoSize = true, Dock = DockStyle.Right, AccessibleName = "Close" };
        void Make()
        {
            string n = name.Text.Trim();
            if (n.Length == 0) { name.Focus(); return; }
            LibraryMod made;
            try { made = _studio.Library.Create(n); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Toast(Tone.Warn, $"Couldn't make “{n}”: {e.Message}"); return; }
            row.Visible = false;
            if (work.Checked) SetWorkingMod(made.Folder);
            _selectedMod = made;
            RefreshMods();
            _modListView?.FlashLanding(made.Name);
            Log($"Created {made.Folder}. {EmptyModHint}");
            Toast(Tone.Good, work.Checked ? $"Made {made.Info.Name}: you're working in it now" : $"Made {made.Info.Name}");
        }
        name.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Make(); }
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; row.Visible = false; }
        };
        make.Click += (_, _) => Make();
        close.Click += (_, _) => row.Visible = false;
        row.Controls.Add(name);
        row.Controls.Add(work);
        row.Controls.Add(make);
        row.Controls.Add(close);
        row.Layout += (_, _) =>
        {
            int s = Metrics.S(row);
            if (work.Padding.Left != s) work.Padding = new Padding(s, 0, 0, 0);
            int h = Math.Max(name.PreferredHeight, make.PreferredSize.Height) + row.Padding.Vertical;
            if (row.Height != h) row.Height = h;
        };
        row.Tag = name;
        return row;
    }

    void ShowNewModRow()
    {
        if (_newModRow is not { Tag: TextBox name } row) { NewMod(); return; }
        name.Text = NewModName(_studio.Library);
        row.Visible = true;
        name.Focus();
        name.SelectAll();
    }

    /// "New mod", or "New mod 2"… when that is taken.
    internal static string NewModName(ModLibrary lib)
    {
        string name = "New mod";
        for (int i = 2; lib.Mods.Any(m => m.Name.Equals(ModLibrary.SafeName(name), StringComparison.OrdinalIgnoreCase)) || Directory.Exists(Path.Combine(lib.Root, ModLibrary.SafeName(name))); i++)
            name = $"New mod {i}";
        return name;
    }

    /// Mods › ↻ Refresh (top bar, F5): the library read again from disk, what was typed in the details saved first.
    void RefreshLibraryFromDisk()
    {
        SaveModInfoFields();
        _studio.Library.Reload();
        ClearTextureCache();
        var keep = _selectedMod?.Name;
        _selectedMod = keep != null ? _studio.Library.Mods.FirstOrDefault(m => m.Name == keep) : null;
        RefreshMods();
        if (_selectedMod != null) _ = PreviewMod(_selectedMod);
        Log($"Mods: refreshed the library ({_studio.Library.Mods.Count} mods)");
    }

    // ------------------------------------------------------------------ the list's content

    string? _sweptRoot;

    void RefreshModsNew(ModLibrary lib)
    {
        if (_sweptRoot != lib.Root)
        {
            // deletes from a run that ended before their Undo time was up go to the Recycle Bin now
            _sweptRoot = lib.Root;
            _ = SweepTrash(lib.Root);
        }
        // kept clashes of mods no longer in the library are dropped (a delete still within its Undo time counts as there)
        if (lib.Mods.Count > 0 && Directory.Exists(lib.Root))
            _keptClashes.Prune(lib.Mods.Select(m => m.Name).Concat(_stashes.Values.Select(s => s.Name)));
        _modListView!.SetMods(ModRowsNew(lib));
        var sel = _selectedMod != null ? lib.Mods.FirstOrDefault(m => m.Name == _selectedMod.Name) : null;
        ShowClashSummary();
        ShowModDetails(sel);
        RefreshInstallState();
        PushInstallStatus();
    }

    List<ModListView.RowInfo> ModRowsNew(ModLibrary lib)
    {
        string? working = WorkingMod?.Root;
        return lib.Mods.Select(m =>
        {
            var (text, warn, tip) = ModRowNew(m);
            bool older, made;
            try { older = m.Facts.OlderBuilds.Count > 0; made = m.Facts.MadeHere > 0; } catch (Exception) { older = made = false; }
            return new ModListView.RowInfo(m, text, warn, tip, working != null && PathsEqual.Same(m.Folder, working), older, ModRowBase(m), made);
        }).ToList();
    }

    /// A row's second line: the clash note (Warn) when the mod is on and loses or wins a clash that needs the
    /// user, otherwise its files and author.
    (string Text, bool Warn, string? Tip) ModRowNew(LibraryMod m)
    {
        var note = m.Enabled ? ModListView.ClashNote(m, ClashFixes.Open(ClashesOf(m), _keptClashes)) : null;
        return note != null ? (note, true, "Click to see the clash and choose which mod wins.") : (ModRowBase(m), false, null);
    }

    void UpdateWorkingMarks()
    {
        if (_modListView == null) return;
        string? working = WorkingMod?.Root;
        foreach (var r in _modListView.Rows) r.Working = working != null && PathsEqual.Same(r.Mod.Folder, working);
    }

    // ------------------------------------------------------------------ the fold

    void ShowLoadOrderFold()
    {
        if (_loadFold is not { } fold) return;
        fold.Adopt(_loadOrder);   // the kept list moves out of the old terminal strip
        if (_lastPlan == null) { fold.SetSummary(_planError != null ? "Couldn't check: " + _planError : LoadOrderFold.Summary(null, 0, 0), _planError != null); fold.SetClashes([]); return; }
        var open = ClashFixes.Open(_lastPlan.Clashes, _keptClashes);
        fold.SetSummary(LoadOrderFold.Summary(_lastPlan.Enabled.Count, _lastPlan.Files.Count, open.Count), open.Count > 0);
        fold.SetClashes(open);
        // it opens by itself once for a clash that is new (not for those already there at start-up)
        bool fresh = ClashFixes.OpensItself(open, _seenClashes);
        if (fresh && _clashesSeeded) fold.Open = true;
        _clashesSeeded = true;
    }

    // ------------------------------------------------------------------ details

    void BuildModDetailsNew(LibraryMod m)
    {
        int l = Metrics.L(this), s = Metrics.S(this);
        var title = new Label { Text = m.Info.Name, Dock = DockStyle.Top, AutoEllipsis = true, UseMnemonic = false, Font = Theme.Shared(Theme.FontKind.Title, 13f), Tag = "gold", Height = (int)(Theme.Shared(Theme.FontKind.Title, 13f).GetHeight() * 1.4f) };
        var state = new Label { Text = ModStateLine(m, _waiting?.Count ?? 0, _waiting != null), Dock = DockStyle.Top, Height = l + s, UseMnemonic = false, Tag = m.Enabled ? "good" : "muted" };
        bool working = WorkingMod is { } wm && PathsEqual.Same(wm.Root, m.Folder);
        Control workRow;
        if (working) workRow = new Label { Text = "✓ You're working in this mod", Dock = DockStyle.Top, Height = l + s, Tag = "gold", UseMnemonic = false };
        else
        {
            var b = Btn("Work in this mod", (_, _) => { SetWorkingMod(m.Folder); UpdateWorkingMarks(); ShowModDetails(m); Toast(Tone.Info, $"Working in {m.Info.Name}: your saves go into it."); });
            Ui.Tip(b, "Your saves go into the mod you're working in (“Into:” at the top). Looking at a mod doesn't change it.");
            workRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Controls = { b } };
        }
        var slot = _modResultSlot = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

        var name = new TextBox { Text = m.Info.Name, Dock = DockStyle.Fill };
        var author = new TextBox { Text = m.Info.Author ?? "", Dock = DockStyle.Fill, PlaceholderText = "optional" };
        var version = new TextBox { Text = m.Info.Version ?? "", Dock = DockStyle.Fill, PlaceholderText = "optional" };
        var desc = new TextBox { Text = m.Info.Description ?? "", Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, PlaceholderText = "What does this mod change?" };
        int gap = Math.Max(1, s / 4);   // above and below each box
        var form = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding(0, gap, 0, 0) };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        // the labels are the page's font in bold (it follows the text size setting)
        var labelFont = Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, _modDetails.Font.Size - 0.5f), FontStyle.Bold);
        void Field(string label, Control box, int lines)
        {
            form.RowStyles.Add(new RowStyle(SizeType.Absolute, lines * l + s + 2 * gap));
            form.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Font = labelFont, Padding = new Padding(0, 0, s, 0) });
            box.Margin = new Padding(0, gap, 0, gap);
            form.Controls.Add(box);
        }
        Field("Name", name, 1); Field("Author", author, 1); Field("Version", version, 1); Field("About", desc, 3);
        var saved = new Label { Dock = DockStyle.Top, Height = l, Tag = "good", Text = "", TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
        var fields = _modInfoFields = new ModInfoFields(m, name, author, version, desc);
        fields.SaveOnLeave(() => { Log($"Saved details of {m.Name}"); ShowSavedModInfo(m); if (!title.IsDisposed) title.Text = m.Info.Name; }, saved);

        var why = _modWhy = new WhyLine { Dock = DockStyle.Top, AutoSize = false, Height = 0, UseMnemonic = false };
        ShowModWhy(why, m);
        why.Resize += (_, _) => { if (why.Height > 0) FitWhy(why); };
        why.FontChanged += (_, _) => FitWhy(why);

        var files = new ListBox { Dock = DockStyle.Top, HorizontalScrollbar = false, IntegralHeight = false };
        files.BeginUpdate();
        files.Items.AddRange(m.Facts.Files.Select(f => (object)FileLine(f.RomfsPath)).ToArray());
        files.EndUpdate();
        var filesList = new FoldingList(files, _filesExpanded)
        {
            Caption = open => $"Files ({files.Items.Count}){(open || files.Items.Count <= 1 ? "" : "  — click to show all")}",
            BodyHeight = open => open ? 1 : files.ItemHeight + Metrics.S(files) / 2,
        };
        var partsPanel = ModPartsPanel(m);
        void PlaceParts()
        {
            if (partsPanel == null || partsPanel.Parent != _modDetails) return;
            partsPanel.Dock = _filesExpanded ? DockStyle.Bottom : DockStyle.Top;
            if (_filesExpanded) _modDetails.Controls.SetChildIndex(partsPanel, _modDetails.Controls.GetChildIndex(form));
            else _modDetails.Controls.SetChildIndex(partsPanel, 0);
        }
        void Expanded()
        {
            bool on = _filesExpanded = filesList.Open;
            PlaceParts();
            filesList.SizesItself = !on;
            filesList.Dock = on ? DockStyle.Fill : DockStyle.Top;
            files.HorizontalScrollbar = on;
            filesList.Relayout();
        }
        filesList.OpenChanged += Expanded;
        files.DoubleClick += (_, _) => filesList.Open = !filesList.Open;

        // footer: [Open folder] [Export ▾] [⋯]  (no Save button: the boxes save when left, and on close)
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, s, 0, 0) };
        var openFolder = Btn("Open folder", (_, _) => System.Diagnostics.Process.Start("explorer.exe", m.Folder));
        var export = Btn("Export ▾", (_, _) => { });
        export.Click += (_, _) => Menu(
            ("As a .zip…", async () => await ExportModZip(m)),
            ("As a playable mod…", () => ExportPlayableDialog.ShowFor(this, _studio, m))).PopupAt(export, new Point(0, export.Height));
        var moreActions = Btn("⋯", (_, _) => { });
        moreActions.AccessibleName = "More for this mod";
        moreActions.Click += (_, _) => Menu(
            ("Edit in Workshop", () => { WorkOnWithNotice(m.Folder); SyncTargetCombos(); ShowTab("Files", "Workshop"); }),   // says so, with Undo
            ("Rename…", () => RenameMod(m)),
            ("-", null),
            ("Clear (empty it, with Undo)", async () => await ClearModInstant(m)),
            ("Delete (with Undo)", async () => await DeleteModInstant(m))).PopupAt(moreActions, new Point(0, moreActions.Height));
        footer.Controls.AddRange([openFolder, export, moreActions]);

        // docking runs from the last added: title on top, then state, work row, result slot, fields, saved, why, files
        _modDetails.Controls.Add(filesList);
        if (ShowsEmptyHint(m)) _modDetails.Controls.Add(Muted(EmptyModHint, 3 * l));
        _modDetails.Controls.Add(why);
        _modDetails.Controls.Add(saved);
        _modDetails.Controls.Add(form);
        if (partsPanel != null) _modDetails.Controls.Add(partsPanel);
        _modDetails.Controls.Add(slot);
        _modDetails.Controls.Add(workRow);
        _modDetails.Controls.Add(state);
        _modDetails.Controls.Add(title);
        _modDetails.Controls.Add(footer);
        Expanded();
        Theme.Apply(_modDetails);
    }

    /// The details' problem line: the selected mod's clashes and warnings, with a link that opens the fold at them.
    void ShowModWhy(WhyLine why, LibraryMod m)
    {
        List<Clash> open = m.Enabled ? ClashFixes.Open(ClashesOf(m), _keptClashes) : [];
        List<string> warnings = m.Enabled && _lastPlan != null ? WarningsOf(m, _lastPlan) : [];
        var text = ModWhyText(m, open, warnings);
        // a body this mod changes that another mod's hides: the fix is to turn one off, from here
        bool hidden = open.Count == 0 && _lastPlan != null && _lastPlan.Decisions.OfKind(DecisionKind.PlayerBody)
            .Any(d => d.Outcome == DecisionOutcome.Winner && d.Winner!.Name != m.Name && d.Mods.Any(x => x.Name == m.Name));
        var state = text == null ? GateState.Ready
            : hidden ? GateState.Closed(text, $"Turn off {m.Info.Name}", () => _ = SwitchMod(m, false))
            : GateState.Closed(text, "Show in Load order", () => _loadFold?.ShowClashOf(m));
        why.Set(state);
        FitWhy(why);
    }

    /// The plan's warnings about <paramref name="m"/>: its own ("Name: …") and the ones of the plan's decisions it
    /// is part of (the player's body, versions of one mod, code patches…), each once.
    internal static List<string> WarningsOf(LibraryMod m, DeployPlan plan) =>
        [.. plan.Warnings.Where(w => w.StartsWith(m.Name + ":", StringComparison.Ordinal))
            .Concat(plan.Decisions.WarningsOf(m.Name)).Distinct(StringComparer.Ordinal)];

    /// The details' problem line: the first clash in words (what this mod wins or loses, and to whom) and the first
    /// warning in full, with how many more of each (it said "⚠ 1 clash, 2 warnings." and named nothing). Null: none.
    internal static string? ModWhyText(LibraryMod m, IReadOnlyList<Clash> open, IReadOnlyList<string> warnings)
    {
        if (open.Count + warnings.Count == 0) return null;
        var parts = new List<string>();
        if (open.Count > 0)
        {
            var c = open[0];
            string first = c.Winner.Name == m.Name ? $"Wins {c.What} over {ClashFixes.Loser(c).Info.Name}" : $"Loses {c.What} to {c.Winner.Info.Name}";
            parts.Add(first + (open.Count > 1 ? $" (+{open.Count - 1} more clash{(open.Count == 2 ? "" : "es")})." : "."));
        }
        if (warnings.Count > 0) parts.Add(warnings[0] + (warnings.Count > 1 ? $" (+{warnings.Count - 1} more warning{(warnings.Count == 2 ? "" : "s")} in Load order)" : ""));
        return "⚠ " + string.Join(" ", parts);
    }

    /// The problem line's height: what its text wraps to in the details' width (0 when there is nothing to say).
    void FitWhy(WhyLine why)
    {
        int w = Math.Max(Metrics.L(why) * 4, (why.Parent?.ClientSize.Width ?? why.Width) - why.Padding.Horizontal);
        int h = string.IsNullOrEmpty(why.Text) ? 0
            : TextRenderer.MeasureText(why.Text, why.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height + Metrics.S(why);
        if (why.Height != h) why.Height = h;
    }

    // ---- end of the new Mods page
}
