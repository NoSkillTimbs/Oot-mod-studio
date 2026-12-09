using OotModStudio.Mods;

namespace OotModStudio.Schedule;

/// What kind of change a pending entry is.
public enum PendingKind
{
    /// A schedule's steps (a node played, moved, removed, a whole day traded).
    Schedule,
    /// Where a character is placed (a scene file).
    Places,
    /// The lines a character says at a place (its flow, rows and lines).
    PlaceLines,
    /// A line of dialogue (the text layer).
    Text,
    /// An imported animation given a spare sequence of the character (the clip's own mod).
    AnimationBinding,
    /// Several of the above as one step (a search and replace over text and place lines).
    Several,
}

/// Where a pending entry goes when it is saved.
public enum PendingTarget
{
    /// The working mod: schedules, scene files, place lines ("Save to &lt;mod&gt;").
    WorkingMod,
    /// The studio's text layer, no mod ("Save text").
    TextLayer,
    /// The imported clip's own mod (the spare-sequence binding and the copy of the clip it plays).
    ClipMod,
}

/// One line's text before and after a change. <see cref="Before"/> null: the line was added by it; <see cref="After"/>
/// null: it took an added line away. <see cref="Language"/> and <see cref="Source"/> are the text it was made on
/// (the language, and whose text "Text from" showed): an undo onto another text is refused, never guessed.
public sealed class TextChange(string language, string? source, string file, string label, byte[]? before, byte[]? after)
{
    public string Language { get; } = language;
    public string? Source { get; } = source;
    public string File { get; } = file;
    public string Label { get; } = label;
    public byte[]? Before { get; } = before;
    public byte[]? After { get; internal set; } = after;
}

/// The port to the text the Talk list edits (the Dialogue side's store; a fake in tests). Lines are named by message
/// file and label, so an entry outlives the line objects of a text read again.
public interface ITextLines
{
    /// The language of the text loaded now; null while none is.
    string? Language { get; }
    /// Whose text is loaded ("Text from": null the game's own, a mod's folder, or "in the game").
    string? Source { get; }
    /// A line's text now; null when the text has no such line.
    byte[]? Bytes(string file, string label);
    /// The line reads differently from what was loaded or last saved (it waits for "Save text").
    bool IsEdited(string file, string label);
    /// Puts a line's text (null: takes an added line away; a line not there is added). Null when it took, else why not.
    string? Put(string file, string label, byte[]? bytes);
    /// Every edited line, by file and label.
    IReadOnlyList<(string File, string Label)> Edited { get; }
}

/// The port to a write into mods (the app's write session: installs wait for it; a fake in tests).
public interface IModWriteSession
{
    /// Why a write into a mod can't start now (another write is under way); null when it can.
    string? Refusal { get; }
    /// Runs <paramref name="write"/> inside one write session for <paramref name="mod"/> (null: every mod); the
    /// action given to it fails the session (nothing it wrote is installed meanwhile). Throws when the session could
    /// not be opened (the user chose not to write while an install ran).
    T Run<T>(ModTarget? mod, string what, Func<Action, T> write);
}

/// What came of saving the text layer.
public enum TextSaveState { Saved, Nothing, WaitsForAnswer, Refused }

/// What came of saving the text layer, in one sentence the tab shows.
public sealed record TextSaveOutcome(TextSaveState State, string Sentence);

/// The port to the text layer's save (the Talk page's: it asks about lines that run off the box itself).
public interface ITextLayerSave
{
    TextSaveOutcome Save();
}

/// An imported clip given a spare sequence of its character, waiting for Save: <see cref="Write"/> writes the
/// binding and the copy of the clip into the clip's mod (null when it did, else why not). <see cref="Undone"/> and
/// <see cref="Redone"/> follow an undo and a redo (the node made for it leaves and comes back to storage).
public sealed class PendingBinding
{
    public required string Character { get; init; }
    public required string Clip { get; init; }
    public required string Sequence { get; init; }
    public required string ModName { get; init; }
    public required string ModRoot { get; init; }
    public required Func<string?> Write { get; init; }
    public Action? Undone { get; init; }
    public Action? Redone { get; init; }
    /// Written by a Save: it is in the mod now.
    public bool Written { get; internal set; }
}

