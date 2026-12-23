using OotModStudio.Gui.Guide;
using OotModStudio.Gui.Schedule;
using OotModStudio.Gui.Shell2;
using OotModStudio.Games;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// The guide: the "✦ Guide" pill, the offer on a tab's first visit, and what a lesson may change (its own new mod).
// The lessons themselves are in MainForm.GuideLessons.cs.
public sealed partial class MainForm
{
    internal const string GuideSetting = "Show the guide questions again";

    StatusPill? _guidePill;
    GuideSession? _guide;
    GuideMemory? _guideMemory;
    Button? _addModButton;

    /// Tests that exercise the guide set this; in any other test run it never shows.
    [ThreadStatic] internal static bool GuideInTests;
    static bool GuideMayShow => GuideInTests || !StudioConfig.RunningUnderTests;

    internal GuideSession Lessons
    {
        get
        {
            if (_guide != null) return _guide;
            // a window parked in another one (tests) has nothing on screen to put windows over
            _guide = new GuideSession(this, offscreen: !TopLevel) { Fill = text => Loc.T(text).Replace("{mod}", GuideModName) };
            _guide.Ended += (lesson, _) => { GuideKeeps.Ran(lesson.Tab); RestoreAfterGuide(); };
            Disposed += (_, _) => _guide.Dispose();
            return _guide;
        }
    }

    GuideMemory GuideKeeps => _guideMemory ??= new(_cfg);

    void AddGuidePill(ContextBar bar)
    {
        var pill = _guidePill = new StatusPill { Font = Font, AutoSize = true, Tone = Tone.Info, Text = "✦ Guide" };
        pill.AccessibleName = "Guide";
        pill.Click += (_, _) => GuideClicked();
        Ui.Tip(pill, "Show me how this tab works");
        bar.AddRight(pill);
        OnTheme(pill.Invalidate);
        if (_tabs is not { } tabs) return;
        tabs.SelectedIndexChanged += (_, _) =>
        {
            _guide?.Dismiss();   // a question belongs to the tab it was asked on
            SyncGuidePill();
            OfferSoon();
        };
        tabs.HandleCreated += (_, _) => SyncGuidePill();
        Shown += (_, _) => OfferSoon();
        SyncGuidePill();
    }

    /// Shown on the tabs that have lessons, for the game they are about.
    void SyncGuidePill()
    {
        if (_guidePill is not { IsDisposed: false } pill) return;
        pill.Visible = GuideMemory.Has(ShownTabName) && _game == GameModes.SwitchOot;
        _contextBar.PerformLayout();
    }

    // ------------------------------------------------------------------ the questions

    void OfferSoon() { if (GuideMayShow && IsHandleCreated) BeginInvoke(OfferGuide); }

    /// The tab's first visit: its lessons are offered, once. Not over something else that is up: then the next visit.
    internal void OfferGuide()
    {
        if (!GuideMayShow || IsDisposed || !Visible || ShownTabName is not { } tab || !GuideKeeps.ShouldOffer(tab)) return;
        if (_game != GameModes.SwitchOot || _welcome is { IsDisposed: false, Visible: true } || InstallBusy || Countdown.Running || Lessons.Busy) return;
        if (!GuideNative.IsWindowEnabled(Handle) || _setupDrop is { Visible: true }) return;
        GuideKeeps.Offered(tab);
        bool typing = ActiveControl is TextBoxBase || ActiveForm != this;
        Lessons.Ask(LessonsCard(tab, "New here? Try a lesson"), null, focus: !typing);
    }

    GuideCard LessonsCard(string tab, string title)
    {
        var lessons = LessonsFor(tab);
        return new GuideCard(title, lessons.Count == 1 ? "I’ll show you where to click." : "Pick one and I’ll show you where to click.", [new("Not now", () => Lessons.Dismiss(), Primary: true)])
        {
            Choices = [.. lessons.Select(l => new GuideChoice(l.Title, l.Line, () => StartLesson(l)))],
            Cancel = () => Lessons.Dismiss(),
        };
    }

