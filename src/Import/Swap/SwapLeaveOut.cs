using OotModStudio.Import.Write;

namespace OotModStudio.Import.Swap;

/// Parts of a swap's source model left out of the new model (the Mods tab's Parts list, <see cref="SwapOptions.LeftOutMeshes"/>).
///  * A part is a mesh name with its material splits folded ("Body", "Body_1" are one part: <see cref="Gui.PartGroups"/>),
///    the shapes the Parts list shows (a shape with a detail level and more than 9 vertices: game placeholders are no
///    parts), so the names the list ticks are the names left out.
///  * Every shape of a part left out is dropped from the source model before the swap's bones are added, through the
///    importer's own writer (<see cref="BfresBuilder"/>): the shapes kept are copied byte for byte, and each dropped
///    one keeps its name as an empty stand-in (one zero-area triangle per detail level), because the game shows and
///    hides parts by name (the player's hide groups, the masks) and a missing name stops it loading the character.
///    So the new model, its Goron and Zora tunic copies (made from it), the pause menu's player (the same model) and
///    every detail level lack the part, and the hide groups still find every name.
///  * Cloth: the cloth files and the pack's cloth settings are not changed. The game's cloth moves bones (the swap
///    keeps every bone), not the model's shapes, so a cloth whose mesh is left out still moves its bones and shows
///    nothing (not checked in game). The hair fit lays the hair cloth over the equipment as before.
///  * The size table (RESTBL) is made at install from the file as written (<see cref="Restbl.RestblScan"/>), so the
///    smaller model gets its own size there; nothing to keep by hand.
///  * What the character holds (<see cref="HeldWeapon"/>: a Moblin's spear) is one part of its own,
///    <see cref="HeldWeapon.Part"/>, whatever shapes it is in, and is left out unless the list says otherwise
///    (<see cref="ModelSwap"/>'s LeftOutFor): the weapon is the old character's, not the body's.
/// With nothing left out the model's bytes are not touched (the golden baselines).
public static class SwapLeaveOut
{
    /// The parts of a model as the Parts list names them, in the model's order.
    public static List<string> Parts(byte[] plainModel)
    {
        var held = HeldWeapon.In(plainModel);
        var parts = Gui.PartGroups.Parts(Shapes(plainModel, held));
        if (held.Count > 0) parts.Add(HeldWeapon.Part);
        return parts;
    }

    /// The shape names the Parts list counts (game placeholders and the shapes that are only held left out).
    static List<string> Shapes(byte[] plainModel, List<HeldWeapon.Piece> held) =>
        BfresBuilder.ReadShapes(plainModel).Where(s => s.Mesh.Lods.Count > 0 && s.Mesh.Mesh.VertexCount > 9 && !held.Any(h => h.Rest == null && h.Shape == s.Name)).Select(s => s.Name).ToList();

    /// The shape names <paramref name="parts"/> stand for in the model.
    public static HashSet<string> ShapesOf(byte[] plainModel, IReadOnlyCollection<string> parts)
    {
        var want = parts.ToHashSet(StringComparer.Ordinal);
        var held = HeldWeapon.In(plainModel);
        var res = Gui.PartGroups.Fold(Shapes(plainModel, held)).Where(g => want.Contains(g.Part)).SelectMany(g => g.Meshes).ToHashSet(StringComparer.Ordinal);
        if (want.Contains(HeldWeapon.Part)) res.UnionWith(held.Where(h => h.Rest == null).Select(h => h.Shape));
        return res;
    }

    /// The model without <paramref name="parts"/> (each part's shapes as empty stand-ins under their names), and in
    /// <paramref name="notes"/> what was left out; a part the model doesn't have is said and skipped. The bytes as
    /// they are when nothing is left out.
    public static byte[] Apply(byte[] plainModel, string romfsPath, IReadOnlyCollection<string> parts, ICollection<string> notes)
    {
        if (parts.Count == 0) return plainModel;
        var have = Parts(plainModel).ToHashSet(StringComparer.Ordinal);
        foreach (var p in parts.Where(p => !have.Contains(p)).Order(StringComparer.Ordinal))
            notes.Add($"parts: {p} isn't one of the model's parts, so there was nothing to leave out");
        var drop = ShapesOf(plainModel, parts);
        // a weapon in one mesh with the body (a Lizalfos's sword): the mesh is written again without it
        var cut = parts.Contains(HeldWeapon.Part) ? HeldWeapon.In(plainModel).Where(h => h.Rest != null && !drop.Contains(h.Shape)).ToList() : [];
        if (drop.Count + cut.Count == 0) return plainModel;
        var req = new BuildRequest { TemplateBfres = plainModel, RomfsPath = romfsPath, KeepPartNames = true };
        foreach (var s in drop.Concat(cut.Select(c => c.Shape))) req.DropTemplateShapes.Add(s);
        if (cut.Count > 0) req.Materials = new Materials.MaterialPlan();
        foreach (var c in cut)
        {
            c.Rest!.Mesh.Name = c.Shape; c.Rest.Mesh.Material = HeldWeapon.AsInGame(req.Materials!, c.Material);
            req.Meshes.Add(c.Rest);
        }
        var built = new BfresBuilder().Build(req);
        foreach (var w in built.Warnings) notes.Add("parts: " + w);
        notes.Add($"parts left out of the model: {string.Join(", ", parts.Where(have.Contains).Order(StringComparer.Ordinal))} ({drop.Count} shape(s), each kept as an empty stand-in under its name{(cut.Count > 0 ? $"; cut out of {string.Join(", ", cut.Select(c => c.Shape))}" : "")})");
        return built.Bfres;
    }
}
