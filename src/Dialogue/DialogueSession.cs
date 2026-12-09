using OotModStudio.Dialogue.TextBox;
using OotModStudio.Mods;

namespace OotModStudio.Dialogue;

/// What asking a <see cref="DialogueSession"/> to write its edits came to.
public abstract record DialogueWriteResult
{
    DialogueWriteResult() { }

    /// The edits are in the mod. OtherMod: it was not the mod whose text was shown — the session now shows that
    /// mod's text (load it again). StillWide: lines that were fitted but still have a word wider than the box.
    public sealed record Written(string ModRoot, string ModName, DialogueStore.Written Write, bool OtherMod, int StillWide = 0) : DialogueWriteResult
    {
        /// "Wrote 2 lines in 1 message file to Mals/… in Ranch Rewrite".
        public string Summary => Write.Summary + " in " + ModName;
        /// The archive written, and the message files in it that changed.
        public string File => Write.File;
        public IReadOnlyList<string> Members => Write.Members;
    }

    /// Nothing was written: edited lines run off the text box, and the user is asked first (fit them and write,
    /// write as they are, or cancel: <see cref="DialogueSession.Answer"/> / <see cref="DialogueSession.CancelAsk"/>).
    /// The edits stay as they are meanwhile.
    public sealed record NeedsAnswer(string ModRoot, IReadOnlyList<DialogueLine> Misfits) : DialogueWriteResult;

    /// There was nothing to write (no edits, or no text loaded).
    public sealed record Nothing : DialogueWriteResult;

    /// The write failed; nothing was written and the edits stay. Error: what was thrown.
    public sealed record Refused(string Why, Exception? Error = null) : DialogueWriteResult;

    /// What came of it, in the one set of words every place that saves text says it with (the Talk page's status
    /// line, the Schedules tab's Save report).
    public string Sentence => this switch
    {
        Written { ModRoot: DialogueSession.LayerTarget } w =>
            $"Saved {w.Write.Lines} line{(w.Write.Lines == 1 ? "" : "s")}{(w.Write.Added > 0 ? $" ({w.Write.Added} new)" : "")} in your text layer. " +
            "They go into the game at the next install (Ctrl+I), on top of the mods that are on; no mod was changed.",
        Written w => w.Summary + ".",
        NeedsAnswer a => $"The text is not saved yet: {a.Misfits.Count} line{(a.Misfits.Count == 1 ? " runs" : "s run")} off the text box, and the Lines page asks what to do.",
        Refused r => "The text was not saved: " + r.Why,
        _ => "There were no text edits to save.",
    };
}

/// What to load: the language, the mod whose text to show (null: the game's own; ignored unless Chosen, when the
/// default is worked out), and the working mod (the header chip's).
public sealed record DialogueLoadPlan(string Language, string? Mod, bool Chosen, string? Workshop);

/// A loaded text, before the session takes it: the store with the kept edits put back, the mod it is from, the mods
/// that have this language's text, the languages of the game, and what putting the edits back came to.
public sealed record DialogueText(DialogueStore Store, string? Mod, IReadOnlyList<ModTarget> WithText, IReadOnlyList<string> Languages, DialogueDrafts.Restored Restored)
{
    /// Lines of the text layer put on the text (they show as the game will after the next install).
    public int Layered { get; init; }
    /// Why the text layer's file couldn't be read (<see cref="TextLayer.Problem"/>, a sentence); null when it was.
    /// Its lines are then not on the text, and saving into it is refused until it can be read (TXT-B1).
    public string? LayerProblem { get; init; }
    /// The layer's entries that can't be used and were left out (<see cref="TextLayer.SkippedNote"/>); null: none.
    public string? LayerSkipped { get; init; }
}

