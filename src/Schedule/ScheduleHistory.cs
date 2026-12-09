namespace OotModStudio.Schedule;

/// A document an edit can change next to the schedules: one staged copy of a scene file. The object is the copy:
/// a scene dropped and read again through another mod is another document, and history recorded on the first never
/// lands on the second.
public interface IHistoryDocument
{
    /// What to call it in messages ("Market/Market_Child_Static").
    string Name { get; }
    /// The parsed document as it is now. Undo and redo replace it with their own copy.
    Dictionary<string, object?> Doc { get; set; }
}

/// What one undo step changed, or what an undo or redo put back.
/// <paramref name="Id"/>: the step's own number (it keeps it through undo, redo and coalescing), which the tab's one
/// list of pending changes (<see cref="PendingChanges"/>) knows the step by.
public sealed record HistoryChange(string Label, IReadOnlyList<CharacterSchedule> Schedules, IReadOnlyList<IHistoryDocument> Documents, long Id = 0);

/// Undo and redo for schedule edits and the scene edits made with them. Each step holds, for every schedule it
/// touched, its tables before the edit, and for every document (a staged scene copy) it changed, the document
/// before and after. A step is one unit: undo puts all of it back, and when any part of it no longer refers to
/// what is shown (a schedule read again, a scene copy dropped) the whole step leaves the lists (<see cref="Forget(CharacterSchedule)"/>,
/// <see cref="Forget(IHistoryDocument)"/>): half an edit can't be undone, and a step with nothing left to put back
/// is never offered.
public sealed class ScheduleHistory
{
    sealed record State(CharacterSchedule S, object? Default, object? Conditional);
    /// A document's state before and after the edit (deep copies, never the live document).
    sealed record DocChange(IHistoryDocument D, Dictionary<string, object?> Before, Dictionary<string, object?> After);
    /// <paramref name="Unsaved"/>: the schedules this edit changed that were not written since.
    /// <paramref name="Coalesce"/>: typing runs into one step: a next edit with the same key amends this step
    /// instead of adding one (see <see cref="Do(string, IReadOnlyList{CharacterSchedule}, IReadOnlyList{IHistoryDocument}, Func{EditResult}, out HistoryChange?, string?)"/>).
    sealed record Step(string Label, List<State> States, IReadOnlyList<DocChange> Docs, IReadOnlyList<string> Warnings, HashSet<CharacterSchedule> Unsaved, long Id, string? Coalesce = null)
    {
        public HistoryChange Change => new(Label, States.Select(s => s.S).ToList(), Docs.Select(d => d.D).ToList(), Id);
    }

    long _nextId = 1;
    /// Whether a step with that number is still in the undo or redo list (it leaves both when what it was made on
    /// is forgotten).
    public bool Has(long id) => _undo.Any(s => s.Id == id) || _redo.Any(s => s.Id == id);
    /// The number of the step the next undo puts back (0: none).
    public long NextUndoId => _undo.Count > 0 ? _undo.Peek().Id : 0;
    public long NextRedoId => _redo.Count > 0 ? _redo.Peek().Id : 0;
    /// Drops the redo list: an edit made elsewhere in the tab (a text edit, an imported animation) came after the undos.
    public void ClearRedo() => _redo.Clear();
    /// Ends a typing run: the next edit with the same coalescing key is a step of its own.
    public void Seal() { if (_undo.Count > 0 && _undo.Peek().Coalesce != null) _undo.Push(_undo.Pop() with { Coalesce = null }); }

    readonly Stack<Step> _undo = new(), _redo = new();
    readonly Dictionary<CharacterSchedule, string> _baseline = [];

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Count > 0 ? _undo.Peek().Label : null;
    public string? RedoLabel => _redo.Count > 0 ? _redo.Peek().Label : null;
    /// What the next undo would put back (null: nothing to undo), without undoing it.
    public HistoryChange? NextUndo => _undo.Count > 0 ? _undo.Peek().Change : null;

    static State Capture(CharacterSchedule s) => new(s, ScheduleEditor.DeepCopy(s.Merged.GetValueOrDefault("DefaultSchedule")), ScheduleEditor.DeepCopy(s.Merged.GetValueOrDefault("ConditionalSchedule")));

