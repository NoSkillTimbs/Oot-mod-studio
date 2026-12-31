using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace OotModStudio.Preview.Render;

/// What this PC's OpenGL can do for the 3D previews, found once per process before the first viewport is made: a
/// hidden 1×1 window asks for an OpenGL 3.3 core context with 4× MSAA, then without MSAA. Without the probe a PC
/// lacking GL 3.3 (old iGPUs, remote desktop, VMs) got an unhandled GLFWException when the viewport's window was made,
/// which the app showed as "Something went wrong"; now the previews show their "3D preview unavailable" placeholder.
public static class GlSupport
{
    static bool _probed;

    /// Whether an OpenGL 3.3 core context can be made. True until probed.
    public static bool Available { get; private set; } = true;
    /// The MSAA sample count viewports ask for: 4, or 0 when only a context without MSAA could be made.
    public static int Samples { get; private set; } = 4;
    /// The GL renderer string ("NVIDIA GeForce …", "Intel(R) UHD Graphics …"), or null when not probed / unavailable.
    public static string? Renderer { get; private set; }
    /// Why GL is unavailable (the driver's message), for the log.
    public static string? Failure { get; private set; }
    public static bool Probed => _probed;

    /// Test hook: probe as if the driver offered only this GL version (OMS_GL_PROBE_VERSION, e.g. "9.9" fails).
    static Version Wanted => Environment.GetEnvironmentVariable("OMS_GL_PROBE_VERSION") is { Length: > 0 } v && Version.TryParse(v, out var ver) ? ver : new Version(3, 3);

    /// Runs the probe once (on the window thread; GLFW makes windows only there). Later calls return the first result.
    public static bool EnsureProbed()
    {
        if (_probed) return Available;
        _probed = true;
        foreach (int samples in new[] { 4, 0 })
        {
            try
            {
                var settings = new NativeWindowSettings
                {
                    API = ContextAPI.OpenGL, APIVersion = Wanted, Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
                    NumberOfSamples = samples, StartVisible = false, StartFocused = false, ClientSize = new Vector2i(1, 1), Title = "GL probe",
                };
                using var w = new OpenTK.Windowing.Desktop.NativeWindow(settings);
                w.MakeCurrent();
                try { Renderer = GL.GetString(StringName.Renderer); } catch (Exception) { Renderer = null; }
                Available = true; Samples = samples; Failure = null;
                // the library listens for controllers from its first window on and fails when one is plugged in while no
                // window of its own is open. The previews use none
                OpenTK.Windowing.GraphicsLibraryFramework.GLFW.SetJoystickCallback(null!);
                return true;
            }
            catch (Exception e)
            {
                Failure = e.Message.Split('\n')[0];
            }
        }
        Available = false; Samples = 0;
        return false;
    }
}
