namespace OotModStudio.Import.Source.N64;

/// Reads an N64 Ocarina of Time object file (.zobj): ModLoader64 "playas" Link models (zzplayas / zzconvert, with the
/// MODLOADER64 header at 0x5000 or the newer UNIVERSAL_ALIAS_TABLE layout), and plain objects with a skeleton (or,
/// without one, their top-level display lists).
public static class ZobjReader
{
    /// A .zobj, or a .bin / unnamed file with the ModLoader64 play-as header (<see cref="FileIdentification.IsZobj"/>).
    public static bool IsZobj(string file) => FileIdentification.IsZobj(file);

    public const int PlayAsHeader = 0x5000;

    /// What the ModLoader64 header at 0x5000 says, when there is one.
    public sealed record PlayAsInfo(int Version, N64Skeleton.LinkAge? Age, uint SkeletonHeader, string Layout);

    public static PlayAsInfo? ReadPlayAs(byte[] d)
    {
        if (d.Length < PlayAsHeader + 0x20) return null;
        if (System.Text.Encoding.ASCII.GetString(d, PlayAsHeader, 11) != "MODLOADER64") return null;
        var p = new N64Ptr(d, PlayAsHeader);
        int b = p.U8(0x0B);
        uint at0C = p.U32(0x0C), at1C = p.U32(0x1C);
        // zzplayas (OoT): 0x500B age (0 adult, 1 child), 0x500C -> the skeleton header (0x060053A8 child, 0x06005380 adult)
        if (at0C >> 24 == 6 && (at0C & 0xFFFFFF) < d.Length)
            return new PlayAsInfo(0, b switch { 0 => N64Skeleton.LinkAge.Adult, 1 => N64Skeleton.LinkAge.Child, _ => null }, at0C, "zzplayas");
        // Z64Online universal alias table: 0x500B version, 0x501B age/form, 0x501C -> skeleton section (first slot = header)
        if (at1C >> 24 == 6 && (at1C & 0xFFFFFF) < d.Length)
        {
            int form = p.U8(0x1B);
            return new PlayAsInfo(b, form switch { 0 => N64Skeleton.LinkAge.Adult, 1 => N64Skeleton.LinkAge.Child, _ => null }, at1C, "universal alias table");
        }
        return new PlayAsInfo(b, null, 0, "unknown");
    }

    /// <param name="playAsColours">draw the tunic-coloured parts in the colour the play-as mod's package.json gives the
    /// Kokiri tunic (off, the default since 2026-11-26: the game's own Kokiri green; the user wants green / red / blue)</param>
    /// <param name="tunic">draw them in this colour instead (the Goron and Zora variants of an import onto the player)</param>
    public static SourceModel Load(string file, IProgress<(double frac, string step)>? progress = null, bool playAsColours = false, System.Numerics.Vector3? tunic = null)
    {
        var data = File.ReadAllBytes(file);
        var model = new SourceModel { File = Path.GetFullPath(file) };
        progress?.Report((0.05, "Reading " + Path.GetFileName(file)));
        var mem = new SegmentMemory();
        mem.Set(6, data);
        var playAs = ReadPlayAs(data);
        if (playAs != null)
        {
            // Link's eye and mouth textures: the game points segments 08/09 at the current frame; playas files keep
            // the open-eye and closed-mouth images first (0x0000) and at 0x4000
            mem.Set(8, data, 0);
            if (data.Length > 0x4000) mem.Set(9, data, 0x4000);
        }
        try { LoadInto(model, data, mem, playAs, progress, PlayAsMod.Read(model.File), playAsColours, tunic); }
        catch (InvalidDataException e) when (Ml64Pak.IsEquipment(data))
        {
            // a pak's several weapons draw nothing through the play-as reader: say what the file is
            throw new InvalidDataException($"{EquipmentMessage(file)} ({e.Message})", e);
        }
        return model;
    }

    /// Why a character or player import refuses <paramref name="file"/>: it is (a .zobj), or the model a .pak gives
    /// the import is (<see cref="Ml64Pak.ExtractModel"/> with no entry named), a ModLoader64 equipment object
    /// (<see cref="Ml64Pak.IsEquipment"/>, the test `pak list` uses). Null for anything else, a file not on disk
    /// (a game model swapped in) included. The reader still reads single weapons; this is for the import alone.
    public static string? EquipmentRefusal(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            if (IsZobj(file)) return Ml64Pak.IsEquipment(File.ReadAllBytes(file)) ? EquipmentMessage(file) : null;
            if (Ml64Pak.IsPak(file))
            {
                var pak = Ml64Pak.Open(file);
                return pak.Models.Count > 0 && Ml64Pak.IsEquipment(pak.Read(pak.Models[0])) ? EquipmentMessage(pak.ExtractedName(pak.Models[0])) : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }   // the reader says what is wrong with it
        return null;
    }

    static string EquipmentMessage(string file) =>
        $"{Path.GetFileName(file)} is a ModLoader64 equipment model (a sword, shield or other gear, not a character): {Ml64Pak.EquipmentNotReadable}.";

