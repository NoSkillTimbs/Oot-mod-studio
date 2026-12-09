using System.Text.RegularExpressions;
using OotModStudio.Schedule;

namespace OotModStudio.Sound.Audio;

/// An animation that goes with a sound: the character's animation sequence file (AS/&lt;actor&gt;.root.asb.zs), the
/// sequence (command) the game asks for, and one clip it plays.
public sealed record SoundClip(string Actor, string AsbPath, string Command, string Clip)
{
    /// "Young Link: CutS1 (Sword_Slash_S_L)".
    public override string ToString() => $"{Command}: {Clip}";
}

/// Which animations a sound goes with, for the Audio tab's preview (AUDIO-EDITOR-NOTES.md, "Sounds and animations").
///
/// The game doesn't link a sound to a clip directly: Link's body sequences (CutS1, Jump, DamageS… in
/// AS/Player_Child.root.asb) and his voice sequences (VoiceAttackS, VoiceJump, VoiceDamageS…, which drive the face) are
/// asked for by code side by side, and SLink2 picks the cue (Vo_PlChild_SwordAttack_S_01…) by the voice asset's own
/// name. So the link is made here by name: a table from Link's voice families and his body sounds' actions (SE_Player_*)
/// to his body sequences, and for an NPC's voice category (Angry, Greeting, Surprise…) the NPC's own sequences with
/// that word (Act_Angry_Wait, Greeting, Act_Surprise_Wait). The clips are then read from the ASB files themselves
/// (<see cref="AsbFile.ClipsOf"/>), so they are the game's clips, by the game's names. Music, menus, fanfares and the
/// rest are "not tied to an animation".
public static class AudioAnimations
{
    const int MaxClips = 12;

