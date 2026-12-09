namespace OotModStudio.Sound;

/// Whose voice is being replaced: Link (Player_Child / Player_Adult bank, rows = his actions) or an NPC (its own
/// NV_&lt;Type&gt; bank, rows = its voice categories). See VOICE-EDITOR-DECISIONS.md and VOICE-EDITOR-RESEARCH.md.
public enum VoiceTargetKind { Link, Npc }

/// A clip that can play for a take: one cue of a voice bank ("NV_Dampe_Angry01" in NV_Dampe).
/// <param name="Character">who it belongs to, for the list ("Dampé", "Malon (child)")</param>
/// <param name="Number">its place among its bank's clips of the same kind, from 1 (the lists say "Angry #2"); 0:
/// read from the cue's digits (<see cref="VoiceNames.Clip"/>)</param>
public sealed record VoiceClipOption(string Cue, string Bank, string Character, string Category, double Seconds, bool Streamed, int Number = 0);

/// One take of an action: one of the replaced character's own cues ("Vo_PlChild_SwordAttack_S_01").
/// <param name="Auto">the clip the automatic match picks (Reset goes back to it); null = the original sound</param>
/// <param name="Chosen">the clip that will play; null = the original sound</param>
public sealed record VoiceTakeState(string Cue, double Seconds, string? Auto, string? Chosen, bool Locked)
{
    public bool Changed => !string.Equals(Chosen, Auto, StringComparison.Ordinal);
}

/// One row of the editor: an action of Link's ("Sword slash (small)", its 5 takes) or an NPC voice category
/// ("Angry", its 2 takes). <paramref name="Group"/> is the tab it is on.
public sealed record VoiceRowState(string Key, string Label, string Group, IReadOnlyList<VoiceTakeState> Takes)
{
    public bool Locked => Takes.Count > 0 && Takes.All(t => t.Locked);
    public bool Changed => Takes.Any(t => t.Changed);
}

/// The swap voice editor's model, as the Voices section of the Swap model tab sees it. The concrete one is
/// <see cref="VoiceEditorModel"/>; the panel's tests use a fake.
public interface IVoiceEditor
{
    VoiceTargetKind Kind { get; }
    /// "Young Link", "Malon (child)".
    string TargetName { get; }
    /// "Dampé".
    string SourceName { get; }
    /// "Player_Child", "NV_Malon_Child".
    string TargetBank { get; }
    /// Other characters that use the same voice (an NPC target's bank is shared by every actor of its voice type).
    IReadOnlyList<string> SharedWith { get; }
    /// The tabs, in order ("Attacks", "Damage", … for Link).
    IReadOnlyList<string> Groups { get; }
    IReadOnlyList<VoiceRowState> Rows { get; }

    /// The clips a row's list offers, best match first: the new character's own clips, or with
    /// <paramref name="anyCharacter"/> every voice clip in the game (the new character's still first).
    IReadOnlyList<VoiceClipOption> Options(string rowKey, bool anyCharacter);

    /// The whole row: its takes play <paramref name="cue"/> and, after it, the next best clips of the same category
    /// (cycling, as the automatic match does); null = the original sounds. Locked rows change too (a lock only
    /// holds against Randomize).
    void Choose(string rowKey, string? cue);
    /// One take only (an expanded row); null = the original sound.
    void ChooseTake(string takeCue, string? cue);
    /// Back to the automatic match: one row, a group's rows, or all rows (null).
    void Reset(string rowKey);
    void ResetGroup(string? group);
    /// A random pick from the row's own list (the new character's clips; locked rows are left alone).
    void Randomize(string rowKey, int seed);
    void RandomizeGroup(string? group, int seed);
    void SetLocked(string rowKey, bool locked);
    void LockGroup(string? group, bool locked);

    /// Changed since it was loaded or saved.
    bool Dirty { get; }
    event Action? Changed;
    /// "212 of 325 takes use Dampé's voice · 3 changed by hand".
    string Summary();
}
