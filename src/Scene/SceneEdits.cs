using OotModStudio.Schedule;

namespace OotModStudio.Scene;

/// Edits of a scene file's placements, on the parsed document (nothing is read or written here). Each keeps the
/// file's rules (<see cref="Banc"/>): a new instance gets a new unique Hash with Phive.Placement.ID equal to it,
/// links stay inside the file, group lists stay sorted, and everything an edit doesn't touch stays as it was, so
/// the file writes back byte for byte apart from the edit.
public static class SceneEdits
{
    static Dictionary<string, object?> Need(Dictionary<string, object?> doc, ulong hash) =>
        Banc.Actor(doc, hash) ?? throw new InvalidOperationException($"The scene has no instance {hash}.");

    /// Actors that go with a placement: linked to or from it and gated by exactly the same flag. Props (a stool, a
    /// carriage) and anything that is not a character; other characters (Npc_…) are listed apart, they keep their gate.
    public static (List<Dictionary<string, object?>> Props, List<Dictionary<string, object?>> Characters) Companions(Dictionary<string, object?> doc, Dictionary<string, object?> actor)
    {
        var gate = PresenceGate.Of(actor);
        var props = new List<Dictionary<string, object?>>(); var chars = new List<Dictionary<string, object?>>();
        if (gate == null) return (props, chars);
        ulong h = Banc.HashOf(actor);
        var near = new HashSet<ulong>(Banc.LinkTargets(actor));
        foreach (var a in Banc.Actors(doc)) if (Banc.LinkTargets(a).Contains(h)) near.Add(Banc.HashOf(a));
        foreach (var a in Banc.Actors(doc))
            if (near.Contains(Banc.HashOf(a)) && PresenceGate.Of(a) == gate)
                (NpcPlaces.IsCharacter(Banc.NameOf(a)) ? chars : props).Add(a);
        return (props, chars);
    }

    /// The placement is created whatever the flags: its spawn gate (Presence) goes, and so does the gate of the
    /// props that come and go with it (<see cref="Companions"/>); other characters keep theirs.
    public static void FreeGate(Dictionary<string, object?> doc, ulong hash, string where, EditResult r)
    {
        var a = Need(doc, hash);
        var gate = PresenceGate.Of(a);
        if (gate == null) { r.Notes.Add($"{Banc.NameOf(a)} at {where} had no spawn gate: it was always there."); return; }
        var (props, chars) = Companions(doc, a);
        a.Remove("Presence");
        foreach (var p in props) p.Remove("Presence");
        r.Done.Add($"{Banc.NameOf(a)} at {where} is always there now (it showed only {gate.Words} [Presence {gate.Exact}])" +
                   (props.Count > 0 ? $"; so are what came with it: {string.Join(", ", props.Select(Banc.NameOf))}" : ""));
        foreach (var c in chars)
            r.Notes.Add($"{Banc.NameOf(c)} is linked with that spot and still shows only {gate.Words} (its own gate was left as it is).");
    }

    /// Takes a placement out of the scene: the actor goes, links to it go, and it leaves the group lists and the AI
    /// groups. What linked to it is named in a warning (those actors may expect it).
    public static void Remove(Dictionary<string, object?> doc, ulong hash, string where, EditResult r)
    {
        var list = Banc.ActorList(doc);
        var a = Need(doc, hash);
        string name = Banc.NameOf(a);
        list.Remove(a);
        var from = new List<string>();
        foreach (var o in Banc.Actors(doc))
            if (o.GetValueOrDefault("Links") is List<object?> links && links.RemoveAll(l => l is Dictionary<string, object?> d && d.GetValueOrDefault("Dst") is ulong u && u == hash) > 0)
            {
                from.Add(Banc.NameOf(o));
                if (links.Count == 0) o.Remove("Links");
            }
        foreach (var key in new[] { "FarDeleteGroups", "SimultaneousGroups" })
            if (doc.GetValueOrDefault(key) is List<object?> groups)
            {
                foreach (var g in groups.OfType<List<object?>>()) g.RemoveAll(x => x is ulong u && u == hash);
                groups.RemoveAll(g => g is List<object?> { Count: 0 });
            }
        var logic = new List<string>();
        foreach (var (g, reference) in Banc.AiReferences(doc, hash).ToList())
        {
            (g["References"] as List<object?>)?.Remove(reference);
            logic.Add(g.GetValueOrDefault("Logic") as string ?? "?");
        }
        r.Done.Add($"{name} is taken out of {where}.");
        if (from.Count > 0) r.Warnings.Add($"At {where}, {string.Join(", ", from.GroupBy(x => x).Select(x => x.Count() > 1 ? $"{x.Key} x{x.Count()}" : x.Key))} linked to {name}; those links were removed, and what they did with {name} there (an event, following, looking at) won't happen.");
        if (logic.Count > 0) r.Warnings.Add($"The AI logic {string.Join(", ", logic.Distinct())} named {name}'s instance; it no longer finds it. Whether that logic still runs without it can't be told from the files.");
    }