/// The Dialogue page's state without the page: whose text is shown ("Text from": the game's or a mod's), the edits
/// made on it, the edits kept between sessions (<see cref="DialogueDrafts"/>, per language and mod, each with the
/// text it was made on), the kept edits that no longer match their line (stale), the edited lines that run off the
/// game's text box (misfits), and the write — which asks first when there are misfits and says what it came to
/// (<see cref="DialogueWriteResult"/>). Call it from one thread (the UI's); only <see cref="Read"/> may run on another.
public sealed class DialogueSession
{
    readonly Studio? _studio;
    readonly Func<List<ModTarget>?>? _mods;
    readonly Func<DialogueStore, string, DialogueStore.Written?> _writer;
    readonly Func<TextLayer?>? _layer;

    /// <paramref name="mods"/>: the mods offered under "Text from" (null, or a null answer: the user's library;
    /// given, the default text is the first of them that has the language's text). <paramref name="writer"/>: writes
    /// the store's edits into a mod (default: <see cref="DialogueStore.Write"/>). <paramref name="layer"/>: the
    /// studio's text layer, which <see cref="Save"/> saves into and whose lines are shown on every text loaded
    /// (null: none; the text is then shown as the mod or the game has it).
    public DialogueSession(Studio? studio, DialogueDrafts? drafts = null, Func<List<ModTarget>?>? mods = null, Func<DialogueStore, string, DialogueStore.Written?>? writer = null, Func<TextLayer?>? layer = null)
    {
        _studio = studio;
        _mods = mods;
        _layer = layer;
        Drafts = drafts ?? DialogueDrafts.Shared ?? DialogueDrafts.InMemory();
        _writer = writer ?? ((store, mod) => store.Write(_studio ?? throw new InvalidOperationException("The game dump is needed to write dialogue."), mod));
    }

