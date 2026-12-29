using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Swap;

/// Auto-fit of the equipment on a swapped player: where the attach bones (<see cref="EquipmentOffsets"/>) have to move
/// so the sword, shield and sheath don't sink into a character built wider or bigger than Link.
///
/// The swap gives the attach bones Link's own placement under the new model's bones (Pod_A under Spine_2, Weapon_L
/// under Wrist_L), so on a wide, hunched character (Dampé) the shield and sheath end up inside his back and the sword
/// grip sits in his wrist. The fit poses the new model in Link's clips the way the game plays them
/// (<see cref="ClipBinding.Engine"/>: the clip's rotations on the same-named bones, the model's own bone lengths),
/// hangs the equipment on it with the game's own offsets (WeaponParam/ShieldParam/SheathParam, PlayerEquipScale),
/// and measures how deep each piece's mesh goes into the body: a point is inside when nearly every direction from it
/// runs into the body (the posed skin in 1.5 cm voxels; a strap, a cap's tail or a coat's open hem doesn't enclose
/// anything), or just under the surface by the surface's own normal; its depth is the distance to the surface.
/// Every depth is held against Link's own with the same piece in the same pose (his sword hilt touches his cap too).
/// Then, per attach point:
///  * back (Pod_A: sheath, sword and shield stowed) and hip (Pod_B: the pouch accessory): the shortest move straight
///    back (raised up to 9 cm when that clears a coat flaring out lower down) that takes every piece out of the body
///    in the rest pose and the key poses (idle, run, sword drawn, shield up, slingshot) to within 1.5 cm of Link's
///    own depth; on an import the back's pieces first go to Link's height against the shoulders (<see cref="AtShoulders"/>),
///    are sized to the body (<see cref="SizeFor"/>) and turned to the slope of a back they would hang off (<see cref="BackTilts"/>);
///  * hands (Weapon_L sword, Weapon_R shield and slingshot): on a hand much bigger than Link's (fingers spread over
///    1.25 times his) the grip keeps its place against the model's own fingers (their middle in the posed wrist's
///    frame in a pose holding it, against Link's); then out of the body by the deepest point (hand
///    and fingers left out: they wrap the grip) at most 3 cm, and a held shield out from a thicker forearm until the
///    forearm is behind its face as on Link (at most 8 cm).
///  * face (Head_2, Young Link's masks, 1.5.4): the eye holes over the model's eyes (Eyeball_L/R, the eye line
///    levelled), then the tilt (−30…+30°) and least push straight forward that takes the Keaton Mask and the first
///    amiibo mask out of the head to within 0.5 cm of Link's own depth, the tilt that lets them sit closest winning.
/// Moves under 1 cm are left out, so a body shaped like Link's keeps Link's placement exactly. Arms and hair are
/// left out of the body for the back, hip and face (a swinging arm or a ponytail isn't a reason to move the sheath).
/// Only the face point is turned (<see cref="Result.Turns"/>), and an import's back: the other attach bones keep Link's turn
/// (Link's clips turn those bones themselves, see EquipmentOffsets.TurnHeld; an import's clips are baked onto its own
/// skeleton, which carries a turn of the back at rest into every frame, see CutsceneRetarget).
///
/// Order (FIT-C2): the fit measures the model as the swap makes it, before the player fit (<see cref="PlayerFit"/>)
/// pushes the seat out (6-8 mm) and re-weights legwear. That is under the 1 cm dead zone, so it doesn't change a move;
/// a bigger PlayerFit change to the hips would have to move the fit after it. That order is held in one place,
/// <see cref="PlayerFinish"/> (step 1, before the body fit), for the import too (IMP-ATTACH).
///
/// Threads (FIT-P1): every parallel loop runs inside <see cref="Throttle.Cpu"/> (2 on a 2-core or low-RAM PC) and
/// stops at the caller's cancel.
public static class EquipmentFit
{
    /// Where an attach point sits on the body. Face: Head_2, the bone a mask's mesh follows (1.5.4).
    public enum Place { Back, Hip, Hand, Face }

    /// One piece of equipment as the game hangs it: its model on <paramref name="Bone"/>, placed by
    /// <paramref name="Offset"/> (row vectors: item vertex * Offset * bone world).
    public sealed record Item(string Key, string Words, string Bone, Matrix4x4 Offset, PreviewModel Model, Place Place)
    {
        /// The game actor the piece is (Weapon_Shield_Hylian...); null for the pouch ball.
        public string? Actor { get; init; }
        /// The mod draws the piece at another size (<see cref="GearSize"/>).
        public bool Sized { get; init; }
    }

    /// A pose the fit checks: a frame of one of Link's clips (none: the rest pose) and the pieces shown in it.
    public sealed record FitPose(string Name, SkeletalClip? Clip, float Frame, IReadOnlyList<string> Items);

    /// What the fit hangs and the poses it checks, for one player, plus Link's own model (the baseline).
    public sealed class Gear
    {
        public required string Player { get; init; }
        public required PreviewModel Link { get; init; }
        public List<Item> Items { get; } = [];
        public List<FitPose> Poses { get; } = [];
        public List<string> Notes { get; } = [];

        /// The same with the sized pieces as the game has them (null: none is sized): what Link himself is measured with.
        internal Gear? Own { get; private set; }

        internal Gear With(Gear game)
        {
            var g = new Gear { Player = Player, Link = Link };
            g.Items.AddRange(Items.Select(i => i.Sized ? game.Items.FirstOrDefault(o => o.Key == i.Key) ?? i : i)); g.Poses.AddRange(Poses);
            Own = g; return this;
        }
    }

    /// How deep one piece goes into the body in one pose (cm; 0 = outside), and on Link himself.
    public sealed record Depth(string Bone, string Item, string Pose, float Cm, float LinkCm);

    public sealed class Result
    {
        /// The attach bone moves (model space, metres), only the ones worth making.
        public Dictionary<string, Vector3> Offsets { get; } = new(StringComparer.Ordinal);
        /// The attach bone turns (degrees, <see cref="EquipmentOffsets.Point.Turn"/>): only the face point (masks).
        public Dictionary<string, Vector3> Turns { get; } = new(StringComparer.Ordinal);
        /// Every attach point the fit looked at (moved or left where it was): a swap keeps these as auto-fitted.
        public HashSet<string> Looked { get; } = new(StringComparer.Ordinal);
        public List<Depth> Before { get; } = [];
        public List<Depth> After { get; } = [];
        public List<string> Notes { get; } = [];
        /// The deepest a piece still goes in past Link's own depth (cm), after the fit.
        public float WorstAfterCm => After.Count == 0 ? 0 : After.Max(d => d.Cm - d.LinkCm);
        public float WorstBeforeCm => Before.Count == 0 ? 0 : Before.Max(d => d.Cm - d.LinkCm);
    }

    /// Below this a move isn't made (m): a body shaped like Link's keeps his placement.
    public const float DeadZone = 0.01f;
    /// A piece may go this much deeper than on Link (m).
    public const float Tolerance = 0.015f;
    /// Hand items move at most this far out of the body after the palm fit (m).
    const float HandPushCap = 0.03f;
    /// Back and hip moves are capped here (m): further means something is wrong with the model.
    const float Cap = 0.25f;
    /// An import's back pieces further off Link's height against the shoulders than this hang from a misplaced joint (m).
    const float SeatOff = 0.04f;
    /// An import's back and hip pieces come in to a slim body at most this far (m).
    const float InCap = 0.12f;
    /// The turns an import's back pieces try to lie along the back (degrees about the model's X), none first; a degree costs as
    /// much as hanging this much further off (m), so a back nearly like Link's keeps his turn.
    static readonly float[] BackTilts = [0, -4, 4, -8, 8, -12, 12];
    const float BackTiltCost = 0.001f;
    /// The smallest and largest size a body gives the pieces. No larger: a blade then stays inside the game's own hit shape
    /// (the Master Sword's 1.65 m, its blade 1.09), so what is seen never passes what hits.
    public const float Smallest = 0.7f, Largest = 1.25f;
    /// A body this near Link's build keeps the pieces' own size.
    const float SizeDeadZone = 0.08f;

    /// The size an import's build gives the pieces it carries: its shoulders' width and its back's length (shoulders to hips)
    /// against Link's, both counted alike (a shield as wide as the shoulders and as long as the back asks for one even size).
    /// 1 near Link's build, or when the joints aren't there.
    public static float SizeFor(PreviewModel model, PreviewModel link)
    {
        static (float Wide, float Long)? Back(PreviewModel m)
        {
            Vector3? At(string b) => m.Bone(b) is >= 0 and var i ? m.Bones[i].BindWorld.Translation : null;
            return At("Arm_1_L") is { } l && At("Arm_1_R") is { } r && At("Leg_1_L") is { } hl && At("Leg_1_R") is { } hr && Vector3.Distance(l, r) > 0.02f && (l.Y + r.Y - hl.Y - hr.Y) / 2 is > 0.02f and var len ? (Vector3.Distance(l, r), len) : null;
        }
        if (Back(model) is not { } mine || Back(link) is not { } his) return 1;
        float s = MathF.Sqrt(mine.Wide / his.Wide * (mine.Long / his.Long));
        return !float.IsFinite(s) || MathF.Abs(s - 1) < SizeDeadZone ? 1 : GearSize.Clamp(Math.Clamp(s, Smallest, Largest));
    }

    // ================================================================== the game's equipment and Link's clips

