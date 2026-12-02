using OotModStudio.Mods;
using OotModStudio.Schedule;
using OotModStudio.Containers;

namespace OotModStudio.Catalog;

/// Reads actor packs (Pack/Actor/&lt;Actor&gt;.pack.zs: a SARC of BYML component files) and works out how equipment
/// attaches to Link. Component files inherit through "$parent" ("Work/Component/X.gyml" = pack file "Component/X.bgyml").
public static class ActorPacks
{
    /// Keys kept as facts (substring match on the BYML key).
    static readonly string[] FactKeys =
    [
        "BoneName", "Offset", "Scale", "SheathName", "QuiverName", "BindType", "IsWorldMtxBind", "FmdbName", "ModelProjectName",
        "WeaponType", "HeadArmorDefault", "HideMaterialGroupNameList", "User", "Accessory", "Bind", "Sheath", "Equip", "HoldAnimationType", "HandIK",
    ];

    /// A pack's reference to one of its members -> the member ("?Work/Component/X.gyml" -> "Component/X.bgyml").
    /// The rule lives in <see cref="ResourcePaths.Member"/>.
    public static string Normalize(string reference) => ResourcePaths.Member(reference);

    /// "Component/WeaponParam/Weapon_Sword_Kokiri.game__component__WeaponParam.bgyml" -> "WeaponParam".
    public static string ComponentType(string packFile)
    {
        var parts = packFile.Split('/');
        if (parts.Length >= 3 && parts[0] is "Component" or "GameParameter") return parts[1];
        int dunder = packFile.LastIndexOf("__", StringComparison.Ordinal);
        if (dunder > 0) { var t = packFile[(dunder + 2)..]; int dot = t.IndexOf('.'); return dot > 0 ? t[..dot] : t; }
        return parts.Length > 1 ? parts[^2] : packFile;
    }

    sealed class Pack(Dictionary<string, byte[]> files)
    {
        readonly Dictionary<string, Dictionary<string, object?>?> _cache = new(StringComparer.Ordinal);

        public Dictionary<string, object?>? Load(string path, int depth = 0)
        {
            path = Normalize(path);
            if (_cache.TryGetValue(path, out var c)) return c;
            Dictionary<string, object?>? res = null;
            if (depth < 16 && files.TryGetValue(path, out var bytes) && Containers.GameByml.IsByml(bytes))
            {
                try
                {
                    res = Byml.AsDict(Containers.GameByml.ParsePlain(bytes));
                    if (res != null && res.Str("$parent") is { Length: > 0 } parent && Load(parent, depth + 1) is { } p) res = Byml.Merge(p, res);
                }
                catch { res = null; }
            }
            _cache[path] = res;
            return res;
        }
    }

    /// Reads one decompressed actor pack.
    public static ActorInfo? Read(string actorName, string packPath, byte[] plainSarc, Func<string, bool>? romfsExists = null)
    {
        var pack = new Pack(GameSarc.Read(plainSarc));
        var actor = pack.Load(ResourcePaths.ActorParamMember(actorName));
        if (actor == null) return null;
        var info = new ActorInfo { Name = actorName, PackPath = packPath };
        if (Byml.AsDict(actor.GetValueOrDefault("Components")) is not { } comps) return info;

        foreach (var (key, val) in comps)
        {
            if (val is not string r || r.Length == 0) continue;
            string file = Normalize(r);
            info.Components[key] = file;
            var doc = pack.Load(file);
            if (doc == null) continue;
            string type = ComponentType(file);
            if (key == "GameParameterTableRef" && Byml.AsDict(doc.GetValueOrDefault("Components")) is { } gp)
            {
                foreach (var (gk, gv) in gp)
                    if (gv is string gr && gr.Length > 0 && pack.Load(gr) is { } gdoc)
                    {
                        info.Components["GameParameter." + gk] = Normalize(gr);
                        AddFacts(info, ComponentType(Normalize(gr)), gdoc);
                    }
                continue;
            }
            if (key == "ModelInfoRef")
            {
                info.FmdbName = doc.Str("FmdbName");
                info.ModelProjectName = doc.Str("ModelProjectName");
            }
            if (key == "AnimationRef" && doc.GetValueOrDefault("AnimationResources") is List<object?> ar)
                foreach (var a in ar)
                    if (Byml.AsDict(a)?.Str("ModelProjectName") is { } mp) info.AnimationResources.Add(mp);
            AddFacts(info, type, doc);
        }
        if (info.FmdbName is { Length: > 0 } && info.ModelProjectName is { Length: > 0 })
        {
            string p = ResourcePaths.Model(info.ModelProjectName, info.FmdbName);
            if (romfsExists == null || romfsExists(p)) info.ModelPath = p;
        }
        return info;
    }

