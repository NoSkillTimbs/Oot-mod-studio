using OotModStudio.Mods;
using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// Where characters are: edits of the scene files (Banc) next to the schedule edits, with the same undo, the same
/// "unsaved until Write" and the same write into a mod. See <see cref="NpcPlaces"/> for how the game decides where a
/// character is.
///
/// Placements are named by value (<see cref="PlacementKey"/>: scene, instance, actor) and looked up by the session in
/// its own copy of the scene when an edit runs: a placement that is gone, or that holds another actor now, is
/// refused with the reason, never edited on a guess.
public sealed partial class ScheduleSession
{
    /// A scene file read for an edit: the bytes it was read as (to tell whether it changed, and to check the target
    /// mod's copy on writing) and the document the edits change. The object is the copy: undo history is recorded
    /// on it (<see cref="IHistoryDocument"/>), so a copy read again through another mod never gets the first one's.
    sealed class StagedScene(string scene, Banc.SceneFile read) : IHistoryDocument
    {
        public string Scene { get; } = scene;
        public string Name => Scene;
        public string RomfsPath { get; } = read.RomfsPath;
        public ushort Version { get; } = read.Version;
        public byte[] Base { get; set; } = read.Plain;
        public string BaseSignature { get; set; } = BymlDoc.Signature(read.Doc);
        public string? ReadFromMod { get; set; } = read.ReadFromMod;
        public Dictionary<string, object?> Doc { get; set; } = read.Doc;
        public bool Dirty => BymlDoc.Signature(Doc) != BaseSignature;
    }

    readonly Dictionary<string, StagedScene> _scenes = new(StringComparer.Ordinal);
    List<string>? _dirtyScenes;

    /// The scene a placement edit works on: the staged copy, else read now through the mod chosen for edits.
    StagedScene Stage(string scene)
    {
        if (_scenes.TryGetValue(scene, out var s)) return s;
        var read = Banc.Read(_studio, scene, ModRoot);
        return _scenes[scene] = new StagedScene(scene, read);
    }

    /// The scene documents with unsaved edits, by scene ("Market/Market_Child_Static").
    public IReadOnlyList<string> DirtyScenes => _dirtyScenes ??= _scenes.Values.Where(s => s.Dirty).Select(s => s.Scene).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// Schedules, scene files and place talks with unsaved edits.
    /// The pending changes outside the session's history that Save writes into a mod (an imported animation's
    /// spare-sequence binding) count too: closing asks about them as about every other edit.
    public int UnsavedCount => Dirty.Count + DirtyScenes.Count + DirtyTalks.Count + Pending.WaitingBindings;

    /// The staged scene documents (for showing placements as they will be written).
    public IReadOnlyDictionary<string, Dictionary<string, object?>> StagedScenes => _scenes.ToDictionary(kv => kv.Key, kv => kv.Value.Doc, StringComparer.Ordinal);

    /// The document of a scene as it is now in this session (staged, else read through the mod chosen for edits).
    public Dictionary<string, object?> SceneDoc(string scene) => Stage(scene).Doc;

    /// After the mod chosen for edits changed: a staged scene without unsaved edits stays when the new mod has the
    /// very same file (its undo steps stay valid); otherwise it is forgotten, with every undo and redo step that
    /// changed it, and read again through the new mod when next edited. Returns the scenes dropped.
    List<string> DropCleanScenes()
    {
        var dropped = new List<string>();
        foreach (var s in _scenes.Values.Where(s => !s.Dirty).ToList())
        {
            bool same;
            try
            {
                var now = ModdedRomfs.Read(_studio, s.RomfsPath, ModRoot);
                same = now != null && now.Plain.AsSpan().SequenceEqual(s.Base);
                if (same) s.ReadFromMod = now!.ModRoot;
            }
            catch { same = false; }
            if (same) continue;
            _scenes.Remove(s.Scene);
            _history.Forget(s);
            dropped.Add(s.Scene);
        }
        _dirtyScenes = null;
        return dropped;
    }

    // ------------------------------------------------------------------ placements

    /// The character's placements as this session has the scenes now: its staged copies, else the scene files
    /// of the mod chosen for edits (or the game's), from the placement index (<see cref="Places"/>). Only the first
    /// call before the index was read reads the scenes (a few seconds); after that it parses at most the staged
    /// documents changed since the last answer, and reads no file. An animal's spots are its placements too.
    public IReadOnlyList<NpcPlaces.Placed> PlacementsOf(string actor) => Places.Get().Of(actor);

