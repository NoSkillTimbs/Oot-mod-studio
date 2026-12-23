using OotModStudio.Import.Source;
using OotModStudio.Mods;

namespace OotModStudio.Import;

/// Where a model build's record goes to be made again: a swap's record
/// (<see cref="Swap.SwapBuild.IsSwap"/>) through the swap (<see cref="Swap.SwapBuild.Rebuild"/>: the same swap made
/// again with the record's choices and the parts left out), anything else through the importer
/// (<see cref="RebuildFromRecord.Run"/>). The Mods tab's Rebuild (MainForm.RebuildModel) and the command line's
/// rebuild-mod both come here, so a swap's record is never handed to the importer. Call it inside a write session for
/// the mod: it writes files and doesn't open one.
public static class RebuildRoute
{
    /// What a rebuild made: the line to log, its notes and warnings, and whether it went through the swap.
    public sealed record Made(string Said, IReadOnlyList<string> Notes, IReadOnlyList<string> Warnings, bool Swap)
    {
        /// The files a swap wrote (romfs paths): one swap can make several of a mod's models.
        public IReadOnlyList<string> Files { get; init; } = [];
    }

    /// True when the record is made again through the swap, not the importer.
    public static bool ThroughSwap(BuildSettings? s) => Swap.SwapBuild.IsSwap(s);

    /// Makes the build <paramref name="target"/> of the mod in <paramref name="modFolder"/> again from its record
    /// <paramref name="s"/>; <paramref name="leftOut"/> (null: the record's) replaces the parts left out.
    /// <paramref name="sourceCopy"/> and <paramref name="guessMadeFrom"/> are the importer's (a swap needs neither).
    public static Made Run(Studio studio, string modFolder, string target, BuildSettings? s, string? sourceCopy, IReadOnlyCollection<string>? leftOut = null,
                           Func<SourceModel, string?>? guessMadeFrom = null, IProgress<(double, string)>? progress = null)
    {
        if (ThroughSwap(s))
        {
            var r = Swap.SwapBuild.Rebuild(studio, ModWrites.For(studio, modFolder), target, s!, leftOut, progress);
            return new Made($"rebuilt {target} through the swap ({r.Source} onto {r.Target}, {r.Written.Count()} file(s) written)", r.Notes.ToList(), r.Warnings.Distinct().ToList(), true) { Files = [.. r.Written.Select(w => w.RomfsPath)] };
        }
        var outp = RebuildFromRecord.Run(studio, Path.Combine(modFolder, "romfs"), target, s, sourceCopy, leftOut, guessMadeFrom, progress);
        return new Made($"rebuilt {outp.ModelFile} ({outp.Triangles:N0} triangles, {outp.TextureFiles.Count} texture(s))", outp.Notes.ToList(), outp.Warnings.Distinct().ToList(), false);
    }
}
