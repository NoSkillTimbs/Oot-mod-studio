using System.Text.Json;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Materials;

/// Which game models reference each texture name. Built once by reading every model of the game dump (about a minute),
/// then cached on disk next to the other caches. Used to hand out only texture names no other model uses: a name the
/// default head armour also samples (Player_Child_Face_Alb) would show the new image on that armour too.
public sealed class TextureOwners
{
    /// texture name → model romfs paths that reference it
    public Dictionary<string, HashSet<string>> Users { get; } = new(StringComparer.Ordinal);

    public void Add(string model, IEnumerable<string> textures)
    {
        foreach (var t in textures)
        {
            if (!Users.TryGetValue(t, out var s)) Users[t] = s = new HashSet<string>(StringComparer.Ordinal);
            s.Add(model);
        }
    }

    public IReadOnlyCollection<string> UsersOf(string texture) => Users.TryGetValue(texture, out var s) ? s : [];

    /// True when only <paramref name="model"/> or another model of the same character (see <see cref="SameCharacter"/>)
    /// references the texture.
    public bool OnlyUsedBySameCharacter(string texture, string model) => UsersOf(texture).All(m => SameCharacter(m, model));

    /// True when two model paths are the same character: equal, or one is the other's cutscene copy
    /// (Model/Player_Child_Op.Player_Child_Op.bfres.zs is Young Link in the opening, which shares most of his textures,
    /// so a new image under those names shows on him there too, as the same character should).
    public static bool SameCharacter(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        string sa = Stem(a), sb = Stem(b);
        return sa.Length > 0 && sb.Length > 0 && (sa == sb + "_Op" || sb == sa + "_Op");
        static string Stem(string p)
        {
            var f = Path.GetFileName(p);
            int i = f.IndexOf('.');
            return i > 0 ? f[..i] : "";
        }
    }

    /// Shared engine textures (skin LUTs, tiled detail normals, common eye maps): named CmnTex, or referenced by many
    /// models (20 or more, like the tiled skin detail normal: Young Link's vest maps are shared by his 4 outfit models and
    /// the Kokiri fabric tile by 14 Kokiri models, and those are still theirs). They belong to no
    /// character, so keeping them on a new part is not keeping the target's detail maps. A texture named after the
    /// target character (<paramref name="targetName"/>) is always the target's own, and one named after any other character is
    /// that one's: the townspeople share each other's clothes under such names (CmnTex_Chara_Mt_Cloth_Npc_Hylia_WN_003_Nrm), and
    /// an import that kept them had the folds and shadows of a dress on its hair, as stripes.
    public bool IsCommon(string texture, string? targetName = null) =>
        (targetName == null || !texture.Contains(targetName, StringComparison.Ordinal)) &&
        (texture.Contains("CmnTex", StringComparison.Ordinal) && !OfACharacter(texture) || UsersOf(texture).Count >= 20);

    HashSet<string>? _projects;

    /// A shared character texture laid out for one model: its name holds the name of a model the game has.
    bool OfACharacter(string texture)
    {
        if (!texture.StartsWith("CmnTex_Chara_", StringComparison.Ordinal)) return false;
        var projects = _projects ??= Users.Values.SelectMany(m => m).Select(m => Path.GetFileName(m).Split('.')[0]).ToHashSet(StringComparer.Ordinal);
        var words = texture.Split('.')[0].Split('_');
        for (int a = 2; a < words.Length; a++) for (int n = 2; a + n <= words.Length; n++) if (projects.Contains(string.Join('_', words, a, n))) return true;
        return false;
    }

    /// Part of the kept file's name: raised when what is indexed changes. 2: files that couldn't be read were left out for good.
    const int CacheSchema = 2;

    /// Reads which textures the models use, several at a time; one that couldn't be read is read once more, and is in
    /// <paramref name="unread"/> when it still can't (a file that is read but isn't a model uses no texture).
    internal static TextureOwners Read(IReadOnlyList<string> models, Func<string, byte[]?> plain, out List<string> unread, IProgress<(double, string)>? progress = null)
    {
        var used = new List<string>?[models.Count]; int done = 0;
        void One(int i)
        {
            byte[]? bytes;
            try { bytes = plain(models[i]); } catch (Exception) { return; }
            var names = new List<string>();
            if (bytes != null) try { names.AddRange(ResLoader.Load(bytes).Models.SelectMany(m => m.Materials).SelectMany(m => m.TextureRefs ?? [])); } catch (Exception e) when (e is not OutOfMemoryException) { }
            used[i] = names;
            int n = Interlocked.Increment(ref done);
            if (n % 50 == 0) progress?.Report((n / (double)models.Count, $"indexing which models use which textures ({n:N0}/{models.Count:N0}, once)"));
        }
        using (Throttle.Lowered()) Parallel.For(0, models.Count, Throttle.CpuOptions(), One);
        for (int i = 0; i < used.Length; i++) if (used[i] == null) One(i);
        unread = [.. models.Where((_, i) => used[i] == null)];
        var idx = new TextureOwners();
        for (int i = 0; i < used.Length; i++) if (used[i] is { } names) idx.Add(models[i], names);
        return idx;
    }