    static void AddFacts(ActorInfo info, string type, Dictionary<string, object?> doc)
    {
        foreach (var (k, v) in doc)
        {
            if (k is "$parent" or "BlackboardTableRef" || v is List<object?> { Count: > 8 }) continue;
            if (!FactKeys.Any(f => k.Contains(f, StringComparison.Ordinal))) continue;
            if (v is Dictionary<string, object?> d && !d.Keys.All(x => x is "X" or "Y" or "Z" or "W")) continue;
            info.Facts[$"{type}.{k}"] = Byml.Format(v);
        }
    }

    // ------------------------------------------------------------------ bindings

    static string? Fact(ActorInfo a, string key) => a.Facts.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

    static float[]? Vec(ActorInfo a, string key)
    {
        if (Fact(a, key) is not { } s) return null;
        var p = s.Split(',', StringSplitOptions.TrimEntries);
        if (p.Length != 3) return null;
        var r = new float[3];
        for (int i = 0; i < 3; i++) if (!float.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r[i])) return null;
        return r;
    }

    static float Scale(ActorInfo a, string type) =>
        Fact(a, type + ".PlayerEquipScale") is { } s && float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 1f;

    static string? Hand(string? bone) => bone switch
    {
        null => null,
        _ when bone.EndsWith("_L", StringComparison.Ordinal) && bone.StartsWith("Weapon", StringComparison.Ordinal) => "Left",
        _ when bone.EndsWith("_R", StringComparison.Ordinal) && bone.StartsWith("Weapon", StringComparison.Ordinal) => "Right",
        _ when bone.StartsWith("Pod", StringComparison.Ordinal) => "Back",
        _ when bone.StartsWith("Spine", StringComparison.Ordinal) => "Torso",
        _ => null,
    };

    public static EquipmentSlot SlotFor(ActorInfo a)
    {
        string n = a.Name;
        bool Has(string type) => a.Facts.Keys.Any(k => k.StartsWith(type + ".", StringComparison.Ordinal)) || a.Components.Values.Any(v => ComponentType(v) == type);
        if (Has("HookshotParam")) return EquipmentSlot.Hookshot;
        if (Has("BowParam")) return n.Contains("SlingShot", StringComparison.OrdinalIgnoreCase) ? EquipmentSlot.Slingshot : EquipmentSlot.Bow;
        if (Has("ShieldParam")) return EquipmentSlot.Shield;
        if (Has("SheathParam")) return n.Contains("Quiver", StringComparison.Ordinal) ? EquipmentSlot.Quiver : EquipmentSlot.Sheath;
        if (Has("WeaponParam"))
        {
            if (n.Contains("Sword", StringComparison.Ordinal) || n.Contains("DekuStick", StringComparison.Ordinal)) return EquipmentSlot.Sword;
            if (n.Contains("Hammer", StringComparison.Ordinal)) return EquipmentSlot.Hammer;
            if (n.Contains("Boomerang", StringComparison.Ordinal)) return EquipmentSlot.Boomerang;
            return EquipmentSlot.Tool;
        }
        if (Has("ArmorParam") || n.StartsWith("Armor_", StringComparison.Ordinal)) return SlotFromName(n);
        return n.StartsWith("Weapon_", StringComparison.Ordinal) ? EquipmentSlot.Tool : EquipmentSlot.None;
    }

    public static EquipmentSlot SlotFromName(string n)
    {
        if (n.Contains("Mask", StringComparison.Ordinal)) return EquipmentSlot.Mask;
        if (n.Contains("Head", StringComparison.Ordinal)) return EquipmentSlot.Head;
        if (n.Contains("Boot", StringComparison.Ordinal)) return EquipmentSlot.Boots;
        if (n.Contains("Gauntlet", StringComparison.Ordinal)) return EquipmentSlot.Gauntlets;
        if (n.Contains("GlassTruth", StringComparison.Ordinal)) return EquipmentSlot.Lens;
        if (n.Contains("AgonyStone", StringComparison.Ordinal)) return EquipmentSlot.Accessory;
        if (n.StartsWith("Armor_", StringComparison.Ordinal)) return EquipmentSlot.Tunic;
        if (n.StartsWith("Weapon_Sword", StringComparison.Ordinal)) return EquipmentSlot.Sword;
        if (n.StartsWith("Weapon_Shield", StringComparison.Ordinal)) return EquipmentSlot.Shield;
        if (n.StartsWith("Weapon_Sheath", StringComparison.Ordinal)) return EquipmentSlot.Sheath;
        if (n.StartsWith("Weapon_Quiver", StringComparison.Ordinal)) return EquipmentSlot.Quiver;
        if (n.Contains("Bow", StringComparison.Ordinal)) return EquipmentSlot.Bow;
        if (n.Contains("SlingShot", StringComparison.Ordinal)) return EquipmentSlot.Slingshot;
        if (n.Contains("Hookshot", StringComparison.Ordinal) || n.Contains("Longshot", StringComparison.Ordinal)) return EquipmentSlot.Hookshot;
        return EquipmentSlot.None;
    }

    /// Derives attachment records for every equipment actor against the player actors (Player_Adult / Player_Child).
    public static List<EquipmentBinding> DeriveBindings(IReadOnlyDictionary<string, ActorInfo> actors, Func<string?, string?> entryIdForModel)
    {
        var res = new List<EquipmentBinding>();
        var users = new[] { "Player_Adult", "Player_Child" }.Where(actors.ContainsKey).Select(u => actors[u]).ToList();
        const string EU = "EquipmentUserParam.";

        foreach (var user in users)
        {
            // User-side attachment points that do not name an equipment actor (accessories: pouch, ocarina holder, ...).
            for (int i = 1; i <= 4; i++)
                if (Fact(user, $"{EU}AccessoryBindBoneName{i}") is { } bone)
                    res.Add(new EquipmentBinding
                    {
                        EquipmentActor = $"Accessory{i}", User = user.Name, Slot = EquipmentSlot.Accessory, State = BindState.Worn, Method = BindMethod.Bone,
                        TargetBone = bone, Hand = Hand(bone),
                        Translate = Vec(user, $"{EU}Accessory{i}TransOffset") ?? [0, 0, 0], RotateDeg = Vec(user, $"{EU}Accessory{i}RotateOffset") ?? [0, 0, 0],
                        Source = $"{user.PackPath}: {user.Components.GetValueOrDefault("EquipmentUserRef")} AccessoryBindBoneName{i} / Accessory{i}Trans/RotateOffset",
                        Notes = "Generic accessory slot of the equipment user (which actor uses it is decided in code/AI).",
                    });
        }

        foreach (var a in actors.Values.OrderBy(a => a.Name, StringComparer.Ordinal))
        {
            if (a.Name.StartsWith("Player_", StringComparison.Ordinal)) continue;
            var slot = SlotFor(a);
            if (slot == EquipmentSlot.None) continue;
            string? eid = entryIdForModel(a.ModelPath);
            var forUsers = users.Where(u => !(a.Name.Contains("_Adult_", StringComparison.Ordinal) && u.Name == "Player_Child")
                                         && !(a.Name.Contains("_Child_", StringComparison.Ordinal) && u.Name == "Player_Adult")).ToList();
            foreach (var u in forUsers)
            {
                EquipmentBinding B(BindState st, string? bone, string type, string prefix, string src, string? notes = null) => new()
                {
                    EquipmentActor = a.Name, EquipmentId = eid, User = u.Name, Slot = slot, State = st, Method = BindMethod.Bone,
                    TargetBone = bone, Hand = Hand(bone),
                    Translate = Vec(a, $"{type}.{prefix}TransOffset") ?? [0, 0, 0],
                    RotateDeg = Vec(a, $"{type}.{prefix}RotateOffset") ?? [0, 0, 0],
                    Scale = st is BindState.Drawn or BindState.Held or BindState.Ride ? Scale(a, type) : 1f,
                    Source = src, Notes = notes,
                };
                string pk = a.PackPath, upk = u.PackPath;
                switch (slot)
                {
                    case EquipmentSlot.Sword or EquipmentSlot.Hammer or EquipmentSlot.Boomerang or EquipmentSlot.Tool when a.Facts.Keys.Any(k => k.StartsWith("WeaponParam.", StringComparison.Ordinal)):
                    {
                        string? drawn = Fact(u, EU + "WeaponEquippedBoneName");
                        res.Add(B(BindState.Drawn, drawn, "WeaponParam", "Draw", $"{upk}: EquipmentUserParam.WeaponEquippedBoneName + {pk}: WeaponParam.DrawTrans/RotateOffset, PlayerEquipScale"));
                        if (Vec(a, "WeaponParam.RideTransOffset") != null)
                            res.Add(B(BindState.Ride, drawn, "WeaponParam", "Ride", $"{pk}: WeaponParam.RideTrans/RotateOffset (on horseback)"));
                        if (Fact(a, "WeaponParam.SheathName") is { } sheathRef)
                        {
                            string sheath = Path.GetFileName(Normalize(sheathRef)).Split('.')[0];
                            string? sheathBone = actors.TryGetValue(sheath, out var sa) ? Fact(sa, "SheathParam.BindBoneName") : null;
                            sheathBone ??= Fact(u, EU + "WeaponSheathedBoneName");
                            res.Add(B(BindState.Sheathed, sheathBone, "WeaponParam", "Sheath",
                                $"{pk}: WeaponParam.SheathName={sheath}, SheathTrans/RotateOffset; {sheath}: SheathParam.BindBoneName",
                                $"Sheathed inside {sheath}; the sheath actor binds to {sheathBone ?? "?"} and the offset places the weapon (and its sheath) on that bone."));
                        }
                        else if (Vec(a, "WeaponParam.SheathTransOffset") != null)
                            res.Add(B(BindState.Sheathed, Fact(u, EU + "WeaponSheathedBoneName"), "WeaponParam", "Sheath", $"{pk}: WeaponParam.SheathTrans/RotateOffset"));
                        break;
                    }
                    case EquipmentSlot.Shield:
                        res.Add(B(BindState.Drawn, Fact(u, EU + "ShieldEquippedBoneName"), "ShieldParam", "Draw", $"{upk}: EquipmentUserParam.ShieldEquippedBoneName + {pk}: ShieldParam.DrawTrans/RotateOffset"));
                        res.Add(B(BindState.Sheathed, Fact(u, EU + "ShieldSheathedBoneName"), "ShieldParam", "Sheath", $"{upk}: EquipmentUserParam.ShieldSheathedBoneName + {pk}: ShieldParam.SheathTrans/RotateOffset"));
                        break;
                    case EquipmentSlot.Bow or EquipmentSlot.Slingshot:
                        res.Add(B(BindState.Drawn, Fact(a, "BowParam.BowEquippedBoneName") ?? Fact(u, EU + "BowEquippedBoneName"), "BowParam", "Draw", $"{upk}: EquipmentUserParam.BowEquippedBoneName + {pk}: BowParam.DrawTrans/RotateOffset"));
                        res.Add(B(BindState.Sheathed, Fact(u, EU + "BowSheathedBoneName") ?? Fact(u, EU + "ShieldSheathedBoneName"), "BowParam", "Sheath",
                            $"{pk}: BowParam.SheathTrans/RotateOffset; bone from EquipmentUserParam.{(Fact(u, EU + "BowSheathedBoneName") != null ? "BowSheathedBoneName" : "ShieldSheathedBoneName (no BowSheathedBoneName set)")}",
                            Fact(u, EU + "BowSheathedBoneName") == null ? "Stow bone not set for this user; assumed to share the back bone (Pod_A)." : null));
                        break;
                    case EquipmentSlot.Hookshot:
                        res.Add(B(BindState.Drawn, Fact(a, "HookshotParam.BowEquippedBoneName") ?? Fact(u, EU + "BowEquippedBoneName"), "HookshotParam", "Draw",
                            $"{pk}: HookshotParam.BowEquippedBoneName (overrides the user's BowEquippedBoneName)"));
                        res.Add(B(BindState.Sheathed, Fact(u, EU + "BowSheathedBoneName") ?? Fact(u, EU + "ShieldSheathedBoneName"), "HookshotParam", "Sheath",
                            $"{pk}: HookshotParam.SheathTrans/RotateOffset (same values as BowParam); bone assumed as for the bow",
                            "Hookshot uses the bow's equip/stow path (EquipmentType bow-like); offsets are copies of the bow's."));
                        break;
                    case EquipmentSlot.Sheath or EquipmentSlot.Quiver:
                        res.Add(B(BindState.Worn, Fact(a, "SheathParam.BindBoneName"), "SheathParam", "-", $"{pk}: SheathParam.BindBoneName",
                            "No offset of its own; the owning weapon's WeaponParam.SheathTrans/RotateOffset applies when stowed."));
                        break;
                    default: // armour, masks, heads, boots, gauntlets: bone-for-bone binding
                    {
                        string? bindType = Fact(a, "SameBoneModelBindParam.BindType");
                        if (bindType == null && !a.Components.ContainsKey("SameBoneModelBindRef")) continue;
                        if (eid == null) continue; // base actors (Armor_Mask_Base) carry a dummy model
                        res.Add(new EquipmentBinding
                        {
                            EquipmentActor = a.Name, EquipmentId = eid, User = u.Name, Slot = slot, State = BindState.Worn, Method = BindMethod.SameBone,
                            SameBoneType = bindType ?? "RotTrans", WorldMatrix = Fact(a, "SameBoneModelBindParam.IsWorldMtxBind") == "true",
                            Source = $"{pk}: {a.Components.GetValueOrDefault("SameBoneModelBindRef")} (BindType{(Fact(a, "SameBoneModelBindParam.IsWorldMtxBind") != null ? ", IsWorldMtxBind" : "")})",
                            Notes = "Each bone of the equipment skeleton copies the user's bone of the same name; no offset.",
                        });
                        break;
                    }
                }
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ editing a pack's members
    // (a pack as member name -> bytes; documents read with BymlDoc so they write back with their node types)

    /// One member's document as it is (no $parent merged); null when the pack has no such BYML member.
    public static Dictionary<string, object?>? Doc(IReadOnlyDictionary<string, byte[]> files, string member) =>
        files.TryGetValue(Normalize(member), out var b) && Containers.GameByml.IsByml(b) ? BymlDoc.Parse(b) as Dictionary<string, object?> : null;

    /// A member with its $parent chain merged in (parents inside the same pack).
    public static Dictionary<string, object?>? Merged(IReadOnlyDictionary<string, byte[]> files, string member, int depth = 0)
    {
        var d = Doc(files, member);
        if (d == null || depth > 16) return d;
        if (d.GetValueOrDefault("$parent") is string { Length: > 0 } p && Merged(files, p, depth + 1) is { } pd) d = Byml.Merge(pd, d);
        return d;
    }

    /// Writes a document into the pack, in the BYML version the template's copy of that member (or any member) has.
    public static void Put(Dictionary<string, byte[]> files, string member, Dictionary<string, object?> doc, IReadOnlyDictionary<string, byte[]> template)
    {
        ushort version = template.TryGetValue(member, out var old) && old.Length > 4 ? (ushort)(old[2] | old[3] << 8)
                       : template.Values.FirstOrDefault(b => Containers.GameByml.IsByml(b)) is { } any ? (ushort)(any[2] | any[3] << 8) : (ushort)7;
        files[member] = BymlDoc.Write(doc, version);
    }

    /// The members as a SARC with the template's hash key and byte order, in name order (unpacked).
    public static byte[] WriteSarc(byte[] templatePlain, IReadOnlyDictionary<string, byte[]> files) => GameSarc.Write(files, templatePlain);

    /// The members as a new SARC with the default header (a pack made from nothing), in name order (unpacked).
    public static byte[] WriteSarc(IReadOnlyDictionary<string, byte[]> files) => GameSarc.Write(files);

    /// A deep copy of a BYML value (documents, lists, hash dictionaries, binary data).
    public static T Clone<T>(T value) => (T)CloneObj(value)!;

    static object? CloneObj(object? o) => o switch
    {
        Dictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => CloneObj(kv.Value), StringComparer.Ordinal),
        List<object?> l => l.Select(CloneObj).ToList(),
        BymlHashDict h => CloneHash(h),
        byte[] b => b.ToArray(),
        _ => o,
    };

    static BymlHashDict CloneHash(BymlHashDict h) { var c = new BymlHashDict { Wide = h.Wide }; foreach (var kv in h.Items) c.Items.Add(new(kv.Key, CloneObj(kv.Value))); return c; }
}
