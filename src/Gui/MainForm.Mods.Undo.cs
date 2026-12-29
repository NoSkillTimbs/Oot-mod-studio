using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

// OWNER: D
/// Installs with Undo on the Mods tab (decision 1): move, delete and clear install at once and offer Undo in a
/// toast; delete and clear set the folder aside (ModUndo) instead of asking. Switching a mod on or off installs
/// after a short wait (1.5.1: <see cref="InstallCountdown"/>, about 7 s after the last switch), so several mods can
/// be switched in a row and installed once, and nothing is asked on the way. The install pill's state is fed from
/// here (SetInstallStatus, part C shows it).
public sealed partial class MainForm
{
    bool _lastInstallFailed;
    readonly Dictionary<string, StashedMod> _stashes = new(StringComparer.OrdinalIgnoreCase);   // by stash folder: deletes and clears whose Undo is still on offer
    // mods switched on since the last install: the clashes they make are said after it (NoteSwitchClashes)
    readonly HashSet<string> _switchedOn = new(StringComparer.OrdinalIgnoreCase);
    DeployPlan? _installedPlan;         // the plan the last install used (from its own run: no second plan)
    InstallCountdown? _countdown;

    /// Tests set a shorter wait (ms) before switches install; 0: the real one (7 s).
    internal static int InstallDelayMsForTests;

    /// The last clash note said after an install (its text and links), for tests: toasts are their own windows.
    internal (string Text, ToastAction[] Actions)? LastSwitchClashNote;

    // ------------------------------------------------------------------ pure parts (tested)

    /// The details' state line: "On · installed", "On · 3 changes waiting", "Off", plus "Imported package".
    /// <paramref name="waiting"/>: changes waiting to install (all mods); <paramref name="known"/>: the plan is known.
    internal static string ModStateLine(LibraryMod m, int waiting, bool known)
    {
        string state = !m.Enabled ? "Off"
            : !known ? "On · checking…"
            : waiting > 0 ? $"On · {waiting} change{(waiting == 1 ? "" : "s")} waiting"
            : "On · installed";
        return m.IsImported ? state + " · Imported package" : state;
    }

    /// What was typed in the details is saved when the window closes (it used to be lost if the window was closed
    /// straight after typing).
    internal static void SaveDetailsOnClose(Form form, Action save) => form.FormClosing += (_, _) => save();

    /// Tells the install pill (part C) what is true now: targets, changes waiting, an install running or failed.
    void PushInstallStatus()
    {
        if (IsDisposed) return;
        int on = _cfg.Targets.Count(t => t.Enabled);
        // a target that is there but off (the startup look adds what it finds off): "Switch on Lichii to install"
        string? off = on == 0 ? TargetAutoscan.SuggestedOff(_cfg)?.Name : null;
        SetInstallStatus(InstallStatus.From(on, _waiting?.Count ?? 0, _jobs.IsRunning(InstallJob) || _writes.InstallWaiting, _lastInstallFailed, _planError,
                                            _lastPlan == null && _planError == null, off)
            .CountingDown(_countdown, _waiting?.Count ?? 0));
    }

    // ------------------------------------------------------------------ switch

    /// The wait before switches install. It stands still while a mod is being written (a swap, a build, an Apply)
    /// or an install runs, and goes on when they end; when it is up, one install takes every switch in.
    InstallCountdown Countdown
    {
        get
        {
            if (_countdown != null) return _countdown;
            var c = _countdown = new InstallCountdown { DelayMs = InstallDelayMsForTests > 0 ? InstallDelayMsForTests : InstallCountdown.DefaultDelayMs };
            c.Writes = _writes;   // the mods' write sessions hold it (the Install button's tooltip says what they write)
            c.Hold = () => !IsDisposed && (_jobs.IsRunning(InstallJob) || _jobs.IsQueued(InstallJob) || _studio.Installing);
            c.Due += () =>
            {
                if (IsDisposed || Life.IsCancellationRequested) return;
                Log("Installing the mods you switched.");
                _ = DeployNow();
            };
            return c;
        }
    }

