using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Physics;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Swap;

/// Long hair over the stowed equipment of a playable character (adult Malon's ponytail, young Malon's long hair,
/// adult Zelda's): the hair is LAID over the shield, sheath and sword on Link's back (Pod_A) and collides with them,
/// so it rests on them as it rests on her back, and falls back onto her back when a piece is drawn or not carried.
/// It is not stretched over them: no particle is bound to Pod_A (1.5.3 did that; kept only as
/// <see cref="Version153"/> to measure against).
///
/// WHAT THE CODE DOES NOW (<see cref="FitRanges"/>), per hair mesh that is long hair (<see cref="BackHair"/>: a hair
/// mesh at least <see cref="LongHair"/> of the chest's height long with a particle down the back) and reaches a piece:
///  1. THE SHAPES. One capsule per piece under the game's own name for it (Collidable_Shield_Hylian / _Shield_Mirror /
///     _Shield_Deku / _Sheath_Master / _Sheath_Kokiri / _Sword_Master / _Sword_Kokiri), bound to Pod_A, which is
///     added to the hair's cloth skeleton when it isn't there (<see cref="ClothCollidables.AddBone"/>, as Link's hood
///     skeleton ends with it). A shield (<see cref="ShieldShape.HairFitted"/>, <see cref="ShieldByHair"/>): one capsule
///     along the shield's face through where THIS hair hangs, 6-25 cm in radius from how far to the side the hair
///     hangs; so the capsule is fitted again whenever the equipment moves, it does not ride rigidly with the bone.
///     The sheath: a capsule along it. The stowed sword: a capsule along the hilt and guard. Every shape is thinner
///     by how far the hair's particles sink into the skin at rest (<see cref="Sink"/>) and thicker by
///     <see cref="Clearance"/>. The player's ClothParam lists the names (<see cref="ListInPack"/>), as Link's does.
///  2. THE LAID REFERENCE POSE (<see cref="Lay"/>). The WHOLE hair's reference pose (where its local ranges are
///     centred) is laid over the pieces carried from the start with its links' lengths kept: out of the back and
///     down, the fixed roots where they are. Each particle keeps its own skin bones and weights
///     (<see cref="WriteReference"/>); the rest pose, the links and every body collidable stay the character's own.
///  3. THE RANGES. Each local range is the character's own plus <see cref="Settings.Grow"/> (0.5) of how far the
///     particle was laid from its rest, and at least the way to where the other shield this age carries would lay
///     it; so with a piece away the hair can fall most of the way back.
///  4. HAIR TOO SHORT TO GET OUT. A particle the laid pose leaves more than <see cref="Still"/> (5 mm) in a piece
///     doesn't collide with that piece (it would be pushed against its own links every frame).
///  5. A TIED END (<see cref="TiedEnds"/>: adult Malon's tuft under her hair band). Its particles are made no bigger
///     and no lighter than the hair at the tie, the bend links' stiffness rescaled so each is as stiff as it was
///     (<see cref="RescaleBendLinks"/>); links are added from the strip below the tie to the hair mass above it
///     (<see cref="TailStruts"/>: adult Malon 47); the strip gets <see cref="Settings.StripFree"/> (15 cm) more
///     range; and the strip's reference continues the laid mane's line (<see cref="ContinueLine"/>,
///     <see cref="Settings.StripLine"/> 1.0) instead of hanging plumb from the band. Nothing is locked.
/// Everything is counted from the rest pose and the character's own ranges (<see cref="HairFitStore"/> keeps them in
/// the mod: &lt;mod&gt;/.hair-over-equipment.json), so a fit made again changes nothing.
///
/// HOW THE GAME SWITCHES THE SHAPES (by disassembly of the unpacked main; not checked in a running game). Link's own
/// cloth has collidables of these names on Pod_A (his hood drapes over them) and his ClothParam lists them. The
/// game's code holds a table of twelve names (Sword_Biggoron, Sword_Biggoron_2, Sheath_Master, Sword_Master,
/// Sheath_Kokiri, Sword_Kokiri, Shield_Mirror, Shield_Hylian, Shield_2, Shield_Deku, HorseSaddle_L, HorseSaddle_R): per
/// simulation mesh it takes the FIRST collidable whose name is the piece's or ends with ":" + it, and sets its
/// enabled byte with the piece. So one shape per piece per mesh, and a shield has to be a capsule too (the game's
/// 171 cloth files hold capsules, spheres and planes only).
///
/// CONFIRMED IN GAME (adult Malon in a reference tunic mod; variants A-F, variant E the best, and these defaults write E's cloth byte for byte): the hair-fitted shield shape ("rests on shield more
/// naturally", "hair falls onto back correctly", "sword swings are clean"); the laid reference with ranges grown;
/// the tied end made as the tie with the struts and the strip's 15 cm (B "was better" than A without them); the
/// strip's reference continuing the mane's line (D "was better" than C without it).
/// ONLY CHOSEN, never varied in game: the values themselves (<see cref="Settings.Grow"/> 0.5 and
/// <see cref="Settings.StripFree"/> 0.15 m were the same in every variant; <see cref="Clearance"/>,
/// <see cref="Reach"/>, <see cref="LongHair"/>, <see cref="Gathered"/>, <see cref="Spread"/>, <see cref="Still"/>,
/// the 200 laying rounds). NOT JUDGED IN GAME at all: young Malon, adult Zelda and every other long-haired
/// character, an imported model, and the fit after the equipment was moved in the Position panel.
/// REJECTED IN GAME: the dome fitted to the shield's real face (<see cref="ShieldShape.FaceFitted"/>: "both tests
/// don't rest hair on back when shield is taken off back"); a rigid or locked tuft; everything below the tie on one
/// bone; removing the waist collisions.
/// THE APP'S SOLVER DISAGREED WITH THE GAME TWICE. GameCloth (one pass, no bend constraints) predicted that the
/// dome shape would fall back onto her back with the shield away (it did not, in game), and before that it showed
/// 1.5.3's anchored hair as acceptable. Its numbers compare one cloth with another; they are not the game's, and a
/// change here is settled by a test in the game, not by GameCloth.
///
/// TWO COLLIDABLES OF ONE NAME (open). A mod author's cloth can carry equipment collidables of its
/// own in the hair mesh's own list that the file's shared list doesn't hold (a reference mod:
/// Collidable_Shield_Hylian, _Shield_Mirror, _Sheath_Master, _Sword_Master, _Sword_Biggoron, _Sword_Biggoron_2 on
/// Spine_2). The app's readers go by the shared list, so the fit doesn't see them and ADDS its own of the same name
/// on Pod_A: the mesh then has two for four names. Variant E has exactly that and is the best, so it is left
/// as it is; the fit says so in its notes (<see cref="DoubledNames"/>, <see cref="Result.Doubled"/>). UNKNOWN: which
/// of the two the game switches with the piece. By the disassembly it is the first in the mesh's list (the author's,
/// at the lower index), which would leave the fit's shape on for good, yet in game E's hair fell back onto her back
/// with the shield away; nobody has checked which is true. Do not "clean this up" without a test in the game.
///
/// WHERE IT RUNS: as step 4 of the one "finish the player model" module (<see cref="PlayerFinish"/>, through
/// <see cref="Step"/>: one fit for every path, <see cref="FitFiles"/>), under one switch (<see cref="FitPolicy"/>:
/// StudioConfig.HairOverEquipment, then the command line's --no-hair-over-equip / --hair-over-equip):
///  * a player swap's write and the Position panel's save / undo / reset / auto-fit (ModelSwap's adapter; which
///    cloth: <see cref="SwapCloth"/>): the hair is fitted for where the equipment is now: from the plan's copy when
///    the mod's cloth is the swap's own, from the mod's own cloth and its kept ranges otherwise (<see cref="FromThePlan"/>);
///  * an import of a 3D file onto the player (ImportPipeline);
///  * a mod package's import (PlayerFit.ForVariant);
///  * a mod already in the library (<see cref="ApplyToMod"/>: the Mods tab's "Fit long hair over equipment" and the
///    command line's hair-fit).
/// Only the player's own cloth copy (Phive/Cloth/&lt;new model&gt;.…bphcl) is changed, never the character's NPC file
/// or the inventory player's copy. A .bphcl stays a raw Phive file.
public static class HairOverEquipment
{
    /// A shape in the attach bone's (Pod_A) space.
    public sealed record Shape(string Name, string Item, Vector3 Start, Vector3 End, float Radius)
    {
        /// A shield's shape: the face it stands for (null for the sheath and the sword, and for a shape read back
        /// from a file).
        public FaceOf? Face { get; init; }
    }

    /// A shield's real outer face in the attach bone's space, as its shape was fitted to it: its middle, its normal
    /// (out of the back), the fall line across it and the line across the back; its outline along those two (m from
    /// the middle); the radius its curve across the back was measured at (0: flat or hollow), the shape's crest
    /// line's place across the face, and how the real face lies against the shape's surface before the clearance
    /// (m: the most it stands out of it, and the 5th percentile and the median of how far it lies under it).
    public sealed record FaceOf(Vector3 Middle, Vector3 Normal, Vector3 Fall, Vector3 Across, float FallFrom, float FallTo, float AcrossFrom, float AcrossTo,
                                float Curve, float Crest, float StandsOut, float Under5, float UnderMedian)
    {
        /// Whether a point (bone space) with a radius is at the face: within its outline (grown by <paramref name="reach"/>)
        /// and no further out of it than its own radius and the reach.
        public bool At(Vector3 p, float radius, float reach)
        {
            var d = p - Middle;
            float f = Vector3.Dot(d, Fall), l = Vector3.Dot(d, Across), n = Vector3.Dot(d, Normal);
            return f > FallFrom - reach && f < FallTo + reach && l > AcrossFrom - reach && l < AcrossTo + reach && n - radius < reach && n > -0.35f;
        }
    }

    public sealed class Result
    {
        public byte[]? Cloth { get; set; }
        public List<Shape> Shapes { get; } = [];
        /// The hair meshes that got the shapes.
        public List<string> Meshes { get; } = [];
        public List<string> Notes { get; } = [];
        /// Per mesh, the most a particle's rest was lifted onto the shapes (m).
        public Dictionary<string, float> Lifted { get; } = new(StringComparer.Ordinal);
        /// Per mesh, the particles whose reference skin now follows Pod_A.
        public Dictionary<string, int> Anchored { get; } = new(StringComparer.Ordinal);
        /// How far the hair sinks into the body at rest (<see cref="Sink"/>), taken off every shape (m).
        public float Sink { get; set; }
        /// Per mesh, how far the equipment moves each particle's resting place (m; <see cref="Settle"/>): what its
        /// local range was widened by.
        public Dictionary<string, float[]> Moved { get; } = new(StringComparer.Ordinal);
        /// Per mesh, how much each particle's local range was grown (m).
        public Dictionary<string, float[]> Grown { get; } = new(StringComparer.Ordinal);
        /// Per mesh, how many particle-piece pairs don't collide because the laid pose leaves the particle in the piece.
        public Dictionary<string, int> Exempt { get; } = new(StringComparer.Ordinal);
        /// Per mesh, how deep the laid pose still is in a shape at most (m): hair too short to get out (at its roots).
        public Dictionary<string, float> StillIn { get; } = new(StringComparer.Ordinal);
        /// Per mesh, how deep the laid pose leaves a particle in a shape it COLLIDES with at most (m): never more than
        /// <see cref="Stuck"/> (a particle left deeper in a piece doesn't collide with that piece: <see cref="Exempt"/>).
        public Dictionary<string, float> StillInColliding { get; } = new(StringComparer.Ordinal);
        /// Per mesh, the most a link is off its rest length in the settled pose (a share: 0.01 = 1%).
        public Dictionary<string, float> SettleStretch { get; } = new(StringComparer.Ordinal);
        /// Per mesh, the local ranges (in the file's order) as the character's own cloth had them, before any widening:
        /// what a later fit starts from (<see cref="HairFitStore"/> keeps them in the mod).
        public Dictionary<string, float[]> OwnRanges { get; } = new(StringComparer.Ordinal);
        /// Per mesh, the tied ends found (<see cref="TiedEnds"/>) and what was done to each.
        public Dictionary<string, List<string>> Tied { get; } = new(StringComparer.Ordinal);
        /// Per mesh with a tied end and <see cref="Settings.StripLine"/> on (<see cref="ContinueLine"/>).
        public Dictionary<string, LineOf> Line { get; } = new(StringComparer.Ordinal);
        /// Per fitted mesh, the piece names its own collidable list now holds twice, with the bones
        /// (<see cref="DoubledNames"/>): a mod author's own equipment shapes beside the fit's.
        public Dictionary<string, List<string>> Doubled { get; } = new(StringComparer.Ordinal);
    }

    /// What <see cref="ContinueLine"/> did to a tied strip's reference pose: the angle (degrees) between the strip's
    /// line and the laid mane's line before and after, the strip's and the mane's angle from straight down, how far
    /// the strip's end moved (m), how much deeper than the laid pose the turned strip was in a shape or body collidable before
    /// the push out and is after it (m; at most), and the most a link among the strip's own particles is off its rest length after (a share).
    public sealed record LineOf(float Before, float After, float DownBefore, float DownAfter, float ManeDown, float EndMoved, float DepthBefore, float DepthAfter, float StripLinksOff);

    /// What the fit does besides adding the shapes. The defaults are variant E's (the best version in game); they write E's cloth byte for byte.
    /// <param name="Anchor">1.5.3's way (kept to measure against): the particles under a piece get their reference
    /// moved straight out onto it and bound to Pod_A; nothing else moves, so the hair between is stretched</param>
    /// <param name="Ranges">the local ranges grow (by <paramref name="Grow"/> of the laying, and for the other shield)</param>
    /// <param name="TiedEnd">a tied end below a band follows the tail above it (<see cref="TiedEnds"/>);
    /// <paramref name="TiedRadius"/> and <paramref name="TiedMass"/>: its particles no bigger / no lighter than at the tie</param>
    /// <param name="Lay">the whole hair's reference pose is laid over the pieces (<see cref="HairOverEquipment.Lay"/>)</param>
    /// <param name="Grow">the share of each particle's laying its local range grows by: 0 = the hair keeps its own play
    /// round the laid pose (and stands off the back by the laying less its range when a piece is drawn), 1 = it can
    /// fall all the way back. 0.5: CHOSEN, and the value in every variant judged; never varied in game</param>
    /// <param name="Struts">a tied end is tied to the hair mass above its band (<see cref="TailStruts"/>: links added
    /// to the file). On: confirmed in game (variant B with them was better than A without)</param>
    /// <param name="StripFree">the strip below the band gets this much more range (m). 0.15: B's value, a guess that
    /// was never tuned; confirmed in game only together with the struts</param>
    /// <param name="ShieldFit">which shield shape, and the fit made with it. <see cref="ShieldShape.HairFitted"/>:
    /// confirmed in game (B, E: the hair falls back onto her back when the shield is away)</param>
    /// <param name="StripLine">the tied strip's REFERENCE pose continues the laid mane's line instead of hanging plumb
    /// from the band (<see cref="ContinueLine"/>): 0 = as laid (plumb), 1 = fully in the line of the last wide rows of
    /// the laid mane. 1: confirmed in game (D "was better" than C; E has it). Ranges, struts and collisions unchanged</param>
    public sealed record Settings(bool Anchor = false, bool Ranges = true, bool TiedEnd = true, bool TiedRadius = true, bool TiedMass = true, bool Lay = true, float Grow = 0.5f, bool Struts = true, float StripFree = 0.15f, ShieldShape ShieldFit = ShieldShape.HairFitted, float StripLine = 1f)
    {
        /// The shield's shape is the dome fitted to its real face (rejected in game).
        public bool FaceShape => ShieldFit == ShieldShape.FaceFitted;
        /// A particle the laid pose leaves deeper than this in a piece doesn't collide with it (m): 5 mm
        /// (<see cref="Still"/>) with the hair-fitted shape, <see cref="Stuck"/> with the dome.
        public float StuckDepth => FaceShape ? Stuck : Still;
        /// The rounds of the laying: 200 with the hair-fitted shape, 1000 with the dome.
        internal int LayingRounds => FaceShape ? LayRounds : SettleRounds;
        /// How far toward the body from a shape's axis the laying pushes out from at most (m): no limit (always the
        /// two radii) with the hair-fitted shape, <see cref="OutBias"/> with the dome.
        internal float LayingOutBias => FaceShape ? OutBias : float.MaxValue;
        /// Hair too short to get out of a piece keeps its own range round the laid pose (with the dome only; it is
        /// what kept the hair off her back in variants C and D).
        internal bool HoldsStuck => FaceShape;
    }