/// One change of the Schedules tab: what it is in plain words, whose it is, where Save puts it, and (inside the
/// module) how to undo and redo it. Entries are made by <see cref="PendingChanges"/> only.
public sealed class PendingEntry
{
    internal PendingEntry(int id, PendingKind kind, PendingTarget target, string? character, string description, string? key)
    {
        Id = id; Kind = kind; Target = target; Character = character; Description = description; Key = key;
    }

    /// 0 for an entry made up for a change with no undo step (an edit kept from last time).
    public int Id { get; }
    public PendingKind Kind { get; }
    public PendingTarget Target { get; }
    /// The character (actor) it is of; null when it is no one's (a scene file of several, a replace over many).
    public string? Character { get; }
    /// "Malon Adult: Play Dance at 14:00", "Text: Talk_02 changed", "Animation 'Wave' bound to spare sequence Act_Bow".
    public string Description { get; internal set; }
    /// Where to go to see it: a schedule's name, a place key ("~place:…"), a line ("file:label").
    public string? Key { get; }
    /// The mod an imported animation's binding goes into (null for every other kind: the working mod or the text layer).
    public string? IntoMod => Binding?.ModName;
    /// It has an undo step (an entry made up for an older change has none).
    public bool CanUndo => Id != 0;
    public override string ToString() => Description;

    // what it is made of
    internal List<long> Steps { get; } = [];
    internal List<string> Schedules { get; } = [];
    internal List<string> Scenes { get; } = [];
    internal List<string> Actors { get; } = [];
    internal List<TextChange> Texts { get; } = [];
    internal PendingBinding? Binding { get; init; }
    internal bool Session => Steps.Count > 0;
    /// What a write report's lines may name it by.
    internal IEnumerable<string> Mentions => Schedules.Concat(Scenes).Concat(Actors).Concat(Actors.Select(a => Scene.NpcPlaces.Character.Short(a))).Concat(Actors.Select(a => OotModStudio.Schedule.PeopleNames.Name(a)));
}

/// What an undo or a redo did: the entry, and why it could not be done (it left the history then).
public sealed record UndoOutcome(PendingEntry Entry, string? Refused)
{
    public bool Done => Refused == null;
}

/// One entry after a Save: written, or not and why (it stays pending).
public sealed record SavedEntry(PendingEntry Entry, bool Written, string? Why);

/// What a Save did, entry by entry. <paramref name="Mod"/>: the mod write's own report (null: none ran);
/// <paramref name="Text"/>: the text layer's (null: no text was pending); <paramref name="ModNotRun"/>: why the mod
/// write did not run at all.
public sealed record SaveReport(IReadOnlyList<SavedEntry> Entries, WriteReport? Mod, TextSaveOutcome? Text, string? ModNotRun)
{
    public IEnumerable<SavedEntry> Written => Entries.Where(e => e.Written);
    public IEnumerable<SavedEntry> NotWritten => Entries.Where(e => !e.Written);
    public bool Nothing => Entries.Count == 0;
    public bool AllWritten => Entries.All(e => e.Written);

    /// One line per entry: "✔ …" written, "✖ … — why" not.
    public List<string> Lines() => Entries.Select(e => e.Written ? "✔ " + e.Entry.Description : $"✖ {e.Entry.Description} — {e.Why}").ToList();
}

/// The Schedules tab's pending changes (D3): every unsaved change as an entry — the session's schedule, place and
/// place-line edits, the Talk list's text edits, an imported animation's spare-sequence binding — with one undo and
/// redo history over all of them, and one Save that writes them in a fixed order: the bindings, then the session's
/// files (place talk, scenes, schedules), inside one mod write session; then the text layer, whether or not the mod
/// write could run (E3). A failure says which entries were written and which were not; those stay pending.
///
/// The module does no file or window work of its own: the mod write, the text layer's save and the text itself are
/// ports (<see cref="IModWriteSession"/>, <see cref="ITextLayerSave"/>, <see cref="ITextLines"/>), so it is tested
/// with fakes. The session's own edits are recorded as the session announces them (its history stays the undo of the
/// files; this list is the order across kinds), so an edit made anywhere in the tab is an entry.
public sealed class PendingChanges
{
    readonly ScheduleSession _session;
    readonly List<PendingEntry> _undo = [], _redo = [];
    int _nextId = 1;
    bool _driving;
    PendingEntry? _openText, _collecting;

