using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Sound;

/// An NPC voice bank: Sound/Resource/NV_&lt;Char&gt;.bars.zs, or a per-language NV_&lt;lang&gt;_Custom_&lt;Char&gt;.bars.zs.
public sealed record VoiceBank(string CharacterId, string BankPath, string Prefix, string? Language, string How)
{
    /// "NV_Malon_Child", "NV_USen_Custom_Ruto_Child".
    public string Name => Path.GetFileName(BankPath).Split('.')[0];
}

/// One clip of a voice bank, with its category ("Angry", "Damage", "Falling_L", …; for one of Link's own cues, its
/// family: "SwordAttack_S"). <paramref name="BankPath"/>: the bank that holds it (null = the plan's source bank).
public sealed record VoiceClip(string Name, string Category, double Seconds, float Loudness, int Type, string? BankPath = null)
{
    public bool Streamed => Type == 3;
}

/// What one of the target's voice cues becomes (one of Link's, or of an NPC bank's). Source null = left vanilla (Reason
/// says why). The source clip may come from any bank (<see cref="VoiceClip.BankPath"/>), not only the plan's.
public sealed record VoiceCueChoice(string Cue, string Family, string? Group, double Seconds, float Loudness, VoiceClip? Source, string Reason);

public sealed class VoicePlan
{
    public required string Target { get; init; }                 // "Player_Child" / "Player_Adult", or an NPC bank "NV_Malon_Child"
    public required string BarsPath { get; init; }               // "Sound/Resource/Player_Child.bars.zs"
    public required VoiceBank Bank { get; init; }                // the source character's bank
    public required string Language { get; init; }
    public List<VoiceCueChoice> Cues { get; } = [];
    /// Plain notes for the user ("only the USen bank of Saria's voice is changed").
    public List<string> Notes { get; } = [];
    public IEnumerable<VoiceCueChoice> Replaced => Cues.Where(c => c.Source != null);
    public IEnumerable<VoiceCueChoice> LeftVanilla => Cues.Where(c => c.Source == null);
    /// The target's vanilla bank (Link's, or the NPC's own NV_ bank).
    internal AudioBars LinkBars { get; init; } = null!;
    internal AudioBars SourceBars { get; init; } = null!;

    readonly Dictionary<string, Dictionary<string, BarsEntry>> _entries = new(StringComparer.Ordinal);

    /// The vanilla entry of a source clip, from whichever bank holds it (read from the game once per bank).
    internal BarsEntry SourceEntry(Studio studio, VoiceClip clip)
    {
        string path = clip.BankPath ?? Bank.BankPath;
        lock (_entries)
        {
            if (!_entries.TryGetValue(path, out var byName))
            {
                AudioBars bars;
                if (path == Bank.BankPath) bars = SourceBars;
                else if (path == BarsPath) bars = LinkBars;
                else bars = VoiceSwap.GameBank(studio, path);
                _entries[path] = byName = bars.Entries.GroupBy(e => e.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            }
            return byName.TryGetValue(clip.Name, out var e) ? e : throw new InvalidDataException($"{clip.Name} isn't in {path}.");
        }
    }

    /// One line per Link cue: cue, duration, group, chosen clip, reason.
    public string Table()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Target} <- {Bank.Name} ({Bank.How})");
        sb.AppendLine($"{"Link cue",-46} {"dur",5}  {"group",-12} {"source clip",-44} {"dur",5}  reason");
        foreach (var c in Cues)
            sb.AppendLine($"{c.Cue,-46} {c.Seconds,5:F2}  {c.Group ?? "-",-12} {c.Source?.Name ?? "(vanilla)",-44} {(c.Source != null ? c.Source.Seconds.ToString("F2") : ""),5}  {c.Reason}");
        return sb.ToString();
    }

    /// "212 cues replaced (AttackS 40, Damage 30, …); 113 left vanilla: …".
    public string Summary()
    {
        var by = Replaced.GroupBy(c => c.Group!).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}");
        var noMatch = LeftVanilla.Where(c => c.Group is not null and not "Idle").Select(c => c.Family).Distinct().ToList();
        string s = $"{Replaced.Count()} of {Cues.Count} {Target} voice cues replaced from {Bank.Name} ({string.Join(", ", by)})";
        int kept = LeftVanilla.Count();
        if (kept > 0)
        {
            int dm = LeftVanilla.Count(c => c.Group == null && c.Reason.StartsWith("cutscene")), idle = LeftVanilla.Count(c => c.Group == "Idle");
            int other = LeftVanilla.Count(c => c.Group == null) - dm;
            s += $"; {kept} left vanilla ({dm} cutscene, {idle} idle, {other} item/other";
            if (noMatch.Count > 0) s += $", {LeftVanilla.Count(c => c.Group is not null and not "Idle")} with no matching clip: {string.Join(", ", noMatch.Select(Short))}";
            s += ")";
        }
        return s + ".";
    }

    static string Short(string family) => Regex.Replace(family, "^Vo_Pl(Child|Adult)_", "");
}

public sealed class VoiceSwapResult
{
    public List<string> Written { get; } = [];      // romfs paths
    public List<string> Removed { get; } = [];      // romfs paths of the previous voice swap no longer needed (backed up)
    public int Replaced { get; set; }
    public long BarsSize { get; set; }
}

/// Puts another character's voice on Link: each of Link's voice cues (Vo_PlChild_* / Vo_PlAdult_*, inside
/// Player_Child/Player_Adult.bars) gets the closest clip from the character's NPC voice bank, by category, then
/// duration, then loudness. Link's cue names, CRCs, order and variant counts stay; cutscene (Dm_) cues stay vanilla.
public static class VoiceSwap
{
    public const string DefaultLanguage = "USen";
    const string Res = "Sound/Resource/";

