using OotModStudio.Catalog;
using OotModStudio.Gui.Audio;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Sound;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Gui;

/// The audio editor's glue between <see cref="AudioEditorPanel"/> and the audio core, for
/// its two places (1.5.2):
///  * Characters › Audio, the third sub-tab of the Characters side panel (Animations | Swap model | Audio): the
///    sounds of the characters in the working mod's swap (the switch over the list; off: every sound), with the 3D
///    preview in the centre and the audio player bar under it (in place of the animation bar while Audio shows).
///  * the Audio tab (MainForm.AudioTab.cs): every sound of the game, for overall changes, no preview.
/// Each place is an <see cref="AudioDeck"/>: its panel, player bar and player. Both show one editor model for the
/// working mod (a pick made in one shows in the other); each panel marks its edits with its origin. An Apply hands
/// the sound-bank module (<see cref="ModSoundBanks"/>, review 3 card 2) its own place's edits: the module holds the
/// mod's banks, finds the sounds someone else set, takes the one answer and rebuilds each bank once; the other
/// place's edits stay pending (AUD-C1). The mod-write scope opens first, before the working mod is asked for, the
/// scan and the question, and stays open until the rebuild is done (AUD-B1).
///
/// It reads the catalog off the UI thread (once per dump), keeps the editor for the working mod (stored choices
/// merged), plays the rows' ▶ with <see cref="VoicePreview"/> and the bar with a <see cref="WavePlayer"/> (pause and
/// seek; one player plays at a time, so either stops the other), shows the selected sound's animation on the right
/// character (Characters only), imports files, saves, and applies into the working mod (WorkingModOrAsk, as the
/// voices do).
public sealed partial class MainForm
{
    /// One audio editor on screen: the panel, its player bar and player, and (Characters) the preview it drives.
    sealed class AudioDeck
    {
        public required AudioEditorPanel Panel { get; init; }
        public required AudioPlayerBar Bar { get; init; }
        /// Characters: the page whose preview plays the sound's animation. Null on the Audio tab.
        public CatalogView? View { get; init; }
        public readonly WavePlayer Wave = new();
        public System.Windows.Forms.Timer Tick { get; } = new() { Interval = 80 };
        public AudioEntry? Loaded;        // the sound the bar holds
        public AudioPick? LoadedPick;
        public bool Shown;
        /// Characters › Audio is the sub-tab picked (Shown also needs the Characters tab in view; review AUD-P1).
        public bool SubTabOn;
        public readonly AudioTurns Turns = new();
        public string Origin => Panel.Origin;
    }

    AudioDeck? _charAudio, _tabAudio;
    IEnumerable<AudioDeck> AudioDecks => new[] { _charAudio, _tabAudio }.OfType<AudioDeck>();

    /// Characters › Audio's panel and bar (tests and pictures).
    AudioEditorPanel? _audioPanel => _charAudio?.Panel;
    AudioPlayerBar? _audioBar => _charAudio?.Bar;

    Task<AudioCatalog?>? _audioCatalog;
    int _audioCatalogDump = -1;      // the dump the catalog (and the editor shown) was read from (Studio.DumpGeneration)
    readonly Random _audioRandom = new();
    UiGate? _audioGate;

    /// Back on the window's thread after an await (after <c>Task.Run(…).ConfigureAwait(false)</c>): the rest of the
    /// method is posted to the window's thread, and dropped once the window has closed (<see cref="UiGate"/>).
    UiGate.Awaiter AudioUi() => _audioGate!.Hop();

    /// The index of the Audio sub-tab in the Characters side panel (SwapPanel.Tabs).
    internal static int AudioTabIndex => Array.IndexOf(SwapPanel.Tabs, "Audio");

    /// The editor both places show (null until read).
    AudioEditorModel? AudioModel => AudioDecks.Select(d => d.Panel.Model).FirstOrDefault(m => m != null);

    /// Shows <paramref name="model"/> (or <paramref name="note"/>) in every place. The same model again keeps each
    /// place's selection and Characters' Animation box (review AUD-B4: every Save or Apply blanked it); another model
    /// reads the selected sound's animations again. The Audio tab's centre follows the model's changes (AUD-B5).
    void SetAudioModel(AudioEditorModel? model, string? note = null)
    {
        var was = AudioModel;
        foreach (var d in AudioDecks) d.Panel.SetModel(model, note);
        if (model != null && AudioDecks.FirstOrDefault(d => d.Shown) is { } shown) model.EditOrigin = shown.Origin;
        if (!ReferenceEquals(was, model))
        {
            if (was != null) was.Changed -= AudioModelChanged;
            if (model != null) model.Changed += AudioModelChanged;
            if (model != null && _charAudio is { View: not null } c && c.Panel.List.Selected is { } sel) _ = AudioSelected(c, sel);
            PaletteChanged("Sound");   // the palette's sounds are this model's catalog (PAL-B1: it stayed empty when opened first)
        }
        AudioTabSelected(_tabAudio?.Panel.List.Selected);
    }

