using OotModStudio.Import.Source.N64;

namespace OotModStudio.Import.Source.Otr;

/// Reads a Ship of Harkinian mod archive (.o2r ZIP or .otr MPQ) as a <see cref="SourceModel"/>: finds the object's
/// skeleton (Link's when the pack replaces him), reads its limbs and runs their display lists like the N64 importer.
/// Resources the pack doesn't contain (a pack that only replaces some display lists or textures) are taken from the
/// game's own archive (oot.o2r / oot.otr) when it sits next to the mods folder.
public static class OtrReader
{
    public static bool IsArchive(string file) => ResourceArchive.IsArchive(file);

    public static SourceModel Load(string file, IProgress<(double frac, string step)>? progress = null)
    {
        var model = new SourceModel { File = Path.GetFullPath(file) };
        progress?.Report((0.02, "Reading " + Path.GetFileName(file)));
        using var store = new ResourceStore();
        var mod = ResourceArchive.Open(file);
        store.Add(mod, primary: true);
        if (store.PrimaryPaths.Count == 0) throw new InvalidDataException($"{Path.GetFileName(file)} contains no resources.");
        var baseFile = FindGameArchive(file);
        progress?.Report((0.1, "Finding the skeleton"));

        // ------------------------------------------------------------------ the skeleton
        var skels = new List<(string Path, OtrResource.SkeletonInfo Info)>();
        foreach (var p in store.PrimaryPaths)
        {
            var d = store.Read(p);
            if (d == null || d.Length < 8) continue;
            bool maybe = OtrResource.IsXml(d) ? d.AsSpan(0, Math.Min(d.Length, 64)).IndexOf("<Skeleton "u8) >= 0 || d.AsSpan(0, Math.Min(d.Length, 64)).IndexOf("<Skeleton>"u8) >= 0
                                               : OtrResource.ReadHeader(d)?.Type == OtrResource.TypeSkeleton;
            if (maybe && OtrResource.Skeleton(d) is { } info && info.Limbs.Count > 0) skels.Add((p, info));
        }
        string? chosen = null;
        string hint = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        if (skels.Count > 0)
        {
            // Link first (by the name the file suggests when it has both ages), then the biggest
            int Score((string Path, OtrResource.SkeletonInfo Info) s)
            {
                int sc = s.Info.Limbs.Count;
                bool adult = s.Path.Contains("gLinkAdultSkel"), child = s.Path.Contains("gLinkChildSkel");
                if (adult || child) sc += 1000;
                if (child && (hint.Contains("young") || hint.Contains("child") || hint.Contains("kid"))) sc += 500;
                if (adult && hint.Contains("adult")) sc += 500;
                return sc;
            }
            var best = skels.OrderByDescending(Score).First();
            chosen = best.Path;
            if (skels.Count > 1)
                model.Warnings.Add($"{skels.Count} skeletons in the pack; using {best.Path} ({best.Info.Limbs.Count} limbs); others: " +
                                   string.Join(", ", skels.Where(s => s.Path != best.Path).Take(6).Select(s => s.Path)));
        }

        N64Skeleton? skel = null;
        N64Skeleton.LinkAge? age = null;
        if (chosen == null)
        {
            // a pack that replaces Link's display lists but not his skeleton
            int adultN = store.PrimaryPaths.Count(p => p.StartsWith("objects/object_link_boy/", StringComparison.Ordinal));
            int childN = store.PrimaryPaths.Count(p => p.StartsWith("objects/object_link_child/", StringComparison.Ordinal));
            if (adultN == 0 && childN == 0)
                throw new InvalidDataException($"{Path.GetFileName(file)} has no skeleton and doesn't replace Link (objects/object_link_boy or object_link_child): nothing to import as a model.");
            age = childN > adultN || childN == adultN && hint.Contains("young") ? N64Skeleton.LinkAge.Child : N64Skeleton.LinkAge.Adult;
            string skelPath = age == N64Skeleton.LinkAge.Adult ? "objects/object_link_boy/gLinkAdultSkel" : "objects/object_link_child/gLinkChildSkel";
            if (baseFile != null) { try { store.Add(ResourceArchive.Open(baseFile), primary: false); } catch (Exception e) { model.Warnings.Add($"couldn't open the game archive {baseFile}: {e.Message}"); } }
            if (store.Read(skelPath) is { } sd && OtrResource.Skeleton(sd) is { } si) { chosen = skelPath; model.Warnings.Add($"the pack has no skeleton; using the game's {skelPath} from {Path.GetFileName(baseFile)}"); }
            else
            {
                skel = N64Skeleton.VanillaLink(age.Value);
                model.Warnings.Add($"the pack has no skeleton and the game's archive wasn't found next to it; using the built-in {age.Value.ToString().ToLowerInvariant()} Link skeleton");
            }
        }
        else if (baseFile != null)
        {
            try { store.Add(ResourceArchive.Open(baseFile), primary: false); }
            catch (Exception e) { model.Warnings.Add($"couldn't open the game archive {baseFile}: {e.Message}"); }
        }

        if (skel == null)
        {
            var info = OtrResource.Skeleton(store.Read(chosen!)!)!;
            skel = new N64Skeleton { LodLimbs = true, Source = chosen! };
            for (int i = 0; i < info.Limbs.Count; i++)
            {
                var ld = store.Read(info.Limbs[i]);
                var limb = ld != null ? OtrResource.Limb(ld) : null;
                if (limb == null) { model.Warnings.Add($"limb {info.Limbs[i]} is missing; it has no geometry"); limb = new N64Limb(); }
                limb.Name = LimbName(info.Limbs[i], i);
                skel.Limbs.Add(limb);
            }
            if (skel.DrawOrder().Count != skel.Limbs.Count) model.Warnings.Add("the skeleton's limb tree doesn't reach every limb; unreachable limbs stay at the origin");
            age = chosen!.Contains("gLinkAdultSkel") ? N64Skeleton.LinkAge.Adult : chosen.Contains("gLinkChildSkel") ? N64Skeleton.LinkAge.Child : skel.DetectLink(null);
            if (age != null && skel.Limbs.Count == 21) skel.ApplyLink(age.Value);
            else age = null;
        }
        else if (age != null) skel.ApplyLink(age.Value);
        model.Warnings.Add($"Ship of Harkinian pack ({mod.Name}, {(mod is MpqArchive ? "MPQ .otr" : "ZIP .o2r")}): {skel.Source}{(age != null ? $", {age.Value.ToString().ToLowerInvariant()} Link" : "")}");
        progress?.Report((0.3, $"{skel.Limbs.Count} limbs"));

        // ------------------------------------------------------------------ draw
        var mem = new OtrMemory(store, age);
        var gfx = new F3dex2(mem, model.Warnings);
        if (age != null) ZobjReader.LinkDefaults(gfx);
        var slots = skel.MatrixSlots();
        gfx.MatrixSlotBone = s => s >= 0 && s < slots.Length ? slots[s] : -1;
        foreach (int i in skel.DrawOrder())
        {
            var l = skel.Limbs[i];
            if (string.IsNullOrEmpty(l.DlPath) || l.DlPath.EndsWith("/gEmptyDL", StringComparison.Ordinal) || l.DlPath == "gEmptyDL") continue;
            var dl = mem.DisplayListByPath(l.DlPath);
            if (dl == null) { model.Warnings.Add($"limb {l.Name}: display list {l.DlPath} isn't in the pack or the game archive"); continue; }
            gfx.Limb = i;
            gfx.Run(dl.Value, i);
        }
        progress?.Report((0.7, $"{gfx.Triangles.Count:N0} triangles"));
        N64ModelBuilder.Build(model, skel, gfx.Triangles);
        if (model.Meshes.Count == 0) throw new InvalidDataException($"{Path.GetFileName(file)}: the skeleton's display lists drew no triangles.");
        // Link stands on the ground, as a .zobj or .pak of him does (IMP-C4: the root offset can lift the body)
        if (age != null) N64ModelBuilder.StandOnGround(model);
        if (store.FromBase > 0) model.Warnings.Add($"{store.FromBase} resource(s) the pack doesn't replace came from the game's {Path.GetFileName(baseFile)}");
        progress?.Report((1, "Done"));
        return model;
    }

