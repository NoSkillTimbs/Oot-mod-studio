using System.Numerics;
using OotModStudio.Games;
using OotModStudio.Import.Anim;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;
using OotModStudio.Schedule;

namespace OotModStudio;

/// Optional host hooks for CLI operations that need the Windows GUI, OpenGL viewport or GDI+.
/// Left null in headless hosts; registered on Windows by <c>Gui.WindowsCliHost.Register()</c>.
internal static class CliHostHooks
{
    /// Options for offscreen 3D model renders (defaults match <c>RenderShot.Save</c>).
    internal sealed class RenderOptions
    {
        public int Width { get; init; } = 800;
        public int Height { get; init; } = 900;
        public bool Vignette { get; init; } = true;
        public ITextureSource? Textures { get; init; }
        public Pose? Pose { get; set; }
        public bool GlassFrame { get; init; }
        public bool Wireframe { get; init; }
        public IEnumerable<string>? HiddenMaterials { get; init; }
        public IReadOnlyList<BoundModel>? BoundModels { get; init; }
        public Vector3? CameraTarget { get; set; }
        public float? CameraYaw { get; set; }
        public float CameraYawDelta { get; set; }
        public float? CameraPitch { get; set; }
        public float? CameraDistance { get; set; }
        public bool? GroundShadow { get; set; }
    }

    internal delegate void ScheduleScreenshotHook(
        Studio studio, string character, string png,
        (string Table, string Start, int Minutes, string Anim)? edit,
        string? pin, (int Width, int Height)? size, int tab, string? importMod, string? bindClip,
        int? step = null, int? add = null);

    public static Action<PreviewModel, string, RenderOptions?>? RenderModel;
    public static Action<ModesConfig, string>? ModesScreenshot;
    public static Action<Studio, AnimImportRequest, string, float>? AnimImportScreenshot;
    public static Action<IReadOnlyList<(string Png, string Label)>, int, string, int>? ComposeContactSheet;
    public static Action<string>? SetTheme;
    public static ScheduleScreenshotHook? ScheduleScreenshot;
    public static Action<CharacterSchedule, DependencyIndex?, string, string?>? ScheduleTimelinePng;
    public static Func<Studio, List<string>, int>? LivePose;

    public static T Require<T>(T? hook, string feature) where T : Delegate =>
        hook ?? throw new PlatformNotSupportedException($"{feature} requires the Windows GUI/OpenGL host.");
}
