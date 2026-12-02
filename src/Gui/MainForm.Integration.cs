using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// The small hooks between the window's pieces: partial methods and "call this from …" notes that
// the pieces leave for each other, joined up here.
public sealed partial class MainForm
{
    /// The screenshot harness's storage box for the Schedules tab (a throwaway file; null: the user's own, as always).
    [ThreadStatic] internal static OotModStudio.Schedule.NodeStore? ScheduleStoreForTests;

    /// The screenshot harness builds no 3D viewport (OpenGL may only start on the process' main thread, and
    /// DrawToBitmap draws it blank anyway): the preview keeps its placeholder, as when OpenGL is missing.
    [ThreadStatic] internal static bool NoViewportsForTests;

    /// The Mods page's centre column (the Mods page builds it): the welcome card docks at its top.
    Panel? _modsCentre;

    /// ShowTab("Characters", "Swap model") reaches the right-panel sub-tabs.
    partial void ShowSubTab(string tab, string sub)
    {
        if (tab == "Characters") ShowCharactersSub(sub);
        else if (tab == "Items") ShowItemsSub(sub);
    }
}