    /// The × in the Install button: nothing is installed; the switches stay (saved) and wait as changes to
    /// install, which the install check (held during the countdown) now shows.
    void CountdownCancelled()
    {
        Log("Install cancelled: the mods stay switched as they are, waiting to be installed (Install, or switch one again).");
        RefreshInstallState();
        PushInstallStatus();
    }

    /// Switches a mod on or off at once (saved; its tile shows it) and starts the install countdown: one install
    /// about 7 s after the last switch, so several can be switched in a row. Nothing is asked: a clash it makes is
    /// said after the install, with [Turn off …] (<see cref="NoteSwitchClashes"/>). <paramref name="deploy"/>
    /// false: the caller installs (an import turning several mods on). True when the mod ended up as asked.
    Task<bool> SwitchMod(LibraryMod m, bool on, bool offerUndo = true, bool deploy = true) =>
        Task.FromResult(SwitchModNow(m, on, offerUndo, deploy));

    bool SwitchModNow(LibraryMod m, bool on, bool offerUndo, bool deploy)
    {
        var lib = _studio.Library;
        var tile = _modListView?.RowOf(m.Name);
        if (m.Enabled == on) { tile?.SetOn(on); return true; }
        m.Enabled = on;
        if (on) _switchedOn.Add(m.Name); else _switchedOn.Remove(m.Name);
        lib.Save();
        Log($"{m.Name} turned {(on ? "on" : "off")}");
        if (tile != null)
        {
            tile.SetOn(on);
            var (text, warn, tip) = ModRowNew(m);
            tile.Sub = text; tile.SubWarn = warn; tile.Tip = tip;
        }
        if (_selectedMod?.Name == m.Name) ShowModDetails(m);
        if (deploy) Countdown.Poke();
        if (offerUndo)
            Toast(Tone.Info, $"{m.Info.Name} {(on ? "on" : "off")}" + (deploy ? $" · installs in {Countdown.SecondsLeft} s" : ""),
                  new ToastAction("Undo", () => UndoSwitch(m.Name, !on)));
        return true;
    }

    Button? _turnOffAll;

    /// The library toolbar's Turn off all, beside ↻ All.
    Button TurnOffAllButton(Button like)
    {
        var b = AllModsButton("Turn off all", "Turn off every mod", like);
        Ui.Tip(b, "Turns every mod off. Nothing is deleted, and Undo turns the same ones back on.");
        b.Click += (_, _) => TurnOffAll();
        return b;
    }

    /// Every mod off, with one install after the countdown and one Undo for the ones that were on.
    internal void TurnOffAll()
    {
        var on = _studio.Library.Mods.Where(m => m.Enabled).ToList();
        if (on.Count == 0) { Toast(Tone.Info, "All mods are off already."); return; }
        foreach (var m in on) SwitchModNow(m, false, offerUndo: false, deploy: false);
        Countdown.Poke();
        Toast(Tone.Info, $"{on.Count} mod{(on.Count == 1 ? "" : "s")} turned off · installs in {Countdown.SecondsLeft} s",
              new ToastAction("Undo", () => { foreach (var m in on) UndoSwitch(m.Name, true); }));
    }

    void UndoSwitch(string name, bool on)
    {
        if (_studio.Library.Mods.FirstOrDefault(x => x.Name == name) is not { } m || m.Enabled == on) return;
        SwitchModNow(m, on, offerUndo: false, deploy: true);
        Log($"Undo: {m.Name} turned {(on ? "on" : "off")} again");
    }