    internal PendingChanges(ScheduleSession session) => _session = session;

    /// The text the Talk list edits (set by the tab once its text side exists; null: no text edits are recorded).
    public ITextLines? Text { get; set; }

    /// The entries or the history changed (an edit, an undo, a redo, a save).
    public event Action? Changed;

    /// The place-line typing run the session is amending ("type:key#index"; null: none).
    internal string? Typing { get; set; }

    /// Test seam: the session's write of its files (schedules, scenes, place talk) into the mod; null: the session's
    /// own <see cref="ScheduleSession.Write"/>. Tests give one that needs no game dump.
    internal Func<ModTarget, WriteReport>? WriteFiles { get; set; }

    // ------------------------------------------------------------------ reading

    /// The undo history, oldest first.
    public IReadOnlyList<PendingEntry> History { get { Prune(); return _undo.ToList(); } }
    public PendingEntry? NextUndo { get { Prune(); return _undo.LastOrDefault(); } }
    public PendingEntry? NextRedo { get { Prune(); return _redo.LastOrDefault(); } }
    public bool CanUndo => NextUndo != null;
    public bool CanRedo => NextRedo != null;

    /// Imported animations' bindings waiting for Save (the session counts them as unsaved, so closing asks).
    public int WaitingBindings => _undo.Count(e => e.Binding is { Written: false });

    /// Every unsaved change, in the order made: the history's entries that still wait, then a made-up entry for each
    /// unsaved change no entry covers (edits kept from last time, edits made before this list existed).
    public IReadOnlyList<PendingEntry> Entries
    {
        get
        {
            Prune();
            var res = _undo.Where(IsPending).ToList();
            var schedules = res.SelectMany(e => e.Schedules).ToHashSet(StringComparer.Ordinal);
            var scenes = res.SelectMany(e => e.Scenes).ToHashSet(StringComparer.Ordinal);
            var actors = res.Where(e => e.Kind is PendingKind.PlaceLines or PendingKind.Several).SelectMany(e => e.Actors).ToHashSet(StringComparer.Ordinal);
            var lines = res.SelectMany(e => e.Texts).Select(t => (t.File, t.Label)).ToHashSet();
            foreach (var s in _session.Dirty.Where(s => !schedules.Contains(s.Name)))
                res.Add(Made(PendingKind.Schedule, PendingTarget.WorkingMod, s.Character, $"{PeopleNames.Of(s)}: schedule edited", s.Name, e => e.Schedules.Add(s.Name)));
            foreach (var sc in _session.DirtyScenes.Where(sc => !scenes.Contains(sc)))
                res.Add(Made(PendingKind.Places, PendingTarget.WorkingMod, null, $"Where characters are placed in {Scene.Banc.Plain(sc)} changed", sc, e => e.Scenes.Add(sc)));
            foreach (var a in _session.DirtyTalks.Where(a => !actors.Contains(a)))
                res.Add(Made(PendingKind.PlaceLines, PendingTarget.WorkingMod, a, $"{Short(a)}: lines at a place changed", a, e => e.Actors.Add(a)));
            if (Text is { } text)
                foreach (var (file, label) in text.Edited.Where(l => !lines.Contains(l)))
                    res.Add(Made(PendingKind.Text, PendingTarget.TextLayer, CharacterOfFile(file), $"Text: {label} changed (kept from before)", file + ":" + label,
                        e => e.Texts.Add(new TextChange(text.Language ?? "", text.Source, file, label, null, text.Bytes(file, label)))));
            return res;
        }
    }

    public int Count => Entries.Count;
    /// Pending entries Save writes into a mod (the working mod, or an imported clip's).
    public int ModCount => Entries.Count(e => e.Target != PendingTarget.TextLayer);
    /// Pending entries Save puts into the text layer.
    public int TextCount => Entries.Count(e => e.Target == PendingTarget.TextLayer);

