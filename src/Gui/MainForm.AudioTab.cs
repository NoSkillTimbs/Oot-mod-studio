using OotModStudio.Catalog;
using OotModStudio.Games;
using OotModStudio.Gui.Audio;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Sound;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Gui;

/// Audio swapping in Characters only reflects the characters involved in the mod (Dampé replaces Link: only Dampé and
/// Link by default), like a filter that shows all the audio files when it is off. An Audio tab holds the overall
/// changes, and a change made in Characters that alters something in the Audio tab is warned about and confirmed.
///  * Characters › Audio: "Only the characters in this swap" (on by default, remembered): the sounds of the selected
///    character and of the characters the working mod swaps it with (<see cref="AudioInvolved"/>).
///  * the Audio tab (after Items): the same editor over every sound, no preview. Built when it is first shown; the
///    catalog is read in the background below the window's priority (Workspace.Throttle).
///  * the warning: an Apply from one place (or the voice swap, which is Characters') that alters sounds the other set
///    asks first: Replace them / Keep the other's / Cancel (<see cref="AudioOverlap"/>), decided by the sound-bank
///    module (<see cref="ModSoundBanks"/>).
///  * another game chosen with the game button: the Audio tab says audio editing is for the Switch 2 game
///    (<see cref="ShowAudioForGame"/>, which the page registry calls; review AUD-B6).
public sealed partial class MainForm
{
    // ------------------------------------------------------------------ the Audio tab

    TabPage? _audioPage;
    PreviewFrame? _audioTabFrame;
    Label? _audioTabNote;
    Panel? _audioOtherGame;
    GameMode? _audioGame;

    /// The Audio tab for <paramref name="game"/> (the game button): the editor for the Switch 2 game; for any other
    /// game a plain page saying audio editing is for the Switch 2 game, with nothing of the editor behind it (review
    /// AUD-B6: N64 and 3DS showed the Switch editor and "Set the game dump in Settings", which that game's
    /// Settings doesn't have). The page registry calls it for every game change; the tab calls it when it shows.
    /// Idempotent for the same game: the editor is read here only when the game changed to the Switch one while the
    /// tab shows (the registry's follow); the tab's own show reads it once itself (<see cref="AudioTabShown"/>), so
    /// showing the tab no longer reads it twice.
    internal void ShowAudioForGame(GameMode game) => ShowAudioForGame(game, read: true);

    /// <paramref name="read"/>: false from the tab's own show, which reads the editor itself.
    void ShowAudioForGame(GameMode game, bool read)
    {
        bool changed = read && (_audioGame is not { } was || was.Id != game.Id);
        _audioGame = game;
        if (_audioPage is not { } page) return;
        bool sw = game.Platform == Platform.Switch2;
        if (!sw)
        {
            _audioOtherGame ??= BuildAudioOtherGame(page);
            _audioOtherGame.Visible = true;
            _audioOtherGame.BringToFront();
            if (_tabAudio is { } d) { d.Tick.Stop(); d.Wave.Stop(); d.Bar.Playing = false; }
        }
        else if (_audioOtherGame != null) _audioOtherGame.Visible = false;
        foreach (Control c in page.Controls) if (c != _audioOtherGame) c.Visible = sw;
        if (changed && sw && _audioPage.Visible && _tabAudio is { Shown: true } t) { t.Tick.Start(); _ = LoadAudio(); }
    }

    /// The words the Audio tab shows for a game other than the Switch 2 one.
    internal const string AudioOtherGameText = "Audio editing is for the Switch 2 game; pick it with the game button.";

    /// The Audio tab shows the other-game page now (tests).
    internal bool AudioShowsOtherGame => _audioOtherGame is { Visible: true };

    Panel BuildAudioOtherGame(TabPage page)
    {
        var host = new Panel { Dock = DockStyle.Fill, Visible = false };
        var text = new Label
        {
            Dock = DockStyle.Fill, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter,
            Text = AudioOtherGameText + "\r\n\r\nThe game button is at the right end of the header: “Ocarina of Time · Switch 2” edits the sounds of the Switch game.",
            AccessibleName = "Audio", AccessibleDescription = AudioOtherGameText,
        };
        host.Controls.Add(text);
        page.Controls.Add(host);
        Theme.Apply(host);
        return host;
    }

    /// The Audio tab's page: empty until it is first shown (<see cref="EnsureAudioTab"/>).
    TabPage BuildAudioTab() => _audioPage = new TabPage("Audio");