    static void Restore(State st)
    {
        Put(st.S.Merged, "DefaultSchedule", ScheduleEditor.DeepCopy(st.Default));
        Put(st.S.Merged, "ConditionalSchedule", ScheduleEditor.DeepCopy(st.Conditional));
        ScheduleReader.Fill(st.S);
    }

    static void Put(Dictionary<string, object?> d, string key, object? v) { if (v == null) d.Remove(key); else d[key] = v; }

    static string Compute(CharacterSchedule s) => BymlDoc.Signature(s.Merged.GetValueOrDefault("DefaultSchedule")) + "|" + BymlDoc.Signature(s.Merged.GetValueOrDefault("ConditionalSchedule"));

    /// A schedule's signature is worked out once per change (the dirty check runs on every repaint of the lists).
    readonly Dictionary<CharacterSchedule, string> _now = [];
    string Signature(CharacterSchedule s) => _now.TryGetValue(s, out var sig) ? sig : _now[s] = Compute(s);
    void Changed(IEnumerable<CharacterSchedule> schedules) { foreach (var s in schedules) _now.Remove(s); }

    /// Runs an edit on the given schedules. A failed edit leaves them as they were and is not recorded.
    public EditResult Do(string label, IReadOnlyList<CharacterSchedule> affected, Func<EditResult> edit) => Do(label, affected, [], edit, out _);

    /// Runs an edit of schedules and documents (staged scene copies) as one step. The documents it may change are
    /// named up front; only those it did change are recorded, each with its state before and after. A failed edit
    /// (refused, or one that throws) leaves the schedules and the documents as they were and is not recorded; the
    /// exception is passed on. <paramref name="done"/>: what the recorded step changed (null when nothing was recorded).
    /// <paramref name="coalesce"/>: a typing run's key. When the last step has the same key (and nothing was undone
    /// since), this edit amends it: the step keeps its state from before the run and takes the documents as they are
    /// now, so one undo takes the whole run back.
    public EditResult Do(string label, IReadOnlyList<CharacterSchedule> affected, IReadOnlyList<IHistoryDocument> documents, Func<EditResult> edit, out HistoryChange? done, string? coalesce = null)
    {
        done = null;
        var before = affected.Distinct().Select(Capture).ToList();
        foreach (var s in affected) _baseline.TryAdd(s, Signature(s));
        var was = affected.Distinct().ToDictionary(s => s, Signature);
        var docs = documents.Distinct().Select(d => (D: d, Before: ScheduleEditor.Copy(d.Doc), Signature: BymlDoc.Signature(d.Doc))).ToList();
        // a refused edit normally changed nothing: then the tables are left alone, so nothing that points at their
        // steps (a selection, a drag) goes stale. Only a half-done edit is rolled back.
        void RollBack()
        {
            foreach (var st in before) { _now.Remove(st.S); if (Compute(st.S) != was[st.S]) Restore(st); }
            foreach (var d in docs) if (BymlDoc.Signature(d.D.Doc) != d.Signature) d.D.Doc = ScheduleEditor.Copy(d.Before);
        }
        EditResult r;
        try { r = edit(); }
        catch { RollBack(); throw; }
        if (!r.Ok) { RollBack(); return r; }
        Changed(affected);
        var changed = docs.Where(d => BymlDoc.Signature(d.D.Doc) != d.Signature).Select(d => new DocChange(d.D, d.Before, ScheduleEditor.Copy(d.D.Doc))).ToList();
        if (coalesce != null && _redo.Count == 0 && _undo.Count > 0 && _undo.Peek().Coalesce == coalesce)
        {
            var top = _undo.Pop();
            var docsNow = top.Docs.ToList();
            foreach (var c in changed)
            {
                int at = docsNow.FindIndex(x => x.D == c.D);
                if (at >= 0) docsNow[at] = docsNow[at] with { After = c.After }; else docsNow.Add(c);
            }
            var states = top.States.Concat(before.Where(b => top.States.All(s => s.S != b.S))).ToList();
            var amended = top with { States = states, Docs = docsNow, Warnings = top.Warnings.Concat(r.Warnings).Distinct().ToList(), Unsaved = top.Unsaved.Concat(affected).ToHashSet() };
            _undo.Push(amended);
            done = amended.Change;
            return r;
        }
        var step = new Step(label, before, changed, r.Warnings.ToList(), affected.ToHashSet(), _nextId++, coalesce);
        _undo.Push(step);
        _redo.Clear();
        done = step.Change;
        return r;
    }