    /// The shield's collision shape (and the fit made with it). The cloth format has capsules, spheres and planes only.
    public enum ShieldShape
    {
        /// The app's shape (variants B and E; confirmed in game): one capsule per shield along the face
        /// through where the hair hangs, 6-25 cm in radius from how far to the side the hair hangs
        /// (<see cref="ShieldByHair"/>), every shape thinner by the hair's sink into the skin (<see cref="Sink"/>); laid
        /// in 200 rounds, pushed out from a point both radii toward the body; a particle left more than 5 mm in a
        /// piece doesn't collide with it.
        HairFitted,
        /// REJECTED IN GAME (variants C and D): the hair did not fall back with the shield away. Kept
        /// only to measure against; nothing in the app uses it. A dome fitted to the shield's real face, 48-60 cm in
        /// radius (<see cref="Shield"/>), every shape thinner by the drawn hair's <see cref="Standoff"/>; laid in
        /// 1000 rounds; <see cref="Stuck"/> 4 cm; hair too short to get out keeps its own range.
        FaceFitted,
    }

    /// 1.5.3's fit, for the before numbers.
    public static readonly Settings Version153 = new(Anchor: true, Ranges: false, TiedEnd: false, Struts: false, StripFree: 0, ShieldFit: ShieldShape.HairFitted, StripLine: 0);

    /// How far a shield's shape may lie under the real face at the rim where its ends are (m): its ends are that
    /// far inside the rim (the round end leaves the face there).
    public const float Dip = 0.015f;
    /// A shield's shape is no flatter than this radius (m): a flat face gets it. The shape reaches a radius past
    /// its ends and to its sides, so a flatter one would hold hair off the body far from the shield (CHOSEN; Link's
    /// own shield shapes: 28-45 cm).
    public const float FlattestRadius = 0.60f;
    /// ... and no rounder than this (m).
    public const float RoundestRadius = 0.20f;
    /// The share of the real face (its outer side, in 2 cm cells) the shape's surface lies on or over before the
    /// clearance: the rest (a boss, a raised rim) may stand out of it (CHOSEN).
    public const float Covered = 0.95f;
    /// A hair particle this close to a shape at rest (past both radii) reaches it (m).
    public const float Reach = 0.05f;
    /// Every shape is this much thicker than the piece (m): the hair's drawn strands stand off its particles (and
    /// turn with the triangles that carry them as the hair bends over a piece), so a shape only as thick as the
    /// piece leaves the inner strands in it.
    public const float Clearance = 0.02f;
    /// Long hair is at least this share of the chest's height long (adult Malon's ponytail: 1.0, young Malon's: 0.9,
    /// adult Zelda's layers: 0.55-0.65; Saria's fringes and bob much less).
    public const float LongHair = 0.3f;
    /// The thinnest shape (m).
    const float MinRadius = 0.01f;
    /// The stowed sword's hilt capsule is at most this thick (m): the guard's wings stand out of it.
    const float HiltRadius = 0.05f;
    /// Pieces on the back, and the collidable name each takes (from its game actor).
    static readonly string[] Back = ["shield_back", "shield_back_other", "sheath", "sword_back"];

    // ------------------------------------------------------------------ which file

    /// The player's own cloth copy in a plan: Phive/Cloth/&lt;new model&gt;(_n).…bphcl, not the inventory player's
    /// (_Inventory) and not a file named after the character (the NPC's own). Null when the plan writes none.
    public static string? PlayerCloth(SwapPlan plan) =>
        plan.Files.Where(f => f.Source is SwapSource.Built && ClothNameOf(f.RomfsPath) is { } n && (n == plan.Fmdb || n.StartsWith(plan.Fmdb + "_", StringComparison.Ordinal)) && !n.EndsWith("_Inventory", StringComparison.Ordinal))
                  .Select(f => f.RomfsPath).OrderBy(p => p.Length).FirstOrDefault();

    static string? ClothNameOf(string romfsPath)
    {
        var p = romfsPath.Replace('\\', '/');
        if (!p.StartsWith("Phive/Cloth/", StringComparison.Ordinal) || !p.EndsWith(ClothTransplant.ClothSuffix, StringComparison.Ordinal)) return null;
        return p["Phive/Cloth/".Length..^ClothTransplant.ClothSuffix.Length];
    }

    // ------------------------------------------------------------------ the shapes

    /// The game's collidable name for a piece: Weapon_Shield_Hylian -> Collidable_Shield_Hylian; the sheath takes its
    /// sword's (Weapon_Sword_Master -> Collidable_Sheath_Master).
    public static string? NameOf(EquipmentFit.Item item, EquipmentFit.Gear gear)
    {
        if (item.Key == "sheath")
            return gear.Items.FirstOrDefault(i => i.Key == "sword_back")?.Actor is { } sw && sw.StartsWith("Weapon_Sword_", StringComparison.Ordinal) ? "Collidable_Sheath_" + sw["Weapon_Sword_".Length..] : null;
        return item.Actor is { } a && a.StartsWith("Weapon_", StringComparison.Ordinal) ? "Collidable_" + a["Weapon_".Length..] : null;
    }