    /// The text layer edits are saved into (null: none could be had: no game dump).
    public TextLayer? Layer
    {
        get { try { return _layer?.Invoke(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; } }
    }

    /// What <see cref="Write"/> is given to save into the text layer instead of a mod (see <see cref="Save"/>).
    public const string LayerTarget = "\u0001text layer";

    /// "Text from: in the game": the text as the next install leaves it from the mods that are on (the per-line
    /// merge of <see cref="GameText"/>: the dialogue swap's lines, then the mods by load order), with the text layer
    /// on top: the answer to "what will this line say in game?". The default when no working mod has the language's
    /// text and a mod that is on has.
    public const string InGame = "\u0002in the game";

    static bool SameTarget(string? a, string? b) =>
        a == LayerTarget || b == LayerTarget ? a == b : SameMod(a, b);

    /// The kept edits (the app's file; in memory when there is no shared one — tests, screenshots — so that
    /// changing whose text is shown still loses nothing).
    public DialogueDrafts Drafts { get; }

    // ------------------------------------------------------------------ whose text

    /// The language shown and edited.
    public string Language { get; set; } = DialogueStore.DefaultLanguage;
    /// The mod whose text is to be shown (null: the game's own); the loaded one is <see cref="LoadedMod"/>.
    public string? Source { get; private set; }
    /// The user picked <see cref="Source"/> (else it follows the default: the working mod, then the library's).
    public bool SourceChosen { get; private set; }
    /// The text shown, with the edits; null while none is loaded.
    public DialogueStore? Store { get; private set; }
    /// The mod the shown text came from (null: the game's own).
    public string? LoadedMod { get; private set; }
    /// The mods that have the shown language's text.
    public IReadOnlyList<ModTarget> ModsWithText { get; private set; } = [];

    /// Show that mod's text (null: the game's own). True when another text has to be loaded for it.
    public bool Choose(string? modRoot)
    {
        SourceChosen = true;
        if (SameMod(modRoot, LoadedMod) && Store != null) return false;
        Source = string.IsNullOrWhiteSpace(modRoot) ? null : modRoot == InGame ? InGame : Path.GetFullPath(modRoot);
        return true;
    }

    /// Back to the default: the working mod's text, then the library's.
    internal void ChooseNone() => (Source, SourceChosen) = (null, false);

    /// Two mod folders are the same (null and blank: the game's own text; <see cref="InGame"/> only itself).
    public static bool SameMod(string? a, string? b) => a == InGame || b == InGame ? a == b : Workspace.PathsEqual.Same(a, b);

    /// A mod's name as the user knows it ("the game" for the game's own text, "in the game" for the mods as installed).
    public string NameOf(string? modRoot)
    {
        if (modRoot == InGame) return "in the game";
        if (string.IsNullOrWhiteSpace(modRoot)) return "the game";
        var known = ModsWithText.FirstOrDefault(m => SameMod(m.Root, modRoot));
        return known?.Name ?? Path.GetFileName(Path.GetFullPath(modRoot).TrimEnd('\\', '/'));
    }

    // ------------------------------------------------------------------ loading

    string? _closedMod;
    int _closedEdits;

    /// Whose text a line reads as, for a sentence: "the game's", "Ranch Rewrite's", "the mods' (as installed)".
    public string WhoseText(string? modRoot) =>
        modRoot == InGame ? "the mods' (as installed)" : string.IsNullOrWhiteSpace(modRoot) ? "the game's" : NameOf(modRoot) + "'s";

    /// The mods "in the game" is made from: the ones that are on, in load order (given ones: all of them, in order).
    IReadOnlyList<(string Name, string Root)> OnMods(List<ModTarget> all, bool hooked)
    {
        if (hooked) return all.Select(m => (m.Name, m.Root)).ToList();
        try { return _studio!.Library.Mods.Where(m => m.Enabled).Select(m => (m.Name, Path.GetFullPath(m.Folder))).ToList(); }
        catch (Exception) { return []; }
    }

    /// What the next load is to read, with the working mod now.
    public DialogueLoadPlan Plan(string? workshop) => new(Language, Source, SourceChosen, workshop);

    /// Reads the text the plan names (the default one unless one was chosen) and puts the kept edits back on it.
    /// Slow (the game dump); any thread. Touches nothing of the session but its kept edits.
    public DialogueText Read(DialogueLoadPlan plan)
    {
        var studio = _studio ?? throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        string archive = DialogueStore.ArchivePath(studio, plan.Language);
        var (all, hooked) = Mods();
        var withText = all.Where(m => ModdedRomfs.Override(m.Root, archive) != null).ToList();
        string? mod = plan.Chosen ? plan.Mod : DefaultSource(archive, plan.Workshop, withText, hooked);
        var store = mod == InGame ? GameText.Resolve(studio, plan.Language, OnMods(all, hooked)).Store : DialogueStore.Load(studio, plan.Language, mod);
        // the text layer's lines on top: the text reads as the game will after the next install
        var layer = Layer;
        int layered = layer?.ApplyTo(store) ?? 0;
        foreach (var l in store.AllLines()) _ = l.Preview;      // parse and warm the search text
        // edits made on this text that were never written come back, still marked as edited
        var restored = Drafts.Apply(store, mod);
        return new DialogueText(store, mod, withText, DialogueStore.Languages(studio), restored) { Layered = layered, LayerProblem = layer?.Problem, LayerSkipped = layer?.SkippedNote };
    }

    (List<ModTarget> Mods, bool Hooked) Mods()
    {
        try
        {
            if (_mods?.Invoke() is { } given) return (given, true);
            return (_studio != null ? ModWrites.Targets(_studio) : [], false);
        }
        catch (Exception) { return ([], false); }
    }

    /// The default: the working mod when it has this language's text; else, when a mod of the library that is on
    /// has, the text as the next install leaves it (<see cref="InGame"/>: the mods that are on, merged per line);
    /// else the game's own.
    string? DefaultSource(string archive, string? workshop, List<ModTarget> withText, bool hooked)
    {
        if (!string.IsNullOrWhiteSpace(workshop) && ModdedRomfs.Override(workshop, archive) != null) return Path.GetFullPath(workshop);
        if (hooked) return withText.FirstOrDefault()?.Root;
        try
        {
            foreach (var m in _studio!.Library.Mods)
                if (m.Enabled && withText.Any(t => SameMod(t.Root, m.Folder))) return InGame;
        }
        catch (Exception) { }
        return null;
    }

    /// Lets go of the shown text before another is loaded: its edits are saved as kept edits first (nothing is
    /// lost), and the question about a write is dropped.
    public void Close()
    {
        SaveDrafts();
        _closedEdits = Store?.Edited.Count ?? 0;
        _closedMod = LoadedMod;
        if (Store != null) Store.Changed -= StoreChanged;
        Store = null;
        AskTarget = null;
        _stale.Clear(); _staleOrphans.Clear();
        _fitChecked.Clear();
    }

    /// Takes a loaded text. Returns what to tell the user about the kept edits (one message each).
    public IReadOnlyList<string> Open(DialogueText text)
    {
        if (Store != null) Close();
        var notes = new List<string>();
        var store = text.Store;
        Store = store; LoadedMod = text.Mod; Source = text.Mod; ModsWithText = text.WithText; Language = store.Language;
        store.Changed += StoreChanged;
        LayerProblem = text.LayerProblem;
        if (text.LayerProblem is { } unread) notes.Add("Dialogue: " + LayerUnreadNote(unread));
        if (text.LayerSkipped is { } skipped) notes.Add("Dialogue: " + skipped);
        string lang = store.Language;
        if (_closedEdits > 0 && !SameMod(_closedMod, text.Mod))
            notes.Add($"Dialogue: {_closedEdits} unsaved edit{(_closedEdits == 1 ? " is" : "s are")} kept with {NameOf(_closedMod)}'s text. Choose it under “Text from” to go on with {(_closedEdits == 1 ? "it" : "them")}.");
        else foreach (var (elsewhere, count) in Drafts.Elsewhere(lang, text.Mod))
            notes.Add($"Dialogue: {count} unsaved edit{(count == 1 ? " is" : "s are")} kept with {NameOf(elsewhere.Length == 0 ? null : elsewhere)}'s text (“Text from” shows {(count == 1 ? "it" : "them")}).");
        _closedEdits = 0;
        var back = text.Restored;
        foreach (var d in back.Stale)
        {
            if (store.Find(d.File, d.Label) is { } line) _stale[line] = d; else _staleOrphans.Add(d);
        }
        // saved again at once: edits of the older file (no mod recorded) are now this text's, and are not put back
        // onto another text as well when "Text from" changes before the next edit
        if (back.Lines > 0 || back.Stale.Count > 0) StoreChanged();
        if (back.Stale.Count > 0)
            notes.Add($"Dialogue: {back.Stale.Count} unsaved edit{(back.Stale.Count == 1 ? "" : "s")} from before no longer match{(back.Stale.Count == 1 ? "es" : "")} this text (it changed underneath). {(back.Stale.Count == 1 ? "It is" : "They are")} listed first in the Dialogue tab: use or discard {(back.Stale.Count == 1 ? "it" : "each")}.");
        if (back.Lines > 0) notes.Add($"Dialogue: {back.Lines} unsaved text edit{(back.Lines == 1 ? "" : "s")} from last time {(back.Lines == 1 ? "is" : "are")} back ({lang}). Save puts {(back.Lines == 1 ? "it" : "them")} in your text layer (in the game at the next install), or Revert line drops {(back.Lines == 1 ? "it" : "them")}.");
        foreach (var skip in back.Skipped) notes.Add("Dialogue: a kept edit could not be put back: " + skip);
        return notes;
    }

    /// Why the text layer wasn't on the text that is shown (its file couldn't be read when the text was loaded); null
    /// when it was read. The Talk tab says it in its status line.
    public string? LayerProblem { get; private set; }

    /// The Talk tab's sentence for a text layer that couldn't be read: <paramref name="problem"/> is the layer's own
    /// sentence (<see cref="TextLayer.Problem"/>).
    public static string LayerUnreadNote(string problem) =>
        "Your text layer couldn't be read, so its lines are not shown and nothing can be saved into it or taken out of it yet. " + problem;

    /// Takes a store loaded elsewhere (tests, tools): the kept edits of its language and of that mod are put back on it.
    public IReadOnlyList<string> Open(DialogueStore store, string? mod = null) =>
        Open(new DialogueText(store, mod, ModsWithText, [store.Language], Drafts.Apply(store, mod)));

    // ------------------------------------------------------------------ edits and kept edits

    /// Edits not yet written.
    public bool Dirty => Store?.Dirty ?? false;

    /// Sets a line's text. Null when it took; else why not (the markup is not valid yet: nothing changed).
    public string? Edit(DialogueLine line, string markup)
    {
        if (Store == null) return "No text is loaded.";
        try { Store.SetMarkup(line, markup); return null; }
        catch (FormatException ex) { return ex.Message; }
    }

    readonly Dictionary<DialogueLine, DialogueDrafts.Draft> _stale = [];        // kept edits that were not applied, by the line they are for
    readonly List<DialogueDrafts.Draft> _staleOrphans = [];                     // ...and those whose line this text does not have

    /// Kept edits made on text that has since changed under them: not applied, by the line they are for.
    public IReadOnlyDictionary<DialogueLine, DialogueDrafts.Draft> Stale => _stale;

    /// Puts a stale kept edit onto its line (it becomes an unwritten edit). Null when it did; else why not — the
    /// kept edit then stays kept and listed (it is the user's text).
    public string? UseStale(DialogueLine line)
    {
        if (Store == null || !_stale.TryGetValue(line, out var draft)) return "There is no kept edit for that line.";
        try { Store.SetMarkup(line, draft.Markup); }
        catch (FormatException ex) { return ex.Message; }
        _stale.Remove(line);
        _draftsPending = true; SaveDrafts();
        return null;
    }

    /// Drops a stale kept edit. False when the line has none.
    public bool DiscardStale(DialogueLine line)
    {
        if (!_stale.Remove(line)) return false;
        _draftsPending = true; SaveDrafts();
        return true;
    }

    bool _draftsPending;

    /// The edits changed: the kept edits want saving (the page saves them once the typing pauses).
    public event Action? EditsChanged;

    /// Edits not saved as kept edits yet.
    public bool DraftsPending => _draftsPending;

    void StoreChanged()
    {
        _draftsPending = true;
        EditsChanged?.Invoke();
    }

    /// Saves the kept edits now, when they changed (before a load, when the app closes, after a write).
    public void SaveDrafts()
    {
        if (Store == null || !_draftsPending) return;
        _draftsPending = false;
        Drafts.Save(Store, LoadedMod, _stale.Values.Concat(_staleOrphans));
    }

    // ------------------------------------------------------------------ does it fit the text box

    TextFit? _measure;
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], object> _fitChecked = new();
    static readonly object Fits = new(), DoesNotFit = new();