    internal void GuideClicked()
    {
        if (!GuideMayShow || ShownTabName is not { } tab || !GuideMemory.Has(tab)) return;
        if (Lessons.Lesson != null) return;
        if (Lessons.Busy) { Lessons.Dismiss(); return; }
        if (!GuideKeeps.Asks(tab)) { RunGuide(tab); return; }
        var lessons = LessonsFor(tab);
        Lessons.Ask(new GuideCard(GuideKeeps.WasRun(tab) ? $"Run the {Loc.T(tab)} guide again?" : $"Run the {Loc.T(tab)} guide?",
            lessons.Count == 1 ? lessons[0].Does : $"It has {lessons.Count} lessons. You pick one.",
            [new("No", () => Answer(false)), new("Run it", () => Answer(true), Primary: true)])
        { Tick = "Do not show again", RingOnly = true, Cancel = () => Answer(false), Width = 430 }, () => GuideSpot.Of(_guidePill), focus: true);

        void Answer(bool run)
        {
            GuideKeeps.Answered(tab, run, Lessons.Ticked);
            if (run) RunGuide(tab); else Lessons.Dismiss();
        }
    }

    /// Straight to the tab's lesson, or to the list when it has several.
    void RunGuide(string tab)
    {
        var lessons = LessonsFor(tab);
        if (lessons.Count == 1) StartLesson(lessons[0]);
        else Lessons.Ask(LessonsCard(tab, "Pick a lesson"), null, focus: true);
    }

    /// Starts a lesson, or says what it still needs.
    internal void StartLesson(GuideLesson lesson)
    {
        if ((GuideBlocked() ?? lesson.Missing?.Invoke()) is { } missing)
            Lessons.Ask(new GuideCard("Not yet", missing, [new("OK", () => Lessons.Dismiss(), Primary: true)]) { Cancel = () => Lessons.Dismiss() }, null, focus: true);
        else Lessons.Run(lesson);
    }

    string? GuideBlocked() =>
        _game != GameModes.SwitchOot ? "The lessons are for the Switch game. Pick it with the game button at the top right, then run this again."
        : InstallBusy ? "An install is running. Run this again when it’s done."
        : null;

    /// Settings: the questions that were ticked away come back.
    Control GuideSettingRow() => Row(Btn(GuideSetting, (_, _) =>
    {
        GuideKeeps.AskAgain();
        Toast(Tone.Good, "The guide asks again before it runs.");
    }));

    /// The window is closing: the lesson ends at once, with what it changed put back.
    void EndGuide() => _guide?.End(finished: false, atOnce: true);

    /// Esc stops the lesson or takes the question away; an open drop-down list keeps its Esc.
    bool StopGuideByKey()
    {
        if (_guide is not { Busy: true } g) return false;
        Control? c = ActiveControl;
        while (c is ContainerControl { ActiveControl: { } inner }) c = inner;
        if (c is ComboBox { DroppedDown: true }) return false;
        if (g.Lesson != null) g.Stop(); else g.Dismiss();
        return true;
    }

    // ------------------------------------------------------------------ a lesson's own mod

    (string Folder, string? Before)? _guideMod;

    /// The lesson's mod, by name ("" before it is made).
    internal string GuideModName => _guideMod is { } m ? Path.GetFileName(m.Folder) : "";

    /// Makes a new mod, switched off, and works in it: what a lesson writes never reaches the user's mods.
    void NewGuideMod(string name)
    {
        string? before = _cfg.ModRoot;
        try
        {
            var mod = _studio.Library.Create(SwapPanel.FreeName("Guide - " + name, _studio.Library.Mods.Select(m => m.Name)));
            _guideMod = (mod.Folder, before);
            SetWorkingMod(mod.Folder);
            RefreshMods();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast(Tone.Warn, $"Couldn't make a mod for the lesson: {e.Message}");
            BeginInvoke(() => Lessons.Stop());
        }
    }

    /// What wasn't saved goes; the user's working mod comes back; the lesson's mod goes when nothing was put in it.
    void RestoreAfterGuide()
    {
        if (_guideMod is not { } g) return;
        _guideMod = null;
        if (_schedules is { } s)
        {
            s.GuideUndoAll();
            if (s.DialoguePage.SaveInstead != null) { s.DialoguePage.SaveInstead = null; s.DialoguePage.FollowWorkingModText(); }
        }
        if (AudioModel is { Dirty: true }) SetAudioModel(null, "Reading the sounds again…");
        bool empty = WritingNow() == null && Directory.Exists(g.Folder)
                     && !Directory.EnumerateFiles(g.Folder, "*", SearchOption.AllDirectories).Any(f => Path.GetFileName(f) != "mod.json");
        if (PathsEqual.Same(_cfg.ModRoot ?? "", g.Folder)) SetWorkingMod(Directory.Exists(g.Before) ? g.Before : null);
        if (!empty) return;
        try { Directory.Delete(g.Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log($"The lesson's empty mod stays in the library: {e.Message}"); return; }
        _studio.Library.Reload();
        SaveLibraryList();
        RefreshMods();
    }
}