    /// The pending entries of one character.
    public IReadOnlyList<PendingEntry> Of(string character) => Entries.Where(e => e.Character == character).ToList();

    static PendingEntry Made(PendingKind kind, PendingTarget target, string? who, string text, string? key, Action<PendingEntry> fill)
    {
        var e = new PendingEntry(0, kind, target, who, text, key);
        fill(e);
        return e;
    }

    /// The character a message file is of ("EventFlowMsg/Npc_X.msbt" → "Npc_X"); null for other files.
    public static string? CharacterOfFile(string file)
    {
        const string folder = "EventFlowMsg/";
        if (!file.StartsWith(folder, StringComparison.Ordinal)) return null;
        string c = file[folder.Length..];
        return c.EndsWith(".msbt", StringComparison.Ordinal) ? c[..^5] : c;
    }

    static string Short(string actor) => OotModStudio.Schedule.PeopleNames.Name(actor);

    /// Whether an entry still waits for Save: what it changed is still unsaved.
    bool IsPending(PendingEntry e)
    {
        if (e.Binding is { } b) return !b.Written;
        bool files = e.Schedules.Any(n => _session.Find(n) is { } s && _session.IsDirty(s)) || e.Scenes.Any(sc => _session.DirtyScenes.Contains(sc))
                     || (e.Kind is PendingKind.PlaceLines or PendingKind.Several && e.Actors.Any(a => _session.DirtyTalks.Contains(a)));
        return files || e.Texts.Any(TextPending);
    }

    bool TextPending(TextChange t) => Text is { } text && text.Language == t.Language && Equals(text.Source, t.Source) && text.IsEdited(t.File, t.Label);

    /// Drops the session's entries whose steps left its history (the schedule or scene was read again): an entry
    /// always undoes what it says.
    void Prune()
    {
        _undo.RemoveAll(e => e.Session && !e.Steps.All(_session.HasStep));
        _redo.RemoveAll(e => e.Session && !e.Steps.All(_session.HasStep));
    }

    // ------------------------------------------------------------------ recording

    /// The session recorded, undid or redid a step (see <see cref="ScheduleSession"/>'s announcements). An edit is a
    /// new entry, or amends the entry of its typing run; an undo or redo made on the session directly moves its entry.
    internal void SessionStep(ChangeReason why, HistoryChange h, PendingKind kind, IReadOnlyList<string> scenes)
    {
        if (why == ChangeReason.Edit)
        {
            if (_collecting is { } into)
            {
                if (!into.Steps.Contains(h.Id)) into.Steps.Add(h.Id);
                Touch(into, h, scenes);
                return;
            }
            if (_undo.LastOrDefault(e => e.Steps.Contains(h.Id)) is { } same) { Touch(same, h, scenes); Changed?.Invoke(); return; }
            SealText();
            _redo.Clear();
            var who = h.Schedules.FirstOrDefault()?.Character;
            string text = who != null && !h.Label.StartsWith(Short(who), StringComparison.Ordinal) ? $"{Short(who)}: {h.Label}" : h.Label;
            var e = new PendingEntry(_nextId++, kind, PendingTarget.WorkingMod, who, text, h.Schedules.FirstOrDefault()?.Name);
            e.Steps.Add(h.Id);
            Touch(e, h, scenes);
            _undo.Add(e);
            Changed?.Invoke();
            return;
        }
        Typing = null;
        if (_driving) return;
        // an undo or redo asked of the session itself: its entry moves with it
        var (from, to) = why == ChangeReason.Undo ? (_undo, _redo) : why == ChangeReason.Redo ? (_redo, _undo) : (null, null);
        if (from == null || from.FindLastIndex(e => e.Steps.Contains(h.Id)) is not (>= 0 and var at)) return;
        var moved = from[at];
        from.RemoveAt(at);
        to!.Add(moved);
        Changed?.Invoke();
    }

