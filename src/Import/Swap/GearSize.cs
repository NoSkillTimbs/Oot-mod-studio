using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Import.Fit;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Import.Swap;

/// THE EQUIPMENT SIZE (Characters › Equipment › Size): every piece the player wears or carries (sword,
/// shield, mask, gauntlets, boots) drawn 50-200 % of its own size on a swapped character, kept per swap in the mod's
/// equipment file (<see cref="EquipmentOffsets"/>, beside the positions) so a re-swap keeps it.
///
/// HOW A SIZE IS DRAWN IN GAME: a scaled COPY of the piece's own model, shipped under the swap's model project
/// (Model/&lt;project&gt;.&lt;swap&gt;_GearSize_&lt;piece&gt;.bfres.zs), and the piece's own actor pack pointed at it through a NEW
/// ModelInfo member of its own name (Component/ModelInfo/&lt;copy&gt;.engine__component__ModelInfo.bgyml) and its ActorParam's
/// ModelInfoRef. Never a member another game pack has at the same path (the armour's ModelInfo is shared with the
/// item pickup's and the inventory's packs: a changed shared member is what broke the gear-fit test), so the
/// item pickups and the inventory keep the game's model. At 100 % nothing is written (no copy, no pack), and a size put
/// back to 100 % takes its copy and its pack change back out.
///  * gauntlets and boots are skinned to the wearer's arm/hand and leg/foot bones: their copy is scaled RADIALLY about
///    the limb's bone line (forearm: elbow to wrist; lower leg: knee to ankle), so the cuff or shaft gets wider or
///    narrower without moving along the limb; the last <see cref="FadeM"/> before the wrist / ankle joint fades back to
///    the piece's own size and nothing past the joint moves, so the glove and the boot stay on the hand and foot.
///    Normals are kept; every detail level shares the vertex buffer, so all LODs follow.
///  * sword, shield and mask are rigid: their copy is scaled uniformly about the point it hangs from (the model's own
///    origin, the attach point; a mask about its Head_2 bone, the face point). A sword's sheath is scaled with it.
/// Why not the attach bone (the position's mechanism): one attach bone carries several pieces (Pod_A: the stowed
/// shield, sword and sheath), so a bone scale can't size one piece; and Link's clips drive Pod_A and the hands
/// (<see cref="EquipmentOffsets.TurnHeld"/>: only their move holds in game), so a scale there would be put back.
///
/// FALLBACK (<see cref="Mode.Replace"/>, --gear-size-mode replace): whether the game loads a repointed armour model is
/// not yet seen in game. If it doesn't, the copy is written over the piece's own game
/// model path instead (no pack change at all); then the pickups and the inventory show the scaled piece too.
public static class GearSize
{
    public const float Min = 0.5f, Max = 2f;
    /// The name part of a size copy (its model and its ModelInfo member).
    public const string Tag = "_GearSize";
    /// Gauntlets / boots: the last stretch before the wrist / ankle joint fades back to the piece's own size (m).
    public const float FadeM = 0.03f;

    public enum Kind { Sword, Shield, Mask, Gauntlets, Boots }

    /// How the copy reaches the game: its own ModelInfo in the piece's pack (default), or over the game's model path.
    public enum Mode { Repoint, Replace }

    public static bool Radial(Kind k) => k is Kind.Gauntlets or Kind.Boots;

    /// The kind of piece an actor is (null: not one the size knows).
    public static Kind? KindOf(string actor) =>
        actor.StartsWith("Armor_Adult_Gauntlet_", StringComparison.Ordinal) ? Kind.Gauntlets
        : actor is "Armor_Adult_HeavyBoot" or "Armor_Adult_HoverBoot" ? Kind.Boots
        : actor.Contains("_Mask_", StringComparison.Ordinal) ? Kind.Mask
        : actor.StartsWith("Weapon_Shield_", StringComparison.Ordinal) ? Kind.Shield
        : actor.StartsWith("Weapon_", StringComparison.Ordinal) ? Kind.Sword
        : null;

    /// The gauntlets and boots the adult player wears (the Equipment tab's rows), with their words.
    public static readonly (string Actor, string Words)[] Worn =
    [
        ("Armor_Adult_Gauntlet_Silver", "Silver Gauntlets"), ("Armor_Adult_Gauntlet_Gold", "Golden Gauntlets"),
        ("Armor_Adult_HeavyBoot", "Iron Boots"), ("Armor_Adult_HoverBoot", "Hover Boots"),
    ];

    public static string? WornWords(string actor) => Worn.FirstOrDefault(w => w.Actor == actor).Words;

    /// The gauntlets and boots the game draws on the adult player in this state: each piece's own game model and the
    /// materials of it the game hides, and the body materials the worn pieces hide (<paramref name="read"/>: the
    /// swap's mod over the game, so the body's hide groups are the swap's).
    public static (List<(string Actor, Kind Kind, PreviewModel Own, IReadOnlySet<string> Hidden)> Worn, HashSet<string> Body)
        WornGear(Func<string, byte[]?> read, Func<string, byte[]?> game, Gauntlets gl, Boots bt)
    {
        var res = new List<(string, Kind, PreviewModel, IReadOnlySet<string>)>();
        var plan = GameDrawModel.Resolve(new PackActorDocs(read), "Player_Adult", new GameDrawState(Tunic.Kokiri, gl, bt));
        foreach (var d in plan.Models.Skip(1).Where(d => d.Role is DrawRole.Gauntlets or DrawRole.Boots))
        {
            if (KindOf(d.Actor) is not { } kind || GameModelOf(game, d.Actor) is not { } gm || game(gm) is not { } bytes) continue;
            res.Add((d.Actor, kind, PreviewModelLoader.Load(bytes, Path.GetFileName(gm)), d.HiddenMaterials));
        }
        return (res, new HashSet<string>(plan.Wearer.HiddenMaterials, StringComparer.Ordinal));
    }

