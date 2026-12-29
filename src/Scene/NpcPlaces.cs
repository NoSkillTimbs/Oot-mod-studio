using System.Collections.Concurrent;
using System.Text;
using OotModStudio.Mods;
using OotModStudio.Schedule;

namespace OotModStudio.Scene;

/// Where the game's characters are, and how the game decides it.
///
/// <para><b>How a character's location is decided</b> (read from the game files, 1.1.1): two things, both flags.</para>
/// <list type="number">
/// <item><b>Which scene she is in: the placement's spawn gate.</b> A character is placed in a scene file
/// (Banc/&lt;Area&gt;/&lt;Scene&gt;.bcett.byml.zs) once per place she can be, and each placement carries its own
/// <c>Presence { FlagName, IsNegation, IsCheckLazy }</c> (<see cref="PresenceGate"/>): the instance is created only while
/// that game-data flag holds. Nothing in the schedule moves a character between scenes; the schedule only says what she
/// does at the anchors of the placement that was created. Characters are placed in several scenes at once in the
/// game's own files (Young Malon in 3 scenes, 4 placements; Young Ruto in 2), each placement gated by its own flag, so
/// one actor in several scenes is normal and is not limited to one instance.</item>
/// <item><b>What she does there: the schedule table.</b> The character's schedule
/// (Component/AIScheduleParam/&lt;Actor&gt;…bgyml) has a DefaultSchedule and ConditionalSchedule tables with
/// ConditionFlag + IsReverseCondition; the table in force decides the anchors she goes to (ActionN → the AnchorActionN
/// linked from her placement) and her EventEntry hooks (talk/near events → RSDB/EventSetting rows → event flow and entry
/// point). Rule, inferred from the order of the game's tables (not read from code): a <b>later</b> table whose condition
/// holds wins over earlier ones, Default when none holds. The evidence: tables are listed in story order, e.g. Mido
/// "Meet_DekuTree_IsAfter_Step02 | Meet_DekuTree_IsCompleted | Get_StoneOfForest_IsAfter_DefeatBoss | … |
/// Goto_HyruleCastle_IsCompleted", Kakariko's "!SageOfForest_IsAfter_Step03 | SageOfShadow_IsAfter_Ready | … |
/// SageOfShadow_IsCompleted"; with first-match the earliest (still true later on) would hide every later table.
/// Quest-step variants in Pack/AIScheduleParam.pack.zs ("Get_StoneOfWater_Step09_Npc_Zora_Ruto_Child_001_Step1")
/// replace the schedule while their quest step runs; a "_Step1" suffix appears to pick the placement whose instance
/// Name is "Step1" (inferred from the names: Ruto's Jabu-Jabu placement is named "Step1").</item>
/// </list>
/// <para>The two are kept in step by using the same flag: a placement gated by flag F goes with the table whose
/// condition is F.</para>
///
/// <para><b>Young Malon</b> (Npc_Hylia_Malon_Child; schedule tables Default, #0 Goto_HyruleCastle_IsAfter_Step03_02_Exp,
/// #1 not that, #2 IsMalonAppear_HyruleCastleSecondTime, #3 IsMalonAppear_Market, #4 IsMalonAppear_And_NearLonLon (empty)):</para>
/// <list type="bullet">
/// <item>Hyrule Castle (HyruleCastle/HyruleCastle_Static), at (17.63, 105.53, -25.10), anchor AnchorAction1; Presence
/// not Goto_HyruleCastle_IsAfter_Step03_02_Exp (table #1, sitting, talk C1_T → HyruleCastle_IsMalonAppear_Talk).</item>
/// <item>Hyrule Castle again, same spot, own AnchorAction1; Presence IsMalonAppear_HyruleCastleSecondTime (table #2, talk
/// C2_T → …_Talk_LonLonRanchGuide); also in an AI group.</item>
/// <item>Hyrule Field child (HyruleField/HyruleField_Child_Static: Lon Lon Ranch), at (-91.88, 150.62, 245.36), MoveRadius
/// 49.5, anchors AnchorAction1, AnchorAction2, AnchorSleep, plus links to Obj_LonLon_Door_A_01 and Npc_Hylia_Ingo_001_Child;
/// Presence Goto_HyruleCastle_IsAfter_Step03_02_Exp (table #0: sings 06:00-20:00, sleeps at night; talk C0_T →
/// AfterTaronIsBack_Talk). Epona, five horses, two cows and an EventRequestActor link to her; she is in an AI group.</item>
/// <item>Market child (Market/Market_Child_Static), at (-4.99, 102.12, 57.86), rotation Y 1.5708, MoveRadius 0.0133,
/// hash 11567418638807630005, anchor AnchorAction1 (7826418170670842689) at (-4.99, 102.13, 57.86); Presence
/// IsMalonAppear_Market (table #3, Act_SitChair_Wait, talk C3_T → Npc_Hylia_Malon_Child_Talk_LonLonRanchGuide_Market).
/// She also links to a stool (Land_LonLon_Stool_A_01), Talon (Npc_Hylia_Talon_Child_SecondTime), a carriage and a wagon
/// horse, all gated by the same flag; Talon links back to her; the AI group of
/// Logic/Market_Child_Prefab_ce89.logic.module.ainb names her instance "Npc_Hylia_Malon_Child_2847" (that module reads
/// IsMalonAppear_Market and sets Npc_Hylia_Malon_Child_NotAttentionEria from an area sensor).</item>
/// </list>
/// <para><b>Young Ruto</b> (Npc_Zora_Ruto_Child_001: Default Action1 Act_Sulk_Wait + talk DC0_TT; #0
/// ZoraDomain_ActivateRutoReaction: Action2 + near C0_N + talk DC0_TT):</para>
/// <list type="bullet">
/// <item>Zora's Domain child (ZoraDomain/ZoraDomain_Child_Static) at (67.62, 119, 13.45), anchors AnchorAction1 and
/// AnchorAction2 (same spot) and a DestinationAnchor "CanbeStopped"; Presence HavePlayedEvent.Dm_InsideJabu_Jabu_0050
/// (she is there after that cutscene). King Zora and two EventRequestActors link to her; in an AI group.</item>
/// <item>Inside Jabu-Jabu (InsideJabuJabuBelly/InsideJabuJabuBelly_Static), no Presence, instance Name "Step1"
/// (the quest-step variants "…_Step1" drive her there), Dynamic.DefaultDungeonRoomIndex 2, AnchorAction1/2 and ten
/// DestinationAnchors for the escort. Npc_Zora_Ruto_Child_002 (the other model) is placed there too, Presence
/// Get_StoneOfWater_IsAfter_Step13_01_Exp.</item>
/// </list>
/// <para><b>Her "I'm flattered that you wish to stay beside me" line</b> is EventFlowMsg/Npc_Zora_Ruto_Child_001:Talk_009.
/// It is spoken by event flow Npc_Zora_Ruto_Child_001, entry point "Talk", which her own schedule starts: the talk event
/// Npc_Zora_Ruto_Child_001_DC0_TT is in her Default table and in table #0, and the event table
/// (RSDB/EventSetting) maps it to that flow and entry. So the conversation belongs to the actor and follows her to any
/// placement. The path to Talk_009 checks, in order: not wearing the Gerudo mask or Amiibo1 mask
/// (EventQueryPlayerIsEquipArmor); game-data bool <c>Npc_Zora_Ruto_StoneOfWaterClearedTalk</c>
/// (EventQueryIsGameDataBool) — set by this same flow the first time she is talked to (after Talk_001 "Since the day my
/// mother gave me the Spiritual Stone…"), not by the quest; no mask worn (EventQueryPlayerIsEquipMask); not the Lens of
/// Truth (Armor_Child_GlassTruth); and her recent-talk flag (EventQueryIsOnRecentTalkFlag) — Talk_009 when she was talked
/// to a moment ago, Talk_003 ("Did you come to the domain to see me?") otherwise. No check in the flow names a scene,
/// an area or a position.</para>
/// A placement named by value: the scene file, the instance (its hash) and the actor that was seen there. Edits take
/// it instead of a <see cref="NpcPlaces.Placed"/> read earlier, and look the placement up in the scene as it is
/// when they run (ScheduleSession): one that is gone, or holds another actor now, is refused.
public readonly record struct PlacementKey(string Scene, ulong Hash, string Actor)
{
    public override string ToString() => $"{Actor} in {Scene} (instance {Hash})";
}

