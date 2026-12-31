using OotModStudio.Gui.Shell2;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// Settings › App: what the app's unpacked archives and exports take on the drive, and "Clean up now" (Workspace/UnpackedCopies.cs).
// Hooks: BuildAppCard adds the row; Program calls StartCleaning once the window is on screen.
public sealed partial class MainForm
{
    readonly Label _tempFiles = new() { Text = "Temporary files: …", AutoSize = true, UseMnemonic = false };
    /// The folders it is about (a test gives its own).
    internal UnpackedCopies Copies { get; set; } = UnpackedCopies.App;
    bool _countingTemp;

    /// The clean-up at start. Its log line is an ordinary one: a file left for next time is no problem of the user's.
    internal void StartCleaning()
    {
        UnpackedCopies.Allow(() => _cfg.ModLibrary);
        Copies.Log = s => UI(() => Log(s, Tone.Info));
        Copies.CleanSoon();
        if (!StudioConfig.RunningUnderTests) UnpackedCopies.Quietly(() => KeptFiles.CleanApp(now: false));
        Preview.MemoryTidy.Start();   // what models and textures leave behind goes back to Windows when the app is idle
    }

    Control TempFilesRow()
    {
        var clean = Btn("Clean up now", (_, _) => { });
        clean.Click += (_, _) => CountTemp(clean);
        // counted each time the page comes up: thousands of files, so never while the window is built
        _tempFiles.VisibleChanged += (_, _) => { if (_tempFiles.Visible && (Copies != UnpackedCopies.App || !StudioConfig.RunningUnderTests)) CountTemp(null); };
        var row = Row(_tempFiles, clean); row.KeepAll = true;
        return row;
    }

    /// Counts in the background, after cleaning up when <paramref name="clean"/> (the button) is given.
    internal void CountTemp(Button? clean)
    {
        if (_countingTemp) return;
        _countingTemp = true; if (clean != null) { clean.Enabled = false; _tempFiles.Text = "Temporary files: cleaning up…"; }
        var copies = Copies;
        UnpackedCopies.Quietly(() =>
        {
            bool own = copies == UnpackedCopies.App;   // what the app keeps to be quicker counts and goes too
            long? freed = clean != null ? copies.Clean(now: true) + (own ? KeptFiles.CleanApp(now: true) : 0) : null; long size = copies.Size() + (own ? KeptFiles.SizeApp() : 0), only = copies.OnlyCopies();
            UI(() =>
            {
                Ui.Tip(_tempFiles, only >= 50_000_000 ? $"{UnpackedCopies.Text(only)} of it stays: the downloads it was unpacked from were moved, changed or deleted, so these may be the only copies." : null);
                _countingTemp = false; if (clean != null) clean.Enabled = true;
                _tempFiles.Text = $"Temporary files: {UnpackedCopies.Text(size)}" + (freed is { } f ? f > 0 ? $". Freed {UnpackedCopies.Text(f)}." : ". Nothing to clean up." : "");
            });
        });
    }
}