    /// A size as kept (rounded to a hundredth, inside the range); 1 when not finite.
    public static float Clamp(float s) => float.IsFinite(s) ? MathF.Round(Math.Clamp(s, Min, Max), 2) : 1f;

    /// 100 %: nothing to draw differently.
    public static bool IsOne(float s) => MathF.Abs(s - 1) < 0.005f;

    /// "118 %".
    public static string Percent(float s) => $"{MathF.Round(s * 100):0} %";

    // ------------------------------------------------------------------ the scaling

    /// A limb line of a piece in its model's bind space: start (elbow / knee) to end (wrist / ankle).
    public readonly record struct Line(Vector3 A, Vector3 B);

    static readonly (string From, string To)[] GauntletLines = [("Arm_2_L", "Wrist_L"), ("Arm_2_R", "Wrist_R")];
    static readonly (string From, string To)[] BootLines = [("Leg_2_L", "Ankle_L"), ("Leg_2_R", "Ankle_R")];

    /// The limb lines a radial piece is scaled about, from its own skeleton (empty for a rigid piece, or when the
    /// model lacks the bones).
    public static List<Line> Lines(PreviewModel m, Kind k)
    {
        var res = new List<Line>();
        if (!Radial(k)) return res;
        foreach (var (from, to) in k == Kind.Gauntlets ? GauntletLines : BootLines)
            if (m.Bone(from) is int a and >= 0 && m.Bone(to) is int b and >= 0) res.Add(new Line(m.Bones[a].BindWorld.Translation, m.Bones[b].BindWorld.Translation));
        return res;
    }

    /// The point a rigid piece is scaled about, in its model's space: a mask's face point (its Head_2, else Head), any
    /// other piece its own origin (the attach point).
    public static Vector3 Pivot(PreviewModel m, Kind k)
    {
        if (k == Kind.Mask)
            foreach (var name in new[] { "Head_2", "Head" })
                if (m.Bone(name) is int i and >= 0) return m.Bones[i].BindWorld.Translation;
        return Vector3.Zero;
    }

    /// The factor a radial piece's vertex at <paramref name="t"/> along its line (0 the start joint, 1 the end
    /// joint; <paramref name="len"/> the line's length) is scaled by: <paramref name="s"/> along the limb, fading back
    /// to 1 over the last <see cref="FadeM"/> before the end joint, 1 past it.
    public static float Factor(float t, float len, float s)
    {
        float before = (1 - t) * len;   // how far before the end joint
        if (before <= 0) return 1;
        if (before >= FadeM) return s;
        float x = before / FadeM;
        return 1 + (s - 1) * (x * x * (3 - 2 * x));
    }

    /// Where a radial piece's vertex goes at size <paramref name="s"/>: out from (or in toward) its nearest limb line,
    /// at the same place along it.
    public static Vector3 RadialMove(Vector3 p, IReadOnlyList<Line> lines, float s)
    {
        if (lines.Count == 0) return p;
        Line best = lines[0]; float bd = float.MaxValue;
        foreach (var l in lines)
        {
            var ax = l.B - l.A; float len2 = ax.LengthSquared();
            float tc = len2 > 1e-10f ? Math.Clamp(Vector3.Dot(p - l.A, ax) / len2, 0, 1) : 0;
            float d = Vector3.DistanceSquared(p, l.A + ax * tc);
            if (d < bd) { bd = d; best = l; }
        }
        var bx = best.B - best.A; float l2 = bx.LengthSquared();
        if (l2 < 1e-10f) return p;
        float t = Vector3.Dot(p - best.A, bx) / l2;
        var a = best.A + bx * t;
        return a + (p - a) * Factor(t, MathF.Sqrt(l2), s);
    }

    /// Where any piece's vertex (model space) goes at size <paramref name="s"/>.
    public static Func<Vector3, Vector3> Mover(PreviewModel m, Kind k, float s)
    {
        if (Radial(k)) { var lines = Lines(m, k); return p => RadialMove(p, lines, s); }
        var pivot = Pivot(m, k);
        return p => pivot + (p - pivot) * s;
    }

    /// A copy of the piece's model at size <paramref name="s"/> (positions moved; normals, bones, materials shared):
    /// the preview draws and the clip check measures this. The model itself at 100 %.
    public static PreviewModel Scaled(PreviewModel m, Kind k, float s)
    {
        if (IsOne(s)) return m;
        var move = Mover(m, k, s);
        var c = new PreviewModel { Name = m.Name };
        c.Bones.AddRange(m.Bones); foreach (var kv in m.BoneIndex) c.BoneIndex[kv.Key] = kv.Value; c.Materials.AddRange(m.Materials);
        foreach (var me in m.Meshes)
            c.Meshes.Add(new PreviewMesh
            {
                Name = me.Name, Material = me.Material, Positions = me.Positions.Select(move).ToArray(), Normals = me.Normals, Uv0 = me.Uv0, PictureUv = me.PictureUv, Indices = me.Indices,
                Lods = me.Lods, Colours = me.Colours, Influences = me.Influences, Bones = me.Bones, Weights = me.Weights, Visible = me.Visible,
            });
        return c;
    }

