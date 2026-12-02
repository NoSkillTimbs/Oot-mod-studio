using System.Collections.Concurrent;
using System.Numerics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Build;

/// A complete body to take skin weights from where the target's game model has no skin: game models leave out what
/// clothes hide (Malon has arms and legs but no belly or upper legs under her dress), so a high-poly body copying the
/// game's weights found only the dress, bandana or necklace there. Ruto's body skin is one closed mesh from feet to
/// neck with the common humanoid bones, so it is moved onto the target's skeleton (each vertex re-posed from her bind
/// to the target's bind through its bones, matched by name, and scaled to the target's height) and offered as the
/// fallback skin. Female characters get Ruto's body, male ones the Zora body type (Npc_Zora_ZN_001).
public sealed class BodyDonor
{
    /// Smaller bodies (children, of either sex): young Ruto.
    public const string Small = "Model/Npc_Zora_ZU_Ruto_Child.Npc_Zora_ZU_Ruto_Child.bfres.zs";
    /// Grown women: adult Ruto.
    public const string Woman = "Model/Npc_Zora_ZU_Ruto_Adult.Npc_Zora_ZU_Ruto_Adult.bfres.zs";
    /// Grown men: the Zora body type.
    public const string Man = "Model/Npc_Zora_ZN_001.Npc_Zora_ZN_001.bfres.zs";

    /// Male or female from the model name: Player_* and Npc_&lt;race&gt;_M* are male, Npc_&lt;race&gt;_W* female (Malon is
    /// WC/WN), Ruto, Gerudo (GE*) and fairies female, Gorons (GO*) male; null when the name doesn't say.
    public static bool? IsFemale(string modelName)
    {
        var p = modelName.Split('_');
        if (p[0] == "Player") return false;
        if (modelName.Contains("Ruto") || modelName.Contains("Fairy") || modelName.Contains("Zelda") || modelName.Contains("Saria") || modelName.Contains("Nabooru")) return true;
        if (p.Length >= 3 && p[0] == "Npc")
        {
            string code = p[2];
            if (code.StartsWith("GE")) return true;
            if (code.StartsWith("GO")) return false;
            if (code.Length is >= 2 and <= 3 && code.All(char.IsUpper))
            {
                if (code[0] == 'W') return true;
                if (code[0] == 'M') return false;
            }
        }
        return null;
    }

    public required string Name { get; init; }
    /// Donor skin vertices in the target's bind space.
    public required Vector3[] Positions { get; init; }
    /// <see cref="MeshData.MaxInfluences"/> per vertex, target skeleton bone indices (body bones only).
    public required int[] Bones { get; init; }
    public required float[] Weights { get; init; }

    static readonly ConcurrentDictionary<string, BodyDonor?> Cache = new(StringComparer.Ordinal);

    /// The donor body for a target skeleton (cached per target and donor), or null when no donor model is in the game
    /// files or too few of its bones match the target's.
    public static BodyDonor? For(Studio studio, PreviewModel target, string targetKey)
    {
        float height = Height(target);
        var loaded = new Dictionary<string, (string Path, PreviewModel Model, byte[] Plain)>();
        foreach (var p in new[] { Small, Woman, Man })
        {
            if (studio.Vanilla?.Read(p) is not { } raw) continue;
            try { var plain = studio.Game.Decompress(raw, p); loaded[p] = (p, PreviewModelLoader.Load(plain, Path.GetFileName(p)), plain); } catch { }
        }
        if (loaded.Count == 0) return null;
        float Off(string p) => loaded.TryGetValue(p, out var o) ? MathF.Abs(Height(o.Model) - height) : float.MaxValue;
        // a smaller body (closer to young Ruto than to the grown bodies) takes young Ruto whatever its sex;
        // grown women adult Ruto, grown men the Zora; unknown sex the closer grown body
        bool small = Off(Small) <= Math.Min(Off(Woman), Off(Man));
        bool? female = IsFemale(targetKey);
        string want = small ? Small : female switch { true => Woman, false => Man, null => Off(Woman) <= Off(Man) ? Woman : Man };
        var pick = loaded.TryGetValue(want, out var w) ? w : loaded.Values.OrderBy(o => MathF.Abs(Height(o.Model) - height)).First();
        return Cache.GetOrAdd(targetKey + "|" + pick.Path, _ => Make(pick.Path, pick.Model, pick.Plain, target, height / Math.Max(0.01f, Height(pick.Model))));
    }

