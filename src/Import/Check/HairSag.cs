using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Check;

/// Whether moving hair keeps the shape the model's file gives it: the built cloth is run by the simulator while the character
/// stands still. Hair is held in that shape as it is written (<see cref="HairStrands.Strand.Held"/>); a lock that leaves it all
/// the same is built stiff. Long hair over the stowed equipment isn't held: it may fall in to where it hangs, but no further,
/// or it is held as well.
/// <param name="Held">locks that would have sunk out of their shape and are held in it</param>
/// <param name="Would">how far the worst of them would have sunk, in metres</param>
/// <param name="Stiff">locks nothing could hold: they stay stiff</param>
public sealed record HairSag(int Held, float Would, IReadOnlyList<string> Stiff)
{
    /// Further than this from the file's shape is seen.
    public const float Most = 0.01f;
    /// Hair that hangs falls in by less than this share of its length (0.15 at most of the long hair measured); more, and it
    /// was drawn to stand off.
    const float Falls = 0.2f;
    /// Standing this long, the hair has come to rest.
    const int Frames = 90;

    public string? HeldText => Held == 0 ? null : $"{Held} lock(s) of hair would sink by up to {Would * 100:0} cm; they are held in the file's shape and still swing.";
    public string? StiffText => Stiff.Count == 0 ? null : $"{Stiff.Count} lock(s) of hair stay stiff: moving, they would lose the file's shape.";

    /// The locks that don't keep their shape, of those <see cref="Measure"/> measured.
    internal static List<HairStrands.Strand> Lost(IReadOnlyDictionary<HairStrands.Strand, float> sags) =>
        [.. sags.Where(x => x.Value > (x.Key.Held ? Most : Falls * x.Key.Length)).Select(x => x.Key)];

    /// How far the particles of each lock (no tail's) end from where the file has them, the furthest of each.
    /// <param name="body">the built skeleton; its meshes aren't needed</param>
    internal static Dictionary<HairStrands.Strand, float> Measure(PreviewModel body, byte[] cloth, HairStrands hair)
    {
        var res = new Dictionary<HairStrands.Strand, float>(); var world = body.World(Pose.Bind(body));
        var meshes = new GameCloth(cloth).Meshes.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var mesh in hair.Carried.Where(x => !x.Strand.Tail).GroupBy(x => x.Mesh))
        {
            if (!meshes.TryGetValue(mesh.Key, out var m) || !Known(body, m)) continue;
            var at = Rested(body, m, world);
            foreach (var (strand, _, particles) in mesh)
                res[strand] = particles.Where(p => !m.Fixed[p]).Select(p => Vector3.Distance(at[p], m.Rest[p])).DefaultIfEmpty(0).Max();
        }
        return res;
    }

    /// Without a skin of its own a particle can't be placed on a bare skeleton.
    static bool Known(PreviewModel body, GameCloth.Mesh m) => m.SimSkin?.All(s => s.Count > 0 && s.All(x => body.Bone(x.Bone) >= 0)) == true;

    static Vector3[] Rested(PreviewModel body, GameCloth.Mesh m, Matrix4x4[] world)
    {
        var sim = new GameCloth.Sim(body, m) { FileOrder = true, Planes = true };
        sim.LeaveOut(c => HairOverEquipment.IsPieceName(c.Name));   // what is stowed on the back is the equipment feature's
        for (int k = 0; k < Frames; k++) sim.Step(world, 1 / 30f);
        return sim.P;
    }

    /// What was found and done, for the import window: <paramref name="free"/> is the same hair left to hang.
    internal static HairSag Of(IReadOnlyDictionary<HairStrands.Strand, float> free, IReadOnlyList<string> stiff)
    {
        var sunk = free.Where(x => x.Key.Held && x.Value > Most).Select(x => x.Value).ToList();
        return new(sunk.Count, sunk.DefaultIfEmpty(0).Max(), stiff);
    }
}