    static readonly object Lock = new();
    static TextureOwners? _loaded;
    static string? _loadedKey;

    /// The index for the studio's game dump (cached in memory and on disk).
    public static TextureOwners For(Studio studio, IProgress<(double, string)>? progress = null)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var models = van.Paths.Where(p => p.StartsWith("Model/", StringComparison.Ordinal) && p.EndsWith(".bfres.zs", StringComparison.Ordinal) && !p.Contains(".anim.", StringComparison.Ordinal))
                              .OrderBy(p => p, StringComparer.Ordinal).ToList();
        string key = $"{van.Key}|{models.Count}|v{CacheSchema}";
        lock (Lock)
        {
            if (_loaded != null && _loadedKey == key) return _loaded;
            string file = Path.Combine(AppPaths.Local,
                $"texture_owners_{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12]}.json");
            var idx = new TextureOwners();
            try
            {
                if (File.Exists(file))
                {
                    var d = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(file));
                    if (d != null) { foreach (var (t, m) in d) idx.Users[t] = new HashSet<string>(m, StringComparer.Ordinal); _loaded = idx; _loadedKey = key; return idx; }
                }
            }
            catch { idx = new TextureOwners(); }
            idx = Read(models, p => ModdedRomfs.ReadGame(studio, p)?.Plain, out var unread, progress);
            if (unread.Count * 2 > models.Count) throw new InvalidDataException($"{unread.Count} of {models.Count} models couldn't be read from the game dump (first: {unread[0]}).");
            // some couldn't be read: used now, read again next time
            if (unread.Count == 0) try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, JsonSerializer.Serialize(idx.Users.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(x => x, StringComparer.Ordinal).ToArray())));
            }
            catch { }
            _loaded = idx; _loadedKey = key;
            return idx;
        }
    }
}

/// The texture names a build may write new images under: the target character's own names (those its materials
/// reference, plus unreferenced ones of its in the game files) that exist in the game, that no other character's
/// model uses (its own cutscene copy may), and that nothing left unchanged in the built file still references.
public sealed class TextureNamePool
{
    readonly List<string> _free;
    readonly HashSet<string> _given = new(StringComparer.Ordinal);
    int _fresh;
    readonly string _model;

    /// <param name="candidates">the target's own names in preference order</param>
    /// <param name="exists">true when the game ships a texture of that name (the target's own names are reused before new
    /// ones are made up: they replace a file instead of adding one, and its cutscene copy shows them too)</param>
    /// <param name="owners">who references each texture; null = trust the candidates</param>
    /// <param name="targetModel">the target's romfs path, as in <paramref name="owners"/></param>
    /// <param name="stillUsed">names a kept part or an unchanged game material of the built file still references</param>
    public TextureNamePool(IEnumerable<string> candidates, Func<string, bool> exists, TextureOwners? owners, string targetModel, IEnumerable<string> stillUsed, string modelName)
    {
        _model = modelName;
        var used = new HashSet<string>(stillUsed, StringComparer.Ordinal);
        _free = candidates.Distinct(StringComparer.Ordinal)
            .Where(n => exists(n) && !used.Contains(n) && (owners == null || owners.OnlyUsedBySameCharacter(n, targetModel))).ToList();
    }

    public string Model => _model;
    /// Names that can still be handed out.
    public IReadOnlyList<string> Free => _free.Where(n => !_given.Contains(n)).ToList();
    /// How many names had to be made up (new Tex/ files; the game loads them by the name the model gives).
    public int Fresh => _fresh;

    /// Marks names as in use (referenced as they are by the built file), so they are never handed out.
    public void Reserve(IEnumerable<string> names) { foreach (var n in names) _given.Add(n); }

    /// The preferred name when free, else a free name with the same suffix (_Alb, _Nrm, …), else any free name, else a new one.
    public string Take(string? preferred, string suffix)
    {
        if (preferred != null && _free.Contains(preferred) && _given.Add(preferred)) return preferred;
        foreach (var n in _free) if (n.EndsWith(suffix, StringComparison.Ordinal) && _given.Add(n)) return n;
        foreach (var n in _free) if (_given.Add(n)) return n;
        return $"Mt_Imp{_fresh++}_{_model}{suffix}";
    }
}