    static void Touch(PendingEntry e, HistoryChange h, IReadOnlyList<string> scenes)
    {
        foreach (var s in h.Schedules) { if (!e.Schedules.Contains(s.Name)) e.Schedules.Add(s.Name); if (!e.Actors.Contains(s.Character)) e.Actors.Add(s.Character); }
        foreach (var sc in scenes) if (!e.Scenes.Contains(sc)) e.Scenes.Add(sc);
    }

    /// Ends the typing runs: the next keystroke of a line (text or place) starts an entry of its own. Called when the
    /// line shown changes.
    public void Seal()
    {
        SealText();
        Typing = null;
        _session.SealHistory();
    }

    void SealText() => _openText = null;

    /// Something new after undos: the redo list goes, here and in the session's history.
    void NewBranch()
    {
        _redo.Clear();
        _session.ClearRedo();
    }

    /// A text edit made in the Talk list: one entry per line and typing run (the run's keystrokes update it).
    /// <paramref name="before"/> null: the line was added; <paramref name="after"/> null: an added line went.
    /// <paramref name="description"/>: the words for it (default "Text: Talk_02 changed").
    public PendingEntry? RecordText(string file, string label, byte[]? before, byte[]? after, bool coalesce = true, string? description = null)
    {
        if (Text is not { Language: { } lang } text) return null;
        Typing = null;
        _session.SealHistory();
        if (coalesce && _openText is { } open && _undo.LastOrDefault() == open && open.Texts is [var only] && only.File == file && only.Label == label && only.Language == lang)
        {
            only.After = after;
            Changed?.Invoke();
            return open;
        }
        SealText();
        NewBranch();
        var e = new PendingEntry(_nextId++, PendingKind.Text, PendingTarget.TextLayer, CharacterOfFile(file),
            description ?? (before == null ? $"Text: {label} added" : after == null ? $"Text: {label} taken away" : $"Text: {label} changed"), file + ":" + label);
        e.Texts.Add(new TextChange(lang, text.Source, file, label, before, after));
        _undo.Add(e);
        if (coalesce) _openText = e;
        Changed?.Invoke();
        return e;
    }

    /// Several changes as ONE entry (one undo step): text lines, put now through <see cref="Text"/>, and edits of the
    /// session (<paramref name="sessionEdits"/>: each returns why it was refused, or null), recorded under it. Nothing
    /// is written until Save. All or nothing: when a part is refused, what was done of it is taken back.
    public PendingEntry? ApplySeveral(string description, IReadOnlyList<TextChange> texts, IReadOnlyList<Func<string?>> sessionEdits, out string? refused)
    {
        refused = null;
        Seal();
        var e = new PendingEntry(_nextId++, texts.Count > 0 && sessionEdits.Count == 0 ? PendingKind.Text : texts.Count == 0 && sessionEdits.Count > 0 ? PendingKind.PlaceLines : PendingKind.Several,
            sessionEdits.Count > 0 ? PendingTarget.WorkingMod : PendingTarget.TextLayer, null, description, null);
        var put = new List<TextChange>();
        foreach (var t in texts)
        {
            if (Text == null) { refused = "No text is loaded."; break; }
            if (Text.Language != t.Language || !Equals(Text.Source, t.Source)) { refused = $"{t.Label} was found in another text than the one shown now."; break; }
            if (Text.Put(t.File, t.Label, t.After) is { } why) { refused = $"{t.Label}: {why}"; break; }
            put.Add(t);
        }
        if (refused == null && sessionEdits.Count > 0)
        {
            _collecting = e;
            try
            {
                foreach (var edit in sessionEdits)
                    if (edit() is { } why) { refused = why; break; }
            }
            finally { _collecting = null; }
        }
        if (refused != null)
        {
            // all or nothing
            _driving = true;
            try { for (int i = e.Steps.Count - 1; i >= 0; i--) if (_session.NextUndoId == e.Steps[i]) _session.Undo(); }
            finally { _driving = false; }
            foreach (var t in Enumerable.Reverse(put)) Text?.Put(t.File, t.Label, t.Before);
            _session.ClearRedo();
            Changed?.Invoke();
            return null;
        }
        if (put.Count + e.Steps.Count == 0) { refused = "Nothing to change."; return null; }
        e.Texts.AddRange(put);
        NewBranch();
        _undo.Add(e);
        Changed?.Invoke();
        return e;
    }

