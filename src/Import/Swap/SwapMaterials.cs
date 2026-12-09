using System.Buffers.Binary;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Swap;

/// Material names a swapped model takes from the character it stands in for. Both working community mods give the
/// swapped-in model's hair material the target's hair material name: Link's Mt_Hairs becomes Mt_Hair when he stands in
/// for Malon, adult Zelda or Sheik (whose models call it Mt_Hair), stays Mt_Hairs for young Zelda (whose model calls it
/// that too), and Malon's Mt_Hair becomes Mt_Hairs when she is the player. The target's code and data find the hair by
/// that name; nothing else about the material changes (its textures, shader and colours stay the source's).
public static class SwapMaterials
{
    static readonly string[] HairNames = ["Mt_Hair", "Mt_Hairs"];

    /// Source material -> new name: the source's hair material gets the target's when the two models name it
    /// differently and the new name isn't already taken.
    public static Dictionary<string, string> HairRenames(IEnumerable<string> sourceMaterials, IEnumerable<string> targetMaterials)
    {
        var src = sourceMaterials.ToHashSet(StringComparer.Ordinal);
        var tgt = targetMaterials.ToHashSet(StringComparer.Ordinal);
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        var srcHair = HairNames.Where(src.Contains).ToList();
        var tgtHair = HairNames.Where(tgt.Contains).ToList();
        if (srcHair.Count == 1 && tgtHair.Count == 1 && srcHair[0] != tgtHair[0]) res[srcHair[0]] = tgtHair[0];
        return res;
    }

    /// The player's hair material name the game's mask code looks up (2026-12-02 crash: wearing any mask, the game
    /// finds "Mt_Hairs" in the player's models to set its ns_tex_mtx0; with no such material it reads before the start
    /// of its list and crashes).
    public const string PlayerHair = "Mt_Hairs";

    /// A stand-in hair for a source with no hair material at all (adult Ruto): when the target's model has
    /// <see cref="PlayerHair"/> and the source has neither Mt_Hair nor Mt_Hairs, ONE source material is renamed
    /// Mt_Hairs: never one whose name the target also has (the game may look those up too: Mt_Face, Mt_Teeth ...),
    /// never an eye, teeth, tongue, lash or face material; first one named like hair, fur, feathers or fins, then the
    /// one weighted most to the head (bones named Head* / Neck* and their children). Null: nothing to stand in.
    public static (string From, string Why)? HairStandIn(byte[] sourcePlain, IEnumerable<string> targetMaterials)
    {
        var tgt = targetMaterials.ToHashSet(StringComparer.Ordinal);
        if (!tgt.Contains(PlayerHair)) return null;
        var names = MaterialNames(sourcePlain);
        if (names.Any(n => HairNames.Contains(n))) return null;
        var tpl = new BfresBuilder.Template(sourcePlain);
        bool HeadBone(int b) { for (int p = b; p >= 0 && p < tpl.Parent.Length; p = tpl.Parent[p]) if (tpl.BoneNames[p].StartsWith("Head", StringComparison.Ordinal) || tpl.BoneNames[p].StartsWith("Neck", StringComparison.Ordinal)) return true; return false; }
        var head = new Dictionary<string, (double Head, double All)>(StringComparer.Ordinal);
        foreach (var s in BfresBuilder.ReadShapes(sourcePlain))
        {
            var m = s.Mesh.Mesh; double h = 0, a = 0;
            for (int i = 0; i < m.Weights.Length; i++) { if (m.Weights[i] <= 0) continue; a += m.Weights[i]; if (HeadBone(m.BoneIndices[i])) h += m.Weights[i]; }
            var cur = head.GetValueOrDefault(s.Material); head[s.Material] = (cur.Head + h, cur.All + a);
        }
        static bool Never(string n) => System.Text.RegularExpressions.Regex.IsMatch(n, "Eye|Teeth|Tongue|Lash|Face|Mouth|Brow", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static int Kind(string n) => System.Text.RegularExpressions.Regex.IsMatch(n, "Hair|Fur|Feather|Fin", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 0 : 1;
        var pick = names.Distinct().Where(n => !tgt.Contains(n) && !Never(n) && head.ContainsKey(n))
                        .OrderBy(Kind).ThenByDescending(n => head[n].All > 0 ? head[n].Head / head[n].All : 0).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
        if (pick == null) return null;
        double frac = head[pick].All > 0 ? head[pick].Head / head[pick].All : 0;
        return (pick, $"{pick} ({frac:P0} of its weight on the head)");
    }

    /// The material names of a plain model file, in material order.
    public static List<string> MaterialNames(byte[] plainBfres)
    {
        var img = new BfresImage(plainBfres);
        int fmdl = img.Ptr(0x28), mats = img.Ptr(fmdl + 56), n = img.U16(fmdl + 108);
        var res = new List<string>(n);
        for (int i = 0; i < n; i++) res.Add(img.InlineString(img.U64(mats + i * 176 + 8)) ?? $"#{i}");
        return res;
    }

    /// Rebuilds the model's material dictionary for the names its materials have now (after <see cref="BfresNames.Rename"/>
    /// pointed a material's name at a new string, the trie still sorts the old key). In place: same node count, only
    /// each node's reference bit and children change.
    public static void FixMaterialDict(byte[] plainBfres)
    {
        var img = new BfresImage(plainBfres);
        int fmdl = img.Ptr(0x28), dict = img.Ptr(fmdl + 64);
        var names = MaterialNames(plainBfres);
        if (dict == 0 || (int)img.U32(dict + 4) != names.Count) throw new InvalidDataException($"The material dictionary doesn't list the model's {names.Count} materials.");
        var nodes = ResDictBuilder.Build(names);
        for (int i = 0; i < nodes.Count; i++)
        {
            int at = dict + 8 + i * 16;
            BinaryPrimitives.WriteInt32LittleEndian(plainBfres.AsSpan(at), nodes[i].Reference);
            BinaryPrimitives.WriteUInt16LittleEndian(plainBfres.AsSpan(at + 4), nodes[i].Left);
            BinaryPrimitives.WriteUInt16LittleEndian(plainBfres.AsSpan(at + 6), nodes[i].Right);
            if (i > 0 && img.InlineString(img.U64(at + 8)) != names[i - 1])
                throw new InvalidDataException($"Material dictionary key {i} isn't {names[i - 1]}.");
        }
    }

    /// The model with its materials renamed (<paramref name="renames"/>: old -> new) and its dictionary rebuilt;
    /// every other byte as it was apart from the appended names (<see cref="BfresNames.Rename"/>).
    public static byte[] Rename(byte[] plainBfres, string fileName, string? modelName, IReadOnlyDictionary<string, string> renames, IReadOnlyDictionary<string, string>? otherStrings = null)
    {
        var all = new Dictionary<string, string>(renames, StringComparer.Ordinal);
        if (otherStrings != null) foreach (var (k, v) in otherStrings) all[k] = v;
        var bytes = BfresNames.Rename(plainBfres, fileName, modelName, all.Count > 0 ? all : null);
        if (renames.Count > 0) FixMaterialDict(bytes);
        return bytes;
    }
}