    /// Reads an object already in memory (also used by the tests). <paramref name="colours"/>: the tunic colours the
    /// play-as mod sets (<see cref="PlayAsMod"/>); Link is drawn in its Kokiri colour, else in the game's green.
    public static void LoadInto(SourceModel model, byte[] data, SegmentMemory mem, PlayAsInfo? playAs, IProgress<(double frac, string step)>? progress = null,
        PlayAsMod.TunicColours? colours = null, bool playAsColours = false, System.Numerics.Vector3? tunic = null)
    {
        N64Skeleton? skel = null;
        if (playAs is { SkeletonHeader: not 0 } pa)
        {
            skel = N64Skeleton.Read(mem, pa.SkeletonHeader, data.Length);
            if (skel == null) model.Warnings.Add($"the playas header's skeleton pointer {pa.SkeletonHeader:X8} doesn't lead to a skeleton; searching the file");
        }
        List<(uint Header, N64Skeleton Skeleton)> found = [];
        if (skel == null)
        {
            found = N64Skeleton.Scan(data, mem);
            if (found.Count > 0) skel = found[0].Skeleton;
            if (found.Count > 1)
                model.Warnings.Add($"{found.Count} skeletons in the file; using the largest ({found[0].Skeleton.Limbs.Count} limbs at {found[0].Header:X8}); others: " +
                                   string.Join(", ", found.Skip(1).Take(5).Select(f => $"{f.Skeleton.Limbs.Count} limbs at {f.Header:X8}")));
        }
        progress?.Report((0.2, skel == null ? "no skeleton: reading display lists" : $"{skel.Limbs.Count} limbs"));
        var tris = new F3dex2(mem, model.Warnings);
        if (skel != null)
        {
            // an older play-as header without the skeleton pointer (0x500C = FFFFFFFF): the skeleton still sits where
            // zzplayas puts it, which says the age (0x06005380 adult, 0x060053A8 child)
            var declared = playAs?.Age;
            string? layout = playAs?.Layout;
            if (playAs is { Age: null, SkeletonHeader: 0 } && found.FindIndex(f => f.Skeleton == skel) is int k and >= 0 && SkeletonAge(found[k].Header) is { } byPlace)
            {
                declared = byPlace;
                layout = "zzplayas, no skeleton pointer in the header";
            }
            var age = skel.DetectLink(declared);
            if (age != null)
            {
                skel.ApplyLink(age.Value);
                LinkDefaults(tris, tunic ?? (playAsColours ? colours?.Kokiri : null));
                // Link models without the playas header (zzconvert) keep the same layout: eyes at 0, mouth at 0x4000
                if (!mem.Has(8) && data.Length > 0x5000) { mem.Set(8, data, 0); mem.Set(9, data, 0x4000); }
            }
            if (playAs != null) model.Warnings.Add($"ModLoader64 playas model ({layout}{(age != null ? $", {age.Value.ToString().ToLowerInvariant()} Link" : "")})");
            else if (age != null) model.Warnings.Add($"Link's skeleton ({age.Value.ToString().ToLowerInvariant()}): limbs named after the player's and posed standing");
            DrawSkeleton(skel, tris, mem, model.Warnings);
            if (age != null && tunic == null && TunicNote(tris.Triangles, colours, playAsColours) is { } note) model.Warnings.Add(note);
            N64ModelBuilder.Build(model, skel, tris.Triangles);
            if (age != null) N64ModelBuilder.StandOnGround(model);
        }
        else
        {
            var dls = FindDisplayLists(data);
            if (dls.Count == 0) throw new InvalidDataException("No skeleton or display lists found in the object file.");
            model.Warnings.Add($"no skeleton in the file: drew its {dls.Count} top-level display list(s) on one bone");
            var root = new N64Skeleton { Source = "none" };
            root.Limbs.Add(new N64Limb { Name = "Root" });
            foreach (int off in dls) { tris.Limb = 0; tris.Run(new N64Ptr(data, off), 0); }
            N64ModelBuilder.Build(model, root, tris.Triangles);
        }
        if (model.Meshes.Count == 0) throw new InvalidDataException("The object's display lists drew no triangles.");
        progress?.Report((1, "Done"));
    }

    /// Link's age from where a play-as file keeps the skeleton header (zzplayas: adult 0x06005380, child 0x060053A8).
    public static N64Skeleton.LinkAge? SkeletonAge(uint header) => header switch
    {
        0x06005380 => N64Skeleton.LinkAge.Adult,
        0x060053A8 => N64Skeleton.LinkAge.Child,
        _ => null,
    };

    /// What the game sets before drawing Link: the Kokiri tunic colour as the environment colour (tunic and hat
    /// textures are grey, tinted by it) and segment 0x0C (a culling / per-frame display list).
    /// <paramref name="kokiri"/>: the colour a play-as mod gives the Kokiri tunic (<see cref="PlayAsMod"/>: its script
    /// writes it over the game's while the model is worn), so the model reads in the colour it was made for.
    public static void LinkDefaults(F3dex2 gfx, System.Numerics.Vector3? kokiri = null)
    {
        gfx.EnvColor = new System.Numerics.Vector4(kokiri ?? PlayAsMod.KokiriGreen, 1);
        gfx.QuietSegments.Add(0x0C);
    }

