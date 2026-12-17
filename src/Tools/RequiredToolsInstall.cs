using System.Net.Sockets;
using OotModStudio.Workspace;

namespace OotModStudio.Tools;

// Installing the required tools: the start-up window's "Download both" and `tools install` (one way for both).
public static partial class RequiredTools
{
    /// Downloads every tool that isn't ready (or <paramref name="only"/>) from its official GitHub release into the
    /// app's own tools folder (%LOCALAPPDATA%\OotModStudio\Tools), points the settings at it and saves them. A copy of
    /// the user's own somewhere else is never written to. Returns the tools' states afterwards.
    public static async Task<(ToolState Toolbox, ToolState Calculator)> Install(StudioConfig cfg, IProgress<string>? say = null,
        IProgress<(RequiredTool Tool, long Got, long Total)>? bytes = null, CancellationToken ct = default, RequiredTool? only = null, string? cache = null,
        string? toolboxDir = null, string? restblDir = null)
    {
        var (tb, rc) = Check(cfg, cache);
        if ((only ?? RequiredTool.Toolbox) == RequiredTool.Toolbox && (!tb.Ready || tb.Fallback != null))
        {
            string dir = toolboxDir ?? UpstreamTools.DefaultToolboxDir;
            var up = new UpstreamTools(null, null) { Bytes = Report(RequiredTool.Toolbox) };
            await up.UpdateToolbox(say, ct, installTo: dir);
            cfg.ToolboxExe = Path.Combine(dir, "Toolbox.exe");
        }
        if ((only ?? RequiredTool.Calculator) == RequiredTool.Calculator && (!rc.Ready || rc.Fallback != null))
        {
            string dir = restblDir ?? UpstreamTools.DefaultRestblDir;
            var up = new UpstreamTools(null, null) { Bytes = Report(RequiredTool.Calculator) };
            await up.UpdateRestbl(say, ct, installTo: dir);
            cfg.RestblTool = Path.Combine(dir, CalculatorExe);
            cfg.DataRoot = DataFolder(Path.Combine(dir, "Data")) ?? Path.Combine(dir, "Data");
        }
        cfg.Save();
        return Check(cfg, cache);

        IProgress<(long, long)>? Report(RequiredTool t) => bytes == null ? null : new Progress<(long Got, long Total)>(p => bytes.Report((t, p.Got, p.Total)));
    }

    /// One line for an error of a download: no connection is said plainly.
    public static string DownloadProblem(Exception e) => e switch
    {
        HttpRequestException { InnerException: SocketException } or HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError }
            => "GitHub can't be reached. Check the internet connection, then try again.",
        TaskCanceledException => "The download took too long and was stopped. Try again.",
        _ => "The download didn't work: " + e.Message,
    };
}