    /// "objects/object_link_child/gLinkChildSkelLimb_003" -> a readable limb name when it isn't Link's.
    static string LimbName(string path, int i)
    {
        string n = path[(path.LastIndexOf('/') + 1)..];
        if (n.StartsWith('g')) n = n[1..];
        return string.IsNullOrEmpty(n) ? $"Limb_{i:00}" : n;
    }

    /// The game's own archive (oot.o2r / oot.otr): next to the pack or a few folders up (SoH keeps packs in mods/).
    /// For the copy a mod keeps (&lt;mod&gt;\source\&lt;stem&gt;), next to the user's own file, which the copy's
    /// <see cref="FileIdentification.OriginFileName"/> names.
    public static string? FindGameArchive(string file)
    {
        if (Near(file) is { } here) return here;
        return FileIdentification.OriginOf(file) is { } original && !original.Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase) ? Near(original) : null;
    }

    static string? Near(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        for (int up = 0; up < 4 && dir != null; up++, dir = Path.GetDirectoryName(dir))
            foreach (var name in new[] { "oot.o2r", "oot.otr", "oot-mq.o2r", "oot-mq.otr" })
            {
                var p = Path.Combine(dir, name);
                if (File.Exists(p) && !Path.GetFullPath(p).Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)) return p;
            }
        return null;
    }
}

