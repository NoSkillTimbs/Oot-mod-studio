using System.Text.RegularExpressions;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Repair;

/// Code mods (a mod's exefs folder) are made for one build of the game. Compares the builds a switched-on mod's patches
/// name with the game dump's own program files, and warns when none is the newest version's: after a game update such a
/// patch is ignored, or (a whole module) can crash the game. Only warns, with a button that switches the mod off;
/// nothing is ever patched or renamed.
public static partial class CodeModCheck
{
    /// The build IDs in one version's exefs folder, from each module's header (it isn't compressed, whatever the rest is).
    internal static HashSet<string> BuildsIn(string exefs)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var f in Directory.EnumerateFiles(exefs))
            {
                var head = new byte[0x60];
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (s.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.AsSpan().StartsWith("NSO0"u8))
                    ids.Add(RecompCodePatches.NormaliseBuildId(Convert.ToHexString(head, 0x40, 0x20)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return ids;
    }

    [GeneratedRegex(@"^\s*@nsobid-([0-9A-Fa-f]+)", RegexOptions.Multiline)] private static partial Regex NsoBid();

    /// The builds a mod's patches are for, and whether it replaces or adds whole modules (main, subsdk9), which name none.
    internal static (HashSet<string> Builds, bool Modules) WantedBy(string exefs)
    {
        var builds = new HashSet<string>(StringComparer.Ordinal); bool modules = false;
        try
        {
            foreach (var f in Directory.EnumerateFiles(exefs, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant(), name = Path.GetFileNameWithoutExtension(f);
                if (ext == ".ips") { if (name.Length >= 8 && name.All(Uri.IsHexDigit)) builds.Add(RecompCodePatches.NormaliseBuildId(name)); }
                else if (ext == ".pchtxt") foreach (Match m in NsoBid().Matches(File.ReadAllText(f))) builds.Add(RecompCodePatches.NormaliseBuildId(m.Groups[1].Value));
                else if (ext == "" && (name is "main" or "sdk" or "rtld" || name.StartsWith("subsdk", StringComparison.Ordinal))) modules = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (builds, modules);
    }

    /// Checks the switched-on mods against the game the settings name. Nothing is said when the dump has no exefs.
    public static void Check(IReadOnlyList<LibraryMod> enabled, StudioConfig cfg)
    {
        if (RepairPaths.Folder == null) return;
        const string Key = "codemod:";
        var code = enabled.Select(m => (Mod: m, Exefs: Path.Combine(m.Folder, "exefs"))).Where(x => Directory.Exists(x.Exefs)).ToList();
        // reports of mods that are off now
        foreach (var e in RepairLog.Open().Where(e => e.Key.StartsWith(Key, StringComparison.Ordinal) && !code.Any(x => Key + x.Mod.Folder == e.Key))) RepairLog.Solved(e.Key);
        if (code.Count == 0 || RomfsDump.At(cfg.GameRomfs) is not { } dump) return;
        var versions = dump.Versions().Select(v => (v.VersionName, Builds: v.Exefs is { } x ? BuildsIn(x) : [])).Where(v => v.Builds.Count > 0).ToList();
        if (versions.Count == 0) return;
        Judge([.. code.Select(x => (x.Mod.Name, x.Mod.Folder, x.Exefs))], versions);
    }

    internal static void Judge(IReadOnlyList<(string Name, string Folder, string Exefs)> mods, IReadOnlyList<(string Version, HashSet<string> Builds)> versions)
    {
        var newest = versions[^1];
        foreach (var (name, folder, exefs) in mods)
        {
            string key = "codemod:" + folder, off = "turn-off:" + name;
            var (builds, modules) = WantedBy(exefs);
            if (builds.Count > 0 && !builds.Overlaps(newest.Builds))
            {
                var older = versions.LastOrDefault(v => builds.Overlaps(v.Builds)).Version;
                RepairLog.Report(key, newest.Version + "|" + string.Join(",", builds.Order()), $"The code mod {name} is made for {(older != null ? "game version " + older : "a game build that isn't in your dump")}, and your game is version {newest.Version}.",
                                 "Its code patches don't load.", "Get the mod's version for your game, or switch it off.", off);
            }
            else if (modules && builds.Count == 0)
            {
                // it names no build: the game version it was first used with is the one it is taken to be for
                string seen = string.Join(",", Directory.EnumerateFiles(exefs).Order(StringComparer.OrdinalIgnoreCase).Select(f => KnownGood.StampOf(f)));
                if (KnownGood.Get(key) is not { } k || k.Stamp != seen) { KnownGood.Set(key, new(folder, newest.Version, seen)); RepairLog.Solved(key); }
                else if (k.Version == newest.Version) RepairLog.Solved(key);
                else RepairLog.Report(key, newest.Version, $"The game was updated ({k.Version} → {newest.Version}) since the code mod {name} was added, and it replaces part of the game's program.",
                                      "It can crash the game.", "Switch it off until its maker has updated it.", off);
            }
            else RepairLog.Solved(key);
        }
    }
}