    /// Another actor stands in a placement instead of the one placed there: the placement keeps its id, position,
    /// gate, links and groups, and only its actor (Gyaml) changes. Anchors the new actor's schedule needs that the
    /// placement lacks are added (<see cref="EnsureAnchors"/>).
    public static void Recast(Dictionary<string, object?> doc, ulong hash, string actor, IReadOnlyList<string> anchors, string where, EditResult r, Random? random = null)
    {
        var a = Need(doc, hash);
        string was = Banc.NameOf(a);
        a["Gyaml"] = actor;
        r.Done.Add($"{actor} stands at {where} instead of {was} (same spot, turned the same way" + (PresenceGate.Of(a) is { } g ? $", shows {g.Words}" : ", always there") + ").");
        var from = Banc.Actors(doc).Where(o => Banc.LinkTargets(o).Contains(hash)).Select(Banc.NameOf).Where(n => !Banc.IsAnchor(n)).Distinct().ToList();
        if (from.Count > 0) r.Notes.Add($"{string.Join(", ", from)} linked to {was} there and now link to {actor}.");
        if (Banc.AiReferences(doc, hash).Select(x => x.Group.GetValueOrDefault("Logic") as string).Distinct().ToList() is { Count: > 0 } logic)
            r.Notes.Add($"The AI logic {string.Join(", ", logic)} names this instance; it now finds {actor} in it (it was made for {was}).");
        if (a.ContainsKey("Dynamic")) r.Warnings.Add($"The placement has settings made for {was} (Dynamic: {string.Join(", ", ((Dictionary<string, object?>)a["Dynamic"]!).Keys)}); they were kept.");
        if (a.GetValueOrDefault("Name") is string n) r.Notes.Add($"The placement's instance name \"{n}\" was kept (quest-step schedules can pick an instance by it).");
        EnsureAnchors(doc, a, anchors, where, r, random);
    }

    /// Adds a copy of a placement for another actor: a new instance id, the same position (moved by
    /// <paramref name="offset"/>) and rotation, its own copies of the reference's anchors (the copies move with it),
    /// the same group lists, and the reference's gate (<paramref name="keepGate"/>) or none. Links to anything that
    /// is not an anchor (a stool, another character) are not copied, nor the instance name. Returns the new id.
    public static ulong AddCopy(Dictionary<string, object?> doc, ulong likeHash, string actor, float[] offset, bool keepGate, IReadOnlyList<string> anchors, string where, EditResult r, Random? random = null) =>
        AddCopyInto(doc, likeHash, doc, actor, offset, keepGate, anchors, where, r, random, replacing: false);