    /// A placement as this session's copy of its scene has it now; null with <paramref name="why"/> when the
    /// instance is gone or holds another actor than the key says.
    NpcPlaces.Placed? Resolve(PlacementKey key, out string why)
    {
        why = "";
        var doc = SceneDoc(key.Scene);
        if (Banc.Actor(doc, key.Hash) is not { } a)
        {
            why = $"{Banc.Plain(key.Scene)} no longer has that placement of {Character(key.Actor)} (instance {key.Hash} of {key.Scene}): an undo, another edit or another mod's copy took it away.";
            return null;
        }
        if (Banc.NameOf(a) != key.Actor)
        {
            why = $"The placement at {Banc.Plain(key.Scene)} (instance {key.Hash}) holds {Character(Banc.NameOf(a))} now, not {Character(key.Actor)}.";
            return null;
        }
        return NpcPlaces.FromDoc(key.Scene, doc, n => n == key.Actor).First(p => p.Hash == key.Hash);
    }

    /// Runs an edit of schedules and scene files as one undo step. The scenes are read before it; only those it
    /// changes are recorded, each with its document before and after. An edit that throws (a placement no longer
    /// in its scene) is rolled back and refused with the reason.
    EditOutcome EditPlaces(string label, IReadOnlyList<CharacterSchedule> schedules, IEnumerable<string> scenes, Func<EditResult> edit, bool talks = false)
    {
        List<IHistoryDocument> docs;
        try
        {
            docs = scenes.Distinct().Select(sc => (IHistoryDocument)Stage(sc)).ToList();
            if (talks) docs.Add(_talks);   // a move's place wrap (ApplyUsualWrap) is part of the same undo step
        }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        (EditOutcome Outcome, HistoryChange? Done) run;
        try { run = Run(label, schedules, docs, edit, _ => []); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException) { return EditOutcome.Refused(label, e.Message); }
        finally { _dirtyScenes = null; }
        Announce(ChangeReason.Edit, run.Done);
        return run.Outcome;
    }

