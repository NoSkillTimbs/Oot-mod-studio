using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Sound;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Gui;

/// Characters › Swap model › Voices (VOICE-EDITOR-DECISIONS.md): the glue between the Swap panel's
/// <see cref="VoiceEditorPanel"/> and the voice core. It builds the editor's model for the source and target picked
/// (VoiceEditorModel.For, with the working mod's stored choices), plays clips (VoicePreview, off the UI thread),
/// saves the choices, applies them into the working mod (WorkingModOrAsk, as the swap does), and after a panel
/// swap (RunPanelSwap) saves and applies them, or with the switch off takes an earlier voice swap out. A voice step
/// that fails is a warning on the swap's card, never a failed swap. The bank is written by the sound-bank module
/// (<see cref="ModSoundBanks"/>, review 3 card 2): it holds the mod's banks from the scan to the end of the rebuild
/// (an Audio Apply of the same mod waits, AUD-C4), finds the sounds the Audio tab (or the mod's own files) set,
/// takes the one answer, and writes the voice and lets the audio editor go of the replaced sounds in one rebuild.
public sealed partial class MainForm
{
    /// The model for one source, target and mod (Root "" with no working mod: nothing stored is merged).
    sealed record VoiceState(string SourceId, string TargetId, string Root, Task<(VoiceEditorModel? Model, string? Note)> Load);

    VoiceState? _voice;

    /// What a voice step did, for the swap's card and the log: a line, or a problem (a warning). <paramref name="Wrote"/>:
    /// false when a write into the mod failed part way (the waiting install is dropped); true or null otherwise.
    internal sealed record VoiceOutcome(string? Line, string? Problem, bool? Wrote = null);

    /// Hooks the Voices section to the panel (BuildSwapTab).
    void SetUpVoices(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        var ed = panel.Voices;
        panel.SourceChanged += s => _ = LoadVoices(v);
        panel.HeadingChanged += h => _ = LoadVoices(v);   // another target character
        WorkingModChanged += m => _ = LoadVoices(v);
        ed.PlayRequested += (cue, original) => _ = PlayVoice(cue, original);
        ed.SaveClicked += async () => await SaveVoiceChoices(v);
        ed.ApplyClicked += async () => await ApplyVoicesNow(v);
        NamesWorkingMod(ed.ApplyNow, "Save");
    }

    /// The editor for what the panel shows now, read for <paramref name="root"/> (default: the working mod).
    /// Unchanged source, target and mod: the model already there. Another mod for the same pair: choices not yet
    /// saved come along (the user's picks win over what that mod stored).
    async Task<VoiceEditorModel?> LoadVoices(CatalogView v, string? root = null)
    {
        if (v.Swap is not { } panel) return null;
        var target = v.Selected;
        var source = panel.Sources.Selected?.Entry;
        root ??= PeekWorkingMod()?.Root ?? "";
        if (target == null || source == null || _studio.Vanilla == null || source.Id == target.Id)
        {
            if (_voice != null) { _voice = null; panel.SetVoices(null); }
            return null;
        }
        if (_voice is { } cur && cur.SourceId == source.Id && cur.TargetId == target.Id && string.Equals(cur.Root, root, StringComparison.OrdinalIgnoreCase))
            return (await cur.Load).Model;

        bool samePair = _voice is { } was && was.SourceId == source.Id && was.TargetId == target.Id;
        IVoiceEditor? carry = samePair && panel.Voices.Model is { Dirty: true } dirty ? dirty : null;
        bool on = samePair ? panel.Voices.VoiceOn : true;
        var state = new VoiceState(source.Id, target.Id, root, BuildVoices(source, target, root));
        _voice = state;
        var (model, note) = await state.Load;
        if (_voice != state) return model;   // another source, target or mod was picked meanwhile
        if (model != null && carry != null && !ReferenceEquals(carry, model)) CopyVoiceChoices(carry, model);
        panel.SetVoices(model, note, on);
        // every voice in the game, read now in the background (once a session: the model's library keeps it), so
        // "Any character" doesn't stop the window while the banks are read
        if (model != null && model.Rows.FirstOrDefault()?.Key is { } first)
            _ = Task.Run(() => { try { model.Options(first, true); } catch (Exception e) when (e is not OutOfMemoryException) { } });
        return model;
    }