    /// An imported animation's spare-sequence binding, pending until Save (nothing is written now).
    public PendingEntry AddBinding(PendingBinding b)
    {
        Seal();
        NewBranch();
        var e = new PendingEntry(_nextId++, PendingKind.AnimationBinding, PendingTarget.ClipMod, b.Character,
            $"Animation '{b.Clip}' bound to spare sequence {b.Sequence}", b.Character) { Binding = b };
        e.Actors.Add(b.Character);
        _undo.Add(e);
        Changed?.Invoke();
        _session.AnnouncePending(e.Description);
        return e;
    }

    /// The spare sequences planned for a character's bindings that wait for Save (a next binding must not take one).
    public IReadOnlyList<string> PlannedSequences(string character) =>
        _undo.Where(e => e.Binding is { Written: false } b && b.Character == character).Select(e => e.Binding!.Sequence).ToList();

    // ------------------------------------------------------------------ undo and redo

    /// Undoes the last entry, whatever its kind. Null when there is nothing to undo. An entry that can't be undone any
    /// more (its text is not the one shown, its binding was written) leaves the history, and the outcome says why.
    public UndoOutcome? Undo() => Step(undo: true);
    public UndoOutcome? Redo() => Step(undo: false);

    UndoOutcome? Step(bool undo)
    {
        Seal();
        Prune();
        var (from, to) = undo ? (_undo, _redo) : (_redo, _undo);
        if (from.Count == 0) return null;
        var e = from[^1];
        from.RemoveAt(from.Count - 1);
        string? why = null;
        if (e.Binding is { } b)
        {
            if (b.Written) why = $"'{b.Clip}' is written into \"{b.ModName}\" already: Clear imports… takes it back.";
            else if (undo) b.Undone?.Invoke(); else b.Redone?.Invoke();
        }
        else
        {
            // the session's steps are on top of its history in this order (it records them as they come)
            var steps = undo ? Enumerable.Reverse(e.Steps).ToList() : e.Steps.ToList();
            if (steps.Count > 0 && (undo ? _session.NextUndoId : _session.NextRedoId) != steps[0]) why = "it can't be undone any more (what it changed was read again).";
            if (why == null && e.Texts.Count > 0) why = CheckTexts(e);
            if (why == null)
            {
                to.Add(e);   // listeners of the session's announcement read the history as it is after this
                _driving = true;
                try
                {
                    foreach (var id in steps)
                    {
                        if ((undo ? _session.NextUndoId : _session.NextRedoId) != id) break;
                        if (undo) _session.Undo(); else _session.Redo();
                    }
                }
                finally { _driving = false; }
                var texts = undo ? Enumerable.Reverse(e.Texts) : e.Texts;
                foreach (var t in texts) Text?.Put(t.File, t.Label, undo ? t.Before : t.After);
                Changed?.Invoke();
                return new UndoOutcome(e, null);
            }
        }
        if (why == null) to.Add(e);
        Changed?.Invoke();
        if (e.Binding != null && why == null) _session.AnnouncePending(e.Description);
        return new UndoOutcome(e, why);
    }

    // ------------------------------------------------------------------ undo of one chosen entry (P20)

    /// Why an entry can't be undone on its own now, in plain words: a later change still in the undo list needs it
    /// (null: it can). "Needs" by kind: a later change of the same schedule (a step of one schedule is undone by putting
    /// the whole schedule back as it was), of the same scene file (where characters are placed), of the same
    /// character's lines at a place, or of the same line of text; for an imported animation's binding, a later schedule
    /// change of the same character (it may play the node the binding made). The newest entry never has a blocker.
    public string? Blocker(PendingEntry e)
    {
        Prune();
        int at = _undo.IndexOf(e);
        if (at < 0) return "it is not in the undo list any more.";
        foreach (var later in _undo.Skip(at + 1))
        {
            string? why = Needs(later, e);
            if (why != null) return $"the later change \"{later.Description}\" {why}. Undo that one first.";
        }
        return null;
    }

