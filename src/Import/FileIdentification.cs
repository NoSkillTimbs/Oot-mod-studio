using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OotModStudio.Import;

/// What a path is.
public enum FileKind
{
    Unknown,
    /// A folder: a mod (romfs/, exefs/ or game files inside), or one with nothing the studio recognises (the mod
    /// review says what's missing).
    FolderMod,
    /// A .zip / .7z / .rar mod package.
    ArchiveMod,
    /// The game dump (.nup).
    NupDump,
    /// A Switch game model (.bfres / .bfres.zs).
    GameModel,
    /// A Switch game texture (.bntx / .bntx.zs).
    GameTexture,
    /// A Havok animation or skeleton (.hkx).
    HavokAnimation,
    /// A model from another tool or game: FBX, glTF/GLB, OBJ, DAE, MMD .pmx, .blend/.blend1, N64 .zobj, ModLoader64 .pak; or a
    /// folder / archive with no mod in it that holds one (<see cref="FileIdentity.InnerPath"/>).
    SourceModel,
    /// An FBX / glTF / GLB / DAE that holds animations and no meshes.
    SourceAnimation,
    /// An image file made into a game texture of its name (PNG, DDS, TGA ...).
    Image,
    /// A 3DS character file (.zar / .gar / .lzs / .cmb / .ctxb).
    Ctr3ds,
    /// A Ship of Harkinian resource pack (.o2r / .otr): read as a source model.
    OtrPack,
}

/// <param name="Path">The full path identified.</param>
/// <param name="Reason">Why it was identified this way when that isn't plain from the name (a folder holding a model,
/// an animation-only FBX, a .pak that isn't ModLoader64's), or why it is <see cref="FileKind.Unknown"/>.</param>
/// <param name="Companions">The files that travel with a model file (textures, .bin buffers, .mtl): full paths.</param>
/// <param name="InnerPath">For a folder or archive that holds a model: the model (full path in a folder, entry name in
/// an archive). Null otherwise.</param>
public sealed record FileIdentity(string Path, FileKind Kind, string? Reason, IReadOnlyList<string> Companions, string? InnerPath)
{
    /// The model is inside the folder or archive at <see cref="Path"/>.
    public bool InContainer => InnerPath != null;
}

/// Decides, for a path (file, folder or archive), what it is and what goes with it. The single home of the app's file
/// type lists: every other list (model importer, image loader, animation import, open dialogs, "Open with", 3DS mode)
/// derives from these. Names are compared ignoring case; the content is looked at where that is cheap (archive
/// listings, magic bytes, a glTF's JSON, an FBX's object names).
public static class FileIdentification
{
    // ------------------------------------------------------------------ the lists (lower case, with the dot)

    /// Model files the model importer reads (Blender's .blend1, .blend2 backups too: <see cref="IsBlend"/>).
    public static readonly string[] ModelExtensions = [".fbx", ".gltf", ".glb", ".vrm", ".obj", ".dae", ".pmx", ".blend", ".zobj", ".o2r", ".otr", ".pak"];
    /// Image files made into textures, and found as a model's textures.
    public static readonly string[] ImageExtensions = [".png", ".tga", ".jpg", ".jpeg", ".bmp", ".gif", ".dds", ".tif", ".tiff", ".webp", ".psd"];
    /// Animation files the animation import reads (.blend backups too).
    public static readonly string[] AnimationExtensions = [".fbx", ".glb", ".gltf", ".dae", ".blend", ".psa", ".hkx"];
    /// Packages: mods and model downloads. All but .zip are read by 7-Zip.
    public static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar", ".tar", ".tgz", ".gz", ".tbz2", ".bz2", ".txz", ".xz", ".tzst", ".lzh", ".lha", ".cab", ".001"];
    /// 3DS character files.
    public static readonly string[] CtrExtensions = [".zar", ".gar", ".lzs", ".cmb", ".ctxb"];
    /// Files that travel with a model besides images: an OBJ's materials, a glTF's buffers, the hands another download gave it.
    static readonly string[] SideExtensions = [".mtl", ".bin", ".material", ".tmd2", ".mat", Source.MissingHands.Extension];
    /// Files that only a game mod holds (an archive or folder with one is a mod, not a model download).
    static readonly string[] GameFileExtensions = [".zs", ".bfres", ".bntx", ".sarc", ".byml", ".bgyml", ".pack", ".ips", ".pchtxt", ".bars", ".bwav", ".msbt", ".rstbl"];