    /// The measure of the game's talk window (null until the text box is loaded: then nothing is a misfit).
    public TextFit? Measure
    {
        get => _measure;
        set { _measure = value; _fitChecked.Clear(); }
    }

    /// Lines the game does not show in the talk window: where it shows them instead; null for talk window lines.
    public static string? ElsewhereNote(DialogueLine line) => ElsewhereNote(line.File, line.Label);

    /// <see cref="ElsewhereNote(DialogueLine)"/> by message file and label.
    public static string? ElsewhereNote(string file, string label) =>
        label.StartsWith("Near_", StringComparison.Ordinal) ? "In the game: a speech balloon"
        : label.Length > 0 && label.All(char.IsAsciiDigit) ? "In the game: an answer button"
        : !file.StartsWith("EventFlowMsg/", StringComparison.Ordinal) ? "In the game: not a talk window line"
        : null;

    /// True for a line of the talk window whose text does not fit it. Only lines that read differently than in the
    /// game are measured (the game's own all fit); the answer is kept per text.
    public bool Misfit(DialogueLine line)
    {
        if (!line.Altered || ElsewhereNote(line) != null || _measure is not { } fit) return false;
        var bytes = line.Bytes;
        if (!fit.CanMeasure(line.Markup)) return false;         // characters of a font that is not loaded: not checked, so not flagged
        if (_fitChecked.TryGetValue(bytes, out var known)) return ReferenceEquals(known, DoesNotFit);
        bool bad = !fit.Fits(line.Markup);
        _fitChecked.AddOrUpdate(bytes, bad ? DoesNotFit : Fits);
        return bad;
    }

