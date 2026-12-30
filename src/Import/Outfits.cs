using System.Text.RegularExpressions;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Import;

/// What the adult player shows in one tunic instead of the import itself: another model file of the character, the same
/// file in another of its colour sets, or both. <see cref="Colours"/> is a folder of pictures named like the ones the
/// model uses ("Color02" beside "Color01"). An empty <see cref="File"/> is the import's own file.
public sealed record TunicLook(string File, string? Colours = null);

/// The other outfits of a character: found beside its model file (other files of the same name with another ending, other
/// colour folders, other archives), and opened when one is picked. Which belongs to which tunic is the user's choice
/// (<see cref="ImportSettings.Tunics"/>); <see cref="Swap.ImportTunics"/> writes them.
public static partial class Outfits
{
    /// The tunics besides the plain one, by the last word of the game's armour actors.
    public static readonly string[] Tunics = ["Goron", "Zora"];
    /// Where a mod keeps its copies, one folder per tunic, beside "source".
    public const string Folder = "outfits";

    public sealed record Found(TunicLook Look, string Name) { public override string ToString() => Name; }

    [GeneratedRegex(@"^(colou?rs?|skins?|variants?|alts?|palettes?)[ _-]?\d+$", RegexOptions.IgnoreCase)] private static partial Regex ColourSet();
    [GeneratedRegex(@"^(collada(max)?|opencollada|out|lod\d*|t-?pose|copy|backup|anim(ation)?s?|fbx|dae|obj|rig(ged)?|high|low|poly|eff(ect)?s?\d*|synchro|weapons?|wpn|ver|v?\d+)$", RegexOptions.IgnoreCase)] private static partial Regex NotAnOutfit();

    [GeneratedRegex(@"^(tripo|convert(ed)?|meshy|ai|models?|scene|character|untitled|final|export(ed)?|mesh|body|source|base|player|the|new|my|dark|light|king|queen|prince|princess|mr|mrs|dr|chara?|female|male|girl|boy)$", RegexOptions.IgnoreCase)] private static partial Regex AnyModel();

