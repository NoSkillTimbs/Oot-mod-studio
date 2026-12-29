using OotModStudio.Mods;

namespace OotModStudio.Schedule;

/// An animation an import wrote into a mod: the clip (<paramref name="Clip"/>, the replaced one's name when it replaced
/// one) in <paramref name="Set"/>, whose it is (the actors with that model) and what to call it.
public sealed record ImportedMove(IReadOnlyList<string> Actors, string Clip, string Set, string Label, ModTarget Mod);

/// Makes the storage nodes of imported animations, so what was imported can be dropped onto a day.
public static class ImportNodes
{
    /// The node of an imported animation: it names a sequence that plays the clip, else a spare one the clip is given
    /// (written into the mod: call it inside a write session). Null when none of the actors has a schedule.
    /// <param name="taken">sequences that are spoken for already, by other mods or by changes waiting to be saved</param>
    public static StoredNode? Make(Studio studio, ImportedMove move, IReadOnlyList<CharacterSchedule> all, Func<string, IReadOnlySet<string>> taken)
    {
        if (move.Actors.FirstOrDefault(a => all.Any(s => s.Character == a)) is not { } who) return null;
        var used = all.Where(s => s.Character == who).SelectMany(s => s.Tables).SelectMany(t => t.Entries).Select(e => e.Animation).ToHashSet(StringComparer.Ordinal);
        var players = ScheduleAnimations.For(studio, who, move.Mod.Root).SequencesPlaying(move.Clip);
        // one its days ask for already is sure to be a sequence a schedule may ask for
        string sequence = players.FirstOrDefault(used.Contains) ?? players.FirstOrDefault()
            ?? SequenceSlots.Bind(studio, who, move.Clip, move.Mod.Root, move.Set, all, taken(who)).Binding.Sequence;
        var node = StoredNode.New(sequence, 30, who);
        node.Label = move.Label;
        return node;
    }
}
