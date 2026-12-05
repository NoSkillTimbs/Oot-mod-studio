namespace OotModStudio.Workspace;

/// Where the app keeps its own files. Every folder under %APPDATA%, %LOCALAPPDATA% and the temp folder comes from
/// here, so they all share the one profile name. ProfileTests greps the source for any folder left out.
public static class AppPaths
{
    /// The profile folder name.
    public const string MainProfile = "OotModStudio";

    public static string Profile => MainProfile;

    /// %APPDATA%\&lt;profile&gt; (macOS: ~/Library/Application Support/&lt;profile&gt;): config.json, the catalog cache, modes.json, crash.log.
    public static string Roaming => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", Profile)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Profile);
    /// %LOCALAPPDATA%\&lt;profile&gt; (macOS: ~/Library/Caches/&lt;profile&gt;): drafts, caches, the tools the app installs, game-update data.
    public static string Local => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", Profile)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Profile);
    /// %TEMP%\&lt;profile&gt;: throwaway copies (inspected packages, read-only originals, export staging).
    public static string Temp => Path.Combine(Path.GetTempPath(), Profile);
}
