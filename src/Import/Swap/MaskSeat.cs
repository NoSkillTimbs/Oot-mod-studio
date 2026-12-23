using System.Numerics;
using OotModStudio.Import.Build;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// Masks on an import onto Young Link. The game hangs every worn mask on the player's Head_2, at the place it has on
/// Link's head, so on a head shaped otherwise the Bunny Hood floats and the face masks miss the eyes. Head_2 can't be
/// moved for it: in play the game puts it back at the Head joint, and the face hangs from it. So the masks move instead:
/// the mod carries the worn masks' own models with their vertices moved. The shop's and other wearers' masks are files
/// of their own (_Shop, _NPC) and stay as they are.
///
/// Where: the Bunny Hood on the crown (<see cref="HeadGearSeat"/>), every other mask over the eyes (<see cref="EquipmentFit"/>),
/// then all of them moved on by the face point's position set by hand (Characters › Equipment › Position).
/// The hood's ears keep their joints (its clips set their places), so they swing about a point off by the move.
public static class MaskSeat
{
    public const string Player = "Player_Child";
    const string Prefix = "Model/Armor_Child_Mask_", Ext = ".bfres.zs";

    public static bool For(string player) => player == Player;

    /// The models of the masks Young Link wears: Model/X.X.bfres.zs, not the _Shop and _NPC ones.
    public static List<string> Worn(IEnumerable<string> gamePaths) => gamePaths.Where(p =>
    {
        if (!p.StartsWith(Prefix, StringComparison.Ordinal) || !p.EndsWith(Ext, StringComparison.Ordinal)) return false;
        var parts = p["Model/".Length..^Ext.Length].Split('.');
        return parts.Length == 2 && parts[0] == parts[1];
    }).Order(StringComparer.Ordinal).ToList();

    /// The model has its face point where the game puts it in play. (Mods built with an older version, or with a kept
    /// position, have it moved: that move is to be taken out.)
    public static bool AtHead(PreviewModel m) =>
        m.Bone(EquipmentFit.FaceBone) is not (>= 0 and var i) || m.Bones[i].Translation.Length() < 1e-4f && MathF.Abs(m.Bones[i].Rotation.W) > 0.999999f;

    /// What a move and turn of the face point (rest world <paramref name="point"/>) does to a mask hung on it, in the point's space.
    static Matrix4x4 Shift(Matrix4x4 point, Vector3 move, Vector3 turn) =>
        Matrix4x4.Invert(point, out var back) ? EquipmentOffsets.Placed(point, move, turn) * back : Matrix4x4.Identity;

    /// Takes the position set by hand back off a mask read from the mod: goes after the mask's inverse bind.
    public static Matrix4x4 Off(Matrix4x4 point, EquipmentOffsets.Point? kept) =>
        kept is { State: EquipmentOffsets.State.HandSet } k && Matrix4x4.Invert(Shift(point, k.Offset, k.Turn), out var off) ? off : Matrix4x4.Identity;

    /// <paramref name="mask"/> (plain) drawn where it would be with the wearer's face point (rest world
    /// <paramref name="point"/>) moved and turned, first by <paramref name="own"/>, then by <paramref name="hand"/>. Null, with why in <paramref name="notes"/>, when it can't be written.
    public static byte[]? Placed(byte[] mask, Matrix4x4 point, (Vector3 Move, Vector3 Turn) own, (Vector3 Move, Vector3 Turn) hand, ICollection<string> notes)
    {
        var model = PreviewModelLoader.Load(mask, "mask");
        int b = model.Bone(EquipmentFit.FaceBone) is >= 0 and var f ? f : model.Bone("Head");
        if (b < 0) { notes.Add("no head joint to place it by"); return null; }
        var map = model.Bones[b].InverseBind * Shift(point, own.Move, own.Turn) * Shift(point, hand.Move, hand.Turn) * model.Bones[b].BindWorld;
        return GearSize.MovedCopy(mask, model, (_, _, was) => Vector3.Transform(was, map), null, null, notes, "mask");
    }

