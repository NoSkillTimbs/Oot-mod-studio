using System.Text.RegularExpressions;

namespace OotModStudio.Import;

/// What a downloaded package (an archive, by its listing) holds for the importer, sorted by what each file is: the
/// bodies one could import (each once, however many formats it comes in), the models that go with them (weapons, effects),
/// the motion files, and more archives. The one it is imported with by itself is the first body.
public sealed partial class ModelPackage
{
    /// <param name="Inner">Names inside the package: one, or every motion of a folder.</param>
    public sealed record Part(IReadOnlyList<string> Inner, string Label);

    public List<Part> Bodies { get; } = [];
    public List<Part> Others { get; } = [];
    /// Motions by folder, then one by one.
    public List<Part> Motions { get; } = [];
    public List<Part> Archives { get; } = [];

    /// Something to ask: another body, motions beside the model, or only archives inside.
    public bool Ask => Bodies.Count > 1 || Bodies.Count + Others.Count > 0 && Motions.Count > 0 || Motions.Count > 1 || Bodies.Count + Others.Count + Motions.Count == 0 && Archives.Count > 0;
    public IEnumerable<Part> All => Bodies.Concat(Motions).Concat(Others).Concat(Archives);

    static string Ext(string n) => Path.GetExtension(n).ToLowerInvariant();
    static string Name(string n) => n[(n.LastIndexOf('/') + 1)..];
    static string Folder(string n) => n.LastIndexOf('/') is > 0 and var c ? n[..c] : "";

    /// A motion by its type, or a model type whose name or folder says it is one.
    public static bool IsMotion(string inner) => Ext(inner) is ".psa" || Ext(inner) is ".hkx" && !HavokSetup().IsMatch(inner) || FileIdentification.IsAnimationFile(inner) && MotionName().IsMatch(inner);

    [GeneratedRegex(@"(^|[/_\-. ])(anim(ation)?s?|motions?|mot|mocap)([/_\-. ]|$)", RegexOptions.IgnoreCase)] private static partial Regex MotionName();
    /// A Havok character's own set-up beside its motions: its skeleton, its rules, its lists.
    [GeneratedRegex(@"(^|/)[^/]*(skeleton|behaviou?r|character|project)( ?_?\d+)?\.hkx$", RegexOptions.IgnoreCase)] private static partial Regex HavokSetup();
    /// What exporters add to a second copy of the same model.
    [GeneratedRegex(@"([_\-. ]?(3ds ?max|collada ?max|maya|blender|unity|unreal|ue\d?|ascii|binary|fbx|gltf|dae|obj)|(?<=\d)out)$", RegexOptions.IgnoreCase)] private static partial Regex FormatTag();

    /// <param name="pick">the model it is imported with by itself (<see cref="FileIdentity.InnerPath"/>); null when it holds none</param>
    public static ModelPackage Of(IReadOnlyList<(string Name, long Size)> entries, string? pick, Func<string, bool> extra)
    {
        var p = new ModelPackage(); var files = entries.Where(e => !e.Name.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase)).ToList();
        var models = files.Where(e => FileIdentification.IsSourceModelFile(e.Name) && (!IsMotion(e.Name) || e.Name == pick)).ToList();
        // one body in several formats is one; the same file name twice in one format is two outfits
        static string Stem(string n) { string s = Path.GetFileNameWithoutExtension(Name(n)); for (string t; (t = FormatTag().Replace(s, "")).Length > 2 && t != s;) s = t; return s.ToLowerInvariant(); }
        var seen = new List<(string Name, long Size)>();
        foreach (var g in models.GroupBy(m => Stem(m.Name)))
        {
            var lead = g.OrderByDescending(m => m.Name == pick).ThenByDescending(m => m.Size).First();
            seen.AddRange(g.Where(m => Ext(m.Name) == Ext(lead.Name) && Name(m.Name).Equals(Name(lead.Name), StringComparison.OrdinalIgnoreCase)));
        }
        long most = seen.Where(m => m.Name == pick).Select(m => m.Size).FirstOrDefault(); bool same = seen.Select(m => Name(m.Name)).Distinct(StringComparer.OrdinalIgnoreCase).Count() < seen.Count;
        string Label(string n) => same && Folder(n) is { Length: > 0 } f ? $"{Name(n)}  ({f})" : Name(n);
        foreach (var m in seen.OrderByDescending(m => m.Name == pick).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            (m.Name == pick || !extra(m.Name) && pick != null && Ext(m.Name) == Ext(pick) && m.Size > 0.4 * most ? p.Bodies : p.Others).Add(new([m.Name], Label(m.Name)));
        var motions = files.Where(e => IsMotion(e.Name) && e.Name != pick).Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in motions.GroupBy(Folder).Where(g => g.Count() > 1)) p.Motions.Add(new([.. g], $"All {g.Count():N0} in {(g.Key.Length > 0 ? g.Key : "the package")}"));
        p.Motions.AddRange(motions.Select(m => new Part([m], Name(m))));
        p.Archives.AddRange(files.Where(e => FileIdentification.IsArchiveName(e.Name)).Select(e => new Part([e.Name], Name(e.Name))));
        return p;
    }

    /// The folder a package is unpacked into, whole: made once per archive, and removed when not used for two days.
    public static string Open(string archive)
    {
        string temp = Path.GetFullPath(Workspace.AppPaths.Temp), to = Path.Combine(temp, "pack_" + Path.GetFileName(Outfits.FolderOf(archive))["outfit_".Length..]), part = to + "." + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(temp);
        foreach (var old in Directory.GetDirectories(temp, "pack_*").Concat(Directory.GetDirectories(temp, "tar_*")).Where(d => !d.Equals(to, StringComparison.OrdinalIgnoreCase) && Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-2)))
            try { Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Directory.Exists(to)) { Directory.SetLastWriteTimeUtc(to, DateTime.UtcNow); return to; }
        try { Unpack(archive, part); Directory.Move(part, to); }
        catch (IOException) when (Directory.Exists(to)) { }
        finally { if (Directory.Exists(part)) try { Directory.Delete(part, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        return to;
    }

    /// Unpacks a package, and the archives inside that hold only pictures (a "textures.zip" beside the model) into a
    /// textures folder where they lie, where the importer looks for them.
    public static void Unpack(string archive, string dest)
    {
        Directory.CreateDirectory(dest); Mods.ModInspector.ExtractArchive(archive, dest);
        foreach (var inner in Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Where(FileIdentification.IsArchiveName).Take(9).ToList() is { Count: <= 8 } few ? few : [])
        {
            if (FileIdentification.ListArchive(inner) is not { Count: > 0 } l || !l.Any(e => FileIdentification.IsImageFile(e.Name)) || l.Any(e => FileIdentification.IsSourceModelFile(e.Name) || FileIdentification.IsArchiveName(e.Name))) continue;
            string to = Path.Combine(Path.GetDirectoryName(inner)!, "textures", Path.GetFileNameWithoutExtension(inner));
            try { if (!Directory.Exists(to)) { Directory.CreateDirectory(to); Mods.ModInspector.ExtractArchive(inner, to); } } catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException) { }
        }
    }
}
