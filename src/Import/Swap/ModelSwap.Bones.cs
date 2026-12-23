using System.Numerics;
using System.Text;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Schedule;
using static OotModStudio.Catalog.ActorPacks;   // pack editing: Doc, Merged, Put, Clone

namespace OotModStudio.Import.Swap;

/// Bones and cloth: what the new model's skeleton needs, and the target's cloth switches mapped onto the source's.
public static partial class ModelSwap
{
    // ------------------------------------------------------------------ bones

    /// Bones of the target's skeleton that its data names and the source lacks, with their parents the source lacks:
    /// strings in its pack documents (not its cloth settings, which go), names in its AI files, its sequence file's
    /// bone masks. Never the target's face rig (the source's own face is animated instead). The player variant also
    /// gets the bones the player's code looks up (<see cref="CodeBones"/>, with the rest of their chains) and its
    /// equipment attach bones given Link's placement.
    static void PlanBones(SwapPlan plan, Dictionary<string, byte[]> targetFiles, byte[]? asb, List<RawBone> tb, List<RawBone> sb)
    {
        var have = sb.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var target = new Dictionary<string, RawBone>(StringComparer.Ordinal);
        foreach (var b in tb) target.TryAdd(b.Name, b);
        var face = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tb.Count; i++)
            for (int p = tb[i].Parent; p >= 0; p = tb[p].Parent) if (tb[p].Name == "Face_Root") { face.Add(tb[i].Name); break; }

        var why = new Dictionary<string, string>(StringComparer.Ordinal);
        void Want(string bone, string reason) { if (target.ContainsKey(bone) && !have.Contains(bone) && !face.Contains(bone) && bone != "Face_Root" && !why.ContainsKey(bone)) why[bone] = reason; }

        foreach (var (name, b) in targetFiles.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (IsClothMember(name) || name.StartsWith("Phive/ControllerSetParam/", StringComparison.Ordinal)) continue;
            if (Containers.GameByml.IsByml(b))
            {
                object? doc; try { doc = BymlDoc.Parse(b); } catch { continue; }   // a node type the reader doesn't know
                foreach (var (s, path) in Strings(doc, "")) Want(s, $"named by {name} {path}");
            }
            else if (name.EndsWith(".ainb", StringComparison.Ordinal))
                foreach (var s in Words(b)) Want(s, $"named by the target's AI ({name})");
        }
        if (asb != null) foreach (var s in PoolStrings(asb)) Want(s, "named by the target's sequence file (bone mask)");
        if (plan.IsPlayer) foreach (var s in CodeBones) Want(s, "looked up by the game's code (no data file names it; the working reference mod adds it)");

        foreach (var s in plan.WeaponBones) Want(s, "holds the target's weapon");

        // the rest of an added chain (player: Ph_Cap_1 .. Ph_Cap_7) and the ancestors the source lacks (Head_2)
        bool changed = true;
        while (changed)
        {
            changed = false;
            if (plan.IsPlayer)
                foreach (var b in tb)
                {
                    if (why.ContainsKey(b.Name) || have.Contains(b.Name) || face.Contains(b.Name)) continue;
                    if (b.Parent >= 0 && why.ContainsKey(tb[b.Parent].Name) && Chain(b.Name) == Chain(tb[b.Parent].Name))
                    { why[b.Name] = $"rest of the {tb[b.Parent].Name} chain"; changed = true; }
                }
            foreach (var name in why.Keys.ToList())
                for (int p = target[name].Parent; p >= 0 && !have.Contains(tb[p].Name); p = tb[p].Parent)
                    if (!why.ContainsKey(tb[p].Name)) { why[tb[p].Name] = $"parent of {name}"; changed = true; }
        }
        foreach (var b in tb.Where(b => why.ContainsKey(b.Name)))
            plan.AddedBones.Add(new AddedBone(b.Name, b.Parent >= 0 ? tb[b.Parent].Name : "-", why[b.Name]));
        if (!plan.IsPlayer) return;

