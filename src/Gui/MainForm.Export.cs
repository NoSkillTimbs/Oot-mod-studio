using OotModStudio.Models;
using OotModStudio.Preview;
using OotModStudio.Preview.Export;

namespace OotModStudio.Gui;

/// "Export to Blender (.glb)…" for models (Models tab), mod files (Workshop) and catalog entries (Characters/Items).
public sealed partial class MainForm
{
    const string ExportGlbText = "Export to Blender (.glb)…";

    /// The last model exported in this run (the guide waits for it).
    string? _lastGlb;

    static bool IsExportableModel(string romfsPath) =>
        romfsPath.Contains(".bfres", StringComparison.OrdinalIgnoreCase) && !romfsPath.Contains(".anim.", StringComparison.OrdinalIgnoreCase)
        && !romfsPath.EndsWith(".mc", StringComparison.OrdinalIgnoreCase);

    /// Asks where to save, then loads the model and writes the .glb plus a "_textures" folder of PNGs.
    /// <paramref name="modRomfs"/> is searched for textures before the game, so a mod's recoloured textures come along.
    async Task ExportToBlender(string romfsPath, Func<byte[]> readRaw, string? modRomfs)
    {
        string name = GltfExporter.ModelName(romfsPath);
        string glb;
        using (var d = new SaveFileDialog { Title = "Export to Blender", Filter = "glTF binary (*.glb)|*.glb", FileName = name + ".glb", OverwritePrompt = true })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            glb = d.FileName;
        }
        _status.Text = $"Exporting {name}…";
        try
        {
            var result = await Task.Run(() =>
            {
                if (!_studio.EnsureExternalStrings()) throw new InvalidOperationException("Set the game dump (.nup) in Settings so OoT model names can be read.");
                var raw = readRaw();
                var plain = raw.Length > 4 && raw[0] == 0x28 && raw[1] == 0xB5 ? _studio.Game.Decompress(raw, romfsPath) : raw;
                var model = PreviewModelLoader.Load(plain, name);
                return GltfExporter.Export(model, CreateTextureLibrary(ModFileIn(modRomfs)), glb);
            });
            _lastGlb = glb;
            Log(GltfExporter.Describe(result));
            foreach (var w in result.Warnings) Log("  warning: " + w);
            Log("  In Blender: File > Import > glTF 2.0 (.glb/.gltf).");
        }
        catch (Exception e) { Log($"Export of {romfsPath} failed: {e.Message}"); }
        finally { _status.Text = ""; }
    }

    Task ExportModelEntry(ModelEntry e)
    {
        string? modRomfs = e.DiskPath != null && e.Source is FolderSource fs && Directory.Exists(Path.Combine(fs.Root, "romfs")) ? Path.Combine(fs.Root, "romfs") : null;
        return ExportToBlender(e.RomfsPath, e.ReadRaw, modRomfs);
    }
}