    /// Height of a model by its head bone (bind pose), else its highest bone.
    static float Height(PreviewModel m)
    {
        int h = m.Bone("Head");
        return h >= 0 ? m.Bones[h].BindWorld.Translation.Y : m.Bones.Count > 0 ? m.Bones.Max(b => b.BindWorld.Translation.Y) : 0;
    }

    /// <param name="scale">target height / donor height: offsets from each bone are scaled by it, so a 2 m Zora's
    /// limbs come out as thick as the target's, not his own</param>
    static BodyDonor? Make(string path, PreviewModel donor, byte[] plain, PreviewModel target, float scale)
    {
        const int K = MeshData.MaxInfluences;
        // donor bone -> target body bone: same name, else the nearest donor ancestor whose name the target has
        // (physics bones and donor-only bones such as fins go to the body bone they hang from)
        var map = new int[donor.Bones.Count];
        int matched = 0;
        for (int b = 0; b < map.Length; b++)
        {
            int c = b, t = -1;
            while (c >= 0)
            {
                var n = donor.Bones[c].Name;
                if (!n.StartsWith("Ph_", StringComparison.Ordinal) && (t = target.Bone(n)) >= 0) break;
                c = donor.Bones[c].Parent;
            }
            map[b] = t;
            if (c == b && t >= 0) matched++;
        }
        if (matched < 40) return null;   // not a humanoid match

        var pos = new List<Vector3>(); var bones = new List<int>(); var weights = new List<float>();
        var reposeOf = new Dictionary<int, Matrix4x4>();
        Matrix4x4 Repose(int db)
        {
            if (reposeOf.TryGetValue(db, out var r)) return r;
            Matrix4x4.Invert(donor.Bones[db].BindWorld, out var inv);
            return reposeOf[db] = inv * Matrix4x4.CreateScale(scale) * target.Bones[map[db]].BindWorld;
        }
        foreach (var s in BfresBuilder.ReadShapes(plain).Where(s => s.Mesh.Lods.Count > 0 && s.Material.Contains("Skin", StringComparison.OrdinalIgnoreCase) && !s.Material.Contains("Fin", StringComparison.OrdinalIgnoreCase)))
        {
            var m = s.Mesh.Mesh;
            for (int v = 0; v < m.VertexCount; v++)
            {
                var p = Vector3.Zero; float tw = 0;
                var w = new Dictionary<int, float>();
                for (int k = 0; k < K; k++)
                {
                    float wt = m.Weights[v * K + k]; int db = m.BoneIndices[v * K + k];
                    if (wt <= 0 || db < 0 || db >= map.Length || map[db] < 0) continue;
                    p += wt * Vector3.Transform(m.Positions[v], Repose(db));
                    tw += wt;
                    w[map[db]] = w.GetValueOrDefault(map[db]) + wt;
                }
                if (tw < 0.5f) continue;
                pos.Add(p / tw);
                var top = w.OrderByDescending(kv => kv.Value).Take(K).ToList();
                float sum = top.Sum(kv => kv.Value);
                for (int k = 0; k < K; k++)
                {
                    bones.Add(k < top.Count ? top[k].Key : 0);
                    weights.Add(k < top.Count ? top[k].Value / sum : 0);
                }
            }
        }
        return pos.Count == 0 ? null : new BodyDonor { Name = Path.GetFileName(path).Split('.')[0], Positions = [.. pos], Bones = [.. bones], Weights = [.. weights] };
    }
}
