using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OotModStudio.Platform;

/// Registers native library resolution for AssimpNet on macOS arm64 (Homebrew & app-bundled libassimp.dylib).
internal static class AssimpResolver
{
    static readonly string[] MacCandidates =
    [
        Path.Combine(AppContext.BaseDirectory, "libassimp.dylib"),
        Path.Combine(AppContext.BaseDirectory, "runtimes", "osx-arm64", "native", "libassimp.dylib"),
        "/opt/homebrew/lib/libassimp.dylib",
        "/usr/local/lib/libassimp.dylib",
    ];

    public static bool IsAssimpAvailable()
    {
        if (OperatingSystem.IsWindows())
            return File.Exists(Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "assimp.dll"))
                || File.Exists(Path.Combine(AppContext.BaseDirectory, "assimp.dll"));
        if (OperatingSystem.IsMacOS())
            return MacCandidates.Any(File.Exists);
        return false;
    }

    [ModuleInitializer]
    internal static void Register()
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var assimpAsm = typeof(Assimp.AssimpContext).Assembly;
            NativeLibrary.SetDllImportResolver(assimpAsm, (name, _, _) =>
            {
                if (!name.Contains("assimp", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
                foreach (var candidate in MacCandidates)
                    if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                        return handle;
                return IntPtr.Zero;
            });
        }
        catch
        {
            // Resolver may already be registered or Assimp assembly not needed in M1.
        }
    }
}
