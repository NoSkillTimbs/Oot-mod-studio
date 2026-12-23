using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Build;

/// How far head gear has to move to sit on an import's own head, never by reshaping the head. The game hangs every piece
/// of head gear on the player's Head_2, at the place it has on Link, so on a head shaped otherwise it floats or sinks.
/// Head_2 itself can't be moved for it: in play the game puts it back at the Head joint, and the face hangs from it. The
/// masks' own models are moved instead (<see cref="Swap.MaskSeat"/>).
///
/// The rule, in the bind pose:
///  * front/back: the middle of the hood's dome over the middle of the crown (from its front to its back, not the average
///    of its points: a hat's brim or a dense fringe would pull that forward), or up to as far off it as on Link, whose hair
///    reaches back under it; moved only as far as it is outside of that;
///  * up/down: with the game's Bunny Hood (the piece that sits on the crown) hung on Head_2, the underside of its top
///    (its <see cref="Dome"/>: not the rim down the back of the head) <see cref="Clearance"/> over the highest point of
///    the crown under it, or down to as deep in it as on Link; without the hood in the game files, the head's top as high over Head_2 as Link's is.
/// Side to side nothing moves (the head is on the model's centre line).
public static class HeadGearSeat
{
    public const string Bone = "Head_2";
    public const string HoodModel = "Model/Armor_Child_Mask_Bunny.Armor_Child_Mask_Bunny.bfres.zs";
    /// The hood's underside over the crown after the move (m).
    public const float Clearance = 0.003f;
    /// Moves under this aren't made (m), as EquipmentFit's dead zone.
    public const float DeadZone = 0.005f;

    public sealed record Seat(Vector3 Move, string Note);

    /// The move (model space, m) that seats head gear on a head drawn by <paramref name="head"/> (its points
    /// in bind), with Head_2 at <paramref name="head2World"/>; null when there is nothing to move, with the reason in
    /// <paramref name="why"/>. <paramref name="link"/>: the game's Link (his head points, his Head_2); <paramref name="hood"/>:
    /// the game's Bunny Hood model (null: the head-top rule).
    public static Seat? For(IReadOnlyList<Vector3> head, Matrix4x4 head2World, PreviewModel link, PreviewModel? hood, out string? why)
    {
        why = null;
        int lh2 = link.Bone(Bone);
        var linkHead = HeadPoints(link);
        if (lh2 < 0 || head.Count < 8 || linkHead.Count < 8) { why = head.Count < 8 ? "no part of the model follows its head" : $"Link's model has no {Bone}"; return null; }
        var at = head2World.Translation;
        var linkAt = link.Bones[lh2].BindWorld.Translation;
        var (top, crownZ) = Crown(head);
        var (linkTop, linkCrownZ) = Crown(linkHead);
        float dz = (crownZ - at.Z) - (linkCrownZ - linkAt.Z);   // Link's own difference cancels out
        float dy;
        string how;
        if (hood != null && hood.Bone(Bone) is int hb and >= 0 && Dome(hood, hb, link.Bones[lh2].BindWorld, linkTop) is { Count: > 0 } dome)
        {
            var own = dome.Select(p => Vector3.Transform(p, hood.Bones[hb].InverseBind * head2World).Z).ToList();
            float centred = crownZ - (own.Min() + own.Max()) / 2;
            dz = Math.Clamp(0, MathF.Min(dz, centred), MathF.Max(dz, centred));
            var moved = head2World; moved.Translation += new Vector3(0, 0, dz);
            if (Gap(dome, hood.Bones[hb].InverseBind * moved, head) is not { } gap) { why = "the Bunny Hood doesn't reach over the model's crown"; return null; }
            float linkGap = Gap(dome, hood.Bones[hb].InverseBind * link.Bones[lh2].BindWorld, linkHead) ?? Clearance;
            dy = Math.Clamp(0, MathF.Min(Clearance, linkGap) - gap, Clearance - gap);
            how = $"the Bunny Hood's top {gap * 100:+0.0;-0.0} cm over the crown before, {(gap + dy) * 100:+0.0;-0.0} cm after; on Link {linkGap * 100:+0.0;-0.0} cm, his hair going into it";
        }
        else
        {
            dy = (top - at.Y) - (linkTop - linkAt.Y);
            how = $"its head top {(top - at.Y) * 100:0.0} cm over {Bone} before, {(linkTop - linkAt.Y) * 100:0.0} cm after, as Link's";
        }
        var move = new Vector3(0, dy, dz);
        if (move.Length() < DeadZone) { why = $"head gear already sits on the model's head ({how})"; return null; }
        return new Seat(move, $"head gear: {Bone} (where the Bunny Hood and masks hang) moved {move.Y * 100:+0.0;-0.0} cm up and {move.Z * 100:+0.0;-0.0} cm forward onto the model's own crown ({how}); the head keeps its shape");
    }

