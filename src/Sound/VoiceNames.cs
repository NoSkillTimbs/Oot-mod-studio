using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OotModStudio.Sound;

/// Plain names for what the Voices list shows instead of the game's own names: Link's actions (a cue family such as
/// "SwordAttack_S" -> "Sword Slash (small)"), NPC voice categories ("SurpriseL" -> "Surprise (big)", "Painful" -> "Pain",
/// "Kotake_Damage" -> "Kotake: Damage"), single clips ("NV_Dampe_Angry01" -> "Angry #2") and whose voice a bank is
/// ("NV_Malon_Child" -> "Young Malon"). Labels only: nothing here changes what a swap picks. The casing, ages, sizes
/// and numbers follow the house rules (<see cref="Text.NameRules"/>); the tables below are this file's own words,
/// written as plain phrases and given the house casing on the way out.
///
/// Where the names come from: Link's actions from VOICE-EDITOR-RESEARCH.md section 3 (each family looked up by name
/// and grouped as VoiceSwap's rules group them; the game's own animation sequences, AS/Player_*.root.asb, name the
/// same moments: VoiceDamageKidnapped, VoiceDeathSand, VoiceBootsChange, VoiceDekuStickBurned, VoiceBulletEmpty…).
/// NPC categories are English words in the game's cue names (NV_&lt;voice&gt;_&lt;Category&gt;&lt;NN&gt;); the table below
/// only rewrites the ones that don't read plainly, the game's own spelling slips included (Wakep, Laungh, Bbreathing).
/// Anything else gets its words split and spaced, with a size letter (S, M, L, LL) said in words.
public static class VoiceNames
{
    // ------------------------------------------------------------------ Link's actions