    async Task<(VoiceEditorModel?, string?)> BuildVoices(CatalogEntry source, CatalogEntry target, string root)
    {
        try
        {
            return await Task.Run(() =>
            {
                var m = VoiceEditorModel.For(_studio, source.Id, target.Id, root, VoiceSwap.DefaultLanguage, source.Actors);
                if (m != null) { WarmVoiceLists(m); return (m, (string?)null); }
                // which side has none: the source's clips, or the target's own voice
                bool sourceHas = false;
                try { sourceHas = VoiceSwap.VoiceBankFor(_studio, source.Id, VoiceSwap.DefaultLanguage, source.Actors) != null; }
                catch (Exception e) when (e is not OutOfMemoryException) { }
                return ((VoiceEditorModel?)null, sourceHas ? $"{target.DisplayName} has no voice to replace" : $"{source.DisplayName} has no voice clips to use");
            });
        }
        catch (NotImplementedException) { return (null, null); }   // the voice core isn't in this build yet: no section
        catch (Exception e)
        {
            Log($"Voices: couldn't read {source.DisplayName}'s or {target.DisplayName}'s voice ({e.Message})");
            return (null, null);
        }
    }

    /// Reads, off the UI thread, the lists the panel will ask for when it shows the rows: each row's own list, and
    /// every voice in the game for a row holding a clip of another character's (a stored "Any character" pick).
    /// Reading every voice bank takes seconds; the model keeps what it read, so the panel's own calls are quick.
    internal static void WarmVoiceLists(IVoiceEditor m)
    {
        foreach (var row in m.Rows)
        {
            var own = m.Options(row.Key, false).Select(o => o.Cue).ToHashSet(StringComparer.Ordinal);
            if (row.Takes.Any(t => t.Chosen != null && !own.Contains(t.Chosen))) m.Options(row.Key, true);
        }
    }

    /// Puts <paramref name="from"/>'s choices on <paramref name="to"/> (the same pair, read for another mod): each
    /// take's clip where it differs, then each row's lock.
    internal static void CopyVoiceChoices(IVoiceEditor from, IVoiceEditor to)
    {
        var takes = to.Rows.SelectMany(r => r.Takes).GroupBy(t => t.Cue, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var t in from.Rows.SelectMany(r => r.Takes))
            if (takes.TryGetValue(t.Cue, out var now) && !string.Equals(now.Chosen, t.Chosen, StringComparison.Ordinal))
                to.ChooseTake(t.Cue, t.Chosen);
        var rows = to.Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        foreach (var r in from.Rows)
            if (rows.TryGetValue(r.Key, out var now) && now.Locked != r.Locked)
                to.SetLocked(r.Key, r.Locked);
    }

    // ------------------------------------------------------------------ play

    /// ▶: decodes the clip off the UI thread and plays it. Original plays the game's own sound (not the mod's, which
    /// may hold the swapped voice); a clip is read through the working mod, as the mod has it.
    async Task PlayVoice(string cue, bool original)
    {
        string? root = original ? null : PeekWorkingMod()?.Root;
        try
        {
            bool? played = await Task.Run(() => VoicePreview.Wav(_studio, cue, root) is { } wav ? VoicePreview.Play(wav) : (bool?)null);
            if (played == null && _studio.Vanilla == null) NeedSetup(SetupItem.GameDump, $"Set your game dump first: {cue} is played from the game's voice banks.");   // not "isn't in any bank"
            else if (played == null) Toast(Tone.Warn, $"{cue} isn't in any of the game's voice banks.");
            else if (played == false) Toast(Tone.Warn, $"{cue} couldn't be played: is a sound device on?");
        }
        catch (NotImplementedException) { Log("Voices: playing clips isn't in this build yet."); }
        catch (Exception e) { Toast(Tone.Warn, $"{cue} couldn't be played: {e.Message}"); }
    }

    // ------------------------------------------------------------------ save and apply

    /// The editor read for <paramref name="into"/> (the mod being written): the one shown when it is that mod's,
    /// else read again for it with the choices shown carried over.
    async Task<VoiceEditorModel?> VoicesFor(CatalogView v, ModTarget into)
    {
        if (_voice is not { } cur) return null;
        var shown = (await cur.Load).Model;
        if (string.Equals(cur.Root, into.Root, StringComparison.OrdinalIgnoreCase)) return shown;
        var model = await LoadVoices(v, into.Root);
        if (model != null && shown != null && !ReferenceEquals(model, shown)) CopyVoiceChoices(shown, model);
        return model;
    }

