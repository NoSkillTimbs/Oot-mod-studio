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
/// With nothing left out the model's bytes are not touched (the golden baselines).
public static class SwapLeaveOut
{
    /// The parts of a model as the Parts list names them, in the model's order.
    public static List<string> Parts(byte[] plainModel) => Gui.PartGroups.Parts(Shapes(plainModel));

    /// The shape names the Parts list counts (game placeholders left out).
    static List<string> Shapes(byte[] plainModel) =>
        BfresBuilder.ReadShapes(plainModel).Where(s => s.Mesh.Lods.Count > 0 && s.Mesh.Mesh.VertexCount > 9).Select(s => s.Name).ToList();

    /// The shape names <paramref name="parts"/> stand for in the model.
    public static HashSet<string> ShapesOf(byte[] plainModel, IReadOnlyCollection<string> parts)
    {
        var want = parts.ToHashSet(StringComparer.Ordinal);
        return Gui.PartGroups.Fold(Shapes(plainModel)).Where(g => want.Contains(g.Part)).SelectMany(g => g.Meshes).ToHashSet(StringComparer.Ordinal);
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
        if (drop.Count == 0) return plainModel;
        var req = new BuildRequest { TemplateBfres = plainModel, RomfsPath = romfsPath, KeepPartNames = true };
        foreach (var s in drop) req.DropTemplateShapes.Add(s);
        var built = new BfresBuilder().Build(req);
        foreach (var w in built.Warnings) notes.Add("parts: " + w);
        notes.Add($"parts left out of the model: {string.Join(", ", parts.Where(have.Contains).Order(StringComparer.Ordinal))} ({drop.Count} shape(s), each kept as an empty stand-in under its name)");
        return built.Bfres;
    }
}