    static bool Has(string[] list, string ext) => list.Contains(ext, StringComparer.OrdinalIgnoreCase);
    static string Ext(string path) => System.IO.Path.GetExtension(path);

    /// .blend, and Blender's backups of it (.blend1, .blend2, …).
    public static bool IsBlend(string path) => Regex.IsMatch(Ext(path), @"^\.blend\d*$", RegexOptions.IgnoreCase);

    public static bool IsImageFile(string path) => Has(ImageExtensions, Ext(path));
    public static bool IsArchiveName(string path) => Has(ArchiveExtensions, Ext(path));
    /// A model file by its name (the importer's types, .blend backups included).
    public static bool IsSourceModelFile(string path) => Has(ModelExtensions, Ext(path)) || IsBlend(path);
    /// An animation file by its name (.blend backups included).
    public static bool IsAnimationFile(string path) => Has(AnimationExtensions, Ext(path)) || IsBlend(path);
    /// A 3DS file by its name (".gar.lzs" too), that exists.
    public static bool IsCtrFile(string path) => Has(CtrExtensions, Ext(path)) && File.Exists(path);
    public static bool IsGameModelName(string name) =>
        EndsWithAny(name, ".bfres", ".bfres.zs", ".bfres.mc", ".bfres.mc.zs");
    public static bool IsGameTextureName(string name) => EndsWithAny(name, ".bntx", ".bntx.zs");

    /// An N64 model in any of the forms the importer takes: a .zobj or ModLoader64 play-as object, a ModLoader64 .pak,
    /// or a Ship of Harkinian .o2r/.otr pack. The import screen shows the N64 reshape option only for these.
    public static bool IsN64Model(string path) =>
        EndsWithAny(path, ".o2r", ".otr")
        || (Ext(path).Equals(".pak", StringComparison.OrdinalIgnoreCase) && File.Exists(path) && IsMl64Pak(path))
        || (File.Exists(path) && IsZobj(path));

    /// An N64 object: a .zobj, or (any name) a ModLoader64 play-as object, "MODLOADER64" at 0x5000.
    public static bool IsZobj(string path)
    {
        if (Ext(path).Equals(".zobj", StringComparison.OrdinalIgnoreCase)) return true;
        if (Ext(path).Length > 0 && !Ext(path).Equals(".bin", StringComparison.OrdinalIgnoreCase)) return false;   // only unnamed or .bin files are looked into
        var h = Head(path, 0x5000 + 11);
        return h.Length == 0x5000 + 11 && Encoding.ASCII.GetString(h, 0x5000, 11) == "MODLOADER64";
    }

