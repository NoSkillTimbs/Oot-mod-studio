using OotModStudio.Catalog;

namespace OotModStudio.Gui;

public partial class MainForm
{
    /// A character by actor with one of its animations, as the enabled mods have both or as the game does.
    async Task<DuoPartner.Other?> FindDuoPartner(string actor, string clip, bool mods)
    {
        if (_catalog?.Entries.FirstOrDefault(e => e.Kind == CatalogKind.Character && e.Actors.Contains(actor)) is not { } who) return null;
        if (_catalog.Archives.FirstOrDefault(a => a.Cutscene == null && a.Clips.Any(c => c.Name == clip)) is not { } set) return null;
        if ((await LoadCatalogModel(who, mods)).Model is not { } model) return null;
        if ((await LoadArchive(set, mods))?.FindSkeletal(clip) is not { } plays) return null;
        return new(model, plays, ClipPlayback.For(model, null, false).Bind(plays, model, set));
    }
}
