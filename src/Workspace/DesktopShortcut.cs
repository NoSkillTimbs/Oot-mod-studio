using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace OotModStudio.Workspace;

/// The "Create desktop shortcut" button (Settings › App): a Windows shortcut (.lnk) to the running copy of the app,
/// named "OoT Mod Studio", starting in the exe's folder with the exe's
/// icon. Writing again replaces it, so a shortcut left pointing at an older copy is brought up to date. Written with
/// the shell's own ShellLink object (IShellLinkW), as Explorer's "Create shortcut" does.
public static class DesktopShortcut
{
    public static string Name => "OoT Mod Studio";

    /// The user's desktop (the folder Explorer shows, OneDrive's when it moved it).
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// The running exe (OotModStudio.exe, not the dll host).
    public static string ThisExe => Environment.ProcessPath is { } p && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !Path.GetFileName(p).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(p).StartsWith("testhost", StringComparison.OrdinalIgnoreCase)
            ? p : Path.Combine(AppContext.BaseDirectory, typeof(DesktopShortcut).Assembly.GetName().Name + ".exe");   // the app's own name

    public static string PathIn(string folder) => Path.Combine(folder, Name + ".lnk");

    public enum State { None, ThisCopy, OtherCopy }

    /// Whether <paramref name="folder"/> (the desktop) has the app's shortcut, and what it opens.
    public static (State State, string? Target) Check(string exe, string folder)
    {
        string lnk = PathIn(folder);
        if (!File.Exists(lnk)) return (State.None, null);
        string? target = TargetOf(lnk);
        bool same = target != null && string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        return (same ? State.ThisCopy : State.OtherCopy, target);
    }

    /// Writes (or replaces) the shortcut in <paramref name="folder"/> and returns its path. Throws IOException with a
    /// sentence the window can show when the folder can't be written or the exe isn't there.
    public static string Create(string exe, string folder)
    {
        if (!File.Exists(exe)) throw new IOException($"The app isn't at {exe}, so there is nothing for a shortcut to open.");
        if (!Directory.Exists(folder)) throw new IOException($"The desktop folder {folder} isn't there.");
        string lnk = PathIn(folder);
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid, throwOnError: true)!)!;
            var link = (IShellLinkW)obj;
            link.SetPath(exe);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
            link.SetIconLocation(exe, 0);
            link.SetDescription($"{Name}: make, swap and install Ocarina of Time model mods.");
            ((IPersistFile)obj).Save(lnk, true);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException)
        {
            throw new IOException($"Couldn't write the shortcut to {folder}: {ex.Message}", ex);
        }
        finally { if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj); }
        return lnk;
    }

    /// The program a shortcut opens; null when it can't be read.
    public static string? TargetOf(string lnk)
    {
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid, throwOnError: true)!)!;
            ((IPersistFile)obj).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)obj).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException or FileNotFoundException) { return null; }
        finally { if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj); }
    }

    static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