    static bool EndsWithAny(string s, params string[] ends) => ends.Any(e => s.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// "*.fbx;*.gltf;…" for an open-file filter.
    public static string Patterns(IEnumerable<string> exts) => string.Join(";", exts.Select(e => "*" + e));
    /// The open-file pattern for model files (.blend1 included).
    public static string ModelPatterns => Patterns(ModelExtensions.Append(".blend1"));
    /// The open-file pattern for animation files (.blend1 included).
    public static string AnimationPatterns => Patterns(AnimationExtensions.Where(e => e != ".hkx").Append(".blend1").Append(".hkx"));
    /// The open-file pattern for 3DS files.
    public static string CtrPatterns => Patterns(CtrExtensions);

    // ------------------------------------------------------------------ by name

    /// What a name says, without looking inside (the path need not exist).
    public static FileKind KindOfName(string path)
    {
        string n = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        if (IsArchiveName(n)) return FileKind.ArchiveMod;
        if (n.EndsWith(".nup", StringComparison.OrdinalIgnoreCase)) return FileKind.NupDump;
        if (IsGameModelName(n)) return FileKind.GameModel;
        if (IsGameTextureName(n)) return FileKind.GameTexture;
        if (n.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) return FileKind.HavokAnimation;
        if (n.EndsWith(".psa", StringComparison.OrdinalIgnoreCase)) return FileKind.SourceAnimation;
        if (EndsWithAny(n, ".o2r", ".otr")) return FileKind.OtrPack;
        if (Has(CtrExtensions, Ext(n))) return FileKind.Ctr3ds;
        if (IsSourceModelFile(n)) return FileKind.SourceModel;
        if (IsImageFile(n)) return FileKind.Image;
        return FileKind.Unknown;
    }

    // ------------------------------------------------------------------ the whole decision

    /// What <paramref name="path"/> is. A path that doesn't exist is identified by its name.
    public static FileIdentity Identify(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        if (Directory.Exists(full)) return IdentifyContainer(full, FolderEntries(full), FileKind.FolderMod, inFolder: true);
        var kind = KindOfName(full);
        bool exists = File.Exists(full);
        if (!exists) return new(full, kind, null, [], null);
        switch (kind)
        {
            case FileKind.ArchiveMod:
                var entries = ListArchive(full);
                return entries == null ? new(full, kind, null, [], null) : IdentifyContainer(full, entries, FileKind.ArchiveMod, inFolder: false);
            case FileKind.SourceModel:
            {
                if (AnimationOnly(full) is { } why) return new(full, FileKind.SourceAnimation, why, [], null);
                string? reason = Ext(full).Equals(".pak", StringComparison.OrdinalIgnoreCase) && !IsMl64Pak(full)
                    ? "not a ModLoader64 pak (Unreal Engine and Quake paks are other formats)" : null;
                return new(full, kind, reason, CompanionFiles(full).Select(c => c.Source).ToList(), null);
            }
            case FileKind.SourceAnimation:
                return new(full, kind, "an Unreal animation", [], null);
            case FileKind.Unknown:
                return ByContent(full);
            default:
                return new(full, kind, null, [], null);
        }
    }

    /// A file whose name says nothing: its first bytes.
    static FileIdentity ByContent(string full)
    {
        if (IsZobj(full)) return new(full, FileKind.SourceModel, "an N64 play-as object (MODLOADER64 header)", [], null);
        var h = Head(full, 32);
        string Ascii(int n) => h.Length >= n ? Encoding.ASCII.GetString(h, 0, n) : "";
        FileIdentity As(FileKind k, string why) => new(full, k, why, [], null);
        if (Ascii(4) == "FRES") return As(FileKind.GameModel, "a game model (FRES)");
        if (Ascii(4) == "BNTX") return As(FileKind.GameTexture, "a game texture (BNTX)");
        if (Ascii(4) == "glTF") return As(FileKind.SourceModel, "a binary glTF");
        if (Ascii(18) == "Kaydara FBX Binary") return As(FileKind.SourceModel, "an FBX");
        if (h.Length >= 12 && IsMl64Pak(full)) return As(FileKind.SourceModel, "a ModLoader64 pak");
        if (IsArchiveMagic(h)) return ListArchive(full) is { } inside ? IdentifyContainer(full, inside, FileKind.ArchiveMod, inFolder: false) : As(FileKind.ArchiveMod, "a zip / 7z / rar archive");
        if (IsZstd(h)) return As(FileKind.Unknown, "a zstd-compressed file that isn't named like a game model or texture");
        if (Ascii(4) == "Yaz0") return As(FileKind.Unknown, "a Yaz0-compressed file (N64 / 3DS data) the studio doesn't open on its own");
        return As(FileKind.Unknown, "not a mod, dump, model, animation or texture");
    }

    static bool IsMl64Pak(string full)
    {
        var h = Head(full, 12);
        return h.Length == 12 && Encoding.ASCII.GetString(h, 0, 11) == "ModLoader64" && h[11] == 0;
    }

    static bool IsZstd(byte[] h) => Containers.GameZstd.IsZstd(h);

    /// A romfs file named without ".zs" (the game reads it as it is) whose bytes are a zstd frame. The game ships every
    /// such file uncompressed. Lichii copes with a compressed one; Hookshot and Ocarina Reborn don't. A compressed
    /// Phive/Cloth/*.bphcl (a reference mod's) leaves the player without cloth, and the first gameplay frame
    /// crashes. Such a file is installed (and imported) decompressed.
    public static bool IsZstdUnderPlainName(string romfsPath, ReadOnlySpan<byte> head) =>
        !romfsPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) && Containers.GameZstd.IsZstd(head);