    /// The equipment and poses for <paramref name="player"/> (Player_Child / Player_Adult). <paramref name="current"/>
    /// reads a romfs file as the mod has it (else the game's; an item swap in the same mod is seen),
    /// <paramref name="game"/> the game's own. Null when the game files aren't there.
    /// <param name="poses">false: the equipment only (no clip archives are read; <see cref="Gear.Poses"/> stays empty)</param>
    public static Gear? Load(string player, Func<string, byte[]?> current, Func<string, byte[]?> game, bool poses = true)
    {
        bool adult = player == "Player_Adult";
        if (game(ResourcePaths.Model(player, player)) is not { } linkBytes) return null;
        var gear = new Gear { Player = player, Link = PreviewModelLoader.Load(linkBytes, player) };

        ActorInfo? Actor(string name, bool own = false)
        {
            string p = ResourcePaths.ActorPack(name);
            try { return (own ? game(p) : current(p)) is { } b ? ActorPacks.Read(name, p, b) : null; }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { return null; }
        }
        PreviewModel? Model(ActorInfo? a)
        {
            if (a?.FmdbName is not { Length: > 0 } f || a.ModelProjectName is not { Length: > 0 } mp) return null;
            try { return current(ResourcePaths.Model(mp, f)) is { } b ? PreviewModelLoader.Load(b, f) : null; }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { return null; }
        }

        var user = Actor(player, own: true);
        if (user == null) return null;
        string swordName = adult ? "Weapon_Sword_Master" : "Weapon_Sword_Kokiri";
        string shieldName = adult ? "Weapon_Shield_Hylian" : "Weapon_Shield_Deku";
        string heldName = adult ? "Weapon_Range_Bow" : "Weapon_Range_SlingShot";
        var sword = Actor(swordName); var shield = Actor(shieldName); var held = Actor(heldName);
        // the other shield this age can carry (stowed only; the fit doesn't check it, HairOverEquipment sizes its hair collider)
        var other = Actor(adult ? "Weapon_Shield_Mirror" : "Weapon_Shield_Hylian");
        var actors = new Dictionary<string, ActorInfo>(StringComparer.Ordinal) { [player] = user };
        foreach (var a in new[] { sword, shield, held, other }) if (a != null) actors[a.Name] = a;
        ActorInfo? sheath = null;
        if (sword?.Facts.GetValueOrDefault("WeaponParam.SheathName") is { Length: > 0 } sn && Actor(Path.GetFileName(ActorPacks.Normalize(sn)).Split('.')[0]) is { } sh)
            actors[sh.Name] = sheath = sh;
        var binds = ActorPacks.DeriveBindings(actors, p => p).Where(b => b.User == player && b.Method == BindMethod.Bone && !string.IsNullOrEmpty(b.TargetBone)).ToList();

        static bool Sized(ActorInfo a) => a.FmdbName?.Contains(GearSize.Tag, StringComparison.Ordinal) == true;
        void Add(string key, string words, ActorInfo? a, BindState state, ActorInfo? modelOf = null, EquipmentBinding? placeBy = null)
        {
            if (a == null) { gear.Notes.Add($"equipment fit: no {words} in the game files"); return; }
            var b = placeBy ?? binds.FirstOrDefault(x => x.EquipmentActor == a.Name && x.State == state);
            var m = Model(modelOf ?? a);
            if (b == null || m == null) { gear.Notes.Add($"equipment fit: {words} has no model or {state} placement"); return; }
            gear.Items.Add(new Item(key, words, b.TargetBone!, b.Offset, m, Of(b.TargetBone!)) { Actor = a.Name, Sized = Sized(modelOf ?? a) });
        }
        var swordSheathed = sword == null ? null : binds.FirstOrDefault(x => x.EquipmentActor == sword.Name && x.State == BindState.Sheathed);
        string sw = adult ? "Master Sword" : "Kokiri Sword", shd = adult ? "Hylian Shield" : "Deku Shield", hw = adult ? "bow" : "slingshot";
        Add("sword_back", $"{sw} (stowed)", sword, BindState.Sheathed);
        // the sheath hangs on its own bind bone with the sword's stowed offset (the sword sits inside it)
        if (sheath != null && swordSheathed != null)
        {
            var sb = binds.FirstOrDefault(x => x.EquipmentActor == sheath.Name);
            if (sb != null && Model(sheath) is { } sm)
                gear.Items.Add(new Item("sheath", "sheath", sb.TargetBone!, swordSheathed.Offset, sm, Of(sb.TargetBone!)) { Actor = sheath.Name, Sized = Sized(sheath) });
        }
        Add("shield_back", $"{shd} (stowed)", shield, BindState.Sheathed);
        Add("sword_hand", $"{sw} (drawn)", sword, BindState.Drawn);
        Add("shield_hand", $"{shd} (held up)", shield, BindState.Drawn);
        Add("held_hand", $"{hw} (drawn)", held, BindState.Drawn);
        // in no pose: only for the hair over the equipment (HairOverEquipment), so a missing one isn't a note
        if (other != null && binds.FirstOrDefault(x => x.EquipmentActor == other.Name && x.State == BindState.Sheathed) is { } ob && Model(other) is { } om)
            gear.Items.Add(new Item("shield_back_other", adult ? "Mirror Shield (stowed)" : "Hylian Shield (stowed)", ob.TargetBone!, ob.Offset, om, Of(ob.TargetBone!)) { Actor = other.Name, Sized = Sized(other) });
        // the pouch accessory on the hip (its model is picked by the game's code: a small ball where it hangs)
        if (binds.FirstOrDefault(x => x.EquipmentActor == "Accessory1") is { } acc)
            gear.Items.Add(new Item("pouch", "pouch (hip accessory)", acc.TargetBone!, acc.Offset, Ball(0.035f), Of(acc.TargetBone!)));
        // masks (Young Link only): each of a mask's bones takes the player's bone of that name, its mesh is on its
        // Head_2 (SameBoneModelBindParam), so it hangs on the player's Head_2 by that bone's inverse bind
        var masks = new List<string>();
        if (!adult)
            foreach (var (name, words) in MaskItems)
            {
                if (Model(Actor(name)) is not { } mm) { gear.Notes.Add($"equipment fit: no {words} in the game files"); continue; }
                int hb = mm.Bone(FaceBone) is int h and >= 0 ? h : mm.Bone("Head");
                if (hb < 0) { gear.Notes.Add($"equipment fit: {words} has no {FaceBone} bone"); continue; }
                string key = "mask_" + name[(name.LastIndexOf('_') + 1)..].ToLowerInvariant();
                gear.Items.Add(new Item(key, words, FaceBone, mm.Bones[hb].InverseBind, mm, Place.Face) { Actor = name });
                masks.Add(key);
            }

        if (!poses) return gear;
        // the masks in the rest pose (the head carries them rigidly: a clip doesn't change how they sit on the face)
        if (masks.Count > 0) gear.Poses.Add(new FitPose("mask", null, 0, masks));
        // poses: Link's clips, first archive that has each
        var archives = new List<AnimationArchive>();
        foreach (var s in new[] { "04", "01", "03", "02" })
            if (game($"Model/{player}_{s}_Animation.anim.bfres.zs") is { } ab) archives.Add(Archive(player + s, ab));
        SkeletalClip? Clip(params string[] names)
        {
            foreach (var n in names) foreach (var a in archives) if (a.FindSkeletal(n) is { } c) return c;
            return null;
        }
        string[] back = ["sword_back", "sheath", "shield_back", "pouch"];
        gear.Poses.Add(new FitPose("rest", null, 0, back));
        void Pose(string name, string[] items, float[] frames, params string[] clips)
        {
            if (Clip(clips) is not { } c) { gear.Notes.Add($"equipment fit: Link has no {string.Join("/", clips)} clip; {name} not checked"); return; }
            foreach (var f in frames) gear.Poses.Add(new FitPose(frames.Length > 1 ? $"{name} {f:0}" : name, c, Math.Min(f, c.FrameCount - 1), items));
        }
        Pose("idle", back, [0, 60], "Wait");
        Pose("run", back, [0, 6, 13, 19], "Move_Run");
        Pose("sword drawn", ["sheath", "shield_back", "sword_hand", "pouch"], [0, 30], "Wait_Sword");
        Pose("shield up", ["sheath", "sword_hand", "shield_hand", "pouch"], [0], "Pose_Sword_ShieldGuard");
        Pose(hw, ["sword_back", "sheath", "shield_back", "held_hand", "pouch"], [0], adult ? ["Wait_Bow", "Pose_Bow", "Wait_Sling"] : ["Wait_Sling", "Pose_Sling"]);
        return gear.Items.Any(i => i.Sized) && Load(player, game, game, poses: false) is { } his ? gear.With(his) : gear;
    }

    static Place Of(string bone) => bone.StartsWith("Weapon_", StringComparison.Ordinal) ? Place.Hand : bone == "Pod_B" ? Place.Hip : bone == FaceBone ? Place.Face : Place.Back;

    /// The face point: Link's Head_2 (at his Head, turned like it), the bone a mask's mesh follows. A swap adds it to
    /// a character without one, unskinned, so it can be moved and turned.
    public const string FaceBone = "Head_2";

    /// The masks the face fit hangs: the Keaton Mask (a face mask the shape most masks have) and the first amiibo
    /// mask (the one seen on the side of Dampé's face).
    static readonly (string Actor, string Words)[] MaskItems = [("Armor_Child_Mask_Keaton", "Keaton Mask"), ("Armor_Child_Mask_Amiibo0", "amiibo Mask 1")];

    /// Link's parsed clip archive, from the app's one cache of parsed archives.
    static AnimationArchive Archive(string key, byte[] bytes) => ParsedArchives.Get(bytes);

    /// The archives kept now (tests).
    internal static int ArchivesCached => ParsedArchives.Count;

    /// The model has vertices skinned to <paramref name="bone"/>: moving it would move the mesh, so a fit leaves it.
    public static bool Skinned(PreviewModel m, string bone)
    {
        int b = m.Bone(bone);
        return b >= 0 && m.Meshes.Any(me => Enumerable.Range(0, me.Bones.Length).Any(i => me.Bones[i] == b && me.Weights[i] > 0));
    }

    /// A small ball (for a piece whose model the game picks in code).
    static PreviewModel Ball(float r)
    {
        var m = new PreviewModel { Name = "ball" };
        m.BoneIndex["root"] = 0;
        m.Bones.Add(new PreviewBone { Name = "root", Parent = -1, Scale = Vector3.One, Rotation = Quaternion.Identity, Translation = Vector3.Zero, BindWorld = Matrix4x4.Identity, InverseBind = Matrix4x4.Identity });
        m.Materials.Add(new PreviewMaterial { Name = "ball", ConstantAlbedo = new Vector3(0.55f, 0.35f, 0.2f) });
        const int U = 12, V = 8;
        var pos = new List<Vector3>(); var idx = new List<uint>();
        for (int j = 0; j <= V; j++)
            for (int i = 0; i <= U; i++)
            {
                float th = MathF.PI * j / V, ph = 2 * MathF.PI * i / U;
                pos.Add(new Vector3(MathF.Sin(th) * MathF.Cos(ph), MathF.Cos(th), MathF.Sin(th) * MathF.Sin(ph)) * r);
            }
        for (int j = 0; j < V; j++)
            for (int i = 0; i < U; i++)
            {
                uint a = (uint)(j * (U + 1) + i), b = a + 1, c = a + U + 1, d = c + 1;
                idx.AddRange([a, c, b, b, c, d]);
            }
        m.Meshes.Add(new PreviewMesh
        {
            Name = "ball", Material = 0, Positions = pos.ToArray(), Normals = pos.Select(p => Vector3.Normalize(p)).ToArray(), Uv0 = new Vector2[pos.Count],
            Indices = idx.ToArray(), Influences = 1, Bones = new int[pos.Count], Weights = Enumerable.Repeat(1f, pos.Count).ToArray(),
        });
        return m;
    }