/// The pack's resources over the game archive's, by clean path (no "alt/") and by CRC64 hash.
public sealed class ResourceStore : IDisposable
{
    readonly List<IResourceArchive> _archives = [];
    readonly Dictionary<string, (IResourceArchive Archive, string Real, bool Primary)> _byPath = new(StringComparer.Ordinal);
    readonly Dictionary<ulong, string> _byHash = [];
    readonly Dictionary<string, byte[]?> _cache = new(StringComparer.Ordinal);
    public List<string> PrimaryPaths { get; } = [];
    public int FromBase { get; private set; }
    readonly HashSet<string> _baseUsed = new(StringComparer.Ordinal);

    public void Add(IResourceArchive a, bool primary)
    {
        _archives.Add(a);
        // alt/ (SoH's alternate assets, where packs put replacements) wins over the plain path in the same archive
        foreach (var f in a.Files.OrderBy(f => f.StartsWith("alt/", StringComparison.Ordinal) ? 0 : 1))
        {
            string clean = OtrResource.CleanPath(f);
            if (_byPath.ContainsKey(clean)) continue;
            _byPath[clean] = (a, f, primary);
            _byHash.TryAdd(ResourceArchive.Crc64(clean), clean);
            if (primary) PrimaryPaths.Add(clean);
        }
    }

    public string? PathOf(ulong hash) => _byHash.GetValueOrDefault(hash);

    public byte[]? Read(string path)
    {
        path = OtrResource.CleanPath(path);
        if (_cache.TryGetValue(path, out var c)) return c;
        byte[]? d = null;
        if (_byPath.TryGetValue(path, out var e))
        {
            try { d = e.Archive.Read(e.Real); } catch (Exception) { d = null; }
            if (d != null && !e.Primary && _baseUsed.Add(path)) FromBase++;
        }
        _cache[path] = d;
        return d;
    }

    public IEnumerable<string> Paths => _byPath.Keys;

    public void Dispose() { foreach (var a in _archives) a.Dispose(); }
}

