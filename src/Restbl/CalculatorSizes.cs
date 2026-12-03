using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using OotModStudio.Tools;
using OotModStudio.Workspace;

namespace OotModStudio.Restbl;

/// Sizes worked out by the user's own copy of the RESTBL Calculator (BladesawStudios/RSTBTool). The app ships none of its
/// assemblies: they are taken out of the user's restbl.exe (a .NET single-file app) into a cache folder, or read from a
/// folder that has them, and loaded on their own (<see cref="AssemblyLoadContext"/>), beside the app's code. One method is
/// called: RSTBSharp.OotSizeCalculator.Calculate.
public sealed class CalculatorSizes
{
    /// Where the RESTBL Calculator is downloaded from.
    public const string DownloadPage = "https://gamebanana.com/tools/24830";

    public const string Exe = "restbl.exe";

    delegate uint Calculate(string path, ReadOnlySpan<byte> data, bool margin);
    readonly Calculate _calculate;

    CalculatorSizes(string folder, string id, Calculate calculate) { Folder = folder; Id = id; _calculate = calculate; }

    /// The folder its assemblies were loaded from.
    public string Folder { get; }

    /// Which copy this is (the size library's hash).
    public string Id { get; }

    public uint Size(string path, byte[] plain) => _calculate(path, plain, true);

    // ------------------------------------------------------------------ finding it

    static bool HasAssemblies(string dir) => UpstreamTools.RestblDlls.All(f => File.Exists(Path.Combine(dir, f)));

    /// The RESTBL Calculator a path means: restbl.exe itself, a folder with it or with its assemblies, or such a folder's
    /// Data folder. Null: none there.
    public static string? At(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (File.Exists(path)) return Path.GetFileName(path).Equals(Exe, StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(path) : At(Path.GetDirectoryName(Path.GetFullPath(path)));
            if (!Directory.Exists(path)) return null;
            foreach (var dir in new[] { Path.GetFullPath(path), Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('\\', '/')) })
            {
                if (dir == null) continue;
                if (File.Exists(Path.Combine(dir, Exe))) return Path.Combine(dir, Exe);
                if (HasAssemblies(dir)) return dir;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    /// The common places: beside the app, the app's own tools folder, Downloads and the desktop.
    static IEnumerable<string> Places()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return [AppContext.BaseDirectory, Path.Combine(AppPaths.Local, "Tools"), Path.Combine(home, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)];
    }

    /// The set one, the one beside the size-table data, else one in a common place (or a folder in it named RestblCalculator…).
    public static string? Find(string? set, string? dataRoot = null) => Find(set, dataRoot, Places());

    internal static string? Find(string? set, string? dataRoot, IEnumerable<string> places)
    {
        if ((At(set) ?? At(dataRoot)) is { } known) return known;
        foreach (var place in places)
            try
            {
                if (!Directory.Exists(place)) continue;
                if (File.Exists(Path.Combine(place, Exe))) return Path.Combine(place, Exe);
                foreach (var dir in Directory.EnumerateDirectories(place, "*Restbl*").Concat(Directory.EnumerateDirectories(place, "RSTBTool*")).Order(StringComparer.OrdinalIgnoreCase))
                    if (At(dir) is { } found) return found;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // ------------------------------------------------------------------ loading it

    /// The folder with its assemblies: the one given, or restbl.exe's taken out into <paramref name="cache"/>/&lt;the exe's hash&gt; (once).
    internal static string Assemblies(string found, string? cache = null)
    {
        if (Directory.Exists(found)) return found;
        string hash;
        using (var fs = File.OpenRead(found)) hash = Convert.ToHexString(SHA256.HashData(fs))[..16].ToLowerInvariant();
        string dir = Path.Combine(cache ?? Path.Combine(AppPaths.Local, "restbl"), hash);
        if (HasAssemblies(dir)) return dir;
        var bundle = SingleFileBundle.List(found);
        string tmp = dir + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(tmp);
        try
        {
            foreach (var name in UpstreamTools.RestblDlls)
                File.WriteAllBytes(Path.Combine(tmp, name), SingleFileBundle.ReadFile(found, bundle.FirstOrDefault(e => Path.GetFileName(e.Path).Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{Path.GetFileName(found)} doesn't hold {name}: it isn't the RESTBL Calculator this app knows.")));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);   // left half done
            Directory.Move(tmp, dir);
        }
        catch { try { Directory.Delete(tmp, recursive: true); } catch (IOException) { } throw; }
        return dir;
    }

    /// Its own assemblies from its folder; everything else (the runtime, the packages the app has too) is the app's.
    sealed class Context(string dir) : AssemblyLoadContext("RESTBL Calculator")
    {
        protected override Assembly? Load(AssemblyName name) =>
            UpstreamTools.RestblDlls.Contains(name.Name + ".dll", StringComparer.OrdinalIgnoreCase) ? Read(name.Name + ".dll") : null;

        /// Read, not mapped: the files stay free to be replaced.
        public Assembly Read(string file) => LoadFromStream(new MemoryStream(File.ReadAllBytes(Path.Combine(dir, file))));
    }

    /// Loads it; null with the reason when it can't be used.
    public static CalculatorSizes? TryLoad(string? found, out string? problem, string? cache = null)
    {
        problem = null;
        if (found == null) { problem = "No RESTBL Calculator was found."; return null; }
        try
        {
            string dir = Assemblies(found, cache);
            var method = new Context(dir).Read("RstbSharp.dll").GetType("RSTBSharp.OotSizeCalculator", throwOnError: true)!
                .GetMethod("Calculate", [typeof(string), typeof(ReadOnlySpan<byte>), typeof(bool)]) ?? throw new MissingMethodException("OotSizeCalculator.Calculate");
            string id = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, "RstbSharp.dll"))))[..16].ToLowerInvariant();
            return new CalculatorSizes(dir, id, method.CreateDelegate<Calculate>());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException or TypeLoadException or MissingMethodException or ArgumentException or NotSupportedException)
        {
            problem = $"The RESTBL Calculator at {found} can't be used: {e.Message}";
            return null;
        }
    }
}