    // ================================================================== measuring

    /// A posed body: its triangles (in a grid), the skinned normals, and the bones' world matrices.
    sealed class Body
    {
        public required Matrix4x4[] World;
        public required Vector3[][] Pos;
        public required Vector3[][] Nrm;
        public required int[][] Owner;     // dominant bone per vertex
        public required PreviewModel Model;
        readonly Dictionary<(long, bool), Grid> _grids = [];

        /// The body's triangles without the bones under <paramref name="cut"/> (and hair for the back and hip).
        /// <paramref name="torso"/>: without the head too.
        public Grid For(Place place, int handRoot, bool torso = false)
        {
            var key = (place == Place.Hand ? handRoot : torso ? -2L : -1L, place == Place.Hand);
            lock (_grids) if (_grids.TryGetValue(key, out var found)) return found;
            Grid g;
            var skip = new bool[Model.Bones.Count];
            void Under(int root) { if (root < 0) return; for (int i = 0; i < skip.Length; i++) for (int p = i; p >= 0; p = Model.Bones[p].Parent) if (p == root) { skip[i] = true; break; } }
            if (place == Place.Hand) Under(handRoot);
            else foreach (var n in new[] { "Arm_1_L", "Arm_1_R" }) Under(Model.Bone(n));
            if (torso) Under(Model.Bone("Head"));
            g = new Grid(0.015f);
            g.Bind(Pos);
            var hidden = new HashSet<int>(Model.DefaultHidden.Select(Model.Bone).Where(i => i >= 0));
            for (int k = 0; k < Model.Meshes.Count; k++)
            {
                var me = Model.Meshes[k];
                if (!me.Visible || (me.Influences == 1 && me.Bones.Length > 0 && hidden.Contains(me.Bones[0]))) continue;
                if (place != Place.Hand && Model.Materials[me.Material].Name.Contains("Hair", StringComparison.OrdinalIgnoreCase)) continue;
                var own = Owner[k];
                for (int i = 0; i + 2 < me.Indices.Length; i += 3)
                {
                    int a = (int)me.Indices[i], b = (int)me.Indices[i + 1], c = (int)me.Indices[i + 2];
                    if (own[a] < 0 || own[b] < 0 || own[c] < 0 || skip[own[a]] || skip[own[b]] || skip[own[c]]) continue;
                    g.Add(k, a, b, c, Pos[k]);
                }
            }
            g.Prepare();
            lock (_grids) return _grids[key] = g;
        }
    }

    /// Triangles in a uniform grid, for the closest point on the surface.
    sealed class Grid(float cell)
    {
        readonly Dictionary<(int, int, int), List<int>> _cells = [];
        readonly List<(int Mesh, int A, int B, int C)> _tris = [];
        Vector3[][]? _pos;
        public int Count => _tris.Count;

        (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

        public void Add(int mesh, int a, int b, int c, Vector3[] pos)
        {
            int t = _tris.Count;
            _tris.Add((mesh, a, b, c));
            var lo = Vector3.Min(pos[a], Vector3.Min(pos[b], pos[c])); var hi = Vector3.Max(pos[a], Vector3.Max(pos[b], pos[c]));
            var (x0, y0, z0) = Cell(lo); var (x1, y1, z1) = Cell(hi);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 64) return;   // a stretched triangle (a vertex with no weight)
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
            {
                if (!_cells.TryGetValue((x, y, z), out var l)) _cells[(x, y, z)] = l = [];
                l.Add(t);
            }
        }

        public void Bind(Vector3[][] pos) => _pos = pos;

        /// Builds the lookups the queries use, so the grid can then be read from several threads at once.
        public void Prepare() { if (_ring == null) Rings(); if (_occ == null) Voxelize(); }

        // ---- the body's surface in voxels, for telling inside from out by occlusion: a point is inside when nearly
        // every direction from it runs into the body (a single-sided sheet, a strap or a cap's tail doesn't enclose it)
        const float Vox = 0.015f;
        bool[]? _occ; Vector3 _vo; int _vx, _vy, _vz;
        static readonly Vector3[] Dirs = MakeDirs();
        static Vector3[] MakeDirs()
        {
            var d = new List<Vector3> { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
            foreach (var x in new[] { -1, 1 }) foreach (var y in new[] { -1, 1 }) foreach (var z in new[] { -1, 1 }) d.Add(Vector3.Normalize(new Vector3(x, y, z)));
            return d.ToArray();
        }

        void Voxelize()
        {
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            foreach (var (k, a, b, c) in _tris) foreach (var i in new[] { a, b, c }) { lo = Vector3.Min(lo, _pos![k][i]); hi = Vector3.Max(hi, _pos[k][i]); }
            if (_tris.Count == 0) { lo = hi = Vector3.Zero; }
            _vo = lo - new Vector3(3 * Vox);
            _vx = (int)((hi.X - _vo.X) / Vox) + 4; _vy = (int)((hi.Y - _vo.Y) / Vox) + 4; _vz = (int)((hi.Z - _vo.Z) / Vox) + 4;
            var occ = new bool[_vx * _vy * _vz];
            foreach (var (k, a, b, c) in _tris)
            {
                var A = _pos![k][a]; var B = _pos[k][b]; var C = _pos[k][c];
                float e = MathF.Max(Vector3.Distance(A, B), MathF.Max(Vector3.Distance(B, C), Vector3.Distance(A, C)));
                if (e > 0.3f) continue;
                int n = Math.Max(1, (int)MathF.Ceiling(e / (Vox * 0.5f)));
                for (int i = 0; i <= n; i++)
                    for (int j = 0; i + j <= n; j++)
                    {
                        var q = A + (B - A) * (i / (float)n) + (C - A) * (j / (float)n);
                        int x = (int)((q.X - _vo.X) / Vox), y = (int)((q.Y - _vo.Y) / Vox), z = (int)((q.Z - _vo.Z) / Vox);
                        if (x >= 0 && y >= 0 && z >= 0 && x < _vx && y < _vy && z < _vz) occ[(x * _vy + y) * _vz + z] = true;
                    }
            }
            _occ = occ;
        }

        bool Occ(Vector3 q, out bool outside)
        {
            int x = (int)MathF.Floor((q.X - _vo.X) / Vox), y = (int)MathF.Floor((q.Y - _vo.Y) / Vox), z = (int)MathF.Floor((q.Z - _vo.Z) / Vox);
            outside = x < 0 || y < 0 || z < 0 || x >= _vx || y >= _vy || z >= _vz;
            return !outside && _occ![(x * _vy + y) * _vz + z];
        }

        /// Nearly every direction from p runs into the body within 0.8 m (12 of 14).
        public bool Enclosed(Vector3 p)
        {
            if (_occ == null) Voxelize();
            Occ(p, out bool o);
            if (o) return false;
            int misses = 0;
            foreach (var d in Dirs)
            {
                bool hit = false;
                for (float s = 1.6f * Vox; s < 0.8f; s += 0.7f * Vox)
                {
                    if (Occ(p + d * s, out bool outside)) { hit = true; break; }
                    if (outside) break;
                }
                if (!hit && ++misses > 2) return false;
            }
            return true;
        }

        /// The body's surface is within two voxels (3 cm) of p.
        public bool Near(Vector3 p)
        {
            if (_occ == null) Voxelize();
            for (int x = -2; x <= 2; x++) for (int y = -2; y <= 2; y++) for (int z = -2; z <= 2; z++)
                if (Occ(p + new Vector3(x, y, z) * Vox, out _)) return true;
            return false;
        }

        // how many cells from each cell of the box to the nearest cell holding a triangle (255: further than the box)
        byte[]? _ring; (int X, int Y, int Z) _lo, _n;
        [ThreadStatic] static int[]? _stamp;
        [ThreadStatic] static int _query;

        void Rings()
        {
            const int Pad = 10;
            int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue, z1 = int.MinValue;
            foreach (var (x, y, z) in _cells.Keys) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); z1 = Math.Max(z1, z); }
            if (_cells.Count == 0) { x0 = y0 = z0 = 0; x1 = y1 = z1 = 0; }
            _lo = (x0 - Pad, y0 - Pad, z0 - Pad); _n = (x1 - x0 + 1 + 2 * Pad, y1 - y0 + 1 + 2 * Pad, z1 - z0 + 1 + 2 * Pad);
            var ring = new byte[_n.X * _n.Y * _n.Z];
            Array.Fill(ring, (byte)255);
            foreach (var (x, y, z) in _cells.Keys) ring[((x - _lo.X) * _n.Y + (y - _lo.Y)) * _n.Z + (z - _lo.Z)] = 0;
            // chessboard distance (the search below goes ring by ring): once over the box from each end, each cell from the
            // thirteen neighbours already done
            Span<int> rows = stackalloc int[4];
            foreach (int way in new[] { 1, -1 })
                for (int i = 0; i < _n.X * _n.Y; i++)
                {
                    int row = way > 0 ? i : _n.X * _n.Y - 1 - i, x = row / _n.Y, y = row % _n.Y, count = 0;
                    foreach (var (dx, dy) in ((int, int)[])[(-1, -1), (-1, 0), (-1, 1), (0, -1)])
                        if (x + dx * way is >= 0 and var X && X < _n.X && y + dy * way is >= 0 and var Y && Y < _n.Y) rows[count++] = (X * _n.Y + Y) * _n.Z;
                    var own = ring.AsSpan(row * _n.Z, _n.Z);
                    for (int k = 0; k < count; k++)
                    {
                        var beside = ring.AsSpan(rows[k], _n.Z);
                        for (int z = 0; z < own.Length; z++)
                        {
                            int near = beside[z]; if (z > 0) near = Math.Min(near, beside[z - 1]); if (z + 1 < beside.Length) near = Math.Min(near, beside[z + 1]);
                            if (near + 1 < own[z]) own[z] = (byte)(near + 1);
                        }
                    }
                    for (int k = 1; k < own.Length; k++) { int z = way > 0 ? k : own.Length - 1 - k; if (own[z - way] + 1 < own[z]) own[z] = (byte)(own[z - way] + 1); }
                }
            _ring = ring;
        }