    /// The model-space matrix (row vectors) that scales a rigid piece about its pivot: the preview puts it before the
    /// attachment's own offset.
    public static Matrix4x4 RigidMatrix(Vector3 pivot, float s) =>
        IsOne(s) ? Matrix4x4.Identity : Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateScale(s) * Matrix4x4.CreateTranslation(pivot);

    /// The game model <paramref name="plain"/> (decompressed BFRES) at size <paramref name="s"/>: every shape's
    /// vertex positions moved in place (all detail levels share them; normals and everything else kept byte for byte),
    /// then renamed to <paramref name="fileName"/> / <paramref name="modelName"/> when given. Null, with why in
    /// <paramref name="notes"/>, when a shape's positions aren't in a layout this writes.
    public static byte[]? ScaledCopy(byte[] plain, Kind k, float s, string? fileName, string? modelName, ICollection<string> notes)
    {
        var model = PreviewModelLoader.Load(plain, modelName ?? "piece");
        if (Radial(k) && Lines(model, k).Count == 0) { notes.Add($"size: the model has no {(k == Kind.Gauntlets ? "forearm (Arm_2 to Wrist)" : "lower leg (Leg_2 to Ankle)")} bones to scale about"); return null; }
        var move = Mover(model, k, s);
        return MovedCopy(plain, model, (_, _, was) => move(was), fileName, modelName, notes, "size");
    }

    /// <paramref name="plain"/> (decompressed BFRES, read as <paramref name="model"/>) with every skinned vertex moved to
    /// <paramref name="move"/>(preview mesh, vertex, bind position) in place (normals and everything else kept byte for
    /// byte; a rigid shape's vertices are taken into its bone's space), then renamed when names are given. Null, with why
    /// in <paramref name="notes"/> (prefixed <paramref name="what"/>), when a shape's positions aren't in a layout this writes.
    internal static byte[]? MovedCopy(byte[] plain, PreviewModel model, Func<int, int, Vector3, Vector3> move, string? fileName, string? modelName, ICollection<string> notes, string what)
    {
        var data = (byte[])plain.Clone();
        var raw = new PlayerFit.RawModel(data);
        var used = new HashSet<int>();
        foreach (var sh in raw.Shapes)
        {
            // the preview's mesh of this shape: same name and vertex count (in file order)
            int k2 = -1;
            for (int i = 0; i < model.Meshes.Count; i++)
                if (!used.Contains(i) && model.Meshes[i].Positions.Length == sh.Vertices && (model.Meshes[i].Name == sh.Name || model.Meshes[i].Name.StartsWith(sh.Name + "__", StringComparison.Ordinal))) { k2 = i; break; }
            if (k2 < 0) { notes.Add($"{what}: {sh.Name} isn't read the same way by the preview; not changed"); return null; }
            used.Add(k2);
            var me = model.Meshes[k2];
            if (!sh.Attributes.TryGetValue("_p0", out var at) || at.Buffer != 0 || at.Format is not (0x518 or 0x515)) { notes.Add($"{what}: {sh.Name}'s positions aren't in a layout this writes"); return null; }
            for (int v = 0; v < sh.Vertices; v++)
            {
                var was = me.Positions[v];
                var to = move(k2, v, was);
                if (to == was) continue;
                int o = sh.Base + v * sh.Stride + at.Offset;
                Vector3 stored;
                if (sh.Skin >= 2) stored = to;   // model space
                else
                {
                    // a rigid shape stores its vertices in its bone's space: the move taken into that space
                    int b = me.Bones.Length > v * me.Influences ? me.Bones[v * me.Influences] : -1;
                    var local = Read(data, o, at.Format);
                    if (b < 0 || b >= model.Bones.Count || !Matrix4x4.Invert(model.Bones[b].BindWorld, out var inv)) inv = Matrix4x4.Identity;
                    stored = local + Vector3.TransformNormal(to - was, inv);
                }
                Write(data, o, at.Format, stored);
            }
        }
        return fileName != null ? BfresNames.Rename(data, fileName, modelName) : data;
    }