    /// A pick, Reset, Apply… on the model: the Audio tab's centre says what the selected sound plays now.
    void AudioModelChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(AudioModelChanged); } catch (InvalidOperationException) { } return; }
        AudioTabSelected(_tabAudio?.Panel.List.Selected);
    }

    /// Wires a deck's panel and bar (both places).
    AudioDeck NewAudioDeck(AudioEditorPanel panel, AudioPlayerBar bar, CatalogView? v)
    {
        _audioGate ??= new UiGate(this);
        var d = new AudioDeck { Panel = panel, Bar = bar, View = v };
        panel.PlayRequested += (e, pick) => _ = PlayAudioRow(d, e, pick);
        panel.SelectedChanged += e => _ = AudioSelected(d, e);
        if (v != null) panel.ClipPicked += c => _ = ShowAudioClip(v, d, c);
        panel.ImportRequested += e => _ = ImportAudio(d, e);
        panel.ExportRequested += e => _ = ExportAudioWav(e);
        panel.ExportAllRequested += sounds => _ = ExportAllAudio(sounds);
        panel.SaveClicked += () => _ = SaveAudio(d);
        panel.ApplyClicked += () => _ = ApplyAudio(d);
        NamesWorkingMod(panel.ApplyNow, "Save");
        bar.PlayPauseClicked += () => _ = AudioPlayPause(d);
        bar.PreviousClicked += () => AudioStep(d, -1);
        bar.NextClicked += () => AudioStep(d, +1);
        bar.RepeatChanged += on => d.Wave.Repeat = on;
        bar.Seeked += t => AudioSeek(d, t);
        d.Tick.Tick += (_, _) => AudioTick(d);
        Disposed += (_, _) => { d.Tick.Dispose(); d.Wave.Dispose(); VoicePreview.Stop(); };
        if (AudioModel is { } m) panel.SetModel(m);
        return d;
    }

    /// Hooks the Audio sub-tab in (called once from BuildSwapTab).
    void SetUpAudio(CatalogView v, SidePanel right, SubTabs tabs)
    {
        if (AudioTabIndex < 0) return;
        var panel = new AudioEditorPanel { Dock = DockStyle.Fill, Visible = false, Origin = AudioOrigin.Characters, ScopeShown = true };
        SetUpVoiceLanguages(panel);
        right.Body.Controls.Add(panel);
        right.Body.Controls.SetChildIndex(panel, 0);   // docked last: below the sub-tabs, filling the rest
        Theme.Apply(panel);
        var bar = new AudioPlayerBar { Dock = DockStyle.Bottom, Visible = false, AccessibleName = "Sound player (Characters › Audio)" };
        v.Frame.Controls.Add(bar);
        var d = _charAudio = NewAudioDeck(panel, bar, v);
        SetUpAudioScope(d, v);   // the "Only the characters in this swap" switch (MainForm.AudioTab.cs)
        // the working mod can change from another thread (folder watchers): the editor is read again on the window's
        WorkingModChanged += mod => UI(() => { if (AudioDecks.Any(x => x.Shown)) _ = LoadAudio(); });

        tabs.SelectedChanged += i => ShowAudio(v, right, i == AudioTabIndex);
        if (tabs.Selected == AudioTabIndex) ShowAudio(v, right, true);
    }

    /// The Audio sub-tab shown or left: its panel, and the player bar under the preview in place of the animation bar.
    void ShowAudio(CatalogView v, SidePanel right, bool show)
    {
        if (_charAudio is not { } d) return;
        d.Shown = show;
        d.SubTabOn = show;
        d.Panel.Visible = show;
        d.Bar.Visible = show;
        v.Player.Bar.Visible = !show;
        v.Frame.PerformLayout();   // the frame keeps room for whichever bar is docked at its bottom
        if (show)
        {
            right.Title = "Audio";
            d.Tick.Start();
            if (d.Panel.Model is { } m) m.EditOrigin = d.Origin;
            _ = LoadAudio();
        }
        else
        {
            d.Tick.Stop();
            d.Wave.Stop();
            d.Bar.Playing = false;
            AudioNoModel(v, null);
        }
    }

    string? _audioHeldTitle;

    /// A sound tied to no animation (music, menus): the preview shows no model and says so; null puts the model back.
    void AudioNoModel(CatalogView v, AudioEntry? untied)
    {
        if (v.Viewport is { } vp) vp.Visible = untied == null;
        if (untied != null)
        {
            _audioHeldTitle ??= v.Frame.Title;
            v.Frame.Title = "Not tied to an animation";
            v.Player.SetPlaying(false);
        }
        else if (_audioHeldTitle != null) { v.Frame.Title = _audioHeldTitle; _audioHeldTitle = null; }
    }

    // ------------------------------------------------------------------ the editor

    /// How many times the editor was asked for (tests: showing the Audio tab asks once).
    internal int AudioLoadsForTests { get; private set; }

    /// The editor for the working mod (read again when the mod changed; choices not saved come along), shown in
    /// every place.
    async Task<AudioEditorModel?> LoadAudio(string? root = null)
    {
        AudioLoadsForTests++;
        if (!AudioDecks.Any()) return null;
        root ??= PeekWorkingMod()?.Root ?? "";
        // the catalog and the editor belong to one dump: another dump (Settings) reads them again
        int dump = _studio.DumpGeneration;
        if (dump != _audioCatalogDump) { _audioCatalog = null; _audioCatalogDump = dump; if (AudioModel != null) SetAudioModel(null, "Reading the game's sounds…"); }
        if (AudioModel is { } cur && string.Equals(cur.ModRoot, root, StringComparison.OrdinalIgnoreCase)) return cur;
        if (_studio.Vanilla == null) { SetAudioModel(null, "Set the game dump in Settings first: the sounds are read from it."); return null; }
        var reading = AudioCatalogTask();
        if (AudioModel == null) SetAudioModel(null, "Reading the game's sounds…");
        var cat = await reading.ConfigureAwait(false);
        await AudioUi();
        if (_audioCatalog != reading) return AudioModel;   // another dump meanwhile: that read sets the editor
        if (cat == null) { _audioCatalog = null; SetAudioModel(null, "The game's sounds couldn't be read (see Details)."); return null; }
        if (AudioModel is { } now && string.Equals(now.ModRoot, root, StringComparison.OrdinalIgnoreCase)) return now;
        var model = new AudioEditorModel(cat, root);
        if (AudioModel is { Dirty: true } carry && ReferenceEquals(carry.Catalog, cat)) CopyAudioChoices(carry, model);
        SetAudioModel(model);
        if (model.Choices.ReadProblem is { } why) { Log("Audio: " + why); Toast(Tone.Warn, why); }
        else if (model.Unfinished) { const string again = "The last Apply of sounds into this mod didn't finish: save them again."; Log("Audio: " + again); Toast(Tone.Warn, again); }
        return model;
    }

    /// The catalog, read when an audio place first shows, below the window's priority (Throttle): from the disk
    /// cache, or once per dump from the banks.
    Task<AudioCatalog?> AudioCatalogTask() => _audioCatalog ??= Workspace.Throttle.Background(() =>
    {
        try { var c = AudioCatalog.For(_studio); SoundIndex.For(c); return (AudioCatalog?)c; }   // the list's search keys too
        catch (Exception e) when (e is not OutOfMemoryException) { UI(() => Log($"Audio: couldn't read the game's sounds ({e.Message})")); return null; }
    });

    /// Puts <paramref name="from"/>'s picks and locks on <paramref name="to"/> (the same dump, another mod), with the
    /// tab each pick came from. An imported file is carried by its full path: nothing is copied into
    /// <paramref name="to"/>'s folder until it is saved or applied (review GUI-B6: changing the working mod used to copy
    /// files into that library mod at once).
    /// Each pick keeps the place it came from: pending there, else the one that applied it (review AUD-C3: an applied
    /// pick took the new model's default, "characters", and EditOrigin was copied only after the loop).
    internal static void CopyAudioChoices(AudioEditorModel from, AudioEditorModel to)
    {
        to.EditOrigin = from.EditOrigin;
        foreach (var (cue, c) in from.Choices.Sounds)
        {
            if (!to.Catalog.ByCue.ContainsKey(cue)) continue;
            try
            {
                var pick = c.Pick;
                if (pick.File is { } f && !Path.IsPathRooted(f))
                {
                    if (string.IsNullOrEmpty(from.ModRoot)) continue;
                    pick = AudioPick.Imported(Path.GetFullPath(Path.Combine(from.ModRoot, f.Replace('/', Path.DirectorySeparatorChar))));
                }
                to.Carry(cue, pick, c.Locked, from.PendingOriginOf(cue) ?? from.AppliedOriginOf(cue));
            }
            catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException) { }
        }
    }

    /// The editor of the mod being written: the working mod's (asked for when there is none).
    async Task<AudioEditorModel?> AudioFor(string what)
    {
        if (AudioModel is not { } shown) return null;
        if (!string.IsNullOrEmpty(shown.ModRoot) && string.Equals(shown.ModRoot, PeekWorkingMod()?.Root, StringComparison.OrdinalIgnoreCase)) return shown;
        var into = await WorkingModOrAsk(what);
        if (into == null) return null;
        if (string.Equals(shown.ModRoot, into.Root, StringComparison.OrdinalIgnoreCase)) return shown;
        var model = new AudioEditorModel(shown.Catalog, into.Root);
        CopyAudioChoices(shown, model);
        SetAudioModel(model);
        return model;
    }

    async Task ImportAudio(AudioDeck d, AudioEntry e)
    {
        using var dlg = new OpenFileDialog { Title = $"A sound for “{e.Name}”", Filter = AudioImport.DialogFilter };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var model = await AudioFor("the imported sound");
        if (model == null) return;
        try
        {
            // read once now, so a file that won't play is said at once, not at Apply
            var pcm = await Task.Run(() => AudioImport.Read(dlg.FileName)).ConfigureAwait(false);
            await AudioUi();
            model.EditOrigin = d.Origin;
            model.Import(e.Cue, dlg.FileName);
            Toast(Tone.Good, $"“{e.Name}” will play {Path.GetFileName(dlg.FileName)} ({pcm.Seconds:0.0} s, made {e.KindText.ToLowerInvariant()}). Save it to your mod to keep it.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { string name = Path.GetFileName(dlg.FileName); UI(() => { Toast(Tone.Warn, $"{name} can't be used: {ex.Message}"); }); }
    }

    /// Save choices: through the sound-bank module, so a save waits for a rebuild of the same mod and never puts back
    /// records another writer changed meanwhile.
    async Task SaveAudio(AudioDeck d)
    {
        var model = await AudioFor("the audio choices");
        if (model == null) return;
        try
        {
            using (var banks = await OpenSoundBanks(model.ModRoot))
                await Task.Run(() => banks.SaveChoices(model)).ConfigureAwait(false);
            await AudioUi();
            SetAudioModel(model);
            Toast(Tone.Good, $"Saved the audio choices in “{Path.GetFileName(model.ModRoot)}”.");
        }
        catch (Exception e) { UI(() => { Toast(Tone.Warn, $"The audio choices weren't saved: {e.Message}"); }); }
    }

    /// Save to <mod>: this place's changed sounds written into the working mod, through the sound-bank module.
    ///  1. the write session for the mod opens (after an install already running; installs and the install check
    ///     wait for it) before the clash scan and the question (review AUD-B1), and stays open until the rebuild is done;
    ///  2. the mod's banks are held (AUD-C4: the voice swap or another Apply of the same mod waits, and this one
    ///     decides from the records as they are now);
    ///  3. the sounds this place changed that someone else set are asked about once: Replace, Keep theirs (the rest is
    ///     written), or Cancel (nothing is: the session is committed, so a waiting install still runs);
    ///  4. one rebuild per bank; the session is committed when it is done, failed when it throws; the check runs
    ///     after, apart (AUD-B3: a check that throws is a problem, not a failed write).
    /// The other place's pending edits aren't written (AUD-C1): the toast says how many wait for its Apply.
    async Task ApplyAudio(AudioDeck d)
    {
        var panels = AudioDecks.Select(x => x.Panel).ToList();
        ModWriteSession? writing = null;
        try
        {
            var model = await AudioFor("the changed sounds");
            if (model == null) return;
            foreach (var p in panels) p.Enabled = false;
            writing = await OpenModWriteAsync(ModWrites.For(_studio, model.ModRoot), "the audio Apply");
            using var banks = await OpenSoundBanks(model.ModRoot);
            var change = await Task.Run(() => banks.Audio(_studio, model, d.Origin)).ConfigureAwait(false);
            await AudioUi();
            if (change.Clashes.Count > 0)
            {
                var answer = AskAudioOverlap(change.Clashes, d.Origin, Path.GetFileName(model.ModRoot));
                Log(AudioOverlap.LogLine("Audio", change.Clashes, answer));
                if (answer == OverlapAnswer.Cancel)
                {
                    writing.Commit();   // nothing was written: an install asked for meanwhile runs
                    Toast(Tone.Info, "Nothing was written: the sounds are as they were.");
                    return;
                }
                change.Decide(answer);
            }
            model.EditOrigin = d.Origin;
            SoundBankResult done;
            try { done = await Task.Run(change.Commit).ConfigureAwait(false); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                writing.Fail();
                string again = model.Unfinished ? " Part of it may be in the mod: save again to finish it." : "";
                UI(() => { Log($"Audio not written: {e.Message}{again}"); Toast(Tone.Warn, $"Audio not written: {e.Message}{again}"); });
                return;
            }
            writing.Commit();   // the banks and records are whole: what follows reports, and may never fail the write
            var res = done.Audio!;
            // checked while the banks are still held, through the banks the rebuild read (each bank parsed once, AUD-P2)
            var problems = await Task.Run(() => AfterSoundWrite(() => banks.CheckAudio(_studio, model))).ConfigureAwait(false);
            await AudioUi();
            await AfterWrite(() => { ModFilesChanged(); return Task.CompletedTask; }, "refreshing the lists", Log);
            string line = $"Audio: {res.Changed:N0} sound{(res.Changed == 1 ? "" : "s")} changed in “{Path.GetFileName(model.ModRoot)}” ({res.Written.Count} file{(res.Written.Count == 1 ? "" : "s")} written"
                          + (res.Removed.Count > 0 ? $", {res.Removed.Count} no longer needed removed" : "") + (res.Restored > 0 ? $", {res.Restored} put back to the game's own" : "") + ")";
            string waiting = done.LeftPending == 0 ? "" : $" {done.LeftPending:N0} change{(done.LeftPending == 1 ? "" : "s")} made in {(AudioOrigin.Other(d.Origin) == AudioOrigin.Characters ? "Characters › Audio" : AudioOrigin.Name(AudioOrigin.Other(d.Origin)))} {(done.LeftPending == 1 ? "waits" : "wait")} for Apply there.";
            Log(line + (waiting.Length > 0 ? "." + waiting : ""));
            foreach (var p in problems) Log("  audio problem: " + p);
            if (problems.Count > 0) Toast(Tone.Warn, $"Audio: {problems[0]}{(problems.Count > 1 ? $" (+{problems.Count - 1} more in Details)" : "")}");
            else Toast(Tone.Good, line + ". Install puts them in the game." + waiting);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { writing?.Fail(); UI(() => { Log($"Audio not written: {e.Message}"); Toast(Tone.Warn, $"Audio not written: {e.Message}"); }); }
        finally
        {
            // every way out above ends the session itself (committed after the rebuild or at Cancel, failed in the
            // catches). Still open here, something left without saying the write succeeded (an OutOfMemoryException
            // skips the catches): it fails, so an install waiting for it isn't run over it (AUD-N3: it was committed)
            if (writing is { Ended: false }) writing.Fail();
            await AudioUi();
            foreach (var p in panels) p.Enabled = true;
            if (AudioModel is { } m) SetAudioModel(m);
        }
    }

    /// The steps after a good write (the check): an exception there is one more problem to report, never a failed
    /// write (review AUD-B3).
    internal static List<string> AfterSoundWrite(Func<List<string>> check)
    {
        try { return check(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return [$"the written sounds couldn't be checked ({e.Message}); they are in the mod"]; }
    }

    // ------------------------------------------------------------------ the mod's banks, held

    int _bankLeases;

    /// Holds <paramref name="modRoot"/>'s sound banks (<see cref="ModSoundBanks"/>): waits while another writer of the
    /// same mod finishes. The window doesn't close while it holds one (it closes when the last one ends, review
    /// AUD-B2: MainForm.Jobs.cs, OnFormClosing), and a window gone mid-way lets go of it. Call on the window's thread;
    /// dispose on any.
    async Task<SoundBankLease> OpenSoundBanks(string modRoot)
    {
        _audioGate ??= new UiGate(this);
        var gate = _audioGate;
        Interlocked.Increment(ref _bankLeases);
        SoundBankLease lease;
        try { lease = await ModSoundBanks.OpenAsync(modRoot, gate.Closed).ConfigureAwait(false); }
        catch { BankLeaseEnded(); throw; }
        CancellationTokenRegistration reg = default;
        lease.Ended += () => { reg.Dispose(); BankLeaseEnded(); };
        reg = gate.Closed.Register(lease.Dispose);
        return lease;
    }

    void BankLeaseEnded() => Interlocked.Decrement(ref _bankLeases);   // a close waiting for it looks again (MainForm.Jobs.cs)

    /// The window holds a mod's sound banks (tests; the close waits for it).
    internal bool HoldsSoundBanks => Volatile.Read(ref _bankLeases) > 0;

    // ------------------------------------------------------------------ playing

    /// A row's ▶ (original) or ▷ (pick): decoded off the UI thread, played with the voice editor's player. ▶ on a
    /// sound left Original plays what the game will play there: the voice swap's take when the mod has one (AUD-C2).
    async Task PlayAudioRow(AudioDeck d, AudioEntry e, AudioPick pick)
    {
        if (d.Panel.Model is not { } m) return;
        d.Wave.Stop();
        d.Bar.Playing = false;
        try
        {
            var wav = await Task.Run(() => AudioSounds.Row(_studio, m, e, pick)).ConfigureAwait(false);
            await AudioUi();
            if (wav == null) Toast(Tone.Warn, $"{e.Name}: the sound couldn't be read.");
            else if (!VoicePreview.Play(wav)) Toast(Tone.Warn, $"{e.Name} couldn't be played: is a sound device on?");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { UI(() => { Toast(Tone.Warn, $"{e.Name} couldn't be played: {ex.Message}"); }); }
    }

    /// The bar's Play/Pause: the selected sound's current choice (its pick, else the original), from where the bar
    /// stands; the preview's clip plays and pauses with it (Characters).
    async Task AudioPlayPause(AudioDeck d)
    {
        if (d.Panel.Model is not { } m) return;
        var bar = d.Bar;
        var v = d.View;
        if (bar.Playing) { d.Wave.Pause(); bar.Playing = false; v?.Player.SetPlaying(false); return; }
        if (d.Panel.List.Selected is not { } e)
        {
            if (d.Panel.List.VisibleSounds.FirstOrDefault() is not { } first) { Toast(Tone.Info, "Open a category and pick a sound to play."); return; }
            d.Panel.List.Select(first);
            e = first;
        }
        var pick = m.PickOf(e.Cue);
        if (!ReferenceEquals(d.Loaded, e) || d.LoadedPick != pick || !d.Wave.Loaded)
        {
            int turn = d.Turns.Load();
            byte[]? wav;
            try { wav = await Task.Run(() => AudioSounds.Choice(_studio, m, e)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { UI(() => { Toast(Tone.Warn, $"{e.Name} couldn't be played: {ex.Message}"); }); return; }
            await AudioUi();
            if (!d.Turns.LoadIsCurrent(turn)) return;
            if (wav == null || !d.Wave.Load(wav)) { Toast(Tone.Warn, $"{e.Name}: the sound couldn't be read."); return; }
            d.Loaded = e; d.LoadedPick = pick;
            bar.Length = d.Wave.Length;
            if (bar.Position >= bar.Length - 0.05) bar.Position = 0;
        }
        VoicePreview.Stop();
        d.Wave.Repeat = bar.Repeat;
        if (d.Wave.Paused) d.Wave.Resume(); else d.Wave.Play(bar.Position);
        if (!d.Wave.Ok) { Toast(Tone.Warn, "The sound couldn't be played: is a sound device on?"); return; }
        bar.Playing = true;
        if (v != null && v.Player.HasClip) { SeekClip(v, bar.Position); v.Player.SetPlaying(true); }
    }

    void AudioSeek(AudioDeck d, double t)
    {
        if (d.Wave.Loaded) d.Wave.Seek(t);
        if (d.View is { } v && v.Player.HasClip) SeekClip(v, t);
    }

    /// Puts the preview's clip at <paramref name="seconds"/> into it (30 frames a second, wrapping), playing or not
    /// as it was. The clip player has no seek of its own: it is advanced by the difference.
    static void SeekClip(CatalogView v, double seconds)
    {
        var p = v.Player;
        if (!p.HasClip || p.FrameCount <= 0) return;
        bool was = p.Playing;
        double want = seconds * 30 % p.FrameCount;
        p.SetPlaying(true);
        float before = p.Frame;
        double need = want - before;
        p.Advance(need / 30.0);
        // the player's speed setting scales Advance: the rest of the way at the speed it showed
        double moved = p.Frame - before;
        if (Math.Abs(moved) > 0.01 && Math.Abs(need - moved) > 0.5) p.Advance((need - moved) / 30.0 * (need / moved));
        p.SetPlaying(was);
        p.ApplyFrame();
    }

    void AudioTick(AudioDeck d)
    {
        if (d.View != null) AudioScopeTick(d, d.View);   // the selected character or the working mod changed: the filter follows
        var bar = d.Bar;
        var v = d.View;
        if (!d.Wave.Loaded) return;
        // another player started (a row's ▶; only one plays at a time): the bar shows it stopped where it was
        if (bar.Playing && !d.Wave.Playing && !d.Wave.AtEnd && !d.Wave.Paused) { bar.Playing = false; v?.Player.SetPlaying(false); return; }
        if (d.Wave.AtEnd)
        {
            if (bar.Repeat) { d.Wave.Play(0); if (v != null && v.Player.HasClip) SeekClip(v, 0); }
            else if (bar.Playing) { bar.Playing = false; bar.Position = bar.Length; v?.Player.SetPlaying(false); d.Wave.Stop(); return; }
        }
        if (bar.Playing) bar.Position = d.Wave.Position;
    }

    /// Previous / Next: the sound above or below in the list (with Shuffle, a random one of the category the list
    /// shows), played.
    void AudioStep(AudioDeck d, int dir)
    {
        if (d.Panel.Model is not { } m) return;
        var bar = d.Bar;
        var list = d.Panel.List;
        AudioEntry? next;
        if (bar.Shuffle)
        {
            var cat = (list.Selected ?? list.VisibleSounds.FirstOrDefault())?.Category ?? AudioCategory.Music;
            var pool = d.Panel.InScope(m.Catalog.In(cat)).ToList();
            next = pool.Count == 0 ? null : pool[_audioRandom.Next(pool.Count)];
        }
        else
        {
            var sounds = list.VisibleSounds.ToList();
            int at = list.Selected == null ? -1 : sounds.IndexOf(list.Selected);
            next = sounds.Count == 0 ? null : sounds[Math.Clamp(at + dir, 0, sounds.Count - 1)];
        }
        if (next == null) return;
        bool play = bar.Playing;
        d.Wave.Stop();
        bar.Playing = false;
        bar.Position = 0;
        list.Select(next);
        if (play) _ = AudioPlayPause(d);
    }

    // ------------------------------------------------------------------ the preview

    /// Another sound picked: the bar shows its length; on Characters the panel the animations it goes with, and the
    /// first one plays on its character in the preview; on the Audio tab the centre says what the sound is.
    async Task AudioSelected(AudioDeck d, AudioEntry? e)
    {
        if (!_audioGate!.OnUiThread) await AudioUi();
        var bar = d.Bar;
        if (!ReferenceEquals(d.Loaded, e))
        {
            d.Wave.Stop();
            bar.Playing = false;
            bar.Position = 0;
            bar.Length = e?.Seconds ?? 0;
            d.Loaded = null;
        }
        var panel = d.Panel;
        if (d.View is not { } v) { AudioTabSelected(e); return; }
        if (e == null) { panel.SetClips(null); AudioNoModel(v, null); return; }
        int turn = d.Turns.Select();
        panel.SetClips(null);
        IReadOnlyList<SoundClip> clips;
        try { clips = await Task.Run(() => AudioAnimations.For(_studio, e)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { UI(() => { Log($"Audio: couldn't read the animations for {e.Name} ({ex.Message})"); }); clips = []; }
        await AudioUi();
        if (!d.Turns.SelectIsCurrent(turn) || !ReferenceEquals(panel.List.Selected, e)) return;
        string? who = clips.Count > 0 ? CharacterFor(clips[0].Actor)?.DisplayName : null;
        panel.SetClips(clips, who);
        AudioNoModel(v, clips.Count == 0 ? e : null);
        if (clips.Count > 0) panel.PickClip(0);
    }

    CatalogEntry? CharacterFor(string actor) =>
        _catalog?.Entries.Where(c => AudioAnimations.ModelIsActor(c.Id, actor)).OrderBy(c => c.Id.Length).FirstOrDefault();

    /// Shows the clip on its character: the character is picked in the list when another is shown, then the clip plays
    /// (paused at its start unless the bar is playing).
    async Task ShowAudioClip(CatalogView v, AudioDeck d, SoundClip clip)
    {
        if (_catalog is not { } cat || CharacterFor(clip.Actor) is not { } who) { Log($"Audio: no character in the catalog plays {clip.Actor}'s animations."); return; }
        if (v.Selected != who)
        {
            v.Filling = true;
            try { v.List.SelectedTag = who; } finally { v.Filling = false; }
            await SelectCatalogEntry(v, who);
            await AudioUi();
            if (v.Selected != who) return;
        }
        var r = v.Clips.Rows.FirstOrDefault(x => x.Clip.Name == clip.Clip)
                ?? cat.ArchivesFor(who).SelectMany(a => a.Clips.Select(c => new ClipRef(a, c))).FirstOrDefault(x => x.Clip.Name == clip.Clip);
        if (r == null) { Log($"Audio: {who.DisplayName} has no clip {clip.Clip} in its animation sets."); return; }
        bool started = await v.Player.Play(r, v.ShowMods.Checked);
        await AudioUi();
        if (!started) return;
        if (d.Bar.Playing) SeekClip(v, d.Bar.Position);
        else { v.Player.SetPlaying(false); SeekClip(v, 0); }
    }

    /// "Export .wav…": the game's own sound as a .wav (more than two channels: a 5.1 WAVE_FORMAT_EXTENSIBLE file).
    async Task ExportAudioWav(AudioEntry e)
    {
        using var dlg = new SaveFileDialog { Filter = "Wave sound (*.wav)|*.wav", FileName = ModLibrary.SafeName(e.Name) + ".wav", Title = "Export " + e.Name };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string file = dlg.FileName;
        try
        {
            bool ok = await Task.Run(() => AudioSounds.ExportWav(_studio, e, file));
            if (ok) Toast(Tone.Good, $"Saved “{e.Name}” as {Path.GetFileName(file)}.");
            else Toast(Tone.Warn, $"“{e.Name}” couldn't be read from the game dump.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Toast(Tone.Bad, $"Couldn't save {Path.GetFileName(file)}: {ex.Message}");
        }
    }

    /// "Export all…": every sound of the listed languages into a folder the user picks, after saying how big it is.
    async Task ExportAllAudio(IReadOnlyList<AudioEntry> sounds)
    {
        if (_jobs.IsRunning("audio-export")) return;
        using var dlg = new FolderBrowserDialog { Description = "Where should the sounds go?", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string folder = Path.Combine(dlg.SelectedPath, "OoT sounds");
        long bytes = AudioExport.Bytes(sounds), free = 0;
        try { free = new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace; } catch (Exception e) when (e is ArgumentException or IOException) { }
        static string Gb(long n) => $"{n / 1e9:0.0} GB";
        string room = free <= 0 ? "" : free < bytes ? $"\r\n\r\nThe drive has only {Gb(free)} free." : $" The drive has {Gb(free)} free.";
        if (MessageBox.Show(this, $"Export {sounds.Count:N0} sounds as .wav files (about {Gb(bytes)}) into:\r\n{folder}\r\n{room}", "Export all sounds",
                MessageBoxButtons.OKCancel, free > 0 && free < bytes ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.OK) return;
        AudioExport.Result? result = null;
        var outcome = await _jobs.Run("audio-export", "Export sounds",
            job => Task.Run(() => result = AudioExport.All(_studio, sounds, folder, (done, total) => job.Report(done, total), job.Token)),
            new JobOptions(Terminal: true, ErrorDialog: true));
        if (outcome != JobOutcome.Done || result is null) return;
        foreach (var p in result.Problems.Take(50)) Log("Audio export: " + p);
        string kept = result.AlreadyThere > 0 ? $", {result.AlreadyThere:N0} were already there" : "";
        if (result.Problems.Count == 0) Toast(Tone.Good, $"Exported {result.Written:N0} sounds{kept}.");
        else Toast(Tone.Warn, $"Exported {result.Written:N0} sounds{kept}; {result.Problems.Count:N0} couldn't be read (see Details).");
    }

    void SetUpVoiceLanguages(AudioEditorPanel panel)
    {
        panel.Languages.SetExtra(_cfg.AudioLanguages);
        panel.Languages.ExtraChanged += extra => { _cfg.AudioLanguages = extra.Count == 0 ? null : extra.Order(StringComparer.Ordinal).ToList(); _cfg.Save(); };
    }
}