        /// The closest surface point within <paramref name="max"/> metres: triangle, point and barycentrics.
        public bool Closest(Vector3 p, float max, out int tri, out Vector3 at, out Vector3 bary)
        {
            tri = -1; at = default; bary = default;
            if (_ring == null) Rings();
            float best = max * max;
            var (cx, cy, cz) = Cell(p);
            int rings = (int)MathF.Ceiling(max / cell);
            int first = 0;
            int ix = cx - _lo.X, iy = cy - _lo.Y, iz = cz - _lo.Z;
            if (ix < 0 || iy < 0 || iz < 0 || ix >= _n.X || iy >= _n.Y || iz >= _n.Z) return false;
            first = _ring![(ix * _n.Y + iy) * _n.Z + iz];
            if (first > rings) return false;
            if (_stamp == null || _stamp.Length < _tris.Count) { _stamp = new int[Math.Max(_tris.Count, 1 << 16)]; _query = 0; }
            int stamp = ++_query;
            if (stamp == int.MaxValue) { Array.Clear(_stamp); _query = stamp = 1; }
            for (int r = first; r <= rings; r++)
            {
                if (tri >= 0 && (r - 1) * cell > MathF.Sqrt(best)) break;
                // (nothing lies outside the box; the cells in it say how far the next one with a triangle is, so the empty ones
                // between are passed over: deep in a big round body they are thousands)
                int xe = Math.Min(cx + r, _lo.X + _n.X - 1), ye = Math.Min(cy + r, _lo.Y + _n.Y - 1), z0 = Math.Max(cz - r, _lo.Z), ze = Math.Min(cz + r, _lo.Z + _n.Z - 1);
                for (int x = Math.Max(cx - r, _lo.X); x <= xe; x++)
                    for (int y = Math.Max(cy - r, _lo.Y); y <= ye; y++)
                    {
                        bool face = Math.Abs(x - cx) == r || Math.Abs(y - cy) == r;   // on the shell: every z; inside it: the two ends
                        int row = ((x - _lo.X) * _n.Y + (y - _lo.Y)) * _n.Z - _lo.Z;
                        for (int z = face ? z0 : cz - r; z <= ze; )
                        {
                            int empty = z < _lo.Z ? 1 : _ring[row + z], here = z;
                            z += face || r == 0 ? Math.Max(1, empty) : 2 * r;
                            if (empty > 0) continue;
                            // a cell further off than the nearest so far (a hair of room for rounding): what is near of its triangles lies in a nearer cell too
                            var low = new Vector3(x, y, here) * cell; var away = Vector3.Max(Vector3.Max(low - p, p - low - new Vector3(cell)), Vector3.Zero);
                            if (away.LengthSquared() > best + 1e-6f) continue;
                            foreach (int t in _cells[(x, y, here)])
                            {
                                if (_stamp[t] == stamp) continue;
                                _stamp[t] = stamp;
                                var (k, a, b, c) = _tris[t];
                                var q = ClosestOnTriangle(p, _pos![k][a], _pos[k][b], _pos[k][c], out var w);
                                float d2 = Vector3.DistanceSquared(p, q);
                                if (d2 < best || d2 == best && tri >= 0 && First(t, (cx, cy, cz)).CompareTo(First(tri, (cx, cy, cz))) < 0) { best = d2; tri = t; at = q; bary = w; }
                            }
                        }
                    }
            }
            return tri >= 0;
        }

        /// Where a search from a cell comes to a triangle first, ring by ring: of two equally near ones, the earlier is taken.
        (int Ring, int X, int Y, int Z, int Tri) First(int t, (int X, int Y, int Z) from)
        {
            var (k, a, b, c) = _tris[t]; var pos = _pos![k];
            var (x0, y0, z0) = Cell(Vector3.Min(pos[a], Vector3.Min(pos[b], pos[c]))); var (x1, y1, z1) = Cell(Vector3.Max(pos[a], Vector3.Max(pos[b], pos[c])));
            var first = (int.MaxValue, 0, 0, 0, t);
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
            {
                var here = (Math.Max(Math.Abs(x - from.X), Math.Max(Math.Abs(y - from.Y), Math.Abs(z - from.Z))), x, y, z, t);
                if (here.CompareTo(first) < 0) first = here;
            }
            return first;
        }