    static readonly Dictionary<string, string> LinkActions = new(StringComparer.Ordinal)
    {
        ["BigSwordAttack_B"] = "Two-handed sword slash (big)",
        ["BigSwordAttack_M"] = "Two-handed sword slash (medium)",
        ["BigSwordAttack_S"] = "Two-handed sword slash (small)",
        ["BS_JumpAttack"] = "Jump attack (two-handed sword)",
        ["H_JumpAttack"] = "Jump attack (hammer)",
        ["Hammer"] = "Hammer swing",
        ["JumpAttack"] = "Jump attack",
        ["RotaryCut_B"] = "Spin attack (charged)",
        ["RotaryCut_S"] = "Spin attack (quick)",
        ["Sword_O"] = "Sword thrust",
        ["SwordAttack_B"] = "Sword slash (big)",
        ["SwordAttack_M"] = "Sword slash (medium)",
        ["SwordAttack_S"] = "Sword slash (small)",
        ["RollAttack"] = "Roll",
        ["SideStep"] = "Side hop",
        ["Swing"] = "Light swing",
        ["ThrowingNuts"] = "Throwing a Deku Nut",
        ["Boomerang"] = "Boomerang throw",
        ["BoomerangC"] = "Boomerang throw (aimed)",
        ["HookShot"] = "Firing the hookshot",
        ["SilverGlove_Throw"] = "Throwing a huge block",
        ["ThrowingBom"] = "Throwing a bomb",
        ["Damage_S"] = "Hurt (small hit)",
        ["Damage_M"] = "Hurt (medium hit)",
        ["Damage_B"] = "Hurt (big hit)",
        ["ElectricDamage_S"] = "Electric shock (small)",
        ["ElectricDamage_L"] = "Electric shock (big)",
        ["FireDamage_S"] = "Burned (small)",
        ["FireDamage_L"] = "Burned (big)",
        ["IceDamage"] = "Frozen",
        ["RollAttackDamage_B"] = "Rolling into a wall",
        ["RollAttackDamage_S"] = "Rolling into a wall",
        ["Shield_S"] = "Shield hit (small)",
        ["AntlionDamage"] = "Sinking in quicksand",
        ["DrinkDamage"] = "Bad drink",
        ["LandingDamage"] = "Hard landing",
        ["LavaDamage"] = "Burned by lava",
        ["LavaSwallowedDamage"] = "Falling into lava",
        ["PoisonDamage"] = "Poisoned",
        ["Death"] = "Death",
        ["WaterDeath"] = "Drowning",
        ["NormalBlock"] = "Blocking",
        ["Shield_B"] = "Shield block (big)",
        ["FallingScream"] = "Fall scream",
        ["FallingScream_For_Demo"] = "Fall scream (cutscene)",
        ["FallSuddenly"] = "Sudden short drop",
        ["Flail"] = "Teetering on an edge",
        ["GrabFall"] = "Losing grip and falling",
        ["WallMasterReturn_Scream"] = "Carried off by a Wallmaster",
        ["BackFlip"] = "Backflip",
        ["ClimbJump"] = "Jump while climbing",
        ["Diving"] = "Diving underwater",
        ["GrabJump"] = "Jump from hanging",
        ["HorseJumpoff"] = "Jumping off Epona",
        ["Jump_B"] = "Jump (big)",
        ["Jump_S"] = "Hop (small jump)",
        ["JumpCliffs"] = "Jumping a gap",
        ["Climb"] = "Climbing",
        ["ClimbSt"] = "Grabbing on to climb",
        ["CrawlingForward"] = "Crawling through a gap",
        ["CrawlingPosition"] = "Getting down to crawl",
        ["DyingStandup"] = "Getting up hurt",
        ["Emerge"] = "Climbing out of water",
        ["lifting"] = "Lifting (pot, rock)",
        ["liftingImpossible"] = "Lifting something too heavy",
        ["Plug"] = "Push effort",
        ["Push"] = "Pushing a block",
        ["ReachingTop"] = "Pulling up onto a ledge",
        ["SilverGlove_LiftUp"] = "Lifting a huge block",
        ["SilverGlove_LiftUpEnd"] = "Huge block lifted",
        ["SilverGlove_LiftUpStart"] = "Starting to lift a huge block",
        ["StandDesperately"] = "Struggling to stand",
        ["TresureBox_B_BoxClimb"] = "Big chest: climbing up",
        ["DrinkBreath"] = "Breath after drinking",
        ["EscapedBreath"] = "Relieved breath",
        ["HeavyBbreathing"] = "Heavy breathing",
        ["SleepingBreath"] = "Sleeping breath",
        ["DinsFire_Charge"] = "Din's Fire (charge)",
        ["FaroresWindCharge"] = "Farore's Wind (charge)",
        ["FaroresWind_Charge"] = "Farore's Wind (charge)",
        ["NayrsLove_Charge"] = "Nayru's Love (charge)",
        ["DinsFire_Shoot"] = "Din's Fire (cast)",
        ["FaroresWindShoot"] = "Farore's Wind (cast)",
        ["FaroresWind_Shoot"] = "Farore's Wind (cast)",
        ["NayrsLove_Shoot"] = "Nayru's Love (cast)",
        ["HorseGetoff"] = "Getting off Epona",
        ["HorseRide"] = "Getting on Epona",
        ["HorseSpurs_B"] = "Spurring Epona (hard)",
        ["HorseSpurs_S"] = "Spurring Epona (light)",
        ["BottleDrinkEd"] = "\"Ahh\" after drinking",
        ["Satisfaction"] = "Satisfied \"hm\"",
        ["TreasureBox_B1"] = "Big chest: opening (1)",
        ["TreasureBox_B2"] = "Big chest: opening (2)",
        ["TreasureBox_S"] = "Opening a small chest",
        ["TresureBox_B_OpenBox"] = "Big chest: opening",
        ["TresureBox_B_RummageInBox"] = "Big chest: rummaging",
        ["TresureBox_B_TurnInFrontOfBox"] = "Big chest: turning round",
        ["Surprised"] = "Surprised",
        ["StandUp"] = "Standing up",
        ["Stretching"] = "Stretch",
        ["WakeUp"] = "Waking up",
        ["Nod"] = "Nod",
        ["Npc_Dream_FirstTalk_L"] = "Waking from the opening dream",
        ["WaveArms"] = "Waving / calling out",
        ["StickBurnsOut"] = "Deku Stick burns out",
        ["ZeroBullet"] = "Out of ammo",
        ["ZeroMasterSword"] = "Can't draw the Master Sword",
        ["ZeroTool"] = "Can't use that item",
        ["Wait"] = "Idle sounds",
        ["BottleDrink"] = "Drinking from a bottle",
        ["RC_Store"] = "Putting an item away",
        ["Release"] = "Letting go",
        ["Return"] = "Coming back up",
        ["Shoes"] = "Changing boots",
        ["SlidingSlope"] = "Sliding down a slope",
        ["Squat"] = "Crouching",
        ["WaterInBubble"] = "Trapped underwater",
    };

    /// One of Link's actions by its cue family without the Vo_PlChild_ / Vo_PlAdult_ prefix ("SwordAttack_S",
    /// "Wait_13", "DinsFire_01_Charge"), as the editor's rows name it.
    public static string LinkAction(string shortFamily) => LinkActionCache.GetOrAdd(shortFamily, f =>
    {
        if (LinkActions.TryGetValue(f, out var l)) return Text.NameRules.Title(l);
        if (LinkActions.TryGetValue(VoiceEditorModel.LinkRowKey(f), out l)) return Text.NameRules.Title(l);
        return Words(f);
    });

