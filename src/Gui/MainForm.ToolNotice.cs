using OotModStudio.Gui.Shell2;
using OotModStudio.Tools;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// The start-up check for newer required tools (ToolUpdateNotice): a toast that opens Settings > Tool updates, where
// the update is installed. Nothing is downloaded by the check itself. Hook: StartupAsync calls NoticeToolUpdates().
public sealed partial class MainForm
{
    async Task NoticeToolUpdates()
    {
        if (!_cfg.CheckToolUpdates || StudioConfig.RunningUnderTests) return;
        var seen = ToolUpdateNotice.Load(ToolUpdateNotice.StoreFile);
        if (!ToolUpdateNotice.Due(seen, DateTimeOffset.UtcNow)) return;
        var upstream = Upstream();
        var scan = await Task.Run(() => upstream.ScanAsync(Life), Life);
        if (IsDisposed || Life.IsCancellationRequested) return;
        string? line = ToolUpdateNotice.Take(seen, scan, DateTimeOffset.UtcNow);
        ToolUpdateNotice.Save(ToolUpdateNotice.StoreFile, seen);
        if (line != null) Toast(Tone.Warn, line, new ToastAction("Open Tool updates", () => ShowSettingsCard("Tool updates")));
    }
}