    /// Part 1, "always here": the character always uses one table of its schedule, whatever the flags
    /// (<see cref="ScheduleEditor.ForceTable"/>), and every placement of it gated by that table's flag
    /// (<see cref="PresenceGate.Matches"/>) is always created, with the props that come with them. Every one, not
    /// only one: the table and the places it goes with share the flag, and freeing one would leave the others
    /// gated by a flag the schedule no longer follows. <paramref name="onlyHere"/>: its other placements are taken
    /// out of their scenes, so it is nowhere else. The placements are the session's own (<see cref="PlacementsOf"/>).
    public EditOutcome ForceTable(CharacterSchedule s, int table, bool onlyHere)
    {
        var t = s.Tables.FirstOrDefault(x => x.Index == table);
        if (t == null) return EditOutcome.Refused("Always here", $"{s.Name} has no table {(table < 0 ? "Default" : "#" + table)}.");
        IReadOnlyList<NpcPlaces.Placed> placements;
        try { placements = PlacementsOf(s.Character); }
        catch (Exception e) { return EditOutcome.Refused("Always here", "Couldn't read the scenes: " + e.Message); }
        var home = HomeOf(t, placements);
        var others = onlyHere && home.Count > 0 ? placements.Where(p => !home.Contains(p)).ToList() : [];
        string label = $"{s.Character} always {(home.Count > 0 ? "at " + string.Join(" and ", home.Select(p => p.Where).Distinct()) : "as " + t.Label)}";
        return EditPlaces(label, [s], home.Concat(others).Select(p => p.Scene), () =>
        {
            var r = ScheduleEditor.ForceTable(s, table, Dependencies);
            if (!r.Ok) return r;
            foreach (var p in home) SceneEdits.FreeGate(SceneDoc(p.Scene), p.Hash, p.Where, r);
            foreach (var p in others) SceneEdits.Remove(SceneDoc(p.Scene), p.Hash, p.Where, r);
            if (home.Count == 0)
                r.Notes.Add(t.Index < 0 ? "Where the character is placed is decided by each placement's own gate; that is unchanged."
                    : $"No placement of {s.Character} is gated by {t.Label}, so where it appears is unchanged: each placement keeps its own gate.");
            else if (!onlyHere)
            {
                var still = placements.Where(p => !home.Contains(p)).ToList();
                if (still.Count > 0) r.Notes.Add($"{s.Character} can still also be at {string.Join(", ", still.Select(p => p.Where + (p.Gate != null ? $" ({p.Gate.Words})" : " (always)")))}, doing the same.");
            }
            if (_all.Any(v => v.InPack && v.Character == s.Character))
                r.Notes.Add($"Quest-step schedules of {s.Character} in {ScheduleReader.Pack} still take over while their quest step runs.");
            return r;
        });
    }

    /// The placements "always here" on a table frees: those gated by the table's flag.
    public static List<NpcPlaces.Placed> HomeOf(ScheduleTable t, IEnumerable<NpcPlaces.Placed> placements) => placements.Where(p => p.Gate != null && p.Gate.Matches(t)).ToList();

    /// How <see cref="PlaceAt"/> puts the character at another's spot.
    public enum SpotMode
    {
        /// The character stands in the other's placement, which no longer holds the other (same id, links, gate).
        Instead,
        /// A copy of the other's placement is added for the character; the other stays.
        Alongside,
    }

    /// Part 2: puts a character at another character's spot (<paramref name="like"/>, a placement of any actor).
    /// The placement links every anchor the character's schedule uses (missing ones are added on the spot), so its
    /// own tables and their talk events work there unchanged; its schedule is not edited.
    /// <paramref name="always"/>: the spot is there whatever the flags (its spawn gate goes), else it keeps the
    /// other's gate. <paramref name="offset"/> moves an <see cref="SpotMode.Alongside"/> copy. The character's own
    /// placements elsewhere stay. The spot is looked up in the session's copy of the scene first: one that is gone
    /// or holds another actor now is refused.
    public EditOutcome PlaceAt(CharacterSchedule who, PlacementKey like, SpotMode mode, bool always, float[]? offset = null, Random? random = null)
    {
        string label = $"{who.Character} at {Character(like.Actor)}'s spot at {Banc.Plain(like.Scene)}" + (mode == SpotMode.Alongside ? " (alongside)" : "");
        if (like.Actor == who.Character && mode == SpotMode.Instead) return EditOutcome.Refused(label, "That is already its own spot.");
        NpcPlaces.Placed? spot;
        string why;
        try { spot = Resolve(like, out why); }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        if (spot == null) return EditOutcome.Refused(label, why);
        var anchors = AnchorsOf(who);
        bool alone;
        try { alone = PlacementsOf(who.Character).Count == 0; }   // placed nowhere else: this is its only place
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        var wrap = PrepareUsualWrap(who, out string noWrap);
        string home = HomeSceneFor(spot);
        return EditPlaces(label, [who], [spot.Scene, home], () =>
        {
            var r = PlaceCore(who, spot, mode, always, offset, anchors, random, out ulong id);
            if (r.Ok) Merge(r, ScheduleEditor.AreaTable(who, always ? null : spot.Gate, alone, spot.Where, Dependencies));
            if (r.Ok) ApplyUsualWrap(who, home, id, wrap, noWrap, [], r);
            return r;
        }, talks: true);
    }

    /// The scene file a character with a schedule is written into at <paramref name="spot"/>. The game keeps 358 of
    /// its 359 scheduled-NPC placements in a scene's _Static file and every animal in its _Dynamic file; Malon put
    /// into the Link's House cow's Dynamic entry stood there twice when talked to (her talk event didn't find her
    /// and made another). So a spot in a _Dynamic file puts the character into that scene's _Static file, when the
    /// scene has one; any other spot is used where it is.
    internal string HomeSceneFor(NpcPlaces.Placed spot)
    {
        const string Dynamic = "_Dynamic";
        if (!spot.Scene.EndsWith(Dynamic, StringComparison.Ordinal)) return spot.Scene;
        string home = spot.Scene[..^Dynamic.Length] + "_Static";
        try { SceneDoc(home); return home; }
        catch { return spot.Scene; }   // no Static file for this scene: the spot is used where it is
    }

    /// Every anchor the character's schedules send it to (its own and its quest-step variants').
    List<string> AnchorsOf(CharacterSchedule who)
    {
        var anchors = NpcPlaces.AnchorsUsed(who);
        foreach (var v in _all.Where(v => v.InPack && v.Character == who.Character)) foreach (var a in NpcPlaces.AnchorsUsed(v)) if (!anchors.Contains(a)) anchors.Add(a);
        return anchors;
    }

    /// The scene edit of <see cref="PlaceAt"/>, inside a running edit.
    EditResult PlaceCore(CharacterSchedule who, NpcPlaces.Placed spot, SpotMode mode, bool always, float[]? offset, List<string> anchors, Random? random, out ulong id)
    {
        {
            var r = new EditResult();
            var doc = SceneDoc(spot.Scene);
            id = spot.Hash;
            string home = HomeSceneFor(spot);
            if (home != spot.Scene)
            {
                // a Dynamic spot (an animal's): the character gets its own placement in the scene's Static file there
                var homeDoc = SceneDoc(home);
                id = SceneEdits.AddCopyInto(doc, spot.Hash, homeDoc, who.Character, offset ?? [0, 0, 0], keepGate: true, anchors, spot.Where, r, random, replacing: mode == SpotMode.Instead);
                if (mode == SpotMode.Instead) SceneEdits.Remove(doc, spot.Hash, spot.Where, r);
                r.Notes.Add($"{Character(who.Character)} gets a placement of its own in {Banc.Plain(home)}'s Static file ({home}); {Character(spot.Actor)} is in the Dynamic one. The game keeps characters with a schedule in a scene's Static file (put into a Dynamic one, talking to Malon made a second Malon appear).");
                doc = homeDoc;
            }
            else if (mode == SpotMode.Instead) SceneEdits.Recast(doc, spot.Hash, who.Character, anchors, spot.Where, r, random);
            else id = SceneEdits.AddCopy(doc, spot.Hash, who.Character, offset ?? [0, 0, 0], keepGate: true, anchors, spot.Where, r, random);
            if (always) SceneEdits.FreeGate(doc, id, spot.Where, r);
            else if (Banc.Actor(doc, id) is { } placed && PresenceGate.Of(placed) is { } g)
                r.Notes.Add($"{who.Character} is there only {g.Words} [{g.Exact}], as {Character(spot.Actor)} was.");
            var events = who.Tables.SelectMany(t => t.Events).SelectMany(e => new[] { e.TalkEvent, e.EventName, e.NearEvent }).OfType<string>().Select(EventHook.ShortEvent).Distinct().ToList();
            r.Notes.Add($"{who.Name}'s tables send it to {string.Join(", ", anchors.DefaultIfEmpty("its placement"))}" +
                        (events.Count > 0 ? $" and start its own events ({string.Join(", ", events)}), which follow the actor wherever it is placed." : "."));
            if (mode == SpotMode.Instead)
                r.Notes.Add($"{Character(spot.Actor)}'s other places are unchanged; at {spot.Where} {Character(spot.Actor)} is no longer created.");
            return r;
        }
    }

    /// "Move here": the character is put at the spot (<see cref="PlaceAt"/>) and taken out of every other place it
    /// has (<see cref="SceneEdits.Remove"/>), as one edit and one undo step. Its schedule is unchanged.
    public EditOutcome MoveTo(CharacterSchedule who, PlacementKey like, SpotMode mode, bool always, float[]? offset = null, Random? random = null)
    {
        string label = $"{Character(who.Character)} moved to {Character(like.Actor)}'s spot at {Banc.Plain(like.Scene)}";
        if (like.Actor == who.Character && mode == SpotMode.Instead) return EditOutcome.Refused(label, "That is already its own spot.");
        NpcPlaces.Placed? spot;
        IReadOnlyList<NpcPlaces.Placed> old;
        string why;
        try
        {
            spot = Resolve(like, out why);
            old = spot == null ? [] : PlacementsOf(who.Character).Where(p => p.Key != spot.Key).ToList();
        }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        if (spot == null) return EditOutcome.Refused(label, why);
        var anchors = AnchorsOf(who);
        var wrap = PrepareUsualWrap(who, out string noWrap);
        string home = HomeSceneFor(spot);
        return EditPlaces(label, [who], old.Select(p => p.Scene).Prepend(home).Prepend(spot.Scene), () =>
        {
            var r = PlaceCore(who, spot, mode, always, offset, anchors, random, out ulong id);
            // the new area as a row of its timeline: it is the character's only place now
            if (r.Ok) Merge(r, ScheduleEditor.AreaTable(who, always ? null : spot.Gate, onlyPlace: true, spot.Where, Dependencies));
            foreach (var p in old) SceneEdits.Remove(SceneDoc(p.Scene), p.Hash, p.Where, r);
            // its usual lines at the new place, through the place wrap, so its home talk doesn't run there
            if (r.Ok) ApplyUsualWrap(who, home, id, wrap, noWrap, old, r);
            if (old.Count > 0)
                r.Notes.Add($"{Character(who.Character)} is no longer at {string.Join(", ", old.Select(p => p.Where).Distinct())}.");
            foreach (var p in old.Where(p => p.InstanceName != null))
                r.Warnings.Add($"The placement at {p.Where} was named \"{p.InstanceName}\"; quest steps or AI logic that look for that name won't find {Character(who.Character)} there any more.");
            return r;
        }, talks: true);
    }

    /// Takes one placement of a character out of its scene (<see cref="SceneEdits.Remove"/>: the instance, the links
    /// to it, its group and logic entries), so the character is no longer created there. Its schedule is unchanged.
    /// The placement is looked up in the session's copy of the scene first: one that is gone or holds another actor
    /// now is refused.
    public EditOutcome RemovePlacement(CharacterSchedule s, PlacementKey placement)
    {
        string label = $"{Character(s.Character)} taken out of {Banc.Plain(placement.Scene)}";
        if (placement.Actor != s.Character) return EditOutcome.Refused(label, $"That placement is {Character(placement.Actor)}'s, not {Character(s.Character)}'s.");
        NpcPlaces.Placed? p;
        string why;
        IReadOnlyList<NpcPlaces.Placed> placements;
        try { p = Resolve(placement, out why); placements = p == null ? [] : PlacementsOf(s.Character); }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        if (p == null) return EditOutcome.Refused(label, why);
        return EditPlaces(label, [], [p.Scene], () =>
        {
            var r = new EditResult();
            SceneEdits.Remove(SceneDoc(p.Scene), p.Hash, p.Where, r);
            var still = placements.Where(x => x.Key != p.Key).ToList();
            r.Notes.Add(still.Count == 0
                ? $"{Character(s.Character)} is now placed nowhere, so it doesn't appear in the game (its schedule is kept)."
                : $"{Character(s.Character)} can still be at {string.Join(", ", still.Select(x => x.Where + (x.Gate != null ? $" ({x.Gate.Words})" : " (always)")))}.");
            return r;
        });
    }

    static string Character(string actor) => OotModStudio.Schedule.PeopleNames.Name(actor);

    static void Merge(EditResult into, EditResult more)
    {
        into.Errors.AddRange(more.Errors); into.Done.AddRange(more.Done); into.Warnings.AddRange(more.Warnings); into.Notes.AddRange(more.Notes);
    }

    /// Writes the staged scene files into a mod: each with its own backup. A scene whose copy in the target mod is
    /// not the one the edits were made on is refused (the edits stay unsaved), the same rule as the schedules.
    /// The edited scenes whose copy in the target mod is not the one the edits were made on (by plain name).
    List<string> DifferingScenes(ModTarget mod)
    {
        var res = new List<string>();
        foreach (var name in DirtyScenes)
        {
            try
            {
                var s = _scenes[name];
                if (ModdedRomfs.Read(_studio, s.RomfsPath, mod.Root) is { } theirs && !theirs.Plain.AsSpan().SequenceEqual(s.Base)) res.Add(Banc.Plain(name));
            }
            catch { }   // the write reports what is wrong with that scene
        }
        return res;
    }

    /// <paramref name="replace"/>: a target copy that differs from the one the edits were made on is replaced (backed
    /// up first, as every write is) instead of refused; the user said so (<see cref="ReplaceDiffering"/>).
    List<WrittenFile> WriteScenes(ModTarget mod, List<(string, string)> refused, bool replace = false)
    {
        var res = new List<WrittenFile>();
        foreach (var name in DirtyScenes.ToList())
        {
            var s = _scenes[name];
            string what = $"scene {Banc.Plain(name)}";
            try
            {
                var theirs = ModdedRomfs.Read(_studio, s.RomfsPath, mod.Root);
                if (theirs == null) { refused.Add((what, $"neither \"{mod.Name}\" nor the game has {s.RomfsPath}.")); continue; }
                if (!replace && !theirs.Plain.AsSpan().SequenceEqual(s.Base))
                {
                    refused.Add((what, $"the edits were made on the copy read from {(s.ReadFromMod != null ? $"the mod \"{Path.GetFileName(s.ReadFromMod.TrimEnd('\\', '/'))}\"" : "the game")}, " +
                        $"and \"{mod.Name}\" has a different copy of {s.RomfsPath}. " +
                        (ReplaceDiffering != null ? $"Save again and choose to replace \"{mod.Name}\"'s copy, or save into the mod the edits were made on." : $"Saving would lose what it has. Choose \"{mod.Name}\" in Workshop and make the edits again on its copy.")));
                    continue;
                }
                byte[] bytes = BymlDoc.Write(s.Doc, s.Version);
                var w = ModWrites.Write(_studio, mod, s.RomfsPath, bytes);
                s.Base = bytes; s.BaseSignature = BymlDoc.Signature(s.Doc); s.ReadFromMod = mod.Root;
                res.Add(new WrittenFile(s.RomfsPath, [what], w, null));
            }
            catch (Exception e) { res.Add(new WrittenFile(s.RomfsPath, [what], null, e.Message)); }
        }
        _dirtyScenes = null;
        return res;
    }
}