    /// <see cref="AddCopy"/> into another scene file of the same scene (<paramref name="to"/>, e.g. the _Static file
    /// for a spot in the _Dynamic one): the copy and its anchors go into <paramref name="to"/>, with ids new to both
    /// files; group lists aren't copied across files. <paramref name="replacing"/>: the reference is about to be
    /// taken out, so the "both stand there" warning is left out.
    public static ulong AddCopyInto(Dictionary<string, object?> from, ulong likeHash, Dictionary<string, object?> to, string actor, float[] offset, bool keepGate,
                                    IReadOnlyList<string> anchors, string where, EditResult r, Random? random = null, bool replacing = false)
    {
        var doc = to;
        bool across = !ReferenceEquals(from, to);
        var list = Banc.ActorList(doc);
        var like = Need(from, likeHash);
        var avoid = across ? Banc.Actors(from).Select(Banc.HashOf).ToHashSet() : new HashSet<ulong>();
        ulong Fresh() { ulong h = Banc.NewHash(doc, random, avoid); avoid.Add(h); return h; }
        ulong id = Fresh();
        var copy = ScheduleEditor.Copy(like);
        SetId(copy, id, actor);
        bool moved = offset.Any(x => x != 0);
        if (moved) Move(copy, offset);
        if (!keepGate) copy.Remove("Presence");
        if (copy.Remove("Name")) r.Notes.Add($"The copy has no instance name (\"{like["Name"]}\" stays {Banc.NameOf(like)}'s).");
        // into another file: the reference's own settings for its file (an animal's physics and activity) stay behind
        var leftBehind = across ? new[] { "Dynamic", "Bakeable", "IsPhysicsStable", "IsForceActive" }.Where(copy.Remove).ToList() : [];
        var newActors = new List<Dictionary<string, object?>>();
        var links = new List<object?>();
        var skipped = new List<string>();
        foreach (var l in Banc.Links(like))
        {
            if (l.GetValueOrDefault("Dst") is not ulong dst || Banc.Actor(from, dst) is not { } t) continue;
            if (!Banc.IsAnchor(Banc.NameOf(t))) { skipped.Add(Banc.NameOf(t)); continue; }
            var anchor = ScheduleEditor.Copy(t);
            ulong ah = Fresh();
            SetId(anchor, ah, null);
            if (moved) Move(anchor, offset);
            newActors.Add(anchor);
            if (!across) foreach (var g in Banc.GroupsWith(doc, dst).ToList()) Banc.AddSorted(g, ah);
            links.Add(Link(id, ah, l));
        }
        if (links.Count > 0) copy["Links"] = links; else copy.Remove("Links");
        int at = across ? list.Count - 1 : list.IndexOf(like);
        list.Insert(at + 1, copy);
        list.InsertRange(at + 2, newActors);
        if (!across) foreach (var g in Banc.GroupsWith(doc, likeHash).ToList()) Banc.AddSorted(g, id);
        if (leftBehind.Count > 0) r.Notes.Add($"{Banc.NameOf(like)}'s own placement settings ({string.Join(", ", leftBehind)}) were not copied into the other file.");
        r.Done.Add($"{actor} is added at {where}, at {Banc.NameOf(like)}'s spot" + (moved ? $" moved by ({offset[0]:0.##}, {offset[1]:0.##}, {offset[2]:0.##})" : "") +
                   (newActors.Count > 0 ? $", with its own {string.Join(", ", newActors.Select(Banc.NameOf))}" : "") +
                   (keepGate && PresenceGate.Of(copy) is { } g2 ? $"; it shows {g2.Words}, like {Banc.NameOf(like)}" : "; it is always there") + $" [new instance {id}].");
        if (skipped.Count > 0) r.Notes.Add($"Not copied: {Banc.NameOf(like)}'s links to {string.Join(", ", skipped.Distinct())} (they stay {Banc.NameOf(like)}'s).");
        if (moved) r.Notes.Add("The copy keeps the reference's SRTHash. In the game's files it follows the position (the same spot gives the same value), but how it is computed and what reads it isn't known.");
        else if (!replacing) r.Warnings.Add($"{actor} stands exactly where {Banc.NameOf(like)} stands; both are there when both are created. Give an offset to put them side by side.");
        if (Banc.AiReferences(from, likeHash).Any()) r.Notes.Add($"The AI logic that names {Banc.NameOf(like)}'s instance doesn't know the copy.");
        if (copy.ContainsKey("Dynamic")) r.Warnings.Add($"The copy keeps settings made for {Banc.NameOf(like)} (Dynamic: {string.Join(", ", ((Dictionary<string, object?>)copy["Dynamic"]!).Keys)}).");
        EnsureAnchors(doc, copy, anchors, where, r, random);
        return id;
    }