    /// Link's voice families (cue without Vo_PlChild_/Vo_PlAdult_ and take number; spells without _01/_02) -> body
    /// sequences of Player_Child/Player_Adult.root.asb.
    internal static readonly Dictionary<string, string[]> LinkVoice = new(StringComparer.Ordinal)
    {
        ["SwordAttack_S"] = ["CutS1", "CutS2", "CutS3"], ["SwordAttack_M"] = ["CutS4", "CutReverse"], ["SwordAttack_B"] = ["CutS5", "CutSF"],
        ["BigSwordAttack_S"] = ["CutS1", "CutS2"], ["BigSwordAttack_M"] = ["CutS3", "CutS4"], ["BigSwordAttack_B"] = ["CutS5", "CutSF"],
        ["Sword_O"] = ["StepCut"], ["Swing"] = ["CutS1"], ["JumpAttack"] = ["CutJumpSt", "CutJumpLand"], ["BS_JumpAttack"] = ["CutJumpSt", "CutJumpLand"],
        ["H_JumpAttack"] = ["CutJumpSt", "CutHammerAfter"], ["Hammer"] = ["CutHammerAfter", "CutHammerNoGround"],
        ["RotaryCut_S"] = ["ChargeAttack"], ["RotaryCut_B"] = ["ChargeAttack", "ChargeAttackReverse"],
        ["RollAttack"] = ["Rolling"], ["SideStep"] = ["SideStep"], ["BackFlip"] = ["BackFlip"],
        ["ThrowingNuts"] = ["DekuNutThrow"], ["ThrowingBom"] = ["LiftThrow"], ["SilverGlove_Throw"] = ["LiftThrow"],
        ["Boomerang"] = ["BoomerangThrow"], ["BoomerangC"] = ["BoomerangThrow"], ["HookShot"] = ["HookshotShoot"],
        ["Damage_S"] = ["DamageS"], ["Damage_M"] = ["DamageM"], ["Damage_B"] = ["DamageL"], ["LandingDamage"] = ["LandDamage"],
        ["FireDamage_S"] = ["Burning"], ["FireDamage_L"] = ["Burning"], ["ElectricDamage_S"] = ["DamageShock"], ["ElectricDamage_L"] = ["DamageShock"],
        ["IceDamage"] = ["Freeze"], ["Shield_S"] = ["GuardFailHit"], ["Shield_B"] = ["GuardBreak"], ["NormalBlock"] = ["CrouchGuard"],
        ["Death"] = ["Dead"], ["WaterDeath"] = ["UnderwaterDead"], ["LavaDamage"] = ["LavaDead"], ["LavaSwallowedDamage"] = ["LavaDead"],
        ["FallingScream"] = ["Fall"], ["FallSuddenly"] = ["Fall"], ["GrabFall"] = ["CliffHoldFall"], ["Flail"] = ["WaitUnbalanced"],
        ["Jump_S"] = ["Jump"], ["Jump_B"] = ["Jump", "JumpNearCriff"], ["JumpCliffs"] = ["JumpNearCriff"], ["ClimbJump"] = ["ClimbJump"],
        ["GrabJump"] = ["CliffHoldJump"], ["Diving"] = ["WaterDiveJump"], ["HorseJumpoff"] = ["DismountHorse"],
        ["Climb"] = ["ClimbMove"], ["ClimbSt"] = ["ClimbSt"], ["ReachingTop"] = ["ClimbEd", "HandClamber"], ["lifting"] = ["LiftUp"],
        ["liftingImpossible"] = ["LiftFail"], ["Push"] = ["Push"], ["Plug"] = ["Pull"], ["Emerge"] = ["SwimRiseEnd"], ["DyingStandup"] = ["DamageLStand"],
        ["SilverGlove_LiftUp"] = ["LiftUp"], ["SilverGlove_LiftUpStart"] = ["LiftReady"], ["SilverGlove_LiftUpEnd"] = ["LiftStand"],
        ["TreasureBox_S"] = ["DemoOpenBoxFront_Mini"], ["TresureBox_B_OpenBox"] = ["DemoOpenTreasureBox"], ["TreasureBox_B1"] = ["DemoOpenTreasureBox"],
        ["TreasureBox_B2"] = ["DemoOpenTreasureBoxWithKick"], ["Surprised"] = ["EvtSurprise"], ["Stretching"] = ["EvtStretch"], ["Nod"] = ["EvtTalkYes"],
        ["DinsFire_Charge"] = ["StartDinFire"], ["DinsFire_Shoot"] = ["ShootDinFire"], ["NayrsLove_Charge"] = ["StartNayruLove"], ["NayrsLove_Shoot"] = ["ShootNayruLove"],
        ["FaroresWind_Charge"] = ["DemoStartFaroreWind"], ["FaroresWind_Shoot"] = ["DemoFaroreWindWarp"],
        ["HorseRide"] = ["RideOnDirectHorse"], ["HorseGetoff"] = ["DismountHorse"], ["HorseSpurs_S"] = ["HorseMoveGo"], ["HorseSpurs_B"] = ["HorseMoveGo"],
        ["BottleDrink"] = ["DemoDrinkBottle"], ["BottleDrinkEd"] = ["DemoDrinkBottle-Ed"], ["ZeroBullet"] = ["ItemEmpty"], ["ZeroTool"] = ["ItemEmpty"],
        ["ZeroMasterSword"] = ["WeaponEmpty"], ["StickBurnsOut"] = ["DekuStickBurnedUpper"], ["Wait"] = ["Wait"], ["SlidingSlope"] = ["Slide"],
        ["Squat"] = ["Crouch"], ["Shoes"] = ["BootsChange"],
    };

    /// Link's body sounds (SE_Player_&lt;Age&gt;_&lt;Action&gt;_…) by their action word -> body sequences.
    internal static readonly Dictionary<string, string[]> LinkBody = new(StringComparer.Ordinal)
    {
        ["Walk"] = ["Move"], ["Run"] = ["Move"], ["Dash"] = ["Move"], ["FootStep"] = ["Move"], ["EquipmentNoise"] = ["Move"], ["WaterMove"] = ["Move"], ["SandMove"] = ["Move"],
        ["Jump"] = ["Jump"], ["Land"] = ["Land"], ["RagdollLand"] = ["Land"], ["Rolling"] = ["Rolling"], ["RollingWater"] = ["Rolling"],
        ["Climb"] = ["ClimbMove"], ["Slide"] = ["Slide"], ["Brake"] = ["Brake"], ["AttackWoosh"] = ["CutS1", "CutS2", "CutS3"], ["AttackSwing"] = ["CutS1", "CutS2", "CutS3", "CutS4", "CutS5"],
        ["SwimHand"] = ["SwimMove"], ["JumpInWater"] = ["WaterDiveJump"], ["Drag"] = ["Push"], ["WaterEnter"] = ["LandWater"], ["WaterIn"] = ["LandWater"],
    };

