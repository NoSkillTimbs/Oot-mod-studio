using OotModStudio.Restbl;
using RestblCalculator.Core;
using RSTBSharp;

namespace OotModStudio.Mods;

/// Checks of a target after an install (tests and measurements): what the installed packs name that isn't there, and
/// files the installed size table doesn't cover.
internal static class InstallChecks
{
    /// The size-table scan (<see cref="RestblScan"/>) against the RESTBL Calculator's own generator on one mod folder:
    /// every way their results differ (none: the same entries, warnings, file and modified counts), how many files
    /// the scan read, and its warnings and whether it added an entry.
    public static (List<string> Differences, int Read, IReadOnlyList<string> Warnings, bool Added) ScanAgainstGenerator(GameData game, int version, string modFolder)
    {
        var want = game.Generator.Generate(modFolder, version, write: false);
        var got = RestblScan.Generate(game, version, modFolder, out int read);
        var diff = new List<string>();
        if (!want.Entries.SequenceEqual(got.Entries)) diff.Add($"entries: {string.Join("; ", want.Entries.Except(got.Entries).Take(3))} vs {string.Join("; ", got.Entries.Except(want.Entries).Take(3))}");
        var ww = want.Warnings.Where(w => !w.StartsWith("This looks like", StringComparison.Ordinal)).ToList();
        if (!ww.SequenceEqual(got.Warnings)) diff.Add($"warnings: {string.Join(" | ", ww)} vs {string.Join(" | ", got.Warnings)}");
        if (want.Files != got.Files) diff.Add($"files {want.Files} vs {got.Files}");
        if (want.Modified != got.Modified) diff.Add($"modified {want.Modified} vs {got.Modified}");
        if (want.Changed != got.Changed) diff.Add($"changed {want.Changed} vs {got.Changed}");
        return (diff, read, got.Warnings, got.Entries.Any(e => e.Added));
    }

    /// A size-table scan with a given memory (tests): its entries (as text), warnings, and how many files it read.
    public static (string[] Entries, IReadOnlyList<string> Warnings, int Read) Scan(GameData game, int version, string modFolder, InstallMemory memory)
    {
        var r = RestblScan.Generate(game, version, modFolder, memory, out int read);
        return ([.. r.Entries.Select(e => e.ToString())], r.Warnings, read);
    }

    /// How many files a size-table scan of the folder reads (the rest are known).
    public static int ScanReads(GameData game, int version, string modFolder) { RestblScan.Generate(game, version, modFolder, out int read); return read; }
}