        // attach bones: unskinned bones the equipment binds to, set up for a different grip than Link's
        var attach = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, b) in targetFiles)
            if (name.StartsWith("Component/EquipmentUserParam/", StringComparison.Ordinal) && Containers.GameByml.IsByml(b))
            {
                object? doc; try { doc = BymlDoc.Parse(b); } catch { continue; }
                foreach (var (s, _) in Strings(doc, "")) attach.Add(s);
            }
        // a Link's back and hip points are placed for his own body already; only the hands follow the other Link's grip
        // (young Link straps his shield to the forearm, adult Link holds it in the hand)
        if (plan.LinkOnLink) attach.RemoveWhere(n => !n.StartsWith("Weapon_", StringComparison.Ordinal));
        bool UnderWeapon(RawBone x) => plan.SourceHolds.Count > 0 && plan.SourceHolds.Any(h => { for (int p = sb.First(b => b.Name == h).Index; p >= 0; p = sb[p].Parent) if (p == x.Index) return true; return false; });
        foreach (var c in sb)
        {
            // (a bone only the source's own weapon is on is free once that is left out: ModelSwap.Write asks again)
            if (!attach.Contains(c.Name) || (c.Skinned && !plan.SourceHolds.Contains(c.Name)) || !target.TryGetValue(c.Name, out var l) || sb.Any(x => x.Parent == c.Index && !UnderWeapon(x))) continue;
            float dt = Vector3.Distance(c.Translation, l.Translation);
            float dr = Angle(c.Rotation, l.Rotation);
            if (dt > 0.05f || dr > 10f) plan.PlacedBones.Add((c.Name, $"equipment attach bone {dt * 100:0.#} cm / {dr:0}° from where Link has it; given Link's placement so equipment sits as authored"));
        }
    }

    /// The equipment attach bones the new model moves: the given offsets, else the ones the mod keeps for the target
    /// (<see cref="EquipmentOffsets"/>: auto-fitted and set by hand; a reset point keeps Link's placement). A bone the
    /// new model lacks, or one with skinned vertices (moving it would move the mesh), is left out with a note.
    ///
    /// When the mod's offsets file is there but can't be read (EQ-N1: locked, or not JSON), what the mod keeps is not
    /// known: no point counts as "never set", so the equipment fit is skipped for this swap (it would fit over points
    /// the user set by hand or reset, and its save is refused anyway) and the plan warns with why. The file stays as
    /// it is; the new model has Link's placement until the file reads again and the swap or Auto-fit is run again.
    internal static void PlanAttachOffsets(SwapPlan plan, SwapOptions options, string? modRoot, List<RawBone> sb, HashSet<string> finalBones)
    {
        string? unreadable = null;
        if (options.AttachOffsets == null)
        {
            EquipmentOffsets.TryLoadAllPoints(modRoot, out var all, out unreadable);
            plan.KeptAttach = all.GetValueOrDefault(plan.Fmdb) ?? new(StringComparer.Ordinal);
        }
        else plan.KeptAttach = new(StringComparer.Ordinal);
        var offsets = options.AttachOffsets ?? EquipmentOffsets.Moves(plan.KeptAttach);
        var turns = options.AttachOffsets != null ? options.AttachTurns ?? new Dictionary<string, Vector3>(StringComparer.Ordinal) : EquipmentOffsets.Turns(plan.KeptAttach);
        // nothing given: the attach points the mod has never set are fitted when the model is made (EquipmentFit);
        // the ones it keeps (fitted, set by hand or reset) stay as they are (FIT-C1)
        // (young Link keeps the attach points the game gives him: they are placed for his body)
        plan.FitsEquipment = plan.IsPlayer && plan.SourceActor != "Player_Child" && options.FitEquipment && options.AttachOffsets == null && unreadable == null;
        if (unreadable != null && plan.IsPlayer)
        {
            string warning = UnreadableOffsetsWarning(unreadable);
            if (!plan.Warnings.Contains(warning)) plan.Warnings.Add(warning);
        }
        foreach (var bone in offsets.Keys.Concat(turns.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var d = offsets.GetValueOrDefault(bone);
            var r = turns.GetValueOrDefault(bone);
            bool turned = !EquipmentOffsets.IsZeroTurn(r);
            if (EquipmentOffsets.IsZero(d) && !turned) continue;
            if (bone == OcarinaHold.Point) { plan.Ocarina = EquipmentOffsets.Point.Hand(d, r); continue; }   // in the clips, not the model
            if (!finalBones.Contains(bone)) { plan.Notes.Add($"equipment offset for {bone} left out: the new model has no {bone} bone"); continue; }
            if (sb.FirstOrDefault(b => b.Name == bone) is { Skinned: true }) { plan.Notes.Add($"equipment offset for {bone} left out: {bone} has skinned vertices, so moving it would move the mesh"); continue; }
            if (!EquipmentOffsets.IsZero(d)) plan.AttachOffsets[bone] = d;
            if (turned) plan.AttachTurns[bone] = r;
        }
    }

    /// The plan's warning when the mod's equipment positions couldn't be read (<paramref name="problem"/>:
    /// <see cref="EquipmentOffsets.ReadProblem"/>'s sentence).
    internal static string UnreadableOffsetsWarning(string problem) =>
        $"The equipment's positions in this mod couldn't be read, so this swap doesn't fit the equipment or move it: it sits where it does on Link, and the positions kept in the mod are left as they are. {problem}";

    static string Chain(string bone) => bone.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');

    static float Angle(Vector4 eulerA, Vector4 eulerB)
    {
        static Quaternion Q(Vector4 e) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X);
        float dot = MathF.Abs(Quaternion.Dot(Q(eulerA), Q(eulerB)));
        return 2 * MathF.Acos(Math.Min(1f, dot)) * 180 / MathF.PI;
    }

    // ------------------------------------------------------------------ cloth and helper bones

    internal static bool IsClothMember(string name) =>
        name.StartsWith("Phive/ClothParam/", StringComparison.Ordinal) || name.StartsWith("Phive/HelperBoneParam/", StringComparison.Ordinal) ||
        name.StartsWith("Phive/BoneGroupParam/", StringComparison.Ordinal) || name.StartsWith("Phive/ClothReaction/", StringComparison.Ordinal) ||
        name.StartsWith("Phive/ClothAdvancedOption/", StringComparison.Ordinal);

    /// The source's ControllerSet (its $parent chain merged), found through its actor's PhysicsRef.
    internal static Dictionary<string, object?>? CharacterControllerSet(Dictionary<string, byte[]> charFiles, IReadOnlyDictionary<string, string> components, out string? why)
    {
        why = null;
        if (!components.TryGetValue("PhysicsRef", out var phr)) { why = "no PhysicsRef"; return null; }
        if (Merged(charFiles, phr)?.GetValueOrDefault("ControllerSetPath") is not string csp) { why = "no ControllerSetPath"; return null; }
        var cs = Merged(charFiles, ResourcePaths.Member(csp));
        if (cs == null) why = $"{csp} isn't in its pack";
        return cs;
    }

    static readonly string[] ClothLists = ["Cloth", "ClothAdvandecOption", "ClothList", "ClothReaction", "HelperBoneList"];

    /// The target's ControllerSet with the source's cloth: its Cloth*, HelperBoneList, its helper bone groups after
    /// the target's groups whose bones all exist on the new skeleton; the members its entries name are copied in.
    /// <paramref name="sameNames"/> (a Link on a Link): both name their groups alike, and the source's replace the target's.
    /// (His settings name one member no pack of the game has, which is no fault of the swap.)
    internal static void ApplyCharacterCloth(List<string> notes, List<string> warnings, Dictionary<string, object?> cs, Dictionary<string, object?>? charCs,
                                             Dictionary<string, byte[]> files, Dictionary<string, byte[]> charFiles, HashSet<string> bones, string whose, bool sameNames = false)
    {
        foreach (var key in cs.Keys.Where(k => k.StartsWith("Cloth", StringComparison.Ordinal)).ToList()) cs.Remove(key);
        foreach (var key in ClothLists) cs[key] = charCs?.GetValueOrDefault(key) is List<object?> l ? Clone(l) : new List<object?>();
        if (charCs != null) foreach (var (key, v) in charCs) if (key.StartsWith("Cloth", StringComparison.Ordinal) && !cs.ContainsKey(key)) cs[key] = Clone(v);

        var theirs = charCs?.GetValueOrDefault("HelperBoneControlBoneGroup") as List<object?> ?? [];
        var taken = sameNames ? theirs.OfType<Dictionary<string, object?>>().Select(d => d.GetValueOrDefault("Name") as string).ToHashSet() : [];
        var groups = new List<object?>();
        var dropped = new List<string>();
        if (cs.GetValueOrDefault("HelperBoneControlBoneGroup") is List<object?> mine)
            foreach (var e in mine)
            {
                if (e is not Dictionary<string, object?> d || d.GetValueOrDefault("FilePath") is not string fp || taken.Contains(d.GetValueOrDefault("Name") as string)) continue;
                var doc = Doc(files, ResourcePaths.Member(fp));
                var names = doc == null ? null : Strings(doc, "").Select(x => x.Value).Where(x => !x.Contains('/')).ToList();
                if (names is { Count: > 0 } && names.All(bones.Contains)) groups.Add(e); else dropped.Add(d.GetValueOrDefault("Name") as string ?? fp);
            }
        groups.AddRange(theirs.Select(Clone));
        cs["HelperBoneControlBoneGroup"] = groups;
        if (dropped.Count > 0 && !notes.Any(n => n.Contains(whose + " helper bone groups")))
            notes.Add($"{whose} helper bone groups dropped (they name bones the new skeleton lacks): {string.Join(", ", dropped)}");

        // members the source's entries name
        var refs = new List<string>();
        foreach (var key in ClothLists.Append("HelperBoneControlBoneGroup"))
            if (charCs?.GetValueOrDefault(key) is List<object?> list)
                foreach (var e in list)
                    if (e is Dictionary<string, object?> d && d.GetValueOrDefault("FilePath") is string fp && fp.Length > 0) refs.Add(ResourcePaths.Member(fp));
        var queue = new Queue<string>(refs.Distinct());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var m = queue.Dequeue();
            if (!seen.Add(m)) continue;
            if (!charFiles.TryGetValue(m, out var b)) { if (!files.ContainsKey(m) && !sameNames) warnings.Add($"{m}: named by the character's settings but in neither pack"); continue; }
            if (files.TryGetValue(m, out var have))
            {
                if (!have.AsSpan().SequenceEqual(b) && !notes.Any(n => n.Contains(m))) notes.Add($"{m}: {whose} pack has its own copy (kept); the character's differs");
            }
            else files[m] = b;
            if (Containers.GameByml.IsByml(b) && Byml.AsDict(Containers.GameByml.ParsePlain(b))?.Str("$parent") is { Length: > 0 } par) queue.Enqueue(ResourcePaths.Member(par));
        }
    }

    /// The target's helper-bone groups and cloth names (the ones its sequence events switch off) mapped onto the new
    /// model: a group the source doesn't have keeps its name and holds the source's helper-group bones of the same
    /// body region; a cloth name the source doesn't have is renamed (in the event files) to the source's cloth of the
    /// same kind (lower body, hair, neck) whose name fits in the same bytes.
    static void MapSwitches(SwapPlan plan, Dictionary<string, object?> tCs, Dictionary<string, byte[]> tFiles, Dictionary<string, object?>? sCs, Dictionary<string, byte[]> sFiles,
                            Dictionary<string, object?> csDoc, Dictionary<string, byte[]> files, Dictionary<string, byte[]> template, List<RawBone> tb, List<RawBone> sb,
                            IEnumerable<string> eventCloth)
    {
        var tGroups = Groups(tCs, tFiles); var sGroups = sCs != null ? Groups(sCs, sFiles) : [];
        var have = (csDoc.GetValueOrDefault("HelperBoneControlBoneGroup") as List<object?> ?? []).OfType<Dictionary<string, object?>>()
                   .Select(e => e.GetValueOrDefault("Name") as string).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var (name, (bones, _)) in tGroups)
        {
            if (have.Contains(name) || sGroups.ContainsKey(name)) continue;
            var regions = bones.Select(b => Region(tb, b)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var match = sGroups.Values.Where(g => g.Bones.Any(b => Region(sb, b) is { } r && regions.Contains(r))).SelectMany(g => g.Bones).Distinct().ToList();
            if (match.Count == 0) { plan.Notes.Add($"helper switch {name} ({(regions.Count > 0 ? $"the target's {string.Join("/", regions)}" : "bones outside the target's main body")}): the new model has no helper group there; it switches nothing"); continue; }
            plan.HelperGroupAliases[name] = match;
            string member = $"Phive/BoneGroupParam/{plan.Fmdb}_{name}.phive__BoneGroupParam.bgyml";
            var template0 = sGroups.Values.First(g => g.Bones.Any(match.Contains)).Doc;
            var doc = Clone(template0);
            doc["Bones"] = match.Select(b => (object?)b).ToList();
            Put(files, member, doc, template);
            if (csDoc.GetValueOrDefault("HelperBoneControlBoneGroup") is not List<object?> list) csDoc["HelperBoneControlBoneGroup"] = list = [];
            list.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["FilePath"] = ResourcePaths.WorkRef(member), ["Name"] = name });
        }

        if (plan.LinkOnLink) return;   // both Links' cloth is named by the same scheme: a piece only one has stays his
        var tCloth = ClothNames(tCs).Concat(eventCloth).Distinct().ToList(); var sCloth = sCs != null ? ClothNames(sCs) : [];
        foreach (var name in tCloth)
        {
            if (sCloth.Contains(name) || ClothKind(name) is not { } kind) continue;
            var to = sCloth.FirstOrDefault(x => ClothKind(x) == kind && x.Length <= name.Length);
            if (to != null) plan.EventNames[name] = to;
            else if (sCloth.Any(x => ClothKind(x) == kind)) plan.Notes.Add($"cloth switch {name}: the new model's {kind} cloth has a longer name than fits; it switches nothing");
        }
    }

    static Dictionary<string, (List<string> Bones, Dictionary<string, object?> Doc)> Groups(Dictionary<string, object?> cs, Dictionary<string, byte[]> files)
    {
        var res = new Dictionary<string, (List<string>, Dictionary<string, object?>)>(StringComparer.Ordinal);
        foreach (var e in (cs.GetValueOrDefault("HelperBoneControlBoneGroup") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
            if (e.GetValueOrDefault("Name") is string n && e.GetValueOrDefault("FilePath") is string fp && Merged(files, ResourcePaths.Member(fp)) is { } d
                && d.GetValueOrDefault("Bones") is List<object?> bones)
                res[n] = (bones.OfType<string>().ToList(), d);
        return res;
    }

    static List<string> ClothNames(Dictionary<string, object?> cs) =>
        new[] { "ClothAdvandecOption", "ClothReaction" }.SelectMany(k => cs.GetValueOrDefault(k) as List<object?> ?? []).OfType<Dictionary<string, object?>>()
            .Select(e => e.GetValueOrDefault("Name") as string).OfType<string>().Where(n => n.Length > 0).Distinct().ToList();

    /// The kind of garment a cloth name is (lower body, hair, neck), or null when the name doesn't say.
    internal static string? ClothKind(string name)
    {
        string n = name.ToLowerInvariant();
        // a shoulder belt (Link's strap) is no lower-body garment: mapping its switch onto a dress turned the dress's
        // simulation off in Link's poses that only meant his strap
        if (n.Contains("shoulder")) return null;
        if (new[] { "skirt", "pants", "dress", "apron", "petticoat", "tunic", "belt", "waist", "robe", "coat", "loincloth" }.Any(n.Contains)) return "lower body";
        if (new[] { "hair", "fringe", "bang", "braid", "ponytail" }.Any(n.Contains)) return "hair";
        if (new[] { "necklace", "ribbon", "muffler", "scarf", "collar", "mant", "cape", "hood", "veil" }.Any(n.Contains)) return "neck";
        return null;
    }

    /// The body region a bone hangs from: its nearest main-body ancestor, coarsened (lower body, upper body, head, left/right arm).
    static string? Region(List<RawBone> bones, string name)
    {
        var b = bones.FirstOrDefault(x => x.Name == name);
        for (int i = b?.Index ?? -1; i >= 0; i = bones[i].Parent)
        {
            string n = bones[i].Name;
            if (!Preview.Animation.ClipBinding.IsMainBody(n)) continue;
            if (n.StartsWith("Leg", StringComparison.Ordinal) || n.StartsWith("Ankle", StringComparison.Ordinal) || n.StartsWith("Toe", StringComparison.Ordinal) || n is "Waist" or "Skl_Root" or "Root") return "lower body";
            if (n.StartsWith("Spine", StringComparison.Ordinal) || n.StartsWith("Clavicle", StringComparison.Ordinal) || n.StartsWith("Neck", StringComparison.Ordinal)) return "upper body";
            if (n.StartsWith("Head", StringComparison.Ordinal) || n.StartsWith("Face", StringComparison.Ordinal) || n.StartsWith("Hair", StringComparison.Ordinal)) return "head";
            if (n.EndsWith("_L", StringComparison.Ordinal)) return "left arm";
            if (n.EndsWith("_R", StringComparison.Ordinal)) return "right arm";
            return n;
        }
        return null;
    }

    // ------------------------------------------------------------------ strings in files

    internal static IEnumerable<(string Value, string Path)> Strings(object? o, string path)
    {
        switch (o)
        {
            case string s: yield return (s, path); break;
            case Dictionary<string, object?> d: foreach (var (k, v) in d) foreach (var x in Strings(v, path + "/" + k)) yield return x; break;
            case List<object?> l: for (int i = 0; i < l.Count; i++) foreach (var x in Strings(l[i], $"{path}[{i}]")) yield return x; break;
        }
    }

    /// The strings of a sequence file's pool (its bone masks name bones).
    internal static IEnumerable<string> PoolStrings(byte[] asb)
    {
        int pool = BitConverter.ToInt32(asb, 0x3C), size = BitConverter.ToInt32(asb, 0x60);
        if (pool <= 0 || pool + size > asb.Length) yield break;
        int s = pool;
        for (int i = pool; i < pool + size; i++)
            if (asb[i] == 0) { if (i > s) yield return Encoding.UTF8.GetString(asb, s, i - s); s = i + 1; }
    }

    /// Identifier-like runs of a binary file (AI and event files keep their names in a plain string pool).
    static IEnumerable<string> Words(byte[] data)
    {
        int s = -1;
        for (int i = 0; i <= data.Length; i++)
        {
            bool w = i < data.Length && (data[i] is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'_');
            if (w) { if (s < 0) s = i; }
            else if (s >= 0) { if (i - s >= 3) yield return Encoding.ASCII.GetString(data, s, i - s); s = -1; }
        }
    }
}