    /// After an install: the clashes that the mods switched on since the last one make and nobody has answered yet,
    /// said where the user is, never asked: who wins for now (the load order), with [Turn off …] (the other mod
    /// goes off, through the countdown), [Keep both] (remembered, as the old question's Keep both was) and [Show]
    /// (the Load order fold at it). It replaces the "Turning on X causes N clashes" window that stopped every switch.
    void NoteSwitchClashes(DeployPlan plan)
    {
        if (_switchedOn.Count == 0 || IsDisposed) return;
        var names = _switchedOn.ToList();
        _switchedOn.Clear();
        var lib = _studio.Library;
        int said = 0, more = 0;
        foreach (var name in names)
        {
            if (lib.Mods.FirstOrDefault(x => x.Name == name) is not { Enabled: true } m) continue;
            var fresh = _keptClashes.Unaccepted(ClashesOf(m, plan).Where(c => c.NeedsAttention));
            if (fresh.Count == 0) continue;
            if (++said > 3) { more += fresh.Count; continue; }   // a few notes at most; the fold lists them all
            var others = fresh.SelectMany(c => c.Mods).Where(o => o.Name != m.Name).GroupBy(o => o.Name).Select(g => g.First()).ToList();
            var first = fresh[0];
            var actions = new List<ToastAction>
            {
                new(others.Count == 1 ? $"Turn off {others[0].Info.Name}" : "Turn them off", () =>
                {
                    foreach (var o in others)
                        if (_studio.Library.Mods.FirstOrDefault(x => x.Name == o.Name) is { Enabled: true } other)
                        {
                            SwitchModNow(other, false, offerUndo: true, deploy: true);
                            Log($"Turned off {other.Name} to avoid the clash.");
                        }
                }),
                new("Keep both", () =>
                {
                    _keptClashes.Accept(fresh);   // Install doesn't ask about these again (as the old Keep both)
                    ShowClashSummary();
                    UpdateModRows();
                    Log($"Kept both: {first.Winner.Info.Name} wins by the load order. You won't be told again unless the clash changes.");
                }),
                new("Show", () => { ShowTab("Mods"); _loadFold?.ShowClash(first); }),
            };
            string text = SwitchClashText(m.Info.Name, others.Select(o => o.Info.Name).ToList(), fresh.Count, first.Winner.Info.Name);
            LastSwitchClashNote = (text, [.. actions]);
            Toast(Tone.Warn, text, [.. actions]);
        }
        if (more > 0) Log($"  {ClashCount(more)} more from mods switched on: see Load order.");
    }

    /// The note after an install: "Ruto Pack clashes with Malon swap (2 files): Malon swap wins for now, by the load order."
    internal static string SwitchClashText(string mod, IReadOnlyList<string> others, int clashes, string winner) =>
        $"{mod} clashes with {string.Join(", ", others)}{(clashes > 1 ? $" ({clashes} files)" : "")}: {winner} wins for now, by the load order.";

    // ------------------------------------------------------------------ move

    /// ▲▼, Alt+Up/Down and the menu's moves: within the mod's group.
    async Task MoveModInstant(LibraryMod m, int delta)
    {
        var group = ModOrder.Group(_studio.Library, m.IsImported);
        int i = group.FindIndex(x => x.Name == m.Name);
        if (i < 0) return;
        int to = Math.Clamp(i + delta, 0, group.Count - 1);
        if (to != i) await MoveModTo(m, to);
    }

    /// Moves a mod to a place in its group (a drop, ▲▼), installs if it is on, with Undo.
    async Task MoveModTo(LibraryMod m, int groupIndex)
    {
        var lib = _studio.Library;
        if (lib.Mods.FirstOrDefault(x => x.Name == m.Name) is not { } mod) return;
        int from = ModOrder.MoveInGroup(lib, mod, groupIndex);
        if (from < 0) return;
        int place = lib.Mods.IndexOf(mod) + 1;
        _selectedMod = mod;
        RefreshMods();
        _modListView?.FlashLanding(mod.Name);
        Toast(Tone.Info, $"{mod.Info.Name} moved to {place}" + (mod.Enabled ? " · installing" : ""),
              new ToastAction("Undo", () => _ = UndoMove(mod.Name, from)));
        if (mod.Enabled) await DeployNow();
    }