    /// Puts the Audio tab after Items (the header's tabs follow) and builds it the first time it shows. Called once,
    /// with the header and the tabs made (InitNav).
    void AddAudioTab(HeaderTabs header, HeadlessTabs tabs)
    {
        if (tabs.TabPages.Cast<TabPage>().Any(p => p.Text == "Audio")) return;
        var page = BuildAudioTab();
        int at = Math.Max(0, Array.IndexOf(TabNames, "Audio"));
        tabs.TabPages.Insert(Math.Min(at, tabs.TabPages.Count), page);
        header.SetItems(tabs.TabPages.Cast<TabPage>().Select(t => t.Text));
        header.Selected = tabs.SelectedIndex;
        tabs.SelectedIndexChanged += (_, _) => AudioTabShown(tabs.SelectedTab == page);
    }

    /// The Audio tab came into view or went: built the first time; the editor read; the player stops when it goes.
    void AudioTabShown(bool shown)
    {
        if (shown) EnsureAudioTab();
        if (_tabAudio is not { } d) return;
        d.Shown = shown;
        // the game button's game (the page registry also calls it on every game change); read: false, so the read
        // below is the one read of this show (it used to read twice)
        if (shown) ShowAudioForGame(_game, read: false);
        if (shown && _audioGame is { Platform: not Platform.Switch2 }) { d.Tick.Stop(); return; }
        if (shown)
        {
            d.Tick.Start();
            if (d.Panel.Model is { } m) m.EditOrigin = d.Origin;
            _ = LoadAudio();
        }
        else
        {
            d.Tick.Stop();
            d.Wave.Stop();
            d.Bar.Playing = false;
        }
    }

    /// The tab has been built (tests).
    internal bool AudioTabBuilt => _tabAudio != null;

    /// Builds the Audio tab: the sound list in a side panel on the left, and in the centre a frame that says what the
    /// selected sound is, with the audio player bar under it.
    void EnsureAudioTab()
    {
        if (_tabAudio != null || _audioPage is not { } page) return;
        page.SuspendLayout();
        var left = new SidePanel("Every sound", 30f, DockStyle.Left);
        var panel = new AudioEditorPanel { Dock = DockStyle.Fill, Origin = AudioOrigin.AudioTab, ShowsAnimations = false };
        panel.Languages.SetExtra(_cfg.AudioLanguages);
        panel.Languages.ExtraChanged += extra => { _cfg.AudioLanguages = extra.Count == 0 ? null : extra.Order(StringComparer.Ordinal).ToList(); _cfg.Save(); };
        left.Body.Controls.Add(panel);
        left.Body.AutoScroll = false;
        var frame = _audioTabFrame = new PreviewFrame { Title = "Audio", Description = "Every sound of the game: music, fanfares, effects, voices, instruments" };
        var note = _audioTabNote = new Label
        {
            Dock = DockStyle.Fill, AutoSize = false, UseMnemonic = false, Tag = "muted", TextAlign = ContentAlignment.MiddleCenter,
            Text = AudioTabHint,
        };
        frame.Stage.Controls.Add(note);
        var bar = new AudioPlayerBar { Dock = DockStyle.Bottom, AccessibleName = "Sound player (Audio tab)" };
        frame.Controls.Add(bar);
        page.Controls.Add(frame);
        page.Controls.Add(left);
        // Tab reaches the list first, then the player (review AUD-UI2); the docking order stays (the frame fills)
        left.TabIndex = 0;
        frame.TabIndex = 1;
        page.ResumeLayout(true);
        Theme.Apply(page);
        _tabAudio = NewAudioDeck(panel, bar);
        ShowAudioForGame(_audioGame ?? _game);
    }

    const string AudioTabHint = "Pick a sound on the left to hear it and change it.\r\nSave to… keeps the changes in the mod under Into: at the top; Install puts them in the game.\r\nOn Models, ♪ Open in Audio brings a character's sounds here.";

    /// The Audio tab's centre for the selected sound: its name, what it is, what it will play and what the mod plays
    /// now. Called again on every change of the model and after an Apply (review AUD-B5).
    void AudioTabSelected(AudioEntry? e)
    {
        if (_audioTabFrame is not { } f) return;
        if (e == null) { f.Title = "Audio"; f.Description = "Every sound of the game: music, fanfares, effects, voices, instruments"; if (_audioTabNote != null) _audioTabNote.Text = AudioTabHint; return; }
        f.Title = e.Name;
        f.Description = $"{AudioCatalog.CategoryName(e.Category)} · {e.Group} · {e.Facts} · in the game: {e.Cue}";
        if (_audioTabNote != null && AudioModel is { } m) _audioTabNote.Text = AudioTabNoteFor(m, e, _tabAudio!.Panel.List.PickText) + "\r\n\r\nPress Play below to hear it.";
    }