public static class NpcPlaces
{
    /// One placed instance of an actor in a scene, with what it links to and what links to it.
    public sealed record Placed(string Scene, ulong Hash, string Actor, string? InstanceName, float X, float Y, float Z, float RotY, float MoveRadius,
        PresenceGate? Gate, IReadOnlyList<Linked> Links, IReadOnlyList<Linked> LinkedFrom, IReadOnlyList<string> AiLogic)
    {
        public string Where => Banc.Plain(Scene);
        public IEnumerable<Linked> Anchors => Links.Where(l => Banc.IsAnchor(l.Actor));
        public string Key => $"{Scene}#{Hash}";
        /// As a schedule's place: its anchors with their positions, by name.
        public Schedule.Placement AsSchedulePlace() => new(Scene, X, Y, Z, MoveRadius, [.. Links.Where(l => l.Actor.StartsWith("Anchor", StringComparison.Ordinal))
            .Select(l => new Schedule.Anchor(l.Actor, l.X, l.Y, l.Z, l.RotY)).OrderBy(a => a.Name, StringComparer.Ordinal)]);
        /// The placement by value, for an edit (<see cref="PlacementKey"/>).
        public PlacementKey Id => new(Scene, Hash, Actor);
        /// "Malon Child's spot at Market (child)".
        public string Spot => $"{Character.Short(Actor)}'s spot at {Where}";
        public override string ToString() => $"{Actor} in {Scene} ({X:0.##}, {Y:0.##}, {Z:0.##})" + (Gate != null ? " while " + Gate.Exact : "");
    }