    /// Zip ("PK"), 7z ("7z¼¯'"), RAR ("Rar!"), gzip, bzip2, xz, cabinet.
    public static bool IsArchiveMagic(ReadOnlySpan<byte> h) =>
        (h.Length >= 4 && h[0] == 'P' && h[1] == 'K' && h[2] is 3 or 5 or 7)
        || (h.Length >= 6 && h[0] == '7' && h[1] == 'z' && h[2] == 0xBC && h[3] == 0xAF && h[4] == 0x27 && h[5] == 0x1C)
        || (h.Length >= 4 && h[0] == 'R' && h[1] == 'a' && h[2] == 'r' && h[3] == '!')
        || (h.Length >= 3 && h[0] == 0x1F && h[1] == 0x8B && h[2] == 8) || (h.Length >= 4 && h[0] == 'B' && h[1] == 'Z' && h[2] == 'h' && h[3] is >= (byte)'1' and <= (byte)'9')
        || (h.Length >= 6 && h[0] == 0xFD && h[1] == '7' && h[2] == 'z' && h[3] == 'X' && h[4] == 'Z' && h[5] == 0) || h.StartsWith("MSCF"u8);

    /// A file that is a zip / 7z / rar by its bytes.
    public static bool IsArchiveFile(string path) => IsArchiveMagic(Head(path, 8));

    static byte[] Head(string path, int n)
    {
        try
        {
            using var f = File.OpenRead(path);
            var b = new byte[n];
            int got = 0, r;
            while (got < n && (r = f.Read(b, got, n - got)) > 0) got += r;
            return got == n ? b : b[..got];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // ------------------------------------------------------------------ folders and archives

    /// Every file in a folder, relative ('/' separated), with its size.
    static List<(string Name, long Size)> FolderEntries(string dir)
    {
        var l = new List<(string, long)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                l.Add((System.IO.Path.GetRelativePath(dir, f).Replace('\\', '/'), new FileInfo(f).Length));
                if (l.Count > 50_000) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return l;
    }

    /// The entries of a zip (read here) or a 7z / rar (listed by 7-Zip); null when it can't be listed.
    public static List<(string Name, long Size)>? ListArchive(string archive)
    {
        try
        {
            if (Mods.ModInspector.Untarred(archive) is var tar && tar != archive) return Mods.ModInspector.List7z(tar);
            if (Head(archive, 2) is [(byte)'P', (byte)'K'])
            {
                using var z = Containers.ZipNames.Open(archive);
                return z.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => (e.FullName.Replace('\\', '/'), e.Length)).ToList();
            }
            return Mods.ModInspector.List7z(archive);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// A folder or archive is a mod when it has romfs/ or exefs/, or a file only a game mod has; else, when it holds a
    /// model, the model (the largest when there are several); else a mod (the review says what's missing).
    static FileIdentity IdentifyContainer(string full, List<(string Name, long Size)> entries, FileKind modKind, bool inFolder)
    {
        static string[] Parts(string n) => n.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var useful = entries.Where(e => !Parts(e.Name).Any(p => p.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))).ToList();
        bool mod = useful.Any(e => Parts(e.Name).SkipLast(1).Any(p => p.Equals("romfs", StringComparison.OrdinalIgnoreCase) || p.Equals("exefs", StringComparison.OrdinalIgnoreCase))
                                  || EndsWithAny(e.Name, GameFileExtensions));
        if (mod) return new(full, modKind, null, [], null);
        var models = useful.Where(e => IsSourceModelFile(e.Name) && !IsBlendBackupOfAnother(e.Name, useful)).ToList();
        // motions beside the model ("Animations/walk.fbx") are not what is imported
        if (models.Where(m => !ModelPackage.IsMotion(m.Name)).ToList() is { Count: > 0 } still) models = still;
        if (models.Count == 0)
        {
            if (useful.Select(e => e.Name).Where(ModelPackage.IsMotion).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } motion)
                return new(full, FileKind.SourceAnimation, $"the {(inFolder ? "folder" : "archive")} holds motions and no model", [], inFolder ? System.IO.Path.Combine(full, motion.Replace('/', System.IO.Path.DirectorySeparatorChar)) : motion);
            var packed = useful.Where(e => IsArchiveName(e.Name)).ToList();
            if (packed.Count > 0 && packed.Count >= 0.5f * useful.Count)
                return new(full, modKind, $"it holds {packed.Count} more archive{(packed.Count == 1 ? "" : "s")} ({string.Join(", ", packed.Take(3).Select(e => System.IO.Path.GetFileName(e.Name)))}{(packed.Count > 3 ? ", …" : "")}); extract it and pick one of those", [], null);
            return new(full, modKind, null, [], null);
        }
        // a character with its weapons, effects and hats beside it: the character
        // (what goes with a character: ModelPackage lists those apart)
        static bool Extra(string n) => IsExtra(n);
        // of several bodies, one whose textures are there ("GKS_base" for GKS_body, with GKD_body and GKL_body beside it)
        var images = useful.Select(e => System.IO.Path.GetFileName(e.Name)).Where(n => ImageExtensions.Contains(Ext(n).ToLowerInvariant())).ToList(); long most = models.Max(m => m.Size);
        bool Dressed((string Name, long Size) m)
        {
            string stem = System.IO.Path.GetFileNameWithoutExtension(m.Name), first = stem.Split(['_', '-', ' ', '.'], 2)[0];
            return first.Length >= 3 && first.Length < stem.Length && m.Size > 0.3 * most && images.Any(n => n.Length > first.Length && n.StartsWith(first, StringComparison.OrdinalIgnoreCase) && n[first.Length] is '_' or '-' or ' ');
        }
        // a pack of one hat: the hat, not the fireball beside it
        bool hat = Item.Headwear.Named(full); bool Hat((string Name, long Size) m) => hat && Item.Headwear.Named(m.Name);
        var pick = models.OrderByDescending(Hat).ThenBy(m => Extra(m.Name)).ThenBy(m => Source.ModelPieces.Rank(m.Name)).ThenByDescending(Dressed).ThenByDescending(m => m.Size).ThenBy(m => m.Name.Length).First();
        // outfits by number ("pl026_cos00_00" to "cos05_00"): the normal one, not the one with the biggest wings
        bool plain = false;
        if (Outfit(pick.Name) is { } o && models.Where(m => m.Size >= 0.15 * most && Ext(m.Name).Equals(Ext(pick.Name), StringComparison.OrdinalIgnoreCase) && !Extra(m.Name) && Source.ModelPieces.Rank(m.Name) == 0
                && Outfit(m.Name) is { } x && x.Who.Equals(o.Who, StringComparison.OrdinalIgnoreCase)).OrderBy(m => Outfit(m.Name)!.Value.Number).ThenBy(m => m.Name.Length).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 1 } row)
        { plain = row[0].Name != pick.Name; pick = row[0]; }
        // one folder per outfit, the same file name in each: the first outfit, not whichever file is the biggest
        if (pick.Name.IndexOf('/') is > 0 and var cut)
            pick = models.Where(m => m.Name.IndexOf('/') is > 0 and var c && m.Name.AsSpan(c).SequenceEqual(pick.Name.AsSpan(cut)) && m.Size > 0.5 * pick.Size).MinBy(m => m.Name, StringComparer.OrdinalIgnoreCase);
        string inner = inFolder ? System.IO.Path.Combine(full, pick.Name.Replace('/', System.IO.Path.DirectorySeparatorChar)) : pick.Name;
        if (inFolder) Source.DownloadFiles.Remember(full, inner);
        string where = inFolder ? "folder" : "archive";
        string why = $"the {where} has no romfs/ or exefs/ and holds the model {System.IO.Path.GetFileName(pick.Name)}"
                     + (models.Count > 1 ? plain ? $" (the first outfit of {models.Count} models)" : $" (the largest of {models.Count})" : "");
        // a folder's animation-only file goes to the animation import too
        if (inFolder && AnimationOnly(inner) is { } anim) return new(full, FileKind.SourceAnimation, why + "; " + anim, [], inner);
        return new(full, FileKind.SourceModel, why, inFolder ? CompanionFiles(inner).Select(c => c.Source).ToList() : [], inner);
    }