    /// What was undone, with the schedules and documents it put back; null when there is nothing to undo.
    public HistoryChange? Undo() => Swap(_undo, _redo, undo: true);
    public HistoryChange? Redo() => Swap(_redo, _undo, undo: false);

    /// Undoes one step that is not the newest (P20: an older change undone alone). The caller has checked that no
    /// later step changed what this one did (<see cref="PendingChanges.Blocker"/>): its schedules and documents are put
    /// back as they were before it, and it goes on top of the redo list. Null when no such step is in the undo list.
    public HistoryChange? UndoStep(long id)
    {
        if (_undo.Count > 0 && _undo.Peek().Id == id) return Undo();
        var list = _undo.Reverse().ToList();   // oldest first
        int at = list.FindIndex(x => x.Id == id);
        if (at < 0) return null;
        var step = list[at];
        list.RemoveAt(at);
        _undo.Clear();
        foreach (var x in list) _undo.Push(x);
        return Apply(step, _redo, undo: true);
    }

    HistoryChange? Swap(Stack<Step> from, Stack<Step> to, bool undo)
    {
        if (from.Count == 0) return null;
        return Apply(from.Pop(), to, undo);
    }

    HistoryChange Apply(Step step, Stack<Step> to, bool undo)
    {
        Changed(step.States.Select(st => st.S));
        to.Push(step with { States = step.States.Select(st => Capture(st.S)).ToList(), Coalesce = null });
        foreach (var st in step.States) Restore(st);
        foreach (var d in step.Docs) d.D.Doc = ScheduleEditor.Copy(undo ? d.Before : d.After);
        return step.Change;
    }

    /// Schedules that differ from what was last read or written.
    public List<CharacterSchedule> Dirty => _baseline.Where(kv => Signature(kv.Key) != kv.Value).Select(kv => kv.Key).ToList();
    public bool IsDirty(CharacterSchedule s) => _baseline.TryGetValue(s, out var sig) && Signature(s) != sig;

    /// After a schedule is written: it is the saved state now, and the warnings of the edits so far were accepted.
    public void MarkSaved(CharacterSchedule s)
    {
        _now.Remove(s);
        _baseline[s] = Signature(s);
        foreach (var step in _undo.Concat(_redo)) step.Unsaved.Remove(s);
    }

    /// The warnings of the edits made to a schedule since it was last read or written (undone edits don't count).
    public IReadOnlyList<string> Warnings(CharacterSchedule s) => _undo.Reverse().Where(x => x.Unsaved.Contains(s)).SelectMany(x => x.Warnings).Distinct().ToList();

    /// Forgets a schedule: it was read again and no longer is what the recorded edits were made on. Every edit
    /// that touched it leaves the undo list (an edit of two schedules goes whole: half of it can't be undone).
    public void Forget(CharacterSchedule s)
    {
        _baseline.Remove(s); _now.Remove(s);
        Prune(x => x.States.Any(y => y.S == s));
    }

    /// Forgets a document: the staged copy was dropped (another mod's copy will be read when it is next edited).
    /// Every step that changed it leaves the lists, whole, so no undo or redo says it did something it can't.
    public void Forget(IHistoryDocument d) => Prune(x => x.Docs.Any(y => y.D == d));

    /// How many steps are recorded (tests).
    internal (int Undo, int Redo) Count => (_undo.Count, _redo.Count);

    void Prune(Func<Step, bool> drop)
    {
        foreach (var st in new[] { _undo, _redo })
        {
            var keep = st.Reverse().Where(x => !drop(x)).ToList();
            st.Clear();
            foreach (var x in keep) st.Push(x);
        }
    }
}