    static Vector3 Read(byte[] d, int o, int format) => format == 0x518
        ? new(BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o)), BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o + 4)), BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o + 8)))
        : new((float)BinaryPrimitives.ReadHalfLittleEndian(d.AsSpan(o)), (float)BinaryPrimitives.ReadHalfLittleEndian(d.AsSpan(o + 2)), (float)BinaryPrimitives.ReadHalfLittleEndian(d.AsSpan(o + 4)));

    static void Write(byte[] d, int o, int format, Vector3 p)
    {
        if (format == 0x518)
        {
            BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(o), p.X); BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(o + 4), p.Y); BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(o + 8), p.Z);
        }
        else
        {
            BinaryPrimitives.WriteHalfLittleEndian(d.AsSpan(o), (Half)p.X); BinaryPrimitives.WriteHalfLittleEndian(d.AsSpan(o + 2), (Half)p.Y); BinaryPrimitives.WriteHalfLittleEndian(d.AsSpan(o + 4), (Half)p.Z);
        }
    }

    // ------------------------------------------------------------------ the copies in a mod

    /// The copy's names for <paramref name="actor"/> on the swap <paramref name="swapFmdb"/> (Player_Ruto_001_Adult)
    /// in <paramref name="project"/> (the swap's model project): Model/&lt;project&gt;.&lt;swap&gt;_GearSize_Gauntlet_Gold.bfres.zs.
    public static (string Project, string Fmdb, string Path) CopyName(string project, string swapFmdb, string actor)
    {
        string shortName = actor.Replace("Armor_Adult_", "", StringComparison.Ordinal).Replace("Armor_Child_", "", StringComparison.Ordinal).Replace("Weapon_", "", StringComparison.Ordinal);
        string fmdb = $"{swapFmdb}{Tag}_{shortName}";
        return (project, fmdb, ResourcePaths.Model(project, fmdb));
    }

    /// The new ModelInfo member a copy is named by (in the piece's own pack only).
    public static string InfoMember(string fmdb) => $"Component/ModelInfo/{fmdb}.engine__component__ModelInfo.bgyml";

    /// The actors a size of <paramref name="actor"/> writes: the piece, and a sword's sheath (so the stowed sword
    /// still sits in it).
    public static List<string> ActorsFor(Studio studio, string actor, string? modRoot)
    {
        var res = new List<string> { actor };
        if (KindOf(actor) == Kind.Sword && ModdedRomfs.Read(studio, ResourcePaths.ActorPack(actor), modRoot)?.Plain is { } b)
            try
            {
                if (ActorPacks.Read(actor, ResourcePaths.ActorPack(actor), b)?.Facts.GetValueOrDefault("WeaponParam.SheathName") is { Length: > 0 } sn)
                {
                    string sheath = Path.GetFileName(ActorPacks.Normalize(sn)).Split('.')[0];
                    if (ModdedRomfs.ReadGame(studio, ResourcePaths.ActorPack(sheath)) != null) res.Add(sheath);
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { }
        return res;
    }

    /// The game's own model of an actor (its game pack's ModelInfo), or null.
    public static string? GameModelOf(Func<string, byte[]?> game, string actor)
    {
        if (game(ResourcePaths.ActorPack(actor)) is not { } p) return null;
        var files = GameSarc.Read(p);
        var comps = ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") as Dictionary<string, object?>;
        if (comps?.GetValueOrDefault("ModelInfoRef") is not string mr || ActorPacks.Merged(files, ResourcePaths.Member(mr)) is not { } mi) return null;
        return mi.GetValueOrDefault("ModelProjectName") is string pr && mi.GetValueOrDefault("FmdbName") is string f ? ResourcePaths.Model(pr, f) : null;
    }

    /// The piece's pack with its ActorParam naming <paramref name="copy"/> through a new ModelInfo member of the copy's
    /// own name (null copy: the size's member taken out and the ModelInfoRef put back as the game has it).
    /// <paramref name="modPack"/>: the pack as the mod has it (the game's when it has none). Every member the game
    /// pack has keeps the game's bytes unless the mod changed it already; only the ActorParam and the new member change.
    /// Returns the pack and whether it is the game's own again (every member as the game has it).
    public static (byte[] Plain, bool IsGame) Repoint(string actor, byte[] modPack, byte[] gamePack, (string Project, string Fmdb)? copy)
    {
        var files = GameSarc.Read(modPack);
        var game = GameSarc.Read(gamePack);
        var outF = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        foreach (var key in outF.Keys.Where(k => k.StartsWith("Component/ModelInfo/", StringComparison.Ordinal) && k.Contains(Tag, StringComparison.Ordinal)).ToList()) outF.Remove(key);
        string ak = ResourcePaths.ActorParamMember(actor);
        var ad = ActorPacks.Clone(ActorPacks.Doc(files, ak) ?? throw new InvalidDataException($"{actor} has no ActorParam"));
        if (ad.GetValueOrDefault("Components") is not Dictionary<string, object?> c) ad["Components"] = c = new Dictionary<string, object?>(StringComparer.Ordinal);
        var gameDoc = ActorPacks.Doc(game, ak);
        var gameComps = gameDoc?.GetValueOrDefault("Components") as Dictionary<string, object?>;
        if (copy is { } cp)
        {
            var gameMerged = ActorPacks.Merged(game, ak)?.GetValueOrDefault("Components") as Dictionary<string, object?>;
            string? gameRef = gameMerged?.GetValueOrDefault("ModelInfoRef") as string;
            var info = gameRef != null && ActorPacks.Doc(game, ResourcePaths.Member(gameRef)) is { } gi ? ActorPacks.Clone(gi) : new Dictionary<string, object?>(StringComparer.Ordinal);
            info["FmdbName"] = cp.Fmdb; info["ModelProjectName"] = cp.Project;
            string member = InfoMember(cp.Fmdb);
            ActorPacks.Put(outF, member, info, gameRef != null && game.ContainsKey(ResourcePaths.Member(gameRef)) ? new Dictionary<string, byte[]>(StringComparer.Ordinal) { [member] = game[ResourcePaths.Member(gameRef)] } : game);
            c["ModelInfoRef"] = ResourcePaths.PackRef(member);
            ActorPacks.Put(outF, ak, ad, game);
        }
        else if (c.GetValueOrDefault("ModelInfoRef") is string r && r.Contains(Tag, StringComparison.Ordinal))
        {
            if (gameComps?.GetValueOrDefault("ModelInfoRef") is string gr) c["ModelInfoRef"] = gr; else c.Remove("ModelInfoRef");
            // the game's bytes when the ActorParam is the game's again (re-encoding would differ by layout only)
            var mine = new Dictionary<string, byte[]>(StringComparer.Ordinal); ActorPacks.Put(mine, ak, ad, game);
            var theirs = new Dictionary<string, byte[]>(StringComparer.Ordinal); if (gameDoc != null) ActorPacks.Put(theirs, ak, gameDoc, game);
            if (gameDoc != null && game.TryGetValue(ak, out var gb) && mine[ak].AsSpan().SequenceEqual(theirs[ak])) outF[ak] = gb; else outF[ak] = mine[ak];
        }
        bool isGame = outF.Count == game.Count && outF.All(kv => game.TryGetValue(kv.Key, out var g) && g.AsSpan().SequenceEqual(kv.Value));
        return (ActorPacks.WriteSarc(modPack, outF), isGame);
    }

    /// The pieces the adult player carries on the back, which an import's build is sized for (EquipmentFit.SizeFor). The Hylian
    /// Shield is young Link's too: the game has one model of it.
    public static readonly string[] Carried = ["Weapon_Sword_Master", "Weapon_Sword_Biggoron", "Weapon_Sword_Giant", "Weapon_Sword_BrokenGiant", "Weapon_Shield_Hylian", "Weapon_Shield_Mirror"];

    /// The same for young Link. Without the Hylian Shield: it keeps one size for both Links, as the game means it.
    public static readonly string[] CarriedYoung = ["Weapon_Sword_Kokiri", "Weapon_Shield_Deku"];

    public static string[] CarriedBy(string player) => player == "Player_Child" ? CarriedYoung : Carried;

    /// The files that draw the wearer's pieces (<see cref="CarriedBy"/>) at <paramref name="sizes"/> on the import whose model is <paramref name="wearerModel"/>
    /// (romfs path -> plain): the copies and packs <see cref="Write"/> makes, for a build that writes them with its own. A piece
    /// of another model in the mod (an item swap) stays as it is; one at 100 % gets an earlier size's pack change taken back out.
    /// Where a piece is stowed (SheathTransOffset, which an item swap writes too) goes with its size, so sword, sheath and shield
    /// keep their places to each other on the back. The item's own values, hit shapes and reach stay the game's.
    internal static Dictionary<string, byte[]> Files(string wearerModel, IReadOnlyDictionary<string, float> sizes, Func<string, byte[]?> read, Func<string, byte[]?> game, ICollection<string> notes, out Dictionary<string, float> drawn)
    {
        var res = new Dictionary<string, byte[]>(StringComparer.Ordinal); drawn = new(StringComparer.Ordinal);
        var parts = Path.GetFileName(wearerModel).Split('.');
        foreach (var piece in CarriedBy(parts[0]))
        {
            if (game(ResourcePaths.ActorPack(piece)) is not { } own) continue;
            float s = Clamp(sizes.GetValueOrDefault(piece, 1f)); string[] actors = [piece];
            if (ActorPacks.Read(piece, ResourcePaths.ActorPack(piece), own)?.Facts.GetValueOrDefault("WeaponParam.SheathName") is { Length: > 0 } sn) actors = [piece, Path.GetFileName(ActorPacks.Normalize(sn)).Split('.')[0]];
            var made = new Dictionary<string, byte[]>(StringComparer.Ordinal); string? not = null;
            foreach (var actor in actors)
            {
                string packPath = ResourcePaths.ActorPack(actor);
                if (game(packPath) is not { } gamePack || GameModelOf(game, actor) is not { } gm || game(gm) is not { } model) { if (actor == piece) not = "isn't in the game dump"; continue; }
                var pack = read(packPath) ?? gamePack; string? at = Pointed(pack, actor); bool ours = at?.Contains(Tag, StringComparison.Ordinal) == true;
                if (!ours && at != null && ResourcePaths.Model(at.Split('.')[0], at.Split('.')[^1]) != gm) { not = "draws another item's model in this mod"; break; }
                if (IsOne(s)) { if (ours) made[packPath] = Repoint(actor, Stowed(pack, gamePack, actor, 1), gamePack, null).Plain; continue; }
                var name = CopyName(parts[0], parts.Length > 2 ? parts[1] : parts[0], actor);
                if (ScaledCopy(model, KindOf(actor) ?? Kind.Sword, s, $"{name.Project}.{name.Fmdb}", name.Fmdb, notes) is not { } copy) { not = "couldn't be sized"; break; }
                made[name.Path] = copy; made[packPath] = Repoint(actor, Stowed(pack, gamePack, actor, s), gamePack, (name.Project, name.Fmdb)).Plain;
            }
            if (not != null) { if (!IsOne(s)) notes.Add($"equipment size: {piece} {not}; left as it is"); continue; }
            foreach (var (p, b) in made) res[p] = b;
            if (!IsOne(s)) drawn[piece] = s;
        }
        return res;
    }

    /// The pack with its stowed place at <paramref name="s"/> times the game's own (1: the game's document again).
    static byte[] Stowed(byte[] pack, byte[] gamePack, string actor, float s)
    {
        const string Key = "SheathTransOffset";
        var files = GameSarc.Read(pack); var game = GameSarc.Read(gamePack);
        if (ActorPacks.Merged(game, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) return pack;
        if (comps.Values.OfType<string>().FirstOrDefault(c => c.Contains("/WeaponParam/", StringComparison.Ordinal) || c.Contains("/ShieldParam/", StringComparison.Ordinal)) is not { } r || !game.TryGetValue(ResourcePaths.Member(r), out var doc)) return pack;
        if (Byml.Vec3(ItemModelSwap.PlainMerged(game, ResourcePaths.Member(r))?.GetValueOrDefault(Key)) is not { } at) return pack;
        files[ResourcePaths.Member(r)] = IsOne(s) ? doc : ItemModelSwap.SetOffsets(doc, [new(Key, [.. at.Select(x => x * s)])], out _);
        return ActorPacks.WriteSarc(pack, files);
    }

    /// What a size write did.
    public sealed class Result
    {
        public List<ModWrite> Written { get; } = [];
        public List<string> Removed { get; } = [];
        /// The removals as writes (each with its backup), for an Undo.
        public List<ModWrite> RemovedWrites { get; } = [];
        /// The pieces asked for that couldn't be sized (left as they were).
        public HashSet<string> Failed { get; } = new(StringComparer.Ordinal);
        public List<string> Unchanged { get; } = [];
        public List<string> Notes { get; } = [];
        public List<string> Warnings { get; } = [];
    }

    /// Writes the sizes of the swap <paramref name="swapFmdb"/> (model project <paramref name="project"/>) into the mod:
    /// per piece not at 100 % its scaled copy and its pack; per piece at 100 % (or no longer listed in
    /// <paramref name="sizes"/> but having a copy of this swap in the mod) its copy and pack change taken back out.
    /// <paramref name="sizes"/>: actor -> size. <paramref name="had"/>: the sizes and mode the mod kept before this
    /// write (a fallback copy written over a game model path is taken back out by them).
    public static Result Write(Studio studio, ModTarget target, string project, string swapFmdb, IReadOnlyDictionary<string, float> sizes, Mode mode = Mode.Repoint,
                               (IReadOnlyDictionary<string, float> Sizes, Mode Mode)? had = null)
    {
        var res = new Result();
        Func<string, byte[]?> game = p => ModdedRomfs.ReadGame(studio, p)?.Plain;
        // every actor this swap has (or had) a copy of: the ones given, the ones kept before, and the ones the mod's
        // packs point at a copy of
        var actors = new SortedSet<string>(StringComparer.Ordinal);
        var hadReplaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in sizes.Keys) foreach (var x in ActorsFor(studio, a, target.Root)) actors.Add(x);
        if (had is { } h)
            foreach (var (a, s) in h.Sizes)
                foreach (var x in ActorsFor(studio, a, target.Root)) { actors.Add(x); if (h.Mode == Mode.Replace && !IsOne(s)) hadReplaced.Add(x); }
        foreach (var a in CopiesInMod(studio, target.Root, project, swapFmdb)) actors.Add(a);
        var sizeOf = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var (a, s) in sizes) foreach (var x in ActorsFor(studio, a, target.Root)) sizeOf[x] = Clamp(s);
        foreach (var actor in actors)
        {
            float s = sizeOf.GetValueOrDefault(actor, 1f);
            if (KindOf(actor) is not { } kind) { res.Warnings.Add($"size: {actor} isn't a piece the size knows; left as it is"); continue; }
            string packPath = ResourcePaths.ActorPack(actor);
            if (game(packPath) is not { } gamePack || GameModelOf(game, actor) is not { } gameModel) { res.Warnings.Add($"size: {actor} isn't in the game dump; left as it is"); continue; }
            var name = CopyName(project, swapFmdb, actor);
            var modPack = ModdedRomfs.Override(target.Root, packPath) != null ? ModdedRomfs.Read(studio, packPath, target.Root)!.Plain : null;
            // a gear fit's copy (ClipShrink) already repoints this piece: the size doesn't write over it
            if (modPack != null && Pointed(modPack, actor) is { } pointed && pointed.Contains(ClipShrink.Tag, StringComparison.Ordinal))
            { res.Warnings.Add($"size: {actor} already wears the gear fit's copy ({pointed}); its size is left as it is"); continue; }
            bool one = IsOne(s);
            // a fallback copy this size wrote over the game's model before: out, unless it is written again below
            if (hadReplaced.Contains(actor) && (one || mode != Mode.Replace)) Out(studio, target, gameModel, res);
            if (one || mode == Mode.Replace)
            {
                Out(studio, target, name.Path, res);
                if (modPack != null) { var (pk, isGame) = Repoint(actor, modPack, gamePack, null); PutPack(studio, target, packPath, pk, isGame, res); }
                if (one) continue;
                // the fallback: the copy over the game's model path, no pack change
                var bytes = ScaledCopy(game(gameModel)!, kind, s, null, null, res.Notes);
                if (bytes == null) { res.Warnings.Add($"size: {actor} couldn't be sized; left as it is"); res.Failed.Add(actor); continue; }
                Put(studio, target, gameModel, bytes, res);
                res.Notes.Add($"size: {actor} {Percent(s)} (over the game's model {gameModel}: the pickups and the inventory show it too)");
                continue;
            }
            // a mask the mod has placed on the model's own head (MaskSeat) keeps that place at another size
            var from = kind == Kind.Mask && ModdedRomfs.Override(target.Root, gameModel) != null ? ModdedRomfs.Read(studio, gameModel, target.Root)!.Plain : game(gameModel)!;
            var copy = ScaledCopy(from, kind, s, $"{name.Project}.{name.Fmdb}", name.Fmdb, res.Notes);
            if (copy == null) { res.Warnings.Add($"size: {actor} couldn't be sized; left as it is"); res.Failed.Add(actor); continue; }
            Put(studio, target, name.Path, copy, res);
            var (pack, _) = Repoint(actor, modPack ?? gamePack, gamePack, (name.Project, name.Fmdb));
            PutPack(studio, target, packPath, pack, false, res);
            res.Notes.Add($"size: {actor} {Percent(s)} ({name.Path}, named by {InfoMember(name.Fmdb)} in {packPath} only)");
        }
        return res;
    }

    /// The model an actor's pack (plain) names through its ActorParam's ModelInfoRef: "project.fmdb", or null.
    static string? Pointed(byte[] pack, string actor)
    {
        try
        {
            var files = GameSarc.Read(pack);
            var comps = ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") as Dictionary<string, object?>;
            return comps?.GetValueOrDefault("ModelInfoRef") is string mr && ActorPacks.Merged(files, ResourcePaths.Member(mr)) is { } mi ? $"{mi.GetValueOrDefault("ModelProjectName")}.{mi.GetValueOrDefault("FmdbName")}" : null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    /// The actors whose packs in the mod point at a size copy of this swap.
    static IEnumerable<string> CopiesInMod(Studio studio, string modRoot, string project, string swapFmdb) =>
        PiecesInMod(studio, modRoot).Where(x => x.Model.StartsWith($"{project}.{swapFmdb}{Tag}_", StringComparison.Ordinal)).Select(x => x.Actor);

    /// The worn pieces whose pack the mod has, and the model ("project.fmdb") each pack names.
    static IEnumerable<(string Actor, string Model)> PiecesInMod(Studio studio, string modRoot)
    {
        foreach (var actor in Worn.Select(w => w.Actor).Concat(ModPackActors(modRoot)).Distinct(StringComparer.Ordinal))
        {
            if (KindOf(actor) == null || ModdedRomfs.Override(modRoot, ResourcePaths.ActorPack(actor)) == null) continue;
            if (ModdedRomfs.Read(studio, ResourcePaths.ActorPack(actor), modRoot)?.Plain is { } p && Pointed(p, actor) is { } m) yield return (actor, m);
        }
    }

    /// The model project of the size copies the mod's packs point at for the swap <paramref name="swapFmdb"/>, or null.
    public static string? ProjectOfCopies(Studio studio, string modRoot, string swapFmdb)
    {
        string copy = $".{swapFmdb}{Tag}_";
        return PiecesInMod(studio, modRoot).Select(x => x.Model).FirstOrDefault(m => m.IndexOf(copy, StringComparison.Ordinal) > 0) is { } found ? found[..found.IndexOf(copy, StringComparison.Ordinal)] : null;
    }

    static IEnumerable<string> ModPackActors(string modRoot)
    {
        string dir = Path.Combine(modRoot, "romfs", "Pack", "Actor");
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*.pack.zs")) yield return Path.GetFileName(f)[..^".pack.zs".Length];
    }

    static void Put(Studio studio, ModTarget target, string path, byte[] plain, Result res)
    {
        if (ModdedRomfs.Override(target.Root, path) != null && ModdedRomfs.Read(studio, path, target.Root)!.Plain.AsSpan().SequenceEqual(plain)) { res.Unchanged.Add(path); return; }
        res.Written.Add(ModWrites.Write(studio, target, path, plain));
    }

    static void PutPack(Studio studio, ModTarget target, string path, byte[] plain, bool isGame, Result res)
    {
        if (isGame) { Out(studio, target, path, res); return; }
        Put(studio, target, path, plain, res);
    }

    static void Out(Studio studio, ModTarget target, string path, Result res)
    {
        if (ModdedRomfs.Override(target.Root, path) == null) return;
        if (ModWrites.Remove(target, path) is { } w) { res.Removed.Add(path); res.RemovedWrites.Add(w); }
    }

    // ------------------------------------------------------------------ the clip check at a size

    /// The clip check of one swapped body against the gauntlets and boots at any size: the body, its poses and the
    /// game's pieces are made once (a few seconds), then each size is one check of one piece.
    public sealed class Checker
    {
        public required PreviewModel Body { get; init; }
        public required List<CheckPose> Poses { get; init; }
        /// The worn pieces as the clip check sees them, each with the game's own model (never a size copy).
        public required Dictionary<string, (WornPiece Piece, Kind Kind)> Pieces { get; init; }
        public List<string> Notes { get; } = [];

        /// <paramref name="read"/>: a romfs file (plain) as the mod has it; <paramref name="game"/>: the game's.
        public static Checker Make(PreviewModel body, string player, Func<string, byte[]?> read, Func<string, byte[]?> game)
        {
            var docs = new PackActorDocs(read);
            var set = ClipPieces.For(docs, player, body, read, game, items: false);
            var poses = ClipPoses.Make(body, player, game, set.Helper);
            var pieces = new Dictionary<string, (WornPiece, Kind)>(StringComparer.Ordinal);
            foreach (var (actor, words) in Worn)
            {
                if (set.Pieces.FirstOrDefault(p => p.Name == words) is not { } wp || GameModelOf(game, actor) is not { } gm || game(gm) is not { } gb) continue;
                var own = PreviewModelLoader.Load(gb, Path.GetFileName(gm));
                pieces[actor] = (new WornPiece { Name = wp.Name, Kind = wp.Kind, Model = own, Hidden = wp.Hidden, BodyHidden = wp.BodyHidden, BoundByBoneName = true, HideGroup = wp.HideGroup }, KindOf(actor)!.Value);
            }
            var c = new Checker { Body = body, Poses = poses, Pieces = pieces };
            c.Notes.AddRange(set.Notes);
            return c;
        }

        /// The deepest a body part the size can take out goes through <paramref name="actor"/> at size
        /// <paramref name="s"/> (mm; 0 when nothing is through), and which part and pose. The hand under the gauntlets'
        /// own gloved hand and the foot in the boot are left out: past the wrist and ankle the piece keeps its size.
        public (float Mm, string Part, string Pose) Measure(string actor, float s, CancellationToken cancel = default)
        {
            var r = Read(actor, s, cancel);
            return (r.Mm, r.Part, r.Pose);
        }

        /// <see cref="Measure"/> with how many of the body's points are through.
        (float Mm, string Part, string Pose, int Points) Read(string actor, float s, CancellationToken cancel)
        {
            if (!Pieces.TryGetValue(actor, out var pk)) return (0, "", "", 0);
            var piece = new WornPiece { Name = pk.Piece.Name, Kind = pk.Piece.Kind, Model = Scaled(pk.Piece.Model, pk.Kind, s), Hidden = pk.Piece.Hidden, BodyHidden = pk.Piece.BodyHidden, BoundByBoneName = true, HideGroup = pk.Piece.HideGroup };
            var rep = ClipCheck.Run(Body, [piece], Poses, cancel);
            var clips = rep.Clips.Where(Counts).OrderByDescending(c => c.MaxMm).ToList();
            return clips.Count == 0 ? (0, "", "", 0) : (clips[0].MaxMm, clips[0].Part, clips[0].WorstPose, clips.Sum(c => c.Vertices));
        }

        /// A clip the size can change: not the hand or the foot.
        public static bool Counts(Clip c) => c.MaxMm > ClipCheck.ThroughM * 1000 && !c.Part.EndsWith("hand", StringComparison.Ordinal) && !c.Part.EndsWith("foot", StringComparison.Ordinal);

        /// "Fit to this character": the smallest size from 100 % up (a whole percent, at most 200 %) with nothing through,
        /// and what is left there. Parts that stand out past any size (Ruto's fins) can't be cleared: then the size
        /// <see cref="Search"/> settles on, with what is still through.
        public (float Size, float LeftMm, string Part) Fit(string actor, CancellationToken cancel = default)
        {
            var seen = new Dictionary<int, (float Mm, string Part, string Pose, int Points)>();
            (float Mm, string Part, string Pose, int Points) At(int pc) => seen.TryGetValue(pc, out var r) ? r : seen[pc] = Read(actor, pc / 100f, cancel);
            int size = Search(pc => (At(pc).Mm, At(pc).Points));
            return (size / 100f, At(size).Mm, At(size).Part);
        }

        /// The whole percent Fit picks from what is through at each size. A bigger piece isn't always cleaner (a boot's
        /// rim meets the leg again), so every tenth percent is looked at, going up: at the first with nothing through,
        /// the smallest clean size between it and the one before. With none clean: the size that clears the most points
        /// for what it adds (the share still through plus the growth, smallest), so a piece is never blown up to the
        /// cap for a part it can't cover.
        internal static int Search(Func<int, (float Mm, int Points)> at)
        {
            int first = at(100).Points, best = 100;
            float bestCost = float.MaxValue;
            for (int pc = 100; pc <= (int)(Max * 100); pc += 10)
            {
                var r = at(pc);
                if (r.Mm <= 0)
                {
                    if (pc == 100) return 100;
                    int lo = pc - 10, hi = pc;
                    while (hi - lo > 1) { int mid = (lo + hi) / 2; if (at(mid).Mm > 0) lo = mid; else hi = mid; }
                    return hi;
                }
                float cost = r.Points / (float)Math.Max(1, first) + (pc - 100) / 100f;
                if (cost < bestCost - 1e-4f) { bestCost = cost; best = pc; }
            }
            return best;
        }
    }
    /// "Left forearm through the Golden Gauntlets: 39 mm → 0 mm at 118 %".
    public static string ClipLine(string words, (float Mm, string Part, string Pose) at100, (float Mm, string Part, string Pose) now, float s)
    {
        string part = (at100.Mm > 0 ? at100.Part : now.Part) is { Length: > 0 } p ? p : "Nothing";
        if (at100.Mm <= 0 && now.Mm <= 0) return $"Nothing goes through the {words} at {Percent(s)}" + (IsOne(s) ? "" : " (nor at 100 %)");
        return $"{part} through the {words}: {at100.Mm:0} mm → {now.Mm:0} mm at {Percent(s)}";
    }
}
