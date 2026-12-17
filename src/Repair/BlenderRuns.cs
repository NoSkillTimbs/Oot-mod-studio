using System.ComponentModel;
using System.Diagnostics;
using OotModStudio.Import.Source;
using OotModStudio.Workspace;

namespace OotModStudio.Repair;

/// Runs one of the app's Blender scripts. When the Blender in use can't do it (an update changed its Python interface, or
/// the program no longer starts), another installed version is tried; the one that worked is remembered and used first.
public static class BlenderRuns
{
    const string Key = "blender-run";

    /// Runs Blender with <paramref name="args"/> until it ends. Success: it printed <paramref name="mark"/> and made
    /// <paramref name="output"/>; returns what it printed. Throws FileNotFoundException when there is no Blender,
    /// TimeoutException, or InvalidOperationException with <paramref name="failed"/> and the last lines it printed.
    public static string Run(IReadOnlyList<string> args, string mark, string output, string failed, TimeSpan timeout)
    {
        var all = BlendConverter.Candidates();
        if (all.Count == 0) throw new FileNotFoundException("Blender wasn't found (looked in Program Files\\Blender Foundation and Steam). Install it, or choose blender.exe in Settings › Updates and repairs.");
        InvalidOperationException? first = null;
        // a file no Blender can read fails in each of them: two tries are enough to tell
        foreach (var exe in all.Take(RepairPaths.Folder == null ? 1 : 2))
        {
            if (first != null && RepairLog.WasUndone(Key, all[0] + ">" + exe)) break;   // the user wants the first one
            string log;
            try { log = Once(exe, args, timeout); }
            catch (Win32Exception e) { first ??= new InvalidOperationException($"{failed}: {exe} didn't start ({e.Message})"); continue; }
            if (log.Contains(mark) && File.Exists(output))
            {
                Worked(exe, first == null ? null : all[0]);
                return log;
            }
            first ??= new InvalidOperationException($"{failed}: " + string.Join(" | ", log.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(4)));
        }
        throw first!;
    }

    static string Once(string exe, IReadOnlyList<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start Blender.");
        var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout)) { try { p.Kill(true); } catch { } throw new TimeoutException($"Blender took longer than {timeout.TotalMinutes:0} minutes."); }
        return so.Result + se.Result;
    }

    static void Worked(string exe, string? insteadOf)
    {
        if (insteadOf == null) return;
        if (PathsEqual.Same(exe, BlendConverter.Installed().First())) { KnownGood.Set(Key, null); return; }   // the usual one works again
        KnownGood.Set(Key, new(exe, KnownGood.VersionOf(exe), Over(insteadOf)));
        RepairLog.Repaired(Key, insteadOf + ">" + exe, $"{Name(insteadOf)} couldn't run the app's script. {Name(exe)} was used instead, and is used first until {Name(insteadOf)} changes.",
            new RepairUndo("known", Key, null, exe));
    }

    static string Over(string exe) => exe + "|" + KnownGood.StampOf(exe);

    /// The Blender that stood in for <paramref name="usual"/>, as long as that one is still the build that failed; else null.
    internal static string? StandsInFor(string usual) => KnownGood.Get(Key) is { } k && k.Stamp == Over(usual) && File.Exists(k.Path) ? k.Path : null;

    static string Name(string exe) => Path.GetFileName(Path.GetDirectoryName(exe)) is { Length: > 0 } d && d.Contains("blender", StringComparison.OrdinalIgnoreCase) ? d : exe;
}
