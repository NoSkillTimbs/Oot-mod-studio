namespace OotModStudio.Preview.Render;

/// A model put on a viewport as the game first shows it: its textures, and the bones its own file hides (nothing left
/// hidden from the model before). Every preview, picture and portrait starts from this.
public static class PreviewScene
{
    /// <paramref name="textures"/>: null keeps the viewport's.
    public static void Put(ModelViewport vp, PreviewModel? model, ITextureSource? textures = null)
    {
        if (textures != null && !ReferenceEquals(vp.Textures, textures)) vp.Textures = textures;
        vp.HiddenBones.Clear();
        if (model != null) vp.HiddenBones.UnionWith(model.PreviewHidden());
        vp.Model = model;
    }
}
