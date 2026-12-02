using System.Text;

namespace OotModStudio.Import.Swap;

/// Renames names in an animation-event file (.baev: a BFFH container whose names sit once each, NUL-terminated, in
/// its StringPool section) without moving anything: each old name is overwritten by the new one and padded with NULs,
/// so every offset into the pool stays valid. Only whole pool entries are matched (NUL on both sides), and only when
/// the new name is no longer than the old. Used to point a swapped character's sequence events ("OffCloth
/// SimulMesh_Pants_Back_L") at the new model's cloth ("SimulationMesh_Skirt").
public static class SwapEvents
{
    public static byte[] Rename(byte[] plain, IReadOnlyDictionary<string, string> names, out List<string> renamed)
    {
        renamed = [];
        if (plain.Length < 4 || plain[0] != 'B' || plain[1] != 'F' || plain[2] != 'F' || plain[3] != 'H') return plain;
        var copy = plain.ToArray();
        foreach (var (from, to) in names)
        {
            if (to.Length > from.Length || from.Length == 0) continue;
            var f = Encoding.ASCII.GetBytes(from); var t = Encoding.ASCII.GetBytes(to);
            bool any = false;
            for (int at = 0; (at = copy.AsSpan(at).IndexOf(f) is var i && i >= 0 ? at + i : -1) >= 0; at += f.Length)
            {
                if (at == 0 || copy[at - 1] != 0 || at + f.Length >= copy.Length || copy[at + f.Length] != 0) continue;
                t.CopyTo(copy, at);
                copy.AsSpan(at + t.Length, f.Length - t.Length).Clear();
                any = true;
            }
            if (any) renamed.Add(from);
        }
        return renamed.Count > 0 ? copy : plain;
    }
}
