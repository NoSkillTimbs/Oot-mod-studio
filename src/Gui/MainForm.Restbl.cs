using System.Diagnostics;
using OotModStudio.Restbl;

namespace OotModStudio.Gui;

// Settings > Game files: the user's own RESTBL Calculator (optional). The studio ships none of it.
public sealed partial class MainForm
{
    /// "RESTBL Calculator: found at …", Locate…, Get it, and whether file sizes come from it.
    Control RestblToolRow()
    {
        var where = new Label { AutoSize = true, UseMnemonic = false, Tag = "muted" };
        var use = new CheckBox { Text = "Use its file sizes instead of the studio's own", AutoSize = true, Checked = _cfg.RestblToolSizes };
        void Show() => where.Text = RestblToolText(CalculatorSizes.Find(_cfg.RestblTool, _cfg.DataRoot));
        void Changed() { _cfg.Save(); _studio.ResetGame(); Show(); }
        use.CheckedChanged += (_, _) =>
        {
            if (use.Checked == _cfg.RestblToolSizes) return;
            // what can't be loaded isn't switched on
            if (use.Checked && CalculatorSizes.TryLoad(CalculatorSizes.Find(_cfg.RestblTool, _cfg.DataRoot), out string? problem) == null) { use.Checked = false; Say(problem + " Press Get it to download it, or Locate… to show where it is."); return; }
            _cfg.RestblToolSizes = use.Checked;
            Changed();
        };
        var locate = Btn("Locate…", (_, _) =>
        {
            if (PickFile("RESTBL Calculator (restbl.exe)|restbl.exe|Its assemblies (RstbSharp.dll)|RstbSharp.dll") is not { } file) return;
            if (CalculatorSizes.TryLoad(CalculatorSizes.At(file), out string? problem) == null) { Say(problem ?? "That isn't the RESTBL Calculator."); return; }
            _cfg.RestblTool = file;
            Changed();
        });
        var get = Btn("Get it", (_, _) => { try { Process.Start(new ProcessStartInfo(CalculatorSizes.DownloadPage) { UseShellExecute = true }); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Say(CalculatorSizes.DownloadPage); } });
        Show();
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(box, Row(where), Row(locate, get, use));
        return box;
    }

    internal static string RestblToolText(string? found) => found != null ? "RESTBL Calculator: found at " + found : "RESTBL Calculator: not found. It's optional: the studio works out file sizes from your game dump.";
}