    static readonly ConcurrentDictionary<string, string> LinkActionCache = new(StringComparer.Ordinal);

    /// Whether the table knows the action (else <see cref="LinkAction"/> only spaces the words).
    public static bool KnowsLinkAction(string shortFamily) => LinkActions.ContainsKey(shortFamily) || LinkActions.ContainsKey(VoiceEditorModel.LinkRowKey(shortFamily));

    // ------------------------------------------------------------------ NPC voice categories

    /// The categories whose name doesn't read as plain words on its own.
    static readonly Dictionary<string, string> Categories = new(StringComparer.Ordinal)
    {
        ["Wakep"] = "Wake up",                       // the game's spelling of WakeUp
        ["QuestionNormal"] = "Question",
        ["Question"] = "Question (other)",
        ["TalkPositive"] = "Talk",
        ["TalkPositiveHappy"] = "Talk (happy)",
        ["TalkToLink"] = "Talking to Link",
        ["TalkPositiveTalkToLink"] = "Talking to Link",
        ["CallFar"] = "Call from afar",
        ["CallOut"] = "Call out",
        ["Painful"] = "Pain",
        ["Falling_L"] = "Falling (long)",
        ["JumpEd"] = "Jump (landing)",
        ["ThrownR"] = "Thrown",
        ["LiftedupR"] = "Lifted up",
        ["Ease"] = "Relief",
        ["Notice"] = "Noticing",
        ["Think"] = "Thinking",
        ["Scare"] = "Scared",
        ["Sleep"] = "Sleeping",
        ["Run"] = "Running",
        ["Cry"] = "Crying",
        ["Unconscious"] = "Knocked out",
        ["FriendUnconscious"] = "A friend knocked out",
        ["PanicSurprise"] = "Panicked surprise",
    };

