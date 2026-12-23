using System.Numerics;

namespace OotModStudio.Import.Source;

/// Whether the parts of a file agree on where its bones rest. Each skin may hold its own rest place for every bone it
/// uses, and the importer keeps one per bone; kept wrongly, a part is stretched between two places (a head pulled down
/// to the feet) although every weight and every bone is fine by itself. Bones keep their length however a part was posed
/// when it was bound (a coat bound with the arms down, a body with them out), so lengths are compared, not places.
public static class BindAgreement
{
    /// <param name="Own">where the part's own skin has the bone, file space</param> <param name="Kept">where the import has it</param>
    /// <param name="Up">the nearest bone above it that the part also lists, or -1</param> <param name="Weight">how much of the part it holds</param>
    public readonly record struct Joint(Vector3 Own, Vector3 Kept, int Up, float Weight);

    /// How much of a part (0..1) hangs on bones that don't hold together with the rest of it: the links whose length changed
    /// by more than a twentieth of the model's size are cut, and what is outside the heaviest piece left is torn off. (Bones
    /// that hold nothing don't count: many files list a root on the floor.)
    public static float Torn(IReadOnlyList<Joint> joints, float size)
    {
        float all = joints.Sum(j => j.Weight); if (all <= 0 || size <= 0) return 0;
        var links = Enumerable.Range(0, joints.Count).Where(i => joints[i].Up >= 0)
            .Select(i => (I: i, Own: Vector3.Distance(joints[i].Own, joints[joints[i].Up].Own), Kept: Vector3.Distance(joints[i].Kept, joints[joints[i].Up].Kept))).ToList();
        // a part stored at another size (centimetres beside metres) is one scale off, not torn: when most links say the same
        var ratios = links.Where(l => l.Own > 1e-6f).Select(l => l.Kept / l.Own).Order().ToList();
        float scale = ratios.Count > 0 ? ratios[ratios.Count / 2] : 1;
        if (ratios.Count(r => MathF.Abs(r - scale) <= scale / 50) * 2 <= ratios.Count) scale = 1;
        var piece = Enumerable.Range(0, joints.Count).ToArray();
        int Of(int i) { while (piece[i] != i) i = piece[i] = piece[piece[i]]; return i; }
        foreach (var l in links) if (MathF.Abs(l.Own * scale - l.Kept) <= size / 20) piece[Of(l.I)] = Of(joints[l.I].Up);
        // bones with nothing above them in the list (each hand of a pair of gloves) have no length to compare
        var tops = Enumerable.Range(0, joints.Count).Where(i => joints[i].Up < 0).ToList();
        foreach (int i in tops) piece[Of(i)] = Of(tops[0]);
        return 1 - Enumerable.Range(0, joints.Count).GroupBy(Of).Max(g => g.Sum(i => joints[i].Weight)) / all;
    }
}