    /// The edited lines that do not fit the text box (only what the user changed is ever looked at).
    public List<DialogueLine> Misfits() => Store == null ? [] : Store.Edited.Where(Misfit).ToList();

    // ------------------------------------------------------------------ writing

    /// The mod a write waits on an answer for (null: nothing is asked).
    public string? AskTarget { get; private set; }
    public bool Asking => AskTarget != null;

    /// Writes the edits into that mod — unless edited lines run off the text box: then nothing is written and the
    /// answer is <see cref="DialogueWriteResult.NeedsAnswer"/> (the question stays open until answered or
    /// cancelled). Asked again while that question is open for the same mod, it writes them as they are.
    public DialogueWriteResult Write(string modRoot)
    {
        if (Store is not { Dirty: true }) return new DialogueWriteResult.Nothing();
        var misfits = Misfits();
        if (misfits.Count > 0 && !(Asking && SameTarget(AskTarget, modRoot)))
        {
            AskTarget = modRoot;
            return new DialogueWriteResult.NeedsAnswer(modRoot, misfits);
        }
        AskTarget = null;
        return WriteNow(modRoot, 0);
    }

    /// The answer to the question: fit: the lines that run off are broken again to fit first ("Fit them and
    /// write"); else they are written as they are. What still runs off is written as it is, not asked about again.
    public DialogueWriteResult Answer(bool fit)
    {
        if (AskTarget is not { } target || Store == null) return new DialogueWriteResult.Nothing();
        int stillWide = 0;
        if (fit && _measure is { } f)
        {
            foreach (var line in Misfits())
            {
                string fitted = f.Fit(line.Markup);
                try { if (fitted != line.Markup) Store.SetMarkup(line, fitted); }
                catch (FormatException) { stillWide++; continue; }
                if (!f.Fits(fitted)) stillWide++;
            }
        }
        AskTarget = null;
        return WriteNow(target, stillWide);
    }