/// What a SoH display list's references resolve to: resources by path hash, Link's eye and mouth textures for the
/// segments the game points at them (08, 09). Other segments are the game's run-time state (not available).
public sealed class OtrMemory(ResourceStore store, N64Skeleton.LinkAge? link) : IN64Memory
{
    readonly Dictionary<string, N64Ptr?> _dl = new(StringComparer.Ordinal), _vtx = new(StringComparer.Ordinal), _mtx = new(StringComparer.Ordinal);
    readonly Dictionary<string, ResourceTexture?> _tex = new(StringComparer.Ordinal);
    ResourceTexture? _eyes, _mouth;
    bool _faceLooked;

    public N64Ptr? DisplayListByPath(string path)
    {
        path = OtrResource.CleanPath(path);
        if (_dl.TryGetValue(path, out var r)) return r;
        var d = store.Read(path);
        N64Ptr? p = null;
        if (d != null) { try { p = new N64Ptr(OtrResource.DisplayList(d), 0); } catch (InvalidDataException) { } }
        return _dl[path] = p;
    }

    public N64Ptr? Segmented(uint address)
    {
        int seg = (int)(address >> 24);
        if (link != null && seg is 8 or 9)
        {
            FindFace();
            var t = seg == 8 ? _eyes : _mouth;
            return t != null && (address & 0xFFFFFF) < t.Data.Length ? new N64Ptr(t.Data, (int)(address & 0xFFFFFF)) : null;
        }
        return null;
    }

    void FindFace()
    {
        if (_faceLooked) return;
        _faceLooked = true;
        string folder = link == N64Skeleton.LinkAge.Adult ? "objects/object_link_boy/" : "objects/object_link_child/";
        string who = link == N64Skeleton.LinkAge.Adult ? "gLinkAdult" : "gLinkChild";
        ResourceTexture? T(string name) => store.Read(folder + name) is { } d ? OtrResource.Texture(d) : null;
        _eyes = T(who + "EyesOpenTex");
        _mouth = T(who + "MouthClosedTex");
        if (_eyes == null || _mouth == null)
        {
            var paths = store.Paths.Where(p => p.StartsWith(folder, StringComparison.Ordinal)).ToList();
            _eyes ??= paths.Where(p => p.Contains("EyesOpen")).Select(p => store.Read(p) is { } d ? OtrResource.Texture(d) : null).FirstOrDefault(t => t != null);
            _mouth ??= paths.Where(p => p.Contains("Mouth")).Select(p => store.Read(p) is { } d ? OtrResource.Texture(d) : null).FirstOrDefault(t => t != null);
        }
    }

    public N64Ptr? HashedDisplayList(ulong hash) => store.PathOf(hash) is { } p ? DisplayListByPath(p) : null;

    public N64Ptr? HashedVertices(ulong hash)
    {
        if (store.PathOf(hash) is not { } p) return null;
        if (_vtx.TryGetValue(p, out var r)) return r;
        var d = store.Read(p);
        N64Ptr? v = null;
        if (d != null) { try { v = new N64Ptr(OtrResource.Vertices(d), 0); } catch (InvalidDataException) { } }
        return _vtx[p] = v;
    }

    public ResourceTexture? HashedTexture(ulong hash)
    {
        if (store.PathOf(hash) is not { } p) return null;
        if (_tex.TryGetValue(p, out var r)) return r;
        var d = store.Read(p);
        return _tex[p] = d != null ? OtrResource.Texture(d) : null;
    }

    public N64Ptr? HashedMatrix(ulong hash)
    {
        if (store.PathOf(hash) is not { } p) return null;
        if (_mtx.TryGetValue(p, out var r)) return r;
        var d = store.Read(p);
        return _mtx[p] = d != null && OtrResource.Matrix(d) is { } m ? new N64Ptr(m, 0) : null;
    }

    public string Describe(uint address) => $"0x{address:X8}";
    public string DescribeHash(ulong hash) => store.PathOf(hash) ?? $"#{hash:X16}";
}