    /// What colour the tunic-coloured triangles were read in, and why (null: nothing takes the tunic colour, or the
    /// file sets its own environment colour for all that does).
    static string? TunicNote(IReadOnlyList<DrawTriangle> tris, PlayAsMod.TunicColours? colours, bool playAsColours)
    {
        var tint = new System.Numerics.Vector4((playAsColours ? colours?.Kokiri : null) ?? PlayAsMod.KokiriGreen, 1);
        int n = tris.Count(t => t.Material.Env == tint && N64Combiner.UsesEnvironment(t.Material));
        if (n == 0) return null;
        if (!playAsColours && colours?.Kokiri is { } asked)
            return $"tunic colour: {n:N0} triangle(s) take the worn tunic's colour; they are Kokiri green (#{PlayAsMod.Hex(PlayAsMod.KokiriGreen)}), the game's own. This mod asks for #{PlayAsMod.Hex(asked)} for the Kokiri tunic ({Path.GetFileName(colours.From)}): turn on \"{PlayAsMod.OptionWords}\" (CLI --play-as-colours) to use the mod's colours";
        return playAsColours && colours?.Kokiri is { } k
            ? $"tunic colour: {n:N0} triangle(s) take the worn tunic's colour; this mod makes the Kokiri tunic #{PlayAsMod.Hex(k)} ({Path.GetFileName(colours.From)}), so they are that colour"
            : $"tunic colour: {n:N0} triangle(s) take the worn tunic's colour; they are Kokiri green (#{PlayAsMod.Hex(PlayAsMod.KokiriGreen)}): no package.json of a ModLoader64 mod beside the file names another";
    }

    /// Runs every limb's display list (near LOD) in draw order with that limb's matrix current.
    public static void DrawSkeleton(N64Skeleton skel, F3dex2 gfx, IN64Memory mem, List<string> warnings)
    {
        var slots = skel.MatrixSlots();
        gfx.MatrixSlotBone = s => s >= 0 && s < slots.Length ? slots[s] : -1;
        foreach (int i in skel.DrawOrder())
        {
            var l = skel.Limbs[i];
            if (l.Dl == 0) continue;
            if (mem.Segmented(l.Dl) is not { } p) { warnings.Add($"limb {l.Name}: display list {l.Dl:X8} isn't in the file"); continue; }
            gfx.Limb = i;
            gfx.Run(p, i);
        }
    }

    /// Display lists that nothing else calls: 8-aligned runs of F3DEX2 commands that load vertices and end in
    /// G_ENDDL (for objects without a skeleton).
    public static List<int> FindDisplayLists(byte[] d)
    {
        var starts = new List<int>();
        var called = new HashSet<int>();
        int off = 0;
        while (off + 8 <= d.Length)
        {
            int end = TryDl(d, off, called, out bool draws);
            if (end > off) { if (draws) starts.Add(off); off = end; }
            else off += 8;
        }
        return starts.Where(s => !called.Contains(s)).ToList();
    }

    static readonly HashSet<byte> Ops = [0x01, 0x03, 0x04, 0x05, 0x06, 0x07, 0xD7, 0xD8, 0xD9, 0xDA, 0xDB, 0xDC, 0xDE, 0xDF, 0xE1, 0xE2, 0xE3, 0xE6, 0xE7, 0xE8, 0xE9,
                                        0xEF, 0xF0, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF7, 0xF8, 0xF9, 0xFA, 0xFB, 0xFC, 0xFD, 0xFE, 0x00];

    static int TryDl(byte[] d, int off, HashSet<int> called, out bool draws)
    {
        draws = false;
        bool vtx = false, tri = false;
        var calls = new List<int>();
        for (int p = off, n = 0; p + 8 <= d.Length && n < 4096; p += 8, n++)
        {
            byte op = d[p];
            if (!Ops.Contains(op)) return -1;
            uint w1 = (uint)(d[p + 4] << 24 | d[p + 5] << 16 | d[p + 6] << 8 | d[p + 7]);
            if (op == 0x00 && (d[p + 1] | d[p + 2] | d[p + 3] | d[p + 4] | d[p + 5] | d[p + 6] | d[p + 7]) == 0 && n == 0) return -1;
            if (op == 0x01) { if (w1 >> 24 != 6 || (w1 & 0xFFFFFF) >= d.Length) return -1; vtx = true; }
            if (op is 0x05 or 0x06 or 0x07) tri = true;
            if (op == 0xDE && w1 >> 24 == 6) calls.Add((int)(w1 & 0xFFFFFF));
            if (op == 0xDF)
            {
                if (n == 0) return -1;
                draws = vtx && tri || calls.Count > 0 && (vtx || tri || n > 1);
                foreach (var c in calls) called.Add(c);
                return p + 8;
            }
        }
        return -1;
    }
}