    /// "Plays: …" and "In the mod now: …" for a sound (review AUD-C2: a voice swap's take showed as "its own sound").
    ///  * a pick: "Plays: <pick>"; Original over a voice swap's take: "Plays: Dampé's voice (NV_Dampe_Angry01), from the voice swap";
    ///  * what the mod has now when it isn't that: the audio editor's applied sound and who set it, or the voice swap's take.
    internal static string AudioTabNoteFor(AudioEditorModel m, AudioEntry e, Func<AudioPick, string> pickText)
    {
        var pick = m.PickOf(e.Cue);
        bool applied = m.Applied.Contains(e.Cue);
        string? take = m.VoiceTakes.TryGetValue(e.Cue, out var t) ? AudioOverlap.VoiceText(t) : null;
        string plays = !pick.IsOriginal ? pickText(pick) : take != null ? $"{take}, from the voice swap" : "its own sound";
        string? now = null;
        if (applied)
        {
            var was = m.AppliedPickOf(e.Cue);
            // an origin not recorded is an earlier version of the studio's Apply (worded as who set it, not where from)
            string by = m.AppliedOriginOf(e.Cue) is { } o ? $"set from {AudioOrigin.Name(o)}" : "set by an earlier version of the studio";
            now = was == pick ? by : $"{pickText(was)}, {by} (a save here changes it)";
        }
        else if (take != null && !pick.IsOriginal) now = $"{take}, from the voice swap (a save here changes it)";
        else if (!pick.IsOriginal) now = "its own sound (a save here changes it)";
        return $"Plays: {plays}" + (now != null ? $"\r\nIn the mod now: {now}." : "");
    }

    // ------------------------------------------------------------------ the warning

    /// Answers the overlap warning without showing it (tests): the sounds, the origin of the change, the mod's name.
    internal Func<IReadOnlyList<AudioClash>, string, string, OverlapAnswer>? AudioOverlapAnswer { get; set; }

    /// Asks about sounds a change from <paramref name="origin"/> would alter that someone else set: "Replace them",
    /// "Keep the Audio tab's sounds" (Characters' sounds, the voice swap's takes, the mod's own sounds; mixed: "Keep
    /// what's there"), or Cancel (review AUD-UI1: one owner was named for mixed owners, and the labels didn't match).
    /// A themed question (Confirm, the app's FooterDialog), asked before anything is written.
    OverlapAnswer AskAudioOverlap(IReadOnlyList<AudioClash> clashes, string origin, string modName)
    {
        if (AudioOverlapAnswer is { } answer) return answer(clashes, origin, modName);
        string from = origin == AudioOrigin.AudioTab ? "the Audio tab" : "Characters";
        return Confirm.Ask(this, AudioOverlap.Title(clashes), AudioOverlap.Message(clashes, from, modName), "Replace them", AudioOverlap.KeepLabel(clashes)) switch
        {
            "Replace them" => OverlapAnswer.Replace,
            null => OverlapAnswer.Cancel,
            _ => OverlapAnswer.Keep,
        };
    }

    /// After any voice write into <paramref name="modRoot"/> (a swap, with or without sounds let go of, or the voice
    /// taken out): the audio editor shown follows the mod. Its records and the voice swap's takes are read again (the
    /// user's edits not yet applied stay), so a sound left Original says and plays the voice's take, or its own sound
    /// again (AUD-C2: this ran only when sounds were let go of, so after a swap with no clash, or the voice taken
    /// out, an open Audio tab still said "Plays: its own sound"). <paramref name="released"/>: the audio editor's
    /// sounds a swap answered "Replace them" let go of.
    void AudioFollowsVoice(string modRoot, IReadOnlyCollection<string>? released = null, int removed = 0)
    {
        UI(() =>
        {
            if (released is { Count: > 0 })
                Log($"Audio: {Plural(released.Count, "sound")} the audio editor set now play the voice swap's takes" + (removed > 0 ? $" ({Plural(removed, "file")} no longer needed removed)" : ""));
            if (AudioModel is { } m && !string.IsNullOrWhiteSpace(m.ModRoot) && string.Equals(Path.GetFullPath(m.ModRoot).TrimEnd('\\'), Path.GetFullPath(modRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                m.ReloadApplied();   // raises Changed: the Audio tab's centre is written again
                // the bar holds the sound as it was before the voice changed: Play reads it again
                if (_tabAudio is { Bar.Playing: false } d) d.Loaded = null;
            }
        });
    }
}
