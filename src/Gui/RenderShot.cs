using OotModStudio.Preview;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// Renders a model to a PNG offscreen (CLI "render" command, thumbnails, tests). Uses the same viewport as the GUI.
/// Thin wrapper so the CLI can drive a viewport without referencing OpenTK types.
public sealed class ModelViewportHost(ModelViewport vp) { public void SetPose(Pose p) => vp.SetPose(p); }

public static class RenderShot
{
    public static void Save(PreviewModel model, string png, int width = 800, int height = 900, bool vignette = true,
                            ITextureSource? textures = null, Action<ModelViewport>? setup = null)
    {
        using var form = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(width, height) };
        var vp = new ModelViewport { Dock = DockStyle.Fill, Background = vignette ? ViewportBackground.Vignette : ViewportBackground.Gradient, Textures = textures };
        form.Controls.Add(vp);
        form.Show();
        Application.DoEvents();
        vp.Model = model;
        foreach (var b in model.DefaultHidden) vp.HiddenBones.Add(b);
        setup?.Invoke(vp);
        vp.SavePng(png, width, height);
        form.Close();
    }
}
