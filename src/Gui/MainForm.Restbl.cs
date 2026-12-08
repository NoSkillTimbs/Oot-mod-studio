using System.Diagnostics;
using OotModStudio.Tools;

namespace OotModStudio.Gui;

// Settings > Game files: where the RESTBL Calculator is (a required download; the studio includes none of it).
public sealed partial class MainForm
{
    /// "RESTBL Calculator: at …", Locate… and its page.
    Control RestblToolRow()
    {
        var where = new Label { AutoSize = true, UseMnemonic = false, Tag = "muted" };
        void Show() => where.Text = RestblToolText(RequiredTools.FindCalculator(_cfg.RestblTool, _cfg.DataRoot));
        var locate = Btn("Locate…", (_, _) =>
        {
            if (PickFile("RESTBL Calculator (restbl.exe)|restbl.exe") is not { } file) return;
            var state = RequiredTools.CheckCalculator(RequiredTools.CalculatorAt(file));
            if (!state.Ready) { Say(state.Problem!); return; }
            _cfg.RestblTool = file;
            _cfg.DataRoot = RequiredTools.DataFolder(Path.GetDirectoryName(file)) ?? _cfg.DataRoot;
            _cfg.Save();
            Say("The RESTBL Calculator is set. Restart the studio to use another build than the one it started with.");
            Show();
        });
        var page = Btn("Its page", (_, _) => { try { Process.Start(new ProcessStartInfo(RequiredTools.CalculatorPage) { UseShellExecute = true }); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Say(RequiredTools.CalculatorPage); } });
        Show();
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(box, Row(where), Row(locate, page));
        return box;
    }

    internal static string RestblToolText(string? found) => found != null ? "RESTBL Calculator: " + found : "RESTBL Calculator: not found. It is required: restart the studio to download it.";
}