    async Task UndoMove(string name, int groupIndex)
    {
        var lib = _studio.Library;
        if (lib.Mods.FirstOrDefault(x => x.Name == name) is not { } m) return;
        ModOrder.MoveInGroup(lib, m, groupIndex);
        _selectedMod = m;
        RefreshMods();
        _modListView?.FlashLanding(m.Name);
        Toast(Tone.Info, $"Undone: {m.Info.Name} is back at {lib.Mods.IndexOf(m) + 1}" + (m.Enabled ? " · installing" : ""));
        if (m.Enabled) await DeployNow();
    }

    /// The fold's Let “B” win: B moves just above the winner, then installs, with Undo. It counts as an answer.
    async Task LetWinInstant(Clash c, LibraryMod b)
    {
        var lib = _studio.Library;
        var why = ClashFixes.LetWin(lib, c, b, out int was);
        if (why != null) { Toast(Tone.Warn, why); return; }
        if (lib.Mods.FirstOrDefault(x => x.Name == b.Name) is not { } mod) return;
        // the choice is an answer: Install (Ctrl+I, the pill) doesn't ask about these mods' clash again, here or
        // after a restart, unless the clash changes
        var settled = ClashFixes.Settled(c, _lastPlan?.Clashes ?? [c]);
        _keptClashes.Accept(settled);
        _selectedMod = mod;
        RefreshMods();
        _modListView?.FlashLanding(mod.Name);
        Toast(Tone.Info, $"{mod.Info.Name} now wins {(settled.Count > 1 ? $"{settled.Count} files" : c.What)} · installing", new ToastAction("Undo", () => _ = UndoLetWin(mod.Name, was, settled)));
        await DeployNow();
    }

    async Task UndoLetWin(string name, int index, List<Clash> settled)
    {
        var lib = _studio.Library;
        if (lib.Mods.FirstOrDefault(x => x.Name == name) is not { } m) return;
        _keptClashes.Forget(settled);   // back to unanswered, as before the choice
        lib.Move(m, index);
        RefreshMods();
        Toast(Tone.Info, $"Undone: {m.Info.Name} is back at {lib.Mods.IndexOf(m) + 1} · installing");
        await DeployNow();
    }

    // ------------------------------------------------------------------ delete and clear

    /// Delete without a question: the folder is set aside with Undo while its toast shows, then goes to the Recycle Bin. When
    /// it can't be set aside (a file is open elsewhere), today's question and Recycle Bin, and it says why.
    async Task DeleteModInstant(LibraryMod m)
    {
        if (_modInfoFields?.Mod.Name == m.Name) SaveModInfoFields();
        if (await StashInSession(m, clear: false) is not { } outcome) return;
        if (outcome.Stash is not { } s)
        {
            Toast(Tone.Warn, (outcome.Failure ?? $"{m.Name} couldn't be set aside.") + " So it asks before deleting, as before.");
            DeleteMod(m);
            return;
        }
        if (s.WasWorking) { SetWorkingMod(null); SyncTargetCombos(); RefreshModFiles(); }
        if (_selectedMod?.Name == m.Name) _selectedMod = null;
        Log($"Deleted {m.Name} (Undo while its note shows, then it goes to the Recycle Bin)");
        RefreshMods();
        OfferStashUndo(s, $"Deleted {m.Info.Name}");
        if (s.Enabled) await DeployNow();
    }