    /// An NPC voice category -> words its sequences are named with (Act_Angry_Wait, Greeting, Act_Joy_Wait…).
    internal static readonly (Regex Category, string[] Words)[] NpcVoice =
    [
        (new("^Angry|^GoMad"), ["Angry"]), (new("^Sad|^Sigh"), ["Sad"]), (new("^Greeting|^CallFar|^CallOut"), ["Greeting", "Hello"]),
        (new("^Notice"), ["Notice"]), (new("Surprise|^Scare"), ["Surprise"]), (new("^Think|^Question"), ["Think"]),
        (new("^Happy|^Laugh"), ["Joy", "Laugh", "Happy"]), (new("^TalkPositive|^Chatting|^Reply"), ["Talk"]), (new("^Sleep"), ["Sleep"]),
        (new("^Wakep|^Stretch"), ["Stretch", "GetUp"]), (new("^Painful|Damage|^Collide"), ["Damage", "Stagger"]), (new("^Humming"), ["Song"]),
        (new("^Run"), ["Run"]), (new("^Down|^Unconscious|^Die"), ["Down"]),
    ];

    static readonly object Gate = new();
    static readonly Dictionary<string, AsbFile?> Asbs = new(StringComparer.Ordinal);
    static readonly Dictionary<string, List<string>> AsList = new(StringComparer.Ordinal);

    /// The clips that go with the sound (none: not tied to an animation).
    public static IReadOnlyList<SoundClip> For(Studio studio, AudioEntry e)
    {
        if (studio.Vanilla == null) return [];
        foreach (var (actor, commands) in Sequences(studio, e))
        {
            string path = $"AS/{actor}.root.asb.zs";
            var asb = Load(studio, path);
            if (asb == null) continue;
            var res = new List<SoundClip>();
            foreach (var cmd in commands)
            {
                if (asb.Command(cmd) == null) continue;
                res.AddRange(asb.ClipsOf(cmd).Where(c => !c.FromParameter).Select(c => c.Clip).Distinct(StringComparer.Ordinal)
                                .Select(c => new SoundClip(actor, path, cmd, c)));
            }
            if (res.Count > 0)
                return res.Select((c, i) => (c, i)).OrderBy(x => Unlikely(x.c.Clip, e.Cue)).ThenBy(x => x.i).Select(x => x.c).Take(MaxClips).ToList();
        }
        return [];
    }

    /// Clips that play the sequence with an item or in a state the sound doesn't name (a Deku Stick, the hammer,
    /// swimming, on horseback) go after the plain ones: Link's "Sword slash" shows a sword slash first.
    static readonly string[] Variants = ["DekuStick", "Hammer", "Boomerang", "Bottle", "Bow", "Hook", "Sling", "Swim", "Horse", "LSword", "Lsword", "Heavy", "Shield", "Upper", "Water", "Sand", "Ride", "Fishing", "Rod"];

    static int Unlikely(string clip, string cue) => Variants.Count(v => clip.Contains(v, StringComparison.Ordinal) && !cue.Contains(v, StringComparison.Ordinal));

