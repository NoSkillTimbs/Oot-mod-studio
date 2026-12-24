using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Import.Check;
using OotModStudio.Import.Swap;
using OotModStudio.Restbl;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// The skirt check (<see cref="DressCheck"/>) on a mod's playable characters, for the mod check. Kept per model and its
/// time, as the clip check's findings are.
static class DressFindings
{
    static readonly Dictionary<string, ModFinding?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<ModFinding> For(Studio studio, ModVariant v)
    {
        string Full(string p) => Path.Combine(v.RomfsDir, p.Replace('/', Path.DirectorySeparatorChar));
        string Stamp(string p) => new FileInfo(Full(p)) is { Exists: true } f ? $"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}" : p;
        byte[]? Game(string p) => ModdedRomfs.ReadGame(studio, p)?.Plain;
        byte[]? Read(string p)
        {
            if (!File.Exists(Full(p))) return null;
            var raw = File.ReadAllBytes(Full(p));
            return GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw;
        }
        foreach (var ch in PlayerFit.Characters(v.Files))
        {
            string player = PlayerFit.ModelName(ch.Model)!.EndsWith("_Adult", StringComparison.Ordinal) ? "Player_Adult" : "Player_Child";
            var cloth = ch.Cloth.Where(p => !p.Contains("_Inventory", StringComparison.Ordinal)).ToList();
            ModFinding? found = null;
            try
            {
                string pack = ResourcePaths.ActorPack(player), key = string.Join("|", cloth.Prepend(pack).Prepend(ch.Model).Select(Stamp)) + (studio.HasGame ? studio.DumpKey : "");
                bool known; lock (Cache) known = Cache.TryGetValue(key, out found);
                if (!known)
                {
                    // a character moving with the game's own cloth file: the one the player's pack names
                    var bytes = (cloth.Count > 0 ? cloth : ClothOf(Read(pack), player)).Select(p => Read(p) ?? Game(p)).OfType<byte[]>();
                    if (Read(ch.Model) is { } model && DressCheck.Check(model, bytes, player, Game) is { } f)
                        found = new(f.Often ? FindingLevel.Warning : FindingLevel.Info, f.Text, ch.Model);
                    lock (Cache) { if (Cache.Count > 32) Cache.Clear(); Cache[key] = found; }
                }
            }
            catch (Exception e) when (DressCheck.Expected(e)) { found = new(FindingLevel.Info, $"The skirt check couldn't run on the model ({e.Message}).", ch.Model); }
            if (found != null) yield return found;
        }
    }

    /// The cloth files a player pack names (its ControllerSet's ClothList).
    internal static IEnumerable<string> ClothOf(byte[]? pack, string player)
    {
        var (_, cs) = Controllers(pack, player);
        return (cs?.GetValueOrDefault("ClothList") as List<object?> ?? []).OfType<Dictionary<string, object?>>()
            .Select(e => e.GetValueOrDefault("Path") as string).OfType<string>().Select(ResourcePaths.ClothName).OfType<string>().Select(ResourcePaths.Cloth);
    }

    /// The helper-bone document an actor's pack names (merged), or null.
    internal static Dictionary<string, object?>? HelperOf(byte[]? pack, string actor) =>
        Controllers(pack, actor) is var (files, cs) && (cs?.GetValueOrDefault("HelperBoneList") as List<object?>)?.OfType<Dictionary<string, object?>>().FirstOrDefault()?.GetValueOrDefault("FilePath") is string path
            ? ActorPacks.Merged(files, ResourcePaths.Member(path)) : null;

    static (Dictionary<string, byte[]> Files, Dictionary<string, object?>? Set) Controllers(byte[]? pack, string actor)
    {
        if (pack == null) return ([], null);
        var files = GameSarc.Read(pack);
        if (ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) return (files, null);
        return (files, ModelSwap.CharacterControllerSet(files, comps.Where(kv => kv.Value is string).ToDictionary(kv => kv.Key, kv => ResourcePaths.Member((string)kv.Value!)), out _));
    }
}