    /// Clear without a question: everything but mod.json is set aside with Undo while its toast shows (the mod stays, empty).
    async Task ClearModInstant(LibraryMod m)
    {
        bool empty = !Directory.Exists(m.Folder) || !Directory.EnumerateFileSystemEntries(m.Folder)
            .Any(e => !Path.GetFileName(e).Equals("mod.json", StringComparison.OrdinalIgnoreCase) && !(Directory.Exists(e) && !Directory.EnumerateFileSystemEntries(e).Any()));
        if (empty) { Toast(Tone.Info, $"{m.Info.Name} is already empty."); return; }
        if (_modInfoFields?.Mod.Name == m.Name) SaveModInfoFields();
        if (await StashInSession(m, clear: true) is not { } outcome) return;
        if (outcome.Stash is not { } s)
        {
            Toast(Tone.Warn, (outcome.Failure ?? $"{m.Name} couldn't be set aside.") + " So it asks before clearing, as before.");
            await ClearMod(m);
            return;
        }
        Log($"Cleared {m.Name}: it's empty and ready for a fresh build (Undo while its note shows).");
        if (s.WasWorking) RefreshModFiles();
        RefreshMods();
        OfferStashUndo(s, $"Cleared {m.Info.Name}");
        if (s.Enabled) await DeployNow();
    }

    /// Sets a mod aside (<see cref="ModUndo.Stash"/>: its folder, or its contents, moves to the library's trash)
    /// inside a write session (WRITE-B2): it waits for an install that is copying the mods, so the folder isn't
    /// moved away under the copy, and the countdown and installs wait until it has moved. Committed when it was set
    /// aside; failed when it couldn't be (what was moved is put back as far as that goes: an install asked for
    /// meanwhile isn't run on it). Null: the window closed while it waited (nothing was moved).
    async Task<StashOutcome?> StashInSession(LibraryMod m, bool clear)
    {
        using var writing = await OpenModWriteAsync(ModWrites.For(_studio, m.Folder), clear ? $"clearing {m.Name}" : $"deleting {m.Name}");
        if (IsDisposed) return null;
        var outcome = ModUndo.Stash(_studio.Library, m, clear, _cfg.ModRoot);
        if (outcome.Stash != null) writing.Commit(); else writing.Fail();
        return outcome;
    }

    /// The Undo toast for a delete or clear. Undo works for as long as the toast shows (hovered, held behind a
    /// dialog, waiting for room); when the toast goes, the stash goes to the Recycle Bin. With no toast on screen
    /// the offer keeps a clock of its own, as long as a toast with an action lives.
    void OfferStashUndo(StashedMod s, string text)
    {
        _stashes[s.Stash] = s;
        var offer = new UndoUntilGone(
            expire: () => { if (_stashes.Remove(s.Stash)) _ = Expire(s); },
            undo: () =>
            {
                if (!_stashes.Remove(s.Stash)) { Toast(Tone.Warn, $"Too late to undo: {s.Name} is in the Recycle Bin."); return; }
                _ = UndoStash(s);
            },
            tooLate: () => Toast(Tone.Warn, $"Too late to undo: {s.Name} is in the Recycle Bin."));
        var item = ToastItem(Tone.Info, text + (s.Enabled ? " · installing" : ""), offer.Action);
        offer.Follow(item, fallback: expire =>
        {
            var timer = new System.Windows.Forms.Timer { Interval = ToastQueue.ActionLifeMs };
            timer.Tick += (_, _) => { timer.Stop(); timer.Dispose(); if (!IsDisposed) expire(); };
            timer.Start();
        });
    }

    /// The Undo time is up: the stash goes to the Recycle Bin off the window thread (a big mod takes a while).
    async Task Expire(StashedMod s)
    {
        string? failure = await ModUndo.ExpireAsync(s);
        if (failure != null && !IsDisposed)
            Toast(Tone.Warn, $"Couldn't move {s.Name} to the Recycle Bin ({failure}); it stays in {Path.GetDirectoryName(s.Stash)} until the next start.");
    }

