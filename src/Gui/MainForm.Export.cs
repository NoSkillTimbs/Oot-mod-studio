using OotModStudio.Catalog;
using OotModStudio.Models;
using OotModStudio.Preview;
using OotModStudio.Preview.Export;

namespace OotModStudio.Gui;

/// "Export to Blender (.glb)…" for models (Models tab), mod files (Workshop) and catalog entries (Characters/Items).
public sealed partial class MainForm
{
    const string ExportGlbText = "Export to Blender (.glb)…";

    /// Tests: the file to write, instead of asking.
    internal static Func<string, string>? ExportFileForTests;

    /// The last model exported in this run (the guide waits for it).
    string? _lastGlb;

    static bool IsExportableModel(string romfsPath) =>
        romfsPath.Contains(".bfres", StringComparison.OrdinalIgnoreCase) && !romfsPath.Contains(".anim.", StringComparison.OrdinalIgnoreCase)
        && !romfsPath.EndsWith(".mc", StringComparison.OrdinalIgnoreCase);

    /// Asks where to save, then loads the model and writes the .glb plus a "_textures" folder of PNGs.
    /// <paramref name="modRomfs"/> is searched for textures before the game, so a mod's recoloured textures come along;
    /// <paramref name="modFile"/>, when given, says where a texture is instead (a romfs path's file, null = the game's).
    async Task ExportToBlender(string romfsPath, Func<byte[]> readRaw, string? modRomfs, Func<string, string?>? modFile = null, string? whose = null)
    {
        string name = GltfExporter.ModelName(romfsPath);
        string glb;
        if (ExportFileForTests is { } test) glb = test(name);
        else using (var d = new SaveFileDialog { Title = "Export to Blender", Filter = "glTF binary (*.glb)|*.glb", FileName = name + ".glb", OverwritePrompt = true })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            glb = d.FileName;
        }
        _status.Text = $"Exporting {name}…";
        try
        {
            var result = await Task.Run(() =>
            {
                if (!_studio.EnsureExternalStrings()) throw new InvalidOperationException("Set the game dump in Settings so OoT model names can be read.");
                var raw = readRaw();
                var plain = raw.Length > 4 && raw[0] == 0x28 && raw[1] == 0xB5 ? _studio.Game.Decompress(raw, romfsPath) : raw;
                var model = PreviewModelLoader.Load(plain, name);
                return GltfExporter.Export(model, CreateTextureLibrary(modFile ?? ModFileIn(modRomfs)), glb);
            });
            _lastGlb = glb;
            Log((whose != null ? $"{whose}'s model: " : "") + GltfExporter.Describe(result));
            foreach (var w in result.Warnings) Log("  warning: " + w);
            Log("  In Blender: File > Import > glTF 2.0 (.glb/.gltf).");
        }
        catch (Exception e) { Log($"Export of {romfsPath} failed: {e.Message}"); }
        finally { _status.Text = ""; }
    }

    /// A character or item as the Models tab shows it: with "Show mods" on, the model and textures the mods give it
    /// (the working mod counts as installed), else the game's.
    internal async Task ExportShown(CatalogEntry e)
    {
        bool mods = ViewFor(e).ShowMods.Checked;
        var at = await ResolveCatalogModel(e, mods);
        _ = Winners;   // made on this thread, read on the pool
        await ExportToBlender(at.Path,
            () => at.From != null ? File.ReadAllBytes(at.From.File) : _studio.Vanilla!.Read(at.Path) ?? throw new FileNotFoundException($"{at.Path} isn't in the game dump."),
            null, mods ? rel => Winners.Winner(rel, workshopFirst: true)?.File : null, at.From?.Mod.Name);
    }

    Task ExportModelEntry(ModelEntry e)
    {
        string? modRomfs = e.DiskPath != null && e.Source is FolderSource fs && Directory.Exists(Path.Combine(fs.Root, "romfs")) ? Path.Combine(fs.Root, "romfs") : null;
        return ExportToBlender(e.RomfsPath, e.ReadRaw, modRomfs);
    }
}