    async Task SaveVoiceChoices(CatalogView v)
    {
        if (v.Swap is not { } panel || panel.Voices.Model is not { } shown) return;
        var into = await WorkingModOrAsk($"{shown.TargetName}'s voice choices");
        if (into == null) return;
        try
        {
            if (await VoicesFor(v, into) is not { } model) return;
            model.Save();
            panel.Voices.SetModel(model, panel.Voices.VoiceOn);   // Dirty is off now: Save waits for the next change
            Toast(Tone.Good, $"Saved the voice choices for {model.TargetName} in “{into.Name}”. The next swap uses them.");
        }
        catch (Exception e) { Toast(Tone.Warn, $"The voice choices weren't saved: {e.Message}"); }
    }

    /// "Save to <mod>": the voice written into the working mod, without swapping the model again.
    async Task ApplyVoicesNow(CatalogView v)
    {
        if (v.Swap is not { } panel || panel.Voices.Model is not { } shown) return;
        VoiceOutcome done;
        var into = await WorkingModOrAsk($"{shown.TargetName} with {shown.SourceName}'s voice");
        if (into == null) return;
        // the write session first (after an install already running), before the scan and the question (review
        // AUD-B1): an install asked for meanwhile waits for the voice, and isn't run when the write failed
        using (var writing = await OpenModWriteAsync(into, $"{shown.TargetName}'s voice"))
        {
            try { done = await ApplyVoices(v, into, panel.Voices.VoiceOn); }
            catch { writing.Fail(); throw; }
            if (done.Wrote == false) writing.Fail(); else writing.Commit();
        }
        await AfterWrite(() => { ModFilesChanged(); return Task.CompletedTask; }, "refreshing the lists", Log);
        if (done.Problem != null) Toast(Tone.Warn, done.Problem);
        else Toast(Tone.Good, done.Line ?? $"{shown.TargetName}'s voice is as it was: nothing to write.");
    }

    /// What the Voices section said for a swap when its button was pressed: the switch, and the section's editor
    /// when it was for this pair (its choices are the user's). Taken at the click, so nothing that happens while the
    /// swap runs (another character or source picked, the source list refilled, another working mod, the section
    /// read again) can make the voice step skip: 1.5.1 skipped it silently when the section's state had moved on
    /// (Dampé onto Young Link left the voice "unchanged in game").
    internal sealed record VoiceIntent(string SourceId, string TargetId, bool On, Task<(VoiceEditorModel? Model, string? Note)>? Load, string? Root);

    /// The voice intent for a swap of <paramref name="source"/> onto <paramref name="target"/>, read now.
    VoiceIntent VoiceIntentFor(CatalogView v, CatalogEntry source, CatalogEntry target)
    {
        var cur = _voice is { } s && s.SourceId == source.Id && s.TargetId == target.Id ? s : null;
        bool on = v.Swap is not { } panel || panel.Voices.Model == null || cur == null || panel.Voices.VoiceOn;
        return new VoiceIntent(source.Id, target.Id, on, cur?.Load, cur?.Root);
    }

    /// After a panel swap of <paramref name="source"/> onto <paramref name="target"/> into <paramref name="into"/>:
    /// the voice as the section said when the swap was asked for (<paramref name="intent"/>). The editor shown then
    /// is used when it was read for <paramref name="into"/>; else it is read for it now (its choices carried over).
    /// Never null and never silent: when the voice can't be changed the outcome says why.
    async Task<VoiceOutcome> VoicesAfterSwap(CatalogView v, CatalogEntry source, CatalogEntry target, ModTarget into, VoiceIntent intent)
    {
        string who = target.DisplayName;
        VoiceEditorModel? shown = null;
        string? note = null;
        try { if (intent.Load != null) (shown, note) = await intent.Load; }
        catch (Exception e) { note = e.Message; }
        if (!intent.On)
        {
            string tb = VoiceSwap.TargetBank(target.Id) ?? shown?.TargetBank ?? "";
            if (shown == null || !VoiceSwap.HasVoiceSwap(into.Romfs, tb)) { string off = $"Voice: {who} keeps their own voice (the Voices switch is off)"; Log(off); return new(off, null); }
            return await ApplyVoiceModel(v, shown, into, on: false);
        }
        var model = shown != null && string.Equals(intent.Root, into.Root, StringComparison.OrdinalIgnoreCase) ? shown : null;
        if (model == null)
        {
            // the section was read for another mod (or not at all, or it was replaced meanwhile): read it for this one
            (model, var why) = await BuildVoices(source, target, into.Root);
            note = why ?? note;
            if (model != null && shown != null && !ReferenceEquals(shown, model)) CopyVoiceChoices(shown, model);
        }
        if (model == null)
        {
            // said, never skipped: no voice for the pair is a plain line, a voice that couldn't be read a problem
            string line = $"Voice: {who} keeps their own voice ({note ?? $"{source.DisplayName}'s or {who}'s voice couldn't be read: see Details"})";
            Log(line);
            return note != null && (note.Contains("has no voice", StringComparison.Ordinal) || note.Contains("no voice clips", StringComparison.Ordinal)) ? new(line, null) : new(null, line);
        }
        return await ApplyVoiceModel(v, model, into, on: true);
    }