    /// <paramref name="RotY"/>: the linked object's turn about the up axis (an anchor's facing).
    public sealed record Linked(string Actor, ulong Hash, string? Name, PresenceGate? Gate, float X, float Y, float Z, float RotY = 0);

    /// Short plain names for actors.
    public static class Character
    {
        /// "Npc_Hylia_Malon_Child" -> "Malon Child"; "Npc_Zora_Ruto_Child_001" -> "Ruto Child";
        /// "Npc_Gerudo_003_Adult" -> "Gerudo 003 Adult" (no name: the people and the number stay).
        public static string Short(string actor)
        {
            var p = actor.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
            // animals: the kind, then what tells it apart ("Animal_Cucco_KakarikoVillage_Adult" -> "Cucco (Kakariko Village Adult)")
            if (p.Count > 1 && p[0] == "Animal")
            {
                static string W(string x) => Text.CamelCase.Spaced(x, Text.CamelBreaks.LowerUpper);
                string kind = W(p[1]);
                return p.Count > 2 ? $"{kind} ({string.Join(" ", p.Skip(2).Select(W))})" : kind;
            }
            if (p.Count > 1 && p[0] is "Npc" or "Animal") p.RemoveAt(0);
            if (p.Count > 2 && !p[1].All(char.IsDigit) && p[1] is not ("Child" or "Adult"))
            {
                p.RemoveAt(0);
                p.RemoveAll(x => x.All(char.IsDigit));
            }
            return p.Count == 0 ? actor : string.Join(" ", p);
        }
    }

    /// The placements in one parsed scene file of the actors <paramref name="want"/> accepts.
    public static List<Placed> FromDoc(string scene, Dictionary<string, object?> doc, Func<string, bool> want)
    {
        var res = new List<Placed>();
        var actors = Banc.Actors(doc).ToList();
        var byHash = new Dictionary<ulong, Dictionary<string, object?>>();
        foreach (var a in actors) byHash.TryAdd(Banc.HashOf(a), a);
        var from = new Dictionary<ulong, List<Dictionary<string, object?>>>();
        foreach (var a in actors)
            foreach (var d in Banc.LinkTargets(a))
            {
                if (!from.TryGetValue(d, out var l)) from[d] = l = [];
                l.Add(a);
            }
        Linked L(Dictionary<string, object?> t) { var v = Banc.Vec(t.GetValueOrDefault("Translate")); var r = Banc.Vec(t.GetValueOrDefault("Rotate")); return new Linked(Banc.NameOf(t), Banc.HashOf(t), t.GetValueOrDefault("Name") as string, PresenceGate.Of(t), v[0], v[1], v[2], r[1]); }
        foreach (var a in actors)
        {
            string g = Banc.NameOf(a);
            if (g.Length == 0 || !want(g)) continue;
            ulong h = Banc.HashOf(a);
            var v = Banc.Vec(a.GetValueOrDefault("Translate")); var r = Banc.Vec(a.GetValueOrDefault("Rotate"));
            var links = Banc.LinkTargets(a).Select(d => byHash.GetValueOrDefault(d)).OfType<Dictionary<string, object?>>().Select(L).ToList();
            var linkedFrom = (from.GetValueOrDefault(h) ?? []).Select(L).ToList();
            var ai = Banc.AiReferences(doc, h).Select(x => x.Group.GetValueOrDefault("Logic") as string ?? "").Where(x => x.Length > 0).ToList();
            res.Add(new Placed(scene, h, g, a.GetValueOrDefault("Name") as string, v[0], v[1], v[2], r[1], Catalog.Byml.Float(a.GetValueOrDefault("MoveRadius")) ?? 0,
                PresenceGate.Of(a), links, linkedFrom, ai));
        }
        return res;
    }