    /// Nothing is written; the edits stay.
    public void CancelAsk() => AskTarget = null;

    /// The write itself. Into the mod the text came from: the written lines become the baseline. Into another mod:
    /// the edited lines go onto that mod's own text, and that mod's text is the one to show next (the result says
    /// OtherMod), so that "edited" and "changed from the game" are measured against one mod, not a mix of two.
    DialogueWriteResult WriteNow(string modRoot, int stillWide)
    {
        if (Store == null) return new DialogueWriteResult.Nothing();
        if (modRoot == LayerTarget) return SaveNow(stillWide);
        bool other = !SameMod(modRoot, LoadedMod);
        DialogueStore.Written? w;
        try { w = _writer(Store, modRoot); }
        catch (Exception ex) { return new DialogueWriteResult.Refused(ex.Message, ex); }
        if (w == null) return new DialogueWriteResult.Nothing();
        _draftsPending = true; SaveDrafts();   // written lines are no longer kept edits
        string name = NameOf(modRoot);
        if (other) { Source = Path.GetFullPath(modRoot); SourceChosen = true; }
        return new DialogueWriteResult.Written(modRoot, name, w, other, stillWide);
    }

    // ------------------------------------------------------------------ the text layer

    /// Saves the edits into the studio's text layer (no mod is needed or changed): the next install puts them on top
    /// of the mods that are on. Asks first about lines that run off the text box, as <see cref="Write"/> does.
    public DialogueWriteResult Save() => Write(LayerTarget);