    /// On: the choices saved and the bank rebuilt into the mod, then checked. Off: an earlier voice swap for the
    /// target taken out (backed up), or nothing. Never throws: a failure is the outcome's problem.
    async Task<VoiceOutcome> ApplyVoices(CatalogView v, ModTarget into, bool on)
    {
        VoiceEditorModel? model;
        try { model = await VoicesFor(v, into); }
        catch (Exception e) { Log($"Voice not changed: {e.Message}"); return new(null, $"Voice not changed: {e.Message}"); }
        // said, never skipped silently: the section lost its editor (another character or source was picked)
        if (model == null) return new(null, "Voice not changed: the Voices section has no voice loaded now. Pick the character and the source again, then Apply.");
        return await ApplyVoiceModel(v, model, into, on);
    }

    /// <see cref="ApplyVoices"/> with the editor in hand, through the sound-bank module: the mod's banks held, the
    /// sounds someone else set asked about once (Replace / Keep / Cancel), the voice written and the replaced sounds
    /// let go of in one rebuild, then checked apart (review AUD-B3: a check that throws is a problem, not "Voice not
    /// changed"). The caller holds the write session (the swap's, or the Voices section's save's); the module's rebuild, the
    /// voice taken out included, writes inside a session of its own nested in it.
    async Task<VoiceOutcome> ApplyVoiceModel(CatalogView v, VoiceEditorModel model, ModTarget into, bool on)
    {
        var panel = v.Swap;
        if (on == false && !VoiceSwap.HasVoiceSwap(into.Romfs, model.TargetBank)) return new(null, null);
        SoundBankLease? banks = null;
        try
        {
            // the game's sound list (which banks a sound is in), for a mod that already has sounds: the one the window
            // reads for the Audio tab, asked for before the banks are held (speed note 2026-11-25: a full read of it
            // ran here with the lease and the write session held, so an install and the Audio tab's Apply waited too)
            var audioCat = on ? await VoiceScanCatalog(into, model.TargetBank) : null;
            banks = await OpenSoundBanks(into.Root);   // the caller's write session is open (the swap's, or the Voices section's save)
            // the editor for this mod: its choices written first (the next swap uses them)
            var change = await Task.Run(() => on ? model.Change(banks, audioCat) : banks.VoiceOff(_studio, model.TargetBank));
            if (!on)
            {
                var off = await Task.Run(change.Commit);
                AudioFollowsVoice(into.Root);   // an open Audio tab: the takes are the sounds' own again (AUD-C2)
                string line = $"Voice: {model.TargetName} keeps their own voice (the earlier voice swap was taken out: {Plural(off.VoiceRemoved.Count, "file")})";
                Log(line);
                return new(line, null, true);
            }
            // sounds the Audio tab (or the mod's own files) set that this voice would replace: asked before anything is written
            var answer = OverlapAnswer.Keep;
            var clashes = change.Clashes;
            if (clashes.Count > 0)
            {
                answer = AskAudioOverlap(clashes, AudioOrigin.Characters, into.Name);
                Log(AudioOverlap.LogLine("Voice", clashes, answer));
                if (answer == OverlapAnswer.Cancel)
                {
                    string kept = $"Voice: {model.TargetName}'s voice was left as it was (cancelled at the warning about the sounds {AudioOverlap.OwnersText(clashes)} set)";
                    Log(kept);
                    return new(kept, null);
                }
                change.Decide(answer);
            }
            if (panel != null) panel.Voices.Enabled = false;   // the model is being written from another thread
            SoundBankResult done;
            try
            {
                try { done = await Task.Run(() => { model.Save(); return change.Commit(); }); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // part of it may be in the mod (the records then say so, AUD-N2): said, with the way to finish it
                    string again = VoiceApplied.Unfinished(into.Root) != null ? " Part of it may be in the mod: apply the voice again to finish it." : "";
                    Log($"Voice not changed: {e.Message}{again}");
                    AudioFollowsVoice(into.Root);
                    return new(null, $"Voice not changed: {e.Message}{again}", false);
                }
                // the voice is written: what follows reports, and nothing in it may say it wasn't
                var problems = await Task.Run(() => AfterSoundWrite(model.Check));
                var res = done.Voice!;
                // an open Audio tab follows every voice write, not only one that let go of sounds (AUD-C2)
                AudioFollowsVoice(into.Root, done.Released, done.ReleaseRemoved.Count);
                string them = clashes.Count == 0 ? "" : AudioOverlap.OwnersText(clashes);
                string line = $"Voice: {model.TargetName} now uses {model.SourceName}'s voice ({Plural(res.Replaced, "take")})"
                              + (clashes.Count == 0 ? "" : answer == OverlapAnswer.Replace ? $"; replaced {Plural(clashes.Count, "sound")} set by {them}" : $"; kept {Plural(clashes.Count, "sound")} as {them} had {(clashes.Count == 1 ? "it" : "them")}");
                Log(line);
                Log($"  {model.Summary()}");
                if (res.Removed.Count > 0) Log($"  removed {Plural(res.Removed.Count, "voice file")} the previous voice swap left behind (kept in Backups)");
                foreach (var p in problems) Log("  voice problem: " + p);
                return new(line, problems.Count == 0 ? null : $"Voice: {problems[0]}{(problems.Count > 1 ? $" (+{problems.Count - 1} more in Details)" : "")}", true);
            }
            finally
            {
                // the section shows the model written only while it is still the one for this pair
                if (panel != null)
                {
                    panel.Voices.Enabled = panel.State != SwapPanel.Mode.Running;
                    if (panel.Voices.Model == null || ReferenceEquals(panel.Voices.Model, model)) panel.Voices.SetModel(model, on);
                }
            }
        }
        catch (Exception e)
        {
            // Wrote = false: the caller fails its write session (AUD-N3: it said nothing, the session was committed
            // and an install waiting for it ran, though the voice taken out or the scan had thrown)
            Log($"Voice not changed: {e.Message}");
            return new(null, $"Voice not changed: {e.Message}", false);
        }
        finally { banks?.Dispose(); }
    }