    /// The shapes for the pieces on <paramref name="bone"/> (Pod_A), in its space. <paramref name="hair"/> are the
    /// hair's rest particles (model space, radius) that hang over the back: a shield's capsule follows them.
    /// <param name="sink">how far the hair's particles sink into the body at rest (their radius past their distance from
    /// the skin, <see cref="Sink"/>): every shape is that much thinner, so the hair rests on a piece as it rests on her back</param>
    /// <param name="face">false (the app's way): a shield is a capsule through where the hair hangs
    /// (<see cref="ShieldByHair"/>); true: the dome fitted to its real face (<see cref="Shield"/>, rejected in game)</param>
    public static List<Shape> Shapes(PreviewModel model, EquipmentFit.Gear gear, IReadOnlyList<(Vector3 P, float R)> hair, string bone = "Pod_A", float sink = 0, bool face = false)
    {
        var res = new List<Shape>();
        int b = model.Bone(bone);
        if (b < 0) return res;
        var bind = model.Bones[b].BindWorld;
        Matrix4x4.Invert(bind, out var toBone);
        var outward = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0, 0, -Front(model)), toBone));
        var down = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitY, toBone));
        var hp = hair.Select(h => (P: Vector3.Transform(h.P, toBone), h.R)).ToList();
        Shape? sheath = null;
        foreach (var key in Back)
        {
            var item = gear.Items.FirstOrDefault(i => i.Key == key && i.Bone == bone);
            if (item == null || NameOf(item, gear) is not { } name) continue;
            var pts = Points(item);
            if (pts.Count < 8) continue;
            Shape? s = key switch
            {
                "shield_back" or "shield_back_other" => face ? Shield(name, item.Words, Triangles(item), outward, down) : ShieldByHair(name, item.Words, pts, outward, down, hp),
                "sheath" => sheath = Rod(name, item.Words, pts, 0.95f),
                _ => Hilt(name, item.Words, pts, sheath),
            };
            if (s != null) res.Add(s with { Radius = Math.Max(MinRadius, s.Radius - sink + Clearance) });
        }
        return res;
    }

    /// An item's vertices in the attach bone's space (item vertex * its offset).
    static List<Vector3> Points(EquipmentFit.Item item)
    {
        var res = new List<Vector3>();
        foreach (var me in item.Model.Meshes)
        {
            if (!me.Visible) continue;
            foreach (var i in me.Indices.Distinct()) res.Add(Vector3.Transform(me.Positions[i], item.Offset));
        }
        return res;
    }

    /// An item's real mesh as triangles in the attach bone's space (item vertex * its offset).
    public static List<(Vector3 A, Vector3 B, Vector3 C)> Triangles(EquipmentFit.Item item)
    {
        var res = new List<(Vector3, Vector3, Vector3)>();
        foreach (var me in item.Model.Meshes)
        {
            if (!me.Visible) continue;
            for (int k = 0; k + 2 < me.Indices.Length; k += 3)
                res.Add((Vector3.Transform(me.Positions[me.Indices[k]], item.Offset), Vector3.Transform(me.Positions[me.Indices[k + 1]], item.Offset), Vector3.Transform(me.Positions[me.Indices[k + 2]], item.Offset)));
        }
        return res;
    }

    static float Front(PreviewModel m)
    {
        int toe = m.Bone("Toe_L"), ankle = m.Bone("Ankle_L");
        return toe >= 0 && ankle >= 0 && m.Bones[toe].BindWorld.Translation.Z < m.Bones[ankle].BindWorld.Translation.Z ? -1 : 1;
    }

    /// REJECTED IN GAME (<see cref="ShieldShape.FaceFitted"/>: the hair did not fall back with the shield away); kept
    /// to measure against. The shield's shape, from the shield's real mesh alone (so it is the same wherever the hair hangs, and moves
    /// exactly with the attach bone). The cloth format has no plate: the game's files use capsules, spheres and
    /// planes only, and Link's own shield shapes are short capsules 28-45 cm in radius whose surface is a dome over
    /// the face. This one is that dome fitted to the real face:
    ///  * the face: the mesh's outer side (out of the back) as a height map in 2 cm cells over its two wide axes
    ///    (the fall line: straight down, projected on the face; and the line across the back);
    ///  * the radius: the face's own curve across the back (a parabola through the middle 60% of its height and the
    ///    middle 80% of its width), held to <see cref="RoundestRadius"/>..<see cref="FlattestRadius"/> (a flat or
    ///    hollow face gets the flattest); the crest line where the face's own crest is (the middle half of its width);
    ///  * the crest line along the fall: a straight line fitted to the face with its curve taken out, raised until
    ///    <see cref="Covered"/> of the face's cells are on or under the surface (a boss or a raised rim may stand out);
    ///  * the ends: inside the rim by as much as lets the round end drop <see cref="Dip"/> under the face at the rim.
    /// Past the rim the surface falls away from the face's plane (by the distance squared over twice the radius):
    /// hair to the side of the shield or below it is held off the body less and less, and not at all a radius away.
    static Shape? Shield(string name, string words, List<(Vector3 A, Vector3 B, Vector3 C)> tris, Vector3 outward, Vector3 down)
    {
        const float cell = 0.02f;
        // the surface sampled every 1.5 cm or closer
        var pts = new List<Vector3>();
        foreach (var (a, b, c2) in tris)
        {
            float edge = Math.Max(Vector3.Distance(a, b), Math.Max(Vector3.Distance(b, c2), Vector3.Distance(c2, a)));
            int steps = Math.Clamp((int)MathF.Ceiling(edge / 0.015f), 1, 40);
            for (int i = 0; i <= steps; i++)
                for (int j = 0; i + j <= steps; j++)
                    pts.Add(a + (b - a) * (i / (float)steps) + (c2 - a) * (j / (float)steps));
        }
        if (pts.Count < 8) return null;
        var (c, ax) = Pca(pts);
        var n = ax[2];
        if (Vector3.Dot(n, outward) < 0) n = -n;
        var f = down - n * Vector3.Dot(down, n);
        if (f.LengthSquared() < 1e-6f) f = ax[0];
        f = Vector3.Normalize(f);
        var l = Vector3.Cross(n, f);
        float F(Vector3 p) => Vector3.Dot(p - c, f);
        float L(Vector3 p) => Vector3.Dot(p - c, l);
        float lmin = pts.Min(L), lmax = pts.Max(L), fmin = pts.Min(F), fmax = pts.Max(F);
        float width = lmax - lmin, height = fmax - fmin, lmid = (lmin + lmax) / 2;
        // the outer face: the highest point in each cell
        var top = new Dictionary<(int F, int L), float>();
        foreach (var p in pts)
        {
            var key = ((int)MathF.Floor(F(p) / cell), (int)MathF.Floor(L(p) / cell));
            float h = Vector3.Dot(p - c, n);
            if (!top.TryGetValue(key, out float was) || h > was) top[key] = h;
        }
        var cells = top.Select(kv => (F: (kv.Key.F + 0.5f) * cell, L: (kv.Key.L + 0.5f) * cell, N: kv.Value)).ToList();
        // its curve across the back: h = a0 + a1 L + a2 L^2, through the middle of the face
        float R = FlattestRadius, l0 = lmid, curve = 0;
        var mid = cells.Where(x => x.F > fmin + 0.2f * height && x.F < fmax - 0.2f * height && x.L > lmin + 0.1f * width && x.L < lmax - 0.1f * width)
                       .GroupBy(x => x.L).Select(g => (X: (double)g.Key - lmid, Y: g.Average(x => (double)x.N))).ToList();
        if (mid.Count >= 5 && Parabola(mid) is (double a0, double a1, double a2) && a2 < -1e-4)
        {
            curve = (float)(-1 / (2 * a2));
            R = Math.Clamp(curve, RoundestRadius, FlattestRadius);
            l0 = Math.Clamp(lmid + (float)(-a1 / (2 * a2)), lmid - 0.25f * width, lmid + 0.25f * width);
        }
        // the crest line along the fall: the face with the curve taken out, a line through it, raised to cover it
        var flat = cells.Where(x => MathF.Abs(x.L - l0) < 0.4f * width && x.F > fmin + 0.05f * height && x.F < fmax - 0.05f * height)
                        .Select(x => (x.F, N: x.N + (x.L - l0) * (x.L - l0) / (2 * R))).ToList();
        if (flat.Count < 3) return null;
        float mf = flat.Average(x => x.F), mn = flat.Average(x => x.N);
        float sff = flat.Sum(x => (x.F - mf) * (x.F - mf));
        float slope = sff > 1e-8f ? flat.Sum(x => (x.F - mf) * (x.N - mn)) / sff : 0;
        float at0 = mn - slope * mf;
        var over = flat.Select(x => x.N - (at0 + slope * x.F)).Order().ToList();
        at0 += over[Math.Clamp((int)(over.Count * Covered), 0, over.Count - 1)];
        var along = Vector3.Normalize(f + n * slope);
        var inward = Vector3.Normalize(Vector3.Cross(along, l));
        if (Vector3.Dot(inward, n) > 0) inward = -inward;
        float e = Math.Min(MathF.Sqrt(2 * R * Dip), Math.Max(0, height / 2 - 0.01f));
        var crest = c + l * l0 + n * at0;
        float k = MathF.Sqrt(1 + slope * slope);   // F measured along f; the line runs along f + n slope
        Vector3 start = crest + along * ((fmin + e) * k) + inward * R, end = crest + along * ((fmax - e) * k) + inward * R;
        // how the real face lies against the surface (every cell of it)
        var under = cells.Select(x => R - Distance(c + f * x.F + l * x.L + n * x.N, start, end)).Order().ToList();
        return new Shape(name, words, start, end, R)
        {
            Face = new FaceOf(c, n, f, l, fmin, fmax, lmin, lmax, curve, l0, -under[0], under[(int)(under.Count * 0.05f)], under[under.Count / 2]),
        };
    }

    /// The parabola y = a0 + a1 x + a2 x^2 nearest a set of points (least squares).
    static (double A0, double A1, double A2)? Parabola(IReadOnlyList<(double X, double Y)> pts)
    {
        double s0 = pts.Count, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var (x, y) in pts) { s1 += x; s2 += x * x; s3 += x * x * x; s4 += x * x * x * x; t0 += y; t1 += x * y; t2 += x * x * y; }
        double det = s0 * (s2 * s4 - s3 * s3) - s1 * (s1 * s4 - s3 * s2) + s2 * (s1 * s3 - s2 * s2);
        if (Math.Abs(det) < 1e-18) return null;
        double a0 = (t0 * (s2 * s4 - s3 * s3) - s1 * (t1 * s4 - s3 * t2) + s2 * (t1 * s3 - s2 * t2)) / det;
        double a1 = (s0 * (t1 * s4 - t2 * s3) - t0 * (s1 * s4 - s3 * s2) + s2 * (s1 * t2 - s2 * t1)) / det;
        double a2 = (s0 * (s2 * t2 - s3 * t1) - s1 * (s1 * t2 - s2 * t1) + t0 * (s1 * s3 - s2 * s2)) / det;
        return (a0, a1, a2);
    }

    /// The shield's capsule (<see cref="ShieldShape.HairFitted"/>, the app's shape; 1.5.3's was the same): along the
    /// face in the direction the hair falls (projected on the face), at the hair's own place across the face, its
    /// crest on the outer face's highest point, its radius from how far to the side the hair hangs (at most 25 cm).
    /// It is fitted to where the hair hangs, so it changes with the equipment's place and with the hair.
    static Shape? ShieldByHair(string name, string words, List<Vector3> pts, Vector3 outward, Vector3 down, List<(Vector3 P, float R)> hair)
    {
        var (c, ax) = Pca(pts);
        var n = ax[2];
        if (Vector3.Dot(n, outward) < 0) n = -n;
        float hOut = pts.Max(p => Vector3.Dot(p - c, n));
        var f = down - n * Vector3.Dot(down, n);
        if (f.LengthSquared() < 1e-6f) f = ax[0];
        f = Vector3.Normalize(f);
        var l = Vector3.Cross(n, f);
        float F(Vector3 p) => Vector3.Dot(p - c, f);
        float L(Vector3 p) => Vector3.Dot(p - c, l);
        float lmin = pts.Min(L), lmax = pts.Max(L), fmin = pts.Min(F), fmax = pts.Max(F);
        // the hair over it: within its outline (10 cm round it) and not far off its face
        var inside = hair.Where(h => F(h.P) > fmin - 0.10f && F(h.P) < fmax + 0.10f && L(h.P) > lmin - 0.10f && L(h.P) < lmax + 0.10f).ToList();
        var over = inside.Where(h => Vector3.Dot(h.P - c, n) > hOut - 0.15f && Vector3.Dot(h.P - c, n) < hOut + 0.25f).ToList();
        if (over.Count == 0) over = inside;
        if (over.Count == 0) return null;
        float l0 = Math.Clamp(over.Average(h => L(h.P)), lmin + 0.02f, lmax - 0.02f);
        float a = Math.Clamp(over.Max(h => MathF.Abs(L(h.P) - l0)), 0.04f, Math.Max(0.04f, (lmax - lmin) / 2));
        float R = Math.Clamp(a * a / (2 * Dip), 0.06f, 0.25f);
        // the strip of the shield under the hair: its outer face along the fall (the highest point in each 2 cm step),
        // a line laid on it (fitted, then raised onto its highest point: the hair never dips under the face along the
        // strip), its ends kept inside the rim
        var strip = pts.Where(p => MathF.Abs(L(p) - l0) < 0.04f).ToList();
        if (strip.Count < 3) strip = pts;
        float f0 = strip.Min(F), f1 = strip.Max(F);
        var face = strip.GroupBy(p => (int)MathF.Floor(F(p) / 0.02f)).Select(g => (F: g.Average(F), N: g.Max(p => Vector3.Dot(p - c, n)))).ToList();
        float slope = 0, at0 = face.Max(x => x.N);
        if (face.Count >= 2)
        {
            float mf = face.Average(x => x.F), mn = face.Average(x => x.N);
            float sff = face.Sum(x => (x.F - mf) * (x.F - mf));
            slope = sff > 1e-8f ? face.Sum(x => (x.F - mf) * (x.N - mn)) / sff : 0;
            at0 = mn - slope * mf;
            at0 += face.Max(x => x.N - (at0 + slope * x.F));
        }
        // the crest line: along the face's own tilt; the axis R in from it
        var along = Vector3.Normalize(f + n * slope);
        var inward = Vector3.Normalize(Vector3.Cross(along, l));
        if (Vector3.Dot(inward, n) > 0) inward = -inward;
        float e = Math.Min(MathF.Sqrt(2 * R * Dip), Math.Max(0, (f1 - f0) / 2 - 0.01f));
        var crest = c + l * l0 + n * at0;
        float k = MathF.Sqrt(1 + slope * slope);   // F measured along f; the line runs along f + n slope
        return new Shape(name, words, crest + along * ((f0 + e) * k) + inward * R, crest + along * ((f1 - e) * k) + inward * R, R);
    }

    /// A long piece's capsule (the sheath): along its longest axis through its middle, the radius the given share
    /// of its points lie within.
    static Shape? Rod(string name, string words, List<Vector3> pts, float share)
    {
        var (c, ax) = Pca(pts);
        var u = ax[0];
        float u0 = pts.Min(p => Vector3.Dot(p - c, u)), u1 = pts.Max(p => Vector3.Dot(p - c, u));
        var radial = pts.Select(p => { var d = p - c; return (d - u * Vector3.Dot(d, u)).Length(); }).Order().ToList();
        float r = Math.Max(0.008f, radial[Math.Clamp((int)(radial.Count * share), 0, radial.Count - 1)]);
        if (u1 - u0 <= 2 * r) return new Shape(name, words, c, c, Math.Max(r, (u1 - u0) / 2));
        return new Shape(name, words, c + u * (u0 + r), c + u * (u1 - r), r);
    }

    /// The stowed sword's capsule: the part of it out of the sheath (hilt and guard).
    static Shape? Hilt(string name, string words, List<Vector3> pts, Shape? sheath)
    {
        var outside = sheath == null ? pts : pts.Where(p => Distance(p, sheath.Start, sheath.End) > sheath.Radius + 0.005f).ToList();
        if (outside.Count < 8) return null;
        var r = Rod(name, words, outside, 0.75f);
        return r == null ? null : r with { Radius = Math.Min(r.Radius, HiltRadius) };
    }

    internal static float Distance(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a; float L = ab.LengthSquared();
        var q = L < 1e-12f ? a : a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / L, 0, 1);
        return Vector3.Distance(p, q);
    }

    /// Centre and principal axes (largest spread first) of a point set.
    static (Vector3 C, Vector3[] Axes) Pca(List<Vector3> pts)
    {
        var c = pts.Aggregate(Vector3.Zero, (a, p) => a + p) / pts.Count;
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var p in pts) { var d = p - c; xx += d.X * d.X; xy += d.X * d.Y; xz += d.X * d.Z; yy += d.Y * d.Y; yz += d.Y * d.Z; zz += d.Z * d.Z; }
        var a = new double[3, 3] { { xx, xy, xz }, { xy, yy, yz }, { xz, yz, zz } };
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 50; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (off < 1e-15) break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-18) continue;
                    double th = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(th == 0 ? 1 : th) / (Math.Abs(th) + Math.Sqrt(th * th + 1));
                    double cs = 1 / Math.Sqrt(t * t + 1), sn = t * cs;
                    for (int k = 0; k < 3; k++) { double akp = a[k, p], akq = a[k, q]; a[k, p] = cs * akp - sn * akq; a[k, q] = sn * akp + cs * akq; }
                    for (int k = 0; k < 3; k++) { double apk = a[p, k], aqk = a[q, k]; a[p, k] = cs * apk - sn * aqk; a[q, k] = sn * apk + cs * aqk; }
                    for (int k = 0; k < 3; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = cs * vkp - sn * vkq; v[k, q] = sn * vkp + cs * vkq; }
                }
        }
        var order = new[] { 0, 1, 2 }.OrderByDescending(i => a[i, i]).ToArray();
        var axes = order.Select(i => Vector3.Normalize(new Vector3((float)v[0, i], (float)v[1, i], (float)v[2, i]))).ToArray();
        return (c, axes);
    }

    /// How far the hair's particles sink into the body at rest: the median of each particle's radius past its distance
    /// from the skin (the game's hair particles are bigger than the gap they hang at; its body collidables sit inside
    /// the body by about as much). Held to -5..+8 cm.
    public static float Sink(PreviewModel model, IReadOnlyList<(Vector3 P, float R)> hair)
    {
        if (hair.Count == 0) return 0;
        var skin = new List<Vector3>();
        foreach (var me in model.Meshes)
        {
            if (!me.Visible || model.Materials[me.Material].Name.Contains("Hair", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var i in me.Indices.Distinct()) skin.Add(me.Positions[i]);
        }
        if (skin.Count == 0) return 0;
        var s = hair.Select(h => h.R - MathF.Sqrt(skin.Min(v => Vector3.DistanceSquared(v, h.P)))).Order().ToList();
        return Math.Clamp(s[s.Count / 2], -0.05f, 0.08f);
    }

    /// How far the hair's particles reach toward the body past the hair that is drawn (m): the median, over the long
    /// back hair's colliding particles, of the particle's radius less how far the drawn hair around it (the vertices
    /// of the model that follow the bones this cloth writes, within 6 cm of the particle across and along the back)
    /// lies toward the body from the particle's centre (its 90th percentile). The game rests a particle's ball on a
    /// shape, a radius away; what is seen resting is the drawn hair's inner side. Every shape is made this much
    /// thinner, so the drawn hair's inner side comes to rest a <see cref="Clearance"/> off the real piece, whatever
    /// the character's particle sizes are (young Malon: 1-5 cm balls, the drawn hair on the body's side of them;
    /// Zelda: 7-15 cm balls round thin layers). Held to -5..+12 cm.
    public static float Standoff(PreviewModel model, IEnumerable<GameCloth.Mesh> meshes)
    {
        float front = Front(model);
        var vals = new List<float>();
        foreach (var m in meshes)
        {
            var bones = m.BoneTriangles.Select(t => model.Bone(t.Bone)).Where(i => i >= 0).ToHashSet();
            if (bones.Count == 0) continue;
            var drawn = new List<Vector3>();
            foreach (var me in model.Meshes)
            {
                if (!me.Visible) continue;
                foreach (int v in me.Indices.Select(i => (int)i).Distinct())
                {
                    int best = -1; float w = 0;
                    for (int k = 0; k < me.Influences; k++) if (me.Weights[v * me.Influences + k] > w) { w = me.Weights[v * me.Influences + k]; best = me.Bones[v * me.Influences + k]; }
                    if (bones.Contains(best)) drawn.Add(me.Positions[v]);
                }
            }
            if (drawn.Count == 0) continue;
            for (int i = 0; i < m.Rest.Length; i++)
            {
                if (m.Fixed[i] || m.Masks[i] == 0) continue;
                var p = m.Rest[i];
                var inner = drawn.Where(v => (v.X - p.X) * (v.X - p.X) + (v.Y - p.Y) * (v.Y - p.Y) < 0.06f * 0.06f).Select(v => (v.Z - p.Z) * front).Order().ToList();
                if (inner.Count < 3) continue;
                vals.Add(m.Radius[i] - Math.Max(0, inner[(int)(inner.Count * 0.9f)]));
            }
        }
        if (vals.Count == 0) return 0;
        vals.Sort();
        return Math.Clamp(vals[vals.Count / 2], -0.05f, 0.12f);
    }

    /// One of the game's names for a piece on the back (Collidable_Shield_*, _Sheath_*, _Sword_*).
    public static bool IsPieceName(string name) =>
        name.StartsWith("Collidable_Shield_", StringComparison.Ordinal) || name.StartsWith("Collidable_Sheath_", StringComparison.Ordinal) || name.StartsWith("Collidable_Sword_", StringComparison.Ordinal);

    // ------------------------------------------------------------------ which hair

    /// Whether a mesh holds hair: by its name, or because the caller says so (<paramref name="named"/>: an import's own
    /// hair moved onto a strand with another name).
    static bool IsHair(GameCloth.Mesh m, IReadOnlySet<string>? named) => ModelSwap.ClothKind(m.Name) == "hair" || named?.Contains(m.Name) == true;

    /// The long hair of a cloth file: hair meshes (<see cref="ModelSwap.ClothKind"/>) at least <see cref="LongHair"/>
    /// long (top to bottom at rest, against the chest's height) with a particle hanging down the back at rest (below the
    /// chest bone Spine_2, behind the spine), and, given <paramref name="shapes"/>, one of those within reach of a
    /// shape. Hair ending at the neck or the shoulders (Saria's bob and fringes, side locks) isn't long hair.
    public static IEnumerable<string> BackHair(GameCloth gc, PreviewModel model, IReadOnlyList<Shape>? shapes = null, string bone = "Pod_A", IReadOnlySet<string>? hairMeshes = null)
    {
        int b = model.Bone(bone), chest = model.Bone("Spine_2");
        var bind = b >= 0 ? model.Bones[b].BindWorld : Matrix4x4.Identity;
        Matrix4x4.Invert(bind, out var toBone);
        float front = Front(model);
        float chestY = chest >= 0 ? model.Bones[chest].BindWorld.Translation.Y : float.MaxValue;
        foreach (var m in gc.Meshes)
        {
            if (!IsHair(m, hairMeshes) || m.Rest.Length == 0) continue;
            if (m.Rest.Max(p => p.Y) - m.Rest.Min(p => p.Y) < LongHair * chestY) continue;
            bool reaches = false;
            for (int i = 0; i < m.Rest.Length && !reaches; i++)
            {
                if (m.Fixed[i] || m.Rest[i].Y >= chestY || m.Rest[i].Z * front >= 0) continue;
                if (shapes == null) { reaches = true; continue; }
                // a shield's shape is a wide dome that reaches far past the shield: the hair reaches the shield when it
                // is at its real face
                foreach (var s in shapes)
                    if (Distance(m.Rest[i], Vector3.Transform(s.Start, bind), Vector3.Transform(s.End, bind)) < s.Radius + m.Radius[i] + Reach
                        && (s.Face == null || s.Face.At(Vector3.Transform(m.Rest[i], toBone), m.Radius[i], Reach))) { reaches = true; break; }
            }
            if (reaches) yield return m.Name;
        }
    }

    // ------------------------------------------------------------------ the cloth

    /// The player's cloth with the back pieces added to its hair, or <see cref="Result.Cloth"/> null when nothing
    /// changes (no hair reaches them, or it already has them as they would be written).
    /// <param name="own">the local ranges of the character's own cloth by mesh (<see cref="Result.OwnRanges"/> of the
    /// first fit of this file, kept by <see cref="HairFitStore"/>); null: the file's ranges are its own (a cloth never
    /// fitted, or one made again from the character's)</param>
    public static Result Fit(byte[] cloth, PreviewModel model, EquipmentFit.Gear gear, string bone = "Pod_A", Settings? settings = null, IReadOnlyDictionary<string, float[]>? own = null, IReadOnlySet<string>? hairMeshes = null)
    {
        settings ??= new Settings();
        var res = new Result();
        var cf = new ClothFile(cloth);
        var gc = new GameCloth(cf);
        int b = model.Bone(bone);
        if (b < 0) { res.Notes.Add($"hair over the equipment: the model has no {bone}"); return res; }
        if (!settings.Anchor) return FitRanges(cloth, cf, gc, model, gear, bone, b, settings, own, res, hairMeshes);
        // fitted already (a swap made again, a refit): its shapes are on Pod_A in the hair cloth; nothing changes
        var known = gc.Meshes.Where(m => ModelSwap.ClothKind(m.Name) == "hair" && m.Colliders.Any(c => c.Bone == bone && IsPieceName(c.Name))).ToList();
        if (known.Count > 0)
        {
            res.Meshes.AddRange(known.Select(m => m.Name));
            foreach (var c in known.SelectMany(m => m.Colliders).Where(c => c.Bone == bone && IsPieceName(c.Name)).GroupBy(c => c.Name).Select(g => g.First()))
                res.Shapes.Add(new Shape(c.Name, c.Name, Vector3.Transform(c.Start, c.Offset), Vector3.Transform(c.End, c.Offset), c.Radius));
            res.Notes.Add("hair over the equipment: the hair cloth has the equipment shapes already; left as it is");
            return res;
        }
        // the hair that hangs over the back (below the neck, behind the spine), to size the shields' shapes
        var backHair = BackHair(gc, model).ToHashSet(StringComparer.Ordinal);
        var hair = gc.Meshes.Where(m => backHair.Contains(m.Name)).SelectMany(m => m.Rest.Select((p, i) => (P: p, R: m.Radius[i], F: m.Fixed[i])).Where(x => !x.F).Select(x => (x.P, x.R))).ToList();
        float sink = res.Sink = Sink(model, hair);
        var shapes = Shapes(model, gear, hair, bone, sink, settings.FaceShape);
        res.Shapes.AddRange(shapes);
        if (shapes.Count == 0) return res;
        var reach = BackHair(gc, model, shapes, bone).ToList();
        // the anchors sit over the pieces Link carries from the start (the other shield's shape is the game's to switch on)
        string? other = gear.Items.FirstOrDefault(i => i.Key == "shield_back_other") is { } oi ? NameOf(oi, gear) : null;
        var carried = shapes.Where(x => x.Name != other).ToList();
        if (reach.Count == 0) return res;
        var uses = new List<ClothCollidables.Use>();
        foreach (var name in reach)
        {
            var mesh = cf.Meshes.First(x => x.Name == name);
            var g = gc.Meshes.First(x => x.Name == name);
            // on Pod_A itself (Link's clips turn it in the run, the jump and the roll): put in the mesh's cloth skeleton
            // under its nearest ancestor there when it isn't (as Link's hood skeleton has it)
            if (mesh.Skeleton == null) continue;
            if (mesh.Skeleton.Index(bone) < 0)
            {
                int p = model.Bones[b].Parent;
                while (p >= 0 && mesh.Skeleton.Index(model.Bones[p].Name) < 0) p = model.Bones[p].Parent;
                if (p < 0) { res.Notes.Add($"hair over the equipment: {name}'s cloth skeleton has no bone {bone} hangs from; left as it is"); continue; }
                Matrix4x4.Invert(model.Bones[p].BindWorld, out var inv);
                ClothCollidables.AddBone(cf, name, bone, model.Bones[p].Name, model.Bones[b].BindWorld * inv);
            }
            // the particles that collide with the body collide with the pieces too
            var particles = Enumerable.Range(0, g.Rest.Length).Where(i => !g.Fixed[i] && g.Masks[i] != 0).ToHashSet();
            uses.Add(new ClothCollidables.Use(name, bone, Matrix4x4.Identity, model.Bones[b].BindWorld, shapes.Select(s => new ClothCollidables.Capsule(s.Name, s.Start, s.End, s.Radius)).ToList(), particles));
            res.Meshes.Add(name);
            // the particles that hang under a piece at rest keep their place against it: their reference skin (where the
            // cloth's local range pulls them back to) follows Pod_A, so when Link's clips swing the shield off the back
            // (his run, jump, roll) their anchor swings with it and they stay over it, as they do standing
            if (Anchors(model, g, carried, b, particles) is { Count: > 0 } under)
            {
                var skin = ClothSkin.Read(cf, mesh);
                if (skin == null) { res.Notes.Add($"hair over the equipment: {name}'s skin isn't one this reads; its hair isn't anchored over the shield"); continue; }
                var onParticle = skin.Particles(cf, g.Rest);
                if (!onParticle.All(kv => kv.Key >= g.Rest.Length || kv.Value == kv.Key)) { res.Notes.Add($"hair over the equipment: {name}'s skin vertices aren't its particles in order; its hair isn't anchored over the shield"); continue; }
                int sub = skin.SubsetOf(cf, bone);
                Matrix4x4.Invert(skin.SkinToModel(cf), out var toSkin);
                // each one's rest moved straight out of the back onto the shapes (where the collision puts it)
                var moved = new Dictionary<int, Vector3>();
                foreach (int pi in under) moved[pi] = OntoShapes(model, g.Rest[pi], g.Radius[pi], carried, b);
                foreach (var (v, pi) in onParticle)
                {
                    if (!moved.TryGetValue(pi, out var q)) continue;
                    var vx = skin.Vertices[v];
                    vx.Influences = [(sub, 255)];
                    var packed = ClothSkin.Pack(Vector3.Transform(q, toSkin));
                    packed.CopyTo(vx.Packed, 0);
                }
                skin.WriteInPlace(cf);
                ClothCollidables.MarkRead(cf, mesh, mesh.Skeleton.Index(bone), "hclObjectSpaceSkinPOperator");
                res.Anchored[name] = under.Count;
                res.Lifted[name] = moved.Max(kv => Vector3.Distance(kv.Value, g.Rest[kv.Key]));
            }
        }
        if (uses.Count == 0) return res;
        ClothCollidables.Apply(cf, uses);
        var bytes = cf.Write();
        if (!bytes.AsSpan().SequenceEqual(cloth)) res.Cloth = bytes;
        return res;
    }

    // ------------------------------------------------------------------ resting on the equipment (1.5.4)

    /// A resting place the equipment moves by less than this stays as it is (m).
    public const float Still = 0.005f;
    /// A particle the laid pose leaves deeper than this in a piece (radii included) is hair too short to get out of
    /// it and doesn't collide with it (m). Not <see cref="Still"/>: the laying ends with rounds that only keep the
    /// links' lengths, which let hair resting on a piece sink 1-3 cm into it (Zelda's wide particles on the shield's
    /// dome); at 5 mm nearly all of her hair counted as stuck and nothing held it on the shield (CHOSEN).
    public const float Stuck = 0.04f;
    /// The rounds of the settling (<see cref="Settle"/>): by then no link of the hair tried is more than 1% off.
    const int SettleRounds = 200;
    /// The rounds of the laying (<see cref="Lay"/>): enough for the hair below its last support to swing in and hang
    /// straight down from it (at 200 it still stood out along the line from the head over the support).
    const int LayRounds = 1000;
    const int LengthRounds = 60;
    /// How far the hair sinks per round while it is laid (m).
    const float Sag = 0.002f;
    /// The point the laying pushes a particle out from is at most this far toward the body from a shape's axis (m).
    const float OutBias = 0.10f;

    /// The fit as the game's own cloth is made (Link's hood: a reference pose outside every equipment shape, local
    /// ranges round it, the shapes as collidables). Per long-hair mesh that reaches a piece:
    ///  * the shapes (made, or updated in place where the cloth has them: the equipment may have moved since);
    ///  * the reference pose laid over the pieces carried from the start (<see cref="Lay"/>), written as each
    ///    particle's reference skin position with its own bones and weights (<see cref="WriteReference"/>);
    ///  * each local range: the character's own (<paramref name="own"/>, or the file's when it was never fitted) plus
    ///    <see cref="Settings.Grow"/> of how far the particle was laid from its rest (the way back to where it hangs
    ///    on the bare back), and at least the way to where the other shield this age carries would lay it;
    ///  * a piece doesn't collide with a particle the laid pose leaves inside it (hair too short to get out);
    ///  * tied ends (<see cref="TieEnds"/>).
    /// Everything is counted from the rest pose and the own ranges, so fitting again gives the same bytes and moving
    /// the equipment back gives the earlier ones. A mesh fitted before that no longer reaches gets its own ranges and
    /// its rest reference back and collides with no piece.
    static Result FitRanges(byte[] cloth, ClothFile cf, GameCloth gc, PreviewModel model, EquipmentFit.Gear gear, string bone, int b, Settings settings, IReadOnlyDictionary<string, float[]>? own, Result res, IReadOnlySet<string>? hairMeshes)
    {
        // a mesh the caller names as hair (an import's own hair, on Link's hood) comes with the game's own piece shapes: the
        // fitted ones of the same names take their place, wherever the game had bound them
        foreach (var m in gc.Meshes.Where(m => hairMeshes?.Contains(m.Name) == true))
            for (int i = 0; i < m.Colliders.Count; i++)
                if (IsPieceName(m.Colliders[i].Name)) m.Colliders[i] = m.Colliders[i] with { Bone = bone };
        var backHair = BackHair(gc, model, hairMeshes: hairMeshes).ToHashSet(StringComparer.Ordinal);
        // the tied ends first, in memory: the sink, the shapes and the laying below are counted with the tied end's
        // radii and masses, so a fit made again (which reads them from the file) counts the same and changes nothing
        var tied = new Dictionary<string, Tying>(StringComparer.Ordinal);
        if (settings.TiedEnd)
            foreach (var m in gc.Meshes.Where(m => backHair.Contains(m.Name)))
                if (Tie(m, settings) is { } t) tied[m.Name] = t;
        // the struts too (in memory first, like the tying): the laying below counts with them, as a fit made again does
        var struts = new Dictionary<string, List<(int A, int B, float Length)>>(StringComparer.Ordinal);
        if (settings.Struts)
            foreach (var m in gc.Meshes.Where(m => backHair.Contains(m.Name)))
            {
                var add = TailStruts(m);
                if (add.Count == 0) continue;
                struts[m.Name] = add;
                foreach (var (a, b2, len) in add)
                    if ((m.Fixed[a] ? 0 : m.InvMass[a]) + (m.Fixed[b2] ? 0 : m.InvMass[b2]) is > 0 and var w) m.Links.Add(new GameCloth.Link(a, b2, len, 1f / w));
            }
        var hair = gc.Meshes.Where(m => backHair.Contains(m.Name)).SelectMany(m => m.Rest.Select((p, i) => (P: p, R: m.Radius[i], F: m.Fixed[i])).Where(x => !x.F).Select(x => (x.P, x.R))).ToList();
        float sink = res.Sink = settings.FaceShape ? Standoff(model, gc.Meshes.Where(m => backHair.Contains(m.Name))) : Sink(model, hair);
        var shapes = Shapes(model, gear, hair, bone, sink, settings.FaceShape);
        res.Shapes.AddRange(shapes);
        var reach = shapes.Count == 0 ? [] : BackHair(gc, model, shapes, bone, hairMeshes).ToList();
        // the pieces Link carries from the start, and the same with the other shield this age can carry in its place
        string? otherName = gear.Items.FirstOrDefault(i => i.Key == "shield_back_other") is { } oi ? NameOf(oi, gear) : null;
        string? shield = gear.Items.FirstOrDefault(i => i.Key == "shield_back") is { } si ? NameOf(si, gear) : null;
        var carried = shapes.Where(x => x.Name != otherName).ToList();
        var carriedOther = otherName != null && shapes.Any(x => x.Name == otherName) ? shapes.Where(x => x.Name != shield).ToList() : null;
        bool Fitted(GameCloth.Mesh m) => hairMeshes?.Contains(m.Name) != true && ModelSwap.ClothKind(m.Name) == "hair" && m.Colliders.Any(c => c.Bone == bone && IsPieceName(c.Name));
        // the file's own piece shapes used by something that isn't hair (Link's hood): they are the game's, and a
        // shape of the same name written for the hair would change them
        if (gc.Meshes.FirstOrDefault(m => !IsHair(m, hairMeshes) && m.Colliders.Any(c => IsPieceName(c.Name))) is { } theirs)
        {
            if (reach.Count > 0) res.Notes.Add($"hair over the equipment: {theirs.Name} already has the game's own equipment shapes in this file; the hair is left as it is");
            return res;
        }
        uint Pieces(GameCloth.Mesh m) => m.Colliders.Where(c => c.Bone == bone && IsPieceName(c.Name) && c.Index < 32).Aggregate(0u, (a, c) => a | (1u << c.Index));
        var uses = new List<ClothCollidables.Use>();
        var capsules = shapes.Select(s => new ClothCollidables.Capsule(s.Name, s.Start, s.End, s.Radius)).ToList();
        foreach (var g in gc.Meshes)
        {
            string name = g.Name;
            var mesh = cf.Meshes.First(x => x.Name == name);
            bool fitted = Fitted(g), reaches = reach.Contains(name);
            if (!fitted && !reaches) continue;
            if (mesh.Skeleton == null) continue;
            // the character's own ranges: the file's, unless an earlier fit widened them (then the ones kept from it)
            float[]? ownR = own != null && own.TryGetValue(name, out var kept) && kept.Length == g.Locals.Count ? kept : fitted ? null : g.Locals.Select(l => l.MaxDistance).ToArray();
            if (ownR == null) res.Notes.Add($"hair over the equipment: {name} was fitted before and its own ranges weren't kept; its ranges stay as that fit left them");
            else res.OwnRanges[name] = ownR;
            var particles = reaches ? Enumerable.Range(0, g.Rest.Length).Where(i => !g.Fixed[i] && (g.Masks[i] & ~Pieces(g)) != 0).ToHashSet() : [];
            var moved = new float[g.Rest.Length];
            var grow = new float[g.Rest.Length];
            Vector3[] reference = g.Rest;
            Vector3[]? other = null;
            if (reaches && settings.Lay)
            {
                // the hair laid over the pieces carried from the start: where its reference pose goes
                var laid = Lay(model, g, carried, bone, particles, settings);
                if (settings.StripLine > 0 && ContinueLine(model, g, laid, carried, bone, particles, settings.StripLine) is { } line) res.Line[name] = line;
                for (int i = 0; i < moved.Length; i++) moved[i] = Vector3.Distance(laid[i], g.Rest[i]) is var d && d >= Still ? d : 0;
                reference = laid.Select((q, i) => moved[i] > 0 ? q : g.Rest[i]).ToArray();
                res.SettleStretch[name] = g.Links.Where(l => l.Rest > 1e-4f).Select(l => MathF.Abs(Vector3.Distance(reference[l.A], reference[l.B]) / l.Rest - 1)).DefaultIfEmpty(0).Max();
                res.StillIn[name] = Depth(model, g, reference, carried, bone, particles);
                res.Moved[name] = moved;
                // the play each particle gets: its own range, plus (Grow) the way back to where it hangs on the bare back
                // (the piece drawn or not carried), and at least the way to where the other shield would lay it
                for (int i = 0; i < grow.Length; i++) grow[i] = settings.Ranges ? settings.Grow * moved[i] : 0;
                if (settings.Ranges && carriedOther != null)
                {
                    var alt = other = Lay(model, g, carriedOther, bone, particles, settings);
                    if (settings.StripLine > 0) ContinueLine(model, g, alt, carriedOther, bone, particles, settings.StripLine);
                    for (int i = 0; i < grow.Length; i++) if (Vector3.Distance(alt[i], reference[i]) is var d && d >= Still) grow[i] = Math.Max(grow[i], d);
                }
            }
            else if (reaches && settings.Ranges)
            {
                var free = Settle(model, g, [], bone, particles);
                foreach (var set in new[] { carried, carriedOther })
                {
                    if (set == null) continue;
                    var on = Settle(model, g, set, bone, particles);
                    for (int i = 0; i < grow.Length; i++) grow[i] = Math.Max(grow[i], Vector3.Distance(free[i], on[i]));
                    res.SettleStretch[name] = Math.Max(res.SettleStretch.GetValueOrDefault(name), g.Links.Where(l => l.Rest > 1e-4f).Select(l => MathF.Abs(Vector3.Distance(on[l.A], on[l.B]) / l.Rest - 1)).DefaultIfEmpty(0).Max());
                }
                for (int i = 0; i < grow.Length; i++) if (grow[i] < Still) grow[i] = 0;
                res.Moved[name] = grow;
            }
            // hair too short to get out of a piece carried from the start: its own range, round the laid pose
            if (reaches && settings.Lay && settings.HoldsStuck)
            {
                var bindS = model.Bones[b].BindWorld;
                foreach (int i in particles)
                    if (carried.Any(sh => sh.Radius + g.Radius[i] - Distance(reference[i], Vector3.Transform(sh.Start, bindS), Vector3.Transform(sh.End, bindS)) > settings.StuckDepth)) grow[i] = 0;
            }
            // the strip below a tie released by this much more (with the struts: its direction then comes from the hair above)
            if (reaches && settings.StripFree > 0) foreach (int i in Strip(g)) if (!g.Fixed[i]) grow[i] += settings.StripFree;
            res.Grown[name] = grow;
            if (!WriteReference(cf, mesh, g, reference, out string? why) && moved.Any(x => x > 0))
            {
                res.Notes.Add($"hair over the equipment: {name}: {why}; its hair isn't laid over the equipment (it collides with it, and its ranges are left as they are)");
                Array.Clear(moved); Array.Clear(grow);
            }
            if (ownR != null)
                for (int k = 0; k < g.Locals.Count; k++)
                {
                    var l = g.Locals[k];
                    float want = ownR[k] + (l.Particle < grow.Length ? grow[l.Particle] : 0);
                    if (BitConverter.SingleToUInt32Bits(want) != BitConverter.SingleToUInt32Bits(cf.F32(l.MaxOffset))) cf.SetF32(l.MaxOffset, want);
                }
            if (reaches && tied.TryGetValue(name, out var tying)) { WriteTie(cf, g, tying, res); if (tying.Masses.Count > 0) RescaleBendLinks(cf, mesh, g, tying.InvMassBefore); }
            if (reaches && struts.TryGetValue(name, out var toAdd) && WriteStruts(cf, mesh, g, toAdd) is > 0 and var added) res.Notes.Add($"hair over the equipment: {name}: {added} links tie the tail below its band to the hair above it, so it continues the hair's line");
            // on Pod_A itself (Link's clips turn it in the run, the jump and the roll): in the mesh's cloth skeleton
            // under its nearest ancestor there (as Link's hood skeleton has it), at the model's place for it
            int at = mesh.Skeleton.Index(bone);
            int p = at >= 0 ? model.Bone(mesh.Skeleton.Bones[mesh.Skeleton.Bones[at].Parent].Name) : model.Bones[b].Parent;
            if (at < 0) while (p >= 0 && mesh.Skeleton.Index(model.Bones[p].Name) < 0) p = model.Bones[p].Parent;
            if (p < 0) { res.Notes.Add($"hair over the equipment: {name}'s cloth skeleton has no bone {bone} hangs from; left as it is"); continue; }
            Matrix4x4.Invert(model.Bones[p].BindWorld, out var inv);
            var local = model.Bones[b].BindWorld * inv;
            if (at < 0) ClothCollidables.AddBone(cf, name, bone, model.Bones[p].Name, local);
            else ClothCollidables.SetBonePose(cf, mesh.Skeleton.Bones[at], local);
            // each piece collides with the particles that collide with the body, but for hair too short to get out of
            // it: a particle the laid pose leaves in a piece (where the hair leaves the head beside the sword's hilt, under
            // the shield's top) would be pushed out against its own links every frame, so it doesn't collide with that piece
            var bindB = model.Bones[b].BindWorld;
            int exempt = 0;
            foreach (var (shape, capsule) in shapes.Zip(capsules))
            {
                var pose = settings.Lay && reaches ? (shape.Name == otherName && other != null ? other : reference) : null;
                var hit = pose == null ? particles : particles.Where(i => shape.Radius + g.Radius[i] - Distance(pose[i], Vector3.Transform(shape.Start, bindB), Vector3.Transform(shape.End, bindB)) <= settings.StuckDepth).ToHashSet();
                exempt += particles.Count - hit.Count;
                if (pose != null && hit.Count > 0)
                    res.StillInColliding[name] = Math.Max(res.StillInColliding.GetValueOrDefault(name), hit.Max(i => shape.Radius + g.Radius[i] - Distance(pose[i], Vector3.Transform(shape.Start, bindB), Vector3.Transform(shape.End, bindB))));
                uses.Add(new ClothCollidables.Use(name, bone, Matrix4x4.Identity, bindB, [capsule], hit));
            }
            if (exempt > 0) res.Exempt[name] = exempt;
            if (reaches) res.Meshes.Add(name);
        }
        if (uses.Count == 0) return res;
        if (capsules.Count > 0) ClothCollidables.Apply(cf, uses);
        // a mod author's own equipment shapes in a mesh's own list (not in the file's shared list, so unseen above):
        // the mesh now holds two of a name. Left as it is (variant E has it); said, so it isn't rediscovered
        foreach (string name in res.Meshes)
            if (DoubledNames(cf, name) is { Count: > 0 } twice)
            {
                res.Doubled[name] = twice;
                res.Notes.Add($"hair over the equipment: {name} now holds two collidables of one name: {string.Join("; ", twice)}. The first of each is the mod's own (in the mesh's own list only, so the app can't see or move it), the second is the fit's. The game switches one collidable per name in a mesh with its piece; which of the two isn't known. Left as it is (tested in game with the same)");
            }
        var bytes = cf.Write();
        if (!bytes.AsSpan().SequenceEqual(cloth)) res.Cloth = bytes;
        return res;
    }

    /// The piece names (<see cref="IsPieceName"/>) a simulation mesh's own collidable list holds more than once, each
    /// with the bones its collidables are bound to in list order ("Collidable_Shield_Hylian (on Spine_2 and Pod_A)").
    /// Read from the mesh's own list, which also holds collidables the file's shared list doesn't.
    public static List<string> DoubledNames(ClothFile cf, string mesh) =>
        ClothCollidables.Uses(cf, mesh).Where(u => IsPieceName(u.Name)).GroupBy(u => u.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)
                        .Select(g => $"{g.Key} (on {string.Join(" and ", g.Select(u => u.Bone.Length > 0 ? u.Bone : "no bone"))})").ToList();

    /// The hair laid over <paramref name="shapes"/> on <paramref name="bone"/> standing (the model's bind pose): the
    /// pose nearest its own rest pose that is outside every shape, on the side away from the body, with its links'
    /// lengths kept. Found by projection alone, from the rest pose: each round moves every colliding particle that is
    /// in a shape onto the shape's surface, in the direction away from the body (from the point a radius toward the
    /// body from the shape's axis: a particle on the axis goes straight out of the back, never sideways round the
    /// shape), then pulls every standard link back to its rest length (shared by the two particles' inverse masses,
    /// as the solver shares it) and every stretch link back under its length. No gravity, no speed, no local range:
    /// nothing swings or slides. The hair's fixed particles stay, so the hair rides up over a piece as far as its
    /// length lets it instead of being pulled long.
    internal static Vector3[] Lay(PreviewModel model, GameCloth.Mesh g, IReadOnlyList<Shape> shapes, string bone, IReadOnlySet<int> particles, Settings? settings = null)
    {
        settings ??= new Settings();
        int layRounds = settings.LayingRounds; float outBias = settings.LayingOutBias;
        int n = g.Rest.Length;
        var p = g.Rest.ToArray();
        var bind = model.Bones[model.Bone(bone)].BindWorld;
        var back = new Vector3(0, 0, -Front(model));
        var caps = shapes.Select(s => (A: Vector3.Transform(s.Start, bind), B: Vector3.Transform(s.End, bind), R: s.Radius)).ToList();
        void Out()
        {
            foreach (int i in particles)
                foreach (var (a, b, r) in caps)
                {
                    var ab = b - a; float len = ab.LengthSquared();
                    var q = len < 1e-12f ? a : a + ab * Math.Clamp(Vector3.Dot(p[i] - a, ab) / len, 0, 1);
                    float rr = r + g.Radius[i];
                    if (Vector3.Distance(p[i], q) >= rr) continue;
                    // out from a point toward the body from the axis: a radius for a thin shape (a particle on its axis
                    // goes straight out of the back), no more than OutBias for a wide one (a shield's dome, whose axis is
                    // far in front of the body: there the way out is the dome's own normal, or the hair above its end
                    // would be dragged down the face toward the crest)
                    var d = p[i] - (q - back * Math.Min(rr, outBias));
                    p[i] = q + (d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : back) * rr;
                }
        }
        // the last rounds without the push: the hair's length comes first (hair too short to get out of a shape,
        // at its roots, stays in it rather than being pulled long)
        for (int round = 0; round < layRounds + LengthRounds; round++)
        {
            // while it is being laid: every free particle sinks a little each round (the hair hangs down the piece
            // instead of standing out from it), then the push
            if (round < layRounds) { for (int i = 0; i < n; i++) if (!g.Fixed[i]) p[i].Y -= Sag; Out(); }
            foreach (var l in g.Links)
            {
                if (l.A >= n || l.B >= n) continue;
                var d = p[l.B] - p[l.A]; float dl = d.Length();
                float wa = g.Fixed[l.A] ? 0 : Math.Max(g.InvMass[l.A], 1e-6f), wb = g.Fixed[l.B] ? 0 : Math.Max(g.InvMass[l.B], 1e-6f);
                if (dl < 1e-7f || wa + wb == 0) continue;
                var corr = d / dl * ((dl - l.Rest) / (wa + wb));
                p[l.A] += corr * wa; p[l.B] -= corr * wb;
            }
            foreach (var l in g.Stretch)
            {
                if (l.A >= n || l.B >= n) continue;
                var d = p[l.B] - p[l.A]; float dl = d.Length();
                float wa = g.Fixed[l.A] ? 0 : 1, wb = g.Fixed[l.B] ? 0 : 1;
                if (dl <= l.Rest || dl < 1e-7f || wa + wb == 0) continue;
                var corr = d / dl * ((dl - l.Rest) / (wa + wb));
                p[l.A] += corr * wa; p[l.B] -= corr * wb;
            }
            // laid straight out of the back and down, never across it: each particle keeps its place across the back
            // (a round shape would roll the hair off to one side)
            if (round < layRounds) for (int i = 0; i < n; i++) if (!g.Fixed[i]) p[i].X = g.Rest[i].X;
        }
        return p;
    }

    /// The tied strip's laid reference continues the laid mane's line (<see cref="Settings.StripLine"/>). The strip (the rows from
    /// the first gathered one down, <see cref="Strip"/>) is turned as one rigid piece about the middle of its first
    /// row, from the line it was laid on (that row's middle to the last row's middle: plumb, since the laying lets the
    /// hair below its last support hang straight down) toward the line of the mane above it (the middles of the last
    /// three wide rows as laid: first to last), by <paramref name="blend"/> of the angle between them. The strip's
    /// own shape and its links' lengths stay (a rigid turn); its links and struts up to the mane are off their length
    /// in the reference afterwards by what the turn asks (the reference pose is only where the local ranges are
    /// centred; no link's rest length is changed). Then each strip particle is pushed out of the equipment shapes
    /// and of the body collidables it collides with, the shortest way, as far as the laid pose had it out of each. <paramref name="p"/> is changed
    /// in place. Null when the mesh has no tied end.
    internal static LineOf? ContinueLine(PreviewModel model, GameCloth.Mesh g, Vector3[] p, IReadOnlyList<Shape> shapes, string bone, IReadOnlySet<int> particles, float blend)
    {
        var strip = Strip(g);
        if (strip.Count == 0) return null;
        var rows = Rows(g);
        int first = rows.FindIndex(r => r.Particles.Any(strip.Contains));
        if (first < 2 || first >= rows.Count - 1) return null;
        Vector3 Mid(int row) => rows[row].Particles.Aggregate(Vector3.Zero, (a, i) => a + p[i]) / rows[row].Particles.Count;
        var pivot = Mid(first);
        var mane = Mid(first - 1) - Mid(Math.Max(0, first - 3));
        var tail = Mid(rows.Count - 1) - pivot;
        if (mane.LengthSquared() < 1e-10f || tail.LengthSquared() < 1e-10f) return null;
        mane = Vector3.Normalize(mane); tail = Vector3.Normalize(tail);
        static float Deg(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) * 180 / MathF.PI;
        float before = Deg(tail, mane), downBefore = Deg(tail, -Vector3.UnitY);
        var axis = Vector3.Cross(tail, mane);
        var end0 = Mid(rows.Count - 1);
        var moving = strip.Where(i => !g.Fixed[i]).ToList();
        // the pieces and the body collidables each strip particle collides with, and how deep the laid pose has it in
        // each (the character's own particles sit a little in the body collidables at rest; the turn must not put one deeper)
        var bind = model.Bones[model.Bone(bone)].BindWorld;
        var back = new Vector3(0, 0, -Front(model));
        var caps = new List<(Vector3 A, Vector3 B, float R, int Index)>();
        foreach (var c in g.Colliders)
        {
            if (c.Bone == bone && IsPieceName(c.Name)) continue;
            int bi = model.Bone(c.Bone);
            if (bi < 0) continue;
            var w = c.Offset * model.Bones[bi].BindWorld;
            caps.Add((Vector3.Transform(c.Start, w), Vector3.Transform(c.End, w), c.Radius, c.Index));
        }
        foreach (var s in shapes) caps.Add((Vector3.Transform(s.Start, bind), Vector3.Transform(s.End, bind), s.Radius, -1));
        var laidDepth = new Dictionary<(int, int), float>();
        float Deepest(bool push, bool record = false)
        {
            float worst = 0;
            foreach (int i in moving)
                for (int k = 0; k < caps.Count; k++)
                {
                    var (a, b, r, index) = caps[k];
                    if (index < 0 ? !particles.Contains(i) : index < 32 && (g.Masks[i] & (1u << index)) == 0) continue;
                    var ab = b - a; float len = ab.LengthSquared();
                    var c = len < 1e-12f ? a : a + ab * Math.Clamp(Vector3.Dot(p[i] - a, ab) / len, 0, 1);
                    float rr = r + g.Radius[i], d = Vector3.Distance(p[i], c);
                    if (d >= rr) continue;
                    if (record) { laidDepth[(i, k)] = rr - d; continue; }
                    float allowed = laidDepth.GetValueOrDefault((i, k));
                    if (rr - d <= allowed + 1e-5f) continue;
                    worst = Math.Max(worst, rr - d - allowed);
                    if (!push) continue;
                    // straight out of it, the shortest way (the laying's own push leans away from the body, which on a wide
                    // dome slides a particle a long way along the surface for a millimetre of depth)
                    var dir = p[i] - c;
                    p[i] = c + (dir.LengthSquared() > 1e-12f ? Vector3.Normalize(dir) : back) * (rr - allowed);
                }
            return worst;
        }
        Deepest(false, record: true);
        if (axis.LengthSquared() > 1e-10f && before > 0.01f)
        {
            var q = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), before * Math.Clamp(blend, 0, 1) * MathF.PI / 180);
            foreach (int i in moving) p[i] = pivot + Vector3.Transform(p[i] - pivot, q);
        }
        float depthBefore = Deepest(false);
        for (int round = 0; round < 8 && Deepest(true) > 0; round++) { }
        float depthAfter = Deepest(false);
        var tail2 = Mid(rows.Count - 1) - Mid(first);
        tail2 = tail2.LengthSquared() > 1e-10f ? Vector3.Normalize(tail2) : tail;
        float off = g.Links.Where(l => l.Rest > 1e-4f && strip.Contains(l.A) && strip.Contains(l.B)).Select(l => MathF.Abs(Vector3.Distance(p[l.A], p[l.B]) / l.Rest - 1)).DefaultIfEmpty(0).Max();
        return new LineOf(before, Deg(tail2, mane), downBefore, Deg(tail2, -Vector3.UnitY), Deg(mane, -Vector3.UnitY), Vector3.Distance(Mid(rows.Count - 1), end0), depthBefore, depthAfter, off);
    }

    /// How deep a pose's particles still are in the shapes (the most, m; radii included).
    internal static float Depth(PreviewModel model, GameCloth.Mesh g, Vector3[] p, IReadOnlyList<Shape> shapes, string bone, IReadOnlySet<int> particles)
    {
        var bind = model.Bones[model.Bone(bone)].BindWorld;
        float worst = 0;
        foreach (int i in particles)
            foreach (var s in shapes) worst = Math.Max(worst, s.Radius + g.Radius[i] - Distance(p[i], Vector3.Transform(s.Start, bind), Vector3.Transform(s.End, bind)));
        return worst;
    }

    /// Writes the reference skin position of each particle (its place in the pose its local range is centred on):
    /// <paramref name="want"/> per particle; the bones and weights stay the particle's own. The same pose written
    /// again changes nothing. False (and why) when the mesh's skin isn't one this reads with its vertices in particle order.
    static bool WriteReference(ClothFile cf, ClothFile.Mesh mesh, GameCloth.Mesh g, Vector3[] want, out string? why)
    {
        why = null;
        var skin = ClothSkin.Read(cf, mesh);
        if (skin == null) { why = "its skin isn't one this reads"; return false; }
        var onParticle = skin.Particles(cf, g.Rest);
        if (!onParticle.All(kv => kv.Key >= g.Rest.Length || kv.Value == kv.Key)) { why = "its skin vertices aren't its particles in order"; return false; }
        var s2m = skin.SkinToModel(cf);
        Matrix4x4.Invert(s2m, out var toSkin);
        bool any = false;
        for (int i = 0; i < g.Rest.Length; i++)
        {
            if (g.Fixed[i] || !skin.Vertices.TryGetValue(i, out var vx)) continue;
            // a particle left at its rest keeps the file's own packed position (when it is there: within 0.2 mm); a
            // laid one gets the laid position's packing, whatever the file had (so one pose always gives one file)
            if (want[i] == g.Rest[i] && Vector3.Distance(Vector3.Transform(ClothSkin.Unpack(vx.Packed), s2m), want[i]) <= 0.0002f) continue;
            var packed = ClothSkin.Pack(Vector3.Transform(want[i], toSkin));
            if (packed.AsSpan().SequenceEqual(vx.Packed)) continue;
            packed.CopyTo(vx.Packed, 0);
            any = true;
        }
        if (any) skin.WriteInPlace(cf);
        return true;
    }

    /// Where a hair mesh lies against <paramref name="shapes"/> on <paramref name="bone"/> standing (the model's
    /// bind pose): the nearest pose to its own rest pose that is out of every collidable and keeps its links' lengths.
    /// Found by projection alone, from the rest pose: each round pushes every particle out of the collidables it
    /// collides with (its own body collidables, and the pieces), then pulls every standard link back to its rest
    /// length (shared by the two particles' inverse masses, as the solver shares it) and every stretch link back
    /// under its length. No gravity, no speed, no local range (the ranges are what is being sized): nothing swings
    /// or slides, so the result is how far the equipment has to move the hair and no more. With no shapes: the rest
    /// pose as its own body collidables leave it. Only the difference between two settlings is used.
    internal static Vector3[] Settle(PreviewModel model, GameCloth.Mesh g, IReadOnlyList<Shape> shapes, string bone, IReadOnlySet<int> particles)
    {
        int n = g.Rest.Length;
        var p = g.Rest.ToArray();
        var caps = new List<(Vector3 A, Vector3 B, float R, int Index)>();
        foreach (var c in g.Colliders)
        {
            if (c.Bone == bone && IsPieceName(c.Name)) continue;
            int bi = model.Bone(c.Bone);
            if (bi < 0) continue;
            var w = c.Offset * model.Bones[bi].BindWorld;
            caps.Add((Vector3.Transform(c.Start, w), Vector3.Transform(c.End, w), c.Radius, c.Index));
        }
        var bind = model.Bones[model.Bone(bone)].BindWorld;
        foreach (var s in shapes) caps.Add((Vector3.Transform(s.Start, bind), Vector3.Transform(s.End, bind), s.Radius, -1));
        void Collide()
        {
            for (int i = 0; i < n; i++)
            {
                if (g.Fixed[i]) continue;
                foreach (var (a, b, r, index) in caps)
                {
                    if (index < 0 ? !particles.Contains(i) : index < 32 && (g.Masks[i] & (1u << index)) == 0) continue;
                    var ab = b - a; float len = ab.LengthSquared();
                    var q = len < 1e-12f ? a : a + ab * Math.Clamp(Vector3.Dot(p[i] - a, ab) / len, 0, 1);
                    var d = p[i] - q; float dl = d.Length(), rr = r + g.Radius[i];
                    if (dl < rr) p[i] = q + (dl > 1e-7f ? d / dl : Vector3.UnitY) * rr;
                }
            }
        }
        for (int round = 0; round < SettleRounds; round++)
        {
            Collide();
            foreach (var l in g.Links)
            {
                if (l.A >= n || l.B >= n) continue;
                var d = p[l.B] - p[l.A]; float dl = d.Length();
                float wa = g.Fixed[l.A] ? 0 : Math.Max(g.InvMass[l.A], 1e-6f), wb = g.Fixed[l.B] ? 0 : Math.Max(g.InvMass[l.B], 1e-6f);
                if (dl < 1e-7f || wa + wb == 0) continue;
                var corr = d / dl * ((dl - l.Rest) / (wa + wb));
                p[l.A] += corr * wa; p[l.B] -= corr * wb;
            }
            foreach (var l in g.Stretch)
            {
                if (l.A >= n || l.B >= n) continue;
                var d = p[l.B] - p[l.A]; float dl = d.Length();
                float wa = g.Fixed[l.A] ? 0 : 1, wb = g.Fixed[l.B] ? 0 : 1;
                if (dl <= l.Rest || dl < 1e-7f || wa + wb == 0) continue;
                var corr = d / dl * ((dl - l.Rest) / (wa + wb));
                p[l.A] += corr * wa; p[l.B] -= corr * wb;
            }
        }
        Collide();
        return p;
    }

    // ------------------------------------------------------------------ a tied end

    /// A row of a hair mesh this much narrower than the widest row above it is gathered (tied).
    public const float Gathered = 0.25f;
    /// Below a tie the hair spreads again by at least this much.
    public const float Spread = 1.25f;

    /// A tied end of a hair mesh: the particles below the lowest place where the hair is gathered and spreads again
    /// (adult Malon's ponytail: gathered to 6 cm under a 40 cm wide tail by her hair band, 12 cm wide below it; the
    /// tuft under the band is the tied end).
    public sealed record TiedEnd(float TieY, float TieWidth, float WidthAbove, float WidthBelow, IReadOnlyList<int> Tie, IReadOnlyList<int> Particles)
    {
        public override string ToString() => $"gathered to {TieWidth * 100:0.#} cm at {TieY:0.00} m ({WidthAbove * 100:0.#} cm wide above, {WidthBelow * 100:0.#} cm below), {Particles.Count} particles below the tie";
    }

    /// The mesh's particles in rows down the hair (rest height; a new row where the next particle is more than 3% of
    /// the mesh's length lower), each with its width (the widest distance across between two of its particles).
    internal static List<(List<int> Particles, float Y, float Width)> Rows(GameCloth.Mesh m)
    {
        var res = new List<(List<int>, float, float)>();
        if (m.Rest.Length == 0) return res;
        float gap = 0.03f * (m.Rest.Max(p => p.Y) - m.Rest.Min(p => p.Y));
        List<int>? row = null;
        foreach (int i in Enumerable.Range(0, m.Rest.Length).OrderByDescending(i => m.Rest[i].Y))
        {
            if (row == null || m.Rest[row[^1]].Y - m.Rest[i].Y > gap) { if (row != null) res.Add(Done(row)); row = []; }
            row.Add(i);
        }
        if (row != null) res.Add(Done(row));
        return res;
        (List<int>, float, float) Done(List<int> r)
        {
            float w = 0;
            foreach (int a in r) foreach (int b in r) w = Math.Max(w, new Vector2(m.Rest[a].X - m.Rest[b].X, m.Rest[a].Z - m.Rest[b].Z).Length());
            return (r, r.Average(i => m.Rest[i].Y), w);
        }
    }

    /// The tied ends of a hair mesh (none for loose hair, which only narrows toward its tips): found from the rest
    /// pose alone. A tie is a row (not the first or the last) at most <see cref="Gathered"/> as wide as the widest row
    /// above it, with a row below it at least <see cref="Spread"/> times as wide; the end is what hangs below the
    /// lowest tie.
    public static List<TiedEnd> TiedEnds(GameCloth.Mesh m)
    {
        var rows = Rows(m);
        var res = new List<TiedEnd>();
        for (int i = rows.Count - 2; i >= 1; i--)
        {
            float above = rows.Take(i).Max(r => r.Width), below = rows.Skip(i + 1).Max(r => r.Width);
            if (rows[i].Width <= 0 || rows[i].Width > Gathered * above || below < Spread * rows[i].Width) continue;
            var end = rows.Skip(i + 1).SelectMany(r => r.Particles).Where(p => !m.Fixed[p]).ToList();
            if (end.Count > 0) res.Add(new TiedEnd(rows[i].Y, rows[i].Width, above, below, rows[i].Particles, end));
            break;
        }
        return res;
    }

    /// What tying a mesh's ends changes: the radii and inverse masses to write, and the inverse masses it had.
    sealed record Tying(List<(int Particle, float Radius)> Radii, List<(int Particle, float InvMass)> Masses, float[] InvMassBefore, List<string> Said);

    /// The tied end follows the tail it is tied into: each of its particles is no bigger and no lighter than the
    /// particles at the tie (the character's own cloth gives the tip a ball twice as big and a tenth of the weight,
    /// so every collidable it meets throws it about and the tail above doesn't carry it). Radii and inverse masses
    /// only shrink to the tie's (its largest radius, its largest inverse mass). Nothing is locked: links, ranges and
    /// collisions stay. The mesh's radii and masses are changed in memory here; <see cref="WriteTie"/> writes them.
    /// Doing it again changes nothing. Null when the mesh has no tied end.
    static Tying? Tie(GameCloth.Mesh g, Settings settings)
    {
        var ends = TiedEnds(g);
        if (ends.Count == 0) return null;
        var t = new Tying([], [], g.InvMass.ToArray(), []);
        foreach (var end in ends)
        {
            float r = end.Tie.Max(i => g.Radius[i]), w = end.Tie.Where(i => !g.Fixed[i]).Select(i => g.InvMass[i]).DefaultIfEmpty(0).Max();
            int radii = 0, masses = 0;
            foreach (int i in end.Particles)
            {
                if (settings.TiedRadius && g.Radius[i] > r) { t.Radii.Add((i, r)); g.Radius[i] = r; radii++; }
                if (settings.TiedMass && w > 0 && g.InvMass[i] > w && i < g.InvMassOffsets.Length) { t.Masses.Add((i, w)); g.InvMass[i] = w; masses++; }
            }
            t.Said.Add($"{end}: {radii} made no bigger than the tie's ({r * 100:0.#} cm), {masses} no lighter");
        }
        return t;
    }

    /// Writes a tying into the file; the standard links' stored stiffness (kept divided by the two particles' inverse
    /// masses) is rescaled so each link is as stiff as it was.
    static void WriteTie(ClothFile cf, GameCloth.Mesh g, Tying t, Result res)
    {
        foreach (var (i, r) in t.Radii) cf.SetF32(g.RadiusOffsets[i], r);
        foreach (var (i, w) in t.Masses) cf.SetF32(g.InvMassOffsets[i], w);
        if (t.Masses.Count > 0)
            for (int k = 0; k < g.Links.Count && k < g.LinkStiffnessOffsets.Count; k++)
            {
                var l = g.Links[k];
                float was = (g.Fixed[l.A] ? 0 : t.InvMassBefore[l.A]) + (g.Fixed[l.B] ? 0 : t.InvMassBefore[l.B]), now = (g.Fixed[l.A] ? 0 : g.InvMass[l.A]) + (g.Fixed[l.B] ? 0 : g.InvMass[l.B]);
                if (was != now && now > 0) cf.SetF32(g.LinkStiffnessOffsets[k], l.Stiffness * was / now);
            }
        res.Tied[g.Name] = t.Said;
    }

    /// The particles (of those colliding) that hang under a shape at rest: inside it, or a ray straight out of the
    /// back from them meets it within 35 cm.
    static HashSet<int> Anchors(PreviewModel model, GameCloth.Mesh g, IReadOnlyList<Shape> shapes, int bone, IReadOnlySet<int> particles)
    {
        var bind = model.Bones[bone].BindWorld;
        var back = new Vector3(0, 0, -Front(model));
        var res = new HashSet<int>();
        foreach (int i in particles)
            foreach (var s in shapes)
            {
                var a = Vector3.Transform(s.Start, bind); var b = Vector3.Transform(s.End, bind);
                bool hit = false;
                for (float d = 0; d <= 0.35f && !hit; d += 0.01f) hit = Distance(g.Rest[i] + back * d, a, b) < s.Radius;
                if (hit) { res.Add(i); break; }
            }
        return res;
    }

    /// A rest position moved straight out of the back until its particle clears every shape (the shape's radius plus
    /// its own): where the collision would put it standing.
    static Vector3 OntoShapes(PreviewModel model, Vector3 p, float r, IReadOnlyList<Shape> shapes, int bone)
    {
        var bind = model.Bones[bone].BindWorld;
        var back = new Vector3(0, 0, -Front(model));
        for (float d = 0; d <= 0.5f; d += 0.002f)
        {
            var q = p + back * d;
            if (shapes.All(s => Distance(q, Vector3.Transform(s.Start, bind), Vector3.Transform(s.End, bind)) >= s.Radius + r)) return q;
        }
        return p;
    }

    // ------------------------------------------------------------------ the player's ClothParam

    /// The player's pack with the shape names listed in the ClothParam that points at <paramref name="clothPath"/>'s
    /// file (CollidableList, as Link's lists his), or null when they are listed already (or no ClothParam points at it).
    public static byte[]? ListInPack(byte[] packPlain, string clothPath, IEnumerable<string> names)
    {
        if (ClothNameOf(clothPath) is not { } y) return null;
        string hkt = ResourcePaths.ClothRef(y, ".hkt");
        var files = Containers.GameSarc.Read(packPlain);
        bool changed = false;
        foreach (var member in files.Keys.Where(k => k.StartsWith("Phive/ClothParam/", StringComparison.Ordinal)).ToList())
        {
            var doc = ActorPacks.Doc(files, member);
            if (doc == null || doc.GetValueOrDefault("HktPath") as string != hkt) continue;
            if (doc.GetValueOrDefault("CollidableList") is not List<object?> list) continue;
            var have = list.OfType<Dictionary<string, object?>>().Select(e => e.GetValueOrDefault("Name") as string).ToHashSet(StringComparer.Ordinal);
            var like = list.OfType<Dictionary<string, object?>>().FirstOrDefault();
            bool any = false;
            foreach (var n in names)
            {
                if (have.Contains(n)) continue;
                var e = like != null ? ActorPacks.Clone(like) : new Dictionary<string, object?>(StringComparer.Ordinal) { ["ForReplace"] = false };
                e["Name"] = n;
                list.Add(e);
                have.Add(n);
                any = true;
            }
            if (!any) continue;
            ActorPacks.Put(files, member, doc, files);
            changed = true;
        }
        return changed ? ActorPacks.WriteSarc(packPlain, files) : null;
    }

    // ------------------------------------------------------------------ the tied strip

    /// The narrow strip of a hair mesh: its rows from the first one gathered to <see cref="Gathered"/> of the widest
    /// row above it down to the end (adult Malon: the tie rows and everything below, 6-12 cm wide under a 40 cm mane).
    /// Empty for hair with no tied end (<see cref="TiedEnds"/>).
    public static HashSet<int> Strip(GameCloth.Mesh m)
    {
        var res = new HashSet<int>();
        if (TiedEnds(m).Count == 0) return res;
        var rows = Rows(m);
        for (int i = 1; i < rows.Count; i++)
        {
            if (rows[i].Width > Gathered * rows.Take(i).Max(r => r.Width)) continue;
            foreach (var r in rows.Skip(i)) res.UnionWith(r.Particles);
            break;
        }
        return res;
    }

    /// Links that make the strip continue the line of the hair mass above the tie: each strip particle tied, at its
    /// rest distance, to the particles of the last wide row above the tie (its middle and both sides) and to the middle
    /// of the row above that. Two rows of the mass fix a direction, so the tail can no longer fold at the tie and hang
    /// from it; it stays a distance constraint the solver relaxes once a frame, so the tail still swings with the mass.
    /// Pairs the mesh already links are left out. Empty for hair with no tied end.
    public static List<(int A, int B, float Length)> TailStruts(GameCloth.Mesh m)
    {
        var res = new List<(int, int, float)>();
        var strip = Strip(m);
        if (strip.Count == 0) return res;
        var rows = Rows(m);
        int first = rows.FindIndex(r => r.Particles.Any(strip.Contains));
        if (first < 2) return res;
        float mid = m.Rest.Where((_, i) => m.Fixed[i]).Select(p => p.X).DefaultIfEmpty(0).Average();
        // the wide row above the tie the strip is tied to (the last one), and the middle of the row above it
        int top = Math.Max(1, first - 1);
        var anchors = Enumerable.Range(top, first - top).SelectMany(r => rows[r].Particles).Append(rows[top - 1].Particles.MinBy(p => MathF.Abs(m.Rest[p].X - mid))).Where(p => !m.Fixed[p]).Distinct().ToList();
        var linked = m.Links.Select(l => (Math.Min(l.A, l.B), Math.Max(l.A, l.B))).ToHashSet();
        foreach (int p in strip.Order())
            foreach (int a in anchors)
                if (!linked.Contains((Math.Min(a, p), Math.Max(a, p)))) res.Add((a, p, Vector3.Distance(m.Rest[a], m.Rest[p])));
        return res;
    }

    /// Writes <see cref="TailStruts"/> into the mesh's standard link set (elements appended, each a copy of the set's
    /// first link with its particles, rest length and stiffness set: stiffness 1, stored divided by the two inverse
    /// masses as the set's own are). Returns how many were added.
    static int WriteStruts(ClothFile cf, ClothFile.Mesh mesh, GameCloth.Mesh g, IReadOnlyList<(int A, int B, float Length)> add)
    {
        var t = cf.Tag;
        var so = cf.ItemObj(mesh.SimCloths[0]);
        var (cs, ncs, _) = cf.Arr(so, "staticConstraintSets");
        int n = 0;
        for (int i = 0; i < ncs; i++)
        {
            int c = t.SlotItem(cf.Elem(cs, i).Offset);
            var co = cf.ItemObj(c);
            if (t.TypeName(co.Type) != "hclStandardLinkConstraintSet") continue;
            var (la, nl, lt) = cf.Arr(co, "links");
            if (nl == 0) return 0;
            int fa = t.Field(lt, "particleA")!.Value.Offset, fb = t.Field(lt, "particleB")!.Value.Offset, fr = t.Field(lt, "restLength")!.Value.Offset, fs = t.Field(lt, "stiffness")!.Value.Offset;
            int size = t.SizeOf(lt);
            // the whole array grown once (the links' own bytes, then the new ones)
            int old = t.ItemSize(la);
            var bytes = new List<byte>(t.Data.AsSpan(t.Items[la].Offset, old).ToArray());
            foreach (var (a, b, rest) in add)
            {
                float w = (g.Fixed[a] ? 0 : g.InvMass[a]) + (g.Fixed[b] ? 0 : g.InvMass[b]);
                if (w <= 0) continue;
                var e = t.Data.AsSpan(t.Items[la].Offset, size).ToArray();
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(fa), (ushort)a);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(fb), (ushort)b);
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(e.AsSpan(fr), rest);
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(e.AsSpan(fs), 1f / w);
                bytes.AddRange(e);
                n++;
            }
            if (n > 0) t.ReplaceItem(la, bytes.ToArray(), nl + n);
            break;
        }
        return n;
    }

    /// The bend links' stored stiffness (kept divided by the two particles' inverse masses, as the standard links'
    /// is: the game's own run 0.0137 at 36 + 36 down to 0.0022 at 76 + 369) rescaled after a tying changed masses, so
    /// each bend link is as stiff as it was.
    static void RescaleBendLinks(ClothFile cf, ClothFile.Mesh mesh, GameCloth.Mesh g, float[] before)
    {
        var t = cf.Tag;
        var so = cf.ItemObj(mesh.SimCloths[0]);
        var (cs, ncs, _) = cf.Arr(so, "staticConstraintSets");
        for (int i = 0; i < ncs; i++)
        {
            var co = cf.ItemObj(t.SlotItem(cf.Elem(cs, i).Offset));
            if (t.TypeName(co.Type) != "hclBendLinkConstraintSet") continue;
            var (la, nl, lt) = cf.Arr(co, "links");
            if (nl == 0) continue;
            int fa = t.Field(lt, "particleA")!.Value.Offset, fb = t.Field(lt, "particleB")!.Value.Offset;
            foreach (string f in new[] { "bendStiffness", "stretchStiffness" })
            {
                if (t.Field(lt, f) is not { } fld) continue;
                for (int k = 0; k < nl; k++)
                {
                    int o = cf.Elem(la, k).Offset;
                    int a = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fa)), b = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o + fb));
                    if (a >= g.Rest.Length || b >= g.Rest.Length) continue;
                    float was = (g.Fixed[a] ? 0 : before[a]) + (g.Fixed[b] ? 0 : before[b]), now = (g.Fixed[a] ? 0 : g.InvMass[a]) + (g.Fixed[b] ? 0 : g.InvMass[b]);
                    if (was != now && now > 0) cf.SetF32(o + fld.Offset, cf.F32(o + fld.Offset) * was / now);
                }
            }
        }
    }

    // ------------------------------------------------------------------ one fit for every path (1.5.4)

    /// The fit of one player's hair cloth from files, the same wherever the app makes or fits a player model (a
    /// swap's write, the Position panel's save, an import onto the player, a mod package's import, a library mod's
    /// fix): the equipment as <paramref name="current"/> has it (an item swap in the same mod is seen), hung on the
    /// model's own Pod_A, so the shapes are where the equipment is now. Returns the fit and, when the shapes' names
    /// aren't listed in the player's ClothParam yet, the pack with them listed.
    /// <param name="own">the cloth's own ranges kept from an earlier fit (<see cref="HairFitStore"/>), or null</param>
    /// <param name="backTurn">the turn the model has on the back attach point (EquipmentOffsets: degrees, the Position
    /// panel's Tilt / Turn / Lean): taken out again before the fit (<see cref="AsTheGameDrawsIt"/>)</param>
    public static (Result Fit, byte[]? Pack) FitFiles(string player, byte[] cloth, string clothPath, byte[] modelPlain, byte[]? packPlain,
        Func<string, byte[]?> current, Func<string, byte[]?> game, IReadOnlyDictionary<string, float[]>? own = null, Settings? settings = null, Vector3 backTurn = default, IReadOnlySet<string>? hairMeshes = null)
    {
        var gear = EquipmentFit.Load(player, current, game, poses: false) ?? throw new FileNotFoundException("the game's equipment or Link's model couldn't be read");
        var fit = Fit(cloth, AsTheGameDrawsIt(PreviewModelLoader.Load(modelPlain), "Pod_A", backTurn), gear, settings: settings, own: own, hairMeshes: hairMeshes);
        byte[]? pack = fit.Meshes.Count > 0 && packPlain != null ? ListInPack(packPlain, clothPath, fit.Shapes.Select(s => s.Name)) : null;
        return (fit, pack);
    }

    /// The model with an attach bone where the game really has it. The fit follows the equipment's whole current
    /// placement: the pieces hang on the model's own attach bone, so a move of it (and a turn the game keeps) moves
    /// the shapes and the laid hair with it. But a turn set on a point Link's clips turn themselves (Pod_A and the
    /// hands: every point not in <see cref="EquipmentOffsets.TurnHeld"/>) shows only in the app's preview: in game
    /// each clip puts its own rotation on the bone, so the shield is drawn unturned. Hair laid for the turned shield
    /// would lie beside the one the game draws, so such a turn is taken out of the bone's rest here (about its own
    /// place, the way <see cref="EquipmentOffsets.Placed"/> put it in). The shapes themselves ride on the bone the game
    /// animates either way.
    public static PreviewModel AsTheGameDrawsIt(PreviewModel model, string bone, Vector3 turnDegrees)
    {
        int b = model.Bone(bone);
        if (b < 0 || EquipmentOffsets.IsZeroTurn(turnDegrees) || EquipmentOffsets.TurnHeld.Contains(bone) || !Matrix4x4.Invert(EquipmentOffsets.TurnMatrix(turnDegrees), out var back)) return model;
        var w = model.Bones[b].BindWorld; var at = w.Translation;
        w = w * Matrix4x4.CreateTranslation(-at) * back * Matrix4x4.CreateTranslation(at);
        model.Bones[b].BindWorld = w;
        model.Bones[b].InverseBind = Matrix4x4.Invert(w, out var inv) ? inv : Matrix4x4.Identity;
        return model;
    }

    /// What the fit did, in one line for the notes.
    public static string Describe(Result fit, string clothPath)
    {
        string grown = string.Join("; ", fit.Moved.Where(kv => kv.Value.Any(x => x > 0)).Select(kv => $"{kv.Key}: {kv.Value.Count(x => x > 0)} particles given up to {kv.Value.Max() * 100:0.#} cm more range to rest on them"));
        string tied = string.Join("; ", fit.Tied.SelectMany(kv => kv.Value.Select(t => $"{kv.Key} tied end ({t})")));
        return $"hair over the equipment: {string.Join(", ", fit.Meshes)} in {clothPath} collide{(fit.Meshes.Count == 1 ? "s" : "")} with {string.Join(", ", fit.Shapes.Select(s => $"{s.Item} ({s.Name}, {s.Radius * 100:0.#} cm)"))}, so the hair rests on them; the game switches each with its piece"
               + (grown.Length > 0 ? ". " + grown : "") + (tied.Length > 0 ? ". " + tied : "");
    }

    /// One playable character of a mod as <see cref="ApplyToMod"/> left it: its cloth file, the long-hair meshes
    /// that are laid over the equipment, and whether the file was written now.
    public sealed record ModHair(string Player, string ClothPath, IReadOnlyList<string> Meshes, bool Changed);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SwapResult, List<ModHair>> ModFits = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SwapResult, FitPolicy> SwitchedOff = new();

    /// What <see cref="ApplyToMod"/> found per playable character (empty for any other result).
    public static IReadOnlyList<ModHair> Fits(SwapResult result) => ModFits.TryGetValue(result, out var f) ? f : [];

    /// <see cref="ApplyToMod"/> did nothing because its policy has the hair fit off (Settings › Mods, or the command
    /// line's --no-hair-over-equip): bug B11, the command line and the export now read the switch as the window does.
    public static bool WasSwitchedOff(SwapResult result) => SwitchedOff.TryGetValue(result, out _);

    /// One line for the status line and the log, in the user's words: what the fit of a library mod did.
    public static string Summary(SwapResult result, string modName)
    {
        if (WasSwitchedOff(result)) return $"“{modName}”: “Lay long hair over the equipment” is off in Settings › Mods, so the hair is left as it is";
        var fits = Fits(result);
        int now = fits.Where(f => f.Changed).Sum(f => f.Meshes.Count), all = fits.Sum(f => f.Meshes.Count);
        if (now > 0) return $"“{modName}”: long hair laid over the shield, sheath and sword on {now} hair {(now == 1 ? "mesh" : "meshes")}";
        if (result.Warnings.Count > 0) return $"“{modName}”: the long hair couldn't be fitted: {result.Warnings[0]}";
        if (all > 0) return $"“{modName}”: the long hair already lies over the equipment: unchanged";
        return $"“{modName}” has no long hair cloth: nothing to do";
    }

    /// The library mod's fix (an adapter of <see cref="PlayerFinish"/>: the mod's own files in, written back in
    /// place): for a mod the app didn't make as a swap, such as an imported reference mod, and the refit after its
    /// equipment was moved. For each age the mod holds a playable character for (a swap, <see cref="SwapFacts.Player"/>,
    /// or an import onto the player's own model and cloth names) with a cloth file of its own
    /// (Phive/Cloth/&lt;its model&gt;.…bphcl): the hair step of the module on the mod's files, in place (the cloth from
    /// its own kept ranges, <see cref="HairFitStore"/>; no body fit: <see cref="PlayerFinish.Inputs.BodyFit"/> off),
    /// and only what it changed written through <see cref="ModWrites"/> (each with its backup; the cloth raw, the
    /// pack compressed, as their names say) and the cloth's own ranges kept. The mod's models are never written here.
    /// Nothing is written when nothing changes (a body with no long hair: nothing). The caller holds the mod's write session.
    /// The mod's equipment offsets file that can't be read is refused (LibraryFileUnreadableException, as the
    /// Position panel's save is: EQ-N1), never read as "no turn" (bug B15).
    /// <param name="planOnly">fit in memory and say what would change (<see cref="Fits"/>, the notes); nothing is written</param>
    /// <param name="policy">the operation's fit policy (null: the app's settings, <see cref="FitPolicy.From"/>); with
    /// the hair fit off nothing is done (<see cref="WasSwitchedOff"/>)</param>
    public static SwapResult ApplyToMod(Studio studio, ModTarget target, Settings? settings = null, IReadOnlyCollection<string>? players = null, bool planOnly = false, FitPolicy? policy = null)
    {
        var res = new SwapResult();
        var fits = new List<ModHair>();
        ModFits.AddOrUpdate(res, fits);
        policy ??= FitPolicy.From(studio.Config);
        if (!policy.HairOverEquipment) { SwitchedOff.AddOrUpdate(res, policy); return res; }
        string romfs = Path.Combine(target.Root, "romfs");
        var modFiles = Directory.Exists(romfs) ? Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(romfs, f).Replace('\\', '/')).ToList() : [];
        byte[]? InMod(string p) => ModdedRomfs.Read(studio, p, target.Root)?.Plain;
        byte[]? InGame(string p) => ModdedRomfs.ReadGame(studio, p)?.Plain;
        foreach (var player in players ?? ["Player_Adult", "Player_Child"])
        {
            if (PlayerOf(studio, target, player, res.Notes) is not { } who) continue;
            var (modelPath, fmdb) = who;
            string clothPath = ResourcePaths.Cloth(fmdb);
            if (ModdedRomfs.Override(target.Root, clothPath) == null) { res.Notes.Add($"hair over the equipment: {fmdb} has no cloth file of its own in “{target.Name}”; nothing to fit"); continue; }
            // B15: the back point's turn comes from the offsets file; unreadable, the fit is refused (it would lay the
            // hair against a shield placement nobody can see)
            var offsets = EquipmentOffsets.Read(target.Root);
            if (offsets.Unreadable) throw new Workspace.LibraryFileUnreadableException(offsets);
            try
            {
                if (InMod(clothPath) is not { } cloth || InMod(modelPath) is not { } model) continue;
                var ch = PlayerFit.Characters(modFiles).FirstOrDefault(c => c.Model.Equals(modelPath, StringComparison.OrdinalIgnoreCase)) ?? new PlayerFit.Character(modelPath, [], [clothPath]);
                var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [modelPath] = model, [clothPath] = cloth };
                foreach (var p in ch.Tunics.Concat(ch.Cloth)) if (!files.ContainsKey(p) && InMod(p) is { } b) files[p] = b;
                var kept = HairFitStore.Load(target.Root, clothPath, out var keptProblem);
                bool? keptSwap = keptProblem == null ? HairFitStore.FromSwap(target.Root, clothPath, out keptProblem) : null;
                if (keptProblem != null) { res.Warnings.Add($"hair over the equipment: {player} not fitted: the hair's kept ranges couldn't be read ({keptProblem}); the hair is left as it is"); continue; }
                var done = PlayerFinish.Run(new PlayerFinish.Inputs
                {
                    Player = player, Character = ch, Files = files, Pack = InMod(ResourcePaths.ActorPack(player)),
                    Hair = new PlayerFinish.HairCloth(clothPath, keptSwap == true ? PlayerFinish.ClothOrigin.PlanCopy : PlayerFinish.ClothOrigin.ModsOwn, kept),
                    Placement = new PlayerFinish.Placement { BackTurn = EquipmentOffsets.Points(target.Root, fmdb).GetValueOrDefault("Pod_A").Turn },
                    Current = InMod, Game = InGame, Policy = policy, HairSettings = settings,
                    // "Fit long hair over equipment" changes the hair only: no body fit (detail levels, legwear) of the
                    // mod's models here; the hair is fitted on the model as the mod has it (as)
                    BodyFit = false,
                });
                res.Notes.AddRange(done.Notes);
                res.Warnings.AddRange(done.Warnings);
                fits.Add(new ModHair(player, clothPath, done.HairFit?.Meshes.ToList() ?? [], done.Files.ContainsKey(clothPath)));
                if (planOnly) continue;
                // only what the hair step changed is written: the cloth and the pack's cloth list (and the side-file);
                // a body with no long hair gets nothing (HairFitPathsTests.A_mod_without_long_hair_is_left_byte_for_byte)
                if (done.Kept is { Own.Count: > 0 } k) PlayerFinish.Keep(target.Root, k);
                foreach (var p in done.Produced.Where(p => done.Files.ContainsKey(p) && HairStepFile(p, clothPath, player)))
                    res.Written.Add(ModWrites.Write(studio, target, p, done.Files[p]));
                if (!done.Files.ContainsKey(clothPath)) res.Unchanged.Add(clothPath);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or NullReferenceException)
            {
                res.Warnings.Add($"hair over the equipment: {player} not fitted ({e.Message}); the hair is left as it is");
            }
        }
        return res;
    }

    /// A file the hair step of <see cref="PlayerFinish"/> puts out for one player: the hair cloth, the player's pack
    /// (its cloth list). The library fix writes these and nothing else.
    static bool HairStepFile(string path, string clothPath, string player) =>
        path.Equals(clothPath, StringComparison.OrdinalIgnoreCase) || path.Equals(ResourcePaths.ActorPack(player), StringComparison.OrdinalIgnoreCase);

    /// The playable character a library mod holds for <paramref name="player"/>: its swap's model and model name, or,
    /// for an import onto the player (ImportPipeline writes the player's own model and cloth names), the player's own.
    static (string Model, string Fmdb)? PlayerOf(Studio studio, ModTarget target, string player, List<string> notes)
    {
        if (SwapFacts.Player(studio, target.Root, player, notes) is { } swap) return (swap.NewModel, swap.Fmdb);
        string own = ResourcePaths.Model(player, player);
        return ModdedRomfs.Override(target.Root, own) != null && ModdedRomfs.Override(target.Root, ResourcePaths.Cloth(player)) != null ? (own, player) : null;
    }

    // ------------------------------------------------------------------ step 4 of PlayerFinish

    /// The hair step of <see cref="PlayerFinish"/>: one player's hair cloth fitted from files (<see cref="FitFiles"/>),
    /// the notes and warnings said into <paramref name="res"/>. Null when it couldn't be made (the warning says what
    /// the hair does instead); else the fit and, when the shapes aren't listed yet, the pack with them listed.
    internal static (Result Fit, byte[]? Pack)? Step(string player, byte[] cloth, string clothPath, byte[] modelPlain, byte[]? packPlain, Func<string, byte[]?> current, Func<string, byte[]?> game,
                                                     IReadOnlyDictionary<string, float[]>? own, Settings? settings, Vector3 backTurn, PlayerFinish.Outcome res, IReadOnlySet<string>? hairMeshes = null)
    {
        try
        {
            (Result Fit, byte[]? Pack) made;
            try { made = FitFiles(player, cloth, clothPath, modelPlain, packPlain, current, game, own, settings, backTurn, hairMeshes); }
            catch (FileNotFoundException) { res.Warnings.Add("hair over the equipment: the game's equipment couldn't be read; the hair is left as it is"); return null; }
            foreach (var n in made.Fit.Notes) res.Notes.Add(n);
            return made;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or NullReferenceException)
        {
            res.Warnings.Add($"hair over the equipment: not added ({e.Message}); the hair passes through the stowed equipment as before");
            return null;
        }
    }

    // ------------------------------------------------------------------ in the swap

    /// What a write keeps beside the mod once the cloth is there (<see cref="HairFitStore"/>, through
    /// <see cref="PlayerFinish.Keep"/>): the cloth's own ranges by mesh (none: nothing was fitted), and whether the
    /// cloth is the swap's own copy of the character's.
    public sealed record Kept(string ClothPath, IReadOnlyDictionary<string, float[]> Own, bool FromSwap);

    /// Whether the mod's player cloth is the swap's own copy of the character's cloth, so that it can be made again
    /// from the plan (which always gives the same bytes), or a cloth of the mod's own (a mod author's hair, as in an
    /// imported reference mod), which must be kept and fitted in place: what the write that made it kept says
    /// (<see cref="HairFitStore.FromSwap"/>), and with nothing kept, the mod's own (a mod imported
    /// with 1.5.3 or before, a package imported with the switch off, or a lost side-file could hold an author's hair
    /// variant that only a byte comparison of some values told from the plan's copy; fitted in place, the author's
    /// cloth is never replaced, and the plan's copy fitted in place gives the plan's fit anyway).
    /// <paramref name="inMod"/> and <paramref name="planCopy"/> are no longer compared; they stay for the callers.
    /// A side-file that can't be read counts as nothing kept here; <see cref="SwapCloth"/> refuses that case first.
    internal static bool FromThePlan(string? modRoot, string clothPath, byte[] inMod, byte[] planCopy) =>
        HairFitStore.FromSwap(modRoot, clothPath) ?? false;

    /// For a swap's write (<see cref="ModelSwap.Write"/> / WriteModel, PlayerFinish's swap adapter): which cloth the
    /// hair fit starts from. <paramref name="makesCloth"/>: this write makes the cloth (a whole swap); false: it writes
    /// the model alone (the Position panel's save, undo, reset and auto-fit) and the cloth is the mod's.
    ///  * a whole swap, or a model write over a mod whose cloth is the swap's own copy (<see cref="FromThePlan"/>):
    ///    the plan's copy of the character's cloth, never the mod's (that one carries the earlier fit), so one
    ///    placement always gives one file and moving the equipment back gives the earlier bytes;
    ///  * a model write over a mod with a cloth of its own (a mod author's): that cloth, in place, from its own
    ///    ranges kept in the mod; it is never replaced by the plan's copy;
    ///  * a model write over a mod with no cloth of that name, the switch off, or no player copy: none (null).
    /// <paramref name="start"/>: the cloth's bytes the fit starts from.
    internal static PlayerFinish.HairCloth? SwapCloth(SwapPlan plan, SwapBaseline B, bool makesCloth, SwapResult res, out byte[]? start)
    {
        start = null;
        if (!plan.IsPlayer || !plan.Options.HairOverEquipment || plan.Player is null) return null;
        if (PlayerCloth(plan) is not { } clothPath)
        {
            if (plan.Files.Any(f => ClothNameOf(f.RomfsPath) != null) || plan.Notes.Any(n => n.Contains("cloth", StringComparison.Ordinal)))
                res.Notes.Add("hair over the equipment: the player uses the character's own cloth file (no player copy), so its hair is left as it is");
            return null;
        }
        if (plan.Files.FirstOrDefault(f => f.RomfsPath == clothPath)?.Source is not SwapSource.Built made) return null;
        byte[]? inMod = B.Files.Mod(clothPath);
        if (!makesCloth && inMod == null) return null;
        // the side-file can't be read: which cloth this is, and its own ranges, aren't known; the hair is left as it is
        // (no guess from the bytes, B4/B7), and a whole swap still writes the plan's copy unfitted
        var said = HairFitStore.FromSwap(plan.ModRoot, clothPath, out var problem);
        var own = makesCloth ? null : HairFitStore.Load(plan.ModRoot, clothPath, out problem);
        if (problem != null) { res.Warnings.Add($"hair over the equipment: the hair's kept ranges couldn't be read ({problem}); the hair is left as it is"); return null; }
        bool fromPlan = makesCloth || (said ?? false);
        start = fromPlan ? made.Plain : inMod!;
        return new PlayerFinish.HairCloth(clothPath, fromPlan ? PlayerFinish.ClothOrigin.PlanCopy : PlayerFinish.ClothOrigin.ModsOwn, fromPlan ? null : own);
    }
}