    /// The worn masks placed on <paramref name="model"/> (the import as built, its face point at its head).
    /// <paramref name="kept"/>: the face point's kept position. <paramref name="leave"/>: masks that aren't the game's
    /// in this mod (the user's own), left alone.
    public static List<(string Rel, byte[] Plain)> Make(Studio studio, PreviewModel model, EquipmentOffsets.Point? kept, Func<string, bool> leave,
                                                        ICollection<string> notes, ICollection<string> warnings, CancellationToken cancel = default)
    {
        var res = new List<(string, byte[])>();
        byte[]? Game(string p) => ModdedRomfs.ReadGame(studio, p)?.Plain;
        int h2 = model.Bone(EquipmentFit.FaceBone);
        if (studio.Vanilla == null || h2 < 0) return res;
        var point = model.Bones[h2].BindWorld;
        (Vector3 Move, Vector3 Turn)? hood = null, face = null;
        (Vector3 Move, Vector3 Turn)? hand = kept is { State: EquipmentOffsets.State.HandSet } k ? (k.Offset, k.Turn) : null;
        var gear = EquipmentFit.Load(Player, Game, Game);
        if (gear == null) return res;
        if (Game(HeadGearSeat.HoodModel) is { } hoodPlain
            && HeadGearSeat.For(HeadGearSeat.HeadPoints(model), point, gear.Link, PreviewModelLoader.Load(hoodPlain, "hood"), out _) is { } seat) hood = (seat.Move, Vector3.Zero);
        gear.Items.RemoveAll(i => i.Bone != EquipmentFit.FaceBone);
        gear.Poses.RemoveAll(p => p.Name != "mask");
        if (gear.Items.Count > 0)
        {
            var fit = EquipmentFit.Fit(model, gear, cancel: cancel);
            var at = (Move: fit.Offsets.GetValueOrDefault(EquipmentFit.FaceBone), Turn: fit.Turns.GetValueOrDefault(EquipmentFit.FaceBone));
            if (!EquipmentOffsets.IsZero(at.Move) || !EquipmentOffsets.IsZeroTurn(at.Turn)) face = at;
        }
        int hoods = 0, faces = 0;
        foreach (var rel in Worn(studio.Vanilla.Paths))
        {
            cancel.ThrowIfCancellationRequested();
            bool isHood = rel == HeadGearSeat.HoodModel;
            var own = isHood ? hood : face;
            if (own == null && hand == null) continue;
            if (leave(rel)) { warnings.Add($"masks: {Path.GetFileName(rel).Split('.')[0]} is this mod's own, so it wasn't moved onto the model's head"); continue; }
            var why = new List<string>();
            byte[]? made = null;
            try { if (Game(rel) is { } plain) made = Placed(plain, point, own ?? default, hand ?? default, why); }
            catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException) { why.Add(e.Message); }
            if (made == null) { warnings.Add($"masks: {Path.GetFileName(rel).Split('.')[0]} stays where it sits on Link ({string.Join("; ", why)})"); continue; }
            res.Add((rel, made));
            if (isHood) hoods++; else faces++;
        }
        static string Cm(Vector3 v) => FormattableString.Invariant($"{v.Y * 100:+0.0;-0.0;0} cm up, {v.Z * 100:+0.0;-0.0;0} cm forward");
        if (hoods > 0 && hood != null) notes.Add($"masks: the Bunny Hood moved onto the model's own head ({Cm(hood.Value.Move)})");
        if (faces > 0 && face != null) notes.Add($"masks: {faces} face mask(s) moved onto the model's own face ({Cm(face.Value.Move)})");
        if (hand is { } by && res.Count > 0) notes.Add($"masks: moved on by the position set by hand ({Cm(by.Move)})");
        return res;
    }

    /// Which masks of the mod at <paramref name="modRoot"/> are not the ones <paramref name="player"/>'s import moved: another
    /// import's or an item swap's, and any file that isn't as it was written here (put in by hand, or edited since).
    public static Func<string, bool> TheUsers(string modRoot, string player)
    {
        string key = ResourcePaths.Model(player, player); var builds = BuildRecords.ForMod(modRoot);
        var others = builds.Where(r => r.Key != key).ToList(); var own = builds.GetValueOrDefault(key);
        return rel => others.Any(r => r.Key == rel || r.Value.Files.Contains(rel, StringComparer.OrdinalIgnoreCase))
                      || ModdedRomfs.Override(modRoot, rel) is { } file && !(own?.Build?.Masks is { } mine ? mine.GetValueOrDefault(rel) == Sha(File.ReadAllBytes(file)) : own?.Files.Contains(rel, StringComparer.OrdinalIgnoreCase) == true);
    }

    static string Sha(byte[] file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));

    /// The masks among <paramref name="written"/> (as in the mod: packed), for the build's record. Null when there are none.
    public static Dictionary<string, string>? Record(IEnumerable<(string Rel, byte[] File)> written)
    {
        var masks = Worn(written.Select(w => w.Rel)).ToHashSet(StringComparer.Ordinal);
        return masks.Count == 0 ? null : written.Where(w => masks.Contains(w.Rel)).ToDictionary(w => w.Rel, w => Sha(w.File), StringComparer.Ordinal);
    }

    /// Takes the masks the import moved out of the mod: another model is worn now. The removed files, for the caller's undo.
    public static List<ModWrite> TakeOut(Studio studio, ModTarget target, IEnumerable<string>? but = null)
    {
        var leave = TheUsers(target.Root, Player); var kept = but?.ToHashSet(StringComparer.Ordinal) ?? [];
        return [.. Worn(studio.Vanilla?.Paths ?? []).Where(m => !kept.Contains(m) && ModdedRomfs.Override(target.Root, m) != null && !leave(m)).Select(m => ModWrites.Remove(target, m)).OfType<ModWrite>()];
    }
}
