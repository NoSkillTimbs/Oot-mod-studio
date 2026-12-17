using OotModStudio.Preview;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// The preview's "what of the textures" dropdown: lit with all maps, without them, or one map by itself.
public sealed class PreviewMapsPicker : ComboBox
{
    // in PreviewMaps' order
    static readonly string[] Words = ["All maps", "No maps", "Colour map", "Normal map", "Roughness map", "Metal map", "Occlusion map"];
    readonly ModelViewport _vp;
    bool _quiet;

    /// The user picked one (the viewport has it).
    public event EventHandler? Picked;

    public PreviewMapsPicker(ModelViewport vp)
    {
        _vp = vp;
        DropDownStyle = ComboBoxStyle.DropDownList; Width = 128;
        Items.AddRange(Words);
        SelectedIndex = (int)vp.Maps;
        Ui.Tip(this, "All maps: lit with the normal, roughness, metal and ambient occlusion maps. No maps: the colours alone. The others show one map by itself, as it is in its file; parts without that map are dark.");
    }

    /// Shows <paramref name="maps"/> on the preview and here.
    public void SetMaps(PreviewMaps maps)
    {
        _vp.Maps = maps;
        _quiet = true;
        try { SelectedIndex = (int)maps; } finally { _quiet = false; }
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (_quiet || _vp == null) return;
        if (_vp.Maps == (PreviewMaps)SelectedIndex) return;
        _vp.Maps = (PreviewMaps)SelectedIndex;
        Picked?.Invoke(this, EventArgs.Empty);
    }
}
