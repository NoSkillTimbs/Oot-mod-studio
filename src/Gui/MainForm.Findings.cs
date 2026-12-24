using OotModStudio.Gameplay;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Check;
using OotModStudio.Import.Mesh;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

// What the gameplay viewer found: the findings and their watch, and "Try this fix". A fix opens the import with
// the change made and visible; the user saves it, and only then is the finding corrected and are its pictures deleted.
public sealed partial class MainForm
{
    GameplayFindings _findings = null!;
    internal GameplayFindings Findings => _findings;

    void InitFindings()
    {
        _findings = new GameplayFindings(_inspection, _gamePictures);
        var watch = new FindingsWatch(_inspection, _gameplay, _findings, (_, file, romfs) =>
        {
            var model = PreviewModelLoader.Load(_studio.Game.Decompress(File.ReadAllBytes(file), "Model/" + Path.GetFileName(file)), Path.GetFileName(file).Split('.')[0]);
            return new(model, CreateTextureLibrary(ModFileIn(romfs)));
        });
        Life.Register(watch.Dispose);
        _findings.Changed += () => UI(() => _gameplayView?.ReadFindings());
    }

    /// The library's mod an installed instance is from, and how its model was imported; or why there is no fix to try.
    (LibraryMod? Mod, BuildSettings? Made, string? Why) MadeAs(Finding f)
    {
        if (f.Fix == FindingFix.None) return (null, null, "There is no fix for this in the app.");
        if (_studio.Library.Mods.FirstOrDefault(m => Deployer.FolderName(m) == f.Of.ModelName) is not { } mod) return (null, null, "The mod isn't in the library any more.");
        // the record is under the model's own path; the player's colour models are written along with it
        var records = BuildRecords.ForMod(mod.Folder);
        if ((records.GetValueOrDefault(f.Model) ?? records.Values.FirstOrDefault(r => string.Equals(r.Build?.Model, f.Model, StringComparison.OrdinalIgnoreCase)))?.Build is not { } made) return (mod, null, "The mod doesn't say how this model was imported.");
        return SwapBuild.IsSwap(made) || made.Item != null ? (mod, null, "This model is a swap of the game's own: its parts have no fixes to set.") : (mod, made, null);
    }

    /// Why "Try this fix" can't be used on a finding; null: it can.
    internal string? NoFix(Finding f) => f.Active ? MadeAs(f).Why : "Nothing to fix here any more.";

    /// Opens the import with the fix made on it; what counts as corrected is <see cref="GameplayFindings.Tried"/>.
    internal async Task TryFix(Finding f)
    {
        var (mod, made, why) = MadeAs(f);
        if (mod == null || made == null) { Toast(Tone.Info, why ?? "There is no fix to try."); return; }
        var source = await Task.Run(() => FindSource(mod, made));
        if (source.File == null) { Toast(Tone.Warn, $"The file {mod.Name} was made from wasn't found. Click ↻ on the mod to say where it is."); return; }
        string target = BuildRecords.ForMod(mod.Folder).FirstOrDefault(r => ReferenceEquals(r.Value.Build, made)).Key ?? f.Model;
        (string Part, PartFix Fix)? did = null;
        var saved = await OpenImportScreen(source.File, _catalog?.Entries.FirstOrDefault(e => e.ModelPaths.Contains(target, StringComparer.OrdinalIgnoreCase))?.Id,
            proposal: new(ImportSettings.FromRecord(target, made), (plan, now) => GameplayFindings.PartOf(f.Part, plan.Fitted.Meshes.Select(m => m.Name)) is { } part && GameplayFindings.Propose(f.Fix, plan, now, part) is { } fix ? (part, fix) : null,
                f.Text, mod.Name + " fix"), proposed: p => did = p);
        if (_findings.Tried(f.Id, saved?.Mod, did)) Toast(Tone.Good, "Corrected, and its pictures are deleted. Install the mod and play with inspection mode on: it is then checked again.");
    }
}
