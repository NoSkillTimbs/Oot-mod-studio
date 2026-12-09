using OotModStudio.Import;
using OotModStudio.Import.Write;

namespace OotModStudio.Gui;

/// Where the model a mod installs came from, as the Mods tab's Parts list tells it.
public enum ModPartsOrigin
{
    /// A 3D import (a build record in &lt;mod&gt;/.imports.json): its parts are the imported file's objects.
    Import,
    /// A character swap (the player's body or another character's): the source character's own game model.
    CharacterSwap,
    /// An item swap: the source item's own game model.
    ItemSwap,
    /// A model that came in made (a mod package from a zip, a copied game file): no source to rebuild from.
    Ready,
}

/// One part of the list: a mesh (its material splits folded in) and whether the model has it.
public sealed record ModPart(string Name, bool Kept);

/// What the Parts list shows for one model of a mod.
/// <param name="RomfsPath">the model the list is for: the preview's pick, or for an import the character's model its
/// build record is kept under (what a rebuild targets; an own-shape import onto the player shows its own model file,
/// Model/Player_Adult.Player_Import_Adult, recorded as the record's Build.Model)</param>
/// <param name="CanRebuild">the parts can be ticked and the model rebuilt without the unticked ones</param>
/// <param name="Note">the line under the list: how to leave a part out, or why it can't be done here</param>
/// <param name="Build">the build record's settings (an import), else null</param>
public sealed record ModPartsView(string RomfsPath, ModPartsOrigin Origin, IReadOnlyList<ModPart> Parts, bool CanRebuild, string Note, BuildSettings? Build);

/// The Mods tab's Parts list for the model the preview shows. Before 2026-11-26 the list showed the parts of every
/// 3D-import record of the mod whatever model was shown (a swap mod with a Malon import left in it listed that import's
/// parts, young Link's meshes among them, under Dampé's body), and never a swap's body, which has no record. Now:
/// the shown model's own record when it is an import (rebuilt from its source) or a swap (2026-11-26: a swap writes a
/// record, SwapBuild.Record, and is made again without the unticked parts), else the meshes of the file the mod
/// installs, as that file names them, listed only (a swap made before swaps had records; a package has no source).
/// A swap's parts are its record's (the source model's parts), so the empty stand-ins a left-out part keeps in the
/// file are never listed as parts: the parts they stand for are listed unticked.
public static class ModPartsSource
{
    public const string RebuildNote = "Untick a part to leave it out; the model is rebuilt from its source.";
    public const string SourceGoneNote = "Its source file is no longer there, so parts can't be left out: import the file again to change them.";
    /// A swap with a build record: its parts can be left out.
    public const string SwapRebuildNote = "Untick a part to leave it out; the swap is made again without it.";
    /// A swap made before swaps kept a record: listed only.
    public const string CharacterSwapNote = "This character was swapped in before parts could be left out, so its parts are listed only: swap it again to change them.";
    public const string ItemSwapNote = "This item was swapped in before parts could be left out, so its parts are listed only: swap it again to change them.";
    public const string UnreadableNote = "Its parts couldn't be read";
    public const string ReadyNote ="This model came ready-made with no source to rebuild it from, so its parts are listed only.";

