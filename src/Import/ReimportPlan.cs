namespace OotModStudio.Import;

/// Which models of which mods can be made again, and from what: what ↻ on the Mods tab offers (<see cref="Gui.ReimportDialog"/>).
public static class ReimportPlan
{
    /// One model of a mod. <paramref name="Source"/>: null for a swap or an edit of the game's own model (made from the game's files).
    public sealed record Item(string Mod, string Folder, string Target, BuildSettings? Settings, SourceFinder.Found? Source)
    {
        public bool Ready => Source == null || Source.File != null;
    }

    /// The mod's models that were made here, with their records. A model without a record of how it was made isn't one.
    public static IEnumerable<(string Target, BuildSettings? Settings)> Models(string modFolder) =>
        BuildRecords.ForMod(modFolder).Where(r => r.Key.StartsWith("Model/", StringComparison.Ordinal)).Select(r => (r.Key, r.Value.Build));

    /// A later swap or import may show the character another model: the earlier one's record stays (taking the later one out
    /// brings it back), but making it again would put it over the one that shows. <paramref name="shown"/>: mod folder and actor
    /// to the model file the actor shows in that mod (null: not known).
    static bool IsShown(string folder, string target, BuildSettings? s, Func<string, string, string?>? shown)
    {
        string actor = (Swap.SwapBuild.IsSwap(s) ? Swap.SwapBuild.TargetOf(target) : null) ?? Path.GetFileName(target).Split('.')[0];
        return shown?.Invoke(folder, actor) is not { } model || string.Equals(model, s?.Model ?? target, StringComparison.OrdinalIgnoreCase);
    }

    /// <see cref="Of"/>'s "shown" for the game dump of <paramref name="studio"/>.
    public static Func<string, string, string?> ShownBy(Studio studio) => (folder, actor) =>
    {
        try { return studio.Vanilla == null ? null : Catalog.ModModels.Shown(studio, actor, folder)?.ModelPath; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    };

    public static List<Item> Of(IEnumerable<(string Name, string Folder)> mods, IReadOnlyList<string>? folders = null, string? library = null,
                                IProgress<(double, string)>? progress = null, Func<string, IReadOnlyCollection<string>>? objectsOf = null, Func<string, string, string?>? shown = null)
    {
        var all = mods.SelectMany(m => Models(m.Folder).Where(x => IsShown(m.Folder, x.Target, x.Settings, shown)).Select(x => (m, x))).ToList(); var r = new List<Item>();
        foreach (var ((name, folder), (target, s)) in all)
        {
            progress?.Report((r.Count / (double)all.Count, name));
            bool game = Swap.SwapBuild.IsSwap(s) || SourceFinder.FromGame(s);
            r.Add(new(name, folder, target, s, game ? null : SourceFinder.Find(folder, s, folders, library, objectsOf)));
        }
        return r;
    }
}
