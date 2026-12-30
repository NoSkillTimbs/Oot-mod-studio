using System.Collections.Concurrent;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Write;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// Which body a game clip archive was made on. A fitted joint is as long as the clip has it plus the new model's rest less the
/// old one's, so clips fitted from another body than their own keep the difference: the skeleton file of some sets is a stock
/// man's although the clips carry a woman's or a child's lengths (a neck came out 1.3 times too long, shins two thirds), and a
/// set without one, played by several characters, was made on one of them. The clips say it: a joint they hold still has its
/// body's own length.
public static class ClipBody
{
    /// Within this (metres) a body is the clips' own; up to the second, the one the game names stays.
    const float Same = 0.005f, Near = 0.02f;
    /// This many joints must be held still for a clip to tell, and so many clips of a set are asked at most.
    const int Joints = 3, Most = 40;

    static readonly string[] Body = [.. new[] { "Clavicle", "Arm_1", "Arm_2", "Wrist", "Leg_1", "Leg_2", "Ankle" }.SelectMany(b => new[] { b + "_L", b + "_R" }), "Spine_1", "Spine_2", "Neck"];

    static readonly ConcurrentDictionary<(string Dump, string Archive, string Model), string> Known = new();

    /// The romfs path of the model or skeleton file the clips of <paramref name="archive"/> (romfs path) are fitted from for the
    /// character of <paramref name="gameModel"/>: the set's skeleton file, else that model, unless another body is clearly theirs.
    /// <param name="plain">the archive, when it is already read</param>
    public static string Of(Studio studio, string archive, string gameModel, byte[]? plain = null) =>
        Known.GetOrAdd((studio.DumpKey, archive, gameModel), _ =>
        {
            string named = Named(studio, archive, gameModel);
            try { return (plain ?? Game(studio, archive)) is { } a ? Choose(named, Others(studio, archive, gameModel), Lengths(a), p => Rest(studio, p)).Path : named; }
            catch (Exception e) when (Unreadable(e)) { return named; }
        });

    static bool Unreadable(Exception e) => e is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException;

    /// The body the game names for an archive.
    internal static string Named(Studio studio, string archive, string gameModel) =>
        ResourcePaths.Skeleton(Project(archive)) is var sk && studio.Vanilla?.Exists(sk) == true ? sk : gameModel;

    static string Project(string archive) => Path.GetFileName(archive).Split('.')[0];
    internal static byte[]? Game(Studio studio, string path) => studio.Vanilla?.Read(path) is { } z ? studio.Game.Decompress(z, path) : null;

    /// The character's own model, the one the set is named after, then those of the others that play it.
    internal static IEnumerable<string> Others(Studio studio, string archive, string gameModel)
    {
        yield return gameModel;
        string set = Project(archive);
        for (string n = set; n.LastIndexOf('_') is var at and > 0;)
            if (studio.Vanilla!.Exists(ResourcePaths.Model(n = n[..at], n))) { yield return ResourcePaths.Model(n, n); break; }
        ActorIndex index;
        try { index = ActorIndex.For(studio); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException) { yield break; }
        foreach (var a in index.Actors.Values) if (a.ModelPath is { } m && a.AnimationResources.Contains(set)) yield return m;
    }

    internal static Dictionary<string, float>? Rest(Studio studio, string path) => Game(studio, path) is { } b ? Rest(b) : null;

    internal static Dictionary<string, float> Rest(byte[] b)
    {
        var res = new Dictionary<string, float>(StringComparer.Ordinal); foreach (var x in PlayerModel.Bones(b)) res.TryAdd(x.Name, x.Translation.Length());
        return res;
    }

    /// What to look at in a set written for a model: the joint its clips hold furthest from the model's own length, when that is
    /// more than a tenth off (a neck or an arm pulled out in game); null when every one is right.
    internal static string? Stretched(string set, byte[] written, Dictionary<string, float> model)
    {
        List<Dictionary<string, float>> clips;
        try { clips = Lengths(written, int.MaxValue); } catch (Exception e) when (Unreadable(e)) { return null; }
        var off = clips.SelectMany(c => c).Where(j => model.GetValueOrDefault(j.Key) > Same).Select(j => (j.Key, Times: j.Value / model[j.Key])).Where(j => MathF.Abs(j.Times - 1) > 0.1f).ToList();
        if (off.Count == 0) return null;
        var (joint, times) = off.MaxBy(j => MathF.Abs(j.Times - 1));
        return $"{set}: {joint} is {times.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} times the model's own length in some of its clips; it can look stretched there";
    }

    /// The lengths each body clip holds its joints at; clips that hold too few are left out.
    internal static List<Dictionary<string, float>> Lengths(byte[] archive, int most = Most)
    {
        var img = new BfresImage(archive); int first = img.Ptr(0x58);
        var body = Fska.Names(img).Select((n, i) => (Name: n, At: first + i * Fska.ClipSize)).Where(c => !c.Name.StartsWith("Face_", StringComparison.Ordinal) && !c.Name.StartsWith("EyeScroll", StringComparison.Ordinal)).ToList();
        int step = Math.Max(1, (int)Math.Ceiling(body.Count / (double)most)); var res = new List<Dictionary<string, float>>();
        for (int i = 0; i < body.Count; i += step)
        {
            var held = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var b in Fska.Read(img, body[i].At).Bones)
                if (Body.Contains(b.Name) && (b.Flags & FskaBone.BaseTranslate) != 0 && b.Base.Length >= 3 && !b.Curves.Any(c => c.Target is 16 or 20 or 24)) held[b.Name] = new Vector3(b.Base[^3], b.Base[^2], b.Base[^1]).Length();
            if (held.Count >= Joints) res.Add(held);
        }
        return res;
    }

    /// How far the clips are from a body: the middle clip's largest difference (metres).
    internal static float Off(List<Dictionary<string, float>> clips, Dictionary<string, float> rest)
    {
        var each = clips.Select(c => c.Where(j => rest.ContainsKey(j.Key)).Select(j => MathF.Abs(j.Value - rest[j.Key])).ToList()).Where(d => d.Count >= Joints).Select(d => d.Max()).Order().ToList();
        return each.Count == 0 ? float.MaxValue : each[each.Count / 2];
    }

    internal static (string Path, float Off, float NamedOff) Choose(string named, IEnumerable<string> others, List<Dictionary<string, float>> clips, Func<string, Dictionary<string, float>?> rest)
    {
        if (clips.Count == 0 || rest(named) is not { } r) return (named, 0, 0);
        float have = Off(clips, r); if (have <= Near || have == float.MaxValue) return (named, have, have);
        // the clips' own body fits to the millimetre; the nearest of those that don't (a boss's portrait set is played by seventy) says nothing
        foreach (var p in others.Where(p => p != named).Distinct(StringComparer.Ordinal))
            if (rest(p) is { } o && Off(clips, o) is var off && off <= Same) return (p, off, have);
        return (named, have, have);
    }
}