    /// The list for <paramref name="romfsPath"/> of the mod in <paramref name="modFolder"/>; <paramref name="file"/> is
    /// the model file on disk; <paramref name="readPlain"/> reads it decompressed (file, romfs path). Never throws.
    public static ModPartsView For(string modFolder, string file, string romfsPath, Func<string, string, byte[]> readPlain)
    {
        BuildSettings? build = null; string target = romfsPath;
        try
        {
            // the record is keyed by the character's own model; an own-shape import onto the player writes its model under
            // a name of its own (Model/Player_Adult.Player_Import_Adult), which the record keeps as Build.Model
            var records = BuildRecords.ForMod(modFolder);
            var hit = records.FirstOrDefault(kv => string.Equals(kv.Key, romfsPath, StringComparison.OrdinalIgnoreCase) && kv.Value.Build != null);
            if (hit.Value == null) hit = records.FirstOrDefault(kv => kv.Value.Build?.Model is { } m && string.Equals(m, romfsPath, StringComparison.OrdinalIgnoreCase));
            build = hit.Value?.Build;
            if (build != null) target = hit.Key;
        }
        catch { }
        if (build != null)
        {
            var leftOut = new HashSet<string>(build.LeftOut ?? [], StringComparer.Ordinal);
            var names = build.Parts ?? PartsOfFile(file, romfsPath, readPlain, out _);
            foreach (var l in leftOut) if (!names.Contains(l)) names = [.. names, l];
            if (Import.Swap.SwapBuild.IsSwap(build))
            {
                var kind = Import.Swap.SwapBuild.IsItem(build) ? ModPartsOrigin.ItemSwap : ModPartsOrigin.CharacterSwap;
                return new(target, kind, names.Select(n => new ModPart(n, !leftOut.Contains(n))).ToList(), true, SwapRebuildNote, build);
            }
            bool can = SourceAvailable(build, modFolder);
            return new(target, ModPartsOrigin.Import, names.Select(n => new ModPart(n, !leftOut.Contains(n))).ToList(), can, can ? RebuildNote : SourceGoneNote, build);
        }
        var origin = OriginOf(romfsPath);
        var parts = PartsOfFile(file, romfsPath, readPlain, out string? error);
        string note = error != null ? $"{UnreadableNote} ({error})."
                    : origin switch { ModPartsOrigin.CharacterSwap => CharacterSwapNote, ModPartsOrigin.ItemSwap => ItemSwapNote, _ => ReadyNote };
        return new(romfsPath, origin, parts.Select(n => new ModPart(n, true)).ToList(), false, note, null);
    }

    /// What made a model with no build record, from its file name: Model/&lt;project&gt;.Player_&lt;Name&gt;_&lt;Age&gt; is a
    /// player swap's body, Model/&lt;project&gt;.Swap_&lt;target&gt; a swap onto a character or an item; anything else came
    /// in made.
    public static ModPartsOrigin OriginOf(string romfsPath)
    {
        string[] name = Path.GetFileName(romfsPath).Split('.');
        if (name.Length < 3) return ModPartsOrigin.Ready;
        string project = name[0], fmdb = name[1];
        if (fmdb.StartsWith("Player_", StringComparison.Ordinal) && project != fmdb && (!project.StartsWith("Player_", StringComparison.Ordinal) || Import.Swap.ModelSwap.IsLinkOnLink(romfsPath)))
            return ModPartsOrigin.CharacterSwap;
        if (fmdb.StartsWith("Swap_", StringComparison.Ordinal) && fmdb.Length > "Swap_".Length)
        {
            string target = fmdb["Swap_".Length..];
            return target.StartsWith("Npc_", StringComparison.Ordinal) || target.StartsWith("Enemy_", StringComparison.Ordinal) || target.StartsWith("Player", StringComparison.Ordinal)
                ? ModPartsOrigin.CharacterSwap : ModPartsOrigin.ItemSwap;
        }
        return ModPartsOrigin.Ready;
    }

    /// The source a rebuild reads is there: a game model (a romfs path), the recorded file, or the mod's own source copy
    /// (&lt;mod&gt;/source), as RebuildModel looks for it.
    static bool SourceAvailable(BuildSettings s, string modFolder)
    {
        string? source = s.Source;
        if (source != null && source.StartsWith("Model/", StringComparison.Ordinal)) return true;
        if (source != null && File.Exists(source)) return true;
        try { return FileIdentification.FindSourceModel(Path.Combine(modFolder, "source")) != null; } catch { return false; }
    }

    /// The parts of a built model file: its meshes (game placeholders left out), material splits folded.
    static List<string> PartsOfFile(string file, string romfsPath, Func<string, string, byte[]> readPlain, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(file)) { error = "the file isn't in the mod"; return []; }
            var names = BfresBuilder.ReadShapes(readPlain(file, romfsPath))
                .Where(s => s.Mesh.Lods.Count > 0 && s.Mesh.Mesh.VertexCount > 9).Select(s => s.Name).ToList();
            return PartGroups.Parts(names);   // a mesh's material splits ("Body_1") are one part, as everywhere else
        }
        catch (Exception e) { error = e.Message; return []; }
    }
}