    /// Everything offered for <paramref name="file"/>: its other colours, the other files, and beside
    /// <paramref name="archive"/> (the archive it came from) the archives of the same character.
    public static List<Found> Beside(string file, string? archive = null)
    {
        var list = new List<Found>();
        try
        {
            file = Path.GetFullPath(file);
            foreach (var set in ColourSets(file).Skip(1)) list.Add(new(new("", Path.GetFileName(set)), Words(Path.GetFileName(set))));
            string dir = Path.GetDirectoryName(file)!, stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
            var near = Directory.EnumerateFiles(dir);
            // one folder per outfit: the folders beside the model's, when it was unpacked into one of its own
            if (Path.GetDirectoryName(dir) is { } up && Directory.EnumerateDirectories(up).Take(60).ToList() is { Count: > 1 and < 60 } beside)
                near = near.Concat(beside.Where(d => d != dir).SelectMany(d => Directory.EnumerateFiles(d)));
            foreach (var g in near.Where(f => FileIdentification.IsSourceModelFile(f) && SameCharacter(stem, Path.GetFileNameWithoutExtension(f)))
                                  .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase).Take(12))
            {
                var pick = g.OrderByDescending(f => Path.GetExtension(f).Equals(ext, StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => new FileInfo(f).Length).First();
                if (FileIdentification.AnimationOnly(pick) == null) list.Add(new(new(pick), g.Key));
            }
            var folders = Folders(file);
            // the mod's copy, or one opened long ago: the archive is unpacked again to look
            if (folders.Count == 0 && archive != null && IsArchive(archive) && File.Exists(archive) && ManyFolders(archive))
            {
                string there = ModelOf(archive); long size = new FileInfo(file).Length;
                folders = Folders(there).Append(new(new(there), FolderOutfit(Path.GetDirectoryName(there)!).Name)).Where(f => new FileInfo(f.Look.File).Length != size).ToList();
            }
            list.AddRange(folders.Where(f => !list.Any(l => l.Look == f.Look)));
            if (archive != null && Path.GetDirectoryName(Path.GetFullPath(archive)) is { } shelf)
                foreach (var a in Directory.EnumerateFiles(shelf).Where(f => IsArchive(f) && SameCharacter(Path.GetFileNameWithoutExtension(archive), Path.GetFileNameWithoutExtension(f))).Take(12))
                    list.Add(new(new(a), Path.GetFileNameWithoutExtension(a).Split(" - ")[^1]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// One folder per outfit, the model under the same name in each ("Racing/model.fbx", "Casual/source/model.gltf").
    static List<Found> Folders(string file)
    {
        var own = new DirectoryInfo(Path.GetDirectoryName(file)!);
        // never out into the folder where unpacked archives lie side by side
        static bool Shared(string dir) => new[] { AppPaths.Temp, Path.GetTempPath() }.Any(t => Path.TrimEndingDirectorySeparator(Path.GetFullPath(t)).Equals(dir, StringComparison.OrdinalIgnoreCase));
        for (int up = 0; up < 3 && own.Parent != null && !Shared(own.Parent.FullName); up++, own = own.Parent)
        {
            string inside = Path.GetRelativePath(own.FullName, file); var mine = FolderOutfit(own.FullName);
            var found = own.Parent.EnumerateDirectories().Take(60).Where(d => d.FullName != own.FullName && File.Exists(Path.Combine(d.FullName, inside)))
                .Select(d => (Dir: d, Is: FolderOutfit(d.FullName)))
                .Where(d => mine.Who != null ? d.Is.Who == mine.Who : d.Is.Who == null && SameCharacter(own.Name, d.Dir.Name))
                .OrderBy(d => d.Dir.Name, StringComparer.OrdinalIgnoreCase).Select(d => new Found(new(Path.Combine(d.Dir.FullName, inside)), d.Is.Name)).ToList();
            if (found.Count > 0) return found;
        }
        return [];
    }

    /// Whose outfit a folder holds and its name: as its info.json says ("chara", "outfit"), else the folder's own name.
    static (string? Who, string Name) FolderOutfit(string folder)
    {
        string name = Regex.Replace(Path.GetFileName(folder), @"^\d+[ _-]+(?=\D)", "");
        try
        {
            string info = Path.Combine(folder, "info.json");
            if (File.Exists(info) && new FileInfo(info).Length < 4 << 20 && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(info)) is System.Text.Json.Nodes.JsonObject o && o["chara"]?.ToString() is { Length: > 0 } who)
                return (who, (o["outfit"] as System.Text.Json.Nodes.JsonObject)?["name"]?.ToString() is { Length: > 0 } n ? n : name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { }
        return (null, name);
    }

    /// What to call a model: its info.json's character and outfit when it has one beside it, else its file name.
    public static string Title(string file)
    {
        try
        {
            string info = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)) ?? "", "info.json");
            if (File.Exists(info) && new FileInfo(info).Length < 4 << 20 && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(info)) is System.Text.Json.Nodes.JsonObject o
                && o["name"] is System.Text.Json.Nodes.JsonValue n && n.ToString() is { Length: > 0 and < 80 } who)
                return (o["outfit"] as System.Text.Json.Nodes.JsonObject)?["name"]?.ToString() is { Length: > 0 and < 80 } outfit ? $"{who} ({outfit})" : who;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { }
        return Path.GetFileName(file);
    }

    static bool ManyFolders(string archive) => (FileIdentification.ListArchive(archive) ?? []).Where(e => FileIdentification.IsSourceModelFile(e.Name))
        .GroupBy(e => Path.GetFileName(e.Name), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);

    /// Written beside the mod's copy of a model that came out of an archive: that archive, so its neighbours are still found.
    const string ArchiveFileName = ".archive";
    public static void WriteArchive(string copyFolder, string archive) => File.WriteAllText(Path.Combine(copyFolder, ArchiveFileName), Path.GetFullPath(archive));
    public static string? ArchiveOf(string copiedFile)
    {
        try
        {
            string p = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(copiedFile))!, ArchiveFileName);
            return File.Exists(p) && File.ReadAllText(p).Trim() is { Length: > 0 } a && File.Exists(a) ? a : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    static string Words(string set) => "Colours " + Regex.Match(set, @"\d+").Value.TrimStart('0');

    static bool IsArchive(string f) => FileIdentification.ArchiveExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase);

    /// Two names of one character: "Dancer" and "Dancer (Winter)", "Fighter Base" and "Fighter Gold", "ch01_00_name" and
    /// "ch01_04_name"; not the same name twice, nor "Robot 17" and "Robot 18". Names of downloads
    /// ("Console - Game - Kind - Name") must be of one game.
    public static bool SameCharacter(string a, string b)
    {
        string[] pa = a.Split(" - "), pb = b.Split(" - ");
        if (pa.Length > 2 || pb.Length > 2) { if (pa.Length < 3 || pb.Length < 3 || !pa.Take(2).SequenceEqual(pb.Take(2), StringComparer.OrdinalIgnoreCase)) return false; }
        static List<string> Split(string s) => [.. s.ToLowerInvariant().Split([' ', '_', '-', '(', ')', '[', ']', '.'], StringSplitOptions.RemoveEmptyEntries)];
        var x = Split(pa[^1]); var y = Split(pb[^1]);
        if (x.Count == 0 || y.Count == 0 || x.SequenceEqual(y)) return false;
        // numbered costumes: one number in the middle differs
        if (x.Count == y.Count && x.Count >= 3 && x[0] == y[0] && x[^1] == y[^1]
            && x.Zip(y).Where(p => p.First != p.Second).ToList() is [{ First: var m, Second: var n }] && m.All(char.IsDigit) && n.All(char.IsDigit)) return true;
        int same = 0; while (same < x.Count && same < y.Count && x[same] == y[same]) same++;
        // by a name they share, not by the word every export of a program starts with
        if (!x.Take(same).Any(w => w.Count(char.IsLetter) >= 3 && !AnyModel().IsMatch(w))) return false;
        return x.Skip(same).Concat(y.Skip(same)).All(w => !NotAnOutfit().IsMatch(w));
    }

    /// The folders of one model's colour sets, the one it is imported with first; empty when there is only one.
    public static IReadOnlyList<string> ColourSets(string file)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(file))!);
            for (int n = 0; n < 3 && dir?.Parent != null; n++, dir = dir.Parent)
                foreach (var home in dir.EnumerateDirectories().Where(d => Source.ModelImporter.PictureFolder(d.Name)).Append(dir))
                    if (home.EnumerateDirectories().Where(d => ColourSet().IsMatch(d.Name) && d.EnumerateFiles().Any(f => FileIdentification.IsImageFile(f.FullName)))
                            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => d.FullName).ToList() is { Count: > 1 } sets) return sets;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [];
    }

    /// The model a look shows, as read: from its archive when it is one, with the pictures of its colour set.
    public static SourceModel Read(TunicLook look, IProgress<(double, string)>? progress = null)
    {
        string file = ModelOf(look.File);
        var src = Source.ModelImporter.Load(file, progress);
        if (look.Colours != null) Recolour(src, file, look.Colours);
        return src;
    }

    /// A model's pictures from the first colour set swapped for those of the same name in another.
    static void Recolour(SourceModel src, string file, string set)
    {
        var sets = ColourSets(file);
        var to = sets.FirstOrDefault(s => Path.GetFileName(s).Equals(set, StringComparison.OrdinalIgnoreCase))
                 ?? throw new FileNotFoundException($"the colours \"{set}\" aren't beside {Path.GetFileName(file)} any more");
        string? Other(string? picture) =>
            picture != null && sets.FirstOrDefault(s => picture.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) is { } from
            && Path.Combine(to, Path.GetRelativePath(from, picture)) is var there && File.Exists(there) ? there : picture;
        foreach (var m in src.Materials) { m.AlbedoFile = Other(m.AlbedoFile); m.NormalFile = Other(m.NormalFile); m.OpacityFile = Other(m.OpacityFile); m.EmissiveFile = Other(m.EmissiveFile); }
    }

    /// Where an archive is unpacked, once: the app's temp folder.
    public static string FolderOf(string file) => Path.Combine(AppPaths.Temp, $"outfit_{UnpackedCopies.Key(file)[..12]}");

    /// A download that packs an archive per character.
    static bool OnlyArchives(string file) => FileIdentification.ListArchive(file)?.Any(e => IsArchive(e.Name)) == true;

    /// The model file itself; an archive is unpacked once into the app's temp folder.
    public static string ModelOf(string file)
    {
        if (!IsArchive(file)) return file;
        string to = FolderOf(file);
        Mods.ModInspector.RoomFor(file);
        var id = FileIdentification.Identify(file);
        if (id.Kind != FileKind.SourceModel || id.InnerPath == null) throw new InvalidDataException($"{Path.GetFileName(file)} holds no character model{(id.Kind == FileKind.SourceAnimation ? ", only animations" : OnlyArchives(file) ? ", only more archives: unpack it and import one of those" : "")}");
        string inner = Path.GetFullPath(Path.Combine(to, id.InnerPath.Replace('/', Path.DirectorySeparatorChar)));
        if (!inner.StartsWith(Path.GetFullPath(to) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{Path.GetFileName(file)} names a file outside itself");
        UnpackedCopies.App.Make(to, file, () => ModelPackage.SizeOf(file), part => ModelPackage.Unpack(file, part));
        // a folder an older version of the app left half unpacked
        if (!File.Exists(inner)) { UnpackedCopies.App.Room(file, () => ModelPackage.SizeOf(file)); ModelPackage.Unpack(file, to); }
        return File.Exists(inner) ? inner : throw new FileNotFoundException($"{id.InnerPath} wasn't in {Path.GetFileName(file)}");
    }

    /// Copies the files of the looks into the mod (&lt;mod&gt;/outfits/&lt;tunic&gt;), so a rebuild has them, and returns them as
    /// the build record keeps them: the path inside the mod. All are copied before any folder is replaced (two tunics may
    /// change places); a replaced folder goes to the mod's backups. The import's own file (an empty path) has its copy already.
    public static Dictionary<string, TunicLook> Keep(IReadOnlyDictionary<string, TunicLook> looks, string modRoot, out Action undo)
    {
        var done = new List<(string Home, string? Aside)>();
        undo = () =>
        {
            foreach (var (home, aside) in Enumerable.Reverse(done))
                try { if (Directory.Exists(home)) Directory.Delete(home, true); if (aside != null) Directory.Move(aside, home); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        };
        var res = new Dictionary<string, TunicLook>(StringComparer.Ordinal);
        var moves = new List<(string New, string Home)>();
        foreach (var (tunic, look) in looks)
        {
            if (look.File.Length == 0) { res[tunic] = look; continue; }
            string home = Path.GetFullPath(Path.Combine(modRoot, Folder, tunic)), model = Path.GetFullPath(ModelOf(In(look, modRoot, "").File));
            res[tunic] = look with { File = $"{Folder}/{tunic}/{Path.GetFileName(model)}" };
            if (model.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { res[tunic] = look with { File = Path.GetRelativePath(modRoot, model).Replace('\\', '/') }; continue; }
            string fresh = home + ".new";
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            foreach (var (src, rel) in FileIdentification.CompanionFiles(model).Append((Source: model, Relative: Path.GetFileName(model))))
            { string to = Path.Combine(fresh, rel); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(src, to, true); }
            moves.Add((fresh, home));
        }
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        foreach (var (fresh, home) in moves)
        {
            string? was = null;
            if (Directory.Exists(home))
            {
                string aside = Path.Combine(modRoot, Backups.FolderName, stamp, Folder, Path.GetFileName(home));
                for (int i = 2; Directory.Exists(aside); i++) aside = Path.Combine(modRoot, Backups.FolderName, $"{stamp}-{i}", Folder, Path.GetFileName(home));
                Directory.CreateDirectory(Path.GetDirectoryName(aside)!); Directory.Move(home, aside);
                done.Add((home, was = aside));
            }
            Directory.Move(fresh, home);
            if (was == null) done.Add((home, null));
        }
        return res;
    }

    /// A look made whole: the import's own file for an empty path, the mod's for one inside it.
    public static TunicLook In(TunicLook look, string modRoot, string ownFile) =>
        look.File.Length == 0 ? look with { File = ownFile } : Path.IsPathRooted(look.File) ? look : look with { File = Path.Combine(modRoot, look.File.Replace('/', Path.DirectorySeparatorChar)) };
}