    /// Candidate (actor, sequences) pairs for the sound, best first.
    internal static IEnumerable<(string Actor, string[] Commands)> Sequences(Studio studio, AudioEntry e)
    {
        string cue = e.Cue;
        var link = Regex.Match(cue, "^Vo_Pl(Child|Adult)_(.+)$");
        if (link.Success)
        {
            string fam = Regex.Replace(VoiceSwap.FamilyOf(link.Groups[2].Value), "_0[12](?=_)", "");
            fam = fam.Replace("FaroresWindCharge", "FaroresWind_Charge").Replace("FaroresWindShoot", "FaroresWind_Shoot");
            if (Regex.IsMatch(fam, "^Wait(_\\d+)?$")) fam = "Wait";
            if (LinkVoice.TryGetValue(fam, out var cmds)) yield return ($"Player_{link.Groups[1].Value}", cmds);
            yield break;
        }
        var body = Regex.Match(cue, "^SE_(?:Player_(Child|Adult)|Pl)_([A-Za-z]+)");
        if (body.Success)
        {
            string age = body.Groups[1].Success ? body.Groups[1].Value : "Child";
            if (LinkBody.TryGetValue(body.Groups[2].Value, out var cmds)) yield return ($"Player_{age}", cmds);
            yield break;
        }
        if (cue.StartsWith("NV_", StringComparison.Ordinal) && e.Banks.Count > 0)
        {
            string bank = AudioCatalog.BankName(e.Banks[0]);
            string cat = VoiceSwap.CategoryOf(cue, bank + "_");
            var words = NpcVoice.FirstOrDefault(r => r.Category.IsMatch(cat)).Words;
            if (words == null) yield break;
            string type = Regex.Replace(bank[3..], "^[A-Z]{2}[a-z]{2}_Custom_|^Custom_", "");
            foreach (var actor in ActorsOfVoiceType(studio, type))
            {
                var asb = Load(studio, $"AS/{actor}.root.asb.zs");
                if (asb == null) continue;
                var cmds = asb.SequenceNames.Where(n => !n.StartsWith("Face_", StringComparison.Ordinal) && words.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase)))
                              .OrderBy(n => n.Length).ToArray();
                if (cmds.Length > 0) yield return (actor, cmds);
            }
        }
    }

    /// The actors whose AS file belongs to a voice type ("Malon_Child" -> Npc_Hylia_Malon_Child), best first:
    /// the name ending with the type, then containing it; cutscene files left out.
    internal static IEnumerable<string> ActorsOfVoiceType(Studio studio, string type)
    {
        var all = AllActors(studio);
        string t = "_" + type;
        return all.Where(a => a.EndsWith(t, StringComparison.Ordinal)).OrderBy(a => a.Length)
                  .Concat(all.Where(a => a.Contains(t + "_", StringComparison.Ordinal) && !a.EndsWith(t, StringComparison.Ordinal)).OrderBy(a => a.Length))
                  .Take(3);
    }

    static List<string> AllActors(Studio studio)
    {
        lock (Gate)
        {
            string key = studio.DumpKey;
            if (AsList.TryGetValue(key, out var l)) return l;
            l = studio.Vanilla!.Paths.Where(p => p.StartsWith("AS/", StringComparison.Ordinal) && p.EndsWith(".root.asb.zs", StringComparison.Ordinal))
                    .Select(p => p[3..^".root.asb.zs".Length])
                    .Where(a => !a.StartsWith("Dm_", StringComparison.Ordinal) && !a.StartsWith("BlewOcarina", StringComparison.Ordinal))
                    .OrderBy(a => a, StringComparer.Ordinal).ToList();
            AsList[key] = l;
            return l;
        }
    }

    static AsbFile? Load(Studio studio, string path)
    {
        string key = studio.DumpKey + "|" + path;
        lock (Gate) if (Asbs.TryGetValue(key, out var hit)) return hit;
        AsbFile? asb = null;
        try
        {
            if (studio.Vanilla!.Read(path) is { } raw) asb = AsbFile.Parse(studio.Game.Decompress(raw, path));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { }
        lock (Gate) Asbs[key] = asb;
        return asb;
    }

    /// The catalog model a clip plays on: Player_Child/Player_Adult as they are; an NPC actor
    /// (Npc_Hylia_Malon_Child) is the model id with its two-letter variant (Npc_Hylia_WC_Malon_Child), so it is
    /// matched by its parts.
    public static bool ModelIsActor(string modelId, string actor)
    {
        if (modelId == actor) return true;
        var m = Regex.Match(modelId, "^(Npc_[A-Za-z]+)_[A-Z]{2}_(.+)$");
        return m.Success && $"{m.Groups[1].Value}_{m.Groups[2].Value}" == actor;
    }
}