    /// Characters worth listing: actors that stand at anchors (scheduled characters) or are named Npc_….
    public static bool IsCharacter(string actor) => actor.StartsWith("Npc_", StringComparison.Ordinal);

    /// Animals whose spots the Where page offers too ("Put this character" at a cow's or a cucco's spot): every cow
    /// (Animal_Cow, _LinkHouse, _GerudoValley, _GerudoFortress) and every cucco (Animal_Cucco_*, Animal_SuperCucco).
    /// Not characters: lists of characters (the Characters tab's regions, the Schedules list) don't get them.
    public static bool IsSpotAnimal(string actor) =>
        actor == "Animal_Cow" || actor.StartsWith("Animal_Cow_", StringComparison.Ordinal)
        || actor.StartsWith("Animal_Cucco", StringComparison.Ordinal) || actor == "Animal_SuperCucco";

    /// What a scan keeps: characters, and the animals whose spots are offered (<see cref="IsSpotAnimal"/>).
    public static bool IsListed(string actor) => IsCharacter(actor) || IsSpotAnimal(actor);

    // scanned scene files, by romfs path and the stamp of the bytes read (a mod's copy, or the game's): in memory only
    static readonly ConcurrentDictionary<(string Path, string Stamp), List<Placed>> Cache = new();

    /// Every character placement of every scene, as a mod has the scenes (its copies, else the game's); with
    /// <paramref name="animals"/>, the cows' and cuccos' too (<see cref="IsSpotAnimal"/>).
    /// <paramref name="staged"/>: scene documents edited but not written yet (they replace what is on disk). Reading
    /// the 159 scene files takes a few seconds the first time; the answer is kept in memory only (nothing is written).
    public static Dictionary<string, List<Placed>> ScanAll(Studio studio, string? modRoot = null, IReadOnlyDictionary<string, Dictionary<string, object?>>? staged = null, IProgress<string>? progress = null, bool animals = false)
    {
        var paths = Banc.Paths(studio);
        var bag = new ConcurrentBag<Placed>();
        int done = 0;
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, p =>
        {
            string scene = Banc.SceneOf(p);
            try
            {
                List<Placed> list;
                if (staged != null && staged.TryGetValue(scene, out var doc)) list = FromDoc(scene, doc, IsListed);
                else
                {
                    string stamp = ModdedRomfs.Stamp(studio, p, modRoot);
                    if (!Cache.TryGetValue((p, stamp), out list!))
                    {
                        var f = ModdedRomfs.Read(studio, p, modRoot);
                        list = f != null && BymlDoc.Parse(f.Plain) is Dictionary<string, object?> d ? FromDoc(scene, d, IsListed) : [];
                        Cache[(p, stamp)] = list;
                    }
                }
                foreach (var x in list) bag.Add(x);
            }
            catch { }
            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0) progress?.Report($"scenes: {n}/{paths.Count}");
        });
        return bag.Where(x => animals || IsCharacter(x.Actor)).GroupBy(x => x.Actor, StringComparer.Ordinal)
                  .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Scene, StringComparer.Ordinal).ThenBy(x => x.Hash).ToList(), StringComparer.Ordinal);
    }

    /// One schedule table and the placements whose spawn gate is its condition.
    public sealed record TablePlaces(ScheduleTable Table, IReadOnlyList<Placed> Placements)
    {
        public IEnumerable<string> Talks => Table.Events.SelectMany(e => new[] { e.TalkEvent, e.EventName, e.NearEvent }).OfType<string>().Select(EventHook.ShortEvent).Distinct();
    }

    /// Where a character can be: its schedule's tables (each with the placements gated by the table's flag), and the
    /// placements no table's flag gates (where it is decided by the placement alone).
    public sealed record Whereabouts(string Actor, CharacterSchedule? Schedule, IReadOnlyList<Placed> Placements, IReadOnlyList<TablePlaces> Tables, IReadOnlyList<Placed> Unmatched)
    {
        /// Plain text for the CLI and the tests: engine names in brackets.
        public string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{Actor} ({Character.Short(Actor)}): placed {Placements.Count} time(s) in {Placements.Select(p => p.Scene).Distinct().Count()} scene file(s)");
            foreach (var p in Placements)
            {
                sb.AppendLine($"  {p.Where}  [{p.Scene}, hash {p.Hash}{(p.InstanceName != null ? ", name " + p.InstanceName : "")}]");
                sb.AppendLine($"     at ({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##}), turned {p.RotY:0.###}; " + (p.Gate is { } g ? $"shows {g.Words} [Presence {g.Exact}]" : "always there [no Presence]"));
                if (p.Anchors.Any()) sb.AppendLine("     anchors: " + string.Join(", ", p.Anchors.Select(a => a.Name != null ? $"{a.Actor} \"{a.Name}\"" : a.Actor)));
                var other = p.Links.Where(l => !Banc.IsAnchor(l.Actor)).ToList();
                if (other.Count > 0) sb.AppendLine("     linked to: " + string.Join(", ", other.Select(l => l.Actor)));
                if (p.LinkedFrom.Count > 0) sb.AppendLine("     linked from: " + string.Join(", ", p.LinkedFrom.GroupBy(l => l.Actor).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key)));
                if (p.AiLogic.Count > 0) sb.AppendLine("     AI logic: " + string.Join(", ", p.AiLogic));
            }
            if (Schedule != null)
            {
                sb.AppendLine($"  schedule {Schedule.Name}: a later table whose condition holds wins over earlier ones; Default when none holds");
                foreach (var t in Tables)
                {
                    string where = t.Placements.Count > 0 ? "at " + string.Join(" and ", t.Placements.Select(p => p.Where)) : t.Table.Index < 0 ? "wherever the character is placed" : "no placement has this gate";
                    sb.AppendLine($"  [{t.Table.Key}] {t.Table.FriendlyLabel}  [{t.Table.Label}]  -> {where}");
                    var acts = t.Table.Entries.Select(e => e.Action).Distinct().ToList();
                    if (acts.Count > 0) sb.AppendLine("       actions: " + string.Join(", ", acts));
                    var talks = t.Talks.ToList();
                    if (talks.Count > 0) sb.AppendLine("       events: " + string.Join(", ", talks));
                }
            }
            else sb.AppendLine("  (no schedule file)");
            if (Unmatched.Count > 0 && Schedule != null)
                sb.AppendLine("  placements whose gate is no table's condition: " + string.Join(", ", Unmatched.Select(p => p.Where + (p.Gate != null ? $" [{p.Gate.Exact}]" : " [always]"))));
            return sb.ToString();
        }
    }

    public static Whereabouts Where(string actor, CharacterSchedule? schedule, IReadOnlyList<Placed> placements)
    {
        var tables = new List<TablePlaces>();
        var matched = new HashSet<Placed>();
        foreach (var t in schedule?.Tables ?? [])
        {
            var ps = placements.Where(p => p.Gate != null && p.Gate.Matches(t)).ToList();
            matched.UnionWith(ps);
            tables.Add(new TablePlaces(t, ps));
        }
        return new Whereabouts(actor, schedule, placements, tables, placements.Where(p => !matched.Contains(p)).ToList());
    }

    /// The anchors a schedule sends its character to, by name: AnchorActionN for ActionN, AnchorSleep for SleepN,
    /// AnchorGoBackHome; a step's AnchorInstanceName when it names one (the rule of <see cref="Placement.AnchorFor"/>).
    public static List<string> AnchorsUsed(CharacterSchedule s)
    {
        var res = new List<string>();
        foreach (var e in s.Tables.SelectMany(t => t.Entries))
        {
            string? name = e.AnchorInstanceName ?? e.Action switch
            {
                var a when a.StartsWith("Action", StringComparison.Ordinal) => "Anchor" + a,
                "GoBackHome" => "AnchorGoBackHome",
                var a when a.StartsWith("Sleep", StringComparison.Ordinal) => "AnchorSleep",
                _ => null,
            };
            if (name != null && !res.Contains(name)) res.Add(name);
        }
        return res;
    }
}