    /// The points of a model drawn with its head (Head or a bone under it), in bind: corners of triangles with an area
    /// (the writer's empty placeholder parts, one point each, are left out).
    public static List<Vector3> HeadPoints(PreviewModel m)
    {
        int head = m.Bone("Head");
        var r = new List<Vector3>();
        if (head < 0) return r;
        bool Under(int b) { for (int n = 0; b >= 0 && n < 512; b = m.Bones[b].Parent, n++) if (b == head) return true; return false; }
        foreach (var me in m.Meshes)
        {
            var idx = me.IndicesAt(0);
            var used = new HashSet<int>();
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                var a = me.Positions[idx[t]]; var b = me.Positions[idx[t + 1]]; var c = me.Positions[idx[t + 2]];
                if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f) continue;
                used.Add((int)idx[t]); used.Add((int)idx[t + 1]); used.Add((int)idx[t + 2]);
            }
            foreach (int v in used)
            {
                int best = -1; float bw = 0;
                for (int k = 0; k < me.Influences; k++) if (me.Weights[v * me.Influences + k] > bw) { bw = me.Weights[v * me.Influences + k]; best = me.Bones[v * me.Influences + k]; }
                if (best >= 0 && Under(best)) r.Add(me.Positions[v]);
            }
        }
        return r;
    }

    /// The highest point and the front/back middle of the crown: halfway between the front and the back of the head's top
    /// <see cref="DomeDepth"/> (|x| under 6 cm), a tenth of the points left out at each end (a tuft, a brim's edge).
    internal static (float Top, float Z) Crown(IReadOnlyList<Vector3> head)
    {
        float top = head.Max(p => p.Y);
        var z = head.Where(p => p.Y > top - DomeDepth && MathF.Abs(p.X) < 0.06f).Select(p => p.Z).Order().ToList();
        return (top, z.Count > 0 ? (z[z.Count / 10] + z[z.Count - 1 - z.Count / 10]) / 2 : head.Average(p => p.Z));
    }

    /// How deep the hood's top reaches down from Link's head top (m): its dome over the crown. Its lower rim (down the
    /// back of the head) is left out of the measure: over a crown that sits lower or further forward than Link's, a
    /// column through the crown can pass the rim too, and the rim isn't what rests on the head.
    public const float DomeDepth = 0.06f;

    /// The hood's points on its Head_2 (its own model space) that form the dome over the crown, chosen on Link (hung on
    /// his Head_2 at <paramref name="linkHead2"/>: higher than <see cref="DomeDepth"/> under his head top).
    public static List<Vector3> Dome(PreviewModel hood, int hoodBone, Matrix4x4 linkHead2, float linkTop)
    {
        var map = hood.Bones[hoodBone].InverseBind * linkHead2;
        var res = new List<Vector3>();
        foreach (var hm in hood.Meshes)
            for (int v = 0; v < hm.Positions.Length; v++)
            {
                int best = -1; float bw = 0;
                for (int k = 0; k < hm.Influences; k++) if (hm.Weights[v * hm.Influences + k] > bw) { bw = hm.Weights[v * hm.Influences + k]; best = hm.Bones[v * hm.Influences + k]; }
                if (best == hoodBone && Vector3.Transform(hm.Positions[v], map).Y > linkTop - DomeDepth) res.Add(hm.Positions[v]);
            }
        return res;
    }

    /// The hood's clearance over the crown (m; negative: the head goes into it) with its points <paramref name="hood"/>
    /// (its model space) placed by <paramref name="map"/> (its Head_2's inverse bind times the wearer's Head_2): over every
    /// point of the crown, the hood's lowest point within 2 cm across, less the head's; the smallest. Null when the hood
    /// is over none of them.
    public static float? Gap(IReadOnlyList<Vector3> hood, Matrix4x4 map, IReadOnlyList<Vector3> head)
    {
        var hp = hood.Select(v => Vector3.Transform(v, map)).ToList();
        float top = head.Max(p => p.Y), res = float.MaxValue;
        foreach (var p in head.Where(p => p.Y > top - 0.03f && MathF.Abs(p.X) < 0.06f).Distinct())
        {
            float under = float.MaxValue;
            foreach (var q in hp) if ((q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z) < 0.0004f && q.Y < under) under = q.Y;
            if (under < float.MaxValue) res = MathF.Min(res, under - p.Y);
        }
        return res == float.MaxValue ? null : res;
    }
}