    /// Makes sure a placement links an anchor of each name its character's schedule uses (AnchorAction2 for an
    /// Action2 step, …). A missing one is added as a copy of the placement's AnchorAction1 (else its first anchor,
    /// else at the placement itself), so every table of the schedule has somewhere to send the character.
    public static void EnsureAnchors(Dictionary<string, object?> doc, Dictionary<string, object?> actor, IReadOnlyList<string> names, string where, EditResult r, Random? random = null)
    {
        ulong id = Banc.HashOf(actor);
        var linked = Banc.LinkTargets(actor).Select(d => Banc.Actor(doc, d)).OfType<Dictionary<string, object?>>().ToList();
        var have = linked.Select(Banc.NameOf).ToHashSet(StringComparer.Ordinal);
        var template = linked.FirstOrDefault(a => Banc.NameOf(a) == "AnchorAction1") ?? linked.FirstOrDefault(a => Banc.NameOf(a).StartsWith("Anchor", StringComparison.Ordinal));
        var added = new List<string>();
        var list = Banc.ActorList(doc);
        foreach (var name in names)
        {
            if (have.Contains(name)) continue;
            Dictionary<string, object?> anchor;
            if (template != null) anchor = ScheduleEditor.Copy(template);
            else
            {
                anchor = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var k in new[] { "Rotate", "SRTHash", "Translate" }) if (actor.TryGetValue(k, out var v)) anchor[k] = ScheduleEditor.DeepCopy(v);
                anchor["Phive"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Placement"] = new Dictionary<string, object?>(StringComparer.Ordinal) };
            }
            anchor.Remove("Name"); anchor.Remove("Presence"); anchor.Remove("Links");
            ulong ah = Banc.NewHash(doc, random);
            SetId(anchor, ah, name);
            int at = list.IndexOf(template ?? actor);
            list.Insert(at + 1, anchor);
            if (template != null) foreach (var g in Banc.GroupsWith(doc, Banc.HashOf(template)).ToList()) Banc.AddSorted(g, ah);
            if (actor.GetValueOrDefault("Links") is not List<object?> links) actor["Links"] = links = [];
            links.Add(Link(id, ah, null));
            have.Add(name);
            added.Add(name);
        }
        if (added.Count > 0)
            r.Done.Add($"Added {string.Join(", ", added)} at {where} " + (template != null ? $"on the spot of its {Banc.NameOf(template)}" : "on the placement itself") + ", so every table of the schedule has its place.");
    }

    /// Puts an instance somewhere else, and turns it (radians about the up axis) when <paramref name="turn"/> is given.
    public static void PutAt(Dictionary<string, object?> doc, ulong hash, float x, float y, float z, float? turn = null)
    {
        var a = Need(doc, hash);
        a["Translate"] = new List<object?> { x, y, z };
        if (turn is { } t) a["Rotate"] = new List<object?> { 0f, t, 0f };
    }

    static void SetId(Dictionary<string, object?> a, ulong id, string? actor)
    {
        if (actor != null) a["Gyaml"] = actor;
        a["Hash"] = id;
        if (a.GetValueOrDefault("Phive") is not Dictionary<string, object?> ph) a["Phive"] = ph = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ph.GetValueOrDefault("Placement") is not Dictionary<string, object?> pl) ph["Placement"] = pl = new Dictionary<string, object?>(StringComparer.Ordinal);
        pl["ID"] = id;
        if (a.GetValueOrDefault("Links") is List<object?> links)
            foreach (var l in links.OfType<Dictionary<string, object?>>()) l["Src"] = id;
    }

    static void Move(Dictionary<string, object?> a, float[] offset)
    {
        if (a.GetValueOrDefault("Translate") is not List<object?> t || t.Count < 3) return;
        for (int i = 0; i < 3; i++) t[i] = (Catalog.Byml.Float(t[i]) ?? 0) + offset[i];
    }

    static Dictionary<string, object?> Link(ulong src, ulong dst, Dictionary<string, object?>? like)
    {
        var l = like != null ? ScheduleEditor.Copy(like) : new Dictionary<string, object?>(StringComparer.Ordinal) { ["Gyaml"] = "Reference", ["Name"] = "Reference" };
        l["Src"] = src; l["Dst"] = dst;
        return l;
    }
}