    /// The game's sound list for a voice swap's scan, or null when the mod has no sounds the scan could find (then
    /// nothing is read). It is the window's own read (<see cref="AudioCatalogTask"/>, shared with the Audio tab and
    /// made once per dump), awaited before the mod's banks are held. Null too when it couldn't be read: the swap
    /// then still works unless sounds have to be let go of ("Replace them"), which the module refuses without it.
    async Task<AudioCatalog?> VoiceScanCatalog(ModTarget into, string targetBank)
    {
        if (_studio.Vanilla == null) return null;
        bool needed = await Task.Run(() => AudioChoiceSet.Load(into.Root).Applied.Count > 0 || VoiceSwap.HasVoiceSwap(into.Romfs, targetBank) || Directory.Exists(Path.Combine(into.Romfs, "Sound")));
        if (!needed) return null;
        int dump = _studio.DumpGeneration;
        if (_audioCatalog == null) _audioCatalogDump = dump;                       // nothing read yet: this read is this dump's
        else if (dump != _audioCatalogDump) return await Task.Run(() => { try { return AudioCatalog.For(_studio); } catch (Exception e) when (e is not OutOfMemoryException) { return (AudioCatalog?)null; } });   // the Audio tab hasn't seen the new dump yet: its read is left alone
        return await AudioCatalogTask();
    }

    static string Plural(int n, string what) => n == 1 ? $"1 {what}" : $"{n:N0} {what}s";

    /// The swap's card with what the voice step did: its line under the summary, a problem as a warning (the swap
    /// itself still succeeded, so the title stays).
    internal static JobResult WithVoice(JobResult result, VoiceOutcome? voice)
    {
        if (voice == null) return result;
        var r = result;
        if (voice.Line != null) r = r with { Summary = r.Summary + "\r\n" + voice.Line };
        if (voice.Problem != null) r = r with { Tone = r.Tone == Tone.Good ? Tone.Warn : r.Tone, Problems = [.. r.Problems, voice.Problem] };
        return r;
    }
}