    /// The game's own spelling slips, one word at a time.
    static readonly Dictionary<string, string> Spelling = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Laungh"] = "laugh", ["Wakep"] = "wake up", ["Bbreathing"] = "breathing", ["Warter"] = "water", ["Carge"] = "charge", ["Secoud"] = "second",
    };

    static readonly ConcurrentDictionary<string, string> CategoryCache = new(StringComparer.Ordinal);

    /// An NPC voice category ("SurpriseL", "Kotake_Damage") in plain words ("Surprise (big)", "Kotake: Damage").
    public static string Category(string category) => CategoryCache.GetOrAdd(category, c => Text.NameRules.Title(CategoryOnce(c)));

    static string CategoryOnce(string c)
    {
        if (Categories.TryGetValue(c, out var hit)) return hit;
        var tags = new List<string>();
        string b = c;
        // "AngrySE": Navi's sound-effect takes
        if (b.Length > 3 && b.EndsWith("SE", StringComparison.Ordinal) && char.IsLower(b[^3])) { b = b[..^2]; tags.Add("sound"); }
        // a size letter: "SurpriseL" / "SurpriseM" / "SurpriseS" (the game's L is big here, never left: see SizeOf)
        if (SizeOf(b) is { } size) { b = size.Stem; tags.Insert(0, size.Word); }
        string name;
        int u = b.IndexOf('_');
        if (b != c && Categories.TryGetValue(b, out hit)) name = hit;
        // a role's own category: "Soldier_Coercion" -> "Soldier: Coercion"
        else if (u > 0 && u < b.Length - 1 && char.IsUpper(b[u + 1])) name = $"{Words(b[..u])}: {Category(b[(u + 1)..])}";
        else if (b.Length > 12 && b.StartsWith("TalkPositive", StringComparison.Ordinal) && char.IsUpper(b[12])) name = $"Talk ({Words(b[12..]).ToLowerInvariant()})";
        else name = Words(b);
        foreach (var t in tags) name = Text.NameRules.Qualified(name, t);
        return name;
    }

    // ------------------------------------------------------------------ clips

    /// What a clip of a bank is, without its number: the bank's action (Link) or voice category (an NPC) in words.
    /// The Voices and Audio lists number the clips of the same kind of a bank (<see cref="Text.NameRules.Takes"/>).
    public static string ClipKind(string bank, string category) => IsLink(bank) ? LinkAction(category) : Category(category);

    /// A clip as the lists show it: what it is and its number among the bank's clips of that kind ("Angry #2",
    /// "Sword Slash (small) #3"). <see cref="VoiceClipOption.Number"/> when the model gave one, else read from the
    /// cue's digits (an NPC bank counts from 00).
    public static string Clip(VoiceClipOption o)
    {
        bool link = IsLink(o.Bank);
        int n = o.Number > 0 ? o.Number : NumberFromCue(o.Cue, link);
        return Text.NameRules.Take(ClipKind(o.Bank, o.Category), n);
    }

    /// A cue no bank was found for, as readably as its name allows ("Vo_PlChild_SwordAttack_S_02" -> "Sword Slash
    /// (small) #2", "NV_Talon_Laugh01" -> "Talon Laugh 1").
    public static string FromCue(string cue)
    {
        var m = Regex.Match(cue, "^Vo_Pl(Child|Adult)_(.+)$");
        if (m.Success)
        {
            string fam = VoiceSwap.FamilyOf(cue)[(m.Index + 6 + m.Groups[1].Length)..];
            return Text.NameRules.Take(LinkAction(fam), NumberFromCue(cue, true));
        }
        return Words(cue.StartsWith("NV_", StringComparison.Ordinal) ? cue[3..] : cue);
    }

    static bool IsLink(string bank) => bank is "Player_Child" or "Player_Adult";

    static int NumberFromCue(string cue, bool link)
    {
        var m = Regex.Match(cue, @"(\d+)(_alt)?_?$");
        if (!m.Success || !int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return 0;
        return link ? Math.Max(1, n) : n + 1;
    }

    // ------------------------------------------------------------------ whose voice

    static readonly ConcurrentDictionary<string, string> VoiceCache = new(StringComparer.Ordinal);

    /// Whose voice a bank is, in plain words, a character's age the Characters tab's way: "NV_Dampe" -> "Dampé",
    /// "NV_Malon_Child" -> "Young Malon", "NV_USen_Custom_Saria" -> "Saria", "NV_Hylia_Man_1" -> "Hylian Man 1",
    /// "NV_Dampe_Ghost" -> "Dampé (ghost)", "Player_Adult" -> "Adult Link".
    public static string Voice(string bankName) => VoiceCache.GetOrAdd(bankName, VoiceOnce);

    static string VoiceOnce(string bankName)
    {
        if (bankName == "Player_Child") return "Young Link";
        if (bankName == "Player_Adult") return "Adult Link";
        string n = bankName.StartsWith("NV_", StringComparison.Ordinal) ? bankName[3..] : bankName;
        n = Regex.Replace(n, "^[A-Z]{2}[a-z]{2}_(?=Custom_)", "");
        if (n.StartsWith("Custom_", StringComparison.Ordinal)) n = n["Custom_".Length..];
        string? age = null, tag = null;
        var m = Regex.Match(n, "_(Child|Adult|Young|Old|Ghost)$");
        if (m.Success)
        {
            n = n[..m.Index];
            if (m.Groups[1].Value == "Ghost") tag = "ghost"; else age = m.Groups[1].Value;
        }
        string s = Text.NameRules.Words(n);
        if (s.Length == 0) s = bankName;
        return Text.NameRules.Qualified(Text.NameRules.Character(s, age), tag);
    }

    // ------------------------------------------------------------------ words

    /// A size letter at the end of a sound's name: "SurpriseL" -> ("Surprise", "big"). The game's sound names use
    /// S / M / L / LL for small / medium / big / very big (NV_Biggoron_SurpriseS00 / SurpriseM00 / SurpriseL00,
    /// SE_Sys_SysMenu_DecideS00 / DecideL00). A trailing L or R on a body part or a worn thing is a side instead
    /// (Walk_HeelL / HeelR): <see cref="Audio.AudioCatalog"/> says those first, and they never reach this.
    static (string Stem, string Word)? SizeOf(string name)
    {
        var m = Regex.Match(name, "^(.*[a-z])(LL|[SML])$");
        return m.Success ? (m.Groups[1].Value, Text.NameRules.Size(m.Groups[2].Value)!) : null;
    }

    /// "SurpriseS" -> "Surprise (small)", "WeaponSwingS" -> "Weapon Swing (small)", "BeardMan_Cough" -> "Beard Man
    /// Cough" (<see cref="Text.NameRules.Words"/>, with the game's spelling slips mended).
    public static string Words(string name)
    {
        string? size = null;
        if (SizeOf(name) is { } s) { name = s.Stem; size = s.Word; }
        string w = Text.NameRules.Words(name, Spelling);
        if (w.Length == 0) return name;
        return Text.NameRules.Qualified(w, size);
    }
}