    static string? Needs(PendingEntry later, PendingEntry e)
    {
        if (later.Schedules.Intersect(e.Schedules, StringComparer.Ordinal).FirstOrDefault() is { } s)
            return $"changed the same schedule ({PeopleNames.Name(later.Actors.FirstOrDefault() ?? e.Character ?? s)}'s) after it";
        if (later.Scenes.Intersect(e.Scenes, StringComparer.Ordinal).FirstOrDefault() is { } sc)
            return $"changed who is placed in {Scene.Banc.Plain(sc)} after it";
        if (later.Kind is PendingKind.PlaceLines or PendingKind.Several && e.Kind is PendingKind.PlaceLines or PendingKind.Several
            && later.Actors.Intersect(e.Actors, StringComparer.Ordinal).FirstOrDefault() is { } a)
            return $"changed {PeopleNames.Name(a)}'s lines at a place after it";
        if (later.Texts.Select(t => (t.File, t.Label)).Intersect(e.Texts.Select(t => (t.File, t.Label))).FirstOrDefault() is { File: not null } line)
            return $"changed the line {line.Label} after it";
        if (e.Binding is { } b && later.Kind == PendingKind.Schedule && later.Actors.Contains(b.Character))
            return $"changed {PeopleNames.Name(b.Character)}'s day after the animation was bound (it may play its node)";
        return null;
    }

    /// Undoes one chosen entry, also an older one (P20). The newest is an ordinary undo. An older one is undone alone
    /// when nothing later needs it (<see cref="Blocker"/>); otherwise it is refused with the reason and stays where it
    /// is (unlike an undo that fails, it does not leave the list). Null when the entry has no undo step.
    public UndoOutcome? UndoEntry(PendingEntry e)
    {
        Seal();
        Prune();
        if (!e.CanUndo) return new UndoOutcome(e, "it has no undo step (it was kept from before this list); Save writes it or reading the files again drops it.");
        int at = _undo.IndexOf(e);
        if (at < 0) return new UndoOutcome(e, "it is not in the undo list any more.");
        if (at == _undo.Count - 1) return Undo();
        if (Blocker(e) is { } why) return new UndoOutcome(e, why);
        if (e.Texts.Count > 0 && CheckTexts(e) is { } textWhy) return new UndoOutcome(e, textWhy);
        if (e.Binding is { Written: true } bw) return new UndoOutcome(e, $"'{bw.Clip}' is written into \"{bw.ModName}\" already: Clear imports… takes it back.");
        if (e.Steps.Any(id => !_session.HasStep(id))) return new UndoOutcome(e, "it can't be undone any more (what it changed was read again).");
        _undo.RemoveAt(at);
        _redo.Add(e);
        _driving = true;
        try { foreach (var id in Enumerable.Reverse(e.Steps)) _session.UndoStep(id); }
        finally { _driving = false; }
        foreach (var t in Enumerable.Reverse(e.Texts)) Text?.Put(t.File, t.Label, t.Before);
        e.Binding?.Undone?.Invoke();
        Changed?.Invoke();
        if (e.Binding != null) _session.AnnouncePending(e.Description);
        return new UndoOutcome(e, null);
    }

    /// Where Save puts an entry, as the Save button says it: "Save to &lt;mod&gt;" (the working mod's name, or the
    /// imported clip's mod), "Save text" (the text layer).
    public static string SavedBy(PendingEntry e, string? workingMod) => e.Target switch
    {
        PendingTarget.TextLayer => "Save text",
        PendingTarget.ClipMod => $"Save to {e.IntoMod ?? "the clip's mod"}",
        _ => workingMod != null ? $"Save to {workingMod}" : "Save to the mod you choose",
    };

    /// The kind of an entry in one word, for the list of changes.
    public static string KindWord(PendingKind k) => k switch
    {
        PendingKind.Schedule => "Day",
        PendingKind.Places => "Place",
        PendingKind.PlaceLines => "Lines at a place",
        PendingKind.Text => "Text",
        PendingKind.AnimationBinding => "Animation",
        _ => "Several",
    };

