using System.Buffers.Binary;

namespace OotModStudio.Import.Swap;

/// A character's cloth made calmer for the player, the change the Playable Malon mod makes to adult Malon's dress
/// (Phive/Cloth/Player_Malon_Adult.bphcl): the player runs, rolls and fights, and a garment built for a walking NPC
/// swings far away from the body and through the legs.
///
/// What it changes: the local range constraints (Havok hclLocalRangeConstraintSet: per particle {u16 particle,
/// u16 reference vertex, f32 maximum distance, f32 max normal distance, f32 min normal distance}, 16 bytes) say how
/// far each simulated point may move from where the skin puts it. A set (a run of at least two records) whose
/// largest distance is over <see cref="Loose"/> is scaled down so its largest is <see cref="Calm"/> (the mod: 0.9 ->
/// 0.1, every value of that set by 1/9); everything else is left. The cut-off comes from the two working player mods:
/// they keep young Malon's cloth (up to 0.50 m) and young Zelda's (0.27 m) as they are and calm only adult Malon's
/// dress (0.9 m); Link's own cloth goes up to 0.25 m. Of the game's 171 cloth files with these constraints, 25 go
/// past 0.7 m (bosses, horses, Ganondorf, King Zora, Biggoron). The records are found by their shape (the normal distances
/// are the "no limit" floats 0x7F7FFFEE / 0xFF7FFFEE); every other byte of the file stays.
public static class PlayerCloth
{
    public const float Loose = 0.6f, Calm = 0.1f;
    const uint NoMax = 0x7F7FFFEE, NoMin = 0xFF7FFFEE;

    public sealed record Set(int Offset, int Count, float Largest);

    /// The local range constraint sets in a cloth file (runs of records, in file order).
    public static List<Set> LocalRanges(byte[] bphcl)
    {
        var sets = new List<Set>();
        int start = -1, count = 0; float largest = 0;
        for (int o = 0; o + 16 <= bphcl.Length; o += 4)
        {
            if (start >= 0 && o == start + count * 16 && IsRecord(bphcl, o, out float f)) { count++; largest = Math.Max(largest, f); continue; }
            if (start >= 0 && o >= start + count * 16) { sets.Add(new Set(start, count, largest)); start = -1; }
            if (start < 0 && IsRecord(bphcl, o, out float f0)) { start = o; count = 1; largest = f0; }
        }
        if (start >= 0) sets.Add(new Set(start, count, largest));
        return sets;
    }

    static bool IsRecord(byte[] b, int o, out float max)
    {
        max = BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o + 4));
        return BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o + 8)) == NoMax && BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o + 12)) == NoMin
            && float.IsFinite(max) && max > 0 && max < 100;
    }

    /// The calmer copy, or null when every set is already tight (nothing to change).
    public static byte[]? Calmer(byte[] bphcl, out List<Set> changed)
    {
        changed = LocalRanges(bphcl).Where(s => s.Count >= 2 && s.Largest > Loose).ToList();
        if (changed.Count == 0) return null;
        var copy = bphcl.ToArray();
        foreach (var s in changed)
        {
            float k = Calm / s.Largest;
            for (int i = 0; i < s.Count; i++)
            {
                var at = copy.AsSpan(s.Offset + i * 16 + 4);
                BinaryPrimitives.WriteSingleLittleEndian(at, BinaryPrimitives.ReadSingleLittleEndian(at) * k);
            }
        }
        return copy;
    }
}
