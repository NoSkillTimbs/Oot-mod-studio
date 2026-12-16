using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Tools;

/// The start-up notice about newer required tools: GitHub is asked at most once a day, and each new build (or data
/// change) is announced once. Settings › Tool updates keeps showing it for as long as it isn't installed.
public static class ToolUpdateNotice
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);
    public static string StoreFile => Path.Combine(AppPaths.Local, "tool-updates.json");

    public sealed class Seen
    {
        public DateTimeOffset Checked { get; set; }
        /// What was already announced (<see cref="Id"/>).
        public List<string> Announced { get; set; } = [];
    }

    public static Seen Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Seen>(File.ReadAllText(file)) ?? new() : new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static void Save(string file, Seen seen)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            File.WriteAllText(file, JsonSerializer.Serialize(seen));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // asked again next start
    }

    /// A day since the last answered check (or a clock set back).
    public static bool Due(Seen seen, DateTimeOffset now) => now - seen.Checked >= Every || now < seen.Checked;

    static string Id(ToolStatus s) => s.Key + "|" + (s.Key == "restbl-data" ? string.Join(";", s.Details) : s.Remote);

    /// The line to show for a finished check, or null when there is nothing new. Records the check in
    /// <paramref name="seen"/>; a check that reached nothing isn't recorded, so the next start tries again.
    public static string? Take(Seen seen, IReadOnlyList<ToolStatus> scan, DateTimeOffset now)
    {
        if (scan.All(s => s.State == UpdateState.Unknown)) return null;
        seen.Checked = now;
        var fresh = scan.Where(s => s.State == UpdateState.UpdateAvailable && !seen.Announced.Contains(Id(s))).ToList();
        seen.Announced.AddRange(fresh.Select(Id));
        if (seen.Announced.Count > 40) seen.Announced.RemoveRange(0, seen.Announced.Count - 40);
        return fresh.Count == 0 ? null : "Update available: " + string.Join(", ", fresh.Select(s => s.Name)) + ".";
    }
}