    /// The Link bank a target model uses, or null when voice swapping isn't supported for it.
    public static string? TargetBank(string targetModelId) => ModelId(targetModelId) switch
    {
        "Player_Child" => "Player_Child",
        "Player_Adult" => "Player_Adult",
        _ => null,
    };

    /// Whose voice a bank is, in the app's house names (Text/NameRules, through VoiceNames): "NV_Malon_Child" ->
    /// "Young Malon", "Player_Adult" -> "Adult Link". One rule for every tab.
    public static string VoiceName(string bankName) => VoiceNames.Voice(bankName);

    /// "Model/Npc_X.Npc_X.bfres.zs" -> "Npc_X"; ids pass through.
    public static string ModelId(string idOrPath)
    {
        if (!idOrPath.Contains('/') && !idOrPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase)) return idOrPath;
        var parts = Path.GetFileName(idOrPath).Split('.');
        return parts.Length >= 3 ? parts[1] : parts[0];
    }

    // ------------------------------------------------------------------ finding the voice bank

    /// The NPC voice bank of a catalog character (Npc_Hylia_WC_Malon_Child, Npc_Zora_ZU_Ruto_Child): the actor pack's
    /// Component/VoiceParam (VoiceTypeInfoBgymlPath names the voice type), else a name match against the NV_ banks.
    /// Per-language banks (NV_&lt;lang&gt;_Custom_X) use <paramref name="language"/>, then USen, then any language.
    public static VoiceBank? VoiceBankFor(Studio studio, string characterModelId, string language = DefaultLanguage, IEnumerable<string>? actorNames = null)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump (.nup) in Settings first.");
        string id = ModelId(characterModelId);
        var banks = van.Paths.Where(p => p.StartsWith(Res + "NV_", StringComparison.Ordinal) && p.EndsWith(".bars.zs", StringComparison.Ordinal) && !p.Contains("/Stream/"))
                             .ToHashSet(StringComparer.Ordinal);

        // 1) actor pack -> VoiceParam -> VoiceTypeInfo name
        var actors = new List<string>();
        if (actorNames != null) actors.AddRange(actorNames);
        actors.Add(id);
        var m = Regex.Match(id, "^(Npc_[A-Za-z]+)_[A-Z]{2}_(.+)$");          // Npc_Hylia_WC_Malon_Child -> Npc_Hylia_Malon_Child
        if (m.Success) actors.Add(m.Groups[1].Value + "_" + m.Groups[2].Value);
        string tail = m.Success ? m.Groups[2].Value : id;
        // numbered actor variants (Npc_Zora_Ruto_Child_001)
        foreach (var stem in actors.ToList())
            actors.AddRange(van.Paths.Where(p => p.StartsWith($"Pack/Actor/{stem}_", StringComparison.Ordinal) && p.EndsWith(".pack.zs", StringComparison.Ordinal))
                                     .Select(p => p["Pack/Actor/".Length..^".pack.zs".Length])
                                     .Where(n => Regex.IsMatch(n[(stem.Length + 1)..], @"^\d+$")).OrderBy(n => n, StringComparer.Ordinal));
        foreach (var a in actors.Distinct())
        {
            string pack = $"Pack/Actor/{a}.pack.zs";
            if (!van.Exists(pack)) continue;
            string? voice;
            try { voice = VoiceTypeFromPack(studio.Game.Decompress(van.Read(pack)!, pack), a); }
            catch { voice = null; }
            if (voice != null && BankFromVoiceType(banks, voice, language) is { } hit)
                return new VoiceBank(id, hit.Path, hit.Name + "_", hit.Lang, $"{a} VoiceParam -> {voice}");
        }

        // 2) name heuristic: the longest trailing part of the id that names a bank (Ruto_Child, Malon_Child, Mido)
        var tokens = tail.Split('_');
        string[] generic = ["Child", "Adult", "Boy", "Girl", "Man", "Woman", "Default"];
        for (int k = tokens.Length; k >= 1; k--)
        {
            string cand = string.Join("_", tokens[^k..]);
            if (k == 1 && generic.Contains(cand)) continue;
            if (BankFromVoiceType(banks, cand, language) is { } hit) return new VoiceBank(id, hit.Path, hit.Name + "_", hit.Lang, $"name match \"{cand}\"");
            if (BankFromVoiceType(banks, "Custom_" + cand, language) is { } hit2) return new VoiceBank(id, hit2.Path, hit2.Name + "_", hit2.Lang, $"name match \"{cand}\"");
        }
        return null;
    }

    internal static (string Path, string Name, string? Lang)? BankFromVoiceType(HashSet<string> banks, string voice, string language)
    {
        if (!voice.StartsWith("Custom_", StringComparison.Ordinal))
        {
            string p = $"{Res}NV_{voice}.bars.zs";
            if (banks.Contains(p)) return (p, $"NV_{voice}", null);
        }
        string v = voice.StartsWith("Custom_", StringComparison.Ordinal) ? voice : "Custom_" + voice;
        foreach (var lang in new[] { language, DefaultLanguage })
        {
            string p = $"{Res}NV_{lang}_{v}.bars.zs";
            if (banks.Contains(p)) return (p, $"NV_{lang}_{v}", lang);
        }
        var any = banks.Where(b => Regex.IsMatch(b, $"^{Regex.Escape(Res)}NV_[A-Z]{{2}}[a-z]{{2}}_{Regex.Escape(v)}\\.bars\\.zs$")).OrderBy(b => b).FirstOrDefault();
        if (any != null) { string n = Path.GetFileName(any).Split('.')[0]; return (any, n, n.Split('_')[1]); }
        return null;
    }

    /// Reads an actor pack's VoiceParam: "Voice/VoiceTypeInfo/Malon_Child.game__sound__VoiceTypeInfo.bgyml" -> "Malon_Child".
    internal static string? VoiceTypeFromPack(byte[] plainSarc, string actor)
    {
        var files = GameSarc.Read(plainSarc);
        static string Norm(string r)
        {
            r = r.TrimStart('?');
            if (r.StartsWith("Work/", StringComparison.Ordinal)) r = r[5..];
            if (r.EndsWith(".gyml", StringComparison.Ordinal) && !r.EndsWith(".bgyml", StringComparison.Ordinal)) r = r[..^5] + ".bgyml";
            return r;
        }
        Dictionary<string, object?>? Load(string path) => files.TryGetValue(Norm(path), out var b) && Containers.GameByml.IsByml(b) ? Byml.AsDict(Containers.GameByml.ParsePlain(b)) : null;

        // the actor's VoiceParam reference, following $parent
        string? voiceRef = null;
        string? cur = $"Actor/{actor}.engine__actor__ActorParam.bgyml";
        for (int depth = 0; cur != null && voiceRef == null && depth < 16; depth++)
        {
            var doc = Load(cur);
            if (doc == null) break;
            if (Byml.AsDict(doc.GetValueOrDefault("Components")) is { } comps)
                voiceRef = comps.Values.OfType<string>().FirstOrDefault(v => v.Contains("/VoiceParam/", StringComparison.Ordinal) && v.Length > 1);
            cur = doc.Str("$parent");
        }
        var candidates = new List<string>();
        if (voiceRef != null) candidates.Add(Norm(voiceRef));
        candidates.AddRange(files.Keys.Where(k => k.StartsWith("Component/VoiceParam/", StringComparison.Ordinal)).OrderByDescending(k => k.Contains(actor, StringComparison.Ordinal)));
        foreach (var c in candidates)
        {
            var vp = Load(c);
            var path = vp?.Str("VoiceTypeInfoBgymlPath");
            if (string.IsNullOrEmpty(path)) continue;
            return Path.GetFileName(path).Split('.')[0];
        }
        return null;
    }

    // ------------------------------------------------------------------ matching

    /// Category priority tiers per group of Link cues (from the research table). A tier lists categories of equal rank.
    internal static readonly Dictionary<string, string[][]> Tiers = new()
    {
        ["AttackS"] = [["AttackS", "WeaponSwingS"], ["Angry"], ["SurpriseS"]],
        ["AttackL"] = [["AttackL", "AngryL", "AngryM", "GoMad"], ["Angry"], ["SurpriseL"]],
        ["Throw"] = [["Throw", "ThrownR"], ["Angry"], ["SurpriseS"]],
        ["DamageS"] = [["Damage"], ["Painful"], ["Collide"], ["SurpriseS", "SurpriseM"]],
        ["DamageL"] = [["Damage"], ["Painful"], ["Scream"], ["SurpriseL"], ["Scare"]],
        ["Death"] = [["Die", "Down", "Unconscious"], ["Sad"], ["Painful"], ["Scare"]],
        ["Fall"] = [["Falling_L", "Falling"], ["Scream"], ["Scare"], ["SurpriseL"]],
        ["Jump"] = [["Jump"], ["JumpEd"], ["SurpriseS"], ["Notice"]],
        ["Effort"] = [["Painful"], ["Sigh"], ["SurpriseS"], ["Ease"]],
        ["Guard"] = [["Guard"], ["Collide"], ["SurpriseS"]],
        ["Breath"] = [["Tired", "Sigh"], ["Ease"], ["Sleep"]],
        ["Happy"] = [["Happy"], ["LaughS"], ["Impressed"], ["Notice"]],
        ["Surprised"] = [["SurpriseM"], ["SurpriseS"]],
        ["Stretch"] = [["Stretch"], ["Wakep"], ["Ease"]],
        ["Talk"] = [["TalkPositive"], ["Greeting"], ["Reply"]],
        ["Call"] = [["CallFar"], ["Greeting"]],
        ["MagicCharge"] = [["Spell", "AttackCharge"], ["Angry"]],
        ["MagicShoot"] = [["Spell", "AttackShot"], ["Angry"]],
        ["Horse"] = [["CallOut", "Yell"], ["Angry"], ["Notice"]],
        ["Sad"] = [["Sad"], ["Sigh"], ["Think"]],
        ["Idle"] = [],   // Wait_xx: only by an obvious name (none are named today), else vanilla
    };

    /// Link cue family (without "Vo_PlChild_" and the variant number) -> group. First match wins; no match = vanilla.
    static readonly (Regex Family, string Group)[] Rules =
    [
        (new("^(BigSwordAttack_.*|SwordAttack_[MB]|BS_JumpAttack|H_JumpAttack|JumpAttack|RotaryCut_.*|Sword_O|Hammer)$"), "AttackL"),
        (new("^(SwordAttack_S|Swing|SideStep|RollAttack|ThrowingNuts)$"), "AttackS"),
        (new("^(ThrowingBom|Boomerang.*|SilverGlove_Throw|HookShot)$"), "Throw"),
        (new("^(Damage_B|LandingDamage|FireDamage_L|ElectricDamage_L|Lava.*Damage|AntlionDamage|PoisonDamage|DrinkDamage)$"), "DamageL"),
        (new("^(Damage_[SM]|IceDamage|FireDamage_S|ElectricDamage_S|RollAttackDamage_.*|Shield_S)$"), "DamageS"),
        (new("^(Death|WaterDeath)$"), "Death"),
        (new("^(FallingScream.*|FallSuddenly|GrabFall|Flail|WallMasterReturn_Scream)$"), "Fall"),
        (new("^(Jump_[SB]|BackFlip|ClimbJump|JumpCliffs|GrabJump|Diving|HorseJumpoff)$"), "Jump"),
        (new("^(lifting.*|Push|Plug|Climb|ClimbSt|ReachingTop|SilverGlove_LiftUp.*|StandDesperately|DyingStandup|Emerge|Crawling.*|TresureBox_B_BoxClimb)$"), "Effort"),
        (new("^(Shield_B|NormalBlock)$"), "Guard"),
        (new("^(HeavyBbreathing|DrinkBreath|EscapedBreath|SleepingBreath)$"), "Breath"),
        (new("^(TreasureBox.*|TresureBox.*|Satisfaction|BottleDrinkEd)$"), "Happy"),
        (new("^Surprised$"), "Surprised"),
        (new("^(Stretching|WakeUp|StandUp)$"), "Stretch"),
        (new("^(Nod|Npc_Dream_FirstTalk.*)$"), "Talk"),
        (new("^WaveArms$"), "Call"),
        (new("^(DinsFire|FaroresWind|NayrsLove).*Charge$"), "MagicCharge"),
        (new("^(DinsFire|FaroresWind|NayrsLove).*Shoot$"), "MagicShoot"),
        (new("^Horse(GetOff|Getoff|Ride|Spurs.*)$"), "Horse"),
        (new("^(ZeroTool|ZeroBullet|ZeroMasterSword|StickBurnsOut)$"), "Sad"),
        (new("^Wait(_\\d+)?$"), "Idle"),
    ];

    /// Idle cues get a clip only when their name says what they are.
    internal static readonly (string Keyword, string Category)[] IdleNames =
        [("Sneeze", "Sneeze"), ("Shiver", "Shivering"), ("Hum", "Humming"), ("Think", "Think"), ("Ease", "Ease"), ("Yawn", "Ease")];

    static readonly Regex VariantSuffix = new(@"_?\d+(_alt)?_?$");

    public static string FamilyOf(string cue) => VariantSuffix.Replace(cue, "");

    internal static string? GroupOf(string shortFamily) => Rules.FirstOrDefault(r => r.Family.IsMatch(shortFamily)).Group;

    internal static bool CategoryIs(string category, string want) =>
        category == want || category.EndsWith("_" + want, StringComparison.Ordinal);   // "Kotake_Damage" counts as Damage

    /// Builds the mapping for putting <paramref name="sourceCharacterId"/>'s voice on <paramref name="targetModelId"/>.
    public static VoicePlan Plan(Studio studio, string sourceCharacterId, string targetModelId, string language = DefaultLanguage, IEnumerable<string>? actorNames = null)
    {
        string target = TargetBank(targetModelId) ?? throw new NotSupportedException(
            $"Voice replacement works for Young Link (Player_Child) and Adult Link (Player_Adult) only, not {ModelId(targetModelId)}.");
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump (.nup) in Settings first.");
        var bank = VoiceBankFor(studio, sourceCharacterId, language, actorNames)
                   ?? throw new InvalidOperationException($"No NPC voice bank found for {ModelId(sourceCharacterId)}.");
        string barsPath = $"{Res}{target}.bars.zs";
        var link = GameBank(studio, barsPath);
        var srcBars = GameBank(studio, bank.BankPath);

        var clips = GameplayClips(van, srcBars, bank.Prefix, bank.BankPath);

        string pfx = target == "Player_Child" ? "Vo_PlChild_" : "Vo_PlAdult_";
        var plan = new VoicePlan { Target = target, BarsPath = barsPath, Bank = bank, Language = bank.Language ?? language, LinkBars = link, SourceBars = srcBars };
        var cues = link.Entries.Where(e => e.Name.StartsWith(pfx, StringComparison.Ordinal) && e.Bwav != null).ToList();
        foreach (var fam in cues.GroupBy(e => FamilyOf(e.Name)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string shortFam = fam.Key[pfx.Length..];
            var members = fam.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
            void Keep(string? group, string reason) { foreach (var e in members) plan.Cues.Add(new(e.Name, fam.Key, group, e.Seconds, e.Loudness, null, reason)); }

            if (shortFam.StartsWith("Dm_", StringComparison.Ordinal)) { Keep(null, "cutscene cue (kept vanilla)"); continue; }
            string? group = GroupOf(shortFam);
            if (group == null) { Keep(null, "not a matched voice family (kept vanilla)"); continue; }

            string[][] tiers = Tiers[group];
            if (group == "Idle")
            {
                var named = IdleNames.FirstOrDefault(k => shortFam.Contains(k.Keyword, StringComparison.OrdinalIgnoreCase));
                if (named.Category == null) { Keep(group, "idle cue with no descriptive name (kept vanilla)"); continue; }
                tiers = [[named.Category]];
            }
            // first tier with any clip
            List<VoiceClip>? pool = null; int tierNo = 0;
            for (int t = 0; t < tiers.Length && pool == null; t++)
            {
                var hit = clips.Where(c => tiers[t].Any(w => CategoryIs(c.Category, w))).ToList();
                if (hit.Count > 0) { pool = hit; tierNo = t; }
            }
            if (pool == null) { Keep(group, $"no {string.Join("/", tiers.SelectMany(x => x))} clip in {bank.Name} (kept vanilla)"); continue; }

            // per cue: best duration/loudness fit, with a cost on reuse so numbered variants cycle through the clips
            var uses = pool.ToDictionary(c => c.Name, _ => 0);
            foreach (var e in members)
            {
                var best = pool.OrderBy(c => Score(c, e.Seconds, e.Loudness) + 0.35 * uses[c.Name]).ThenBy(c => c.Name, StringComparer.Ordinal).First();
                uses[best.Name]++;
                string why = (tierNo == 0 ? "" : $"fallback {tierNo + 1}: ") + $"{best.Category}, {best.Seconds:F2}s for {e.Seconds:F2}s";
                plan.Cues.Add(new(e.Name, fam.Key, group, e.Seconds, e.Loudness, best, why));
            }
        }
        plan.Cues.Sort((a, b) => string.CompareOrdinal(a.Cue, b.Cue));
        return plan;
    }

    /// Cutscene and scripted lines of an NPC bank (Dm_…, …_Sp, Npc_…): never offered, never replaced.
    internal static bool IsCutsceneCategory(string cat) =>
        cat.StartsWith("Dm_", StringComparison.Ordinal) || cat.EndsWith("_Sp", StringComparison.Ordinal) || cat.StartsWith("Npc_", StringComparison.Ordinal);

    /// "NV_Malon_Child_LaughL02" -> "LaughL" (the bank's prefix and the take number off).
    internal static string CategoryOf(string cue, string prefix) =>
        Regex.Replace(cue.StartsWith(prefix, StringComparison.Ordinal) ? cue[prefix.Length..] : cue, @"\d+$", "");

    /// The gameplay clips of an NPC bank: mono, embedded or streamed (with its stream file present), no cutscene lines.
    /// <paramref name="needStream"/> false: a streamed clip counts even when its stream file is missing (the target side).
    internal static List<VoiceClip> GameplayClips(Mods.VanillaStore van, AudioBars bars, string prefix, string bankPath, bool needStream = true)
    {
        var clips = new List<VoiceClip>();
        foreach (var e in bars.Entries)
        {
            if (e.Info is not { Channels: 1 } || e.Type is not (2 or 3)) continue;
            string cat = CategoryOf(e.Name, prefix);
            if (IsCutsceneCategory(cat)) continue;   // cutscene / scripted lines
            if (needStream && e.Type == 3 && !van.Exists($"{Res}Stream/{e.Name}.bwav")) continue;
            clips.Add(new VoiceClip(e.Name, cat, e.Seconds, e.Loudness, e.Type, bankPath));
        }
        return clips;
    }

    /// Fallbacks for an NPC voice category the source character doesn't have, best first (VoiceSwap's Link tiers where
    /// they fit). Empty: none (the take keeps its own sound).
    internal static string[][] NpcTiers(string category)
    {
        foreach (var (re, tiers) in NpcFallbacks.Value)
            if (re.IsMatch(category)) return tiers;
        return [];
    }

    static readonly Lazy<(Regex Category, string[][] Tiers)[]> NpcFallbacks = new(() =>
    [
        (new("^(Surprise[SML]|PanicSurprise)$"), [["SurpriseM", "SurpriseS", "SurpriseL", "PanicSurprise"], ["Notice"]]),
        (new("^(Laugh[SML]?|HappyL)$"), [["LaughS", "LaughL", "LaughM", "HappyL"], ["Happy"]]),
        (new("^TalkPositive"), [["TalkPositive"], ["Greeting", "Chatting", "Reply"], ["Happy"]]),
        (new("^(Greeting|Reply|Chatting)$"), [["Greeting", "Reply", "Chatting"], ["TalkPositive"]]),
        (new("^(QuestionNormal|Question)$"), [["QuestionNormal", "Question"], ["Think"]]),
        (new("^(CallFar|CallOut|Command|Yell)$"), [["CallFar", "CallOut", "Yell"], ["Greeting"], ["Angry"]]),
        (new("^(Painful|Damage|Scream|Collide)$|_Damage$|Scream$"), Tiers["DamageL"]),
        (new("^(Unconscious|FriendUnconscious|Die|Down)$"), Tiers["Death"]),
        (new("^Falling(_L)?$"), Tiers["Fall"]),
        (new("^Jump(Ed)?$"), Tiers["Jump"]),
        (new("^Guard$"), Tiers["Guard"]),
        (new("^(WeaponSwingS|AttackS)$"), Tiers["AttackS"]),
        (new("^(AttackL|AngryL|AngryM|GoMad)$"), Tiers["AttackL"]),
        (new("^Angry$"), [["AngryL", "AngryM", "GoMad"], ["SurpriseS"]]),
        (new("^Sad$"), [["Sigh"], ["Think"]]),
        (new("^Sigh$"), [["Sad"], ["Ease"]]),
        (new("^Happy$"), Tiers["Happy"]),
        (new("^(Scare|Shivering)$"), [["Scare", "Shivering"], ["SurpriseL"], ["Painful"]]),
        (new("^(Sleep|Tired)$"), Tiers["Breath"]),
        (new("^(Wakep|Stretch)$"), Tiers["Stretch"]),
        (new("^Think$"), [["QuestionNormal", "Question"], ["Sigh"]]),
        (new("^Notice$"), [["SurpriseS"], ["Greeting"]]),
        (new("^Ease$"), [["Sigh"], ["Happy"]]),
        (new("^Humming$"), [["Happy"], ["LaughS"]]),
        (new("^Run$"), Tiers["Effort"]),
    ]);

    /// Builds the mapping for putting <paramref name="sourceCharacterId"/>'s voice on an NPC's own voice bank
    /// (NV_&lt;Type&gt; of <paramref name="targetActorOrModel"/>, found the way <see cref="VoiceBankFor"/> finds one).
    /// Each gameplay cue of the target gets the source's clips of the same category, by name and cycling
    /// (Malon's Angry00, Angry01 &lt;- Saria's Angry00, Angry01), else a fallback category (<see cref="NpcTiers"/>) by
    /// duration, else it keeps its own sound; cutscene lines stay. For a per-language (Custom) target the bank of
    /// <paramref name="language"/> is the one written (a note says so). The bank is shared by every actor of the type.
    public static VoicePlan PlanNpc(Studio studio, string sourceCharacterId, string targetActorOrModel, string language = DefaultLanguage, IEnumerable<string>? actorNames = null)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump (.nup) in Settings first.");
        var tgt = VoiceBankFor(studio, targetActorOrModel, language)
                  ?? throw new InvalidOperationException($"No NPC voice bank found for {ModelId(targetActorOrModel)}.");
        var bank = VoiceBankFor(studio, sourceCharacterId, language, actorNames)
                   ?? throw new InvalidOperationException($"No NPC voice bank found for {ModelId(sourceCharacterId)}.");
        var tbars = GameBank(studio, tgt.BankPath);
        var srcBars = bank.BankPath == tgt.BankPath ? tbars : GameBank(studio, bank.BankPath);
        var clips = GameplayClips(van, srcBars, bank.Prefix, bank.BankPath);
        var plan = new VoicePlan { Target = tgt.Name, BarsPath = tgt.BankPath, Bank = bank, Language = bank.Language ?? language, LinkBars = tbars, SourceBars = srcBars };
        if (tgt.Language != null)
            plan.Notes.Add($"{VoiceName(tgt.Name)}'s voice has a bank per language: only the {tgt.Language} one ({tgt.Name}) is changed, so the game in another language keeps the original voice.");

        var gameplay = GameplayClips(van, tbars, tgt.Prefix, tgt.BankPath, needStream: false);
        var isGameplay = gameplay.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var e in tbars.Entries.Where(e => !isGameplay.Contains(e.Name)))
            plan.Cues.Add(new(e.Name, tgt.Prefix + CategoryOf(e.Name, tgt.Prefix), null, e.Seconds, e.Loudness, null, "cutscene line or not a voice clip (kept vanilla)"));

        foreach (var cat in gameplay.GroupBy(c => c.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string fam = tgt.Prefix + cat.Key;
            var members = cat.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            var same = clips.Where(c => c.Category == cat.Key).ToList();
            if (same.Count == 0) same = clips.Where(c => CategoryIs(c.Category, cat.Key)).ToList();
            same.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            if (same.Count > 0)
            {
                for (int i = 0; i < members.Count; i++)
                    plan.Cues.Add(new(members[i].Name, fam, cat.Key, members[i].Seconds, members[i].Loudness, same[i % same.Count], $"{cat.Key}, by name"));
                continue;
            }
            var tiers = NpcTiers(cat.Key);
            List<VoiceClip>? pool = null; int tierNo = 0;
            for (int t = 0; t < tiers.Length && pool == null; t++)
            {
                var hit = clips.Where(c => tiers[t].Any(w => CategoryIs(c.Category, w))).ToList();
                if (hit.Count > 0) { pool = hit; tierNo = t; }
            }
            if (pool == null)
            {
                foreach (var c in members) plan.Cues.Add(new(c.Name, fam, cat.Key, c.Seconds, c.Loudness, null, $"no {cat.Key} clip in {bank.Name} (kept vanilla)"));
                continue;
            }
            var uses = pool.ToDictionary(c => c.Name, _ => 0);
            foreach (var c in members)
            {
                var best = pool.OrderBy(p => Score(p, c.Seconds, c.Loudness) + 0.35 * uses[p.Name]).ThenBy(p => p.Name, StringComparer.Ordinal).First();
                uses[best.Name]++;
                plan.Cues.Add(new(c.Name, fam, cat.Key, c.Seconds, c.Loudness, best, $"fallback {tierNo + 1}: {best.Category}, {best.Seconds:F2}s for {c.Seconds:F2}s"));
            }
        }
        plan.Cues.Sort((a, b) => string.CompareOrdinal(a.Cue, b.Cue));
        return plan;
    }

    /// Lower is better: |ln(src/link)| duration distance, a penalty for clips over twice as long, a preference for the
    /// shortest clip on short grunts, and a small loudness term.
    internal static double Score(VoiceClip c, double linkSec, float linkLoud)
    {
        double ls = Math.Max(linkSec, 0.05), ss = Math.Max(c.Seconds, 0.05);
        double s = Math.Abs(Math.Log(ss / ls));
        if (ss > 2 * ls) s += 1.0 + 0.5 * (ss / ls - 2);
        if (ls < 0.35) s += 0.8 * ss;
        if (float.IsFinite(c.Loudness) && float.IsFinite(linkLoud)) s += 0.01 * Math.Abs(c.Loudness - linkLoud);
        return s;
    }

    // ------------------------------------------------------------------ writing

    /// The game's bank at <paramref name="bankPath"/>, read with the one reader (<see cref="AudioBars"/>).
    /// Read-only: the parsed bank is one of the kept ones (<see cref="GameBanks"/>), shared with whoever asks next (it
    /// was unpacked and parsed again at every call).
    internal static AudioBars GameBank(Studio studio, string bankPath) => GameBanks.Source(studio, bankPath);

    /// Writes the target bank (Link's, or an NPC's NV_ bank; and the stream files for streamed clips) into
    /// <paramref name="modRomfs"/> through <see cref="SoundBanks.Build"/>: the game's bank, then these takes, then the
    /// audio editor's sounds already in the mod (a cue the audio editor changed keeps its sound). Anything overwritten
    /// is backed up. The takes are kept in &lt;mod&gt;/.voice-applied.json (so the audio editor can put a take back when it
    /// lets go of a cue) and the files in &lt;mod&gt;/.imports.json under "voice:&lt;Target&gt;" (leftovers of the previous voice
    /// swap for the target are backed up and removed). The target's names, CRCs and order stay; each take gets its
    /// source clip's BWAV verbatim, from whichever bank the clip is in, and a streamed clip's stream file under the
    /// target cue's name.
    /// The mod's banks are held for the length of the call (<see cref="ModSoundBanks"/>: one writer per mod); the
    /// window's voice swap asks about the Audio tab's sounds first and hands the module its answer.
    public static VoiceSwapResult Apply(Studio studio, VoicePlan plan, string modRomfs)
    {
        if (!plan.Replaced.Any())
            throw new InvalidOperationException(plan.Target.StartsWith("Player_", StringComparison.Ordinal)
                ? $"{plan.Bank.Name} has no clips usable for Link's voice (only cutscene lines or nothing matching); nothing written."
                : $"No clip chosen for any of {plan.Target}'s cues; nothing written.");
        using var banks = ModSoundBanks.Open(ModRootOf(modRomfs));
        return banks.Voice(studio, plan, VoiceName(plan.Bank.Name)).Commit().Voice!;
    }

    /// What a target cue plays with a source clip: the target's AMTA with the source's type and loudness
    /// (<see cref="ReplacedAmta"/>), the source's BWAV verbatim, and for a streamed clip its stream file from the game.
    internal static BankTake Take(Studio studio, BarsEntry target, BarsEntry source, string sourceBank)
    {
        if (source.Bwav == null || source.Info is not { Channels: 1 }) throw new InvalidDataException($"{source.Name} isn't a mono voice clip.");
        byte[]? stream = null;
        if (source.Type == 3)
        {
            string sp = SoundBanks.StreamPath(source.Name);
            stream = studio.Vanilla!.Read(sp) ?? throw new FileNotFoundException(sp + " isn't in the game dump.");
            if (BwavInfo.Read(stream)?.Crc != source.Info!.Crc) throw new InvalidDataException($"{sp}: CRC doesn't match the prefetch in {sourceBank}");
        }
        return new BankTake(ReplacedAmta(target, source), source.Bwav, stream);
    }

    /// The same layer inside one change (<see cref="BankReads"/>): the target's bank and the takes' source banks come
    /// from the change's reads, each unpacked once. A record file that is there but can't be read stops the change
    /// (<see cref="VoiceApplied.ForWrite"/>): rebuilt without it, the bank would lose the voice with no record of it.
    internal static Dictionary<string, BankTake> LayerInMod(BankReads reads, string modRoot, string bankPath)
    {
        var studio = reads.Studio;
        var layer = new Dictionary<string, BankTake>(StringComparer.Ordinal);
        foreach (var (_, set) in VoiceApplied.ForWrite(modRoot))
        {
            if (!string.Equals(set.Bank, bankPath, StringComparison.Ordinal) || set.Takes.Count == 0) continue;
            var game = reads.Game(bankPath).ByName;
            var sources = new Dictionary<string, Dictionary<string, BarsEntry>>(StringComparer.Ordinal);
            foreach (var (cue, from) in set.Takes)
            {
                int bar = from.IndexOf('|');
                if (bar <= 0 || !game.TryGetValue(cue, out var target)) continue;
                string srcBank = from[..bar], clip = from[(bar + 1)..];
                try
                {
                    if (!sources.TryGetValue(srcBank, out var byName)) sources[srcBank] = byName = SoundBanks.ByName(reads.Source(srcBank));
                    if (byName.TryGetValue(clip, out var src)) layer[cue] = Take(studio, target, src, srcBank);
                }
                catch (Exception e) when (e is IOException or InvalidDataException) { }   // a clip this dump doesn't have: the cue stays as it is
            }
        }
        return layer;
    }

    /// Re-reads what <see cref="Apply"/> wrote and checks it: every target cue is still there (same order, CRCs), each
    /// take holds its source clip's BWAV (from whichever bank), and each streamed clip's prefetch CRC equals its stream
    /// file's. A cue the audio editor changed plays the audio editor's sound (that is its own check). Returns problems.
    public static List<string> Check(Studio studio, VoicePlan plan, string modRomfs)
    {
        var problems = new List<string>();
        string Full(string rel) => Path.Combine(modRomfs, rel.Replace('/', Path.DirectorySeparatorChar));
        var bars = AudioBars.Parse(studio.Game.Decompress(File.ReadAllBytes(Full(plan.BarsPath)), plan.BarsPath));
        if (bars.Entries.Count != plan.LinkBars.Entries.Count) problems.Add($"entry count {bars.Entries.Count} != vanilla {plan.LinkBars.Entries.Count}");
        for (int i = 0; i < Math.Min(bars.Entries.Count, plan.LinkBars.Entries.Count); i++)
        {
            var a = bars.Entries[i]; var v = plan.LinkBars.Entries[i];
            if (a.Name != v.Name || a.Crc != v.Crc) problems.Add($"entry {i}: {a.Name}/{a.Crc:X8} != vanilla {v.Name}/{v.Crc:X8}");
            if (BinaryPrimitives.ReadUInt32LittleEndian(a.Amta.AsSpan(0x28)) != v.Crc) problems.Add($"{a.Name}: AMTA CRC changed");
        }
        var audio = AudioChoiceSet.Load(ModRootOf(modRomfs)).Applied;
        var byName = SoundBanks.ByName(bars);
        foreach (var c in plan.Replaced)
        {
            if (audio.Contains(c.Cue)) continue;
            var e = byName.GetValueOrDefault(c.Cue);
            if (e == null) { problems.Add($"{c.Cue} missing"); continue; }
            BarsEntry s;
            try { s = plan.SourceEntry(studio, c.Source!); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { problems.Add($"{c.Cue}: source {c.Source!.Name}: {ex.Message}"); continue; }
            if (e.Bwav == null || s.Bwav == null || !AudioBars.SameAudio(e.Bwav, s.Bwav)) problems.Add($"{c.Cue}: BWAV differs from {s.Name}");
            if (e.TypeField != s.TypeField) problems.Add($"{c.Cue}: type {e.TypeField} != source {s.TypeField}");
            if (e.AmtaChannels != 1 || e.DataOffset != 0x34) problems.Add($"{c.Cue}: AMTA isn't the mono layout");
            if (s.Type == 3)
            {
                string f = Full(SoundBanks.StreamPath(c.Cue));
                if (!File.Exists(f)) problems.Add($"{c.Cue}: stream file missing");
                else if (BwavInfo.Read(File.ReadAllBytes(f))?.Crc != e.Info?.Crc) problems.Add($"{c.Cue}: prefetch CRC != stream CRC");
            }
        }
        return problems;
    }

    /// Takes a previous voice swap for <paramref name="target"/> out of the mod: its takes are the game's sounds again
    /// (<see cref="SoundBanks.Build"/>, so the audio editor's sounds in the same bank stay), the bank is removed when
    /// nothing else is left in it, and its stream files go (all backed up). Returns the romfs paths removed.
    public static List<string> Revert(Studio studio, string modRomfs, string target)
    {
        using var banks = ModSoundBanks.Open(ModRootOf(modRomfs));
        return banks.VoiceOff(studio, target).Commit().VoiceRemoved;
    }

    /// True when the mod holds a voice swap for this Link.
    public static bool HasVoiceSwap(string modRomfs, string target) =>
        LoadRecord(RecordPath(modRomfs)).TryGetValue("voice:" + (TargetBank(target) ?? target), out var l) && l.Count > 0;

    /// Adds stream files the audio editor's Apply wrote for the voice swap's takes (a cue it let go of) to the voice
    /// swap's record of the target that owns <paramref name="bankPath"/>, so they are the voice's to remove.
    internal static void Claim(string modRoot, string bankPath, IReadOnlyCollection<string> files)
    {
        if (files.Count == 0) return;
        foreach (var (target, set) in VoiceApplied.Load(modRoot))
        {
            if (!string.Equals(set.Bank, bankPath, StringComparison.Ordinal)) continue;
            string romfs = Path.Combine(modRoot, "romfs"), key = "voice:" + target;
            var have = LoadRecord(RecordPath(romfs)).GetValueOrDefault(key) ?? [];
            Record(romfs, key, have.Concat(files).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }
    }

    static string ModRootOf(string modRomfs) => Path.GetDirectoryName(Path.GetFullPath(modRomfs).TrimEnd('\\', '/'))!;

    /// Link's AMTA for the cue with the source's type (embedded/streamed) and loudness. Link's own flags stay, so the
    /// NPC's 0x6F curve block is never carried over; a stereo Link cue gets Link's mono layout (data at 0x34).
    static byte[] ReplacedAmta(BarsEntry link, BarsEntry src)
    {
        var la = link.Amta; var sa = src.Amta;
        int sd = src.DataOffset;
        if (link.AmtaChannels == 1)
        {
            var a = (byte[])la.Clone();
            sa.AsSpan(0x2C, 4).CopyTo(a.AsSpan(0x2C));
            sa.AsSpan(sd + 4, 16).CopyTo(a.AsSpan(link.DataOffset + 4));
            return a;
        }
        var name = Encoding.UTF8.GetBytes(link.Name);
        const int dataAt = 0x34, nameAt = 0x4C;
        var o = new byte[(nameAt + name.Length + 1 + 3) & ~3];
        la.AsSpan(0, 0x30).CopyTo(o);                                       // magic, BOM, version, CRC
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(0x08), (uint)o.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(0x10), dataAt);
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(0x24), nameAt - 0x24);
        sa.AsSpan(0x2C, 4).CopyTo(o.AsSpan(0x2C));                           // type
        sa.AsSpan(0x30, 4).CopyTo(o.AsSpan(0x30));                           // mono channel layout (01 01 00 04)
        la.AsSpan(link.DataOffset, 4).CopyTo(o.AsSpan(dataAt));             // Link's data flags (0x4F: no curve block)
        sa.AsSpan(sd + 4, 16).CopyTo(o.AsSpan(dataAt + 4));                 // peak, RMS, loudness
        // dataAt + 0x14: curve count 0
        name.CopyTo(o.AsSpan(nameAt));
        return o;
    }

    // .imports.json: the same build record the model import keeps (Import.BuildRecords), under "voice:<Target>"
    static string RecordPath(string modRomfs) => Import.BuildRecords.PathFor(modRomfs);

    static Dictionary<string, List<string>> LoadRecord(string record) =>
        Import.BuildRecords.Load(record).ToDictionary(kv => kv.Key, kv => kv.Value.Files, StringComparer.Ordinal);

    internal static List<string> Record(string modRomfs, string key, IReadOnlyList<string> writtenRel) =>
        Import.BuildRecords.Replace(modRomfs, key, writtenRel.ToList(), null);
}