        public (int Mesh, int A, int B, int C) Tri(int t) => _tris[t];
    }

    /// Closest point on triangle abc to p (Ericson), with its barycentrics.
    static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 w)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) { w = new(1, 0, 0); return a; }
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) { w = new(0, 1, 0); return b; }
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { float v = d1 / (d1 - d3); w = new(1 - v, v, 0); return a + ab * v; }
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) { w = new(0, 0, 1); return c; }
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { float u = d2 / (d2 - d6); w = new(1 - u, 0, u); return a + ac * u; }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float u = (d4 - d3) / ((d4 - d3) + (d5 - d6)); w = new(0, 1 - u, u); return b + (c - b) * u; }
        float den = 1 / (va + vb + vc), vv = vb * den, ww = vc * den;
        w = new(1 - vv - ww, vv, ww);
        return a + ab * vv + ac * ww;
    }

    static Body Pose(PreviewModel m, FitPose pose, IReadOnlyCollection<string>? leftOut)
    {
        var p = Preview.Pose.Bind(m);
        if (pose.Clip != null)
        {
            var b = GamePlayback.Bind(pose.Clip, m, BuildPlayback.Swapped, null, leftOut);
            b.ResetUnbound(p);
            pose.Clip.Sample(pose.Frame, p, b);
        }
        var world = m.World(p);
        var skin = new Matrix4x4[world.Length];
        for (int i = 0; i < skin.Length; i++) skin[i] = m.Bones[i].InverseBind * world[i];
        var pos = new Vector3[m.Meshes.Count][]; var nrm = new Vector3[m.Meshes.Count][]; var own = new int[m.Meshes.Count][];
        for (int k = 0; k < m.Meshes.Count; k++)
        {
            var me = m.Meshes[k];
            var P = pos[k] = new Vector3[me.Positions.Length]; var N = nrm[k] = new Vector3[me.Positions.Length]; var O = own[k] = new int[me.Positions.Length];
            for (int v = 0; v < P.Length; v++)
            {
                Vector3 ap = default, an = default; float bw = 0; int bo = -1;
                for (int i = 0; i < me.Influences; i++)
                {
                    float w = me.Weights[v * me.Influences + i];
                    if (w <= 0) continue;
                    int bi = me.Bones[v * me.Influences + i];
                    var s = skin[bi < 0 || bi >= skin.Length ? 0 : bi];
                    ap += Vector3.Transform(me.Positions[v], s) * w;
                    if (v < me.Normals.Length) an += Vector3.TransformNormal(me.Normals[v], s) * w;
                    if (w > bw) { bw = w; bo = bi < 0 || bi >= skin.Length ? -1 : bi; }
                }
                P[v] = ap; N[v] = an.LengthSquared() > 1e-12f ? Vector3.Normalize(an) : Vector3.Zero; O[v] = bo;
            }
        }
        return new Body { World = world, Pos = pos, Nrm = nrm, Owner = own, Model = m };
    }

    /// The bone whose subtree a hand item leaves out of the body: the wrist the attach bone hangs from.
    static int HandRoot(PreviewModel m, string bone)
    {
        int b = m.Bone(bone);
        for (int p = b >= 0 ? m.Bones[b].Parent : -1; p >= 0; p = m.Bones[p].Parent)
            if (m.Bones[p].Name.StartsWith("Wrist_", StringComparison.Ordinal) || m.Bones[p].Name.StartsWith("Hand", StringComparison.Ordinal)) return p;
        return b >= 0 ? m.Bones[b].Parent : -1;
    }

    /// An item's sample points in its own model space (at most a few hundred).
    static readonly ConditionalWeakTableCache Samples = new();
    sealed class ConditionalWeakTableCache
    {
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<PreviewModel, Vector3[]> _t = new();
        public Vector3[] Get(PreviewModel m) => _t.GetValue(m, Make);
        static Vector3[] Make(PreviewModel m)
        {
            var all = new List<Vector3>();
            var seen = new HashSet<(int, int, int)>();
            foreach (var me in m.Meshes)
            {
                if (!me.Visible) continue;
                foreach (int i in me.Indices.Distinct())
                {
                    var p = me.Positions[i];
                    if (seen.Add(((int)MathF.Round(p.X * 500), (int)MathF.Round(p.Y * 500), (int)MathF.Round(p.Z * 500)))) all.Add(p);
                }
            }
            const int Max = 500;
            if (all.Count <= Max) return all.ToArray();
            int step = (int)Math.Ceiling(all.Count / (double)Max);
            return all.Where((_, i) => i % step == 0).ToArray();
        }
    }

    /// The attach bone's world matrix in a posed body, its rest-space move <paramref name="d"/> applied (the bone's
    /// local translation moves by d expressed in its parent's rest frame, as PlayerModel.Build does).
    static Matrix4x4 AttachWorld(PreviewModel m, Body body, int bone, Vector3 d) => AttachWorld(m, body, bone, d, default);

    /// <see cref="AttachWorld(PreviewModel, Body, int, Vector3)"/> with a turn too (degrees, about the model's axes at
    /// the bone's rest place, before the move, as PlayerModel.MoveBones writes it): the change the turn and move make
    /// to the bone's rest transform, in its parent's rest frame, applied after its posed local transform.
    static Matrix4x4 AttachWorld(PreviewModel m, Body body, int bone, Vector3 d, Vector3 turn)
    {
        if (EquipmentOffsets.IsZeroTurn(turn))
        {
            int parent0 = m.Bones[bone].Parent;
            if (parent0 < 0) return body.World[bone] * Matrix4x4.CreateTranslation(d);
            var local0 = body.World[bone] * Inverse(body.World[parent0]);
            Matrix4x4.Invert(m.Bones[parent0].BindWorld, out var restInv0);
            local0.Translation += Vector3.TransformNormal(d, restInv0);
            return local0 * body.World[parent0];
        }
        var p = m.Bones[bone].BindWorld.Translation;
        var change = Matrix4x4.CreateTranslation(-p) * EquipmentOffsets.TurnMatrix(turn) * Matrix4x4.CreateTranslation(p + d);
        int parent = m.Bones[bone].Parent;
        if (parent < 0) return body.World[bone] * change;
        var rest = m.Bones[parent].BindWorld;
        var local = body.World[bone] * Inverse(body.World[parent]);
        return local * rest * change * Inverse(rest) * body.World[parent];
    }

    /// <see cref="AttachWorld(PreviewModel, Body, int, Vector3)"/> for an import's turned back: the baked clips give the bone the
    /// game's motion with its own rest turn in front (CutsceneRetarget's rest correction), so the turn goes with the bone.
    static Matrix4x4 BackWorld(PreviewModel m, Body body, int bone, Vector3 d, Vector3 turn)
    {
        var w = AttachWorld(m, body, bone, d);
        if (EquipmentOffsets.IsZeroTurn(turn)) return w;
        var rest = m.Bones[bone].BindWorld; rest.Translation = Vector3.Zero;
        return rest * EquipmentOffsets.TurnMatrix(turn) * Inverse(rest) * w;
    }

    static Matrix4x4 Hung(Place place, PreviewModel m, Body body, int bone, Vector3 d, Vector3 turn) => place == Place.Back ? BackWorld(m, body, bone, d, turn) : AttachWorld(m, body, bone, d, turn);

    /// How a rest-space move d of the bone moves it in this pose (a linear map: rest model space -> posed world).
    static Matrix4x4 MoveMap(PreviewModel m, Body body, int bone)
    {
        int parent = m.Bones[bone].Parent;
        if (parent < 0) return Matrix4x4.Identity;
        Matrix4x4.Invert(m.Bones[parent].BindWorld, out var restInv);
        var map = restInv * body.World[parent];
        map.Translation = Vector3.Zero;
        return map;
    }

    static Matrix4x4 Inverse(Matrix4x4 m) => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity;

    /// The deepest point of an item inside the body: depth (m), the push that takes that point out, and which sample it is.
    static (float Depth, Vector3 Push, int Sample) Deepest(Item item, Body body, Grid grid, Matrix4x4 attach, float stopAt = float.MaxValue)
    {
        float worst = 0; Vector3 push = default; int sample = -1;
        var place = item.Offset * attach; var points = Samples.Get(item.Model);
        for (int i = 0; i < points.Length; i++)
            if (Inside(body, grid, Vector3.Transform(points[i], place), out float depth, out var way) && depth > worst) { worst = depth; push = way; sample = i; if (worst > stopAt) break; }
        return (worst, push, sample);
    }

    /// Whether a point is inside the body, how deep (m), and the push that takes it out.
    static bool Inside(Body body, Grid grid, Vector3 p, out float depth, out Vector3 push)
    {
        depth = 0; push = default;
        // inside: enclosed by the body (deep), or just under its surface by the surface's own normal (shallow)
        bool enclosed = grid.Enclosed(p);
        if (!enclosed && !grid.Near(p)) return false;
        if (!grid.Closest(p, enclosed ? 0.3f : 0.032f, out int t, out var at, out var w)) return false;
        var (k, a, b, c) = grid.Tri(t);
        var n = body.Nrm[k][a] * w.X + body.Nrm[k][b] * w.Y + body.Nrm[k][c] * w.Z;
        if (n.LengthSquared() < 1e-12f) n = Vector3.Cross(body.Pos[k][b] - body.Pos[k][a], body.Pos[k][c] - body.Pos[k][a]);
        var off = p - at;
        if (!enclosed && Vector3.Dot(off, n) >= 0) return false;   // outside
        depth = off.Length();
        var outward = enclosed && depth > 1e-5f ? -off / depth : Vector3.Normalize(n);
        push = at - p + outward * 0.002f;
        return true;
    }

    /// How deep every piece goes in every pose, with the attach bones moved by <paramref name="offsets"/>, against
    /// Link's own depths with his own attach bones.
    public static List<Depth> Measure(PreviewModel model, Gear gear, IReadOnlyDictionary<string, Vector3> offsets, IReadOnlyCollection<string>? leftOut = null, CancellationToken cancel = default) =>
        Measure(model, gear, offsets, Posed(model, gear, leftOut, cancel), LinkDepths(gear, Posed(gear.Link, gear, null, cancel), cancel), cancel);

    static List<Body> Posed(PreviewModel m, Gear gear, IReadOnlyCollection<string>? leftOut, CancellationToken cancel, bool import = false, IReadOnlyCollection<string>? loose = null)
    {
        var bodies = gear.Poses.AsParallel().AsOrdered().WithDegreeOfParallelism(Throttle.Cpu).WithCancellation(cancel).Select(p => Pose(m, p, leftOut)).ToList();
        if (!import) return bodies;
        var hair = LongHair(m); var swings = (loose ?? []).Select(m.Bone).Where(b => b >= 0).ToHashSet();   // moving hair and a tail give way to the pieces
        // the game's parts an import empties stay as triangles of no size, at the joint they hung from: nothing to clear
        var there = m.Meshes.Select(me =>
        {
            var seen = new bool[me.Positions.Length]; var (idx, pos) = (me.Indices, me.Positions);
            for (int i = 0; i + 2 < idx.Length; i += 3)
                if (Vector3.DistanceSquared(pos[idx[i]], pos[idx[i + 1]]) + Vector3.DistanceSquared(pos[idx[i]], pos[idx[i + 2]]) > 1e-10f) seen[idx[i]] = seen[idx[i + 1]] = seen[idx[i + 2]] = true;
            return seen;
        }).ToList();
        // hair that moves has its roots on the head: a mesh of nothing but head and strands, a third of it strands, is hair throughout
        if (swings.Count > 0 && m.Bone("Head") is >= 0 and var head)
        {
            var side = m.Bones.Select((_, i) => { for (int p = i; p >= 0; p = m.Bones[p].Parent) if (p == head) return true; return false; }).ToArray();
            for (int k = 0; k < there.Count; k++)
            {
                var on = Enumerable.Range(0, there[k].Length).Where(v => there[k][v]).Select(v => bodies[0].Owner[k][v]).Where(o => o >= 0).ToList();
                if (on.All(o => side[o] || swings.Contains(o)) && on.Count(o => side[o] && swings.Contains(o)) * 3 > on.Count) Array.Clear(there[k]);
            }
        }
        foreach (var body in bodies)
            for (int k = 0; k < there.Count; k++)
                for (int v = 0; v < there[k].Length; v++)
                    if (!there[k][v] || hair != null && hair[k][v] || swings.Contains(body.Owner[k][v])) body.Owner[k][v] = -1;
        return bodies;
    }

    /// An import's vertices that follow the head but hang below its joint, or stand off behind it further than the eyes are in
    /// front of it (a ponytail): long hair, the ends of a scarf or a hat. The game's
    /// models are told by their hair material; an import's hair may share the body's. Null when the head joint is missing.
    internal static bool[][]? LongHair(PreviewModel m)
    {
        int head = m.Bone("Head");
        if (head < 0) return null;
        var under = new bool[m.Bones.Count];
        for (int i = 0; i < under.Length; i++) for (int p = i; p >= 0; p = m.Bones[p].Parent) if (p == head) { under[i] = true; break; }
        var joint = m.Bones[head].BindWorld.Translation; float level = joint.Y - HairBelow, front = Front(m);
        float behind = m.Bone("Eyeball_L") is int l and >= 0 && m.Bone("Eyeball_R") is int r and >= 0
            ? MathF.Max(0.05f, ((m.Bones[l].BindWorld.Translation.Z + m.Bones[r].BindWorld.Translation.Z) / 2 - joint.Z) * front) : float.MaxValue;
        return m.Meshes.Select(me => Enumerable.Range(0, me.Positions.Length).Select(v =>
        {
            if (me.Positions[v].Y >= level && (joint.Z - me.Positions[v].Z) * front <= behind) return false;
            float w = 0;
            for (int i = 0; i < me.Influences; i++)
            {
                int b = me.Bones[v * me.Influences + i];
                if (b >= 0 && b < under.Length && under[b]) w += me.Weights[v * me.Influences + i];
            }
            return w > 0.5f;
        }).ToArray()).ToArray();
    }
    /// How far below the head joint what follows the head counts as hanging (m): a chin and a nape stay body.
    const float HairBelow = 0.03f;

    /// How far a piece stays off the body (m): its nearest point's distance to the surface.
    static float Gap(Item item, Grid grid, Matrix4x4 attach)
    {
        float best = 0.4f; var place = item.Offset * attach;
        foreach (var v in Samples.Get(item.Model))
            if (grid.Closest(Vector3.Transform(v, place), best, out _, out var at, out _)) best = MathF.Min(best, Vector3.Distance(at, Vector3.Transform(v, place)));
        return best;
    }

    /// How far the pieces hang off the body on average (m; a part further than <see cref="FarOff"/> counts as that).
    static float HangsOff(Item item, Grid grid, Matrix4x4 attach)
    {
        var place = item.Offset * attach; float sum = 0; var at = Samples.Get(item.Model);
        foreach (var v in at) { var p = Vector3.Transform(v, place); sum += grid.Closest(p, FarOff, out _, out var q, out _) ? Vector3.Distance(p, q) : FarOff; }
        return at.Length == 0 ? 0 : sum / at.Length;
    }
    const float FarOff = 0.2f;

    static List<Depth> Measure(PreviewModel model, Gear gear, IReadOnlyDictionary<string, Vector3> offsets, List<Body> bodies, Dictionary<(int, string), float> linkDepth, CancellationToken cancel,
                               IReadOnlyDictionary<string, Vector3>? turns = null)
    {
        var per = new List<Depth>[gear.Poses.Count];
        Parallel.For(0, gear.Poses.Count, Throttle.CpuOptions(cancel), pi =>
        {
            var pose = gear.Poses[pi]; var body = bodies[pi]; var list = per[pi] = [];
            foreach (var item in gear.Items.Where(i => pose.Items.Contains(i.Key)))
            {
                int b = model.Bone(item.Bone);
                if (b < 0 || !linkDepth.TryGetValue((pi, item.Key), out var ld)) continue;
                var (d, _, _) = Deepest(item, body, body.For(item.Place, HandRoot(model, item.Bone)), Hung(item.Place, model, body, b, offsets.GetValueOrDefault(item.Bone), turns?.GetValueOrDefault(item.Bone) ?? default));
                list.Add(new Depth(item.Bone, item.Words, pose.Name, d * 100, ld * 100));
            }
        });
        return per.SelectMany(l => l).ToList();
    }

    // ================================================================== fitting

    /// The attach points the gear hangs equipment on (Pod_A, Pod_B, Weapon_L, Weapon_R...).
    public static IReadOnlyCollection<string> Points(Gear gear) => gear.Items.Select(i => i.Bone).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// Fits every attach point of the gear on <paramref name="model"/> (the swapped model without attach offsets), or
    /// only the points in <paramref name="only"/> (a swap made again fits the ones never set). Stops with an
    /// <see cref="OperationCanceledException"/> at <paramref name="cancel"/>.
    /// <param name="loose">an import's bones that swing (its moving hair, its tail): no body to keep the pieces off</param>
    public static Result Fit(PreviewModel model, Gear gear, IReadOnlyCollection<string>? leftOut = null, IReadOnlyCollection<string>? only = null, CancellationToken cancel = default, bool import = false,
                             IReadOnlyCollection<string>? loose = null)
    {
        var res = new Result();
        res.Notes.AddRange(gear.Notes);
        var his = import && gear.Own is { } own ? own : gear;
        List<Body> bodies, links; Dictionary<(int, string), float> linkDepth;
        using (ImportTimer.Time("equipment/poses")) { bodies = Posed(model, gear, leftOut, cancel, import, loose); links = Posed(gear.Link, gear, null, cancel); }
        using (ImportTimer.Time("equipment/Link's own depths")) linkDepth = LinkDepths(his, links, cancel);
        var linkFace = LinkFaces(his, links);
        foreach (var group in gear.Items.GroupBy(i => i.Bone).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string bone = group.Key;
            if (only != null && !only.Contains(bone)) continue;
            cancel.ThrowIfCancellationRequested();
            int b = model.Bone(bone), lb = gear.Link.Bone(bone);
            if (b < 0 || lb < 0) { res.Looked.Add(bone); res.Notes.Add($"equipment fit: {bone} isn't in the model; left as it is"); continue; }
            var place = group.First().Place;
            int hand = HandRoot(model, bone), lhand = HandRoot(gear.Link, bone);
            // every (pose, item) this bone carries, with how deep it may go (Link's own depth + the tolerance)
            var checks = new List<(int Pose, Item Item, float Allowed)>();
            for (int pi = 0; pi < gear.Poses.Count; pi++)
                foreach (var item in group.Where(i => gear.Poses[pi].Items.Contains(i.Key)))
                    if (linkDepth.TryGetValue((pi, item.Key), out var ld)) checks.Add((pi, item, ld + (place == Place.Face ? FaceTolerance : Tolerance)));
            if (checks.Count == 0) { res.Looked.Add(bone); continue; }
            res.Looked.Add(bone);
            using var timed = ImportTimer.Time("equipment/" + bone);
            var byPose = checks.GroupBy(c => c.Pose).Select(g => g.ToArray()).ToArray();
            Parallel.ForEach(byPose, Throttle.CpuOptions(cancel), g => bodies[g[0].Pose].For(place, hand));   // made before the threads share them

            // the face point (masks) is turned to the face first: every depth below is with that turn
            var turn = Vector3.Zero;
            // the worst excess over the allowed depth with the bone moved by d, and the push out of it
            // (bound: stop as soon as one piece goes past it; the excess returned is then only known to be over it)
            var last = new List<(int Pose, Item Item, float Allowed, int Sample)>();   // the points that went too deep before, the latest first
            (float Excess, Vector3 Push, int Pose) Worst(Vector3 d, float bound = float.MaxValue)
            {
                // a small step on, it is mostly the same point that is still too deep: one look instead of all of them
                if (bound < float.MaxValue)
                    foreach (var (pi, item, allowed, i) in last)
                        if (Inside(bodies[pi], bodies[pi].For(place, hand), Vector3.Transform(Samples.Get(item.Model)[i], item.Offset * Hung(place, model, bodies[pi], b, d, turn)), out float deep, out var way) && deep - allowed > bound)
                            return (deep - allowed, way, pi);
                var res = new (float Worst, Vector3 Push, int At)[byPose.Length]; var where = new (int Pose, Item Item, float Allowed, int Sample)[byPose.Length];
                int stop = 0;
                Parallel.For(0, byPose.Length, Throttle.CpuOptions(cancel), gi =>
                {
                    float worst = 0; Vector3 push = default; int at = -1;
                    foreach (var (pi, item, allowed) in byPose[gi])
                    {
                        if (Volatile.Read(ref stop) != 0) break;
                        var body = bodies[pi];
                        var (depth, p, i) = Deepest(item, body, body.For(place, hand), Hung(place, model, body, b, d, turn), allowed + bound);
                        if (depth - allowed > worst) { worst = depth - allowed; push = p; at = pi; where[gi] = (pi, item, allowed, i); }
                        if (worst > bound) { Volatile.Write(ref stop, 1); break; }
                    }
                    res[gi] = (worst, push, at);
                });
                var w = res.OrderByDescending(r => r.Worst).First();
                if (w.Worst > 0)
                {
                    var one = where[Array.IndexOf(res, w)]; last.Remove(one); last.Insert(0, one);
                    if (last.Count > 8) last.RemoveAt(8);
                }
                return w.Worst > 0 ? (w.Worst, w.Push, w.At) : (0, default, -1);
            }

            var start = import && place == Place.Back ? AtShoulders(model, b, gear.Link, lb) : Vector3.Zero;
            string why = start != Vector3.Zero ? "at the height of the shoulders" : "";
            string placed = why;
            var still = import ? checks.Where(c => gear.Poses[c.Pose].Name is "rest" or "idle 0" or "idle 60").ToList() : [];
            if (import && place == Place.Back && Along() is not 0 and var slope) { turn = new Vector3(slope, 0, 0); placed = why = (why.Length > 0 ? why + ", " : "") + "along the slope of the back"; }
            // the turn that lets the pieces lie closest to a back that slopes otherwise than Link's, standing: they rest on what stands
            // out lower down (a coat, a skirt, the hips) and would hang off the shoulders. None when they hang as close as on Link
            float Along()
            {
                if (still.Count == 0) return 0;
                float Off(Vector3 at) => still.Average(c => HangsOff(c.Item, bodies[c.Pose].For(place, hand, torso: true), Hung(place, model, bodies[c.Pose], b, at, turn)));
                float on = still.Average(c => HangsOff(his.Items.First(i => i.Key == c.Item.Key), links[c.Pose].For(place, lhand, torso: true), AttachWorld(gear.Link, links[c.Pose], lb, Vector3.Zero)));
                float most = float.MaxValue, pick = 0; var outward = Outward(model);
                foreach (float t in BackTilts)
                {
                    turn = new Vector3(t, 0, 0);
                    bool Clear(Vector3 at) => still.All(c => Deepest(c.Item, bodies[c.Pose], bodies[c.Pose].For(place, hand), Hung(place, model, bodies[c.Pose], b, at, turn), c.Allowed).Depth <= c.Allowed);
                    float o = 0; bool clear = Clear(start);
                    if (!clear) { while (o < Cap && !(clear = Clear(start + outward * (o + 0.01f)))) o += 0.01f; o += 0.01f; }
                    else while (o > -InCap && Clear(start + outward * (o - 0.01f))) o -= 0.01f;
                    if (!clear) continue;
                    float cost = Off(start + outward * o);
                    if (t == 0 && cost <= on + Tolerance) break;
                    cost += MathF.Abs(t) * BackTiltCost;
                    if (cost < most) { most = cost; pick = t; }
                }
                turn = Vector3.Zero;
                return pick;
            }
            // the hand holding it: the first pose that has one of this bone's pieces in hand
            int held = checks.Select(c => c.Pose).FirstOrDefault(pi => gear.Poses[pi].Clip != null, -1);
            if (place == Place.Hand && held >= 0 && Palm(model, bodies[held], gear.Link, links[held], bone, hand, lhand) is { } palm && palm.Length() >= PalmDeadZone)
            { start = palm; why = "grip moved into the palm"; }
            float pushed = 0;
            if (place == Place.Face && Face(model, gear.Link, bone) is { } face0)
            {
                // the face: the eye holes over the eyes (the eye line levelled), then for each tilt the least push
                // straight forward that takes every mask out of the head to Link's own depth; the tilt that lets the
                // masks sit closest wins (no tilt on a tie, a little less for each 5°: a face shaped like Link's
                // keeps his)
                var forward = new Vector3(0, 0, Front(model));
                float bestScore = float.MaxValue, bestLeft = float.MaxValue; Vector3 bestTurn = default, bestD = default, bestStart = default; float bestTilt = 0, bestPush = 0;
                foreach (float tilt in FaceTilts)
                {
                    if (Face(model, gear.Link, bone, tilt) is not { } f) continue;
                    turn = f.Turn ?? Vector3.Zero;
                    float score = -1, left = float.MaxValue; Vector3 at = f.Eyes;
                    for (float t = 0; t <= FaceCap + 1e-4f; t += 0.005f)
                    {
                        at = f.Eyes + forward * t;
                        var (e, _, _) = Worst(at, left < float.MaxValue ? left : float.MaxValue);
                        if (e <= 0) { score = t + MathF.Abs(tilt) / 5 * FaceTiltCost; left = 0; break; }
                        left = MathF.Min(left, e);
                    }
                    bool better = score >= 0 ? (bestLeft > 0 || score < bestScore) : bestLeft > 0 && left < bestLeft;
                    if (!better) continue;
                    bestScore = score >= 0 ? score : float.MaxValue; bestLeft = score >= 0 ? 0 : left;
                    bestTurn = turn; bestD = at; bestStart = f.Eyes; bestTilt = tilt; bestPush = Vector3.Distance(at, f.Eyes);
                }
                turn = bestTurn; start = bestStart; pushed = bestPush;
                if (!EquipmentOffsets.IsZeroTurn(turn)) why = MathF.Abs(bestTilt) > 0 ? $"turned to the face (tilted {bestTilt:+0;−0}° to sit on it)" : "turned to the face";
                if (start.Length() >= DeadZone) why = (why.Length > 0 ? why + ", " : "") + "eye holes over the eyes";
                if (pushed > 0) why = (why.Length > 0 ? why + ", then " : "") + $"{pushed * 100:0.#} cm forward off the face";
                start = bestD;
            }
            var (excess, push0, at0) = Worst(start);
            var d = start; float best = excess;
            if (place == Place.Face) { }   // placed above
            else if (excess > 0 && place != Place.Hand)
            {
                // back and hip: straight out from the body (the way the attach point sits off its bone), the least
                // distance that clears every pose; the least deep one when none does
                // distance that clears every pose, raised a little when that clears it sooner (a coat that flares out
                // lower down); the least deep place when none does
                var outward = Outward(model);
                var up = Vector3.UnitY;
                float bestLen = float.MaxValue;
                foreach (float u in new[] { 0f, 0.03f, 0.06f, 0.09f })
                {
                    float hit = -1;
                    for (float t = 0.02f; t <= Cap + 1e-4f; t += 0.02f)   // 2 cm steps, then the last one in 0.5 cm steps
                    {
                        var at = start + outward * t + up * u;
                        if (Vector3.Distance(at, start) >= bestLen) break;
                        var (e, _, _) = Worst(at, best > 0 ? best : 0);
                        if (e <= 0) { hit = t; break; }
                        if (e < best) { best = e; d = at; }
                    }
                    if (hit < 0) continue;
                    for (float t = hit - 0.015f; t < hit + 1e-4f; t += 0.005f)
                    {
                        var at = start + outward * t + up * u;
                        if (Worst(at, 0).Excess <= 0) { if (Vector3.Distance(at, start) < bestLen) { bestLen = Vector3.Distance(at, start); best = 0; d = at; } break; }
                    }
                }
            }
            else if (excess > 0)
            {
                // hands: pushed out by the deepest point, at most a few centimetres from the grip
                var cur = start; var (e, push, at) = (excess, push0, at0);
                for (int it = 0; it < 40 && e > 0 && at >= 0; it++)
                {
                    var step = Matrix4x4.Invert(MoveMap(model, bodies[at], b), out var inv) ? Vector3.TransformNormal(push, inv) : push;
                    var next = cur + step;
                    if (Vector3.Distance(next, start) > HandPushCap) next = start + Vector3.Normalize(next - start) * HandPushCap;
                    if (Vector3.Distance(next, cur) < 1e-4f) break;
                    cur = next;
                    (e, push, at) = Worst(cur);
                    if (e < best) { best = e; d = cur; }
                }
            }
            if (d != start && place is (Place.Back or Place.Hip)) why = (why.Length > 0 ? why + ", then " : "") + "out of the body";
            if (import && best <= 0 && place is (Place.Back or Place.Hip) && PullIn()) why = (placed.Length > 0 ? placed + ", then " : "") + "in to a slim body";
            // a body slimmer than Link's leaves the pieces in the air: in until each is as close as on Link, standing still
            bool PullIn()
            {
                if (still.Count == 0) return false;
                var want = still.Select(c => Gap(his.Items.First(i => i.Key == c.Item.Key), links[c.Pose].For(place, lhand, torso: true), AttachWorld(gear.Link, links[c.Pose], lb, Vector3.Zero))).ToList();
                float Off(Vector3 at) => still.Zip(want).Max(c => Gap(c.First.Item, bodies[c.First.Pose].For(place, hand, torso: true), Hung(place, model, bodies[c.First.Pose], b, at, turn)) - c.Second);
                if (Off(d) <= Tolerance) return false;
                var inward = -Outward(model); float moved = 0;
                for (float t = 0.005f; t <= InCap + 1e-4f; t += 0.005f)
                {
                    var at = d + inward * t;
                    if (Worst(at, 0).Excess > 0) break;
                    moved = t;
                    if (Off(at) <= 0) break;
                }
                d += inward * moved;
                return moved > 0;
            }
            if (place == Place.Hand)
            {
                // a shield on the forearm: the forearm stays behind its face as on Link (a thicker arm pushes it out)
                var faces = checks.Where(c => linkFace.ContainsKey((c.Pose, c.Item.Key))).Select(c => (c.Pose, c.Item)).Distinct().ToList();
                var before = d;
                for (int it = 0; it < 6 && faces.Count > 0; it++)
                {
                    float need = 0; Vector3 dir = default; int at = -1;
                    foreach (var (pi, item) in faces)
                    {
                        var (sl, sign) = linkFace[(pi, item.Key)];
                        if (Through(item, bodies[pi], AttachWorld(model, bodies[pi], b, d), Forearm(model, hand), sign) is not { } f) continue;
                        float n = f.Through - Math.Max(sl, 0);
                        if (n > need + 0.003f) { need = n; dir = f.Normal; at = pi; }
                    }
                    if (at < 0) break;
                    var step = Matrix4x4.Invert(MoveMap(model, bodies[at], b), out var inv) ? Vector3.TransformNormal(dir * (need + 0.003f), inv) : dir * need;
                    if (Vector3.Distance(d + step, before) > FacePushCap) { d = before + Vector3.Normalize(d + step - before) * FacePushCap; break; }
                    d += step;
                }
                if (d != before) why = (why.Length > 0 ? why + ", " : "") + "out from the forearm";
            }
            if (best > 0) res.Notes.Add($"equipment fit: {EquipmentOffsets.PlainName(bone)} still {best * 100:0.#} cm deeper than on Link after the fit");
            bool turned = !EquipmentOffsets.IsZeroTurn(turn);
            if (d.Length() < DeadZone && !turned) continue;
            if (d.Length() >= DeadZone) res.Offsets[bone] = d; else d = Vector3.Zero;
            if (turned) res.Turns[bone] = turn;
            if (d != start && place == Place.Hand && !why.Contains("forearm")) why = why.Length > 0 ? why + ", then out of the body" : "out of the body";
            res.Notes.Add($"equipment fit: {EquipmentOffsets.PlainName(bone)} ({string.Join(", ", group.Where(i => gear.Poses.Any(p => p.Items.Contains(i.Key))).Select(i => i.Words))}) moved {EquipmentOffsets.Cm(d)}" +
                          $"{(turned ? " and turned " + EquipmentOffsets.Deg(turn) : "")}: {why}");
        }
        using var measured = ImportTimer.Time("equipment/before and after");
        res.Before.AddRange(Measure(model, gear, new Dictionary<string, Vector3>(), bodies, linkDepth, cancel));
        res.After.AddRange(Measure(model, gear, res.Offsets, bodies, linkDepth, cancel, res.Turns));
        res.Before.AddRange(MeasureFaces(model, gear, new Dictionary<string, Vector3>(), bodies, linkFace));
        res.After.AddRange(MeasureFaces(model, gear, res.Offsets, bodies, linkFace));
        return res;
    }

    /// How far the forearm comes through a held shield's face in every pose it is held in (cm), against Link's.
    static List<Depth> MeasureFaces(PreviewModel model, Gear gear, IReadOnlyDictionary<string, Vector3> offsets, List<Body> bodies, Dictionary<(int, string), (float Through, float Sign)> linkFace)
    {
        var res = new List<Depth>();
        foreach (var ((pi, key), (sl, sign)) in linkFace.OrderBy(k => k.Key.Item1))
        {
            var item = gear.Items.First(i => i.Key == key);
            int b = model.Bone(item.Bone);
            if (b < 0) continue;
            var f = Through(item, bodies[pi], AttachWorld(model, bodies[pi], b, offsets.GetValueOrDefault(item.Bone)), Forearm(model, HandRoot(model, item.Bone)), sign);
            if (f == null) continue;
            res.Add(new Depth(item.Bone, item.Words + ", forearm through its face", gear.Poses[pi].Name, Math.Max(0, f.Value.Through) * 100, Math.Max(0, sl) * 100));
        }
        return res;
    }

    /// A mask moves at most this far forward off the face (m).
    const float FaceCap = 0.08f;
    /// The tilts the face fit tries (degrees about the model's X), no tilt first; each 5° costs as much as this much
    /// more push (m), so a tilt is taken only when it lets the mask sit clearly closer.
    static readonly float[] FaceTilts = [0, -5, 5, -10, 10, -15, 15, -20, 20, -25, 25, -30, 30];
    const float FaceTiltCost = 0.003f;
    /// A mask may go this much deeper into the head than on Link (m): less than the body's tolerance, a nose
    /// through a mask shows.
    const float FaceTolerance = 0.005f;
    /// A face turned less than this from Link's (degrees) keeps Link's turn.
    const float FaceTurnDeadZone = 4f;

    /// The face point's turn and move that put a mask on this face as it sits on Link's: the turn that levels Link's
    /// eye line (Eyeball_L to Eyeball_R), carried on this model's face point, with this face's (its turn and lean),
    /// then a tilt of <paramref name="tilt"/> degrees about the model's X; then the move that puts the middle of Link's
    /// eyes, carried on the turned face point, on this face's. The turn is null under <see cref="FaceTurnDeadZone"/>.
    /// Rest pose, model space. Null when either model lacks the eyes or the face point. (The tilt isn't read from
    /// bones: a chin or nose bone sits where its rig puts it, not on the face; <see cref="Fit"/> tries tilts against
    /// the head's own surface instead.)
    internal static (Vector3 Eyes, Vector3? Turn)? Face(PreviewModel model, PreviewModel link, string bone, float tilt = 0)
    {
        static (Vector3 Mid, Vector3 Across)? Of(PreviewModel m)
        {
            int l = m.Bone("Eyeball_L"), r = m.Bone("Eyeball_R");
            if (l < 0 || r < 0) return null;
            var pl = m.Bones[l].BindWorld.Translation; var pr = m.Bones[r].BindWorld.Translation;
            var x = pr - pl;
            return x.LengthSquared() < 1e-8f ? null : ((pl + pr) / 2, Vector3.Normalize(x));
        }
        static Matrix4x4 Turn(Matrix4x4 m) { m.Translation = Vector3.Zero; return m; }
        int hb = model.Bone(bone), lb = link.Bone(bone);
        if (hb < 0 || lb < 0 || Of(model) is not { } mine || Of(link) is not { } his) return null;
        var hm = model.Bones[hb].BindWorld; var hl = link.Bones[lb].BindWorld;
        if (!Matrix4x4.Invert(Turn(hl), out var hlInv) || !Matrix4x4.Invert(hl, out var hlFull)) return null;
        // Link's eye line carried on this model's face point, and the least turn that lays it on this face's
        var carried = Vector3.Normalize(Vector3.TransformNormal(Vector3.TransformNormal(his.Across, hlInv), Turn(hm)));
        var axis = Vector3.Cross(carried, mine.Across);
        float sin = axis.Length(), cos = Vector3.Dot(carried, mine.Across);
        var level = Matrix4x4.Identity;
        if (sin >= 1e-6f)
        {
            // whichever way round the library turns, the one that lays it on
            float a = MathF.Atan2(sin, cos);
            level = Matrix4x4.CreateFromAxisAngle(axis / sin, a);
            if (Vector3.Dot(Vector3.TransformNormal(carried, level), mine.Across) < Vector3.Dot(Vector3.TransformNormal(carried, Matrix4x4.CreateFromAxisAngle(axis / sin, -a)), mine.Across))
                level = Matrix4x4.CreateFromAxisAngle(axis / sin, -a);
        }
        var r = level * Matrix4x4.CreateRotationX(tilt * MathF.PI / 180);
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
        float angle = 2 * MathF.Acos(Math.Min(1f, MathF.Abs(q.W))) * 180 / MathF.PI;
        Vector3? turn = angle < FaceTurnDeadZone ? null : PlayerModel.ToEulerXYZ(q) * (180 / MathF.PI);
        // Link's eyes on this model's face point, turned with it about its place
        var eyes = Vector3.Transform(Vector3.Transform(his.Mid, hlFull), hm);
        var pivot = hm.Translation;
        if (turn is { } t) eyes = Vector3.Transform(eyes - pivot, EquipmentOffsets.TurnMatrix(t)) + pivot;
        return (mine.Mid - eyes, turn);
    }

    /// A grip closer than this to where Link's sits against his fingers stays (m): fingers posed a little
    /// differently aren't a reason to move it.
    const float PalmDeadZone = 0.015f;

    /// Hand moves to clear the forearm are capped here (m).
    const float FacePushCap = 0.08f;

    /// The forearm a hand hangs from (the wrist's parent): its subtree is the arm a held shield sits on.
    static int Forearm(PreviewModel m, int wrist) => wrist >= 0 ? m.Bones[wrist].Parent : -1;

    /// Link's forearm against every held flat piece (the shield) in every pose it is held in: how far it comes
    /// through the face (m) and which side of the piece's thin axis is its back (+1/-1).
    static Dictionary<(int, string), (float Through, float Sign)> LinkFaces(Gear gear, List<Body> links)
    {
        var res = new Dictionary<(int, string), (float, float)>();
        for (int pi = 0; pi < gear.Poses.Count; pi++)
            foreach (var item in gear.Items.Where(i => i.Place == Place.Hand && gear.Poses[pi].Items.Contains(i.Key) && Flat(i.Model) != null))
            {
                int lb = gear.Link.Bone(item.Bone);
                if (lb < 0) continue;
                int arm = Forearm(gear.Link, HandRoot(gear.Link, item.Bone));
                var attach = AttachWorld(gear.Link, links[pi], lb, Vector3.Zero);
                // the back is the side Link's forearm is on
                if (Through(item, links[pi], attach, arm, 0) is not { } probe) continue;
                float sign = probe.Centroid > 0 ? 1 : -1;
                if (Through(item, links[pi], attach, arm, sign) is { } f) res[(pi, item.Key)] = (f.Through, sign);
            }
        return res;
    }

    /// A flat piece's frame in its own model space: its middle, the thin axis and the half sizes (null: not flat).
    static (Vector3 Mid, int Thin, Vector3 Half)? Flat(PreviewModel m)
    {
        var (lo, hi) = m.Bounds();
        var e = hi - lo;
        int thin = e.X <= e.Y && e.X <= e.Z ? 0 : e.Y <= e.Z ? 1 : 2;
        float mid = new[] { e.X, e.Y, e.Z }.OrderBy(x => x).ElementAt(1);
        if (e[thin] > 0.35f * mid || mid < 0.05f) return null;
        return ((lo + hi) / 2, thin, e / 2);
    }

    /// How far the forearm's vertices within a flat piece's outline come out on its face side, measured from its
    /// middle along its thin axis (m), and the face's direction. <paramref name="sign"/> says which way along the
    /// thin axis the back is (+1: the axis points to the back; 0: the axis as it is, for finding the back from
    /// Centroid, the forearm's middle along the axis).
    static (float Through, Vector3 Normal, float Centroid)? Through(Item item, Body body, Matrix4x4 attach, int forearm, float sign)
    {
        if (forearm < 0 || Flat(item.Model) is not { } flat) return null;
        var place = item.Offset * attach;
        var c = Vector3.Transform(flat.Mid, place);
        var axes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }.Select(a => Vector3.TransformNormal(a, place)).ToArray();
        var lens = axes.Select(a => a.Length()).ToArray();
        var n = Vector3.Normalize(axes[flat.Thin]) * (sign == 0 ? 1 : -sign);
        int ia = (flat.Thin + 1) % 3, ib = (flat.Thin + 2) % 3;
        var ea = Vector3.Normalize(axes[ia]); var eb = Vector3.Normalize(axes[ib]);
        float ha = flat.Half[ia] * lens[ia] * 0.8f, hb = flat.Half[ib] * lens[ib] * 0.8f;
        var m = body.Model;
        var under = new bool[m.Bones.Count];
        for (int i = 0; i < under.Length; i++) for (int p = i; p >= 0; p = m.Bones[p].Parent) if (p == forearm) { under[i] = true; break; }
        float most = float.MinValue, sum = 0; int count = 0;
        for (int k = 0; k < m.Meshes.Count; k++)
        {
            var own = body.Owner[k]; var pos = body.Pos[k];
            for (int v = 0; v < pos.Length; v++)
            {
                if (own[v] < 0 || !under[own[v]]) continue;
                var r = pos[v] - c;
                if (MathF.Abs(Vector3.Dot(r, ea)) > ha || MathF.Abs(Vector3.Dot(r, eb)) > hb) continue;
                float t = Vector3.Dot(r, n);
                most = MathF.Max(most, t); sum += t; count++;
            }
        }
        if (count == 0) return null;
        return (most, n, sum / count);
    }

    /// Link's own depth for every (pose, piece) with his own attach bones: the baseline a fitted body is held to.
    static Dictionary<(int, string), float> LinkDepths(Gear gear, List<Body> links, CancellationToken cancel)
    {
        var res = new System.Collections.Concurrent.ConcurrentDictionary<(int, string), float>();
        Parallel.For(0, gear.Poses.Count, Throttle.CpuOptions(cancel), pi =>
        {
            foreach (var item in gear.Items.Where(i => gear.Poses[pi].Items.Contains(i.Key)))
            {
                int lb = gear.Link.Bone(item.Bone);
                if (lb < 0) continue;
                res[(pi, item.Key)] = Deepest(item, links[pi], links[pi].For(item.Place, HandRoot(gear.Link, item.Bone)), AttachWorld(gear.Link, links[pi], lb, Vector3.Zero)).Depth;
            }
        });
        return new Dictionary<(int, string), float>(res);
    }

    /// Straight out from the body for a back or hip attach point, in rest model space: the model's back, level.
    static Vector3 Outward(PreviewModel m) => new(0, 0, -Front(m));

    /// +1 when the model faces +Z (its toes in front of its ankles), else −1.
    static float Front(PreviewModel m)
    {
        int toe = m.Bone("Toe_L"), ankle = m.Bone("Ankle_L");
        return toe >= 0 && ankle >= 0 && m.Bones[toe].BindWorld.Translation.Z < m.Bones[ankle].BindWorld.Translation.Z ? -1 : 1;
    }

    /// The move up or down that hangs the back's pieces as high against the shoulders as on Link. They hang from the upper
    /// back's joint, which sits anywhere between the waist and the neck in a file's own skeleton (one is 7 cm under her
    /// shoulders, Link's 14), so the shield covered the back of her head. Zero: nearly there (a body built a little
    /// differently keeps Link's own placement), or no shoulders.
    static Vector3 AtShoulders(PreviewModel model, int b, PreviewModel link, int lb)
    {
        static float? Over(PreviewModel m, int bone) => m.Bone("Arm_1_L") is >= 0 and var l && m.Bone("Arm_1_R") is >= 0 and var r
            ? m.Bones[bone].BindWorld.Translation.Y - (m.Bones[l].BindWorld.Translation.Y + m.Bones[r].BindWorld.Translation.Y) / 2 : null;
        return Over(link, lb) - Over(model, b) is { } up && MathF.Abs(up) is > SeatOff and <= Cap ? new(0, up, 0) : Vector3.Zero;
    }

    /// The move that puts a hand attach bone where Link's sits against his own fingers, in a pose where the hand
    /// holds it: the middle of the finger vertices in the posed wrist's frame, this hand's against Link's (the clip
    /// turns the wrist the same way on both). Null when either hand has too few finger vertices, or when the hand is
    /// not much bigger than Link's (its fingers spread at most 1.25 times his).
    static Vector3? Palm(PreviewModel model, Body body, PreviewModel link, Body lbody, string bone, int wrist, int lwrist)
    {
        if (wrist < 0 || lwrist < 0) return null;
        var mine = HandPoints(body, wrist); var his = HandPoints(lbody, lwrist);
        if (mine.Count < 20 || his.Count < 20) return null;
        var c = mine.Aggregate(Vector3.Zero, (a, x) => a + x) / mine.Count;
        var lc = his.Aggregate(Vector3.Zero, (a, x) => a + x) / his.Count;
        // only a hand much bigger than Link's moves the grip (it closes around it further out); one about his size or
        // smaller keeps Link's grip: nothing of it is inside the hand
        float r = MathF.Sqrt(mine.Average(x => Vector3.DistanceSquared(x, c))), lr = MathF.Sqrt(his.Average(x => Vector3.DistanceSquared(x, lc)));
        if (lr < 1e-4f || r / lr <= 1.25f) return null;
        // where the attach bone sits in each wrist's frame: this model's may have been moved already (a second fit)
        var w = (model.Bones[model.Bone(bone)].BindWorld * model.Bones[wrist].InverseBind).Translation;
        var g = (link.Bones[link.Bone(bone)].BindWorld * link.Bones[lwrist].InverseBind).Translation;
        return Vector3.TransformNormal(c - lc - (w - g), model.Bones[wrist].BindWorld);
    }

    /// The posed vertices whose strongest bone is under the wrist (the fingers), in the posed wrist's frame.
    static List<Vector3> HandPoints(Body body, int wrist)
    {
        var m = body.Model;
        var under = new bool[m.Bones.Count];
        for (int i = 0; i < under.Length; i++) for (int p = m.Bones[i].Parent; p >= 0; p = m.Bones[p].Parent) if (p == wrist) { under[i] = true; break; }
        var inv = Inverse(body.World[wrist]);
        var res = new List<Vector3>();
        for (int k = 0; k < m.Meshes.Count; k++)
        {
            if (!m.Meshes[k].Visible) continue;
            var own = body.Owner[k]; var pos = body.Pos[k];
            for (int v = 0; v < pos.Length; v++)
                if (own[v] >= 0 && under[own[v]] && !m.Bones[own[v]].Name.StartsWith("Weapon", StringComparison.Ordinal)) res.Add(Vector3.Transform(pos[v], inv));
        }
        return res;
    }

    /// "Back (Pod_A): sheath 4.1 cm, ..." lines for a report: the deepest per attach point and pose.
    public static IEnumerable<string> Describe(IEnumerable<Depth> depths) =>
        depths.GroupBy(d => d.Bone).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var w = g.OrderByDescending(d => d.Cm - d.LinkCm).First();
            return $"{EquipmentOffsets.PlainName(g.Key)}: deepest {w.Cm.ToString("0.0", CultureInfo.InvariantCulture)} cm ({w.Item}, {w.Pose}; Link {w.LinkCm.ToString("0.0", CultureInfo.InvariantCulture)} cm)";
        });
}
