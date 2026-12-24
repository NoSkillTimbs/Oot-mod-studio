using OotModStudio.Gui.Shell2;
using OotModStudio.Import;

namespace OotModStudio.Gui;

/// Archives with no mod in them, dropped or opened: unpacked, and what to import picked when they hold more than one thing.
public sealed partial class MainForm
{
    /// <param name="Model">the model's file, unpacked</param>
    /// <param name="ByItself">it is the one the app takes from this archive unasked (so the archive stands for it)</param>
    /// <param name="Archive">another archive inside, unpacked</param>
    sealed record Unpacked(string? Model, bool ByItself, string[] Motions, string? Archive);

    /// What the user picked from an archive, unpacked; null when cancelled or it can't be read (said).
    async Task<Unpacked?> UnpackPackage(string archive)
    {
        string name = Path.GetFileName(archive);
        try
        {
            var (id, entries) = await Task.Run(() => { Mods.ModInspector.RoomFor(archive); return (FileIdentification.Identify(archive), FileIdentification.ListArchive(archive)); });
            if (entries == null)
            {
                Say(Repair.ToolRepair.SevenZip() == null && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? $"{name} needs 7-Zip (7-zip.org) to be read. Install it, or unpack the archive and import the folder."
                    : $"{name} can't be read: it is damaged, incomplete or locked with a password. Unpack it with 7-Zip, then import the folder.");
                return null;
            }
            var package = ModelPackage.Of(entries, id.Kind is FileKind.SourceModel or FileKind.OtrPack ? id.InnerPath : null, FileIdentification.IsExtra);
            if (!package.All.Any()) { Say($"{name} holds no model or animation to import."); return null; }
            if (PackagePicker.Pick(this, archive, package) is not { } part) return null;
            Log($"Unpacking {name}…");
            string folder = await Task.Run(() => ModelPackage.Open(archive));
            var files = part.Inner.Select(i => Path.GetFullPath(Path.Combine(folder, i.Replace('/', Path.DirectorySeparatorChar)))).Where(f => f.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(f)).ToArray();
            if (files.Length == 0) { Say($"{name}: {part.Inner[0]} wasn't found in the unpacked archive."); return null; }
            if (package.Archives.Contains(part)) return new(null, false, [], files[0]);
            if (package.Motions.Contains(part)) return new(null, false, files, null);
            return new(files[0], part.Inner[0] == id.InnerPath, [], null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) { Say(e.Message); return null; }
    }

    /// An archive that holds a model or motions: the model goes the way a drop of it goes, motions onto the picked character.
    async Task ImportFromArchive(FileIdentity id)
    {
        if (await UnpackPackage(id.Path) is not { } got) return;
        if (got.Archive != null) { await HandleIdentified(await Task.Run(() => FileIdentification.Identify(got.Archive))); return; }
        if (got.Motions.Length > 0) { await ImportMotions(got.Motions); return; }
        // the mod keeps the archive itself as its source only when the archive leads back to this model
        try { _fromArchive = got.ByItself ? id.Path : null; await ImportSourceModel(got.Model!); }
        finally { _fromArchive = null; }
    }

    /// Motion files onto the picked character's list, else into the animation window (which takes one).
    async Task ImportMotions(string[] files)
    {
        var into = CurrentTabName == "Model files" && _modelAnims.Selected != null ? _modelAnims : _chars.Selected != null ? _chars : null;
        if (into != null) { await QuickImportAnimations(into, files); return; }
        if (files.Length > 1) Toast(Tone.Info, $"Opening {Path.GetFileName(files[0])}. To add all {files.Length:N0} at once, pick a character first, then drop the archive again.");
        OpenAnimationImport(null, files[0]);
    }
}
