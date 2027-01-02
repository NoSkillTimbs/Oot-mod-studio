using System.Runtime.CompilerServices;

namespace OotModStudio.Gui;

/// Registers the Windows GUI, OpenGL and GDI+ implementations for <see cref="CliHostHooks"/> and
/// registers Windows-owned <see cref="Workspace.KeptFiles"/> caches in both GUI and CLI modes.
internal static class WindowsCliHost
{
    [ModuleInitializer]
    internal static void Register()
    {
        CliHostHooks.RenderModel = static (model, png, options) =>
        {
            var o = options ?? new CliHostHooks.RenderOptions();
            RenderShot.Save(model, png, o.Width, o.Height, o.Vignette, o.Textures, setup: vp =>
            {
                if (o.GlassFrame)
                {
                    vp.GlassFrame = true; vp.GlassRadius = 18; vp.GlassWidth = 10;
                    vp.VignetteCenter = Color.FromArgb(28, 28, 28); vp.VignetteEdge = Color.Black;
                    vp.VignetteRim = Color.FromArgb(235, 214, 172, 86); vp.VignetteOutside = Color.FromArgb(30, 22, 16);
                }
                if (o.Wireframe) vp.Wireframe = true;
                if (o.HiddenMaterials != null) vp.HiddenMaterials.UnionWith(o.HiddenMaterials);
                if (o.BoundModels != null) vp.BoundModels.AddRange(o.BoundModels);
                if (o.Pose != null) vp.SetPose(o.Pose);
                if (o.CameraTarget is { } target) vp.Camera.Target = target;
                if (o.CameraYaw is { } yaw) vp.Camera.Yaw = yaw;
                if (o.CameraYawDelta != 0) vp.Camera.Yaw += o.CameraYawDelta;
                if (o.CameraPitch is { } pitch) vp.Camera.Pitch = pitch;
                if (o.CameraDistance is { } distance) vp.Camera.Distance = distance;
                if (o.GroundShadow is { } shadow) vp.GroundShadow = shadow;
            });
        };

        CliHostHooks.ModesScreenshot = static (cfg, png) =>
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(1500, 860) };
            var panel = new Modes.ModesPanel(null!, cfg) { Dock = DockStyle.Fill };
            form.Controls.Add(panel);
            form.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
            panel.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.ClientSize));
            bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            form.Close();
        };

        CliHostHooks.AnimImportScreenshot = Schedule.AnimImportForm.SaveScreenshot;

        CliHostHooks.ComposeContactSheet = static (cells, columns, outPng, cell) =>
        {
            if (cells.Count == 0) return;
            int rows = (cells.Count + columns - 1) / columns, label = 18;
            using var bmp = new Bitmap(columns * cell, rows * (cell + label));
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.FromArgb(30, 30, 34));
            using var font = new Font("Segoe UI", 9);
            for (int i = 0; i < cells.Count; i++)
            {
                int x = i % columns * cell, y = i / columns * (cell + label);
                using (var img = Image.FromFile(cells[i].Png)) g.DrawImage(img, x, y + label, cell, cell);
                g.DrawString(cells[i].Label, font, Brushes.White, x + 4, y + 2);
            }
            bmp.Save(outPng, System.Drawing.Imaging.ImageFormat.Png);
        };

        CliHostHooks.SetTheme = static theme => Theme.Set(Enum.Parse<Theme.Mode>(theme, ignoreCase: true));

        CliHostHooks.ScheduleScreenshot = static (studio, character, png, edit, pin, size, tab, importMod, bindClip, step, add) =>
            Schedule.SchedulePanel.SaveScreenshot(studio, character, png, edit, pin, size is { } s ? new Size(s.Width, s.Height) : null, tab, importMod, bindClip, step: step, add: add);

        CliHostHooks.ScheduleTimelinePng = static (schedule, deps, path, onlyTable) =>
            Schedule.TimelineView.SavePng(schedule, deps, path, onlyTable);

        Workspace.KeptFiles.Register(Schedule.CharacterPortrait.Kept);

        CliHostHooks.LivePose = static (studio, a) =>
        {
            static string? OptVal(List<string> args, string name)
            {
                int i = args.IndexOf(name);
                if (i < 0) return null;
                if (i + 1 >= args.Count) throw new ArgumentException(name + " needs a value");
                var v = args[i + 1]; args.RemoveRange(i, 2); return v;
            }
            int seconds = int.TryParse(OptVal(a, "--seconds"), out var given) && given > 0 ? given : 20;
            string outFile = OptVal(a, "--out") ?? throw new ArgumentException("Missing --out <file.json>");
            string? model = OptVal(a, "--model");
            bool inspect = a.Remove("--inspect"), noPictures = a.Remove("--no-pictures"), picturesOnly = a.Remove("--pictures-only");
            if (noPictures && picturesOnly) throw new ArgumentException("Choose --no-pictures or --pictures-only, not both.");
            // the program has no console of its own, and with its output piped none was borrowed: Ctrl+C needs one
            AttachConsole(-1);
            using var stop = new CancellationTokenSource();
            ConsoleCancelEventHandler halt = (_, e) => { e.Cancel = true; stop.Cancel(); };
            Console.CancelKeyPress += halt;
            using var capture = new Gameplay.GameWindowCapture();
            try
            {
                return Gameplay.LivePoseCommand.Run(studio.Config, new(outFile, TimeSpan.FromSeconds(seconds), model, inspect, noPictures, picturesOnly), new Gameplay.SystemGameProcesses(), capture,
                    files => Gameplay.PoseSkeleton.Load(studio, files), game => Gameplay.ProcessMemory.Open(game), () => Workspace.StudioConfig.Load().InspectionMode,
                    Console.WriteLine, stop.Token);
            }
            finally { Console.CancelKeyPress -= halt; }
        };
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
}