    /// At start-up: deletes and clears from a run that ended before their Undo time was up go to the Recycle Bin,
    /// off the window thread.
    async Task SweepTrash(string root)
    {
        try
        {
            int n = await ModUndo.SweepAsync(root, _stashes.Keys.ToList());
            if (n > 0 && !IsDisposed) Log($"Mods: {n} deleted or cleared mod(s) from last time moved to the Recycle Bin.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!IsDisposed) Log("Mods: couldn't empty the library's trash folder: " + e.Message); }
    }

    async Task UndoStash(StashedMod s)
    {
        LibraryMod back;
        List<string> keptOut;
        // in a write session (WRITE-B2): the folder (or its files) moves back only once an install that is copying
        // the mods has ended (the delete or clear usually started one), and the next install waits for the move
        using (var writing = await OpenModWriteAsync(ModWrites.For(_studio, s.Folder), $"the undo for {s.Name}"))
        {
            if (IsDisposed) return;   // closed while it waited: the stash stays in the trash (swept at the next start)
            try { back = ModUndo.Restore(_studio.Library, s, out keptOut); writing.Commit(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                writing.Fail();   // part of it may have moved back: nothing asked for meanwhile is installed
                Toast(Tone.Bad, $"Couldn't undo: {e.Message}");
                return;
            }
        }
        if (s.WasWorking) { SetWorkingMod(back.Folder); SyncTargetCombos(); RefreshModFiles(); }
        _selectedMod = back;
        Log(s.Cleared ? "Undo: " + ModUndo.RestoredText(back.Name, keptOut) : $"Undo: {back.Name} is back at {s.Position + 1}");
        RefreshMods();
        _modListView?.FlashLanding(back.Name);
        Toast(keptOut.Count > 0 ? Tone.Warn : Tone.Good, (s.Cleared ? ModUndo.RestoredText(back.Info.Name, keptOut) : $"{back.Info.Name} is back") + (back.Enabled ? " · installing" : ""));
        if (back.Enabled) await DeployNow();
    }

    /// The window is closing: deletes still waiting for their Undo time go to the Recycle Bin now, on worker
    /// threads, waiting a few seconds at most; whatever isn't done by then is swept at the next start.
    void ExpireAllStashes()
    {
        var going = _stashes.Values.Select(s => Task.Run(() =>
        {
            try { ModUndo.Expire(s); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        })).ToArray();
        _stashes.Clear();
        if (going.Length > 0) Task.WaitAll(going, TimeSpan.FromSeconds(3));
    }
}

/// An Undo offered on a toast that lives exactly as long as the toast shows (decision 1): while the toast is up,
/// hovered, held behind a dialog or waiting for room, Undo works; once the toast goes (its time ran out on screen,
/// × closed it, a newer one pushed it out) the offer expires once. Undo used from the toast never expires it; Undo
/// from Activity › Recent after that is too late. With no toast on screen (toasts off, the same toast said a moment
/// ago) the offer falls back to a clock of its own (<see cref="ToastQueue.ActionLifeMs"/>).
public sealed class UndoUntilGone
{
    readonly Action _expire, _undo, _tooLate;
    bool _settled;

    public UndoUntilGone(Action expire, Action undo, Action tooLate)
    {
        _expire = expire; _undo = undo; _tooLate = tooLate;
        Action = new ToastAction("Undo", Undo);
    }

    /// The toast's Undo link.
    public ToastAction Action { get; }

    /// Still on offer (neither undone nor expired).
    public bool Open => !_settled;

    void Undo()
    {
        if (_settled) { _tooLate(); return; }
        _settled = true;
        _undo();
    }

    /// Expires now (once), unless it was undone already.
    public void Expire()
    {
        if (_settled) return;
        _settled = true;
        _expire();
    }

    /// Ties the offer to <paramref name="item"/>; with no toast, <paramref name="fallback"/> is handed the expiry to
    /// run when its own time is up.
    public void Follow(ToastQueue.Item? item, Action<Action>? fallback)
    {
        if (item == null) { fallback?.Invoke(Expire); return; }
        if (item.Gone) { Expire(); return; }
        item.Went += by => { if (!ReferenceEquals(by, Action)) Expire(); };
    }
}