    /// Whose outfit a file is and which one, by "cos" and a number in its name ("pl026_cos04_00": pl026_cos, 4).
    internal static (string Who, int Number)? Outfit(string n) => Regex.Match(System.IO.Path.GetFileNameWithoutExtension(n), @"^(?<who>(.*[_\- .])?cos(tume)?)_?(?<n>\d{2})(_\d+)*$", RegexOptions.IgnoreCase) is { Success: true } m ? (m.Groups["who"].Value, int.Parse(m.Groups["n"].Value)) : null;

    /// A weapon, an effect, a missile: a model that goes with a character, by its name or folder.
    internal static bool IsExtra(string n) => System.Text.RegularExpressions.Regex.IsMatch(n, @"(^|[/_\-. ])(eff(ect)?s?\d*|synchro|particles?|weapons?|wpn|wep\d*|shot|missile|fireball|punch)([/_\-. ]|$)|/(Eff|Wpn)[A-Z]|_eff\d", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// "x.blend1" next to "x.blend": the backup isn't a model of its own.
    static bool IsBlendBackupOfAnother(string name, List<(string Name, long Size)> all) =>
        IsBlend(name) && !Ext(name).Equals(".blend", StringComparison.OrdinalIgnoreCase)
        && all.Any(a => a.Name.Equals(name[..^Ext(name).Length] + ".blend", StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ animation-only files

    /// Why the model file holds animations and no meshes (null: it has meshes, or that can't be told cheaply - a
    /// .blend, an FBX or DAE too large to scan).
    public static string? AnimationOnly(string file)
    {
        try
        {
            string ext = Ext(file).ToLowerInvariant();
            switch (ext)
            {
                case ".gltf": return GltfAnimationOnly(File.ReadAllBytes(file));
                case ".glb": case ".vrm":
                {
                    var h = Head(file, 20);
                    if (h.Length < 20 || Encoding.ASCII.GetString(h, 0, 4) != "glTF") return null;
                    int len = BitConverter.ToInt32(h, 12);
                    if (Encoding.ASCII.GetString(h, 16, 4) != "JSON" || len <= 0 || len > 64 << 20) return null;
                    using var f = File.OpenRead(file);
                    f.Position = 20;
                    var json = new byte[len];
                    f.ReadExactly(json);
                    return GltfAnimationOnly(json);
                }
                case ".fbx":
                {
                    var (geo, anim) = Scan(file, "Geometry"u8.ToArray(), "AnimationCurve"u8.ToArray());
                    return !geo && anim ? "the FBX has animation curves and no geometry" : null;
                }
                case ".dae":
                {
                    var (mesh, anim) = Scan(file, "<mesh"u8.ToArray(), "<library_animations"u8.ToArray());
                    return !mesh && anim ? "the DAE has animations and no meshes" : null;
                }
                default: return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    static string? GltfAnimationOnly(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        bool meshes = r.TryGetProperty("meshes", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0;
        bool anims = r.TryGetProperty("animations", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0;
        return !meshes && anims ? "the glTF has animations and no meshes" : null;
    }

    /// Whether each pattern occurs in the file (scanned in 1 MB pieces; stops once the first is seen). A file over
    /// 512 MB counts as having the first (as "can't tell").
    static (bool First, bool Second) Scan(string file, byte[] first, byte[] second)
    {
        if (new FileInfo(file).Length > 512L << 20) return (true, false);
        using var f = File.OpenRead(file);
        var buf = new byte[(1 << 20) + 64];
        int keep = 0, n;
        bool a = false, b = false;
        while ((n = f.Read(buf, keep, buf.Length - keep)) > 0)
        {
            var span = buf.AsSpan(0, keep + n);
            if (!a && span.IndexOf(first) >= 0) { a = true; break; }
            if (!b && span.IndexOf(second) >= 0) b = true;
            keep = Math.Min(64, span.Length);
            span[^keep..].CopyTo(buf);
        }
        return (a, b);
    }

    // ------------------------------------------------------------------ what travels with a model

    /// The files that travel with a model file, relative to its folder (the layout the importer finds them in):
    /// images, .mtl and .bin files next to it; its texture folders (&lt;stem&gt;.fbm, textures, texture, tex, images, maps,
    /// &lt;stem&gt;_textures, any case); and what the file itself names (a glTF's buffers and images, an OBJ's mtllib and
    /// its map_ lines, a DAE's init_from). A file named from outside the folder is placed beside the model.
    public static IReadOnlyList<(string Source, string Relative)> CompanionFiles(string model)
    {
        model = System.IO.Path.GetFullPath(model);
        string dir = System.IO.Path.GetDirectoryName(model)!;
        string stem = System.IO.Path.GetFileNameWithoutExtension(model);
        var list = new List<(string, string)>();
        void Add(string f)
        {
            f = System.IO.Path.GetFullPath(f);
            if (!File.Exists(f) || f.Equals(model, StringComparison.OrdinalIgnoreCase)) return;
            string rel = System.IO.Path.GetRelativePath(dir, f);
            if (rel.StartsWith("..") || System.IO.Path.IsPathRooted(rel)) rel = System.IO.Path.GetFileName(f);
            list.Add((f, rel));
        }
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                string n = System.IO.Path.GetFileName(sub);
                if (Source.ModelImporter.PictureFolder(n) || n.Equals(stem + ".fbm", StringComparison.OrdinalIgnoreCase)
                    || n.Equals(stem + "_textures", StringComparison.OrdinalIgnoreCase))
                    foreach (var f in Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories)) Add(f);
            }
            // eighty outfits in one folder, each with pictures numbered for it ("outfit_09 5.dds"): only this one's and its pieces'
            var pieces = Source.ModelPieces.Beside(model).Select(p => p.File).ToList();
            var others = Directory.EnumerateFiles(dir).Where(f => IsSourceModelFile(f) && !pieces.Contains(f, StringComparer.OrdinalIgnoreCase)).Select(f => System.IO.Path.GetFileNameWithoutExtension(f))
                .Where(s => !s.Equals(stem, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(dir))
                if (Has(SideExtensions, Ext(f)) || IsImageFile(f) && !(Regex.Match(System.IO.Path.GetFileNameWithoutExtension(f), @"^(.+) \d+$") is { Success: true } no && others.Contains(no.Groups[1].Value))) Add(f);
            foreach (var r in References(model)) Add(System.IO.Path.Combine(dir, r));
            // a figure kept in several files (its face, its hair, its armour): they are read with it
            foreach (var p in pieces) { Add(p); foreach (var r in References(p)) Add(System.IO.Path.Combine(dir, r)); }
            foreach (var p in Source.ModelPieces.NamesBeside(model)) Add(p);
            // those a search through the download found elsewhere in it
            list.AddRange(Source.DownloadFiles.Travelling(model));
            // a file the importer can't read, whose twin in another format it reads instead
            if (Source.ModelImporter.CopyOf(model) is { } twin && (Source.ModelImporter.TooOld(model) || Source.ModelImporter.Damaged(model))) { Add(twin); foreach (var r in References(twin)) Add(System.IO.Path.Combine(dir, r)); }
            // a rip that keeps its pictures beside the model's folder (Mesh\x.fbx, Material\Color01\x_base.dds), and the files that
            // say which part wears which: the importer finds them there, and in the same place under the copy
            bool pictures = list.Any(f => IsImageFile(f.Item1));
            if (pictures)   // with pictures of its own, only what it takes from outside its folder
                foreach (var f in Source.ModelImporter.TakenFromBeside(model)) list.Add((f, System.IO.Path.GetRelativePath(Home(f, dir), f)));
            else
                for (var (up, n) = (Directory.GetParent(dir), 0); n < 2 && up?.Parent != null; n++, up = up.Parent)
                {
                    var homes = up.EnumerateDirectories().Where(d => Source.ModelImporter.PictureFolder(d.Name)).ToList();
                    foreach (var f in homes.SelectMany(d => d.EnumerateFiles("*", SearchOption.AllDirectories)).Where(f => IsImageFile(f.FullName) || Has(SideExtensions, f.Extension)))
                        list.Add((f.FullName, System.IO.Path.GetRelativePath(up.FullName, f.FullName)));
                    if (homes.Count > 0) break;
                }
            // a ModLoader64 play-as model: the mod's package.json names the tunic colour it is drawn in (PlayAsMod)
            if (IsZobj(model))
            {
                Add(Source.N64.PlayAsMod.PackageBeside(model));
                Add(System.IO.Path.Combine(dir, Source.N64.PlayAsMod.PackageFile));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list.DistinctBy(c => c.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// The nearest folder above the model's that holds the file.
    static string Home(string file, string dir)
    {
        for (var up = Directory.GetParent(dir); up != null; up = up.Parent)
            if (file.StartsWith(up.FullName.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return up.FullName;
        return System.IO.Path.GetDirectoryName(file)!;
    }

    /// Files a model names, as written (relative to it, or absolute).
    public static IEnumerable<string> References(string model)
    {
        var refs = new List<string>();
        try
        {
            switch (Ext(model).ToLowerInvariant())
            {
                case ".gltf":
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(model));
                    foreach (var key in new[] { "buffers", "images" })
                        if (doc.RootElement.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                            foreach (var e in arr.EnumerateArray())
                                if (e.TryGetProperty("uri", out var u) && u.GetString() is { } s && !s.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                    refs.Add(Uri.UnescapeDataString(s));
                    break;
                }
                case ".obj":
                {
                    string dir = System.IO.Path.GetDirectoryName(model)!;
                    foreach (var line in File.ReadLines(model))
                    {
                        var t = line.Trim();
                        if (!t.StartsWith("mtllib ", StringComparison.Ordinal)) continue;
                        string mtl = t[7..].Trim();
                        refs.Add(mtl);
                        string mtlPath = System.IO.Path.Combine(dir, mtl);
                        if (File.Exists(mtlPath)) refs.AddRange(MtlMaps(mtlPath));
                    }
                    break;
                }
                case ".dae":
                {
                    if (new FileInfo(model).Length > 256 << 20) break;
                    foreach (Match m in Regex.Matches(File.ReadAllText(model), @"<init_from>\s*([^<]+?)\s*</init_from>"))
                    {
                        string s = m.Groups[1].Value;
                        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(s, UriKind.Absolute, out var u)) s = u.LocalPath;
                        if (IsImageFile(s)) refs.Add(Uri.UnescapeDataString(s.Replace("./", "")));
                    }
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or UriFormatException) { }
        return refs.Where(r => r.Length > 0 && r.IndexOfAny(System.IO.Path.GetInvalidPathChars()) < 0);
    }

    /// The texture files an .mtl names (map_Kd, map_Bump, bump, disp, refl …; options before the file name skipped).
    static IEnumerable<string> MtlMaps(string mtl)
    {
        foreach (var line in File.ReadLines(mtl))
        {
            var t = line.Trim();
            int sp = t.IndexOf(' ');
            if (sp < 0) continue;
            string key = t[..sp];
            if (!(key.StartsWith("map_", StringComparison.OrdinalIgnoreCase) || key is "bump" or "disp" or "decal" or "refl" or "norm")) continue;
            var parts = t[(sp + 1)..].Trim();
            // options ("-bm 1 -clamp on file.png"): the file is what's left after the last option and its values; a
            // name with spaces is the common case, so the whole rest is tried first
            if (IsImageFile(parts) && !parts.StartsWith('-')) { yield return parts; continue; }
            var tokens = parts.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 0) yield return tokens[^1];
        }
    }

    // ------------------------------------------------------------------ several paths at once

    /// Identifies every path of one drop and folds companions into their model: a PNG, .bin or .mtl (or a texture
    /// folder) that a dropped model takes with it isn't a drop of its own. Order kept.
    public static IReadOnlyList<FileIdentity> IdentifyAll(IEnumerable<string> paths)
    {
        var ids = paths.Select(Identify).ToList();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids.Where(i => i.Kind is FileKind.SourceModel or FileKind.SourceAnimation && !i.InContainer))
            foreach (var c in id.Companions) taken.Add(c);
        if (taken.Count == 0) return ids;
        bool Absorbed(FileIdentity i) =>
            i.Kind is FileKind.Image or FileKind.Unknown or FileKind.FolderMod or FileKind.GameTexture
            && (taken.Contains(i.Path) || (Directory.Exists(i.Path) && taken.Any(t => t.StartsWith(i.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))));
        return ids.Where(i => !Absorbed(i)).ToList();
    }

    // ------------------------------------------------------------------ the copy a mod keeps

    /// Written next to the copy of a source a mod keeps (&lt;mod&gt;\source\&lt;stem&gt;): where the user's file was, so
    /// what was found beside it (a Ship of Harkinian pack's oot.o2r) is still found.
    public const string OriginFileName = ".origin";

    public static void WriteOrigin(string copyFolder, string original)
    {
        Directory.CreateDirectory(copyFolder);
        File.WriteAllText(System.IO.Path.Combine(copyFolder, OriginFileName), System.IO.Path.GetFullPath(original));
    }

    /// The original of a copied file (null: not a copy, or not recorded).
    public static string? OriginOf(string copiedFile)
    {
        try
        {
            string p = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(copiedFile))!, OriginFileName);
            if (!File.Exists(p)) return null;
            string o = File.ReadAllText(p).Trim();
            return o.Length > 0 && System.IO.Path.IsPathRooted(o) ? o : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// The model file in a mod's source copy (&lt;mod&gt;\source): the shallowest model file, a .blend before its backups.
    public static string? FindSourceModel(string sourceFolder)
    {
        if (!Directory.Exists(sourceFolder)) return null;
        return Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories)
            .Where(IsSourceModelFile)
            .OrderBy(f => System.IO.Path.GetRelativePath(sourceFolder, f).Count(c => c == System.IO.Path.DirectorySeparatorChar))
            .ThenBy(f => IsBlend(f) && !Ext(f).Equals(".blend", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .FirstOrDefault();
    }
}
