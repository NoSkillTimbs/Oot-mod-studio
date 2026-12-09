using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// OWNER: integration (stage 2). The small hooks between the parts that no single part owned: each part left a
// partial method or a "call this from …" note for the others, and this file joins them up. See
// Prototype\PROTOTYPE-NOTES.md, "Integration fixes".
public sealed partial class MainForm
{
    /// The screenshot harness's storage box for the Schedules tab (a throwaway file; null: the user's own, as always).
    [ThreadStatic] internal static OotModStudio.Schedule.NodeStore? ScheduleStoreForTests;

    /// The screenshot harness builds no 3D viewport (OpenGL may only start on the process' main thread, and
    /// DrawToBitmap draws it blank anyway): the preview keeps its placeholder, as when OpenGL is missing.
    [ThreadStatic] internal static bool NoViewportsForTests;

    /// The Mods page's centre column (part D builds it): the welcome card docks at its top.
    Panel? _modsCentre;

    /// Part A's ShowTab("Characters", "Swap model") reaches part E's right-panel sub-tabs.
    partial void ShowSubTab(string tab, string sub)
    {
        if (tab == "Models") ShowModelsSub(sub);   // MainForm.ModelsTab.cs
    }
}