    string? CheckTexts(PendingEntry e)
    {
        if (Text is not { } text) return "no text is loaded on the Lines page.";
        var t = e.Texts[0];
        if (text.Language != t.Language) return $"it was made on the {t.Language} text (the Lines page shows {text.Language}).";
        if (!Equals(text.Source, t.Source)) return "it was made on another text than \"Text from\" shows now.";
        return null;
    }

    // ------------------------------------------------------------------ saving

    /// Saves every pending entry: the imported animations' bindings, then the session's files into
    /// <paramref name="mod"/> (place talk, scenes, schedules), inside one write session; then the text layer — also
    /// when the mod write could not run. <paramref name="mayWriteMod"/>: asked before the mod write (the warnings
    /// question; false: it does not run). Entries that were not written stay pending, and the report says why.
    public SaveReport Save(ModTarget? mod, IModWriteSession? modWrite, ITextLayerSave? text, Func<bool>? mayWriteMod = null)
    {
        Seal();
        var pending = Entries;
        if (pending.Count == 0) return new SaveReport([], null, null, null);
        var forMod = pending.Where(e => e.Target != PendingTarget.TextLayer).ToList();
        var bindings = forMod.Where(e => e.Binding != null).ToList();
        bool sessionWork = _session.UnsavedCount - WaitingBindings > 0;
        var bindingWhy = new Dictionary<PendingEntry, string>();
        WriteReport? report = null;
        string? notRun = null;
        if (forMod.Count > 0)
        {
            if (modWrite == null) notRun = "nothing can write into a mod here.";
            else if (sessionWork && mod == null) notRun = "no mod is chosen for the schedule edits (choose one, or pick one with ▾).";
            else if (mayWriteMod?.Invoke() == false) notRun = "you chose not to write them; they are still unsaved.";
            else if (modWrite.Refusal is { } busy) notRun = busy;
            if (notRun == null)
            {
                var roots = bindings.Select(b => Path.GetFullPath(b.Binding!.ModRoot)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                ModTarget? into = sessionWork
                    ? (roots.All(r => Workspace.PathsEqual.Same(r, mod!.Root)) ? mod : null)
                    : roots.Count == 1 ? new ModTarget(bindings[0].Binding!.ModName, roots[0]) : null;
                try
                {
                    report = modWrite!.Run(into, "the Schedules tab's edits", fail =>
                    {
                        foreach (var b in bindings)
                        {
                            string? why;
                            try { why = b.Binding!.Write(); }
                            catch (Exception ex) { why = ex.Message; }
                            if (why == null) b.Binding!.Written = true;
                            else { bindingWhy[b] = why; fail(); }
                        }
                        if (!sessionWork) return null;
                        var r = (WriteFiles ?? _session.Write)(mod!);
                        if (r.Files.Any(f => !f.Ok)) fail();
                        return r;
                    });
                }
                catch (Exception ex) { notRun = ex.Message; }
            }
        }
        // the text layer is no mod write: it is saved whatever came of the mod write (E3)
        TextSaveOutcome? saved = null;
        if (pending.Any(e => e.Texts.Count > 0 && e.Target == PendingTarget.TextLayer || e.Kind == PendingKind.Several && e.Texts.Count > 0))
            saved = text?.Save() ?? new TextSaveOutcome(TextSaveState.Refused, "There is no text layer to save into here.");
        var lines = report?.Lines() ?? [];
        var res = pending.Select(e =>
        {
            if (!IsPending(e)) return new SavedEntry(e, true, null);
            string why = e.Binding != null ? bindingWhy.GetValueOrDefault(e) ?? notRun ?? "it was not written."
                : e.Target == PendingTarget.TextLayer ? saved?.Sentence ?? "the text layer was not saved."
                : notRun ?? lines.FirstOrDefault(l => l.Contains(" was not written", StringComparison.Ordinal) && e.Mentions.Any(m => l.Contains(m, StringComparison.Ordinal)))
                  ?? (e.Texts.Any(TextPending) ? saved?.Sentence : null) ?? "it was not written (see the lines above).";
            return new SavedEntry(e, false, why);
        }).ToList();
        Changed?.Invoke();
        if (bindings.Any(b => b.Binding!.Written)) _session.AnnouncePending("Saved");
        return new SaveReport(res, report, saved, notRun);
    }
}