    /// The save itself: every edited line goes into the layer; one that reads as the text under it again (the mod's
    /// or the game's) comes out of it. The saved lines become the baseline.
    DialogueWriteResult SaveNow(int stillWide)
    {
        var store = Store!;
        if (Layer is not { } layer) return new DialogueWriteResult.Refused("There is no text layer to save into (the game dump is needed: Settings).");
        var edited = store.Edited;
        if (edited.Count == 0) return new DialogueWriteResult.Nothing();
        // a new line for a message file that can't take one: said now, not as a line dropped at the install (TXT-B5)
        foreach (var l in edited)
            if (l.Beneath == null && !l.TakeOut && store.AddProblem(l.File) is { } cant)
                return new DialogueWriteResult.Refused($"{cant} Nothing was saved: take the new line {l.Label} out (Revert line) and save again.");
        int added = 0;
        try
        {
            // a layer whose file couldn't be read is not known to be empty: nothing is put in it or saved (TXT-B1)
            layer.EnsureCanSave();
            foreach (var l in edited)
            {
                if (l.TakeOut || l.Beneath != null && l.Bytes.AsSpan().SequenceEqual(l.Beneath)) layer.Remove(store.Language, l.File, l.Label);
                else { layer.Set(store.Language, l.File, l.Label, l.Bytes, added: l.Beneath == null); if (l.Beneath == null) added++; }
            }
            layer.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return new DialogueWriteResult.Refused(ex.Message, ex);
        }
        store.CommitLayer(edited);
        _draftsPending = true; SaveDrafts();   // saved lines are no longer kept edits
        var members = edited.Select(l => l.File).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var w = new DialogueStore.Written(layer.File ?? "", null, store.RomfsPath, members, edited.Count, added) { Verb = "Saved" };
        return new DialogueWriteResult.Written(LayerTarget, "your text layer", w, false, stillWide);
    }

    /// "Take out of the text layer" as a pending edit (the Lines page's way; undoable, nothing changes in the layer
    /// until Save text): a line with text under it reads as that text again (an ordinary edit, which Save text takes
    /// out of the layer); a line only the layer has is marked (<see cref="DialogueLine.TakeOut"/>) and goes at Save
    /// text. Refused, with nothing changed, while the layer's file can't be read (TXT-B1). Null when it took.
    public string? StageUnlayer(DialogueLine line)
    {
        if (Store == null) return "No text is loaded.";
        if (!line.Layered) return $"{line.Label} is not in your text layer.";
        if (Layer is not { } layer) return "There is no text layer (the game dump is needed: Settings).";
        if (layer.Problem is { } unread) return unread;   // never taken out of a layer that couldn't be read (TXT-B1)
        try
        {
            if (line.Beneath != null) Store.SetBytes(line, line.Beneath);
            else Store.MarkTakeOut(line);
        }
        catch (ArgumentException e) { return e.Message; }
        return null;
    }

    /// Takes a saved line out of the text layer at once: it reads as the mod's (or the game's) text again, and the
    /// next install shows that. A line only the layer had goes. Null when it did; else why not. (The Lines page
    /// stages it instead, <see cref="StageUnlayer"/>.)
    public string? Unlayer(DialogueLine line)
    {
        if (Store == null) return "No text is loaded.";
        if (!line.Layered) return $"{line.Label} is not in your text layer.";
        if (Layer is not { } layer) return "There is no text layer (the game dump is needed: Settings).";
        try
        {
            layer.EnsureCanSave();   // never taken out of a layer that couldn't be read (TXT-B1)
            layer.Remove(Store.Language, line.File, line.Label);
            layer.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return ex.Message; }
        Store.Unlayer(line);
        _draftsPending = true; SaveDrafts();
        return null;
    }
}
