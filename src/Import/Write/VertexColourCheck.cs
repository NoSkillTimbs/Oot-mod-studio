using System.Numerics;

namespace OotModStudio.Import.Write;

/// COL-N64SHADE (colour review 11-27): what happens to a source's own vertex colours, said in plain words.
/// Facts (read on the dump 11-27, see the report): the game's shaders read vertex colour attribute _c0 only on some
/// materials (Link's face, hair, eyebrows, eyelashes, teeth and far boots do; his cloth, gloves, skin and metal don't),
/// and on its own models _c0 holds shading masks, not paint - what a shader does with painted colours is not known.
/// The import's "Keep the file's vertex colours" switch decides whether they are written; this says where they can't show.
public static class VertexColourCheck
{
    /// True when some vertex colour isn't white (Blender adds plain white to everything; white changes nothing).
    public static bool NotWhite(Vector4[]? colours)
    {
        if (colours == null) return false;
        foreach (var c in colours) if (c.X < 0.98f || c.Y < 0.98f || c.Z < 0.98f) return true;
        return false;
    }

    /// The warning for one written part whose own (file) colours aren't white, or null when they reach a material that
    /// reads them. <paramref name="layoutHasColour"/>: the game part layout the part is written with has a _c0 attribute.
    public static string? ForPart(string part, string material, bool materialReads, bool layoutHasColour)
    {
        if (!layoutHasColour)
            return $"{part}: its vertex colours are not written - the game part it is laid out like has no colour attribute (bake them into its texture to keep them; the app has no vertex-colour baker yet).";
        if (!materialReads)
            return $"{part}: its vertex colours are written, but the game material it borrows ({material}) doesn't read vertex colours, so they won't show (bake them into its texture to keep them; the app has no vertex-colour baker yet).";
        return null;
    }

    /// The warning when the switch is off and parts lose colours that aren't white (N64 shade colours, painted GLBs).
    public static string? Dropped(IEnumerable<string> parts)
    {
        var list = parts.ToList();
        if (list.Count == 0) return null;
        return $"{list.Count} part(s) have vertex colours that aren't white ({string.Join(", ", list.Take(4))}{(list.Count > 4 ? "…" : "")}); they are left out because \"Keep the file's vertex colours\" is off, so their colour is lost.";
    }
}
